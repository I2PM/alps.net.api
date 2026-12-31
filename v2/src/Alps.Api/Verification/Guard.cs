using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>A guard of a subject, seen from the behavior it guards (rules B20 to B23).</summary>
    internal sealed class Guard
    {
        public Guard(SubjectBehavior behavior, State first, IReadOnlyList<State> states, bool whole, bool returns, IReadOnlyList<State> jumps, bool ends)
        {
            Behavior = behavior;
            First = first;
            States = states;
            Whole = whole;
            Returns = returns;
            Jumps = jumps;
            Ends = ends;
        }

        /// <summary>What the guard does.</summary>
        public SubjectBehavior Behavior { get; }

        /// <summary>The state it starts in.</summary>
        public State First { get; }

        /// <summary>The states it guards; empty if it guards the whole behavior.</summary>
        public IReadOnlyList<State> States { get; }

        /// <summary>Whether it guards the whole behavior.</summary>
        public bool Whole { get; }

        /// <summary>Whether it can return to the interrupted state.</summary>
        public bool Returns { get; }

        /// <summary>The states of the guarded behavior where it can continue instead.</summary>
        public IReadOnlyList<State> Jumps { get; }

        /// <summary>Whether the process can end inside the guard.</summary>
        public bool Ends { get; }

        public static bool IsGuard(SubjectBehavior b) => b.Kind == BehaviorKind.Guard || b.Subject?.Kind == SubjectKind.GuardExtension;

        /// <summary>Whether a guard can interrupt the normal behavior of its subject at all (B27).</summary>
        internal enum Status
        {
            Active,
            Deactivated,
            Unclear,
        }

        /// <summary>
        /// Rule B27: a guard on a layer with a lower priority (a greater number) than the normal behavior is deactivated. With
        /// extension layers the normal behavior can lie on several layers. If a priority is missing, the guard is active.
        /// </summary>
        public static Status StatusOf(SubjectBehavior guard, Subject subject, ProcessModel model)
        {
            var layers = model.Layers;
            var normal = layers.Where(l => l.Subjects.Contains(subject)).ToList();
            var holder = guard.Subject;
            var own = holder == null || holder.Equals(subject) ? new List<ModelLayer>() : layers.Where(l => l.Subjects.Contains(holder)).ToList();
            if (own.Any(normal.Contains)) return Status.Active;
            var priority = own.Min(l => l.Priority);
            var others = normal.Where(l => l.Priority != null).Select(l => l.Priority!.Value).ToList();
            if (priority == null || others.All(p => priority < p)) return Status.Active;
            return others.All(p => priority > p) ? Status.Deactivated : Status.Unclear;
        }

        /// <summary>The guard behaviors of a subject that can become active: its own and those of its guard extensions.</summary>
        public static List<SubjectBehavior> Of(Subject subject, ProcessModel model) =>
            All(subject, model).Where(b => StatusOf(b, subject, model) != Status.Deactivated).ToList();

        /// <summary>The guard behaviors of a subject, including deactivated ones.</summary>
        public static List<SubjectBehavior> All(Subject subject, ProcessModel model)
        {
            var result = new LinkedHashSet<SubjectBehavior>(subject.Behaviors);
            foreach (var s in model.Subjects)
            {
                if (subject.Equals(s.ExtendedSubject)) result.AddAll(s.Behaviors);
            }
            return result.Where(b => IsGuard(b) && b.States.Count > 0).ToList();
        }

        /// <summary>A behavior and all macros it calls, directly or through other macros.</summary>
        public static LinkedHashSet<SubjectBehavior> WithMacros(SubjectBehavior behavior)
        {
            var result = new LinkedHashSet<SubjectBehavior>();
            var todo = new Queue<SubjectBehavior>();
            todo.Enqueue(behavior);
            while (todo.Count > 0)
            {
                var b = todo.Dequeue();
                if (!result.Add(b)) continue;
                foreach (var s in BehaviorCheck.States(b))
                {
                    if (s.MacroBehavior is { } macro) todo.Enqueue(macro);
                }
            }
            return result;
        }

        /// <summary>Whether it is limited to certain states and one of them is in this behavior or a macro it calls.</summary>
        public bool IsLimitedTo(SubjectBehavior behavior) =>
            !Whole && WithMacros(behavior).SelectMany(BehaviorCheck.States).Any(States.Contains);

        /// <summary>The first state of a guard: its initial state, or its only guard receive state.</summary>
        public static State? FirstOf(SubjectBehavior guard)
        {
            var initial = guard.InitialState;
            if (initial != null) return initial;
            var receives = guard.States.Where(s => s.TypeIris.Any(t => t.EndsWith("#GuardReceiveState", StringComparison.Ordinal))).ToList();
            return receives.Count == 1 ? receives[0] : null;
        }

        /// <summary>Reads a guard whose elements are all supported.</summary>
        public static Guard Read(SubjectBehavior guard)
        {
            var returns = false;
            var ends = false;
            var jumps = new LinkedHashSet<State>();
            var first = FirstOf(guard)!;
            var seen = new HashSet<State> { first };
            var todo = new Queue<State>();
            todo.Enqueue(first);
            while (todo.Count > 0)
            {
                var s = todo.Dequeue();
                var next = s.OutgoingTransitions.Where(BehaviorCheck.IsFlow).Select(t => t.Target).OfType<State>().ToList();
                if (s.Kind == StateKind.ReturnToOrigin)
                {
                    returns = true;
                }
                else if (s.Kind == StateKind.Reference)
                {
                    if (s.ReferencedState is { } target) jumps.Add(target);
                }
                else if (s.IsEndState || next.Count == 0)
                {
                    ends = true;
                }
                foreach (var n in next)
                {
                    if (seen.Add(n)) todo.Enqueue(n);
                }
            }
            return new Guard(guard, first, guard.GuardedStates, guard.Related(StandardPass.guardsState).Count == 0, returns, jumps.ToList(), ends);
        }

        /// <summary>
        /// Rule B24: whether this guard is on a layer with a higher priority (a smaller number) than the other one, so that it
        /// can interrupt it. Null if the model does not say.
        /// </summary>
        public bool? IsAbove(Guard other, ProcessModel model)
        {
            var own = Layer(model);
            var theirs = other.Layer(model);
            return own == null || theirs == null ? (bool?)null : own < theirs;
        }

        private int? Layer(ProcessModel model)
        {
            var subject = Behavior.Subject;
            return subject == null ? null : model.Layers.Where(l => l.Subjects.Contains(subject)).Min(l => l.Priority);
        }

        /// <summary>Whether the interrupted state is always resumed, so that the guard changes nothing.</summary>
        public bool AlwaysReturns => Returns && !Ends && Jumps.Count == 0;
    }
}
