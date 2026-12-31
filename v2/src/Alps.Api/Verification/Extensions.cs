using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>
    /// Combines subjects with their extensions (rules E1 to E5): the result is a copy of the document in which every extended
    /// subject has one behavior, with everything its extensions add and replace. The original is not changed.
    /// </summary>
    internal sealed class Extensions
    {
        internal enum RemarkKind
        {
            Error,
            NotChecked,
            Note,
        }

        internal sealed record Remark(string Rule, RemarkKind Kind, PassElement Element, string Message);

        /// <summary>The combined models. <c>Names</c> leads from elements that are gone to those that stand for them.</summary>
        internal sealed record Result(PassDocument Document, Dictionary<string, string> Names, IReadOnlyList<Remark> Remarks);

        /// <summary>A transition that leaves a state in the combined behavior, and how deep the extension is that it comes from (base: 0).</summary>
        private sealed record Exit(Transition Transition, Subject? From, int Depth);

        private const string Type = "http://www.w3.org/1999/02/22-rdf-syntax-ns#type";

        /// <summary>What an extension hands over to the subject it extends.</summary>
        private static readonly string[] SubjectKeeps =
        {
            Alps.implements, StandardPass.contains, StandardPass.containsBehavior, StandardPass.hasMessageExchange,
            StandardPass.hasIncomingMessageExchange, StandardPass.hasOutgoingMessageExchange,
        };

        private static readonly string[] ReferenceKeeps =
        {
            Alps.implements, StandardPass.hasOutgoingTransition, StandardPass.hasIncomingTransition,
        };

        private static readonly string[] BehaviorKeeps = { StandardPass.contains, StandardPass.hasEndState };
        private static readonly string[] BehaviorEnds = { StandardPass.hasInitialState, StandardPass.hasEndState };

        private readonly PassDocument document;
        private readonly List<ProcessModel> models;
        private readonly Dictionary<string, string> names = new Dictionary<string, string>();
        private readonly List<Remark> remarks = new List<Remark>();
        private readonly Dictionary<string, List<Exit>> exits = new Dictionary<string, List<Exit>>();
        /// <summary>Changes, applied to the statements one after the other.</summary>
        private HashSet<RdfTriple> triples;

        private Extensions(PassDocument document, List<ProcessModel> models)
        {
            this.document = document;
            this.models = models;
            triples = Read(document);
        }

        /// <summary>Whether a subject extends another one with normal behavior or messages, not only with macros and guards.</summary>
        public static bool IsExtension(Subject s) => s.Kind == SubjectKind.Extension && !SubjectCheck.IsProvider(s);

        /// <param name="document">The document of the models.</param>
        /// <param name="models">The models to combine.</param>
        /// <param name="without">Layers to leave out, by IRI, ID or label.</param>
        /// <param name="targets">For the targets of <c>implements</c>: what stands for elements of the specification that are gone.</param>
        public static Result Combine(PassDocument document, List<ProcessModel> models, IReadOnlyCollection<string> without,
            Dictionary<string, string> targets)
        {
            var left = new LinkedHashSet<ModelLayer>(models.SelectMany(m => m.Layers).Where(l => without.Contains(l.Iri)
                || l.Id is { } id && without.Contains(id) || l.Labels.Values.Any(without.Contains)));
            if (left.Count > 0) document = WithoutLayers(document, left);
            var current = Same(document, models);
            var extended = current.SelectMany(m => m.Subjects).Any(IsExtension);
            var renamed = targets.Count > 0 && current.SelectMany(m => m.Elements()).Any(x => Context.Implemented(x).Any(targets.ContainsKey));
            if (!extended && !renamed) return new Result(document, new Dictionary<string, string>(), new List<Remark>());
            var e = new Extensions(document, current);
            if (extended) e.Run();
            e.RenameLinks(targets);
            // In one document, Y may link to what the extensions of X replaced.
            e.RenameLinks(e.names);
            return new Result(Write(document, e.triples), e.names, e.remarks);
        }

        /// <summary>A copy of a document with additional <c>implements</c> links, by the IRI of the element that gets them.</summary>
        public static PassDocument WithLinks(PassDocument document, IEnumerable<KeyValuePair<string, LinkedHashSet<string>>> links)
        {
            var triples = Read(document);
            foreach (var l in links)
            {
                foreach (var to in l.Value) triples.Add(Link(Term(l.Key), Alps.implements, Term(to)));
            }
            return Write(document, triples);
        }

        /// <summary>
        /// A copy of a document in which every transition without a target leads to a placeholder of its own: where it leads is
        /// open (rule B28). This holds for all behaviors of a specification, and for those of abstract subjects in other models. A
        /// flow restrictor needs its target, and a target that is named but not there is a mistake.
        /// </summary>
        public static PassDocument WithOpenTargets(PassDocument document, List<ProcessModel> models, IReadOnlyCollection<ProcessModel> specifications)
        {
            var open = new LinkedHashMap<Transition, SubjectBehavior>();
            foreach (var m in Same(document, models))
            {
                var specification = specifications.Any(s => s.Iri == m.Iri);
                foreach (var s in m.Subjects)
                {
                    if (!specification && !s.IsAbstract) continue;
                    foreach (var b in s.Behaviors)
                    {
                        foreach (var t in b.Transitions)
                        {
                            if (t.Source != null && t.Target == null && t.AlpsType != AlpsTransitionType.FlowRestrictor) open[t] = b;
                        }
                    }
                }
            }
            if (open.Count == 0) return document;
            var triples = Read(document);
            var named = new HashSet<RdfTerm>();
            foreach (var x in triples)
            {
                if (x.Predicate.Value == StandardPass.hasTargetState) named.Add(x.Subject);
                if (x.Predicate.Value == StandardPass.hasIncomingTransition) named.Add(x.Object);
            }
            var changed = false;
            foreach (var o in open)
            {
                var t = o.Key;
                var b = o.Value;
                if (named.Contains(Term(t.Iri))) continue;
                changed = true;
                var placeholder = Term(t.Iri + "-open-target");
                triples.Add(Link(placeholder, Type, Term(Alps.StatePlaceHolder)));
                triples.Add(Link(placeholder, StandardPass.hasModelComponentLabel, RdfTerm.Literal("anywhere")));
                triples.Add(Link(Term(t.Iri), StandardPass.hasTargetState, placeholder));
                triples.Add(Link(Term(b.Iri), StandardPass.contains, placeholder));
                // Inside a path of a choice segment, it leads anywhere in this path.
                foreach (var p in BehaviorCheck.States(b))
                {
                    if (p.Kind == StateKind.ChoiceSegmentPath && p.InnerStates.Contains(t.Source!))
                    {
                        triples.Add(Link(Term(p.Iri), StandardPass.contains, placeholder));
                    }
                }
            }
            return changed ? Write(document, triples) : document;
        }

        /// <summary>The same models in another copy of their document.</summary>
        public static List<ProcessModel> Same(PassDocument document, IEnumerable<ProcessModel> models)
        {
            var all = document.ProcessModels;
            return models.Select(m => all.First(n => n.Iri == m.Iri)).ToList();
        }

        // ---------------------------------------------------------------- statements

        private static HashSet<RdfTriple> Read(PassDocument document) => new HashSet<RdfTriple>(document.StatementsInBothDirections());

        private static PassDocument Write(PassDocument original, IEnumerable<RdfTriple> triples) =>
            PassDocument.FromStatements(triples, original.BaseIri);

        private static RdfTerm Term(string iri) => RdfTerm.Iri(iri);

        private static RdfTriple Link(RdfTerm s, string p, RdfTerm o) => new RdfTriple(s, Term(p), o);

        /// <summary>Replaces the targets of <c>implements</c>.</summary>
        private void RenameLinks(Dictionary<string, string> map)
        {
            if (map.Count == 0) return;
            triples = new HashSet<RdfTriple>(triples.Select(t => t.Object.IsIri && t.Predicate.Value == Alps.implements && map.ContainsKey(t.Object.Value)
                ? new RdfTriple(t.Subject, t.Predicate, Term(Resolve(map, t.Object.Value))) : t));
        }

        private static string Resolve(Dictionary<string, string> map, string iri)
        {
            var now = iri;
            for (var i = 0; i <= map.Count && map.TryGetValue(now, out var next); i++) now = next;
            return now;
        }

        /// <summary>Puts one element in the place of another: of its own statements only <paramref name="keeps"/> remain.</summary>
        private void Replace(string old, string by, string[] keeps)
        {
            var gone = Term(old);
            var stays = Term(by);
            var result = new HashSet<RdfTriple>();
            foreach (var t in triples)
            {
                if (t.Subject.Equals(gone))
                {
                    if (keeps.Contains(t.Predicate.Value)) result.Add(new RdfTriple(stays, t.Predicate, t.Object.Equals(gone) ? stays : t.Object));
                }
                else if (t.Object.Equals(gone))
                {
                    if (!BehaviorEnds.Contains(t.Predicate.Value)) result.Add(new RdfTriple(t.Subject, t.Predicate, stays));
                }
                else
                {
                    result.Add(t);
                }
            }
            triples = result;
            names[old] = by;
        }

        private void Remove(string iri)
        {
            var gone = Term(iri);
            triples.RemoveWhere(t => t.Subject.Equals(gone) || t.Object.Equals(gone));
        }

        /// <summary>Leaves out layers with everything that only they contain.</summary>
        private static PassDocument WithoutLayers(PassDocument document, LinkedHashSet<ModelLayer> left)
        {
            var triples = Read(document);
            var inside = new Dictionary<RdfTerm, HashSet<RdfTerm>>();
            foreach (var t in triples)
            {
                var p = t.Predicate.Value;
                if (p == StandardPass.contains || p == StandardPass.containsBehavior || p == StandardPass.containsBaseBehavior)
                {
                    inside.ComputeIfAbsent(t.Subject, () => new HashSet<RdfTerm>()).Add(t.Object);
                }
            }
            var layers = new HashSet<RdfTerm>(left.Select(l => Term(l.Iri)));
            var kept = new HashSet<RdfTerm>();
            foreach (var l in document.ProcessModels.SelectMany(m => m.Layers))
            {
                if (!layers.Contains(Term(l.Iri))) Collect(Term(l.Iri), inside, kept);
            }
            var gone = new HashSet<RdfTerm>();
            foreach (var l in layers) Collect(l, inside, gone);
            // The base subject of an extension also has its behavior; what the layer holds itself goes with it.
            var extensions = new HashSet<RdfTerm>();
            foreach (var s in document.ProcessModels.SelectMany(m => m.Subjects))
            {
                if (s.ExtendedSubject != null && gone.Contains(Term(s.Iri))) Collect(Term(s.Iri), inside, extensions);
            }
            kept.ExceptWith(extensions);
            gone.ExceptWith(kept);
            gone.ExceptWith(document.ProcessModels.Select(m => Term(m.Iri)));
            triples.RemoveWhere(t => gone.Contains(t.Subject) || gone.Contains(t.Object));
            return Write(document, triples);
        }

        /// <summary>Adds an element and everything in it.</summary>
        private static void Collect(RdfTerm start, Dictionary<RdfTerm, HashSet<RdfTerm>> inside, HashSet<RdfTerm> result)
        {
            var todo = new Stack<RdfTerm>();
            todo.Push(start);
            while (todo.Count > 0)
            {
                var now = todo.Pop();
                if (!result.Add(now) || !inside.TryGetValue(now, out var parts)) continue;
                foreach (var p in parts) todo.Push(p);
            }
        }

        // ---------------------------------------------------------------- combining

        private void Run()
        {
            var all = new LinkedHashSet<Subject>();
            var priority = new Dictionary<Subject, int>();
            foreach (var m in models)
            {
                all.AddAll(m.Subjects.Where(IsExtension));
                foreach (var l in m.Layers)
                {
                    foreach (var s in l.Subjects) priority[s] = Math.Min(priority.GetOr(s, int.MaxValue), l.Priority ?? int.MaxValue);
                }
            }
            // First what others extend; of two for the same subject, the one with the smaller number is more important.
            var sorted = all.OrderBy(Depth).ThenBy(s => priority.GetOr(s, int.MaxValue)).ThenBy(s => s.Iri, StringComparer.Ordinal).ToList();
            CheckNewMessages(sorted);
            foreach (var s in sorted) Combine(s);
        }

        private static int Depth(Subject s)
        {
            var depth = 0;
            var seen = new HashSet<Subject>();
            for (var now = s; now != null && IsExtension(now) && seen.Add(now); now = now.ExtendedSubject) depth++;
            return depth;
        }

        private void Combine(Subject extension)
        {
            var who = "The extension " + Names.Quoted(extension);
            var notCombined = who + " could not be combined with the subject it extends: ";
            var extended = extension.ExtendedSubject;
            var baseSubject = extended == null ? null : SubjectAt(Resolve(names, extended.Iri));
            if (baseSubject == null || IsExtension(baseSubject) || !models.Any(m => m.Subjects.Contains(baseSubject)))
            {
                AddRemark("E1", RemarkKind.NotChecked, extension, notCombined + "that one is not available.");
                return;
            }
            var own = extension.Behaviors.Where(b => !Context.IsProvided(b) && BehaviorCheck.States(b).Count > 0).ToList();
            var target = SubjectCheck.MainBehavior(baseSubject);
            if (target != null && own.Contains(target)) target = null;
            if (target == null && own.Count > 0)
            {
                AddRemark("E1", RemarkKind.NotChecked, extension, notCombined + Names.Quoted(baseSubject) + " has no behavior.");
                return;
            }
            var references = new LinkedHashMap<State, State>();
            foreach (var s in own.SelectMany(BehaviorCheck.States))
            {
                if (s.Kind != StateKind.Reference) continue;
                var to = (s.ReferencedState ?? s.Related(Alps.extends).FirstOrDefault())?.Iri;
                if (to == null || document.Element(Resolve(names, to)) is not State state)
                {
                    AddRemark("E1", RemarkKind.NotChecked, extension, notCombined + "the state that " + Names.Quoted(s)
                        + " refers to is not available.");
                    return;
                }
                references[s] = state;
            }
            foreach (var r in references) Connect(extension, r.Key, r.Value);
            foreach (var r in references) Replace(r.Key.Iri, r.Value.Iri, ReferenceKeeps);
            foreach (var b in own) Replace(b.Iri, target!.Iri, BehaviorKeeps);
            Replace(extension.Iri, baseSubject.Iri, SubjectKeeps);
            AddRemark("E1", RemarkKind.Note, extension, who + " was combined with " + Names.Quoted(baseSubject) + ".");
        }

        private Subject? SubjectAt(string iri) => document.Element(iri) as Subject;

        private void AddRemark(string rule, RemarkKind kind, PassElement e, string message) => remarks.Add(new Remark(rule, kind, e, message));

        private List<Exit> Exits(State s) =>
            exits.ComputeIfAbsent(s.Iri, () => s.OutgoingTransitions.Select(t => new Exit(t, null, 0)).ToList());

        /// <summary>Rules E2, E3 and E5: what the transitions at a reference do to the state it refers to.</summary>
        private void Connect(Subject extension, State reference, State state)
        {
            var added = reference.OutgoingTransitions.Where(BehaviorCheck.IsFlow).ToList();
            var who = "The extension " + Names.Quoted(extension);
            if (added.Count == 0) return;
            if (state.IsFinalized)
            {
                AddRemark("E5", RemarkKind.Error, reference, who + " changes the exits of " + Names.Quoted(state) + ", which is finalized.");
            }
            var before = Exits(state).ToList();
            if (added.Count(t => t.Kind == TransitionKind.Send) > 1 && state.Kind == StateKind.Send)
            {
                AddRemark("E2", RemarkKind.Error, reference, who + " gives the send state " + Names.Quoted(state)
                    + " several send transitions, but only one is allowed.");
            }
            var depth = Depth(extension);
            foreach (var t in added)
            {
                var old = before.FirstOrDefault(e => BehaviorCheck.IsFlow(e.Transition) && Replaces(t, e.Transition, state)
                    && !extension.Equals(e.From));
                if (old != null && old.Depth == depth)
                {
                    AddRemark("E3", RemarkKind.Note, t, Names.Quoted(t) + " of " + Names.Quoted(extension) + " has no effect, because "
                        + Names.Quoted(old.From!) + " replaces the same transition and has the higher priority.");
                    Remove(t.Iri);
                    continue;
                }
                Exits(state).Add(new Exit(t, extension, depth));
                if (old == null) continue;
                if (old.Transition.AlpsType == AlpsTransitionType.Finalized)
                {
                    AddRemark("E5", RemarkKind.Error, t, who + " replaces " + Names.Quoted(old.Transition) + ", which is a final transition.");
                }
                Exits(state).Remove(old);
                var gone = Term(old.Transition.Iri);
                if (SameCondition(t, old.Transition))
                {
                    // It stands for the old one, so it also implements what that one did.
                    foreach (var l in triples.Where(l => l.Subject.Equals(gone) && l.Predicate.Value == Alps.implements).ToList())
                    {
                        triples.Add(new RdfTriple(Term(t.Iri), l.Predicate, l.Object));
                    }
                    names[gone.Value] = t.Iri;
                    triples.RemoveWhere(l => l.Subject.Equals(gone) || l.Object.Equals(gone) && l.Predicate.Value != Alps.implements);
                }
                else
                {
                    Remove(gone.Value);
                }
            }
        }

        /// <summary>A send state has only one send transition, so a new one always replaces it.</summary>
        private bool Replaces(Transition t, Transition old, State state) =>
            t.Kind == TransitionKind.Send && old.Kind == TransitionKind.Send && state.Kind == StateKind.Send || SameCondition(t, old);

        private bool SameCondition(Transition t, Transition old)
        {
            if (t.Kind != old.Kind) return false;
            switch (t.Kind)
            {
                case TransitionKind.Send:
                case TransitionKind.Receive:
                    return CurrentIri(t.MessageType) == CurrentIri(old.MessageType) && CurrentIri(t.Partner) == CurrentIri(old.Partner);
                case TransitionKind.Time:
                case TransitionKind.UserCancel:
                case TransitionKind.SendingFailed:
                    return true;
                default:
                    return Stripped(t.Label) == Stripped(old.Label);
            }
        }

        private static string? Stripped(string? label) => label == null ? null : Names.Strip(label);

        private string? CurrentIri(PassElement? e) => e == null ? null : Resolve(names, e.Iri);

        // ---------------------------------------------------------------- messages

        /// <summary>Rule E5 for messages: nothing new for finalized subjects and exchanges.</summary>
        private void CheckNewMessages(List<Subject> extensions)
        {
            var bases = new Dictionary<string, string>();
            foreach (var e in extensions)
            {
                if (e.ExtendedSubject is { } b) bases[e.Iri] = b.Iri;
            }
            foreach (var m in models)
            {
                var onExtensionLayers = new HashSet<PassElement>();
                var onOthers = new HashSet<PassElement>();
                foreach (var l in m.Layers)
                {
                    var extends = l.Kind == LayerKind.Extension || l.Subjects.Any(extensions.Contains);
                    (extends ? onExtensionLayers : onOthers).UnionWith(l.Related(StandardPass.contains));
                }
                var all = m.Elements<MessageExchange>();
                var added = all.Where(e => e.Sender is { } s && extensions.Contains(s) || e.Receiver is { } r && extensions.Contains(r)
                    || onExtensionLayers.Contains(e) && !onOthers.Contains(e)).ToList();
                foreach (var e in added)
                {
                    var from = End(e.Sender, bases);
                    var to = End(e.Receiver, bases);
                    if (from == null || to == null) continue;
                    var old = all.Where(o => !added.Contains(o) && from.Equals(o.Sender) && to.Equals(o.Receiver)).ToList();
                    if (old.Any(o => Equals(o.MessageType, e.MessageType))) continue;
                    var closed = from.IsFinalized ? from : to.IsFinalized ? to
                        : (PassElement?)old.FirstOrDefault(o => o.HasType(Alps.FinalizedMessageExchange));
                    if (closed == null) continue;
                    AddRemark("E5", RemarkKind.Error, e, "An extension layer adds the message "
                        + (e.MessageType is { } message ? Names.Quoted(message) : "without a name") + " from " + Names.Quoted(from) + " to "
                        + Names.Quoted(to) + ", but " + Names.Quoted(closed) + " is finalized.");
                }
            }
        }

        private Subject? End(Subject? s, Dictionary<string, string> bases) => s == null ? null : SubjectAt(Resolve(bases, s.Iri));
    }
}
