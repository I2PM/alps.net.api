using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Alps.Api.Sisi
{
    /// <summary>
    /// SiSi's view of one subject (or macro behavior): its path tree, the response, first-send and trigger paths it
    /// offers to the others, its waiting time until it is activated, and its results. Subjects and messages are matched
    /// by label, as in SiSi.
    /// </summary>
    internal class SubjectRun
    {
        public readonly SiSiSettings Settings;
        public PathTree? Root;
        public bool RootValid;
        /// <summary>The paths exceeded the limits (see <see cref="SiSiSettings.MaxPathSteps"/>): not simulated, and reported as such.</summary>
        private bool tooManyPaths;
        public StateSnapshot? StartState;
        public readonly List<SubjectRun> ExtendingSubjects = new List<SubjectRun>();
        private readonly List<StateSnapshot> entryStateExtensions = new List<StateSnapshot>();
        private readonly List<PathTree> additionalEntryPaths = new List<PathTree>();
        /// <summary>By correspondence subject, inquiry message and response message.</summary>
        public readonly OrderedMap<string, OrderedMap<string, OrderedMap<string, ResponseObject>>> ResponseObjects =
            new OrderedMap<string, OrderedMap<string, OrderedMap<string, ResponseObject>>>(StringComparer.Ordinal);
        /// <summary>By receiver and message.</summary>
        public readonly OrderedMap<string, OrderedMap<string, ResponseObject>> FirstSendPaths =
            new OrderedMap<string, OrderedMap<string, ResponseObject>>(StringComparer.Ordinal);
        /// <summary>By correspondence subject, inquiry message, triggered subject and message.</summary>
        public readonly OrderedMap<string, OrderedMap<string, OrderedMap<string, OrderedMap<string, ResponseObject>>>> TriggerPaths =
            new OrderedMap<string, OrderedMap<string, OrderedMap<string, OrderedMap<string, ResponseObject>>>>(StringComparer.Ordinal);
        public Distribution WaitingUntilActivation = new Distribution();
        public Distribution? WaitingUntilActivationPrevious;
        public double SumOfIncomingFirstSendChances = 1.0;
        public double PreviousSumOfIncomingFirstSendChances;
        public bool UsingTrigger;
        private readonly Dictionary<string, bool> activatedByCache = new Dictionary<string, bool>(StringComparer.Ordinal);
        public bool RuntimeClear;
        private bool responsesClear;
        private bool firstSendsClear;
        private bool triggersClear;
        public readonly OrderedSet<string> MessagesSentInSbd = new OrderedSet<string>(StringComparer.Ordinal);
        public readonly OrderedSet<string> MessagesReceivedInSbd = new OrderedSet<string>(StringComparer.Ordinal);
        public readonly OrderedSet<string> StatesInTree = new OrderedSet<string>(StringComparer.Ordinal);
        private readonly OrderedSet<string> visitedTransitions = new OrderedSet<string>(StringComparer.Ordinal);
        public readonly OrderedMap<StateSnapshot, double> EndStateChances = new OrderedMap<StateSnapshot, double>();
        public Distribution ActiveDuration = new Distribution();
        public Distribution InactiveDuration = new Distribution();
        public Distribution BilledDuration = new Distribution();
        public CostDistribution CostPerExecution = new CostDistribution();

        public readonly string Name;
        public readonly string Iri;
        public readonly SubjectSnapshot? Subject;
        public readonly SubjectBehaviorSnapshot? Behavior;
        public readonly bool IsInterface;
        public readonly Simulation Simulation;

        public SubjectRun(string name, string iri, SubjectSnapshot? subject, SubjectBehaviorSnapshot? behavior, bool isInterface,
            Simulation simulation)
        {
            Name = name;
            Iri = iri;
            Subject = subject;
            Behavior = behavior;
            IsInterface = isInterface;
            Simulation = simulation;
            Settings = simulation.Settings;
        }

        // ------------------------------------------------------------------ setting up

        public void InitializeSubject()
        {
            if (Behavior == null)
            {
                Finding(Severity.Warning, null, $"Warning! No SBD page found for subject: {Name}");
                return;
            }
            StartState = FindStartState();
            if (StartState == null)
            {
                Finding(Severity.Warning, null, $"Warning! No Start State found in SBD of: {Name}");
                return;
            }
            try
            {
                BuildPaths(StartState);
            }
            catch (Simulation.TooManyPathsException e)
            {
                tooManyPaths = true;
                Root = null;
                RootValid = false;
                additionalEntryPaths.Clear();
                ResponseObjects.Clear();
                FirstSendPaths.Clear();
                TriggerPaths.Clear();
                Finding(Severity.Error, null, $"The behavior of {Name} is not simulated: {e.Message}."
                    + " Fewer choices in a row, or a smaller recursion depth, reduce the paths.");
                return;
            }
            CompareMessagesSentInSidAndSbd();
            TryToCalculateAllResponsePaths();
            TryToCalculateAllFirstSendPaths();
            TryToCalculateAllTriggerPaths(null);
        }

        private void BuildPaths(StateSnapshot start)
        {
            Root = PathTree.NewRoot(this, start);
            RootValid = Root.Initialize();
            if (!RootValid)
            {
                Finding(Severity.Error, null, $"Could not find a route to an end state in SBD of: {Name}");
                responsesClear = false;
                firstSendsClear = false;
                triggersClear = false;
                RuntimeClear = false;
            }
            CreateAdditionalEntryPaths();
        }

        private StateSnapshot? FindStartState()
        {
            var behavior = Behavior!;
            var initial = behavior.InitialState;
            if (initial != null) return initial;
            if (Subject != null && Subject.Kind == SubjectKind.Extension)
            {
                foreach (var s in behavior.States)
                {
                    if (s.Kind == StateKind.Reference && s.OutgoingTransitions.Count > 0) entryStateExtensions.Add(s);
                }
                if (entryStateExtensions.Count > 0) return entryStateExtensions[0];
            }
            foreach (var s in behavior.States)
            {
                if (s.Kind == StateKind.Reference && s.IncomingTransitions.Count > 0) return s;
            }
            return null;
        }

        private void CreateAdditionalEntryPaths()
        {
            foreach (var entry in entryStateExtensions)
            {
                if (!ReferenceEquals(entry, StartState))
                {
                    var path = PathTree.NewRoot(this, entry);
                    path.CheckOnly = true;
                    path.Initialize();
                    additionalEntryPaths.Add(path);
                }
                StatesInTree.Add(entry.Iri);
            }
        }

        /// <summary>Interface subjects: no behavior; their answers come from the SimpleSim response definitions, if any.</summary>
        public void InitializeInterface()
        {
            RuntimeClear = true;
            responsesClear = true;
            firstSendsClear = true;
            triggersClear = true;
            if (Subject == null) return;
            var xmlText = Subject.Value(SimpleSimData.InterfaceResponses);
            if (xmlText == null || IsBlank(xmlText)) return;
            XmlNode root;
            try
            {
                if (xmlText.ToUpperInvariant().IndexOf("<!DOCTYPE", StringComparison.Ordinal) >= 0) throw new FormatException("DOCTYPE is disallowed");
                root = MiniXml.Parse(xmlText);
            }
            catch (Exception e)
            {
                Finding(Severity.Warning, null, $"Warning! Interface subject: {Name} - its response"
                    + $" definition cannot be read: {e.Message}");
                return;
            }
            if (root.LocalName != "responseObjects") return;
            foreach (var entry in root.Elements())
            {
                var values = entry.Elements().Select(field => JavaMath.Trim(field.Text())).ToList();
                var complete = values.Count >= 8;
                var mean = complete ? NumberOf(values[3]) : null;
                var deviation = complete ? NumberOf(values[4]) : null;
                var chance = complete ? NumberOf(values[7]) : null;
                if (mean == null || deviation == null || chance == null)
                {
                    Finding(Severity.Warning, null, $"Warning! Interface subject: {Name} - skipped incomplete"
                        + $" or non-numeric response definition: {string.Join(", ", values)}");
                    continue;
                }
                var d = new Distribution
                {
                    Mean = JavaMath.Max(0, mean.Value),
                    StandardDeviation = deviation.Value,
                };
                var min = NumberOf(values[5]);
                var max = NumberOf(values[6]);
                d.Min = min == null ? d.Mean : JavaMath.Min(min.Value, d.Mean);
                d.Max = max == null ? d.Mean : JavaMath.Max(max.Value, d.Mean);
                d.Known = true;
                var byMessage = ResponseObjects.GetOrAdd(values[0], NewByInquiry).GetOrAdd(values[1], NewByMessage);
                if (byMessage.ContainsKey(values[2]))
                {
                    Finding(Severity.Warning, null, $"Warning! Found Double Defintion for Response to: {values[0]}"
                        + $"'s message: {values[1]} with message: {values[2]}");
                    continue;
                }
                var r = new ResponseObject(ResponseType.Response, Simulation)
                {
                    Chance = chance.Value,
                    AverageDuration = d,
                    CorrespondenceSubject = values[0],
                    InquiryMessage = values[1],
                    ResponseMessage = values[2],
                };
                byMessage.Set(values[2], r);
            }
        }

        /// <summary>Whether a text is empty after JavaScript's trim (white space, line terminators and U+FEFF).</summary>
        private static bool IsBlank(string s) => s.All(c => char.IsWhiteSpace(c) || c == (char)0xFEFF);

        private static OrderedMap<string, OrderedMap<string, ResponseObject>> NewByInquiry() =>
            new OrderedMap<string, OrderedMap<string, ResponseObject>>(StringComparer.Ordinal);

        private static OrderedMap<string, ResponseObject> NewByMessage() => new OrderedMap<string, ResponseObject>(StringComparer.Ordinal);

        private void CompareMessagesSentInSidAndSbd()
        {
            if (Subject == null) return;
            var sentInSid = new OrderedSet<string>(Subject.OutgoingMessageExchanges.Where(x => x.MessageType != null)
                .Select(x => Names.NameOf(x.MessageType)), StringComparer.Ordinal);
            var receivedInSid = new OrderedSet<string>(Subject.IncomingMessageExchanges.Where(x => x.MessageType != null)
                .Select(x => Names.NameOf(x.MessageType)), StringComparer.Ordinal);
            var sentInSbd = new HashSet<string>(MessagesSentInSbd, StringComparer.Ordinal);
            var receivedInSbd = new HashSet<string>(MessagesReceivedInSbd, StringComparer.Ordinal);
            CollectMessages(Behavior, sentInSbd, receivedInSbd, new HashSet<SubjectRun>());
            foreach (var m in sentInSid)
            {
                if (!sentInSbd.Contains(m))
                {
                    Finding(Severity.Warning, null, $"The message > {m} < is defined to be send in the SID but never"
                        + " send in SBD");
                }
            }
            foreach (var m in receivedInSid)
            {
                if (!receivedInSbd.Contains(m))
                {
                    Finding(Severity.Warning, null, $"The message > {m} < is defined to be received in the SID but"
                        + " never received in SBD");
                }
            }
        }

        /// <summary>
        /// The messages sent and received in the behaviors of this subject except the simulated one (guards and macros, for
        /// example) and in those of the subjects extending it, read from the model: they may not be simulated yet, or never.
        /// </summary>
        private void CollectMessages(SubjectBehaviorSnapshot? simulated, HashSet<string> sent, HashSet<string> received, HashSet<SubjectRun> seen)
        {
            if (!seen.Add(this)) return;
            foreach (var b in Subject!.Behaviors)
            {
                if (ReferenceEquals(b, simulated)) continue;
                foreach (var t in b.Transitions)
                {
                    if (t.IsSend) sent.Add(Names.NameOf(t.MessageType));
                    if (t.IsReceive) received.Add(Names.NameOf(t.MessageType));
                }
            }
            foreach (var e in ExtendingSubjects) e.CollectMessages(null, sent, received, seen);
        }

        // ------------------------------------------------------------------ registering paths

        public void AddResponsePath(ResponsePath p)
        {
            var byMessage = ResponseObjects.GetOrAdd(p.CorrespondenceSubject, NewByInquiry).GetOrAdd(p.InquiryMessage, NewByMessage);
            var r = byMessage.Get(p.ResponseMessage);
            if (r == null)
            {
                r = new ResponseObject(ResponseType.Response, Simulation)
                {
                    CorrespondenceSubject = p.CorrespondenceSubject,
                    InquiryMessage = p.InquiryMessage,
                    ResponseMessage = p.ResponseMessage,
                };
                byMessage.Set(p.ResponseMessage, r);
            }
            r.AddPathIfNew(p);
        }

        public void AddFirstSendPath(ResponsePath p)
        {
            var byMessage = FirstSendPaths.GetOrAdd(p.TriggeredSubject, NewByMessage);
            var r = byMessage.Get(p.ResponseMessage);
            if (r == null)
            {
                r = new ResponseObject(ResponseType.FirstSend, Simulation)
                {
                    TargetSubject = p.TriggeredSubject,
                    ResponseMessage = p.ResponseMessage,
                };
                byMessage.Set(p.ResponseMessage, r);
            }
            r.AddPathIfNew(p);
        }

        public void AddTriggerPath(ResponsePath p)
        {
            var byInquiry = TriggerPaths.GetOrAdd(p.CorrespondenceSubject,
                () => new OrderedMap<string, OrderedMap<string, OrderedMap<string, ResponseObject>>>(StringComparer.Ordinal));
            var byTriggered = byInquiry.GetOrAdd(p.InquiryMessage, NewByInquiry);
            var byMessage = byTriggered.GetOrAdd(p.TriggeredSubject, NewByMessage);
            var r = byMessage.Get(p.ResponseMessage);
            if (r == null)
            {
                r = new ResponseObject(ResponseType.Trigger, Simulation)
                {
                    CorrespondenceSubject = p.CorrespondenceSubject,
                    TargetSubject = p.TriggeredSubject,
                    InquiryMessage = p.InquiryMessage,
                    ResponseMessage = p.ResponseMessage,
                };
                byMessage.Set(p.ResponseMessage, r);
            }
            r.AddPathIfNew(p);
        }

        // ------------------------------------------------------------------ what this subject answers

        /// <remarks><paramref name="asked"/>: the subjects asked already, as subjects can extend each other in a circle.</remarks>
        public ResponseObject? ResponseObjectFor(string sender, string inquiry, string response, HashSet<SubjectRun>? asked = null)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            (asked ??= new HashSet<SubjectRun>()).Add(this);
            ResponseObject? found = null;
            var bySubject = ResponseObjects.Get(sender);
            if (bySubject != null)
            {
                var byInquiry = bySubject.Get(inquiry);
                if (byInquiry != null) found = byInquiry.Get(response);
            }
            else
            {
                foreach (var e in ExtendingSubjects)
                {
                    if (asked.Contains(e)) continue;
                    found = e.ResponseObjectFor(sender, inquiry, response, asked);
                    if (found != null) break;
                }
            }
            found?.RefreshChanceFromPaths();
            if (found == null && IsInterface)
            {
                found = new ResponseObject(ResponseType.Response, Simulation)
                {
                    AverageDuration = Distribution.KnownZero(), // SiSi's default response time of interfaces: 0
                    Chance = 1.0,
                    InquiryMessage = inquiry,
                    ResponseMessage = response,
                    CorrespondenceSubject = sender,
                };
            }
            return found;
        }

        /// <remarks><paramref name="asked"/>: the subjects asked already, as subjects can extend each other in a circle.</remarks>
        public ResponseObject? FirstSendObject(string receiver, string message, HashSet<SubjectRun>? asked = null)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            (asked ??= new HashSet<SubjectRun>()).Add(this);
            ResponseObject? result = null;
            var byMessage = FirstSendPaths.Get(receiver);
            if (byMessage != null)
            {
                result = byMessage.Get(message);
            }
            else if (IsInterface)
            {
                result = new ResponseObject(ResponseType.FirstSend, Simulation) { TargetSubject = receiver, ResponseMessage = message };
            }
            else
            {
                foreach (var e in ExtendingSubjects)
                {
                    if (asked.Contains(e)) continue;
                    result = e.FirstSendObject(receiver, message, asked);
                    if (result != null) break;
                }
            }
            result?.RefreshChanceFromPaths();
            return result;
        }

        public ResponseObject? FindTriggerSendObject(string originalTrigger, string subjectAskingMe, string message, List<SubjectRun>? askedInPath)
        {
            if (askedInPath == null)
            {
                askedInPath = new List<SubjectRun>();
            }
            else
            {
                if (originalTrigger == Name) return null;
                if (askedInPath.Any(s => s.Name == Name)) return null;
            }
            askedInPath.Add(this);
            ResponseObject? own = null;
            ResponseObject? incoming = null;
            foreach (var bySubjectEntry in TriggerPaths.Entries)
            {
                foreach (var byInquiryEntry in bySubjectEntry.Value.Entries)
                {
                    var byTriggered = byInquiryEntry.Value.Get(subjectAskingMe);
                    if (byTriggered == null || !byTriggered.ContainsKey(message)) continue;
                    var trigger = byTriggered.Get(message)!;
                    if (bySubjectEntry.Key == originalTrigger)
                    {
                        own ??= Summing();
                        trigger.TryToCalculateChanceAndTime();
                        own.IntegrateAsAlternative(trigger);
                    }
                    else
                    {
                        var other = Simulation.Subject(bySubjectEntry.Key);
                        if (other == null) continue;
                        var further = other.FindTriggerSendObject(originalTrigger, Name, byInquiryEntry.Key, new List<SubjectRun>(askedInPath));
                        if (further != null)
                        {
                            further.SetAllPathsToUnknownDuration();
                            further.TryToCalculateChanceAndTime();
                            own ??= Summing();
                            trigger.TryToCalculateChanceAndTime();
                            own.IntegrateAsAlternative(trigger);
                            incoming ??= Summing();
                            incoming.IntegrateAsAlternative(further);
                        }
                    }
                }
            }
            var result = own;
            if (incoming != null)
            {
                if (result == null) result = incoming;
                else result.IntegrateInSequence(incoming);
            }
            ReportTriggerChanceAbove100(own, subjectAskingMe, message);
            ReportTriggerChanceAbove100(incoming, subjectAskingMe, message);
            return result;
        }

        private ResponseObject Summing()
        {
            var r = new ResponseObject(ResponseType.Trigger, Simulation);
            r.AverageDuration.Known = true;
            return r;
        }

        private void ReportTriggerChanceAbove100(ResponseObject? summing, string receiver, string message)
        {
            if (summing == null || summing.UncappedChanceSum <= 1.000001) return;
            Finding(Severity.Warning, null, $"Warning: the trigger paths in {Name} that lead to the message >"
                + $" {message} < to {receiver} add up to {JavaMath.Fixed(summing.UncappedChanceSum * 100, 1)}%. They are"
                + " treated as alternatives and capped at 100% - check whether the paths really exclude each other"
                + " and whether their chances are right.");
        }

        // ------------------------------------------------------------------ activation

        public double SumOfIncomingFirstSendChancesWithoutInfluenceFrom(string subjectName, List<SubjectRun>? checkedRuns)
        {
            if (subjectName == Name) return 0.0;
            if (checkedRuns == null) checkedRuns = new List<SubjectRun>();
            else if (checkedRuns.Any(s => s.Name == Name)) return 0.0;
            checkedRuns.Add(this);
            var result = 0.0;
            if (Root != null && Root.State != null)
            {
                if (Root.State.Kind == StateKind.Receive)
                {
                    foreach (var c in Root.Children.Values)
                    {
                        if (c.ResponseContextSubject == subjectName) continue;
                        var correspondence = Simulation.Subject(c.ResponseContextSubject);
                        if (correspondence == null) continue;
                        var firstSend = correspondence.FirstSendObject(Name, c.ResponseContextMessage);
                        if (firstSend != null)
                        {
                            result += firstSend.Chance
                                * correspondence.SumOfIncomingFirstSendChancesWithoutInfluenceFrom(subjectName, checkedRuns);
                        }
                    }
                }
                else
                {
                    result = 1.0;
                }
            }
            return result;
        }

        /// <summary>The chance that this subject is activated at all, seen from a subject waiting for it.</summary>
        public double ActivationChanceSeenFrom(string waitingSubject, List<SubjectRun>? checkedRuns)
        {
            if (waitingSubject == Name || Root == null || Root.State == null || Root.State.Kind != StateKind.Receive)
            {
                return 1.0;
            }
            if (checkedRuns == null) checkedRuns = new List<SubjectRun>();
            else if (checkedRuns.Any(s => s.Name == Name)) return 0.0;
            checkedRuns.Add(this);
            var result = 0.0;
            foreach (var c in Root.Children.Values)
            {
                if (!c.IsReceivePath()) continue;
                if (c.ResponseContextSubject == waitingSubject)
                {
                    result += 1;
                }
                else
                {
                    var sender = Simulation.Subject(c.ResponseContextSubject);
                    if (sender == null) continue;
                    var firstSend = sender.FirstSendObject(Name, c.ResponseContextMessage);
                    if (firstSend != null) result += firstSend.Chance * sender.ActivationChanceSeenFrom(waitingSubject, new List<SubjectRun>(checkedRuns));
                }
            }
            return JavaMath.Min(1, result);
        }

        public bool IsActivatedBy(string subjectName, List<SubjectRun>? checkedRuns)
        {
            if (activatedByCache.TryGetValue(subjectName, out var cached)) return cached;
            RuntimeHelpers.EnsureSufficientExecutionStack();
            var result = false;
            if (Root != null && Root.State != null && Root.State.Kind == StateKind.Receive)
            {
                var go = true;
                if (checkedRuns == null) checkedRuns = new List<SubjectRun>();
                else if (checkedRuns.Any(s => s.Name == Name)) go = false;
                if (go)
                {
                    checkedRuns.Add(this);
                    foreach (var c in Root.Children.Values)
                    {
                        if (!c.IsReceivePath()) continue;
                        if (c.ResponseContextSubject == subjectName)
                        {
                            result = true;
                            if (!activatedByCache.ContainsKey(subjectName)) activatedByCache[subjectName] = true;
                            break;
                        }
                        if (c.InputReceiveCorrespondence != null && c.InputReceiveCorrespondence.IsActivatedBy(subjectName, checkedRuns))
                        {
                            result = true;
                            if (!activatedByCache.ContainsKey(subjectName)) activatedByCache[subjectName] = true;
                            break;
                        }
                    }
                }
            }
            if (!activatedByCache.ContainsKey(subjectName)) activatedByCache[subjectName] = false;
            return result;
        }

        // ------------------------------------------------------------------ calculating

        public void TryToCalculateAllPaths() => Root?.TryToDetermineTreeDuration();

        public void TryToCalculateAllResponsePaths()
        {
            foreach (var bySubject in ResponseObjects.Values.ToList())
            {
                foreach (var byInquiry in bySubject.Values.ToList())
                {
                    foreach (var r in byInquiry.Values.ToList()) r.TryToCalculateChanceAndTime();
                }
            }
        }

        public void TryToCalculateAllFirstSendPaths()
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            foreach (var byReceiver in FirstSendPaths.Values.ToList())
            {
                foreach (var r in byReceiver.Values.ToList())
                {
                    var previous = r.AverageDuration.Mean;
                    r.TryToCalculateChanceAndTime();
                    if (!previous.Equals(r.AverageDuration.Mean)) // Equals: NaN stays NaN, or two subjects would call each other forever
                    {
                        var target = Simulation.Subject(r.TargetSubject);
                        if (target != null && !ReferenceEquals(target, this))
                        {
                            target.WaitingUntilActivation.Known = false;
                            target.TryToCalculateAllFirstSendPaths();
                        }
                    }
                }
            }
        }

        public void TryToCalculateAllTriggerPaths(List<string>? triggeredSubjects)
        {
            if (triggeredSubjects != null && triggeredSubjects.Contains(Name)) return;
            RuntimeHelpers.EnsureSufficientExecutionStack();
            foreach (var bySubject in TriggerPaths.Values.ToList())
            {
                foreach (var byInquiry in bySubject.Values.ToList())
                {
                    foreach (var byTriggered in byInquiry.Values.ToList())
                    {
                        foreach (var r in byTriggered.Values.ToList())
                        {
                            var previous = r.AverageDuration.Mean;
                            r.TryToCalculateChanceAndTime();
                            if (previous != r.AverageDuration.Mean)
                            {
                                var target = Simulation.Subject(r.TargetSubject);
                                if (target != null && target.UsingTrigger)
                                {
                                    triggeredSubjects ??= new List<string>();
                                    triggeredSubjects.Add(Name);
                                    target.TryToCalculateAllTriggerPaths(triggeredSubjects);
                                }
                            }
                        }
                    }
                }
            }
        }

        public bool ActiveDurationKnown()
        {
            if (RuntimeClear) return true;
            if (Root != null && RootValid)
            {
                RuntimeClear = Root.Overall.Known;
                return RuntimeClear;
            }
            return false;
        }

        public bool AllTriggerPathsKnown()
        {
            if (IsInterface) triggersClear = true;
            if (triggersClear) return true;
            foreach (var bySubject in TriggerPaths.Values)
            {
                foreach (var byInquiry in bySubject.Values)
                {
                    foreach (var byTriggered in byInquiry.Values)
                    {
                        foreach (var r in byTriggered.Values)
                        {
                            if (!r.AverageDuration.Known)
                            {
                                triggersClear = false;
                                return false;
                            }
                        }
                    }
                }
            }
            triggersClear = true;
            return true;
        }

        public bool AllResponsePathsKnown()
        {
            if (IsInterface) responsesClear = true;
            if (responsesClear) return true;
            foreach (var bySubject in ResponseObjects.Values)
            {
                foreach (var byInquiry in bySubject.Values)
                {
                    foreach (var r in byInquiry.Values)
                    {
                        if (!r.AverageDuration.Known) return false;
                    }
                }
            }
            responsesClear = true;
            return true;
        }

        public bool AllFirstSendPathsKnown()
        {
            if (firstSendsClear) return true;
            foreach (var byReceiver in FirstSendPaths.Values)
            {
                foreach (var r in byReceiver.Values)
                {
                    if (!r.AverageDuration.Known) return false;
                }
            }
            return true;
        }

        // ------------------------------------------------------------------ results and the remaining checks

        public void CalculateActiveDuration()
        {
            if (Root != null && RootValid)
            {
                ActiveDuration = Root.GetDurationIncludingSubtrees();
                InactiveDuration = Root.OverallWaiting;
                BilledDuration = Root.OverallBilled;
                CostPerExecution = Root.OverallCost;
                Root.SumUpChancesForPathsToEndState(1.0, EndStateChances);
                ReportEndStateChances();
            }
        }

        private void ReportEndStateChances()
        {
            var total = 0.0;
            foreach (var entry in EndStateChances.Entries)
            {
                total += entry.Value;
                if (entry.Value <= 0)
                {
                    var label = entry.Key.Label ?? entry.Key.Name;
                    Finding(Severity.Warning, entry.Key, $"Warning: 0% chance to reach end state: {label}(ID:"
                        + $" {entry.Key.Name}). -> Possible errors in process model!");
                }
            }
            if (total < Settings.WarningLevelForPathChances)
            {
                Finding(Severity.Note, null, $"Note: Sum of chances to reach an end states in subject {Name}"
                    + $" is: {JavaMath.DoubleToString(total)} . -> This could be an indicator for errors if the behavior"
                    + " is linear (should be close to 1,0) . However, if your behavior is cyclic, this is"
                    + " relatively normal.");
            }
        }

        /// <summary>Every state and transition should lie on a valid path; group states are containers and do not count.</summary>
        public void CheckAllStatesAndTransitionsInAPath()
        {
            if (Behavior == null || tooManyPaths) return;
            var inTree = new HashSet<string>(visitedTransitions.Concat(StatesInTree), StringComparer.Ordinal);
            foreach (var p in additionalEntryPaths) CollectStates(p, inTree);
            foreach (var s in Behavior.States)
            {
                if (s.Kind != StateKind.Group && !inTree.Contains(s.Iri))
                {
                    Finding(Severity.Warning, s, "shape: " + Names.DescribeState(s).Substring("state: ".Length) + " not in a valid path ");
                }
            }
            foreach (var t in Behavior.Transitions)
            {
                if (!inTree.Contains(t.Iri)) Finding(Severity.Warning, t, "shape: " + Names.DescribeTransition(t) + " not in a valid path ");
            }
        }

        private static void CollectStates(PathTree p, HashSet<string> into)
        {
            if (p.State != null && p.Children.Count > 0) into.Add(p.State.Iri);
            foreach (var c in p.Children.Values) CollectStates(c, into);
        }

        public bool FirstVisit(ElementSnapshot transition) => visitedTransitions.Add(transition.Iri);

        public void Finding(Severity severity, ElementSnapshot? element, string message) =>
            Simulation.Report(severity, Name, element == null ? Iri : element.Iri, message);

        public SubjectRun? Macro(SubjectBehaviorSnapshot macroBehavior, StateSnapshot caller, int pathLength) =>
            Simulation.Macro(macroBehavior, this, caller, pathLength);

        public SubjectResult Result()
        {
            var chances = new OrderedReadOnlyDictionary<double>(EndStateChances.Entries
                .Select(e => new KeyValuePair<string, double>(e.Key.Name, e.Value)));
            var category = Subject == null ? "" : Simulation.CategoryName(Simulation.CategoryKeyOf(Subject));
            var vsm = new List<KeyValuePair<string, string>>();
            if (Subject != null)
            {
                foreach (var (key, iri) in new[] { ("subjectType", SimpleSimData.VsmSubjectType), ("qualityRate", SimpleSimData.VsmQualityRate),
                             ("processQuantity", SimpleSimData.VsmProcessQuantity), ("availability", SimpleSimData.VsmAvailability),
                             ("inventory", SimpleSimData.VsmInventory) })
                {
                    var value = Subject.Value(iri);
                    if (value != null) vsm.Add(new KeyValuePair<string, string>(key, value));
                }
            }
            var vsmProperties = new OrderedReadOnlyDictionary<string>(vsm);
            var zero = TimeStats.Zero;
            if (Root == null || !RootValid)
            {
                return new SubjectResult(Name, Iri, false, zero, zero, zero, zero, CostStats.Zero, zero, zero, zero, category,
                    ReadOnly.List(Array.Empty<CategoryTime>()), vsmProperties, AllResponsePathsKnown(), AllFirstSendPathsKnown(),
                    chances, 0.0, 0, 0);
            }
            var root = Root;
            var activeDuration = ActiveDuration.ToStats();
            var waitingDuration = InactiveDuration.ToStats();
            var waitingUntilActivation = WaitingUntilActivation.ToStats();
            var billedDuration = BilledDuration.ToStats();
            var costs = CostPerExecution.ToStats();
            var vsmMainProcessing = root.VsmMain.ToStats();
            var vsmSecondaryProcessing = root.VsmSecondary.ToStats();
            var vsmWaiting = root.VsmWaiting.ToStats();
            var categoryTimes = Simulation.GroupCategoryTimes(root.CategoryDurations);
            var responsePathsKnown = AllResponsePathsKnown();
            var firstSendPathsKnown = AllFirstSendPathsKnown();
            return new SubjectResult(Name, Iri, true, activeDuration, waitingDuration, waitingUntilActivation, billedDuration, costs,
                vsmMainProcessing, vsmSecondaryProcessing, vsmWaiting, category, categoryTimes, vsmProperties, responsePathsKnown,
                firstSendPathsKnown, chances, JavaMath.StreamSum(chances.Values), root.Size(), root.MaxDepth());
        }

        private static double? NumberOf(string text) => JavaMath.ParseDouble(text.Replace(",", "."));
    }

    /// <summary>The simulation of a macro behavior; macro states add its time to their own.</summary>
    internal sealed class MacroRun : SubjectRun
    {
        public MacroRun(SubjectBehaviorSnapshot macro, Simulation simulation)
            : base(Names.NameOf(macro), macro.Iri, null, macro, false, simulation)
        {
        }
    }
}
