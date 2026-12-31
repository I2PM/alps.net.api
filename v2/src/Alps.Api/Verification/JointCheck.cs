using System;
using System.Collections.Generic;
using System.Linq;
using Memory = Alps.Api.Verification.JointRuns.Memory;
using Step = Alps.Api.Verification.JointRuns.Step;

namespace Alps.Api.Verification
{
    /// <summary>
    /// The rules about order for a behavior of X that several subjects of Y share (rule S11): what must come after, what must
    /// come before, and what must not come after a state, in every joint run of them. In contrast to a single subject, others
    /// go on while one is in a state. So a state counts as done when it is left, and as started when it is entered.
    /// </summary>
    internal sealed class JointCheck
    {
        private sealed record Violation(string Rule, Severity Severity, PassElement X, PassElement Y, string Message, IReadOnlyList<string> Run);

        private readonly Context context;
        private readonly BehaviorCheck check;
        private readonly JointRuns.IParts parts;
        private JointRuns runs = null!;
        private LinkedHashMap<string, Violation> found = new LinkedHashMap<string, Violation>();

        public JointCheck(Context context, BehaviorCheck check, JointRuns.IParts parts)
        {
            this.context = context;
            this.check = check;
            this.parts = parts;
        }

        public void Run()
        {
            // Every run found here can really happen, if messages from outside may come at any time.
            var possible = Violations(false, false);
            if (possible == null) return;
            var first = runs;
            CheckReachability();
            var waitsForOthers = first.Informed.Count > 0;
            var certain = waitsForOthers ? Violations(false, true) : possible;
            var certainIncomplete = runs.Incomplete;
            // Every possible run is in here, but maybe others too.
            var all = first.Incomplete ? Violations(true, false) : possible;
            var allCertain = waitsForOthers && certainIncomplete ? Violations(true, true) : certain;
            if (certain == null || all == null || allCertain == null) return;
            var undecided = all.Keys.Any(k => !possible.ContainsKey(k));
            foreach (var e in possible)
            {
                var v = certain.GetOr(e.Key, e.Value);
                if (v.Severity == Severity.Note || certain.ContainsKey(e.Key))
                {
                    context.Add(v.Rule, v.Severity, v.X, v.Y, v.Message, v.Run);
                }
                else if (allCertain.ContainsKey(e.Key))
                {
                    undecided = true;
                }
                else
                {
                    context.Add("S11", Severity.Warning, v.X, v.Y, v.Message + " This cannot happen if "
                        + string.Join(" and ", first.Informed.Select(Names.Quoted))
                        + " always pass(es) things on in the right order and to the right process. That is not checked.", v.Run);
                }
            }
            if (undecided)
            {
                context.NotSupported(false, parts.Subjects[0], "More and more messages can wait between " + check.Who()
                    + ", so not every rule could be decided for all their runs.");
            }
        }

        private LinkedHashMap<string, Violation>? Violations(bool unbounded, bool afterNews)
        {
            runs = new JointRuns(parts, unbounded, afterNews);
            if (runs.TooLarge)
            {
                context.NotSupported(false, parts.Subjects[0], "There are too many ways how " + check.Who()
                    + " can work together. The order of their states was not checked.");
                return null;
            }
            found = new LinkedHashMap<string, Violation>();
            CheckTriggers();
            CheckPrecedences();
            CheckGroupOrigins();
            CheckFlowRestrictors();
            return found;
        }

        private void Add(string key, string rule, Severity severity, PassElement x, PassElement y, string message, IEnumerable<int> run)
        {
            if (!found.ContainsKey(key)) found[key] = new Violation(rule, severity, x, y, message, NamesOf(run));
        }

        private List<string> NamesOf(IEnumerable<int> run) => run.SelectMany(n => runs.Nodes[n].Entered)
            .Select(s => Names.Of(parts.Subjects[parts.Part(s)]) + ": " + Names.Of(parts.State(s))).ToList();

        // ---------------------------------------------------------------- what must come after

