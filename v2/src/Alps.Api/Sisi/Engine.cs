// The SiSi engine: path trees, subject runs, response paths and the simulation (port of alps.typescript.api's
// src/sisi/engine.ts, itself a port of the Java SiSi's PathTree, SubjectRun, MacroRun, ResponsePath, ResponseObject and
// Simulation, which port the Visio add-in's VBA). The structure and the order of all calculations follow the Java,
// Python and TypeScript ports, so all give the same numbers.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Alps.Api.Sisi
{
    internal static class Names
    {
        /// <summary>SiSi's name of a subject or message: its label (whitespace collapsed), else its ID.</summary>
        public static string NameOf(ElementSnapshot? e)
        {
            if (e == null) return "";
            return JavaMath.Trim(JavaMath.CollapseWhitespace(e.Label ?? e.Name));
        }

        public static string DescribeState(StateSnapshot s)
        {
            var label = s.Label;
            return "state: " + s.Name + (label != null ? $" - (Label: {JavaMath.CollapseWhitespace(label)})" : "");
        }

        public static string DescribeTransition(TransitionSnapshot t)
        {
            var label = t.Label;
            return t.Name + (label != null ? $" - (Label: {JavaMath.CollapseWhitespace(label)})" : "");
        }
    }

    // ====================================================================== response paths and objects

    /// <summary>
    /// One path through a behavior that ends in sending a message: from receiving an inquiry to sending the response
    /// (response path), from the start to a first send, or from receiving a message to sending to a third subject
    /// (trigger path). The nodes run backwards: the sending state first, the start of the path last.
    /// </summary>
    internal sealed class ResponsePath
    {
        public Distribution PathDuration = new Distribution();
        public double Chance = 1.0;
        public string CorrespondenceSubject = "";
        public string TriggeredSubject = "";
        public string InquiryMessage = "";
        public string ResponseMessage = "";
        public readonly List<PathTree> Nodes = new List<PathTree>();

        public ResponsePath Copy()
        {
            var r = new ResponsePath
            {
                CorrespondenceSubject = CorrespondenceSubject,
                InquiryMessage = InquiryMessage,
                ResponseMessage = ResponseMessage,
                TriggeredSubject = TriggeredSubject,
                Chance = Chance,
                PathDuration = PathDuration.Copy(),
            };
            r.PathDuration.Known = false; // a cloned path is used in a new context and recalculated
            r.Nodes.AddRange(Nodes);
            return r;
        }

        /// <summary>Whether, before its last node, the path receives from the subject without sending to it afterwards.</summary>
        public bool ContainsReceiveFrom(string subject)
        {
            var result = false;
            for (var i = 0; i < Nodes.Count - 1; i++)
            {
                var p = Nodes[i];
                if (!result)
                {
                    if (p.IsReceivePath() && subject == p.ResponseContextSubject) result = true;
                }
                else if (p.IsSendPath() && subject == p.InquiryContextSubject)
                {
                    result = false;
                }
            }
            return result;
        }

        public bool ContainsSendTo(string subject)
        {
            for (var i = 0; i < Nodes.Count - 1; i++)
            {
                if (Nodes[i].IsSendPath() && subject == Nodes[i].InquiryContextSubject) return true;
            }
            return false;
        }

        /// <summary>Same correspondence, messages, chance and the same states reached by the same transitions.</summary>
        public bool SameAs(ResponsePath other)
        {
            if (CorrespondenceSubject != other.CorrespondenceSubject || InquiryMessage != other.InquiryMessage
                || ResponseMessage != other.ResponseMessage || Chance != other.Chance || Nodes.Count != other.Nodes.Count)
            {
                return false;
            }
            foreach (var p in Nodes)
            {
                var found = false;
                foreach (var o in other.Nodes)
                {
                    if (ReferenceEquals(p.State, o.State))
                    {
                        if (p.Input == null && o.Input == null)
                        {
                            found = true;
                            break;
                        }
                        if (p.Input != null && o.Input != null && ReferenceEquals(p.Input, o.Input))
                        {
                            found = true;
                            break;
                        }
                    }
                }
                if (!found) return false;
            }
            return true;
        }

        /// <summary>The product of the chances of all nodes but the last (the start of the path).</summary>
        public void RecalculateChance()
        {
            Chance = 1.0;
            for (var i = 0; i < Nodes.Count - 1; i++) Chance *= Nodes[i].Chance;
        }

        public void CalculateTimeAndChance()
        {
            PathDuration = Distribution.KnownZero();
            Chance = 1.0;
            var knownBeforeLast = true;
            var lastIndex = Nodes.Count - 1;
            for (var i = 0; i < Nodes.Count; i++)
            {
                var p = Nodes[i];
                var last = i == lastIndex;
                if (!last)
                {
                    if (!p.InternalDuration.Known && p.IsReceivePath() && p.UsedTriggerPath) p.TryToDetermineDuration();
                    Chance *= p.Chance;
                    if (PathDuration.Known) PathDuration.Known = p.ResultingWaitingTime.Known;
                }
                else
                {
                    knownBeforeLast = PathDuration.Known;
                }
                PathDuration.Add(p.InternalDuration);
                if (last && !p.InternalDuration.Known && CorrespondenceSubject != "")
                {
                    PathDuration.Known = knownBeforeLast;
                }
                var subjectOfReceive = p.IsReceivePath() ? p.ResponseContextSubject : "-1";
                if (CorrespondenceSubject != subjectOfReceive)
                {
                    PathDuration.Add(p.ResultingWaitingTime);
                    if (PathDuration.Known) PathDuration.Known = p.ResultingWaitingTime.Known;
                }
            }
        }
    }

    internal enum ResponseType
    {
        Response,
        FirstSend,
        Trigger,
    }

    /// <summary>All paths of a subject that lead to one kind of answer, with their combined time and chance.</summary>
    internal sealed class ResponseObject
    {
        public readonly List<ResponsePath> Paths = new List<ResponsePath>();
        public Distribution AverageDuration = new Distribution();
        public double Chance;
        public string CorrespondenceSubject = "";
        public string TargetSubject = "";
        public string InquiryMessage = "";
        public string ResponseMessage = "";
        private List<ResponseObject>? alternatives;
        private List<ResponseObject>? sequenceParts;
        public double UncappedChanceSum;
        private readonly SiSiSettings settings;
        private readonly ResponseType type;
        private readonly Simulation simulation;

        public ResponseObject(ResponseType type, Simulation simulation)
        {
            this.type = type;
            this.simulation = simulation;
            settings = simulation.Settings;
        }

        /// <summary>Adds another object in sequence: chances multiply, times add up.</summary>
        public void IntegrateInSequence(ResponseObject other)
        {
            if (alternatives != null)
            {
                sequenceParts ??= new List<ResponseObject>();
                sequenceParts.Add(other);
                RecalculateFromIntegrated();
                return;
            }
            AverageDuration.Add(other.AverageDuration);
            Chance *= other.Chance;
        }

        /// <summary>Adds another object as an alternative: chances add up (at most 100%), times are mixed.</summary>
        public void IntegrateAsAlternative(ResponseObject other)
        {
            alternatives ??= new List<ResponseObject>();
            alternatives.Add(other);
            RecalculateFromIntegrated();
        }

        private void RecalculateFromIntegrated()
        {
            var total = 0.0;
            var weightedMean = 0.0;
            var weightedSecondMoment = 0.0;
            var weightedMin = 0.0;
            var weightedMax = 0.0;
            var absoluteMin = 0.0;
            var absoluteMax = 0.0;
            var first = true;
            var allKnown = true;
            if (alternatives != null)
            {
                foreach (var a in alternatives)
                {
                    var p = a.Chance;
                    var d = a.AverageDuration;
                    total += p;
                    weightedMean += p * d.Mean;
                    weightedSecondMoment += p * (d.StandardDeviation * d.StandardDeviation + d.Mean * d.Mean);
                    weightedMin += p * d.Min;
                    weightedMax += p * d.Max;
                    if (first)
                    {
                        absoluteMin = d.Min;
                        absoluteMax = d.Max;
                        first = false;
                    }
                    else
                    {
                        absoluteMin = JavaMath.Min(absoluteMin, d.Min);
                        absoluteMax = JavaMath.Max(absoluteMax, d.Max);
                    }
                    if (!d.Known) allKnown = false;
                }
            }
            UncappedChanceSum = total;
            var result = new Distribution();
            if (total > 0)
            {
                result.Mean = weightedMean / total;
                result.StandardDeviation = Math.Sqrt(JavaMath.Max(0, weightedSecondMoment / total - result.Mean * result.Mean));
                if (settings.UseAbsoluteMinMax)
                {
                    result.Min = absoluteMin;
                    result.Max = absoluteMax;
                }
                else
                {
                    result.Min = weightedMin / total;
                    result.Max = weightedMax / total;
                }
            }
            var resultingChance = JavaMath.Min(1, total);
            if (sequenceParts != null)
            {
                foreach (var s in sequenceParts)
                {
                    result.Add(s.AverageDuration);
                    resultingChance *= s.Chance;
                    if (!s.AverageDuration.Known) allKnown = false;
                }
            }
            result.Known = allKnown;
            AverageDuration = result;
            Chance = resultingChance;
        }

        public void AddPathIfNew(ResponsePath path)
        {
            foreach (var p in Paths)
            {
                if (p.SameAs(path)) return;
            }
            Paths.Add(path);
        }

        public void TryToCalculateChanceAndTime()
        {
            if (Paths.Count == 0 && alternatives != null)
            {
                RecalculateFromIntegrated();
                return;
            }
            AverageDuration = Distribution.KnownZero();
            if (Paths.Count == 0) return;
            var weightSum = 0.0;
            Chance = 0.0;
            foreach (var p in Paths)
            {
                p.RecalculateChance();
                weightSum += p.Chance;
            }
            var first = true;
            var minMin = 0.0;
            var maxMax = 0.0;
            var absolute = settings.UseAbsoluteMinMax;
            foreach (var p in Paths)
            {
                if (!p.PathDuration.Known) p.CalculateTimeAndChance();
                if (AverageDuration.Known) AverageDuration.Known = p.PathDuration.Known;
                if (weightSum > 0)
                {
                    AverageDuration.AddWeighted(p.PathDuration, p.Chance / weightSum);
                }
                else
                {
                    AverageDuration.AddWeighted(p.PathDuration, 0);
                    if (simulation.ErrorReportRun) ReportZeroChance(p);
                }
                if (absolute)
                {
                    if (first)
                    {
                        minMin = p.PathDuration.Min;
                        maxMax = p.PathDuration.Max;
                        first = false;
                    }
                    else
                    {
                        minMin = JavaMath.Min(minMin, p.PathDuration.Min);
                        maxMax = JavaMath.Max(maxMax, p.PathDuration.Max);
                    }
                }
                Chance += p.Chance;
            }
            if (absolute)
            {
                AverageDuration.Min = minMin;
                AverageDuration.Max = maxMax;
            }
        }

        private void ReportZeroChance(ResponsePath p)
        {
            string message;
            if (type == ResponseType.Response)
            {
                message = $"Warning: 0 Chance Paths in Standard ResponseObject conttacting: {p.CorrespondenceSubject}"
                    + $" asking for message: {p.InquiryMessage}";
            }
            else if (type == ResponseType.Trigger)
            {
                message = $"Warning: 0 Chance for path to trigger subject: {p.TriggeredSubject}  - with message: "
                    + $"{p.ResponseMessage} - Correspondent: {p.CorrespondenceSubject} - Inquirey Message: {p.InquiryMessage}";
            }
            else
            {
                message = $"Warning: 0 Chance for path to first-send trigger subject: {p.TriggeredSubject}"
                    + $"  - with message: {p.ResponseMessage}";
            }
            simulation.Report(Severity.Warning, "", "", message);
        }

        public void RefreshChanceFromPaths()
        {
            if (Paths.Count == 0) return; // summing objects and interface definitions have no paths
            var total = 0.0;
            foreach (var p in Paths)
            {
                p.RecalculateChance();
                total += p.Chance;
            }
            Chance = total;
        }

        public void SetAllPathsToUnknownDuration()
        {
            foreach (var p in Paths) p.PathDuration.Known = false;
        }
    }

    // ====================================================================== the path tree

    /// <summary>
    /// One node of SiSi's path tree: a state as reached along one path through a behavior, with the chance of taking
    /// this path from the parent, and the times of the state and of everything after it. The tree is unrolled, so a
    /// state on a loop occurs once per visit, up to the recursion depth.
    /// </summary>
    internal sealed class PathTree
    {
        public string ResponseContextSubject = "";
        public string ResponseContextMessage = "";
        public string InquiryContextSubject = "";
        public string InquiryContextMessage = "";
        public SubjectRun? InputReceiveCorrespondence;
        public double InputReceiveTimeoutChance;
        public double InputReceiveUserCancelChance;
        public double OriginalReceiveChance = 1.0;
        public ResponseObject? ReceiveResponseObject;
        private bool receiveUsesFirstSend;
        private SubjectRun? receiveCorrespondence;
        public bool UsedTriggerPath;
        public readonly OrderedMap<string, PathTree> Children = new OrderedMap<string, PathTree>(StringComparer.Ordinal);
        public bool Terminal;
        public bool CutOffByRecursionDepth;
        public bool CheckOnly;
        public bool EndState;
        public Distribution InternalDuration = new Distribution();
        public Distribution InternalWaitingTime = new Distribution();
        public Distribution ResultingWaitingTime = new Distribution();
        public Distribution Overall = new Distribution();
        public Distribution OverallWaiting = new Distribution();
        public Distribution OverallBilled = new Distribution();
        public Distribution InternalBilled = new Distribution();
        public CostDistribution OverallCost = new CostDistribution();
        public double InternalCost;
        public int VsmType;
        public Distribution VsmMain = new Distribution();
        public Distribution VsmSecondary = new Distribution();
        public Distribution VsmWaiting = new Distribution();
        public string CategoryKey = "";
        public OrderedMap<string, Distribution> CategoryDurations = new OrderedMap<string, Distribution>(StringComparer.Ordinal);
        private Distribution? ownCategoryDuration;
        private SubjectRun? macroRun;
        private bool macroCalled;

        public readonly SubjectRun Run;
        public readonly PathTree? Parent;
        /// <summary>The number of steps from the start of the path to this one, including those of the calling macro states.</summary>
        private readonly int length;
        /// <summary>Null only for terminal nodes.</summary>
        public readonly StateSnapshot State;
        public readonly TransitionSnapshot? Input;
        public double Chance;

        public PathTree(SubjectRun run, PathTree? parent, StateSnapshot state, TransitionSnapshot? input, double chance)
        {
            Run = run;
            Parent = parent;
            length = parent == null ? run.Simulation.CallerPathLength + 1 : parent.length + 1;
            State = state;
            Input = input;
            Chance = chance;
        }

        public static PathTree NewRoot(SubjectRun run, StateSnapshot start) => new PathTree(run, null, start, null, 1.0);

        public static PathTree TerminalOf(SubjectRun run, PathTree parent, double chance) =>
            new PathTree(run, parent, null!, null, chance)
            {
                Terminal = true,
                Overall = Distribution.KnownZero(),
                OverallWaiting = Distribution.KnownZero(),
                VsmMain = Distribution.KnownZero(),
                VsmSecondary = Distribution.KnownZero(),
                VsmWaiting = Distribution.KnownZero(),
            };

        private Simulation Sim => Run.Simulation;

        public bool IsReceivePath() => Input != null && Input.Kind == TransitionKind.Receive;

        public bool IsSendPath() => Input != null && Input.Kind == TransitionKind.Send;

        // ------------------------------------------------------------------ building

        /// <summary>Builds this path and everything after it; false if it leads nowhere.</summary>
        public bool Initialize()
        {
            Sim.CountPathStep(length);
            if (Occurrences(State) > Run.Settings.MaxRecursionDepth)
            {
                // visited too often on this branch without reaching an end: the branch ends here
                CutOffByRecursionDepth = true;
                EndState = false;
                InternalDuration.Known = false;
                TryToDetermineDuration();
                return true;
            }
            EndState = State.IsEndState || State.Kind == StateKind.Reference;
            var valid = CreateFollowUpPaths();
            InternalDuration.Known = false;
            TryToDetermineDuration();
            return valid;
        }

        private int Occurrences(StateSnapshot s)
        {
            var n = 0;
            for (var p = this; p != null; p = p.Parent)
            {
                if (ReferenceEquals(s, p.State)) n++;
            }
            return n;
        }

        private bool CreateFollowUpPaths()
        {
            var run = Run;
            var state = State;
            var outgoing = state.OutgoingTransitions;
            var sumOfChildChances = 0.0;
            var timeoutChance = 0.0;
            TransitionSnapshot? durationTimeout = null;
            var sumOfUserCancels = 0.0;
            var numberOfUserCancels = 0;
            var numberOfStandardChoicePaths = 0;
            var receiveState = state.Kind == StateKind.Receive;

            foreach (var t in outgoing)
            {
                var choiceChance = ChoiceChance(t);
                sumOfChildChances += choiceChance;
                if (t.Kind == TransitionKind.Time && SimpleSimData.IsDurationTimeout(t))
                {
                    if (durationTimeout == null)
                    {
                        durationTimeout = t;
                        timeoutChance = receiveState ? 0.0 : TimeoutChanceForFunctionState(t);
                        sumOfChildChances -= choiceChance;
                    }
                    else
                    {
                        run.Finding(Severity.Warning, state, Names.DescribeState(state)
                            + " - Note: for usefull simulation only duration based timeOut Transition possible ");
                    }
                }
                if (t.Kind == TransitionKind.UserCancel)
                {
                    sumOfUserCancels += choiceChance;
                    numberOfUserCancels += 1;
                }
                if (t.Kind != TransitionKind.Receive && t.Kind != TransitionKind.Time
                    && !(t.Kind == TransitionKind.UserCancel && receiveState))
                {
                    numberOfStandardChoicePaths += 1;
                }
            }
            if (EndState && !receiveState) sumOfChildChances += EndStayChance();

            var equalSplitReported = false;
            var doTransitionLabels = new HashSet<string>(StringComparer.Ordinal);
            var receivedFrom = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var t in outgoing)
            {
                var target = t.Target;
                if (target == null)
                {
                    run.Finding(Severity.Error, t, "transition: " + Names.DescribeTransition(t) + " has no target state");
                    continue;
                }
                // choice segments: their paths run one after the other, then the segment's follow-up state
                var surroundingPath = ChoicePathOf(state);
                if (surroundingPath != null && target.Kind != StateKind.ChoiceSegmentPath
                    && !ReferenceEquals(surroundingPath, ChoicePathOf(target)))
                {
                    run.Finding(Severity.Error, state, $"Error in State: {state.Name} - State is in choice segement path,"
                        + $" but target state {target.Name} is not in the same choice segment path. This is not allowed!");
                }
                if (target.Kind == StateKind.ChoiceSegment)
                {
                    var paths = ChoicePaths(target);
                    var firstPath = paths.Count > 0 ? paths[0] : null;
                    target = firstPath == null ? null : InitialStateOfPath(firstPath);
                    if (target == null)
                    {
                        run.Finding(Severity.Warning, state, Names.DescribeState(state) + ". Warning! Found a choice segement"
                            + " but could not find any initial states in any choice segement path");
                        return false;
                    }
                }
                else if (target.Kind == StateKind.ChoiceSegmentPath)
                {
                    var next = NextChoicePath(target);
                    target = next == null ? FollowUpStateOfChoiceSegment(target) : InitialStateOfPath(next);
                    if (target == null)
                    {
                        if (run.FirstVisit(t))
                        {
                            run.Finding(Severity.Error, t, "transition: " + Names.DescribeTransition(t) + " has no valid target");
                        }
                        continue;
                    }
                }
                var choiceChance = ChoiceChance(t);
                var newChance = 0.0;
                if (t.Kind == TransitionKind.Receive)
                {
                    if (0 <= sumOfUserCancels && sumOfUserCancels <= 1) newChance = (1 - timeoutChance) - sumOfUserCancels;
                }
                else if (t.Kind == TransitionKind.UserCancel && receiveState)
                {
                    if (0 <= choiceChance && choiceChance <= 1) newChance = choiceChance;
                }
                else if (t.Kind == TransitionKind.Time)
                {
                    newChance = timeoutChance > 0 ? timeoutChance : 0.0;
                }
                else if (sumOfChildChances > 0)
                {
                    newChance = (choiceChance / sumOfChildChances) * (1 - timeoutChance);
                }
                else
                {
                    if (numberOfStandardChoicePaths > 0) newChance = (1.0 / numberOfStandardChoicePaths) * (1 - timeoutChance);
                    if (!equalSplitReported)
                    {
                        run.Finding(Severity.Warning, state, Names.DescribeState(state) + ". Warning! The choice chances of"
                            + " the outgoing transitions sum up to 0 or less. The chances are split equally.");
                        equalSplitReported = true;
                    }
                }

                var child = new PathTree(run, this, target, t, newChance) { CheckOnly = CheckOnly };
                var receiver = "";
                var sentMessage = "";
                if (t.Kind == TransitionKind.Receive)
                {
                    child.ResponseContextSubject = Names.NameOf(t.Partner);
                    child.ResponseContextMessage = Names.NameOf(t.MessageType);
                    child.InputReceiveTimeoutChance = timeoutChance;
                    if (numberOfUserCancels > 0)
                    {
                        if (0 <= sumOfUserCancels && sumOfUserCancels <= 1)
                        {
                            child.InputReceiveUserCancelChance = sumOfUserCancels;
                        }
                        else
                        {
                            run.Finding(Severity.Warning, state, Names.DescribeState(state) + ". Warning! The User Cancel"
                                + " Transition Chances add up to more than 100% and cancel any chances of receive.");
                        }
                    }
                    run.MessagesReceivedInSbd.Add(child.ResponseContextMessage);
                }
                if (t.Kind == TransitionKind.Send)
                {
                    receiver = Names.NameOf(t.Partner);
                    sentMessage = Names.NameOf(t.MessageType);
                    child.InquiryContextSubject = receiver;
                    child.InquiryContextMessage = sentMessage;
                    run.MessagesSentInSbd.Add(sentMessage);
                }

                var valid = child.Initialize();
                if (valid) Children.Set(t.Iri, child);

                // register response, first-send and trigger paths (not for a branch cut off by the recursion depth)
                if (valid && !child.CutOffByRecursionDepth && !CheckOnly && t.Kind == TransitionKind.Send)
                {
                    if (IsInADirectResponseContextFrom(receiver))
                    {
                        BacktraceAndRegisterResponseTime(null, receiver, sentMessage);
                    }
                    else
                    {
                        BacktraceAndRegisterFirstSendAndTriggerPath(null, receiver, sentMessage);
                        // several answers to one request: registered as a further answer to the last message received
                        if (IsInAMultiResponseContextForSubject(receiver))
                        {
                            BacktraceAndRegisterResponseTime(null, receiver, sentMessage);
                        }
                    }
                }

                if (run.FirstVisit(t)) CheckTransition(t, doTransitionLabels, receivedFrom);
            }

            if (EndState)
            {
                double newChance;
                if (receiveState)
                {
                    newChance = 1 - sumOfChildChances;
                }
                else
                {
                    var stay = EndStayChance();
                    newChance = stay == 0 ? 0.0 : stay / sumOfChildChances;
                }
                Children.Set(state.Iri, TerminalOf(run, this, newChance));
            }

            CheckState(outgoing.Count);
            if (Children.Count > 0) run.StatesInTree.Add(state.Iri);
            return Children.Count > 0;
        }

        // ------------------------------------------------------------------ choice segments

        private StateSnapshot? InitialStateOfPath(StateSnapshot path)
        {
            var initial = path.InitialInnerState;
            if (initial == null) initial = path.InnerStates.Count > 0 ? path.InnerStates[0] : null;
            if (initial == null)
            {
                Run.Finding(Severity.Warning, path, "Could not find an Initial State in choice segement path:"
                    + $" {path.Name}. Please make sure that the initial Transition is connected");
            }
            return initial;
        }

        private StateSnapshot? FollowUpStateOfChoiceSegment(StateSnapshot pathOrSegment)
        {
            var segment = pathOrSegment;
            if (pathOrSegment.Kind == StateKind.ChoiceSegmentPath) segment = pathOrSegment.ContainingState ?? pathOrSegment;
            StateSnapshot? result = null;
            var found = false;
            foreach (var t in segment.OutgoingTransitions)
            {
                if (t.Kind != TransitionKind.Do) continue;
                if (found)
                {
                    Run.Finding(Severity.Warning, segment, "Warning: Found more than one outgoing Do Transition"
                        + $" after Choice Segement: {segment.Name}");
                }
                result = t.Target;
                found = result != null;
                Run.FirstVisit(t);
            }
            if (result == null)
            {
                Run.Finding(Severity.Error, segment, "Could not find a follow up state after Choice Segement"
                    + $" {segment.Name}. Please make sure that at least one Do transistion leads from the"
                    + " choice segment to another state");
            }
            else
            {
                Run.StatesInTree.Add(segment.Iri);
            }
            return result;
        }

        private bool IsInOptionalChoiceSegmentPath()
        {
            var path = ChoicePathOf(State);
            if (path == null) return false;
            var value = path.Value(SimpleSimData.OptionalToStart);
            return value != null && JavaMath.Lower(value) == "true";
        }

        private static double ChoiceChance(TransitionSnapshot t) =>
            SimpleSimData.Chance(t, SimpleSimData.ChoiceChance) ?? SimpleSimData.DefaultChoiceChance;

        private double EndStayChance() => SimpleSimData.Chance(State, SimpleSimData.EndStayChance) ?? 1.0;

        private void CheckTransition(TransitionSnapshot t, HashSet<string> doTransitionLabels, Dictionary<string, HashSet<string>> receivedFrom)
        {
            var run = Run;
            var state = State;
            var k = t.Kind;
            bool invalid;
            if (state.Kind == StateKind.Send) invalid = k == TransitionKind.Receive || k == TransitionKind.Do;
            else if (state.Kind == StateKind.Receive) invalid = k == TransitionKind.Send || k == TransitionKind.Do;
            else if (state.Kind == StateKind.Do) invalid = k == TransitionKind.Receive || k == TransitionKind.Send;
            else invalid = false;
            if (invalid)
            {
                run.Finding(Severity.Error, t, Names.DescribeState(state) + " has invalid outgoing Transition: " + Names.DescribeTransition(t));
            }
            if (k == TransitionKind.Do && state.Kind == StateKind.Do)
            {
                var label = t.Label ?? "";
                if (doTransitionLabels.Contains(label))
                {
                    run.Finding(Severity.Warning, state, "Do-State: " + Names.DescribeState(state)
                        + $" - multiple outgoing Do-Transitions with the same label found ({label})");
                }
                doTransitionLabels.Add(label);
            }
            if (k == TransitionKind.Send)
            {
                if (t.Partner == null)
                {
                    run.Finding(Severity.Error, t, "transition: " + Names.DescribeTransition(t) + " - Missing receiving subject");
                }
                if (t.MessageType == null)
                {
                    run.Finding(Severity.Error, t, "transition: " + Names.DescribeTransition(t) + " - Missing send message");
                }
            }
            if (k == TransitionKind.Receive)
            {
                if (t.Partner == null)
                {
                    run.Finding(Severity.Error, t, "transition: " + Names.DescribeTransition(t) + " - Missing sending subject");
                }
                if (t.MessageType == null)
                {
                    run.Finding(Severity.Error, t, "transition: " + Names.DescribeTransition(t) + " - Missing received message");
                }
                else if (t.Partner != null)
                {
                    var sender = Names.NameOf(t.Partner);
                    var message = Names.NameOf(t.MessageType);
                    if (!receivedFrom.TryGetValue(sender, out var seen))
                    {
                        seen = new HashSet<string>(StringComparer.Ordinal);
                        receivedFrom[sender] = seen;
                    }
                    if (seen.Contains(message))
                    {
                        run.Finding(Severity.Error, state, "receivestate: " + Names.DescribeState(state) + "  - two outgoing"
                            + $" transitions with the same receiver/message combination found({sender}/{message})");
                    }
                    seen.Add(message);
                }
            }
        }

        private void CheckState(int numberOfOutgoing)
        {
            var run = Run;
            var state = State;
            if (state.Kind == StateKind.Send)
            {
                var sends = state.OutgoingTransitions.Count(t => t.Kind == TransitionKind.Send);
                if (sends > 1)
                {
                    run.Finding(Severity.Error, state, Names.DescribeState(state) + " - send states must have only one outgoing send transition!");
                }
                if (sends == 0)
                {
                    run.Finding(Severity.Error, state, Names.DescribeState(state)
                        + " - send states must have at least one out-going send transition.");
                }
                var failed = state.OutgoingTransitions.Count(t => t.Kind == TransitionKind.SendingFailed);
                if (failed > 1)
                {
                    run.Finding(Severity.Warning, state, Names.DescribeState(state)
                        + " - send states should have only one outgoing sending failed transition!");
                }
            }
            if (state.Kind == StateKind.Receive && numberOfOutgoing == 0)
            {
                run.Finding(Severity.Error, state, Names.DescribeState(state)
                    + " - receive states must have at least one out-going receive transition.");
            }
        }

        // ------------------------------------------------------------------ timeouts

        private double TimeoutChanceForFunctionState(TransitionSnapshot timeout)
        {
            var d = SimpleSimData.StateDuration(State, Run.Settings.SigmasForMinMax);
            var timeoutTime = SimpleSimData.Timeout(timeout);
            if (d.Max < timeoutTime)
            {
                if (d.Mean > 0)
                {
                    Run.Finding(Severity.Warning, State, "Warning! State: " + Names.DescribeState(State)
                        + ".  With current Settings Max time Value < timeOutValue! time-out branch will not be counted");
                }
                return 0.0;
            }
            var sigma = d.StandardDeviation;
            if (sigma <= 0) sigma = (d.Max - d.Mean) / Run.Settings.SigmasForMinMax;
            if (timeoutTime == 0)
            {
                Run.Finding(Severity.Warning, timeout, "Found Time Transition with 0 Time in State: " + Names.DescribeState(State));
            }
            if (sigma > 0) return NormalUpperTailChance((timeoutTime - d.Mean) / sigma);
            return d.Mean > timeoutTime ? 1.0 : 0.0;
        }

        public double ChanceOfExceeding(Distribution duration, double time)
        {
            var result = 0.0;
            var sigma = duration.StandardDeviation;
            var sigmas = Run.Settings.SigmasForMinMax;
            if (sigma <= 0 && sigmas > 0)
            {
                if (duration.Max > duration.Mean) sigma = (duration.Max - duration.Mean) / sigmas;
                else if (duration.Min < duration.Mean) sigma = (duration.Mean - duration.Min) / sigmas;
            }
            if (sigma > 0) result = NormalUpperTailChance((time - duration.Mean) / sigma);
            else if (duration.Mean > time) result = 1.0;
            if (duration.Mean <= duration.Max && duration.Max <= time) result = 0.0;
            if (duration.Min <= duration.Mean && duration.Min > time) result = 1.0;
            return result;
        }

        private bool IsTimeoutPathOfReceiveState() =>
            Parent != null && Parent.Parent != null && Parent.State != null
            && Parent.State.Kind == StateKind.Receive && Input != null && SimpleSimData.IsDurationTimeout(Input);

        // ------------------------------------------------------------------ the tree's times and chances

        public void RefreshOriginalReceiveChance()
        {
            if (ReceiveResponseObject == null) return;
            ReceiveResponseObject.RefreshChanceFromPaths();
            OriginalReceiveChance = ReceiveResponseObject.Chance;
            if (receiveUsesFirstSend && receiveCorrespondence != null)
            {
                OriginalReceiveChance *= receiveCorrespondence.ActivationChanceSeenFrom(Run.Name, null);
            }
        }

        public void TryToDetermineTreeDuration()
        {
            var sumOfReceiveChances = 0.0;
            var receiveTimeoutChance = 0.0;
            var receiveUserCancelChance = 0.0;
            var hasReceiveChild = false;
            PathTree? terminalChild = null;
            PathTree? timeoutChild = null;
            foreach (var c in Children.Values.ToList())
            {
                if (!c.Overall.Known) c.TryToDetermineTreeDuration();
                if (c.IsReceivePath())
                {
                    c.RefreshOriginalReceiveChance();
                    sumOfReceiveChances += c.OriginalReceiveChance;
                    receiveTimeoutChance = c.InputReceiveTimeoutChance;
                    receiveUserCancelChance = c.InputReceiveUserCancelChance;
                    hasReceiveChild = true;
                }
                if (c.Terminal) terminalChild = c;
                if (timeoutChild == null && c.Input != null && SimpleSimData.IsDurationTimeout(c.Input)) timeoutChild = c;
            }
            var useReceiveTimeout = hasReceiveChild && timeoutChild != null && Parent != null;
            var receiveTimeoutTime = 0.0;
            if (useReceiveTimeout)
            {
                receiveTimeoutChance = 0.0;
                receiveTimeoutTime = SimpleSimData.Timeout(timeoutChild!.Input!);
            }
            var remaining = (1 - receiveTimeoutChance) - receiveUserCancelChance;
            if (remaining < 0)
            {
                remaining = 0.0;
                if (Sim.ErrorReportRun)
                {
                    Run.Finding(Severity.Warning, State, "Warning: timeout and user cancel chances of state "
                        + State.Name + " add up to more than 100%");
                }
            }
            var sumInTime = 0.0;
            foreach (var c in Children.Values)
            {
                if (!c.IsReceivePath()) continue;
                if (sumOfReceiveChances > 0)
                {
                    if (terminalChild == null || sumOfReceiveChances > 1)
                    {
                        c.Chance = (c.OriginalReceiveChance / sumOfReceiveChances) * remaining;
                    }
                    else
                    {
                        c.Chance = c.OriginalReceiveChance * remaining;
                    }
                }
                else
                {
                    c.Chance = 0.0;
                    if (Sim.ErrorReportRun)
                    {
                        var label = State.Label ?? State.Name;
                        Run.Finding(Severity.Warning, State, "Warning: 0% chance for receiving after state: "
                            + $"{label}({State.Name})");
                    }
                }
                if (useReceiveTimeout)
                {
                    c.Chance *= 1 - ChanceOfExceeding(c.ResultingWaitingTime, receiveTimeoutTime);
                    sumInTime += c.Chance;
                }
            }
            if (terminalChild != null && hasReceiveChild)
            {
                terminalChild.Chance = sumOfReceiveChances < 1 ? (1 - sumOfReceiveChances) * remaining : 0.0;
            }
            if (useReceiveTimeout)
            {
                if (terminalChild != null) terminalChild.Chance = 0.0;
                timeoutChild!.Chance = JavaMath.Max(0, remaining - sumInTime);
            }

            if (Parent == null && !Run.WaitingUntilActivation.Known) DetermineWaitingUntilActivation();
            TryToDetermineDuration();
        }

        /// <summary>For the root: how long the subject waits for the message that starts it (a first send of another subject).</summary>
        private void DetermineWaitingUntilActivation()
        {
            var run = Run;
            if (State.Kind != StateKind.Receive)
            {
                run.WaitingUntilActivation.Known = true;
                return;
            }
            run.WaitingUntilActivation.Known = true;
            if (Children.Count == 0) return;
            var absolute = run.Settings.UseAbsoluteMinMax;
            run.PreviousSumOfIncomingFirstSendChances = run.SumOfIncomingFirstSendChances;
            run.SumOfIncomingFirstSendChances = 0.0;
            foreach (var c in Children.Values)
            {
                if (c.InputReceiveCorrespondence == null && c.IsReceivePath())
                {
                    c.InputReceiveCorrespondence = Sim.Subject(c.ResponseContextSubject);
                }
                if (c.InputReceiveCorrespondence != null) run.SumOfIncomingFirstSendChances += ActivationFactor(c);
            }
            if (run.SumOfIncomingFirstSendChances != run.PreviousSumOfIncomingFirstSendChances)
            {
                InvalidateSubjectsActivatedByMe();
            }
            var newSet = false;
            var first = true;
            var minMin = 0.0;
            var maxMax = 0.0;
            foreach (var c in Children.Values)
            {
                var correspondence = c.InputReceiveCorrespondence;
                if (correspondence == null) continue;
                var firstSend = correspondence.FirstSendObject(run.Name, c.ResponseContextMessage);
                if (!newSet)
                {
                    run.WaitingUntilActivationPrevious = run.WaitingUntilActivation;
                    run.WaitingUntilActivation = Distribution.KnownZero();
                    newSet = true;
                }
                if (firstSend != null)
                {
                    var factor = ActivationFactor(c);
                    c.Chance = run.SumOfIncomingFirstSendChances == 0 ? 1.0 : factor / run.SumOfIncomingFirstSendChances;
                    var d = firstSend.AverageDuration.Copy();
                    var transmission = Sim.TransmissionTime(c.ResponseContextMessage);
                    if (transmission != null) d.Add(transmission);
                    run.WaitingUntilActivation.AddAlternative(d, c.Chance);
                    if (absolute)
                    {
                        if (first)
                        {
                            minMin = d.Min;
                            maxMax = d.Max;
                            first = false;
                        }
                        else
                        {
                            minMin = JavaMath.Min(minMin, d.Min);
                            maxMax = JavaMath.Max(maxMax, d.Max);
                        }
                    }
                }
                else
                {
                    run.WaitingUntilActivation.Known = false;
                    if (Sim.ErrorReportRun)
                    {
                        if (c.ResponseContextMessage == "")
                        {
                            run.Finding(Severity.Error, State, $"initial receive state: {State.Name}"
                                + " - Missing receive Message Name.");
                        }
                        else
                        {
                            run.Finding(Severity.Warning, State, $"initial receive state: {State.Name}"
                                + $" - could not get a first send time from: {c.ResponseContextSubject} asking"
                                + $" for message: {c.ResponseContextMessage} (May not be send?)");
                        }
                    }
                }
            }
            if (absolute)
            {
                run.WaitingUntilActivation.Min = minMin;
                run.WaitingUntilActivation.Max = maxMax;
            }
            var changed = run.WaitingUntilActivationPrevious == null
                || run.WaitingUntilActivation.Mean != run.WaitingUntilActivationPrevious.Mean;
            if (changed) InvalidateSubjectsActivatedByMe();
            run.WaitingUntilActivation.Known = ActivationKnownForAllReceivePaths();
        }

        private bool ActivationKnownForAllReceivePaths()
        {
            var found = false;
            foreach (var c in Children.Values)
            {
                if (!c.IsReceivePath()) continue;
                found = true;
                var correspondence = c.InputReceiveCorrespondence;
                if (correspondence == null) return false;
                var firstSend = correspondence.FirstSendObject(Run.Name, c.ResponseContextMessage);
                if (firstSend == null) return false;
                if (!(correspondence.WaitingUntilActivation.Known && firstSend.AverageDuration.Known)) return false;
            }
            return found;
        }

        private double ActivationFactor(PathTree c)
        {
            var correspondence = c.InputReceiveCorrespondence!;
            var firstSend = correspondence.FirstSendObject(Run.Name, c.ResponseContextMessage);
            if (firstSend == null) return 0.0;
            if (correspondence.IsActivatedBy(Run.Name, null))
            {
                if (Sim.ErrorReportRun)
                {
                    Run.Finding(Severity.Note, State, $"Note: this subject and {correspondence.Name} are"
                        + " (possibly indirectly) initializing each other. This may be okay, but could also be"
                        + " an untraceable error and it makes tracing activation chances difficult.");
                }
                return correspondence.SumOfIncomingFirstSendChancesWithoutInfluenceFrom(Run.Name, null);
            }
            return firstSend.Chance * correspondence.SumOfIncomingFirstSendChances;
        }

        private void InvalidateSubjectsActivatedByMe()
        {
            foreach (var subjectName in Run.FirstSendPaths.Keys.ToList())
            {
                var other = Sim.Subject(subjectName);
                if (other != null && other.IsActivatedBy(Run.Name, null))
                {
                    other.WaitingUntilActivation.Known = false;
                    if (other.Root != null) other.Root.Overall.Known = false;
                }
            }
        }

        // ------------------------------------------------------------------ the state's times

        public void TryToDetermineDuration()
        {
            if (Overall.Known) return;
            var run = Run;
            var state = State;
            if (!InternalDuration.Known)
            {
                InternalDuration = SimpleSimData.StateDuration(state, run.Settings.SigmasForMinMax);
                InternalDuration.Known = true;
                InternalCost = SimpleSimData.CostPerExecution(state);
                VsmType = SimpleSimData.TimeCategory(state);
                CategoryKey = Sim.CategoryKeyOf(state);
                if (state.MacroBehavior != null)
                {
                    macroCalled = true;
                    macroRun = run.Macro(state.MacroBehavior, state, length);
                    if (macroRun != null)
                    {
                        if (macroRun.Root != null)
                        {
                            InternalDuration.Add(macroRun.Root.Overall);
                            InternalDuration.Known = macroRun.Root.Overall.Known;
                        }
                        else
                        {
                            InternalDuration.Known = false;
                        }
                    }
                }
                else if (state.Kind == StateKind.Macro && !macroCalled)
                {
                    run.Finding(Severity.Note, state, "Note: No corresponding Macro Behavior could be found in this model"
                        + " for call in state: " + Names.DescribeState(state) + " - this is normal for simple model check.");
                    macroCalled = true;
                }
                // an optional choice segment path may be skipped: mean and max stay, the minimum is 0
                if (IsInOptionalChoiceSegmentPath()) InternalDuration.Min = 0.0;
            }

            if (IsReceivePath())
            {
                if (!ResultingWaitingTime.Known) DetermineWaitingForMessage();
            }
            else
            {
                if (IsTimeoutPathOfReceiveState()) ResultingWaitingTime = Distribution.Exactly(SimpleSimData.Timeout(Input!));
                ResultingWaitingTime.Known = true;
            }
            GetDurationIncludingSubtrees();
        }

        /// <summary>The waiting time after a receive transition: from the sender's response, trigger or first-send paths.</summary>
        private void DetermineWaitingForMessage()
        {
            var run = Run;
            var subjectName = ResponseContextSubject;
            var receivedMessage = ResponseContextMessage;
            var correspondence = Sim.Subject(subjectName);
            var lastMessageSent = DetermineLastMessageSentTo(subjectName);
            if (correspondence == null)
            {
                if (Parent!.Parent != null)
                {
                    ResultingWaitingTime.Known = false;
                    if (Sim.ErrorReportRun)
                    {
                        run.Finding(Severity.Warning, Input, $"receive transition: {Input!.Name}"
                            + $" - could not find a corresponiding Subject: {subjectName}");
                    }
                }
                return;
            }
            var response = correspondence.ResponseObjectFor(run.Name, lastMessageSent, receivedMessage);
            var i = 1;
            while (response == null && i <= Simulation.MaximumResponseContextSkips)
            {
                lastMessageSent = DeterminePreviousToLastMessageSentTo(subjectName, i, 0);
                response = correspondence.ResponseObjectFor(run.Name, lastMessageSent, receivedMessage);
                i += 1;
            }
            UsedTriggerPath = false;
            if (response == null && ShouldUseTriggerSearch())
            {
                response = correspondence.FindTriggerSendObject(run.Name, run.Name, receivedMessage, null);
                if (response != null)
                {
                    UsedTriggerPath = true;
                    run.UsingTrigger = true;
                    if (response.AverageDuration.Known && response.AverageDuration.Mean < response.AverageDuration.Min)
                    {
                        response.AverageDuration.Known = false;
                    }
                }
            }
            var usedFirstSend = false;
            if (response == null)
            {
                response = correspondence.FirstSendObject(run.Name, receivedMessage);
                usedFirstSend = response != null;
            }
            if (response != null)
            {
                OriginalReceiveChance = response.Chance;
                ReceiveResponseObject = response;
                receiveUsesFirstSend = usedFirstSend;
                receiveCorrespondence = correspondence;
                if (usedFirstSend) OriginalReceiveChance *= correspondence.ActivationChanceSeenFrom(run.Name, null);
                var inquiry = Sim.TransmissionTime(lastMessageSent);
                var incoming = Sim.TransmissionTime(receivedMessage);
                var fromSendToReply = new Distribution();
                fromSendToReply.Add(inquiry ?? new Distribution());
                fromSendToReply.Add(response.AverageDuration);
                fromSendToReply.Add(incoming ?? new Distribution());
                var ownTime = Parent!.DetermineTimeToGetHere(correspondence, lastMessageSent, UsedTriggerPath, 0);
                ResultingWaitingTime = fromSendToReply.Minus(ownTime);
                ResultingWaitingTime.Known = response.AverageDuration.Known && ownTime.Known;
            }
            else
            {
                ResultingWaitingTime.Known = false;
                if (Sim.ErrorReportRun)
                {
                    if (receivedMessage == "")
                    {
                        run.Finding(Severity.Error, Input, $"receive transition: {Input!.Name} - Missing Message Name.");
                    }
                    else if (!ReferenceEquals(Parent!.State, run.StartState) && !IsGuardReceiveState(Parent.State))
                    {
                        if (lastMessageSent == "") lastMessageSent = DetermineLastMessageSentTo(subjectName);
                        run.Finding(Severity.Warning, Input, $"receive transition: {Input!.Name}"
                            + $" - could not get a response from: {subjectName} asking for message:"
                            + $" {receivedMessage} - in response to message: {lastMessageSent}");
                    }
                }
            }
        }

        private bool ShouldUseTriggerSearch()
        {
            for (var p = this; p != null; p = p.Parent)
            {
                if (p.State.Kind == StateKind.Send) return true;
            }
            return false;
        }

        public Distribution DetermineTimeToGetHere(SubjectRun correspondence, string lastMessageSent, bool considerTrigger, int depth)
        {
            // iterative walk up the tree (the Java and Python ports recurse to the parent): each node adds its own
            // part, then what the nodes before it add
            var parts = new List<Distribution>();
            Distribution? before = null;
            var node = this;
            var nodeDepth = depth;
            for (;;)
            {
                var result = new Distribution();
                result.Add(node.InternalDuration);
                result.Known = node.InternalDuration.Known;
                parts.Add(result);
                PathTree? next = null;
                if (considerTrigger)
                {
                    // with a trigger path only the time since the previous send counts (as in SiSi, not added up)
                    if (node.Parent != null && !node.IsSendPath()) next = node.Parent;
                    if (next == null) break;
                    // the parent's time is computed but not used: nothing to add
                    node = next;
                    nodeDepth++;
                    continue;
                }
                if (!(node.InquiryContextSubject == correspondence.Name && node.InquiryContextMessage == lastMessageSent))
                {
                    if (node.IsReceivePath() && node.ResponseContextSubject == correspondence.Name)
                    {
                        result.Add(node.ResultingWaitingTime);
                        if (result.Known) result.Known = node.ResultingWaitingTime.Known;
                    }
                    if (node.Parent != null)
                    {
                        next = node.Parent;
                    }
                    else if (nodeDepth > 0 && lastMessageSent == "")
                    {
                        result.Add(node.Run.WaitingUntilActivation);
                        if (result.Known) result.Known = node.Run.WaitingUntilActivation.Known;
                    }
                }
                if (next == null) break;
                node = next;
                nodeDepth++;
            }
            if (considerTrigger) return parts[0];
            // add up from the oldest node to this one, as the recursion does on its way back
            for (var k = parts.Count - 1; k >= 0; k--)
            {
                var result = parts[k];
                if (before != null)
                {
                    result.Add(before);
                    if (result.Known) result.Known = before.Known;
                }
                before = result;
            }
            return before!;
        }

        public string DetermineLastMessageSentTo(string subjectName)
        {
            for (var p = this; p != null; p = p.Parent)
            {
                if (p.InquiryContextSubject == subjectName) return p.InquiryContextMessage;
            }
            return "";
        }

        private string DeterminePreviousToLastMessageSentTo(string subjectName, int toSkip, int skipped)
        {
            for (var p = this; p != null; p = p.Parent)
            {
                if (p.InquiryContextSubject == subjectName)
                {
                    if (skipped < toSkip)
                    {
                        skipped += 1;
                        continue;
                    }
                    return p.InquiryContextMessage;
                }
                if (skipped > 0 && p.IsReceivePath() && p.ResponseContextSubject == subjectName) return "";
            }
            return "";
        }

        // ------------------------------------------------------------------ contexts

        public bool IsInADirectResponseContextFrom(string subjectName)
        {
            for (var p = this; p != null; p = p.Parent)
            {
                if (p.ResponseContextSubject == subjectName) return true;
                if (p.Parent == null || p.InquiryContextSubject == subjectName) return false;
            }
            return false;
        }

        public bool IsInAMultiResponseContextForSubject(string subjectName)
        {
            for (var p = this; p != null; p = p.Parent)
            {
                if (p.ResponseContextSubject == subjectName) return true;
            }
            return false;
        }

        public bool CurrentlyInInquiryContextFrom(string subjectName)
        {
            for (var p = this; p != null; p = p.Parent)
            {
                if (p.Parent == null) return false;
                if (p.InquiryContextSubject == subjectName) return true;
                if (p.ResponseContextSubject == subjectName) return false;
            }
            return false;
        }

        // ------------------------------------------------------------------ registering paths

        public void BacktraceAndRegisterResponseTime(ResponsePath? path, string receivingSubject, string responseMessage)
        {
            // iterative walk up the tree (the Python and Java ports recurse to the parent)
            var node = this;
            var mine = path;
            while (node != null)
            {
                if (mine == null)
                {
                    mine = new ResponsePath { PathDuration = node.InternalDuration.Copy() };
                    mine.PathDuration.Known = node.InternalDuration.Known;
                }
                else
                {
                    mine.PathDuration.Add(node.InternalDuration);
                    if (node.IsSendPath() && receivingSubject == node.ResponseContextSubject
                        && responseMessage == node.InquiryContextMessage)
                    {
                        return;
                    }
                }
                mine.Nodes.Add(node);
                mine.Chance = node.Chance * mine.Chance;
                if (!node.ResultingWaitingTime.Known) mine.PathDuration.Known = false;
                if (receivingSubject == node.ResponseContextSubject)
                {
                    mine.InquiryMessage = node.ResponseContextMessage;
                    mine.CorrespondenceSubject = node.ResponseContextSubject;
                    mine.ResponseMessage = responseMessage;
                    node.Run.AddResponsePath(mine);
                    return;
                }
                node = node.Parent;
            }
        }

        public void BacktraceAndRegisterFirstSendAndTriggerPath(ResponsePath? path, string receivingSubject, string message)
        {
            // iterative walk up the tree (the Python and Java ports recurse to the parent)
            var node = this;
            var mine = path;
            for (;;)
            {
                if (!node.InternalDuration.Known)
                {
                    node.InternalDuration = SimpleSimData.StateDuration(node.State, node.Run.Settings.SigmasForMinMax);
                    node.InternalDuration.Known = true;
                }
                if (mine == null)
                {
                    mine = new ResponsePath { PathDuration = node.InternalDuration.Copy() };
                    mine.PathDuration.Known = node.InternalDuration.Known;
                }
                else
                {
                    if (node.IsSendPath() && node.InquiryContextSubject == receivingSubject) return;
                    mine.PathDuration.Add(node.InternalDuration);
                }
                mine.Nodes.Add(node);
                mine.Chance = node.Chance * mine.Chance;
                if (!node.ResultingWaitingTime.Known) mine.PathDuration.Known = false;
                if (node.Parent == null)
                {
                    mine.TriggeredSubject = receivingSubject;
                    mine.ResponseMessage = message;
                    node.Run.AddFirstSendPath(mine);
                    return;
                }
                if (node.Parent.Parent != null && node.IsReceivePath()
                    && receivingSubject != node.ResponseContextSubject
                    && !node.CurrentlyInInquiryContextFrom(node.ResponseContextSubject)
                    && !mine.ContainsReceiveFrom(node.ResponseContextSubject)
                    && !mine.ContainsSendTo(node.ResponseContextSubject))
                {
                    var trigger = mine.Copy();
                    trigger.CorrespondenceSubject = node.ResponseContextSubject;
                    trigger.InquiryMessage = node.ResponseContextMessage;
                    trigger.TriggeredSubject = receivingSubject;
                    trigger.ResponseMessage = message;
                    node.Run.AddTriggerPath(trigger);
                }
                node = node.Parent;
            }
        }

        /// <summary>In the first round, paths that used a trigger time are recalculated.</summary>
        public bool SetPathsWithTriggerUsedToUnknown()
        {
            var result = false;
            foreach (var c in Children.Values)
            {
                if (!c.Terminal && c.SetPathsWithTriggerUsedToUnknown())
                {
                    result = true;
                    Overall.Known = false;
                }
            }
            if (UsedTriggerPath)
            {
                result = true;
                Overall.Known = false;
                ResultingWaitingTime.Known = false;
                InternalDuration.Known = false;
            }
            return result;
        }

        // ------------------------------------------------------------------ times including the subtrees

        public Distribution GetDurationIncludingSubtrees()
        {
            if (Overall.Known) return Overall;
            var absolute = Run.Settings.UseAbsoluteMinMax;
            var countsWaiting = Parent != null && Parent.Parent != null;
            var internal_ = InternalDuration;

            Overall = Distribution.KnownZero();
            OverallWaiting = Distribution.KnownZero();
            OverallBilled = Distribution.KnownZero();
            InternalBilled = Distribution.KnownZero();
            VsmMain = Distribution.KnownZero();
            VsmSecondary = Distribution.KnownZero();
            VsmWaiting = Distribution.KnownZero();
            Overall.Add(internal_);
            if (VsmType == SimpleSimData.VsmMain) VsmMain.Add(internal_);
            else if (VsmType == SimpleSimData.VsmSecondary) VsmSecondary.Add(internal_);
            else if (VsmType == SimpleSimData.VsmWaiting) VsmWaiting.Add(internal_);
            if (Parent != null)
            {
                if (countsWaiting)
                {
                    Overall.Add(ResultingWaitingTime);
                    OverallWaiting.Add(ResultingWaitingTime);
                }
                Overall.Known = Overall.Known && ResultingWaitingTime.Known;
            }

            // element categories: the time in this state (with its waiting time, as in the overall duration)
            CategoryDurations = new OrderedMap<string, Distribution>(StringComparer.Ordinal);
            ownCategoryDuration = null;
            if (CategoryKey != "")
            {
                ownCategoryDuration = Distribution.KnownZero();
                ownCategoryDuration.Add(internal_);
                if (countsWaiting) ownCategoryDuration.Add(ResultingWaitingTime);
                CategoryDurations.Set(CategoryKey, ownCategoryDuration.Copy());
            }

            var macroRoot = macroRun?.Root;
            var kind = State.Kind;
            if (kind == StateKind.Do || kind == StateKind.Send || kind == StateKind.Macro)
            {
                if (macroRoot == null)
                {
                    OverallBilled.Add(internal_);
                    InternalBilled.Add(internal_);
                }
                else
                {
                    var own = internal_.Copy();
                    own.Subtract(macroRoot.Overall);
                    InternalBilled.Add(macroRoot.OverallBilled);
                    InternalBilled.Add(own);
                    OverallBilled.Add(InternalBilled);
                }
            }
            else if (kind == StateKind.Receive)
            {
                DetermineInternalWaitingTime(absolute);
                var weight = JavaMath.Max(0, JavaMath.Min(1, SimpleSimData.Chance(State, SimpleSimData.BilledWaitingTime) ?? 0.0));
                if (Parent != null)
                {
                    OverallBilled.AddWeighted(InternalWaitingTime, weight);
                    InternalBilled.AddWeighted(InternalWaitingTime, weight);
                    VsmWaiting.AddWeighted(InternalWaitingTime, weight);
                }
                OverallBilled.AddWeighted(internal_, weight);
                InternalBilled.AddWeighted(internal_, weight);
            }

            OverallCost = CostDistribution.Of(InternalCost);
            if (macroRoot != null) OverallCost.Add(macroRoot.OverallCost);
            var internalMinCost = OverallCost.Min;
            var internalMaxCost = OverallCost.Max;

            double minMin = 0.0, maxMax = 0.0, minMinWait = 0.0, maxMaxWait = 0.0, minMinBilled = 0.0, maxMaxBilled = 0.0;
            double minMinCost = 0.0, maxMaxCost = 0.0;
            double minMinMain = 0.0, maxMaxMain = 0.0, minMinSecondary = 0.0, maxMaxSecondary = 0.0;
            double minMinVsmWait = 0.0, maxMaxVsmWait = 0.0;
            if (Children.Count > 0)
            {
                var first = true;
                Overall.BeginAlternatives();
                OverallWaiting.BeginAlternatives();
                OverallBilled.BeginAlternatives();
                VsmMain.BeginAlternatives();
                VsmSecondary.BeginAlternatives();
                VsmWaiting.BeginAlternatives();
                OverallCost.BeginAlternatives();
                foreach (var category in CategoryDurations.Values) category.BeginAlternatives();
                foreach (var c in Children.Values)
                {
                    var d = c.GetDurationIncludingSubtrees();
                    Overall.AddAlternative(d, c.Chance);
                    OverallWaiting.AddAlternative(c.OverallWaiting, c.Chance);
                    OverallBilled.AddAlternative(c.OverallBilled, c.Chance);
                    VsmMain.AddAlternative(c.VsmMain, c.Chance);
                    VsmSecondary.AddAlternative(c.VsmSecondary, c.Chance);
                    VsmWaiting.AddAlternative(c.VsmWaiting, c.Chance);
                    OverallCost.AddAlternative(c.OverallCost, c.Chance);
                    AddCategoryAlternativesOf(c);
                    if (absolute)
                    {
                        if (first)
                        {
                            minMin = d.Min; maxMax = d.Max;
                            minMinWait = c.OverallWaiting.Min; maxMaxWait = c.OverallWaiting.Max;
                            minMinBilled = c.OverallBilled.Min; maxMaxBilled = c.OverallBilled.Max;
                            minMinMain = c.VsmMain.Min; maxMaxMain = c.VsmMain.Max;
                            minMinSecondary = c.VsmSecondary.Min; maxMaxSecondary = c.VsmSecondary.Max;
                            minMinVsmWait = c.VsmWaiting.Min; maxMaxVsmWait = c.VsmWaiting.Max;
                            minMinCost = c.OverallCost.Min; maxMaxCost = c.OverallCost.Max;
                            first = false;
                        }
                        else
                        {
                            minMin = JavaMath.Min(minMin, d.Min); maxMax = JavaMath.Max(maxMax, d.Max);
                            minMinWait = JavaMath.Min(minMinWait, c.OverallWaiting.Min);
                            maxMaxWait = JavaMath.Max(maxMaxWait, c.OverallWaiting.Max);
                            minMinBilled = JavaMath.Min(minMinBilled, c.OverallBilled.Min);
                            maxMaxBilled = JavaMath.Max(maxMaxBilled, c.OverallBilled.Max);
                            minMinMain = JavaMath.Min(minMinMain, c.VsmMain.Min);
                            maxMaxMain = JavaMath.Max(maxMaxMain, c.VsmMain.Max);
                            minMinSecondary = JavaMath.Min(minMinSecondary, c.VsmSecondary.Min);
                            maxMaxSecondary = JavaMath.Max(maxMaxSecondary, c.VsmSecondary.Max);
                            minMinVsmWait = JavaMath.Min(minMinVsmWait, c.VsmWaiting.Min);
                            maxMaxVsmWait = JavaMath.Max(maxMaxVsmWait, c.VsmWaiting.Max);
                            minMinCost = JavaMath.Min(minMinCost, c.OverallCost.Min);
                            maxMaxCost = JavaMath.Max(maxMaxCost, c.OverallCost.Max);
                        }
                    }
                }
            }
            if (absolute)
            {
                var waiting = ResultingWaitingTime;
                if (countsWaiting)
                {
                    Overall.Min = minMin + internal_.Min + waiting.Min;
                    Overall.Max = maxMax + internal_.Max + waiting.Max;
                    OverallWaiting.Min = minMinWait + waiting.Min;
                    OverallWaiting.Max = maxMaxWait + waiting.Max;
                }
                else
                {
                    Overall.Min = minMin + internal_.Min;
                    Overall.Max = maxMax + internal_.Max;
                    OverallWaiting.Min = minMinWait;
                    OverallWaiting.Max = maxMaxWait;
                }
                OverallBilled.Min = minMinBilled + InternalBilled.Min;
                OverallBilled.Max = maxMaxBilled + InternalBilled.Max;
                // as in SiSi: only the VSM time of the state's own category gets absolute min/max
                if (VsmType == SimpleSimData.VsmMain)
                {
                    VsmMain.Min = minMinMain + internal_.Min;
                    VsmMain.Max = maxMaxMain + internal_.Max;
                }
                else if (VsmType == SimpleSimData.VsmSecondary)
                {
                    VsmSecondary.Min = minMinSecondary + internal_.Min;
                    VsmSecondary.Max = maxMaxSecondary + internal_.Max;
                }
                else if (VsmType == SimpleSimData.VsmWaiting)
                {
                    VsmWaiting.Min = minMinVsmWait + internal_.Min + waiting.Min;
                    VsmWaiting.Max = maxMaxVsmWait + internal_.Max + waiting.Max;
                }
                OverallCost.Min = minMinCost + internalMinCost;
                OverallCost.Max = maxMaxCost + internalMaxCost;
                if (Children.Count > 0) SetAbsoluteCategoryMinMax();
            }
            return Overall;
        }

        private void AddCategoryAlternativesOf(PathTree child)
        {
            foreach (var entry in child.CategoryDurations.Entries)
            {
                var mine = CategoryDurations.Get(entry.Key);
                if (mine == null)
                {
                    mine = Distribution.KnownZero();
                    mine.BeginAlternatives();
                    CategoryDurations.Set(entry.Key, mine);
                }
                mine.AddAlternative(entry.Value, child.Chance);
            }
        }

        private void SetAbsoluteCategoryMinMax()
        {
            foreach (var entry in CategoryDurations.Entries)
            {
                var first = true;
                var minMin = 0.0;
                var maxMax = 0.0;
                foreach (var c in Children.Values)
                {
                    var d = c.CategoryDurations.Get(entry.Key);
                    var childMin = d == null ? 0.0 : d.Min;
                    var childMax = d == null ? 0.0 : d.Max;
                    if (first)
                    {
                        minMin = childMin;
                        maxMax = childMax;
                        first = false;
                    }
                    else
                    {
                        minMin = JavaMath.Min(minMin, childMin);
                        maxMax = JavaMath.Max(maxMax, childMax);
                    }
                }
                if (entry.Key == CategoryKey && ownCategoryDuration != null)
                {
                    entry.Value.Min = minMin + ownCategoryDuration.Min;
                    entry.Value.Max = maxMax + ownCategoryDuration.Max;
                }
                else
                {
                    entry.Value.Min = minMin;
                    entry.Value.Max = maxMax;
                }
            }
        }

        private void DetermineInternalWaitingTime(bool absolute)
        {
            InternalWaitingTime = new Distribution();
            if (Parent == null || Children.Count == 0) return;
            var first = true;
            var minMin = 0.0;
            var maxMax = 0.0;
            foreach (var c in Children.Values)
            {
                InternalWaitingTime.AddAlternative(c.ResultingWaitingTime, c.Chance);
                if (absolute)
                {
                    if (first)
                    {
                        minMin = c.ResultingWaitingTime.Min;
                        maxMax = c.ResultingWaitingTime.Max;
                        first = false;
                    }
                    else
                    {
                        minMin = JavaMath.Min(minMin, c.ResultingWaitingTime.Min);
                        maxMax = JavaMath.Max(maxMax, c.ResultingWaitingTime.Max);
                    }
                }
            }
            if (absolute)
            {
                InternalWaitingTime.Min = minMin;
                InternalWaitingTime.Max = maxMax;
            }
        }

        // ------------------------------------------------------------------ end state chances

        public void SumUpChancesForPathsToEndState(double chanceSoFar, OrderedMap<StateSnapshot, double> result)
        {
            if (Terminal)
            {
                var key = Parent!.State;
                result.Set(key, result.TryGetValue(key, out var previous) ? previous + chanceSoFar * Chance : chanceSoFar * Chance);
                return;
            }
            foreach (var c in Children.Values) c.SumUpChancesForPathsToEndState(chanceSoFar * Chance, result);
        }

        public int MaxDepth()
        {
            if (Terminal) return 0;
            var deepest = 0;
            foreach (var c in Children.Values) deepest = Math.Max(deepest, c.MaxDepth());
            return 1 + deepest;
        }

        public int Size()
        {
            var n = 1;
            foreach (var c in Children.Values) n += c.Size();
            return n;
        }

        /// <summary>Upper tail P(Z &gt; x) of the standard normal distribution (Abramowitz/Stegun 26.2.17), as in SiSi.</summary>
        public static double NormalUpperTailChance(double x)
        {
            var absX = Math.Abs(x);
            var result = 0.0;
            if (absX < 37)
            {
                var t = 1 / (1 + 0.2316419 * absX);
                var polynomial = 1.330274429;
                polynomial = -1.821255978 + t * polynomial;
                polynomial = 1.781477937 + t * polynomial;
                polynomial = -0.356563782 + t * polynomial;
                polynomial = 0.31938153 + t * polynomial;
                polynomial = t * polynomial;
                var density = Math.Exp(-absX * absX / 2) / Math.Sqrt(2 * 3.14159265358979);
                result = density * polynomial;
            }
            return x < 0 ? 1 - result : result;
        }

        /// <summary>The choice segment path a state is directly inside, if any.</summary>
        private static StateSnapshot? ChoicePathOf(StateSnapshot s)
        {
            var c = s.ContainingState;
            return c != null && c.Kind == StateKind.ChoiceSegmentPath ? c : null;
        }

        /// <summary>The paths of a choice segment, in IRI order (an export does not keep Visio's list order).</summary>
        private static List<StateSnapshot> ChoicePaths(StateSnapshot segment) =>
            segment.InnerStates.Where(p => p.Kind == StateKind.ChoiceSegmentPath).ToList();

        private static StateSnapshot? NextChoicePath(StateSnapshot path)
        {
            var segment = path.ContainingState;
            if (segment == null) return null;
            var paths = ChoicePaths(segment);
            var i = paths.IndexOf(path);
            return i >= 0 && i < paths.Count - 1 ? paths[i + 1] : null;
        }

        /// <summary>Guard receive states are not classical waiting states.</summary>
        private static bool IsGuardReceiveState(StateSnapshot s) =>
            s.TypeIris.Any(t => t.EndsWith("GuardReceiveState", StringComparison.Ordinal));
    }
}
