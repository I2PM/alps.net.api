using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>The subject level: which subject implements which, and the messages between them (rules M2, M6, S1 to S8).</summary>
    internal sealed class SubjectCheck
    {
        /// <summary>A communication channel or restriction between two subjects.</summary>
        private sealed record Pair(PassElement Element, string One, string Other)
        {
            public bool Connects(string a, string b) => One == a && Other == b || One == b && Other == a;
        }

        private readonly Context context;
        private readonly LinkedHashMap<string, Subject> xSubjects = new LinkedHashMap<string, Subject>();
        private readonly List<Subject> ySubjects = new List<Subject>();
        /// <summary>IRI of a subject of X to the subjects of Y that implement it.</summary>
        private readonly LinkedHashMap<string, List<Subject>> implementers = new LinkedHashMap<string, List<Subject>>();
        /// <summary>IRI of a subject of Y to the subjects of X it implements.</summary>
        private readonly LinkedHashMap<string, List<Subject>> implemented = new LinkedHashMap<string, List<Subject>>();
        private Groups groups = null!;
        /// <summary>IRIs of the subjects of X that several subjects of Y share (rule S10).</summary>
        private readonly LinkedHashSet<string> split = new LinkedHashSet<string>();
        private List<Exchange> xExchanges = null!;
        private List<Exchange> yExchanges = null!;
        private List<Pair> restrictions = null!;
        private List<Pair> channels = null!;

        public SubjectCheck(Context context)
        {
            this.context = context;
        }

        public void Run()
        {
            context.CheckSupport(context.X);
            context.CheckSupport(context.Y);
            context.CheckLinks();
            context.CheckCalls();
            context.CheckProvidedLinks();
            CheckPriorities(context.X, true);
            CheckPriorities(context.Y, false);
            CheckDeactivated(context.X, true);
            CheckDeactivated(context.Y, false);
            context.Messages.CheckParents();
            foreach (var s in Subjects(context.X))
            {
                if (IsSupported(s, true)) xSubjects[s.Iri] = s;
            }
            foreach (var s in Subjects(context.Y))
            {
                if (IsSupported(s, false)) ySubjects.Add(s);
            }
            foreach (var x in xSubjects.Values) implementers[x.Iri] = new List<Subject>();
            foreach (var y in ySubjects)
            {
                var targets = Context.Implemented(y).Select(xSubjects.Get).OfType<Subject>().ToList();
                implemented[y.Iri] = targets;
                foreach (var x in targets) implementers[x.Iri].Add(y);
            }
            xExchanges = Complete(Exchange.Of(context.X), true);
            yExchanges = Groups.Expand(Complete(Exchange.Of(context.Y), false));
            split.AddAll(xSubjects.Values.Where(IsSplit).Select(x => x.Iri));
            groups = new Groups(xSubjects.Values, ySubjects, implementers, implemented, split);
            restrictions = Pairs(Alps.CommunicationRestriction);
            channels = Pairs(Alps.CommunicationChannel);

            CheckSpecification();
            if (implementers.Values.All(ys => ys.Count == 0))
            {
                if (context.X.Subjects.Count == 0)
                {
                    context.NotSupported(true, context.X, "The specification " + Names.Quoted(context.X) + " has no subjects.");
                }
                else if (xSubjects.Count > 0)
                {
                    context.Error("M1", context.X, context.Y, "No subject of " + Names.Quoted(context.Y)
                        + " implements a subject of " + Names.Quoted(context.X) + ".");
                }
                return;
            }
            foreach (var x in xSubjects.Values) CheckSubject(x);
            foreach (var y in ySubjects) CheckMerging(y);
            foreach (var e in xExchanges) CheckRequired(e);
            CheckAdditionalMessages();
            CheckRestrictions();
            CheckChannels();
            CheckBehaviors();
        }

        /// <summary>The subjects of a model, also those that are only listed in a group.</summary>
        private static LinkedHashSet<Subject> Subjects(ProcessModel model)
        {
            var result = new LinkedHashSet<Subject>(model.Subjects);
            foreach (var s in result.ToList()) result.AddAll(Groups.Content(s));
            return result;
        }

        private bool IsSupported(Subject s, bool spec)
        {
            if (IsProvider(s))
            {
                var guard = s.Behaviors.Count == 0 || s.Behaviors.Any(Guard.IsGuard);
                var extended = s.ExtendedSubject;
                if (guard && (extended == null || IsProvider(extended)))
                {
                    context.NotSupported(spec, s, "The guard extension " + Names.Quoted(s)
                        + (extended == null ? " extends no available subject." : " extends another extension, which is not supported yet."));
                }
                return false; // what counts is who calls the macro or is guarded
            }
            if (s.Kind == SubjectKind.Extension) return false; // could not be combined with its subject, which is reported (E1)
            if (s.HasType(Alps.SystemInterfaceSubject))
            {
                var m = s.Members.FirstOrDefault(i => i.Kind != SubjectKind.Interface);
                if (m != null)
                {
                    context.Add("S9", spec ? Severity.SpecificationError : Severity.Error, spec ? s : null, spec ? null : s,
                        "The system interface " + Names.Quoted(s) + " contains " + Names.Quoted(m)
                        + ", which is not an interface subject. Only a subject group may contain it.");
                }
            }
            return true;
        }

        /// <summary>Whether a subject only provides a macro or guard. Visio writes such extensions as plain extensions.</summary>
        public static bool IsProvider(Subject s)
        {
            var kind = s.Kind;
            return kind == SubjectKind.MacroExtension || kind == SubjectKind.StandAloneMacro || kind == SubjectKind.GuardExtension
                || kind == SubjectKind.Extension && s.Behaviors.Count > 0 && s.Behaviors.All(Context.IsProvided);
        }

        /// <summary>The subject an exchange belongs to: for a macro or guard extension the one it extends.</summary>
        private static PassElement Owner(PassElement e) => e is Subject s && IsProvider(s) && s.ExtendedSubject is { } extended ? extended : e;

        private List<Exchange> Complete(List<Exchange> all, bool spec)
        {
            foreach (var e in all)
            {
                if (!e.IsComplete)
                {
                    context.NotSupported(spec, e.Element, "The message exchange " + Names.Quoted(e.Element) + " has no sender or no receiver.");
                }
            }
            return all.Where(e => e.IsComplete).Select(e => new Exchange(e.Element, e.Type, Owner(e.Sender), Owner(e.Receiver), e.Message)).ToList();
        }

        private List<Pair> Pairs(string type)
        {
            var result = new List<Pair>();
            foreach (var e in context.X.Elements())
            {
                if (!e.HasType(type)) continue;
                var ends = new LinkedHashSet<string>();
                foreach (var p in new[] { StandardPass.hasCorrespondent, StandardPass.hasSender, StandardPass.hasReceiver })
                {
                    ends.AddAll(e.Related(p).Select(s => s.Iri));
                }
                if (ends.Count == 2) result.Add(new Pair(e, ends.First(), ends.Last()));
                else context.NotSupported(true, e, Names.Quoted(e) + " does not connect exactly two subjects.");
            }
            return result;
        }

        private void CheckSpecification()
        {
            foreach (var r in restrictions)
            {
                var channel = channels.Any(c => c.Connects(r.One, r.Other));
                if (channel || Groups.Expand(xExchanges).Any(e => e.Connects(r.One, r.Other)))
                {
                    context.Add("S6", Severity.SpecificationError, r.Element, null, "The communication restriction "
                        + Names.Quoted(r.Element) + " forbids what a " + (channel ? "communication channel" : "message exchange")
                        + " between the same subjects describes.");
                }
            }
        }

        // ---------------------------------------------------------------- subjects

        /// <summary>
        /// Whether several subjects of Y share a subject of X (rule S10). An interface subject may always be shared. An
        /// abstract one with a behavior is shared if its implementers do not all implement the same states of it; otherwise
        /// each of them is a complete implementation of its own.
        /// </summary>
        private bool IsSplit(Subject x)
        {
            if (x.Kind == SubjectKind.Interface) return true;
            var ys = implementers[x.Iri];
            if (x.IsAbstract && ys.Any(y => Groups.Content(y).Count > 0)) return true;
            if (!x.IsAbstract || ys.Count < 2) return false;
            var all = new HashSet<string>();
            if (MainBehavior(x) is { } xb) all.UnionWith(BehaviorCheck.States(xb).Select(s => s.Iri));
            if (all.Count == 0) return true;
            var parts = new List<HashSet<string>>();
            foreach (var y in ys)
            {
                if (!IsDescribed(y)) continue;
                var part = new HashSet<string>();
                if (MainBehavior(y) is { } yb) part.UnionWith(BehaviorCheck.States(yb).SelectMany(Context.Implemented));
                part.IntersectWith(all);
                if (!parts.Any(part.SetEquals)) parts.Add(part);
            }
            var othersElsewhere = ys.Any(y => !IsDescribed(y));
            return parts.Count > 1 || parts.Count == 1 && othersElsewhere && !parts[0].SetEquals(all);
        }

        /// <summary>Rule S10: a normal subject must not be split up over the subjects of a group.</summary>
        private void CheckSplitting(Subject x, Subject group)
        {
            var inside = Groups.Content(group).Count(s => !Groups.IsGroup(s));
            if (x.Kind == SubjectKind.Interface || x.IsAbstract || inside < 2) return;
            context.Error("S10", x, group, "The group " + Names.Quoted(group) + " with " + inside + " subjects implements "
                + Names.Quoted(x) + ". Only interface and abstract subjects may be split up.");
        }

        /// <summary>Whether Y describes what this subject does; an interface subject says it does not (M6).</summary>
        private static bool IsDescribed(Subject y) => y.Kind != SubjectKind.Interface && !Groups.IsGroup(y);

        private bool HasDescribed(PassElement x) => groups.Implementers(x).Any(IsDescribed);

        private static bool IsMulti(Subject s) => s.IsMultiSubject || (s.MaximumInstances ?? 0) > 1;

        private static bool IsSingle(Subject s) => !IsMulti(s) && (s.HasType(StandardPass.SingleSubject) || (s.MaximumInstances ?? 0) == 1);

        private void CheckSubject(Subject x)
        {
            var ys = implementers[x.Iri];
            var content = Groups.Content(x);
            if (groups.Implementers(x).Count == 0)
            {
                var needed = xExchanges.FirstOrDefault(e => e.Sender.Iri == x.Iri && HasDescribed(e.Receiver)
                    || e.Receiver.Iri == x.Iri && HasDescribed(e.Sender));
                if (needed != null)
                {
                    context.Error("M6", x, null, "No subject implements " + Names.Quoted(x) + ", although it exchanges "
                        + needed.MessageName + " with a subject whose behavior is described.");
                }
                else if (content.Count == 0)
                {
                    context.Add("M6", Severity.Note, x, null, "The subject " + Names.Quoted(x) + " is not covered.");
                }
                return;
            }
            if (Groups.IsGroup(x))
            {
                if (x.IsFinalized && content.Count > 0) CheckContent(x, content, ys);
                return;
            }
            foreach (var y in ys)
            {
                if (Groups.IsGroup(y))
                {
                    CheckSplitting(x, y);
                    continue;
                }
                var described = IsDescribed(y);
                if (x.Kind == SubjectKind.FullySpecified && !x.IsAbstract && described && y.IsAbstract)
                {
                    context.Error("S1", x, y, "The abstract subject " + Names.Quoted(y) + " cannot implement the fully specified subject "
                        + Names.Quoted(x) + ".");
                }
                if (IsSingle(x) && IsMulti(y))
                {
                    context.Error("S1", x, y, Names.Quoted(y) + " may have several instances, but " + Names.Quoted(x) + " is a single subject.");
                }
                if (IsMulti(x) && !IsMulti(y) && !implemented[y.Iri].Any(IsSingle))
                {
                    context.Error("S1", x, y, Names.Quoted(y) + " is not a multi-subject, but " + Names.Quoted(x) + " is one.");
                }
                if (IsMulti(x) && IsMulti(y) && x.MaximumInstances is { } most && (y.MaximumInstances == null || y.MaximumInstances > most))
                {
                    context.Add("S1", Severity.Warning, x, y, Names.Quoted(y) + " may have more instances than " + Names.Quoted(x)
                        + " (at most " + most + ").");
                }
                if (x.IsStartSubject && described)
                {
                    // If the subject is split up, one part that can start is enough.
                    var anotherStarts = split.Contains(x.Iri) && ys.Any(other => BeginsWithReceive(other) == null);
                    if (!anotherStarts && BeginsWithReceive(y) is { } s)
                    {
                        context.Error("S1", x, y, "The start subject " + Names.Quoted(y) + " begins with the receive state " + Names.Quoted(s) + ".");
                    }
                }
            }
        }

        private static State? BeginsWithReceive(Subject y)
        {
            var s = MainBehavior(y)?.InitialState;
            return s?.Kind == StateKind.Receive ? s : null;
        }

        /// <summary>Rule S9: a finalized group gets no additional subjects.</summary>
        private void CheckContent(Subject x, LinkedHashSet<Subject> content, List<Subject> ys)
        {
            var inside = new LinkedHashSet<Subject>(ys);
            foreach (var y in ys) inside.AddAll(Groups.Content(y));
            foreach (var y in inside)
            {
                if (Groups.IsGroup(y) || implemented.Get(y.Iri) is { } targets && targets.Any(content.Contains)) continue;
                context.Error("S9", x, y, "The group " + Names.Quoted(x) + " is finalized, but " + Names.Quoted(y)
                    + " is an additional subject in it.");
            }
        }

        private void CheckMerging(Subject y)
        {
            var all = implemented[y.Iri];
            // A group together with a subject in it is no merging.
            var xs = all.Where(x => !Groups.Content(x).Any(all.Contains)).ToList();
            if (xs.Count < 2) return;
            var start = Names.Quoted(y) + " implements several subjects, but ";
            foreach (var x in xs)
            {
                if (x.IsFinalized)
                {
                    context.Error("S5", x, y, start + Names.Quoted(x) + " is finalized.");
                }
                else if (!x.IsAbstract && x.Kind != SubjectKind.Interface)
                {
                    context.Error("S7", x, y, start + Names.Quoted(x) + " is neither abstract nor an interface subject.");
                }
            }
            for (var i = 0; i < xs.Count; i++)
            {
                for (var j = i + 1; j < xs.Count; j++)
                {
                    var a = xs[i];
                    var b = xs[j];
                    var both = Names.Quoted(a) + " and " + Names.Quoted(b);
                    foreach (var e in xExchanges)
                    {
                        if (e.Type != ExchangeType.Abstract && e.Connects(a.Iri, b.Iri))
                        {
                            context.Error("S7", e.Element, y, start + "the exchange of " + e.MessageName + " between " + both
                                + " is not abstract, so they must stay separate.");
                        }
                    }
                    foreach (var r in restrictions)
                    {
                        if (IsIn(a, r.One) && IsIn(b, r.Other) || IsIn(b, r.One) && IsIn(a, r.Other))
                        {
                            context.Error("S7", r.Element, y, start + "a communication restriction keeps " + both + " apart.");
                        }
                    }
                }
            }
        }

        /// <summary>Whether a subject of X is the given one or inside it.</summary>
        private bool IsIn(Subject x, string iri) => x.Iri == iri || xSubjects.Get(iri) is { } around && Groups.Content(around).Contains(x);

        // ---------------------------------------------------------------- messages

        /// <summary>Rules S2 to S4: the exchange must exist, for every described subject that takes part in it.</summary>
        private void CheckRequired(Exchange x)
        {
            var senders = groups.Implementers(x.Sender);
            var receivers = groups.Implementers(x.Receiver);
            if (senders.Count == 0 || receivers.Count == 0) return; // reported with the subject
            if (!senders.Any(IsDescribed) && !receivers.Any(IsDescribed))
            {
                if (!yExchanges.Any(e => Matches(e, x, senders, receivers) == Match.Yes))
                {
                    context.Add("M6", Severity.Note, x.Element, null, "The exchange of " + x.MessageName + " from "
                        + Names.Quoted(x.Sender) + " to " + Names.Quoted(x.Receiver) + " is not covered.");
                }
                return;
            }
            foreach (var unit in groups.Units(x.Sender)) CheckRequired(x, unit, true, senders, receivers);
            foreach (var unit in groups.Units(x.Receiver)) CheckRequired(x, unit, false, senders, receivers);
        }

        /// <summary>One of the subjects in <paramref name="unit"/> must take part in the exchange.</summary>
        private void CheckRequired(Exchange x, LinkedHashSet<Subject> unit, bool sends, LinkedHashSet<Subject> senders, LinkedHashSet<Subject> receivers)
        {
            var described = unit.Where(IsDescribed).ToList();
            if (described.Count == 0) return;
            // Merged: nothing to send if the exchange is abstract; otherwise CheckMerging reports it. With a group on the other
            // side, the rest of the group still has to take part.
            if (unit.Any(y => (sends ? receivers : senders).Contains(y) && (x.Type == ExchangeType.Abstract
                || Contains(implemented[y.Iri], x.Sender) && Contains(implemented[y.Iri], x.Receiver)))) return;
            var best = Match.No;
            foreach (var e in yExchanges)
            {
                if (!Contains(unit, sends ? e.Sender : e.Receiver)) continue;
                var m = Matches(e, x, senders, receivers);
                if (m == Match.Yes || best == Match.No) best = m;
            }
            if (best == Match.Yes) return;
            var rule = x.Type == ExchangeType.Standard ? "S2" : x.Type == ExchangeType.Abstract ? "S3" : "S4";
            var who = described.Count == 1 ? Names.Quoted(described[0]) + " does not " : "None of " + Names.Quoted(described) + " can ";
            var message = who + (sends ? "send " : "receive ") + x.MessageName
                + (sends ? " to the subject that implements " + Names.Quoted(x.Receiver)
                    : " from the subject that implements " + Names.Quoted(x.Sender)) + ".";
            Missing(rule, x.Element, described[0], message, best);
        }

        /// <summary>Reports a missing message; in open world mode not as an error if a message with an unknown parent may be it.</summary>
        private void Missing(string rule, PassElement x, PassElement y, string message, Match match)
        {
            if (match == Match.Unknown && context.Mode == Mode.OpenWorld)
            {
                context.Add(rule, Severity.NotChecked, x, y, message + " A message whose parent is in neither model may stand for it.");
            }
            else
            {
                context.Error(rule, x, y, message);
            }
        }

        private Match Matches(Exchange y, Exchange x, LinkedHashSet<Subject> senders, LinkedHashSet<Subject> receivers)
        {
            if (!Contains(senders, y.Sender) || !Contains(receivers, y.Receiver)) return Match.No;
            return context.Messages.Match(y.Message, x.Message);
        }

        private static bool Contains(IEnumerable<Subject> subjects, PassElement e) => subjects.Any(s => s.Iri == e.Iri);

        /// <summary>Rules S4 and S5: no additional messages for finalized exchanges and finalized subjects.</summary>
        private void CheckAdditionalMessages()
        {
            foreach (var y in yExchanges)
            {
                var from = groups.Covered(y.Sender);
                var to = groups.Covered(y.Receiver);
                var closed = xExchanges.FirstOrDefault(x => x.Type == ExchangeType.Finalized && Contains(from, x.Sender) && Contains(to, x.Receiver));
                var finalized = from.Concat(to).FirstOrDefault(s => s.IsFinalized && Groups.Content(s).Count == 0
                    && !(from.Contains(s) && to.Contains(s)));
                if (closed == null && finalized == null) continue;
                var best = Match.No;
                foreach (var x in xExchanges)
                {
                    if (!Contains(from, x.Sender) || !Contains(to, x.Receiver)) continue;
                    var m = context.Messages.Match(y.Message, x.Message);
                    if (m == Match.Yes || best == Match.No) best = m;
                }
                if (best == Match.Yes) continue;
                var message = "The message " + y.MessageName + " from " + Names.Quoted(y.Sender) + " to "
                    + Names.Quoted(y.Receiver) + " is additional, but "
                    + (closed != null ? "the exchange " + Names.Quoted(closed.Element) : Names.Quoted(finalized!)) + " is finalized.";
                Missing(closed != null ? "S4" : "S5", closed != null ? closed.Element : finalized!, y.Element, message, best);
            }
        }

        private void CheckRestrictions()
        {
            foreach (var r in restrictions)
            {
                foreach (var e in yExchanges)
                {
                    if (ImplementsBoth(e, r))
                    {
                        context.Error("S6", r.Element, e.Element, "A communication restriction forbids the message " + e.MessageName
                            + " from " + Names.Quoted(e.Sender) + " to " + Names.Quoted(e.Receiver) + ".");
                    }
                }
            }
        }

        private void CheckChannels()
        {
            foreach (var c in channels)
            {
                if (!xSubjects.ContainsKey(c.One) || !xSubjects.ContainsKey(c.Other)) continue;
                var ones = groups.Implementers(xSubjects[c.One]);
                var others = groups.Implementers(xSubjects[c.Other]);
                if (ones.Count == 0 || others.Count == 0 || ones.Any(others.Contains)) continue;
                if (!yExchanges.Any(e => ImplementsBoth(e, c)))
                {
                    context.Add("S8", Severity.Note, c.Element, null, "The communication channel " + Names.Quoted(c.Element) + " is not used.");
                }
            }
        }

        private bool ImplementsBoth(Exchange e, Pair p)
        {
            var to = groups.Covered(e.Receiver);
            return groups.Covered(e.Sender).Any(a => to.Any(b => p.Connects(a.Iri, b.Iri)));
        }

        // ---------------------------------------------------------------- behaviors

        private void CheckBehaviors()
        {
            var partners = groups.Partners(xSubjects.Values);
            var exchanges = Groups.Expand(xExchanges);
            foreach (var y in ySubjects)
            {
                var owned = new HashSet<string>(groups.Covered(y).SelectMany(x => x.Behaviors).Select(b => b.Iri));
                foreach (var b in y.Behaviors)
                {
                    if (!Context.IsProvided(b)) CheckStateLinks(b, owned);
                }
            }
            var called = new HashSet<SubjectBehavior>();
            foreach (var x in xSubjects.Values)
            {
                called.UnionWith(WithMacros(x.Behaviors));
                called.UnionWith(WithMacros(Guard.All(x, context.X)));
            }
            foreach (var b in context.X.Elements<SubjectBehavior>())
            {
                if (b.Kind == BehaviorKind.Macro && !called.Contains(b))
                {
                    context.Add("B18", Severity.Note, b, null, "The macro " + Names.Quoted(b) + " is never called, so nothing follows from it.");
                }
            }
            AdditionalGuards.CheckPlaces(context, new HashSet<string>(xSubjects.Keys),
                new HashSet<SubjectBehavior>(xSubjects.Values.Select(MainBehavior).OfType<SubjectBehavior>()));
            foreach (var x in xSubjects.Values)
            {
                foreach (var b in x.Behaviors) ReportOther(b, x, true);
                foreach (var y in implementers[x.Iri]) CheckBehavior(x, y, partners, exchanges);
            }
        }

        private void CheckBehavior(Subject x, Subject y, Dictionary<string, List<Subject>> partners, List<Exchange> exchanges)
        {
            var content = Groups.Content(y);
            var xb = DrawnBehavior(x);
            if (xb == null)
            {
                AdditionalGuards.CheckWithoutBehavior(context, x, y);
                foreach (var inner in content) AdditionalGuards.CheckWithoutBehavior(context, x, inner);
                if (Guard.Of(x, context.X).Count > 0)
                {
                    context.NotSupported(true, x, Names.Quoted(x) + " has a guard, but no behavior that it could guard.");
                }
                return;
            }
            if (split.Contains(x.Iri) && (implementers[x.Iri].Count > 1 || content.Count > 0))
            {
                if (y.Equals(implementers[x.Iri][0])) CheckTogether(x, xb, partners, exchanges);
                return;
            }
            if (content.Count > 0)
            {
                if (content.Count < 2)
                {
                    context.NotSupported(false, y, "The behavior of " + Names.Quoted(x) + " was not compared, because the group "
                        + Names.Quoted(y) + " implements it, not the subject inside.");
                }
                return; // otherwise reported by CheckSplitting
            }
            if (!IsDescribed(y))
            {
                context.Add("M6", Severity.Note, x, y, "The behavior of " + Names.Quoted(x) + " is not covered, because "
                    + Names.Quoted(y) + " is an interface subject.");
                return;
            }
            foreach (var b in y.Behaviors) ReportOther(b, y, false);
            var yb = DrawnBehavior(y);
            if (yb == null)
            {
                context.Error("M2", x, y, Names.Quoted(y) + " has no behavior, but " + Names.Quoted(x) + " has one.");
                return;
            }
            new BehaviorCheck(context, partners, exchanges, x, y, xb, yb).Run();
        }

        /// <summary>Rule S11: several subjects of Y share the behavior of an abstract subject.</summary>
        private void CheckTogether(Subject x, SubjectBehavior xb, Dictionary<string, List<Subject>> partners, List<Exchange> exchanges)
        {
            var parts = groups.Implementers(x).Where(y => Groups.Content(y).Count == 0).ToList();
            var who = Names.Quoted(parts);
            if (parts.Count > 1 && Guard.Of(x, context.X).Count > 0)
            {
                context.Error("S10", x, parts[0], Names.Quoted(x) + " has a guard, so it must not be split up over " + who + ".");
                return;
            }
            if (!parts.Any(IsDescribed))
            {
                context.Add("M6", Severity.Note, x, parts[0], "The behavior of " + Names.Quoted(x) + " is not covered, because "
                    + who + " are interface subjects.");
                return;
            }
            foreach (var y in parts)
            {
                foreach (var b in y.Behaviors) ReportOther(b, y, false);
                if (!IsDescribed(y) || DrawnBehavior(y) == null)
                {
                    context.NotSupported(false, y, "The behavior of " + Names.Quoted(x) + " is split up over " + who + ", but "
                        + Names.Quoted(y) + " has no behavior here. So it was not checked.");
                    return;
                }
            }
            new BehaviorCheck(context, partners, exchanges, x, parts, xb, parts.Select(y => MainBehavior(y)!).ToList()).RunTogether(yExchanges);
        }

        /// <summary>The behaviors and all macros they call, directly or through other macros. A macro counts only if it is called.</summary>
        private static IEnumerable<SubjectBehavior> WithMacros(IEnumerable<SubjectBehavior> behaviors) =>
            behaviors.Where(b => b.Kind != BehaviorKind.Macro).SelectMany(Guard.WithMacros);

        /// <summary>A state may only implement states of the subjects its own subject implements.</summary>
        private void CheckStateLinks(SubjectBehavior behavior, HashSet<string> owned)
        {
            foreach (var s in BehaviorCheck.States(behavior))
            {
                foreach (var iri in Context.Implemented(s))
                {
                    if (context.InX(iri) is not State target) continue;
                    var home = target.Behavior;
                    if (home != null && !Context.IsProvided(home) && !owned.Contains(home.Iri))
                    {
                        context.Error("M5", target, s, "The state " + Names.Quoted(s) + " implements " + Names.Quoted(target)
                            + ", but its subject does not implement the subject that one belongs to.");
                    }
                }
            }
        }

        private void ReportOther(SubjectBehavior b, Subject s, bool spec)
        {
            if (b.Kind == BehaviorKind.Extension)
            {
                context.NotSupported(spec, b, "The extension behavior " + Names.Quoted(b) + " of " + Names.Quoted(s) + " is not supported yet.");
            }
        }

        /// <summary>Rule B27: reports guards that never become active because of their priority.</summary>
        private void CheckDeactivated(ProcessModel model, bool spec)
        {
            foreach (var s in model.Subjects)
            {
                if (s.ExtendedSubject != null) continue;
                foreach (var b in Guard.All(s, model))
                {
                    switch (Guard.StatusOf(b, s, model))
                    {
                        case Guard.Status.Deactivated:
                            context.Add("B27", Severity.Warning, spec ? b : null, spec ? null : b, "The guard " + Names.Quoted(b)
                                + " is deactivated, because its layer has a lower priority (a greater number) than the normal behavior of "
                                + Names.Quoted(s) + ". " + (spec ? "So nothing follows from it." : "So it was ignored."));
                            break;
                        case Guard.Status.Unclear:
                            context.NotSupported(spec, b, "Whether the guard " + Names.Quoted(b) + " can interrupt the normal behavior of "
                                + Names.Quoted(s) + " everywhere is not clear, because its layer does not have a higher priority than all layers of that behavior.");
                            break;
                    }
                }
            }
        }

        /// <summary>Two layers with the same priority: which one comes first is not clear (B24).</summary>
        private void CheckPriorities(ProcessModel model, bool spec)
        {
            foreach (var same in model.Layers.Where(l => l.Priority != null).GroupBy(l => l.Priority!.Value).OrderBy(g => g.Key))
            {
                if (same.Count() < 2) continue;
                context.Add("B24", Severity.Warning, spec ? same.First() : null, spec ? null : same.First(), "The layers "
                    + Names.Quoted(same) + " have the same priority number " + same.Key + ". Every layer of a model should have its own.");
            }
        }

        public static SubjectBehavior? MainBehavior(Subject s) =>
            s.BaseBehavior ?? s.Behaviors.FirstOrDefault(b => b.Kind == BehaviorKind.Base || b.Kind == BehaviorKind.Other);

        /// <summary>The main behavior, if it has states.</summary>
        private static SubjectBehavior? DrawnBehavior(Subject s) => MainBehavior(s) is { } b && BehaviorCheck.States(b).Count > 0 ? b : null;
    }
}