        private void CheckTriggers()
        {
            foreach (var x in check.XStates.Values)
            {
                var own = check.Edges.Where(e => !e.FromGroup && e.Origins.Contains(x)).ToList();
                var demands = own.Where(e => e.Triggers && check.IsImplemented(e.Targets)).ToList();
                var known = own.Where(e => BehaviorCheck.IsFlow(e.Transition)).ToList();
                var outcomes = known.Where(e => check.IsImplemented(e.Targets)).ToList();
                var free = outcomes.Count < known.Count;
                foreach (var y in check.Impl(x))
                {
                    var open = demands.Count(e => !check.IsMerged(y, e));
                    var strict = !free && open > 0 && open == demands.Count;
                    if (strict && !(x.IsEndState && parts.State(y).IsEndState)) CheckStaying(y, outcomes);
                    foreach (var t in parts.Exits(y))
                    {
                        var labelled = known.Where(e => BehaviorCheck.ImplementsTransition(t, e.Transition)).ToList();
                        if (labelled.Count == 0 && strict) CheckExit(y, t, outcomes, false);
                        foreach (var e in labelled)
                        {
                            if (!check.IsImplemented(e.Targets)) continue;
                            if (e.Triggers && !check.IsMerged(y, e)) CheckExit(y, t, new List<BehaviorCheck.Edge> { e }, true);
                            if (e.Type == AlpsTransitionType.Precedence) CheckPossible(y, t, e);
                        }
                    }
                }
            }
        }

        /// <summary>What has to come: all targets of one of the demands.</summary>
        private sealed class Goal
        {
            private readonly List<int> enough;

            public Goal(List<BehaviorCheck.Edge> demands)
            {
                Targets = demands.SelectMany(e => e.Targets).Distinct().ToList();
                enough = BehaviorCheck.Masks(demands.Select(e => e.Targets), Targets, 1);
            }

            public List<State> Targets { get; }

            public bool IsReached(int memory) => enough.Any(m => (memory & m) == m);
        }

        private Memory Entering(List<State> states)
        {
            var bits = states.Select(s => check.Impl(s)).ToList();
            return (node, memory) => memory | Bits(bits, node.Entered);
        }

        private static int Bits(List<SortedSet<int>> bits, IReadOnlyList<int> states)
        {
            var m = 0;
            for (var i = 0; i < bits.Count; i++)
            {
                foreach (var s in states)
                {
                    if (bits[i].Contains(s)) m |= 1 << i;
                }
            }
            return m;
        }

        /// <summary>That everything ends while one part is still in <paramref name="y"/>.</summary>
        private void CheckStaying(int y, List<BehaviorCheck.Edge> outcomes)
        {
            var goal = new Goal(outcomes);
            if (goal.Targets.Count > 30) return; // reported with its exits
            bool Stop(Step s) => goal.IsReached(s.Memory) || runs.Nodes[s.Node].Left == y;
            var steps = runs.Explore(runs.NodesWhere(n => n.Entered.Contains(y)), Entering(goal.Targets), Stop);
            foreach (var s in steps.Keys)
            {
                if (Stop(s) || !runs.CanEnd(s.Node)) continue;
                var e = outcomes[0];
                Add("stay " + e.Transition.Iri + " " + y, e.Rule, Severity.Error, e.Transition, parts.State(y), "The process can end in "
                    + Names.Quoted(parts.State(y)) + ", but " + BehaviorCheck.Demanded(outcomes) + " must come after it."
                    + Waiting(s.Node), runs.Run(steps, s));
                return;
            }
        }

        private List<int> Leaving(int y, Transition t) => runs.NodesWhere(n => n.Left == y && t.Equals(n.By));

        private void CheckExit(int y, Transition t, List<BehaviorCheck.Edge> demands, bool known)
        {
            var start = Leaving(y, t);
            if (start.Count == 0) return;
            var e = demands[0];
            var goal = new Goal(demands);
            if (goal.Targets.Count > 30)
            {
                context.NotSupported(true, e.Transition, "The origin of " + BehaviorCheck.Describe(e) + " has too many targets to check additional exits.");
                return;
            }
            var memory = Entering(goal.Targets);
            bool Done(Step s) => goal.IsReached(s.Memory) || !known && runs.Nodes[s.Node].Entered.Contains(y);
            var steps = runs.Explore(start, memory, Done);
            var key = t.Iri + " " + e.Transition.Iri;
            var after = "After leaving " + Names.Quoted(parts.State(y)) + " by " + Names.Quoted(t);
            var what = BehaviorCheck.Demanded(demands);
            foreach (var s in steps.Keys)
            {
                if (Done(s) || !runs.CanEnd(s.Node)) continue;
                Add("end " + key, e.Rule, Severity.Error, e.Transition, parts.State(y), after + " the process can end without " + what + "."
                    + Waiting(s.Node), runs.Run(steps, s));
                return;
            }
            if (runs.Incomplete) return; // the way there may be among the runs left out
            var good = runs.Hopeful(steps, memory, s => !Done(s), Done);
            var bad = steps.Keys.Where(s => !good.Contains(s)).Take(1).ToList();
            if (bad.Count == 0) return;
            var never = good.Count == 0;
            Add((never ? "never " : "trapped ") + key, "B16", never && known ? Severity.Error : Severity.Note, e.Transition, parts.State(y),
                never ? after + ", " + what + " can never be reached."
                    : after + " the process can get to where " + what + " can no longer be reached.", runs.Run(steps, bad[0]));
        }

