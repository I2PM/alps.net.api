using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>
    /// The runs of several subjects that work together, as a graph (rule S11). A situation is the state each of them is in
    /// and the messages between them that wait in an input pool. A node of the graph is a step that led to a situation: one
    /// subject left a state and entered the next one.
    /// </summary>
    internal sealed class JointRuns
    {
        /// <summary>More steps than this would take too long.</summary>
        private const int MaxNodes = 150_000;
        /// <summary>So many equal messages may wait; see <see cref="unbounded"/>.</summary>
        private const int MaxWaiting = 2;

        /// <summary>What the graph is built from. The states of all parts are numbered together.</summary>
        internal interface IParts
        {
            IReadOnlyList<Subject> Subjects { get; }

            /// <summary>Message exchanges of Y, for every subject in a group.</summary>
            IReadOnlyList<Exchange> Exchanges { get; }

            State State(int number);

            int Part(int number);

            int Initial(int part);

            IReadOnlyList<Transition> Exits(int number);

            int Target(Transition t);

            /// <summary>Whether a state implements one of X.</summary>
            bool Matters(int number);

            /// <summary>Whether a message can be received as another one.</summary>
            bool Fits(PassElement? sent, PassElement? expected);

            /// <summary>Whether X itself says when this message comes.</summary>
            bool IsInSpecification(Transition receive);
        }

        /// <summary>A step. <c>Left</c> is -1 and <c>By</c> null for the start, where every part enters its first state.</summary>
        internal sealed record Node(int Situation, IReadOnlyList<int> Entered, int Left, Transition? By);

        internal readonly record struct Step(int Node, int Memory);

        internal delegate int Memory(Node node, int memory);

        /// <summary>Messages of one kind from one part to another.</summary>
        private sealed record Channel(int From, int To, PassElement? Message);

        /// <summary>That a part tells something to a subject outside.</summary>
        private sealed record News(int From, string Outsider);

        /// <summary>Compares situations by their numbers.</summary>
        private sealed class SituationComparer : IEqualityComparer<int[]>
        {
            public bool Equals(int[]? a, int[]? b) => ReferenceEquals(a, b) || a != null && b != null && a.SequenceEqual(b);

            public int GetHashCode(int[] values)
            {
                unchecked
                {
                    var h = 1;
                    foreach (var v in values) h = h * 31 + v;
                    return h;
                }
            }
        }

        private readonly IParts parts;
        private readonly int count;
        /// <summary>If true, two waiting messages stand for two or more. This allows all possible runs and maybe others.</summary>
        private readonly bool unbounded;
        /// <summary>If true, what comes from outside may have to wait until another part has sent something there.</summary>
        private readonly bool afterNews;

        private readonly List<Channel> channels = new List<Channel>();
        private readonly List<News> news = new List<News>();
        private readonly Dictionary<Transition, int> conditions = new Dictionary<Transition, int>();
        private readonly Dictionary<int, bool> aside = new Dictionary<int, bool>();

        private readonly Dictionary<int[], int> numbers = new Dictionary<int[], int>(new SituationComparer());
        private readonly List<int[]> situations = new List<int[]>();
        private readonly List<int[]> next = new List<int[]>();
        private readonly List<bool> ends = new List<bool>();
        private readonly List<Node> nodes = new List<Node>();
        private readonly Dictionary<(int, Transition), int> nodeNumbers = new Dictionary<(int, Transition), int>();
        private readonly LinkedHashMap<Step, Step?> before = new LinkedHashMap<Step, Step?>();

        public JointRuns(IParts parts, bool unbounded, bool afterNews)
        {
            this.parts = parts;
            count = parts.Subjects.Count;
            this.unbounded = unbounded;
            this.afterNews = afterNews;
            ReadMessages();
            var start = new int[count + channels.Count + 1];
            for (var p = 0; p < count; p++) start[p] = parts.Initial(p);
            nodes.Add(new Node(NumberOf(start), start.Take(count).ToList(), -1, null));
            for (var s = 0; s < situations.Count && !TooLarge; s++) Expand(s);
            if (!TooLarge) before = Explore(new[] { 0 }, (n, m) => 0, s => false);
        }

        /// <summary>Subjects outside through which one part may have to wait for another.</summary>
        public LinkedHashSet<Subject> Informed { get; } = new LinkedHashSet<Subject>();

        public IReadOnlyList<Node> Nodes => nodes;

        /// <summary>Whether runs were left out, because too many messages were waiting.</summary>
        public bool Incomplete { get; private set; }

        public bool TooLarge { get; private set; }

        // ---------------------------------------------------------------- messages

        /// <summary>The parts a transition can exchange its message with; -1 stands for everybody outside.</summary>
        private LinkedHashSet<int> Partners(Transition t, int self)
        {
            var result = new LinkedHashSet<int>();
            var partner = t.Partner;
            if (partner == null)
            {
                result.Add(-1);
                if (t.Kind == TransitionKind.Receive) result.AddAll(Enumerable.Range(0, count));
            }
            else
            {
                var all = Groups.Content(partner);
                if (all.Count == 0) all.Add(partner);
                foreach (var s in all)
                {
                    if (!Groups.IsGroup(s) || s.Members.Count == 0) result.Add(PartOf(s));
                }
            }
            if (result.Remove(self)) result.Add(-1);
            return result;
        }

        /// <summary>The number of a part, or -1.</summary>
        private int PartOf(PassElement s)
        {
            for (var p = 0; p < count; p++)
            {
                if (parts.Subjects[p].Equals(s)) return p;
            }
            return -1;
        }

        private bool IsPart(PassElement s) => PartOf(s) >= 0;

        private void ReadMessages()
        {
            var receives = new List<(Transition Transition, int Receiver)>();
            var seen = new HashSet<int>();
            var todo = new Queue<int>();
            for (var p = 0; p < count; p++)
            {
                seen.Add(parts.Initial(p));
                todo.Enqueue(parts.Initial(p));
            }
            while (todo.Count > 0)
            {
                var state = todo.Dequeue();
                var self = parts.Part(state);
                foreach (var t in parts.Exits(state))
                {
                    if (seen.Add(parts.Target(t))) todo.Enqueue(parts.Target(t));
                    if (t.Kind == TransitionKind.Send)
                    {
                        foreach (var p in Partners(t, self))
                        {
                            if (p >= 0)
                            {
                                if (ChannelOf(self, p, t.MessageType) < 0) channels.Add(new Channel(self, p, t.MessageType));
                                continue;
                            }
                            foreach (var outsider in Outsiders(t))
                            {
                                if (!news.Contains(new News(self, outsider))) news.Add(new News(self, outsider));
                            }
                        }
                    }
                    else if (t.Kind == TransitionKind.Receive && Partners(t, self).Contains(-1))
                    {
                        receives.Add((t, self));
                    }
                }
            }
            if (news.Count > 31) return; // then everything may come from outside at any time
            foreach (var (t, receiver) in receives)
            {
                var partner = t.Partner;
                if (partner == null || parts.IsInSpecification(t)) continue;
                var needed = 0;
                for (var n = 0; n < news.Count; n++)
                {
                    if (news[n].From == receiver) continue;
                    var reached = ReachedFrom(news[n].Outsider);
                    if (Outsiders(t).Any(reached.Contains)) needed |= 1 << n;
                }
                if (needed == 0) continue;
                conditions[t] = needed;
                Informed.Add(partner);
            }
        }

        private LinkedHashSet<string> Outsiders(Transition t)
        {
            var result = new LinkedHashSet<string>();
            if (t.Partner is not { } s) return result;
            if (!IsPart(s)) result.Add(s.Iri);
            result.AddAll(Groups.Content(s).Where(c => !IsPart(c)).Select(c => c.Iri));
            return result;
        }

        /// <summary>Everybody outside who may learn of something this subject was told.</summary>
        private HashSet<string> ReachedFrom(string outsider)
        {
            var result = new HashSet<string> { outsider };
            for (var more = true; more;)
            {
                more = false;
                foreach (var e in parts.Exchanges)
                {
                    if (result.Contains(e.Sender.Iri) && !IsPart(e.Receiver)) more |= result.Add(e.Receiver.Iri);
                }
            }
            return result;
        }

        private int ChannelOf(int from, int to, PassElement? message) => channels.IndexOf(new Channel(from, to, message));

        // ---------------------------------------------------------------- building

        private int NumberOf(int[] values)
        {
            if (numbers.TryGetValue(values, out var number)) return number;
            situations.Add(values);
            return numbers[values] = situations.Count - 1;
        }

        private void Expand(int number)
        {
            var now = situations[number];
            for (var p = 0; p < count; p++)
            {
                if (!IsAside(now[p])) continue;
                var t = parts.Exits(now[p])[0];
                next.Add(new[] { NodeOf(Moved(now, p, t), now[p], t) });
                ends.Add(false);
                TooLarge |= nodes.Count > MaxNodes;
                return;
            }
            var steps = new List<int>();
            var end = true;
            for (var p = 0; p < count; p++)
            {
                var state = now[p];
                var earlier = steps.Count;
                var mustGoOn = false; // a message for it is waiting
                var open = false;     // what it waits for may still come, or was left out
                foreach (var t in parts.Exits(state))
                {
                    switch (t.Kind)
                    {
                        case TransitionKind.Send:
                            foreach (var partner in Partners(t, p))
                            {
                                var then = Moved(now, p, t);
                                if (partner >= 0)
                                {
                                    var c = count + ChannelOf(p, partner, t.MessageType);
                                    if (then[c] < MaxWaiting)
                                    {
                                        then[c]++;
                                    }
                                    else if (!unbounded)
                                    {
                                        Incomplete = true;
                                        open = true;
                                        continue;
                                    }
                                }
                                else if (afterNews && news.Count <= 31)
                                {
                                    foreach (var outsider in Outsiders(t)) then[then.Length - 1] |= 1 << news.IndexOf(new News(p, outsider));
                                }
                                steps.Add(NodeOf(then, state, t));
                            }
                            break;
                        case TransitionKind.Receive:
                            var partners = Partners(t, p);
                            for (var c = 0; c < channels.Count; c++)
                            {
                                var channel = channels[c];
                                if (channel.To != p || now[count + c] == 0 || !partners.Contains(channel.From)
                                    || !parts.Fits(channel.Message, t.MessageType)) continue;
                                mustGoOn = true;
                                var then = Moved(now, p, t);
                                then[count + c]--;
                                steps.Add(NodeOf(then, state, t));
                                if (unbounded && now[count + c] == MaxWaiting) steps.Add(NodeOf(Moved(now, p, t), state, t));
                            }
                            if (partners.Contains(-1))
                            {
                                var needed = afterNews ? conditions.GetOr(t, 0) : 0;
                                if (needed == 0 || (now[now.Length - 1] & needed) != 0) steps.Add(NodeOf(Moved(now, p, t), state, t));
                                else open = true;
                            }
                            break;
                        default:
                            steps.Add(NodeOf(Moved(now, p, t), state, t));
                            break;
                    }
                }
                var stuck = steps.Count == earlier && !open;
                end &= stuck || parts.State(state).IsEndState && !mustGoOn;
            }
            next.Add(new LinkedHashSet<int>(steps).ToArray());
            ends.Add(end);
            TooLarge |= nodes.Count > MaxNodes;
        }

        /// <summary>
        /// Whether a part is in a state where only one thing can happen, which matters neither to X nor to the other parts. Then
        /// it makes no difference when it happens, and only the runs where it happens at once are followed.
        /// </summary>
        private bool IsAside(int state)
        {
            if (aside.TryGetValue(state, out var known)) return known;
            // Not in a circle of such states: the others would never get their turn.
            var seen = new HashSet<int>();
            var circle = false;
            for (var now = state; !circle && IsAsideAlone(now); now = parts.Target(parts.Exits(now)[0])) circle = !seen.Add(now);
            return aside[state] = !circle && seen.Count > 0;
        }

        private bool IsAsideAlone(int state)
        {
            var exits = parts.Exits(state);
            if (exits.Count != 1 || parts.State(state).IsEndState || parts.Matters(state) || parts.Matters(parts.Target(exits[0]))) return false;
            var t = exits[0];
            if (t.Kind != TransitionKind.Send && t.Kind != TransitionKind.Receive) return true;
            // What is told outside, or awaited from there, matters if others may depend on it.
            var partners = Partners(t, parts.Part(state));
            return partners.Count == 1 && partners.Contains(-1)
                && !(afterNews && (t.Kind == TransitionKind.Send || conditions.ContainsKey(t)));
        }

        private int[] Moved(int[] now, int part, Transition t)
        {
            var then = (int[])now.Clone();
            then[part] = parts.Target(t);
            return then;
        }

        private int NodeOf(int[] then, int left, Transition by)
        {
            var s = NumberOf(then);
            if (nodeNumbers.TryGetValue((s, by), out var number)) return number;
            nodes.Add(new Node(s, new[] { parts.Target(by) }, left, by));
            return nodeNumbers[(s, by)] = nodes.Count - 1;
        }

        // ---------------------------------------------------------------- searching

        public int[] Next(int node) => next[nodes[node].Situation];

        /// <summary>Whether everything can stop here: every part is in an end state or waits for a message that never comes.</summary>
        public bool CanEnd(int node) => ends[nodes[node].Situation];

        /// <summary>The parts that are not in an end state after a step.</summary>
        public List<State> Unfinished(int node) =>
            situations[nodes[node].Situation].Take(count).Select(parts.State).Where(s => !s.IsEndState).ToList();

        public List<int> NodesWhere(Func<Node, bool> wanted) => Enumerable.Range(0, nodes.Count).Where(n => wanted(nodes[n])).ToList();

        /// <summary>All steps from these on, each with the one before it. The memory of the first ones starts with 0.</summary>
        public LinkedHashMap<Step, Step?> Explore(IEnumerable<int> from, Memory memory, Func<Step, bool> stop)
        {
            var result = new LinkedHashMap<Step, Step?>();
            var todo = new Queue<Step>();
            foreach (var n in from)
            {
                var s = new Step(n, memory(nodes[n], 0));
                if (result.ContainsKey(s)) continue;
                result[s] = null;
                todo.Enqueue(s);
            }
            while (todo.Count > 0)
            {
                var s = todo.Dequeue();
                if (stop(s)) continue;
                foreach (var n in Next(s.Node))
                {
                    var t = new Step(n, memory(nodes[n], s.Memory));
                    if (result.ContainsKey(t)) continue;
                    result[t] = s;
                    todo.Enqueue(t);
                }
            }
            return result;
        }

        /// <summary>The steps from which a step can be reached that owes nothing.</summary>
        public HashSet<Step> Hopeful(LinkedHashMap<Step, Step?> steps, Memory memory, Func<Step, bool> owing, Func<Step, bool> stop)
        {
            var back = new Dictionary<Step, List<Step>>();
            var good = new HashSet<Step>();
            foreach (var s in steps.Keys)
            {
                if (!owing(s)) good.Add(s);
                if (stop(s)) continue;
                foreach (var n in Next(s.Node))
                {
                    var t = new Step(n, memory(nodes[n], s.Memory));
                    if (!back.TryGetValue(t, out var list)) back[t] = list = new List<Step>();
                    list.Add(s);
                }
            }
            var todo = new Queue<Step>(good);
            while (todo.Count > 0)
            {
                if (!back.TryGetValue(todo.Dequeue(), out var list)) continue;
                foreach (var s in list)
                {
                    if (good.Add(s)) todo.Enqueue(s);
                }
            }
            return good;
        }

        /// <summary>The run from the very start to a step found by <see cref="Explore"/>.</summary>
        public List<int> Run(LinkedHashMap<Step, Step?> steps, Step end)
        {
            var run = new List<int>();
            var first = end;
            for (Step? s = end; s != null; s = steps[s.Value])
            {
                run.Add(s.Value.Node);
                first = s.Value;
            }
            for (var s = before.Get(new Step(first.Node, 0)); s != null; s = before[s.Value]) run.Add(s.Value.Node);
            run.Reverse();
            return run;
        }
    }
}
