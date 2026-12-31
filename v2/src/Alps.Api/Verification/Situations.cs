using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>
    /// Flattens a choice segment (rule H1): every combination of where its paths are becomes a situation of its own, with
    /// steps between them. Segments in a path are flattened in the same way, as a part of the place where that path is.
    /// </summary>
    internal sealed class Situations
    {
        /// <summary>
        /// Where a path is: the state in it, or the path itself when it is finished. Before it starts there is null instead.
        /// <see cref="Inner"/> says where the paths of the state are if it is a choice segment itself, else it is empty.
        /// </summary>
        internal sealed class Place : IEquatable<Place>
        {
            private readonly int hash;

            public Place(State state, Place?[] inner)
            {
                State = state;
                Inner = inner;
                hash = unchecked(state.GetHashCode() * 31 + HashOf(inner));
            }

            public State State { get; }

            public Place?[] Inner { get; }

            public bool Equals(Place? other) => ReferenceEquals(this, other)
                || other != null && hash == other.hash && State.Equals(other.State) && Same(Inner, other.Inner);

            public override bool Equals(object? obj) => Equals(obj as Place);

            public override int GetHashCode() => hash;
        }

        /// <summary>The state the run entered last (null if it only finished a path) together with where all paths are.</summary>
        internal sealed class Situation : IEquatable<Situation>
        {
            private readonly int hash;

            public Situation(State? entered, Place?[] at)
            {
                Entered = entered;
                At = at;
                hash = unchecked((entered?.GetHashCode() ?? 0) * 31 + HashOf(at));
            }

            public State? Entered { get; }

            public Place?[] At { get; }

            public bool Equals(Situation? other) => ReferenceEquals(this, other)
                || other != null && hash == other.hash && object.Equals(Entered, other.Entered) && Same(At, other.At);

            public override bool Equals(object? obj) => Equals(obj as Situation);

            public override int GetHashCode() => hash;
        }

        /// <summary>A step to another situation. <c>By</c> is null for the start of a path.</summary>
        internal readonly record struct Step(Transition? By, Situation To);

        private readonly Segments segments;

        public Situations(Segments segments, State segment, int part)
        {
            this.segments = segments;
            Segment = segment;
            Part = part;
        }

        public State Segment { get; }

        public int Part { get; }

        /// <summary>The number of each situation.</summary>
        public Dictionary<Situation, int> Known { get; } = new Dictionary<Situation, int>();

        /// <summary>The situations whose steps are not known yet.</summary>
        public Queue<Situation> Todo { get; } = new Queue<Situation>();

        /// <summary>What stands for the time after the segment if an abstract model leaves that open, or -1.</summary>
        public int Gap { get; set; } = -1;

        private static int HashOf(Place?[] places)
        {
            unchecked
            {
                var h = 1;
                foreach (var p in places) h = h * 31 + (p?.GetHashCode() ?? 0);
                return h;
            }
        }

        private static bool Same(Place?[] a, Place?[] b)
        {
            if (a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (!object.Equals(a[i], b[i])) return false;
            }
            return true;
        }

        public Situation Start() => new Situation(Segment, Enter(Segment).Inner);

        private Place Enter(State s) => new Place(s, new Place?[segments.Paths(s).Count]);

        public List<Step> Steps(Situation now) => Steps(Segment, now.At);

        private List<Step> Steps(State of, Place?[] at)
        {
            var result = new List<Step>();
            for (var p = 0; p < at.Length; p++)
            {
                var path = segments.Paths(of)[p];
                var place = at[p];
                if (place == null)
                {
                    result.Add(new Step(null, new Situation(path.First, With(at, p, Enter(path.First)))));
                    continue;
                }
                if (place.State.Equals(path.State)) continue;
                var finished = CanLeave(place);
                foreach (var t in Exits(place.State))
                {
                    if (!finished && !IsAnytime(t)) continue;
                    var target = t.Target!;
                    result.Add(new Step(t, new Situation(target.Equals(path.State) ? null : target, With(at, p, Enter(target)))));
                }
                foreach (var s in Steps(place.State, place.Inner))
                {
                    result.Add(new Step(s.By, new Situation(s.To.Entered, With(at, p, new Place(place.State, s.To.At)))));
                }
            }
            return result;
        }

        private static Place?[] With(Place?[] at, int p, Place place)
        {
            var result = (Place?[])at.Clone();
            result[p] = place;
            return result;
        }

        public static List<Transition> Exits(State s) => s.OutgoingTransitions.Where(BehaviorCheck.IsFlow).ToList();

        /// <summary>A timeout or a cancellation leaves a segment whatever its paths have done.</summary>
        public static bool IsAnytime(Transition t) => t.Kind == TransitionKind.Time || t.Kind == TransitionKind.UserCancel;

        public bool CanLeave(Situation now) => CanLeave(new Place(Segment, now.At));

        /// <summary>Whether every path of a segment is finished or need not be (H2). Every other state can be left.</summary>
        private bool CanLeave(Place place)
        {
            for (var p = 0; p < place.Inner.Length; p++)
            {
                var path = segments.Paths(place.State)[p];
                var at = place.Inner[p];
                if (at == null)
                {
                    if (!path.OptionalToStart) return false;
                    // A state without an exit finishes its path.
                }
                else if (!at.State.Equals(path.State) && !path.OptionalToEnd && !(Exits(at.State).Count == 0 && CanLeave(at)))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Rule H7: where a guard continues that jumps to a state in a path. The other paths stay where they are; if the
        /// segment was not active (<paramref name="now"/> is null), they have not started.
        /// </summary>
        public Situation Jump(Situation? now, State target) =>
            new Situation(target, Jump(new Place(Segment, now == null ? Enter(Segment).Inner : now.At), target).Inner);

        private Place Jump(Place from, State target)
        {
            var paths = segments.Paths(from.State);
            for (var p = 0; p < paths.Count; p++)
            {
                foreach (var s in paths[p].Inner)
                {
                    if (s.Equals(target)) return new Place(from.State, With(from.Inner, p, Enter(target)));
                    if (!segments.PathsAround(target).Any(q => segments.Paths(s).Contains(q))) continue;
                    var now = from.Inner[p];
                    return new Place(from.State, With(from.Inner, p, Jump(now != null && now.State.Equals(s) ? now : Enter(s), target)));
                }
            }
            throw new ArgumentException(target.Iri);
        }

        /// <summary>Where the paths of a segment are while it is active in a situation, or null.</summary>
        public Place? Find(Situation now, State wanted) => Find(new Place(Segment, now.At), wanted);

        private static Place? Find(Place? place, State wanted)
        {
            if (place == null) return null;
            if (place.State.Equals(wanted)) return place;
            foreach (var p in place.Inner)
            {
                var found = Find(p, wanted);
                if (found != null) return found;
            }
            return null;
        }

        public bool IsFinished(Place place) => CanLeave(place);
    }
}
