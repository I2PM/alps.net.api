using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>
    /// The runs through a behavior, as a graph of numbered states. The questions the behavior rules ask are answered by
    /// searching pairs of a state and a memory (which of the interesting states the run has visited).
    /// </summary>
    internal sealed class Flow
    {
        /// <summary>A state of the behavior together with what the run remembers.</summary>
        internal readonly record struct Step(int State, int Memory);

        internal enum FailureKind
        {
            /// <summary>The run can end without it.</summary>
            Ends,
            /// <summary>It can never happen, whatever the run does.</summary>
            Unreachable,
            /// <summary>The run can get to where it can never happen any more.</summary>
            Trapped,
        }

        /// <summary>Why an obligation can fail, with an example run.</summary>
        internal sealed record Failure(FailureKind Kind, List<int> Run);

        /// <summary>The states after each state, sorted and without duplicates.</summary>
        private readonly List<List<int>> next = new List<List<int>>();
        private readonly List<bool> ends = new List<bool>();
        /// <summary>States that stand for a guard interrupting the state before.</summary>
        private readonly List<bool> guards = new List<bool>();
        /// <summary>Those of them that the specification has too, so that what they skip is allowed.</summary>
        private readonly List<bool> permitted = new List<bool>();
        /// <summary>Places where a more detailed model can still add something, so that nothing is certain about them (C2).</summary>
        private readonly List<bool> gaps = new List<bool>();

        public int Initial { get; set; } = -1;

        public int AddState(bool end)
        {
            next.Add(new List<int>());
            ends.Add(end);
            guards.Add(false);
            permitted.Add(false);
            gaps.Add(false);
            return next.Count - 1;
        }

        /// <summary>Adds the interruption of <paramref name="interrupted"/> by a guard.</summary>
        public int AddGuard(int interrupted, bool end, bool allowed)
        {
            var guard = AddState(end);
            guards[guard] = true;
            if (allowed) permitted[guard] = true;
            AddTransition(interrupted, guard);
            return guard;
        }

        public void SetEnd(int state) => ends[state] = true;

        public void SetGap(int state) => gaps[state] = true;

        public bool IsGap(int state) => gaps[state];

        public bool IsPermitted(int state) => permitted[state];

        /// <summary>The guards that can interrupt a state without the specification having them.</summary>
        public List<int> AdditionalGuards(int state) => next[state].Where(n => guards[n] && !permitted[n]).ToList();

        public List<int> Next(int state) => next[state];

        public void AddTransition(int from, int to)
        {
            var list = next[from];
            var place = list.BinarySearch(to);
            if (place < 0) list.Insert(~place, to);
        }

        // Waiting for a guard is no way on.
        public bool CanEnd(int state) => ends[state] || !guards[state] && next[state].All(n => guards[n]);

        /// <summary>All states a run can be in after <paramref name="from"/>, including the start states themselves.</summary>
        public HashSet<int> Reachable(IEnumerable<int> from)
        {
            var seen = new HashSet<int>(from);
            var todo = new Queue<int>(seen);
            while (todo.Count > 0)
            {
                foreach (var n in next[todo.Dequeue()])
                {
                    if (seen.Add(n)) todo.Enqueue(n);
                }
            }
            return seen;
        }

        /// <summary>Whether a run can come back to a state (all numbers of it are the <paramref name="same"/>), other than by a permitted guard.</summary>
        public bool IsInLoop(int state, Func<int, bool> same) =>
            next[state].Any(n => Find(n, 0, (s, m) => 0, s => same(s.State), s => false) != null);

        /// <summary>The shortest run from the initial state to a state, without the state itself; empty if there is none.</summary>
        public List<int> RunTo(int state)
        {
            if (Initial < 0) return new List<int>();
            var run = FindAll(Initial, 0, (s, m) => 0, s => s.State == state, s => false);
            return run == null ? new List<int>() : run.GetRange(0, run.Count - 1);
        }

        /// <summary>
        /// The shortest run from <paramref name="start"/> to a step that <paramref name="wanted"/> accepts, or null. The memory
        /// of a step follows from the state entered and the memory before; runs are not followed beyond steps that
        /// <paramref name="stop"/> accepts, nor into permitted guards.
        /// </summary>
        public List<int>? Find(int start, int memory, Func<int, int, int> remember, Func<Step, bool> wanted, Func<Step, bool> stop) =>
            First(Explore(start, memory, remember, wanted, s => stop(s) || permitted[s.State]), s => wanted(s) && !permitted[s.State]);

        /// <summary>The same, but also through permitted guards.</summary>
        public List<int>? FindAll(int start, int memory, Func<int, int, int> remember, Func<Step, bool> wanted, Func<Step, bool> stop) =>
            First(Explore(start, memory, remember, wanted, stop), wanted);

        private static List<int>? First(LinkedHashMap<Step, Step?> from, Func<Step, bool> wanted)
        {
            foreach (var s in from.Keys)
            {
                if (wanted(s)) return Run(from, s);
            }
            return null;
        }

        /// <summary>
        /// Whether every run from <paramref name="start"/> fulfils an obligation. A step owes something as long as
        /// <paramref name="owing"/> accepts it; <paramref name="settling"/> accepts the steps after which a run need not be
        /// followed. A permitted guard settles everything.
        /// </summary>
        /// <returns>Null if every run does, else why not.</returns>
        public Failure? Obligation(int start, int memory, Func<int, int, int> remember, Func<Step, bool> owing, Func<Step, bool> settling)
        {
            bool Open(Step s) => owing(s) && !permitted[s.State];
            bool Settled(Step s) => settling(s) || permitted[s.State];
            var from = Explore(start, memory, remember, s => false, Settled);
            var good = new HashSet<Step>();
            var back = new Dictionary<Step, List<Step>>();
            foreach (var s in from.Keys)
            {
                if (!Open(s)) good.Add(s);
                if (Settled(s)) continue;
                foreach (var n in next[s.State])
                {
                    var t = new Step(n, remember(n, s.Memory));
                    if (!back.TryGetValue(t, out var list)) back[t] = list = new List<Step>();
                    list.Add(s);
                }
            }
            // Everything from which a step that owes nothing can be reached.
            var todo = new Queue<Step>(good);
            while (todo.Count > 0)
            {
                if (!back.TryGetValue(todo.Dequeue(), out var list)) continue;
                foreach (var s in list)
                {
                    if (good.Add(s)) todo.Enqueue(s);
                }
            }
            foreach (var s in from.Keys)
            {
                if (Open(s) && CanEnd(s.State)) return new Failure(FailureKind.Ends, Run(from, s));
            }
            if (!good.Contains(from.Keys[0])) return new Failure(FailureKind.Unreachable, new List<int> { start });
            foreach (var s in from.Keys)
            {
                if (!good.Contains(s)) return new Failure(FailureKind.Trapped, Run(from, s));
            }
            return null;
        }

        /// <summary>All steps in the order of a breadth-first search, each with the step it was first reached from.</summary>
        private LinkedHashMap<Step, Step?> Explore(int start, int memory, Func<int, int, int> remember, Func<Step, bool> wanted,
            Func<Step, bool> stop)
        {
            var from = new LinkedHashMap<Step, Step?>();
            var first = new Step(start, remember(start, memory));
            from[first] = null;
            var todo = new Queue<Step>();
            todo.Enqueue(first);
            while (todo.Count > 0)
            {
                var s = todo.Dequeue();
                if (wanted(s)) return from;
                if (stop(s)) continue;
                foreach (var n in next[s.State])
                {
                    var t = new Step(n, remember(n, s.Memory));
                    if (from.ContainsKey(t)) continue;
                    from[t] = s;
                    todo.Enqueue(t);
                }
            }
            return from;
        }

        private static List<int> Run(LinkedHashMap<Step, Step?> from, Step end)
        {
            var run = new List<int>();
            for (Step? s = end; s != null; s = from[s.Value]) run.Add(s.Value.State);
            run.Reverse();
            return run;
        }
    }
}
