using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>The choice segments of a behavior (rules H1 to H10): groups of paths that run in any sequence, their steps mixed.</summary>
    internal sealed class Segments
    {
        /// <summary>
        /// One path: where it starts, and the states in it, but not what lies in a choice segment among them. A transition to
        /// the path itself finishes it.
        /// </summary>
        internal sealed class Path : IEquatable<Path>
        {
            public Path(State state, State first, IReadOnlyList<State> inner, bool optionalToStart, bool optionalToEnd)
            {
                State = state;
                First = first;
                Inner = inner;
                OptionalToStart = optionalToStart;
                OptionalToEnd = optionalToEnd;
            }

            public State State { get; }

            public State First { get; }

            public IReadOnlyList<State> Inner { get; }

            public bool OptionalToStart { get; }

            public bool OptionalToEnd { get; }

            public bool Contains(State s) => s.Equals(State) || Inner.Contains(s);

            /// <summary>The transitions inside the path, with those that finish it, but without the one to its first state.</summary>
            public List<Transition> Transitions(SubjectBehavior behavior) => behavior.Transitions.Where(t => t.Source is { } source
                && Inner.Contains(source) && t.Target is { } target && Contains(target)).ToList();

            public bool Equals(Path? other) => other != null && State.Equals(other.State) && First.Equals(other.First)
                && Inner.SequenceEqual(other.Inner) && OptionalToStart == other.OptionalToStart && OptionalToEnd == other.OptionalToEnd;

            public override bool Equals(object? obj) => Equals(obj as Path);

            public override int GetHashCode() => State.GetHashCode();
        }

        /// <summary>Something wrong with a behavior itself, whatever it implements (H6).</summary>
        /// <param name="Element">What is wrong.</param>
        /// <param name="Message">Why.</param>
        /// <param name="Incomplete">Whether something is only missing, which is no mistake in a specification.</param>
        internal sealed record Problem(PassElement Element, string Message, bool Incomplete = false);

        private static readonly IReadOnlyList<Path> NoPaths = new List<Path>();

        private readonly LinkedHashMap<State, List<Path>> paths = new LinkedHashMap<State, List<Path>>();
        private readonly LinkedHashMap<State, Path> pathOf = new LinkedHashMap<State, Path>();
        private readonly List<Problem> problems = new List<Problem>();

        private Segments()
        {
        }

        public static Segments Of(SubjectBehavior behavior)
        {
            var result = new Segments();
            var states = BehaviorCheck.States(behavior);
            foreach (var s in states)
            {
                if (s.Kind == StateKind.ChoiceSegment) result.Read(s, behavior);
            }
            foreach (var s in states)
            {
                if (s.Kind == StateKind.ChoiceSegmentPath && !result.paths.Values.SelectMany(p => p).Any(p => p.State.Equals(s))
                    && !result.problems.Any(p => p.Element.Equals(s)))
                {
                    result.problems.Add(new Problem(s, "The path " + Names.Quoted(s) + " lies in no choice segment of its behavior."));
                }
            }
            foreach (var s in result.paths.Keys)
            {
                if (!result.PathsAround(s).Any(result.paths[s].Contains)) continue;
                result.problems.Add(new Problem(s, "The choice segment " + Names.Quoted(s) + " lies in itself."));
                return result;
            }
            if (!result.IsEmpty) result.Check(behavior);
            return result;
        }

        private void Read(State segment, SubjectBehavior behavior)
        {
            var own = new List<Path>();
            foreach (var p in segment.InnerStates)
            {
                if (p.Kind != StateKind.ChoiceSegmentPath)
                {
                    problems.Add(new Problem(p, Names.Quoted(p) + " lies in the choice segment " + Names.Quoted(segment) + ", but in none of its paths."));
                    continue;
                }
                var inner = new LinkedHashSet<State>();
                var deeper = new HashSet<State>(); // some tools list these in the outer path too
                var todo = new Queue<State>(p.InnerStates);
                while (todo.Count > 0)
                {
                    var s = todo.Dequeue();
                    if (!inner.Add(s)) continue;
                    if (s.Kind == StateKind.ChoiceSegment)
                    {
                        deeper.UnionWith(Within(s));
                        continue;
                    }
                    foreach (var i in s.InnerStates) todo.Enqueue(i);
                }
                inner.RemoveWhere(deeper.Contains);
                var first = p.InitialInnerState ?? behavior.Transitions.Where(t => p.Equals(t.Source)).Select(t => t.Target).FirstOrDefault(t => t != null);
                if (first == null || !inner.Contains(first))
                {
                    problems.Add(new Problem(p, "The path " + Names.Quoted(p) + " has no first state."));
                    continue;
                }
                var path = new Path(p, first, inner.ToList(),
                    IsTrue(p, StandardPass.isOptionalToStartChoiceSegmentPath, StandardPass.OptionalToStartChoiceSegmentPath),
                    IsTrue(p, StandardPass.isOptionalToEndChoiceSegmentPath, StandardPass.OptionalToEndChoiceSegmentPath));
                own.Add(path);
                pathOf[p] = path;
                foreach (var s in inner)
                {
                    if (pathOf.Get(s) is { } other)
                    {
                        problems.Add(new Problem(s, Names.Quoted(s) + " lies in the paths " + Names.Quoted(other.State) + " and " + Names.Quoted(p) + "."));
                    }
                    pathOf[s] = path;
                }
            }
            paths[segment] = own;
        }

        /// <summary>Everything in a state, on all levels.</summary>
        public static LinkedHashSet<State> Within(State s)
        {
            var result = new LinkedHashSet<State>();
            var todo = new Queue<State>(s.InnerStates);
            while (todo.Count > 0)
            {
                var inner = todo.Dequeue();
                if (!result.Add(inner)) continue;
                foreach (var i in inner.InnerStates) todo.Enqueue(i);
            }
            return result;
        }

        private static bool IsTrue(State path, string property, string type) =>
            path.HasType(type) || path.Values(property).Any(v => v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1");

        private void Check(SubjectBehavior behavior)
        {
            foreach (var t in behavior.Transitions)
            {
                if (!BehaviorCheck.IsFlow(t) || t.Source is not { } source || t.Target is not { } target) continue;
                var from = pathOf.Get(source);
                var to = pathOf.Get(target);
                if (ReferenceEquals(from, to)) continue;
                problems.Add(new Problem(t, "The transition " + Names.Quoted(t) + (from != null ? " leaves the path " + Names.Quoted(from.State)
                    : " leads into the path " + Names.Quoted(to!.State)) + ". Only the whole choice segment can be entered and left."));
            }
            foreach (var p in pathOf)
            {
                if (p.Key.IsEndState || p.Key.Kind == StateKind.ReturnToOrigin)
                {
                    problems.Add(new Problem(p.Key, Names.Quoted(p.Key) + " ends the behavior inside the path " + Names.Quoted(p.Value.State) + "."));
                }
            }
            foreach (var segment in paths.Keys)
            {
                if (!pathOf.ContainsKey(segment) && !segment.IsEndState && !segment.OutgoingTransitions.Any(BehaviorCheck.IsFlow))
                {
                    problems.Add(new Problem(segment, "No transition leaves the choice segment " + Names.Quoted(segment) + ".", true));
                }
            }
        }

        public bool IsEmpty => paths.Count == 0;

        public IReadOnlyList<Problem> Problems => problems;

        public IReadOnlyList<State> All => paths.Keys;

        public IReadOnlyList<Path> Paths(State segment) => paths.Get(segment) ?? NoPaths;

        /// <summary>The paths around a state, from the inside to the outside; more than one if choice segments are nested.</summary>
        public List<Path> PathsAround(State s)
        {
            var result = new List<Path>();
            var p = pathOf.Get(s);
            while (p != null && !result.Contains(p))
            {
                result.Add(p);
                p = pathOf.Get(SegmentOf(p));
            }
            return result;
        }

        public State SegmentOf(Path path) => paths.First(e => e.Value.Contains(path)).Key;

        /// <summary>The path a state lies in or is; null for all others. If segments are nested, it is the innermost one.</summary>
        public Path? PathOf(State s) => pathOf.Get(s);

        /// <summary>
        /// Rule H7: a guard guards a choice segment as a whole or not at all. Returns the guard with the segments and all
        /// states in them, or null after adding what is wrong to <paramref name="wrong"/>.
        /// </summary>
        public Guard? WithInside(Guard guard, List<string> wrong)
        {
            var states = new LinkedHashSet<State>(guard.States);
            foreach (var segment in paths.Keys)
            {
                if (pathOf.ContainsKey(segment)) continue; // guarded with the segment around it
                var inside = Within(segment);
                // A path or segment that is named stands for all states in it.
                var named = new HashSet<State>();
                foreach (var s in inside)
                {
                    if (!guard.States.Contains(s)) continue;
                    named.Add(s);
                    if (s.Kind != StateKind.Group) named.UnionWith(Within(s));
                }
                if (!guard.States.Contains(segment))
                {
                    if (named.Count == 0) continue;
                    if (inside.Any(s => !named.Contains(s) && s.Kind != StateKind.Group && s.Kind != StateKind.ChoiceSegment
                        && s.Kind != StateKind.ChoiceSegmentPath))
                    {
                        wrong.Add("guards only a part of the choice segment " + Names.Quoted(segment) + ". It must guard all of it or nothing");
                    }
                }
                states.Add(segment);
                states.AddAll(inside);
            }
            return wrong.Count == 0
                ? new Guard(guard.Behavior, guard.First, states.ToList(), guard.Whole, guard.Returns, guard.Jumps, guard.Ends) : null;
        }

        public bool IsInside(Transition t) => t.Source is { } source && pathOf.ContainsKey(source) || t.Target is { } target && pathOf.ContainsKey(target);
    }
}