        /// <summary>Precedence alone demands nothing after A, but its exit must be able to lead to B.</summary>
        private void CheckPossible(int y, Transition t, BehaviorCheck.Edge e)
        {
            var start = Leaving(y, t);
            if (start.Count == 0 || runs.Incomplete) return;
            var steps = runs.Explore(start, (n, m) => 0, s => false);
            foreach (var b in e.Targets)
            {
                var targets = check.Impl(b);
                if (!steps.Keys.Any(s => runs.Nodes[s.Node].Entered.Any(targets.Contains)))
                {
                    Add("possible " + t.Iri + " " + b.Iri, "B16", Severity.Error, e.Transition, parts.State(y), "After leaving "
                        + Names.Quoted(parts.State(y)) + " by " + Names.Quoted(t) + ", " + Names.Quoted(b) + " can never be reached.",
                        new List<int>());
                }
            }
        }

        /// <summary>Who waits for a message that never comes.</summary>
        private string Waiting(int node)
        {
            var all = runs.Unfinished(node).Select(s => Names.Quoted(parts.Subjects[parts.Part(check.Number(s))]) + " stays in "
                + Names.Quoted(s)).ToList();
            return all.Count == 0 ? "" : " " + string.Join(" and ", all) + " forever.";
        }

        // ---------------------------------------------------------------- what must come before

        private void CheckPrecedences()
        {
            foreach (var before in check.EdgesBefore()) CheckPrecedence(before.Key, before.Value);
        }

        private void CheckPrecedence(State b, List<BehaviorCheck.Edge> rules)
        {
            var targets = check.Impl(b);
            if (targets.Count == 0 || b.IsInitialState || check.MayComeFirst(b)) return;
            if (!rules.All(e => check.IsImplemented(e.Origins))) return;
            var single = new SortedSet<int>(rules.Where(e => !e.FromGroup).SelectMany(e => check.Impl(e.Origins)));
            var groups = rules.Where(e => e.FromGroup).ToList();
            var members = groups.SelectMany(e => e.Origins).Distinct().ToList();
            if (members.Count > 30)
            {
                context.NotSupported(true, b, "The groups before " + Names.Quoted(b) + " have too many states.");
                return;
            }
            var bits = new List<SortedSet<int>> { single };
            bits.AddRange(members.Select(s => check.Impl(s)));
            var enough = new List<int> { 1 };
            enough.AddRange(BehaviorCheck.Masks(groups.Select(e => e.Origins), members, 2));
            bool Allowed(int m) => enough.Any(n => (m & n) == n);
            var steps = runs.Explore(new[] { 0 }, (node, m) => node.Left < 0 ? m : m | Bits(bits, new[] { node.Left }), s => Allowed(s.Memory));
            foreach (var s in steps.Keys)
            {
                foreach (var y in runs.Nodes[s.Node].Entered)
                {
                    // One state for both, B and what must come before it, is fine (B11).
                    if (!targets.Contains(y) || Allowed(s.Memory | Bits(bits, new[] { y }))) continue;
                    var e = rules[0];
                    var origins = string.Join(" or ", rules.Select(r => BehaviorCheck.NamesOf(r.Origins)).Distinct());
                    Add("before " + b.Iri, e.Rule, Severity.Error, e.Transition, parts.State(y), Names.Quoted(parts.State(y))
                        + " can come before " + origins + " is done.", runs.Run(steps, s));
                    return;
                }
            }
        }

        // ---------------------------------------------------------------- groups of states, flow restrictors

        private void CheckGroupOrigins()
        {
            foreach (var e in check.Edges)
            {
                if (!e.FromGroup || !BehaviorCheck.IsFlow(e.Transition) || !check.IsImplemented(e.Origins)) continue;
                var bits = e.Origins.Select(s => check.Impl(s)).ToList();
                var all = (1 << bits.Count) - 1;
                // A state without exits is never left.
                int Visited(JointRuns.Node node, int m) => m | (node.Left < 0 ? 0 : Bits(bits, new[] { node.Left }))
                    | Bits(bits, node.Entered.Where(s => parts.Exits(s).Count == 0).ToList());
                var steps = runs.Explore(new[] { 0 }, Visited, s => false);
                if (!steps.Keys.Any(s => s.Memory == all))
                {
                    if (!runs.Incomplete)
                    {
                        Add("all " + e.Transition.Iri, "B13", Severity.Error, e.Transition, parts.Subjects[0], "No run visits all of "
                            + BehaviorCheck.NamesOf(e.Origins) + ", but only together they lead to " + BehaviorCheck.NamesOf(e.Targets) + ".",
                            new List<int>());
                    }
                    continue;
                }
                if (!e.Triggers || !check.IsImplemented(e.Targets)) continue;
                var members = check.Impl(e.Origins);
                foreach (var c in e.Targets)
                {
                    var targets = check.Impl(c);
                    var done = all + 1;
                    int Remember(JointRuns.Node node, int m)
                    {
                        var now = Visited(node, m & all);
                        if (now == all && node.Entered.Any(targets.Contains)) return now | done;
                        return node.Left >= 0 && members.Contains(node.Left) ? now : now | m & done;
                    }

                    bool Owing(Step s) => s.Memory == all;
                    var after = runs.Explore(new[] { 0 }, Remember, s => false);
                    var end = after.Keys.Where(s => Owing(s) && runs.CanEnd(s.Node)).Take(1).ToList();
                    if (end.Count > 0)
                    {
                        Add("group " + e.Transition.Iri + " " + c.Iri, "B13", Severity.Error, e.Transition, parts.Subjects[0], "After "
                            + BehaviorCheck.NamesOf(e.Origins) + " the process can end without " + Names.Quoted(c) + "."
                            + Waiting(end[0].Node), runs.Run(after, end[0]));
                    }
                    else if (!runs.Incomplete)
                    {
                        var good = runs.Hopeful(after, Remember, Owing, s => false);
                        foreach (var s in after.Keys.Where(s => !good.Contains(s)).Take(1))
                        {
                            Add("trapped " + e.Transition.Iri + " " + c.Iri, "B13", Severity.Note, e.Transition, parts.Subjects[0], "After "
                                + BehaviorCheck.NamesOf(e.Origins) + " the process can get to where it can no longer reach "
                                + Names.Quoted(c) + ".", runs.Run(after, s));
                        }
                    }
                }
            }
        }

        private void CheckFlowRestrictors()
        {
            foreach (var e in check.Edges)
            {
                if (e.Type != AlpsTransitionType.FlowRestrictor) continue;
                Restrict(e, e.Origins, e.Targets);
                if (BehaviorCheck.IsBiDirectional(e)) Restrict(e, e.Targets, e.Origins);
            }
        }

        private void Restrict(BehaviorCheck.Edge e, List<State> origins, List<State> targets)
        {
            var forbidden = check.Impl(targets);
            // At the start all parts begin at once, so any of them may be the later one.
            var atOnce = runs.Nodes[0].Entered;
            foreach (var y in check.Impl(origins))
            {
                void Report(int b, IEnumerable<int> run) => Add("restrict " + e.Transition.Iri + " " + y, "B10", Severity.Error, e.Transition,
                    parts.State(y), Names.Quoted(parts.State(b)) + " can come after " + Names.Quoted(parts.State(y))
                    + ", which a flow restrictor forbids.", run);

                var others = atOnce.Contains(y) ? atOnce.Where(s => s != y && forbidden.Contains(s)).ToList() : new List<int>();
                if (others.Count > 0)
                {
                    Report(others[0], new[] { 0 });
                    continue;
                }
                var start = runs.NodesWhere(n => n.Entered.Contains(y));
                var steps = runs.Explore(new SortedSet<int>(start.SelectMany(runs.Next)), (n, m) => 0, s => false);
                foreach (var s in steps.Keys)
                {
                    var b = runs.Nodes[s.Node].Entered[0];
                    if (!forbidden.Contains(b)) continue;
                    var all = runs.Explore(start, (n, m) => 1, x => false);
                    var last = all.Keys.Where(x => x.Node == s.Node && all[x] != null).Take(1).ToList();
                    Report(b, last.Count == 0 ? runs.Run(steps, s) : runs.Run(all, last[0]));
                    break;
                }
            }
        }

        private void CheckReachability()
        {
            if (runs.Incomplete) return;
            var reached = new HashSet<int>(runs.Nodes.SelectMany(n => n.Entered));
            foreach (var x in check.XStates.Values)
            {
                foreach (var y in check.Impl(x))
                {
                    if (!reached.Contains(y))
                    {
                        context.Add("M2", Severity.Warning, x, parts.State(y), Names.Quoted(parts.State(y)) + " implements " + Names.Quoted(x)
                            + ", but no run ever gets there.");
                    }
                }
            }
        }
    }
}
