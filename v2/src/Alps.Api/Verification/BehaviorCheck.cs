using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>
    /// Compares one behavior of X with the behavior of the subject of Y that implements it, or a macro or guard of X with the
    /// one of Y that implements it (rules B1 to B23). What a macro called by Y does inside is a detail of the state that
    /// calls it.
    /// </summary>
    internal sealed class BehaviorCheck
    {
        /// <summary>Groups larger than this would take too long to check.</summary>
        private const int MaxGroup = 12;

        /// <summary>More situations in one choice segment are not checked.</summary>
        private const int MaxSituations = 100_000;

        private static readonly IReadOnlyList<Transition> NoTransitions = new List<Transition>();
        private static readonly IReadOnlyList<Subject> NoSubjects = new List<Subject>();

        /// <summary>A rule drawn in X as a transition. Origins or targets are several states if they are a group.</summary>
        internal sealed class Edge
        {
            public Edge(Transition transition, AlpsTransitionType type, List<State> origins, List<State> targets, bool fromGroup, bool toGroup)
            {
                Transition = transition;
                Type = type;
                Origins = origins;
                Targets = targets;
                FromGroup = fromGroup;
                ToGroup = toGroup;
            }

            public Transition Transition { get; }

            public AlpsTransitionType Type { get; }

            public List<State> Origins { get; }

            public List<State> Targets { get; }

            public bool FromGroup { get; }

            public bool ToGroup { get; }

            /// <summary>Whether B must come after A.</summary>
            public bool Triggers => Type == AlpsTransitionType.None || Type == AlpsTransitionType.Trigger || Type == AlpsTransitionType.Finalized;

            /// <summary>Whether B may only come after A.</summary>
            public bool Precedes => Type == AlpsTransitionType.None || Type == AlpsTransitionType.Precedence || Type == AlpsTransitionType.Finalized;

            public bool SameEnds => Origins.SequenceEqual(Targets);

            public string Rule
            {
                get
                {
                    if (FromGroup) return "B13";
                    if (ToGroup) return "B12";
                    switch (Type)
                    {
                        case AlpsTransitionType.Trigger: return "B5";
                        case AlpsTransitionType.Precedence: return "B6";
                        case AlpsTransitionType.Finalized: return "B9";
                        case AlpsTransitionType.FlowRestrictor: return "B10";
                        case AlpsTransitionType.Advice: return "B15";
                        default: return "B7";
                    }
                }
            }
        }

        /// <summary>
        /// Something that can interrupt this macro or guard (B24): a guard, or a timeout or cancellation of the state that
        /// calls the macro.
        /// </summary>
        /// <param name="Name">What it is.</param>
        /// <param name="Permitted">Whether X allows that too.</param>
        /// <param name="Restarts">Whether the macro is always called again afterwards.</param>
        private sealed record Interrupter(string Name, bool Permitted, bool Restarts);

        /// <summary>A guard that is limited to certain states and may name some inside this macro or guard (B24).</summary>
        /// <param name="Guard">The guard.</param>
        /// <param name="InX">The guards of X it implements that can interrupt here.</param>
        /// <param name="Permitted">Whether what X allows is not known.</param>
        /// <param name="Restarts">Whether the macro is always called again afterwards.</param>
        private sealed record Limited(Guard Guard, IReadOnlyList<Guard> InX, bool Permitted, bool Restarts);

        private readonly Context context;
        /// <summary>IRI of a subject of X to the subjects and groups of Y that may be the partner of a message in its place.</summary>
        private readonly Dictionary<string, List<Subject>> implementers;
        private readonly List<Exchange> xExchanges;
        private readonly Subject xSubject;
        private readonly Subject ySubject;
        private readonly SubjectBehavior xBehavior;
        private readonly SubjectBehavior yBehavior;
        /// <summary>The subjects of Y that share the behavior of X, and their behaviors: normally only one (S11).</summary>
        private readonly IReadOnlyList<Subject> parts;
        private readonly IReadOnlyList<SubjectBehavior> yBehaviors;

        private readonly Flow flow = new Flow();
        private readonly List<State> yStates = new List<State>();
        private readonly Dictionary<State, int> number = new Dictionary<State, int>();
        /// <summary>The number in <see cref="parts"/> of the subject each state of Y belongs to.</summary>
        private readonly Dictionary<int, int> partOf = new Dictionary<int, int>();
        /// <summary>IRI of a state of X to the numbers of the states of Y that implement it.</summary>
        private readonly LinkedHashMap<string, SortedSet<int>> impl = new LinkedHashMap<string, SortedSet<int>>();
        private readonly LinkedHashMap<string, State> xStates = new LinkedHashMap<string, State>();
        /// <summary>
        /// States of X that mean the same as another one, which stands for all of them: returns to origin (a macro has only
        /// one outcome) and references to the same state.
        /// </summary>
        private readonly Dictionary<State, State> standsFor = new Dictionary<State, State>();
        /// <summary>The names of the numbers in <see cref="flow"/> that stand for guards.</summary>
        private readonly Dictionary<int, string> guardNames = new Dictionary<int, string>();
        /// <summary>Whether the behavior of Y is itself only a specification, which leaves something open (C2).</summary>
        private bool open;
        /// <summary>The transitions of groups in an abstract behavior of Y, to the gaps in <see cref="flow"/> that stand for them.</summary>
        private readonly LinkedHashMap<Transition, int> gaps = new LinkedHashMap<Transition, int>();
        /// <summary>The choice segments of both behaviors. In Y, a state in a path has one number for every situation of the other paths.</summary>
        private Segments xSegments = null!;
        private Segments ySegments = null!;
        /// <summary>Only when a path of X is compared with one of Y: these two (H4).</summary>
        private readonly Segments.Path? xPath;
        private readonly Segments.Path? yPath;
        /// <summary>Where a run can be right after a transition that lies in a path.</summary>
        private readonly Dictionary<Transition, SortedSet<int>> afterInPath = new Dictionary<Transition, SortedSet<int>>();
        /// <summary>The flattened choice segments of Y (without those inside others), and the situation each of their numbers stands for.</summary>
        private readonly LinkedHashMap<State, Situations> situations = new LinkedHashMap<State, Situations>();
        private readonly Dictionary<int, Situations.Situation> situationOf = new Dictionary<int, Situations.Situation>();
        /// <summary>Numbers of states in a segment that no run has reached so far.</summary>
        private readonly HashSet<int> unreached = new HashSet<int>();
        /// <summary>The guards of Y that do not always return, those of X they implement, and the numbers that stand for them.</summary>
        private readonly LinkedHashMap<Guard, List<Guard>> yGuards = new LinkedHashMap<Guard, List<Guard>>();
        /// <summary>Guards that implement one of X that cannot be checked.</summary>
        private readonly HashSet<Guard> unknownGuards = new HashSet<Guard>();
        private readonly Dictionary<int, Guard> guardOf = new Dictionary<int, Guard>();
        private List<Interrupter> interrupters = new List<Interrupter>();
        private List<Limited> limited = new List<Limited>();
        /// <summary>The numbers that stand for an interruption after which this macro or guard is not continued.</summary>
        private readonly HashSet<int> abandoned = new HashSet<int>();
        /// <summary>Only when paths are compared: the check of the whole behavior.</summary>
        private readonly BehaviorCheck top;
        /// <summary>Whether something only Y has can end a segment around the compared paths.</summary>
        private bool interruptedAbove;
        /// <summary>The states of X that stand for all with the same meaning, by their target ("" for a return).</summary>
        private readonly Dictionary<string, State> firstOfItsKind = new Dictionary<string, State>();
        /// <summary>Numbers in <see cref="flow"/> for "a path was just finished", where the run is in no state.</summary>
        private readonly HashSet<int> between = new HashSet<int>();
        private List<Edge> edges = new List<Edge>();
        /// <summary>States of X that Y may leave out and does: optional ones and messages between merged subjects.</summary>
        private readonly LinkedHashSet<string> leftOut = new LinkedHashSet<string>();
        /// <summary>States of X that may come first in Y, because nothing in X has to come before them.</summary>
        private readonly HashSet<string> mayComeFirst = new HashSet<string>();

        public BehaviorCheck(Context context, Dictionary<string, List<Subject>> implementers, List<Exchange> xExchanges, Subject xSubject,
            Subject ySubject, SubjectBehavior xBehavior, SubjectBehavior yBehavior)
            : this(context, implementers, xExchanges, xSubject, new[] { ySubject }, xBehavior, new[] { yBehavior })
        {
        }

        public BehaviorCheck(Context context, Dictionary<string, List<Subject>> implementers, List<Exchange> xExchanges, Subject xSubject,
            IReadOnlyList<Subject> parts, SubjectBehavior xBehavior, IReadOnlyList<SubjectBehavior> yBehaviors)
        {
            this.parts = parts;
            this.yBehaviors = yBehaviors;
            this.context = context;
            this.implementers = implementers;
            this.xExchanges = xExchanges;
            this.xSubject = xSubject;
            ySubject = parts[0];
            this.xBehavior = xBehavior;
            yBehavior = yBehaviors[0];
            top = this;
        }

        /// <summary>Compares one path of a choice segment of X with the one of Y that implements it.</summary>
        private BehaviorCheck(BehaviorCheck whole, Segments.Path xPath, Segments.Path yPath, Subject part)
            : this(whole.context, whole.implementers, whole.xExchanges, whole.xSubject, part, whole.xBehavior, whole.yBehavior)
        {
            this.xPath = xPath;
            this.yPath = yPath;
            top = whole.top;
        }

        /// <summary>The states of a behavior, including those inside groups and segments.</summary>
        public static IReadOnlyList<State> States(SubjectBehavior behavior)
        {
            var result = new LinkedHashSet<State>();
            var todo = new Queue<State>(behavior.States);
            while (todo.Count > 0)
            {
                var s = todo.Dequeue();
                if (!result.Add(s)) continue;
                foreach (var inner in s.InnerStates) todo.Enqueue(inner);
            }
            return result.ToList();
        }

        public void Run()
        {
            var pair = new List<string> { xSubject.Iri, ySubject.Iri, xBehavior.Iri, yBehavior.Iri };
            pair.AddRange(interrupters.Select(i => i.Name + i.Permitted + i.Restarts));
            pair.AddRange(limited.Select(l => l.Guard.Behavior.Iri + l.Permitted + l.Restarts + Names.List(l.InX.Select(x => x.Behavior.Iri))));
            if (!context.Compared.Add(string.Join("\n", pair))) return;
            var supported = IsSupported(xBehavior, true);
            if (!ReadY() || !supported || !ReadX()) return;
            if (!Context.IsProvided(xBehavior) && !Context.IsProvided(yBehavior) && !ReadGuards()) return;
            ReadInterrupters();
            if (open) ReadGaps();
            CheckRules();
            CheckSegments();
        }

        private void CheckRules()
        {
            CheckStates();
            CheckMergedStates();
            ContractLeftOut();
            CheckExits();
            CheckFinalizedStates();
            CheckTriggers();
            CheckPrecedences();
            CheckGroupOrigins();
            CheckFinalTransitions();
            CheckFlowRestrictors();
            CheckReachability();
            CheckMacros();
        }

        // ---------------------------------------------------------------- several subjects of Y for one of X

        /// <summary>Compares a behavior of X with what several subjects of Y do together (S11).</summary>
        public void RunTogether(List<Exchange> yExchanges)
        {
            var supported = IsSupported(xBehavior, true);
            for (var p = 0; p < parts.Count; p++) supported &= IsSupportedPart(parts[p], yBehaviors[p]);
            foreach (var b in yBehaviors)
            {
                if (!IsOpen(b)) continue;
                context.NotSupported(false, b, "The behavior of " + Names.Quoted(xSubject) + " is split up over " + Who() + ", but "
                    + Names.Quoted(b) + " leaves something open itself. This is not supported yet.");
                supported = false;
            }
            if (supported) CheckSegmentsTogether();
            foreach (var b in new[] { xBehavior }.Concat(yBehaviors))
            {
                if (Segments.Of(b).IsEmpty) continue;
                context.NotSupported(ReferenceEquals(b, xBehavior), b, "The behavior of " + Names.Quoted(xSubject) + " is split up over "
                    + Who() + ", but " + Names.Quoted(b) + " uses choice segments. This is not supported yet.");
                supported = false;
            }
            if (!supported || !ReadY() || !ReadX()) return;
            for (var p = 0; p < parts.Count; p++)
            {
                new AdditionalGuards(context, xSubject, xBehavior, new List<Guard>()).Check(yBehaviors[p], GuardsOf(parts[p], yBehaviors[p], false));
            }
            CheckStates();
            CheckMergedStates();
            ContractLeftOut();
            CheckExits();
            CheckFinalizedStates();
            CheckFinalTransitions();
            CheckMacros();
            new JointCheck(context, this, new JointParts(this, yExchanges)).Run();
        }

        /// <summary>What <see cref="JointRuns"/> needs to know of the behaviors.</summary>
        private sealed class JointParts : JointRuns.IParts
        {
            private readonly BehaviorCheck check;

            public JointParts(BehaviorCheck check, IReadOnlyList<Exchange> exchanges)
            {
                this.check = check;
                Exchanges = exchanges;
            }

            public IReadOnlyList<Subject> Subjects => check.parts;

            public IReadOnlyList<Exchange> Exchanges { get; }

            public State State(int number) => check.yStates[number];

            public int Part(int number) => check.partOf[number];

            public int Initial(int part) => check.number[check.yBehaviors[part].InitialState!];

            public IReadOnlyList<Transition> Exits(int number) => check.Exits(number);

            public int Target(Transition t) => check.TargetOf(t);

            public bool Matters(int number) => check.impl.Values.Any(ys => ys.Contains(number));

            public bool Fits(PassElement? sent, PassElement? expected) =>
                sent == null || expected == null || check.context.Messages.Match(sent, expected) == Match.Yes;

            public bool IsInSpecification(Transition receive) =>
                check.xBehavior.Transitions.Any(x => ImplementsTransition(receive, x))
                || check.xExchanges.Any(e => e.Receiver.Iri == check.xSubject.Iri && e.Message != null
                    && receive.MessageType is { } m && check.context.Messages.Match(m, e.Message) == Match.Yes);
        }

        /// <summary>Whether everything that the parts tell each other is visible in their behaviors.</summary>
        private bool IsSupportedPart(Subject part, SubjectBehavior behavior)
        {
            var who = "The behavior of " + Names.Quoted(xSubject) + " was not checked: ";
            if (part.Related(StandardPass.hasInputPoolConstraint).Count > 0)
            {
                context.NotSupported(false, part, who + Names.Quoted(part) + " limits its input pool.");
                return false;
            }
            foreach (var b in Guard.Of(part, context.Y))
            {
                if (IsSupported(b, false) && Guard.Read(b).AlwaysReturns && !TalksToOthers(b, part)) continue;
                context.NotSupported(false, b, who + "the guard " + Names.Quoted(b) + " of " + Names.Quoted(part)
                    + ", which is only a part of it, can change what the parts do together.");
                return false;
            }
            foreach (var s in States(behavior))
            {
                if (!(s.MacroBehavior is { } m && TalksToOthers(m, part))) continue;
                context.NotSupported(false, s, who + "the macro that " + Names.Quoted(s) + " calls exchanges messages with another part of it.");
                return false;
            }
            return true;
        }

        private bool TalksToOthers(SubjectBehavior b, Subject part) =>
            b.Transitions.Select(t => t.Partner).OfType<Subject>()
                .Any(s => parts.Any(p => !p.Equals(part) && (p.Equals(s) || Groups.Content(s).Contains(p))))
            || States(b).Select(s => s.MacroBehavior).OfType<SubjectBehavior>().Where(m => !m.Equals(b))
                .Any(m => m.Transitions.Any(t => t.Partner is { } p && !p.Equals(part) && parts.Contains(p)));

        /// <summary>The subjects of Y, for texts.</summary>
        public string Who() => Names.Quoted(parts);

        public LinkedHashMap<string, State> XStates => xStates;

        public IReadOnlyList<Edge> Edges => edges;

        public int Number(State y) => number[y];

        public bool MayComeFirst(State x) => mayComeFirst.Contains(x.Iri);

        private State StateAt(int node) => yStates[node];

        /// <summary>The states of Y with these numbers.</summary>
        private LinkedHashSet<State> StatesAt(IEnumerable<int> ys) => new LinkedHashSet<State>(ys.Select(StateAt));

        // ---------------------------------------------------------------- reading

        private bool IsSupported(SubjectBehavior behavior, bool spec)
        {
            var guard = Guard.IsGuard(behavior);
            var kinds = new SortedSet<string>(StringComparer.Ordinal);
            var states = States(behavior);
            foreach (var s in states)
            {
                switch (s.Kind)
                {
                    case StateKind.ChoiceSegment:
                    case StateKind.ChoiceSegmentPath:
                        if (guard) kinds.Add("choice segments in a guard");
                        break;
                    case StateKind.Reference:
                        if (!guard) kinds.Add("state references");
                        else if (s.ReferencedState == null) kinds.Add("references to a state that is not available");
                        else if (s.OutgoingTransitions.Count > 0) kinds.Add("state references with exits");
                        break;
                    case StateKind.ReturnToOrigin:
                        if (!Context.IsProvided(behavior)) kinds.Add("a return to origin outside of a macro or guard");
                        break;
                    case StateKind.Placeholder:
                        if (!spec && guard) kinds.Add("placeholders in a guard of the implementing model");
                        break;
                }
            }
            foreach (var s in states)
            {
                if (s.Kind == StateKind.Group && Segments.Within(s).Contains(s))
                {
                    context.NotSupported(spec, s, "The group " + Names.Quoted(s) + " contains itself.");
                    return false;
                }
            }
            var transitions = new LinkedHashSet<Transition>(behavior.Transitions);
            foreach (var s in states)
            {
                foreach (var t in s.OutgoingTransitions)
                {
                    if (!s.Equals(t.Source))
                    {
                        context.NotSupported(spec, t, "The transition " + Names.Quoted(t) + " has more than one origin.");
                        return false;
                    }
                    transitions.Add(t);
                }
            }
            var own = new HashSet<State>(states);
            foreach (var t in transitions)
            {
                if (t.Source == null || t.Target == null)
                {
                    context.NotSupported(spec, t, "The transition " + Names.Quoted(t) + " has no origin or no target.");
                    return false;
                }
                if (!own.Contains(t.Source) || !own.Contains(t.Target))
                {
                    context.NotSupported(spec, t, "The transition " + Names.Quoted(t) + " leaves its behavior.");
                    return false;
                }
                if (!spec && guard && IsLoose(t)) kinds.Add("trigger, precedence or group transitions in a guard of the implementing model");
            }
            if ((guard ? Guard.FirstOf(behavior) : behavior.InitialState) == null && (guard || !spec && !IsOpen(behavior)))
            {
                context.NotSupported(spec, behavior, "The behavior " + Names.Quoted(behavior) + " has no initial state.");
                return false;
            }
            var segments = Segments.Of(behavior);
            var isOpen = !guard && (spec || IsOpen(behavior));
            if (!spec && isOpen && !segments.IsEmpty)
            {
                var unclear = states.Any(s => s.Kind == StateKind.Placeholder && segments.PathOf(s) != null)
                    || behavior.Transitions.Where(IsOfGroup).Any(t => Members(t.Source!).Concat(Members(t.Target!))
                        .Any(s => s.Kind == StateKind.ChoiceSegment || segments.PathOf(s) != null));
                if (unclear) kinds.Add("choice segments with placeholders or transitions of groups");
            }
            if (spec)
            {
                foreach (var t in behavior.Transitions)
                {
                    if (t.AlpsType == AlpsTransitionType.FlowRestrictor && segments.IsInside(t)
                        && !ReferenceEquals(segments.PathOf(t.Source!), segments.PathOf(t.Target!)))
                    {
                        kinds.Add("flow restrictors between a path of a choice segment and other states");
                    }
                }
            }
            var problems = segments.Problems.Where(p => !isOpen || !p.Incomplete).ToList();
            foreach (var p in problems)
            {
                context.Add("H6", spec ? Severity.SpecificationError : Severity.Error, spec ? p.Element : null, spec ? null : p.Element, p.Message);
            }
            if (problems.Count > 0) return false;
            if (kinds.Count == 0) return true;
            context.NotSupported(spec, behavior, "The behavior " + Names.Quoted(behavior) + " uses " + string.Join(", ", kinds)
                + ", which are not supported yet. Its behavior rules were not checked.");
            return false;
        }

        /// <summary>Whether a transition only says that something comes some time later or before.</summary>
        private static bool IsLoose(Transition t) =>
            IsOfGroup(t) || t.AlpsType == AlpsTransitionType.Trigger || t.AlpsType == AlpsTransitionType.Precedence;

        /// <summary>
        /// Whether a transition begins or ends at a group. It demands all members, so a way through one of them alone is not
        /// what Y draws. Every other transition is taken as it is drawn (C2).
        /// </summary>
        private static bool IsOfGroup(Transition t) => IsFlow(t) && (t.Source?.Kind == StateKind.Group || t.Target?.Kind == StateKind.Group);

        /// <summary>Whether a behavior of Y is only a specification itself.</summary>
        private bool IsOpen(SubjectBehavior b)
        {
            var part = 0;
            while (!yBehaviors[part].Equals(b)) part++;
            return parts[part].IsAbstract || b.Transitions.Any(IsLoose) || States(b).Any(s => s.Kind == StateKind.Placeholder);
        }

        /// <summary>
        /// Adds what a behavior of Y leaves open: transitions of groups, placeholders, states where it does not say how to go
        /// on, and a start that is not given.
        /// </summary>
        private void ReadGaps()
        {
            var count = yStates.Count;
            var entered = new HashSet<int>();
            for (var y = 0; y < count; y++) entered.UnionWith(flow.Next(y));
            foreach (var t in gaps.Keys)
            {
                var gap = AddGap(t.Source!);
                gaps[t] = gap;
                foreach (var s in Members(t.Source!)) flow.AddTransition(number[s], gap);
                foreach (var target in TargetsOf(t))
                {
                    flow.AddTransition(gap, target);
                    entered.Add(target);
                }
            }
            for (var y = 0; y < count; y++)
            {
                var s = StateAt(y);
                if (IsPartOfSegment(y) || guardNames.ContainsKey(y))
                {
                    entered.Add(y);
                    continue;
                }
                if (s.Kind == StateKind.Placeholder
                    || Exits(y).Count == 0 && !s.IsEndState && !IsReturn(s) && s.Kind != StateKind.Reference) flow.SetGap(y);
            }
            if (flow.Initial < 0)
            {
                flow.Initial = AddGap(StateAt(0));
                for (var y = 0; y < count; y++)
                {
                    if (!entered.Contains(y)) flow.AddTransition(flow.Initial, y);
                }
                // A choice segment that nothing leads to can come first too.
                foreach (var segment in situations.Keys)
                {
                    var n = number[segment];
                    var comes = false;
                    for (var y = 0; y < count; y++) comes |= flow.Next(y).Contains(n);
                    if (!comes) flow.AddTransition(flow.Initial, n);
                }
            }
            context.Add("C2", Severity.Note, null, yBehavior, "The behavior " + Names.Quoted(yBehavior)
                + " is a specification itself. What it leaves open is no error; the rules of " + Names.Quoted(context.X)
                + " stay in force for the models that implement it.");
        }

        private bool IsPartOfSegment(int y) => situationOf.ContainsKey(y) || unreached.Contains(y);

        private int AddGap(State near)
        {
            var gap = flow.AddState(false);
            flow.SetGap(gap);
            yStates.Add(near);
            guardNames[gap] = "...";
            return gap;
        }

        /// <summary>The two paths are read like small behaviors of their own; reaching the path itself again is their end.</summary>
        /// <param name="isOpen">Whether the behavior of Y leaves something open.</param>
        /// <param name="interrupted">Whether something only Y has can end the segment before this path is finished.</param>
        private bool ReadPath(bool isOpen, bool interrupted)
        {
            open = isOpen;
            xSegments = Segments.Of(xBehavior);
            ySegments = Segments.Of(yBehavior);
            foreach (var s in yPath!.Inner.Concat(new[] { yPath.State }))
            {
                if (s.Kind == StateKind.Group) continue;
                number[s] = flow.AddState(s.Equals(yPath.State));
                partOf[yStates.Count] = 0;
                yStates.Add(s);
            }
            var count = yStates.Count;
            for (var from = 0; from < count; from++)
            {
                if (StateAt(from).Kind == StateKind.ChoiceSegment)
                {
                    if (!ReadSegment(StateAt(from), 0)) return false;
                    continue;
                }
                foreach (var t in Exits(from)) flow.AddTransition(from, TargetOf(t));
            }
            flow.Initial = number[yPath.First];
            mayComeFirst.Add(xPath!.First.Iri);
            return ReadJumps(interrupted) && ReadX();
        }

        private bool LiesIn(State s, Segments.Path path) => ySegments.PathsAround(s).Any(p => p.State.Equals(path.State));

        /// <summary>Adds what the guards of the whole behavior do to this path.</summary>
        private bool ReadJumps(bool interrupted)
        {
            var path = yPath!;
            // Jumps into this path from where none of its states was before.
            var before = new HashSet<int>();
            var todo = new Stack<int>();
            todo.Push(top.flow.Initial);
            while (todo.Count > 0)
            {
                var n = todo.Pop();
                var guard = top.guardNames.ContainsKey(n);
                if (top.flow.IsPermitted(n) || !guard && !top.between.Contains(n) && LiesIn(top.StateAt(n), path) || !before.Add(n)) continue;
                foreach (var next in top.flow.Next(n)) todo.Push(next);
            }
            var root = -1;
            foreach (var g in top.yGuards.Keys)
            {
                var jumps = g.Jumps.Where(s => LiesIn(s, path)).ToList();
                if (jumps.Count == 0) continue;
                var name = "guard " + Names.Of(g.Behavior);
                if (before.Any(n => top.guardOf.TryGetValue(n, out var there) && g.Equals(there)))
                {
                    if (root < 0)
                    {
                        root = flow.AddState(false);
                        yStates.Add(path.First);
                        guardNames[root] = "...";
                        flow.AddTransition(root, flow.Initial);
                        flow.Initial = root;
                    }
                    if (!AddInterruption(root, name, jumps)) return false;
                }
                if (!top.Guards(g, top.number[path.First]) || top.IsPermitted(g, top.number[path.First])) continue;
                if (!ForEveryPlace(y => AddInterruption(y, name, jumps))) return false;
            }
            // The segment must be entered again (H10), so the path starts again, unless it need not start.
            if (!interrupted || path.OptionalToEnd) return true;
            var interruption = "timeout or guard at " + Names.Of(ySegments.SegmentOf(ySegments.PathOf(path.State)!));
            return ForEveryPlace(y =>
            {
                if (StateAt(y).Equals(path.State)) return true;
                var n = yStates.Count;
                if (!AddInterruption(y, interruption, new[] { path.First })) return false;
                if (path.OptionalToStart) flow.AddTransition(n, number[path.State]);
                return true;
            });
        }

        /// <summary>Runs <paramref name="action"/> for every number a run can be at, including those it adds, until it returns false.</summary>
        private bool ForEveryPlace(Func<int, bool> action)
        {
            var done = new HashSet<int>();
            for (var more = true; more;)
            {
                more = false;
                for (var y = 0; y < yStates.Count; y++)
                {
                    if (guardNames.ContainsKey(y) || unreached.Contains(y) || !done.Add(y)) continue;
                    if (!action(y)) return false;
                    more = true;
                }
            }
            return true;
        }

        private bool AddInterruption(int y, string name, IEnumerable<State> jumps)
        {
            var n = flow.AddGuard(y, false, false);
            yStates.Add(StateAt(y));
            guardNames[n] = name;
            foreach (var s in jumps)
            {
                var to = Jump(y, s);
                if (to < 0) return false;
                flow.AddTransition(n, to);
            }
            return true;
        }

        /// <summary>The number where a run is after a jump from <paramref name="y"/> to a state; -1 if there are too many situations.</summary>
        private int Jump(int y, State target)
        {
            State? segment = null;
            foreach (var p in ySegments.PathsAround(target))
            {
                if (yPath != null && p.State.Equals(yPath.State)) break;
                segment = ySegments.SegmentOf(p);
            }
            if (segment == null) return number[target];
            var s = situations[segment];
            var isHere = situationOf.TryGetValue(y, out var now) && s.Known.GetOr(now, -1) == y;
            var to = NumberOf(s, s.Jump(isHere ? now : null, target));
            return ReadSituations(s) ? to : -1;
        }

        /// <summary>
        /// Rule H1: adds all runs through a choice segment of Y. A number stands for the state the run entered last together
        /// with where all paths are.
        /// </summary>
        private bool ReadSegment(State segment, int part)
        {
            var s = new Situations(ySegments, segment, part);
            situations[segment] = s;
            // A specification need not say what comes after the segment.
            if (open && yPath == null && Situations.Exits(segment).Count == 0 && !segment.IsEndState) s.Gap = AddGap(segment);
            var start = s.Start();
            s.Known[start] = number[segment];
            situationOf[number[segment]] = start;
            s.Todo.Enqueue(start);
            if (!ReadSituations(s)) return false;
            foreach (var inner in Segments.Within(segment))
            {
                if (inner.Kind == StateKind.Group || inner.Kind == StateKind.ChoiceSegmentPath || number.ContainsKey(inner)) continue;
                unreached.Add(yStates.Count);
                number[inner] = flow.AddState(false);
                partOf[yStates.Count] = part;
                yStates.Add(inner);
            }
            return true;
        }

        private int NumberOf(Situations s, Situations.Situation situation)
        {
            if (s.Known.TryGetValue(situation, out var known)) return known;
            var entered = situation.Entered;
            int result;
            if (entered != null && number.TryGetValue(entered, out var first) && unreached.Remove(first))
            {
                result = first;
            }
            else
            {
                result = flow.AddState(false);
                yStates.Add(entered ?? s.Segment);
                partOf[result] = s.Part;
                if (entered == null) between.Add(result);
                else if (!number.ContainsKey(entered)) number[entered] = result;
                if (xStates.Count > 0) AddImplementing(result); // X was read before
            }
            s.Known[situation] = result;
            situationOf[result] = situation;
            s.Todo.Enqueue(situation);
            return result;
        }

        private bool ReadSituations(Situations s)
        {
            var leaving = Situations.Exits(s.Segment);
            while (s.Todo.Count > 0)
            {
                var now = s.Todo.Dequeue();
                var from = s.Known[now];
                if (s.Known.Count > MaxSituations)
                {
                    context.NotSupported(false, s.Segment, "There are too many ways through the choice segment " + Names.Quoted(s.Segment)
                        + " to check them all. The behavior rules of " + Names.Quoted(yBehavior) + " were not checked.");
                    return false;
                }
                foreach (var step in s.Steps(now))
                {
                    var to = NumberOf(s, step.To);
                    flow.AddTransition(from, to);
                    if (step.By != null) afterInPath.ComputeIfAbsent(step.By, () => new SortedSet<int>()).Add(to);
                }
                var canLeave = s.CanLeave(now);
                if (canLeave && (s.Segment.IsEndState || yPath != null && leaving.Count == 0)) flow.SetEnd(from);
                if (canLeave && s.Gap >= 0) flow.AddTransition(from, s.Gap);
                foreach (var t in leaving)
                {
                    if (!canLeave && !Situations.IsAnytime(t)) continue;
                    if (!number.TryGetValue(t.Target!, out var to))
                    {
                        context.NotSupported(false, t, "The transition " + Names.Quoted(t) + " leaves its behavior.");
                        return false;
                    }
                    flow.AddTransition(from, to);
                }
            }
            return true;
        }

        private bool ReadY()
        {
            ySegments = Segments.Of(yBehavior);
            open = yBehaviors.Count == 1 && IsOpen(yBehavior);
            for (var p = 0; p < parts.Count; p++)
            {
                if (!IsSupported(yBehaviors[p], false)) return false;
                foreach (var s in States(yBehaviors[p]))
                {
                    if (s.Kind == StateKind.Group || ySegments.PathOf(s) != null) continue;
                    number[s] = flow.AddState(s.IsEndState && s.Kind != StateKind.ChoiceSegment || IsReturn(s) || s.Kind == StateKind.Reference);
                    partOf[yStates.Count] = p;
                    yStates.Add(s);
                }
            }
            var count = yStates.Count;
            for (var from = 0; from < count; from++)
            {
                if (StateAt(from).Kind == StateKind.ChoiceSegment)
                {
                    if (!ReadSegment(StateAt(from), partOf[from])) return false;
                    continue;
                }
                foreach (var t in Exits(from))
                {
                    if (IsOfGroup(t) && Members(t.Source!).All(number.ContainsKey) && Members(t.Target!).All(number.ContainsKey))
                    {
                        gaps[t] = -1;
                        continue;
                    }
                    if (IsOfGroup(t) || !number.TryGetValue(t.Target!, out var to))
                    {
                        context.NotSupported(false, t, "The transition " + Names.Quoted(t) + " leaves its behavior.");
                        return false;
                    }
                    flow.AddTransition(from, to);
                }
            }
            var initial = Guard.IsGuard(yBehavior) ? Guard.FirstOf(yBehavior) : yBehavior.InitialState;
            flow.Initial = initial == null ? -1 : number.GetOr(initial, -1);
            return flow.Initial >= 0 || open && yStates.Count > 0;
        }

        public static bool IsFlow(Transition t) => t.AlpsType != AlpsTransitionType.Advice && t.AlpsType != AlpsTransitionType.FlowRestrictor;

        private IReadOnlyList<Transition> Exits(int y)
        {
            if (guardNames.ContainsKey(y) || between.Contains(y) || yPath != null && StateAt(y).Equals(yPath.State)) return NoTransitions;
            var state = StateAt(y);
            var own = state.OutgoingTransitions.Where(IsFlow).ToList();
            if (!open) return own;
            var ofGroups = YTransitions().Where(t => IsFlow(t) && t.Source is { Kind: StateKind.Group } group && Members(group).Contains(state)).ToList();
            return ofGroups.Count == 0 ? own : own.Concat(ofGroups).Distinct().ToList();
        }

        private List<int> TargetsOf(Transition t) => Members(t.Target!).Select(s => number[s]).ToList();

        /// <summary>Where a run can be right after a transition of Y: in its target, or in the gap before it.</summary>
        private IReadOnlyCollection<int> After(Transition t)
        {
            if (IsFlattened(t.Source!)) return afterInPath.TryGetValue(t, out var after) ? after : new SortedSet<int>();
            return new[] { gaps.ContainsKey(t) ? gaps[t] : TargetOf(t) };
        }

        /// <summary>A state and the one that its transition leads to, as an example run. The end of a path has no number.</summary>
        private List<int> Step(int y, Transition t)
        {
            var result = new List<int> { y };
            var targets = Members(t.Target!);
            if (targets.Count == 0) return result;
            var target = targets[0];
            if (number.TryGetValue(target, out var to)) result.Add(to);
            else result.AddRange(NumbersOf(new HashSet<State> { target }).Take(1));
            return result;
        }

        /// <summary>Whether a state lies in a flattened segment, so that it has several numbers.</summary>
        private bool IsFlattened(State s)
        {
            var path = ySegments.PathOf(s);
            return path != null && (yPath == null || !path.State.Equals(yPath.State));
        }

        /// <summary>One number for each of the states with these numbers.</summary>
        private List<int> OnePerState(IEnumerable<int> ys)
        {
            var seen = new HashSet<State>();
            return ys.Where(y => seen.Add(StateAt(y))).ToList();
        }

        private bool IsSame(int a, int b) => a == b || !guardNames.ContainsKey(a) && !guardNames.ContainsKey(b) && !between.Contains(a)
            && !between.Contains(b) && StateAt(a).Equals(StateAt(b));

        private int TargetOf(Transition t) => number[t.Target!];

        private static bool IsReturn(State s) => s.Kind == StateKind.ReturnToOrigin;

        /// <summary>The states an end of a transition of X stands for.</summary>
        private List<State> Ends(State s) => Members(s).Select(m => standsFor.GetOr(m, m)).Distinct().ToList();

        /// <summary>Adds a number to the states of X that its state implements.</summary>
        private void AddImplementing(int y)
        {
            var s = StateAt(y);
            if (between.Contains(y) || guardNames.ContainsKey(y)) return;
            if (IsReturn(s))
            {
                if (firstOfItsKind.TryGetValue("", out var origin)) impl[origin.Iri].Add(y);
            }
            else if (s.Kind == StateKind.Reference)
            {
                foreach (var iri in Context.Implemented(s.ReferencedState!))
                {
                    if (firstOfItsKind.TryGetValue(iri, out var reference)) impl[reference.Iri].Add(y);
                }
            }
            else
            {
                foreach (var iri in Context.Implemented(s))
                {
                    if (impl.ContainsKey(iri) && !firstOfItsKind.ContainsValue(xStates[iri])) impl[iri].Add(y);
                }
            }
        }

        private bool ReadX()
        {
            if (xPath == null) xSegments = Segments.Of(xBehavior);
            var own = States(xBehavior).Where(s => xPath == null ? xSegments.PathOf(s) == null : xPath.Contains(s)).ToList();
            foreach (var s in own)
            {
                if (IsReturn(s) || s.Kind == StateKind.Reference)
                {
                    var meaning = IsReturn(s) ? "" : s.ReferencedState!.Iri;
                    if (firstOfItsKind.TryGetValue(meaning, out var same))
                    {
                        standsFor[s] = same;
                        continue;
                    }
                    firstOfItsKind[meaning] = s;
                }
                xStates[s.Iri] = s;
                impl[s.Iri] = new SortedSet<int>();
            }
            for (var y = 0; y < yStates.Count; y++) AddImplementing(y);
            var transitions = xBehavior.Transitions.Where(t => xPath == null ? !xSegments.IsInside(t)
                : t.Source is { } source && xPath.Inner.Contains(source) && t.Target is { } target && xPath.Contains(target)).ToList();
            foreach (var t in transitions)
            {
                var from = t.Source!;
                var to = t.Target!;
                var e = new Edge(t, t.AlpsType, Ends(from), Ends(to), from.Kind == StateKind.Group, to.Kind == StateKind.Group);
                if (e.Origins.Count > MaxGroup || e.Targets.Count > MaxGroup)
                {
                    context.NotSupported(true, t, "The group at " + Names.Quoted(t) + " has more than " + MaxGroup + " states.");
                    return false;
                }
                if (e.Type == AlpsTransitionType.Finalized && (e.FromGroup || e.ToGroup))
                {
                    context.Add("B13", Severity.SpecificationError, t, null, "The final transition " + Names.Quoted(t)
                        + " begins or ends at a group, which cannot be fulfilled.");
                    continue;
                }
                edges.Add(e);
            }
            foreach (var x in own)
            {
                if (x.Kind == StateKind.Placeholder && impl[x.Iri].Count == 0) FindPlaceholder(x);
            }
            return true;
        }

        /// <summary>
        /// A placeholder is a state like any other, only that any state can stand for it. So Y need not name it: it is where
        /// the transitions of Y begin that implement its exits, and if none of them can be reached, the state that a transition
        /// to it leads to. Without any rule for the placeholder itself nothing is looked for, as every way to go on is fine then.
        /// </summary>
        private void FindPlaceholder(State x)
        {
            var matters = edges.Any(e => e.Type != AlpsTransitionType.Advice && e.Origins.Contains(x)
                || e.Type == AlpsTransitionType.FlowRestrictor && e.Targets.Contains(x));
            if (!matters) return;
            var found = new LinkedHashSet<State>();
            foreach (var t in FlowsAt(x, true)) found.AddAll(Members(t.Source!));
            var exits = new HashSet<State>(found);
            foreach (var t in FlowsAt(x, false))
            {
                foreach (var target in Members(t.Target!))
                {
                    // Several subjects can hand over to each other, so any exit counts there.
                    var reached = parts.Count > 1 ? exits.Count > 0
                        : StatesAt(flow.Reachable(NumbersOf(new HashSet<State> { target }))).Any(exits.Contains);
                    if (!reached) found.Add(target);
                }
            }
            impl[x.Iri].UnionWith(NumbersOf(new HashSet<State>(found)));
        }

        /// <summary>All numbers of these states; inside choice segments a state has several.</summary>
        private List<int> NumbersOf(HashSet<State> ys) => Enumerable.Range(0, yStates.Count)
            .Where(y => ys.Contains(StateAt(y)) && !between.Contains(y) && !guardNames.ContainsKey(y)).ToList();

        /// <summary>The transitions of Y that implement those of X from or to a state.</summary>
        private List<Transition> FlowsAt(State x, bool from)
        {
            var rules = edges.Where(e => IsFlow(e.Transition) && e.Type != AlpsTransitionType.Advice && (from ? e.Origins : e.Targets).Contains(x))
                .Select(e => e.Transition).ToList();
            return YTransitions().Where(t => IsFlow(t) && rules.Any(r => ImplementsTransition(t, r))).ToList();
        }

        // ---------------------------------------------------------------- guards

        /// <summary>The guards of a subject that can be checked. Those of X are reported here only once, with their subject.</summary>
        private List<Guard> GuardsOf(Subject subject, SubjectBehavior guarded, bool spec)
        {
            var result = new List<Guard>();
            foreach (var b in Guard.Of(subject, spec ? context.X : context.Y))
            {
                if (!IsSupported(b, spec)) continue;
                var read = Guard.Read(b);
                if (b.GuardedBehaviors.Count > 0 && !b.GuardedBehaviors.Contains(guarded) && read.Whole)
                {
                    context.NotSupported(spec, b, "The guard " + Names.Quoted(b) + " guards another behavior than "
                        + Names.Quoted(guarded) + ", which is not supported yet.");
                    continue;
                }
                var wrong = new List<string>();
                var g = Segments.Of(guarded).WithInside(read, wrong);
                foreach (var w in wrong)
                {
                    context.Add("H7", spec ? Severity.SpecificationError : Severity.Error, spec ? b : null, spec ? null : b,
                        "The guard " + Names.Quoted(b) + " " + w + ".");
                }
                if (g == null) continue;
                var outside = g.Jumps.FirstOrDefault(s => !guarded.Equals(s.Behavior));
                if (outside != null)
                {
                    context.NotSupported(spec, b, "The guard " + Names.Quoted(b) + " continues in " + Names.Quoted(outside)
                        + ", which is not a state of " + Names.Quoted(guarded) + ". This is not supported yet.");
                    continue;
                }
                result.Add(g);
            }
            return result;
        }

        /// <summary>Rules B20 and B22: adds what guards can do to the runs, and compares guards that implement one of X.</summary>
        private bool ReadGuards()
        {
            var xGuards = GuardsOf(xSubject, xBehavior, true);
            var all = GuardsOf(ySubject, yBehavior, false);
            var readable = new HashSet<string>(xGuards.Select(g => g.Behavior.Iri));
            foreach (var g in all)
            {
                if (g.AlwaysReturns) continue;
                var links = context.ImplementedProvided(g.Behavior);
                // What a guard of X that cannot be checked allows is not known; that it is not checked is reported.
                if (Guard.Of(xSubject, context.X).Any(b => links.Contains(b.Iri) && !readable.Contains(b.Iri))) unknownGuards.Add(g);
                yGuards[g] = xGuards.Where(x => links.Contains(x.Behavior.Iri)).ToList();
            }
            new AdditionalGuards(context, xSubject, xBehavior, xGuards).Check(yBehavior, all);
            // A jump into a choice segment can add new situations, which are guarded too.
            var complete = ForEveryPlace(y =>
            {
                foreach (var g in yGuards.Keys)
                {
                    if (!Guards(g, y)) continue;
                    var n = flow.AddGuard(y, g.Ends, IsPermitted(g, y));
                    yStates.Add(g.First);
                    guardNames[n] = "guard " + Names.Of(g.Behavior);
                    guardOf[n] = g;
                    foreach (var t in g.Jumps)
                    {
                        var to = Jump(y, t);
                        if (to < 0) return false;
                        flow.AddTransition(n, to);
                    }
                    if (!g.Ends && g.Jumps.Count == 0) flow.AddTransition(n, n); // it never comes back
                }
                return true;
            });
            if (!complete) return false;
            foreach (var x in xGuards) CheckGuard(x, all);
            CheckOrder(xGuards, all);
            return true;
        }

        /// <summary>Rule B24: adds the guards that can interrupt this macro or guard.</summary>
        private void ReadInterrupters()
        {
            if (interrupters.Count == 0 && limited.Count == 0) return;
            var here = new List<Limited>();
            foreach (var l in limited)
            {
                var wrong = new List<string>();
                var g = Segments.Of(yBehavior).WithInside(l.Guard, wrong);
                foreach (var w in wrong) context.Error("H7", null, l.Guard.Behavior, "The guard " + Names.Quoted(l.Guard.Behavior) + " " + w + ".");
                if (g != null) here.Add(new Limited(g, l.InX, l.Permitted, l.Restarts));
            }
            ForEveryPlace(y =>
            {
                if (IsReturn(StateAt(y)) || StateAt(y).Kind == StateKind.Reference) return true;
                var all = new List<Interrupter>(interrupters);
                foreach (var l in here)
                {
                    if (!l.Guard.States.Contains(StateAt(y))) continue;
                    all.Add(new Interrupter("guard " + Names.Of(l.Guard.Behavior), l.Permitted || l.InX.Any(x => IsGuardedInX(x, y)), l.Restarts));
                }
                foreach (var i in all)
                {
                    var n = flow.AddGuard(y, !i.Restarts, i.Permitted);
                    yStates.Add(StateAt(y));
                    guardNames[n] = i.Name;
                    if (i.Restarts) flow.AddTransition(n, flow.Initial);
                    else abandoned.Add(n);
                }
                return true;
            });
        }

        /// <summary>What can interrupt a macro called in a state: every guard that can interrupt this state.</summary>
        private List<Interrupter> InterruptersOf(State y)
        {
            var nodes = new LinkedHashMap<string, List<int>>();
            for (var n = 0; n < yStates.Count; n++)
            {
                if (guardNames.ContainsKey(n) || unreached.Contains(n) || !StateAt(n).Equals(y)) continue;
                foreach (var next in flow.Next(n))
                {
                    if (guardNames.TryGetValue(next, out var name) && !flow.IsGap(next)) nodes.ComputeIfAbsent(name, () => new List<int>()).Add(next);
                }
            }
            return nodes.Select(e => new Interrupter(e.Key, e.Value.All(flow.IsPermitted), ComesBack(e.Value, y))).ToList();
        }

        /// <summary>A timeout or cancellation of the state that calls a macro ends the macro too, unless X has it as well.</summary>
        private List<Interrupter> TimeoutsOf(State x, State y)
        {
            var result = new List<Interrupter>();
            foreach (var t in Situations.Exits(y))
            {
                if (!Situations.IsAnytime(t)) continue;
                var permitted = Situations.Exits(x).Any(e => Situations.IsAnytime(e) && ImplementsTransition(t, e));
                result.Add(new Interrupter("transition " + Names.Of(t), permitted, ComesBack(After(t), y)));
            }
            return result;
        }

        /// <summary>Whether a run always enters a state again after each of these numbers.</summary>
        private bool ComesBack(IEnumerable<int> from, State y)
        {
            bool Again(Flow.Step s) => !guardNames.ContainsKey(s.State) && StateAt(s.State).Equals(y);
            return from.All(n => flow.Obligation(n, 0, (s, m) => 0, s => !Again(s), Again) == null);
        }

        /// <summary>The guards that may name states inside a macro called in this state.</summary>
        private List<Limited> LimitedIn(State y)
        {
            if (Context.IsProvided(yBehavior)) return limited.Select(l => new Limited(l.Guard, l.InX, l.Permitted, false)).ToList();
            return yGuards.Keys.Where(g => !g.Whole).Select(g => new Limited(g, yGuards[g], unknownGuards.Contains(g),
                !g.Ends && g.Jumps.All(t => t.Equals(y) || number.TryGetValue(t, out var n) && ComesBack(new[] { n }, y)))).ToList();
        }

        /// <summary>The guards limited to certain states that can interrupt a guard of Y in these states.</summary>
        private List<Limited> LimitedIn(Guard x, Guard y)
        {
            var result = new List<Limited>();
            foreach (var other in yGuards.Keys)
            {
                if (other.Equals(y) || !other.IsLimitedTo(y.Behavior)) continue;
                var above = other.IsAbove(y, context.Y);
                if (above == false) continue;
                if (above == null || yGuards[other].Any(g => g.IsAbove(x, context.X) == null))
                {
                    context.NotSupported(false, y.Behavior, "Whether the guard " + Names.Quoted(other.Behavior) + " can interrupt the guard "
                        + Names.Quoted(y.Behavior) + " is not known, because a layer or its priority number is missing.");
                    continue;
                }
                result.Add(new Limited(other, yGuards[other].Where(g => g.IsAbove(x, context.X) == true).ToList(), unknownGuards.Contains(other), false));
            }
            return result;
        }

        /// <summary>Rule B26: if X gives one guard a higher priority than another, Y must do that too.</summary>
        private void CheckOrder(List<Guard> xGuards, List<Guard> all)
        {
            foreach (var first in xGuards)
            {
                foreach (var second in xGuards)
                {
                    if (first.IsAbove(second, context.X) != true) continue;
                    foreach (var a in all)
                    {
                        if (!context.ImplementedProvided(a.Behavior).Contains(first.Behavior.Iri)) continue;
                        foreach (var b in all)
                        {
                            if (a.Equals(b) || !context.ImplementedProvided(b.Behavior).Contains(second.Behavior.Iri)) continue;
                            var above = a.IsAbove(b, context.Y);
                            if (above == null)
                            {
                                context.NotSupported(false, a.Behavior, "Whether the guard " + Names.Quoted(a.Behavior)
                                    + " has a higher priority than " + Names.Quoted(b.Behavior)
                                    + " is not known, because a layer or its priority number is missing.");
                            }
                            else if (above == false)
                            {
                                context.Error("B26", first.Behavior, a.Behavior, "The guard " + Names.Quoted(a.Behavior)
                                    + " must be on a layer with a higher priority (a smaller number) than " + Names.Quoted(b.Behavior)
                                    + ", as " + Names.Quoted(first.Behavior) + " is in the specification.");
                            }
                        }
                    }
                }
            }
        }

        /// <summary>Rule B22 for the states inside macros and other guards that a guard of X covers.</summary>
        private void AddOpenInside(Guard x, List<Guard> ys, List<Guard> all, LinkedHashSet<State> unguarded)
        {
            bool IsUnguarded(State s) => !ys.Any(g => g.Whole || g.States.Contains(s));
            var inside = Guard.WithMacros(yBehavior);
            inside.Remove(yBehavior);
            foreach (var host in all)
            {
                var links = context.ImplementedProvided(host.Behavior);
                inside.AddAll(Guard.WithMacros(host.Behavior));
                var above = x.Whole && GuardsOf(xSubject, xBehavior, true)
                    .Any(h => links.Contains(h.Behavior.Iri) && x.IsAbove(h, context.X) == true);
                if (above)
                {
                    unguarded.AddAll(States(host.Behavior).Where(s => !IsReturn(s) && s.Kind != StateKind.Reference && IsUnguarded(s)));
                }
            }
            foreach (var s in inside.SelectMany(States))
            {
                if (x.States.Any(t => Context.Implemented(s).Contains(t.Iri)) && IsUnguarded(s)) unguarded.Add(s);
            }
        }

        /// <summary>What can interrupt a guard of Y that implements one of X: guards of the whole behavior on a layer above it.</summary>
        private List<Interrupter> InterruptersOf(Guard x, Guard y)
        {
            var result = new List<Interrupter>();
            foreach (var other in yGuards.Keys)
            {
                if (other.Equals(y) || !other.Whole) continue;
                var above = other.IsAbove(y, context.Y);
                if (above == false) continue;
                var same = yGuards[other].Where(g => g.Whole).Select(g => g.IsAbove(x, context.X)).ToList();
                var permitted = unknownGuards.Contains(other) || same.Contains(true);
                var unknown = above == null || same.Contains(null);
                if (!permitted && unknown)
                {
                    if (!x.Behavior.Transitions.Any(IsFlow)) continue;
                    context.NotSupported(false, y.Behavior, "Whether the guard " + Names.Quoted(other.Behavior) + " can interrupt the guard "
                        + Names.Quoted(y.Behavior) + " is not known, because a layer or its priority number is missing.");
                    continue;
                }
                result.Add(new Interrupter("guard " + Names.Of(other.Behavior), permitted, false));
            }
            return result;
        }

        /// <summary>Whether X has the same guard in this place, so that what it skips is allowed.</summary>
        private bool IsPermitted(Guard g, int y) => unknownGuards.Contains(g) || yGuards[g].Any(x => IsGuardedInX(x, y));

        /// <summary>Whether a state implements what a guard of X guards; a choice segment stands for everything in it.</summary>
        private bool IsGuardedInX(Guard x, int y)
        {
            if (x.Whole) return true;
            var places = new List<int> { y };
            foreach (var p in ySegments.PathsAround(StateAt(y))) places.Add(number[ySegments.SegmentOf(p)]);
            return x.States.Where(s => impl.ContainsKey(s.Iri)).Any(s => places.Any(impl[s.Iri].Contains)
                || between.Contains(y) && impl[s.Iri].Contains(number[StateAt(y)]));
        }

        private bool Guards(Guard g, int y) => g.Whole || g.States.Contains(StateAt(y));

        private void CheckGuard(Guard x, List<Guard> all)
        {
            var xb = x.Behavior;
            bool Implements(SubjectBehavior b) => context.ImplementedProvided(b).Contains(xb.Iri);
            var ys = all.Where(g => Implements(g.Behavior)).ToList();
            if (ys.Count == 0)
            {
                if (Guard.Of(ySubject, context.Y).Any(Implements)) return; // it cannot be read, which is reported
                var deactivated = Guard.All(ySubject, context.Y).FirstOrDefault(Implements);
                if (deactivated != null)
                {
                    context.Error("B22", xb, deactivated, "The guard " + Names.Quoted(deactivated) + " implements the guard "
                        + Names.Quoted(xb) + ", but it is deactivated: its layer has a lower priority than the normal behavior.");
                }
                else
                {
                    context.Error("B22", xb, ySubject, "No guard of " + Names.Quoted(ySubject) + " implements the guard " + Names.Quoted(xb) + ".");
                }
                return;
            }
            var unguarded = new LinkedHashSet<State>();
            for (var y = 0; y < yStates.Count; y++)
            {
                if (!guardNames.ContainsKey(y) && IsGuardedInX(x, y) && !ys.Any(g => Guards(g, y))) unguarded.Add(StateAt(y));
            }
            AddOpenInside(x, ys, all, unguarded);
            if (unguarded.Count > 0)
            {
                context.Error("B22", xb, ys[0].Behavior, "The guard " + Names.Quoted(ys[0].Behavior) + " must guard "
                    + (x.Whole ? "the whole behavior" : "every state that implements a guarded one") + ", but it does not guard "
                    + string.Join(", ", unguarded.Select(Names.Quoted).Distinct()) + ".");
            }
            foreach (var g in ys)
            {
                new BehaviorCheck(context, implementers, xExchanges, xSubject, ySubject, xb, g.Behavior)
                {
                    interrupters = InterruptersOf(x, g),
                    limited = LimitedIn(x, g),
                }.Run();
                if (!Context.Implemented(g.First).Contains(x.First.Iri))
                {
                    context.Error("B22", x.First, g.First, "The guard " + Names.Quoted(g.Behavior) + " starts with "
                        + Names.Quoted(g.First) + ", which does not implement " + Names.Quoted(x.First) + ", the first state of "
                        + Names.Quoted(xb) + ".");
                }
                CheckGuardEnds(x, g);
            }
        }

        private void CheckGuardEnds(Guard x, Guard y)
        {
            var start = "The guard " + Names.Quoted(y.Behavior);
            var unlike = ", but " + Names.Quoted(x.Behavior) + " cannot.";
            if (y.Returns && !x.Returns) context.Error("B22", x.Behavior, y.Behavior, start + " can return to the interrupted state" + unlike);
            if (y.Ends && !x.Ends) context.Error("B22", x.Behavior, y.Behavior, start + " can end the process" + unlike);
            if (x.Ends && !y.Ends)
            {
                context.Error("B22", x.Behavior, y.Behavior, start + " cannot end the process, but " + Names.Quoted(x.Behavior) + " can.");
            }
            foreach (var t in y.Jumps)
            {
                if (!x.Jumps.Any(s => Context.Implemented(t).Contains(s.Iri)))
                {
                    context.Error("B22", x.Behavior, y.Behavior, start + " can continue in " + Names.Quoted(t)
                        + ", which implements no state where " + Names.Quoted(x.Behavior) + " can continue.");
                }
            }
        }

        private static IReadOnlyList<State> Members(State s)
        {
            if (s.Kind != StateKind.Group) return new[] { s };
            var result = new LinkedHashSet<State>();
            foreach (var inner in s.InnerStates) result.AddAll(Members(inner));
            return result.ToList();
        }

        // ---------------------------------------------------------------- states

        private void CheckStates()
        {
            foreach (var x in xStates.Values)
            {
                if (x.Kind == StateKind.Group) continue;
                var numbers = impl[x.Iri];
                var ys = StatesAt(numbers);
                if (IsReturn(x) || x.Kind == StateKind.Reference)
                {
                    var guard = Guard.IsGuard(xBehavior);
                    if (ys.Count == 0)
                    {
                        context.Error(guard ? "B22" : "B19", x, yBehavior, "The " + (guard ? "guard " : "macro ") + Names.Quoted(yBehavior)
                            + (IsReturn(x) ? " never returns to its origin."
                                : " never continues in a state that implements " + Names.Quoted(x.ReferencedState!) + "."));
                    }
                    continue;
                }
                foreach (var y in ys) CheckStateType(x, y);
                if (x.Kind == StateKind.Placeholder) continue;
                var lower = x.IsAbstract ? Bound(x, Alps.implementationLowerBound, 1) : 1;
                var upper = x.IsAbstract ? Bound(x, Alps.implementationUpperBound, int.MaxValue) : 1;
                if (lower > upper)
                {
                    context.Add("B2", Severity.SpecificationError, x, null, "The lower bound of " + Names.Quoted(x) + " is above its upper bound.");
                    continue;
                }
                if (ys.Count == 0 && (lower == 0 || IsBetweenMerged(x)))
                {
                    leftOut.Add(x.Iri);
                }
                else if (ys.Count == 0)
                {
                    context.Error("M2", x, ySubject, "No state of " + Who() + " implements " + Names.Quoted(x) + ".");
                }
                else if (ys.Count < lower || ys.Count > upper)
                {
                    context.Error("B2", x, ySubject, ys.Count + " state(s) implement " + Names.Quoted(x) + ", but "
                        + (ys.Count < lower ? "at least " + lower : "at most " + upper) + " may: " + Names.List(ys.Select(Names.Of)) + ".");
                }
                if (x.Values(Alps.cycleAllowed).Any(v => v == "false" || v == "0"))
                {
                    foreach (var y in OnePerState(numbers))
                    {
                        if (flow.IsInLoop(y, n => IsSame(n, y)))
                        {
                            context.Error("B3", x, StateAt(y), "The process can come back to " + Names.Quoted(StateAt(y)) + ", which "
                                + Names.Quoted(x) + " does not allow.");
                        }
                    }
                }
            }
        }

        private static int Bound(State x, string property, int otherwise)
        {
            foreach (var v in x.Values(property))
            {
                // Not a number: no bound, as for "*".
                if (int.TryParse(Names.Strip(v), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n >= 0) return n;
            }
            return otherwise;
        }

        private void CheckStateType(State x, State y)
        {
            bool fits;
            switch (x.Kind)
            {
                case StateKind.Do:
                    fits = y.Kind == StateKind.Do || y.Kind == StateKind.Macro;
                    break;
                case StateKind.Send:
                case StateKind.Receive:
                case StateKind.ChoiceSegment:
                case StateKind.ChoiceSegmentPath:
                    fits = x.Kind == y.Kind;
                    break;
                default:
                    fits = true;
                    break;
            }
            // An abstract state that does not say its type leaves it open.
            if (open && y.IsAbstract && (y.Kind == StateKind.Other || y.Kind == StateKind.Placeholder)) fits = true;
            if (!fits)
            {
                context.Error("B1", x, y, "The " + Names.OfKind(y.Kind) + " state " + Names.Quoted(y)
                    + " cannot implement the " + Names.OfKind(x.Kind) + " state " + Names.Quoted(x) + ".");
            }
        }

        /// <summary>Whether a state only sends or receives abstract messages between subjects that Y merges (S3).</summary>
        private bool IsBetweenMerged(State x)
        {
            if (x.Kind != StateKind.Send && x.Kind != StateKind.Receive) return false;
            var messages = x.OutgoingTransitions.Where(t => t.Kind == TransitionKind.Send || t.Kind == TransitionKind.Receive).ToList();
            return messages.Count > 0 && messages.All(t => t.Partner is { } partner && ImplementersOf(partner).Any(parts.Contains)
                && xExchanges.Any(e => IsExchangeOf(e, t) && e.Type == ExchangeType.Abstract)
                && !xExchanges.Any(e => IsExchangeOf(e, t) && e.Type != ExchangeType.Abstract));
        }

        private IReadOnlyList<Subject> ImplementersOf(Subject x) => implementers.TryGetValue(x.Iri, out var ys) ? ys : NoSubjects;

        private bool IsExchangeOf(Exchange e, Transition t)
        {
            var sends = t.Kind == TransitionKind.Send;
            return (sends ? e.Sender : e.Receiver).Iri == xSubject.Iri && (sends ? e.Receiver : e.Sender).Iri == t.Partner!.Iri
                && (t.MessageType == null || e.Message == null || e.Message.Iri == t.MessageType.Iri);
        }

        /// <summary>Rule B11: one state of Y for several of X.</summary>
        private void CheckMergedStates()
        {
            for (var n = 0; n < yStates.Count; n++)
            {
                var y = StateAt(n);
                var xs = Context.Implemented(y).Select(xStates.Get).OfType<State>().ToList();
                if (xs.Count < 2) continue;
                foreach (var x in xs)
                {
                    if (!x.IsAbstract && x.Kind != StateKind.Placeholder || x.IsFinalized)
                    {
                        context.Error("B11", x, y, Names.Quoted(y) + " implements several states, but " + Names.Quoted(x)
                            + (x.IsFinalized ? " is finalized." : " is not abstract."));
                    }
                }
                foreach (var e in edges)
                {
                    var both = e.Origins.Any(xs.Contains) && e.Targets.Any(xs.Contains) && !e.SameEnds;
                    if (both && (e.Type == AlpsTransitionType.Finalized || e.Type == AlpsTransitionType.FlowRestrictor))
                    {
                        context.Error("B11", e.Transition, y, Names.Quoted(y) + " implements both ends of the "
                            + (e.Type == AlpsTransitionType.Finalized ? "final transition " : "flow restrictor ") + Describe(e) + ".");
                    }
                }
            }
        }

        /// <summary>
        /// Takes the states Y may leave out away from X: <c>A -> D -> B</c> becomes <c>A -> B</c>. Without one clear successor
        /// of D there is no such rule, and the order around D cannot be checked.
        /// </summary>
        private void ContractLeftOut()
        {
            foreach (var iri in leftOut)
            {
                var d = xStates[iri];
                var outgoing = edges.Where(e => e.Origins.Contains(d) && IsFlow(e.Transition)).ToList();
                var incoming = edges.Where(e => e.Targets.Contains(d) && IsFlow(e.Transition)).ToList();
                var result = edges.Where(e => !e.Origins.Contains(d) && !e.Targets.Contains(d)).ToList();
                var simple = outgoing.Count <= 1 && !incoming.Concat(outgoing).Any(e => e.FromGroup || e.ToGroup || e.Type == AlpsTransitionType.Finalized);
                if (!simple)
                {
                    context.NotSupported(true, d, "Y leaves out " + Names.Quoted(d) + ", which is allowed. The order of the states"
                        + " around it was not checked.");
                    mayComeFirst.UnionWith(outgoing.SelectMany(e => e.Targets).Select(t => t.Iri));
                }
                else if (outgoing.Count == 1)
                {
                    var o = outgoing[0];
                    if (d.IsInitialState || mayComeFirst.Contains(iri)) mayComeFirst.UnionWith(o.Targets.Select(t => t.Iri));
                    foreach (var i in incoming)
                    {
                        if (i.Origins.Contains(d)) continue; // a loop on D itself
                        var type = i.Type == o.Type || o.Type == AlpsTransitionType.None ? i.Type
                            : i.Type == AlpsTransitionType.None ? o.Type : (AlpsTransitionType?)null;
                        if (type != null) result.Add(new Edge(i.Transition, type.Value, i.Origins, o.Targets, false, false));
                    }
                }
                edges = result;
            }
        }

        // ---------------------------------------------------------------- transitions

        public bool IsImplemented(List<State> states) => states.All(s => impl[s.Iri].Count > 0);

        public SortedSet<int> Impl(State x) => impl[x.Iri];

        public SortedSet<int> Impl(List<State> states) => new SortedSet<int>(states.SelectMany(s => impl[s.Iri]));

        public static bool ImplementsTransition(Transition y, Transition x) => Context.Implemented(y).Contains(x.Iri);

        /// <summary>Whether one state of Y stands for both ends of the rule, which fulfils it (B11).</summary>
        public bool IsMerged(int y, Edge e) => !e.FromGroup && !e.SameEnds && e.Targets.All(t => impl[t.Iri].Contains(y));

        /// <summary>Rule B4: every transition of X exists, at every state that implements its origin.</summary>
        private void CheckExits()
        {
            foreach (var e in edges)
            {
                if (e.Type == AlpsTransitionType.FlowRestrictor) continue;
                var x = e.Transition;
                if (e.Type == AlpsTransitionType.Advice)
                {
                    if (!YTransitions().Any(t => ImplementsTransition(t, x)))
                    {
                        context.Add("B15", Severity.Note, x, null, "The advice " + Describe(e) + " is not followed.");
                    }
                    continue;
                }
                if (!IsImplemented(e.Origins)) continue; // a missing state is reported; a placeholder that nothing leads to demands nothing
                var origins = Impl(e.Origins);
                var any = false;
                foreach (var y in OnePerState(origins))
                {
                    var found = Exits(y).Where(t => ImplementsTransition(t, x)).ToList();
                    any |= found.Count > 0;
                    foreach (var t in found) CheckTransition(e, t);
                    if (found.Count == 0 && !e.FromGroup && !IsMerged(y, e))
                    {
                        context.Error("B4", x, StateAt(y), "No exit of " + Names.Quoted(StateAt(y)) + " implements the transition " + Describe(e) + ".");
                    }
                }
                if (e.FromGroup && !any)
                {
                    context.Error("B4", x, ySubject, "No exit of the states that implement the group implements the transition " + Describe(e) + ".");
                }
                var starts = StatesAt(origins);
                foreach (var t in YTransitions())
                {
                    if (IsFlow(t) && ImplementsTransition(t, x) && !Members(t.Source!).Any(starts.Contains))
                    {
                        context.Error("B4", x, t, "The transition " + Names.Quoted(t) + " implements " + Describe(e) + ", but it starts at "
                            + Names.Quoted(t.Source!) + ", which does not implement its origin.");
                    }
                }
            }
        }

        private List<Transition> YTransitions() => yPath != null ? yPath.Transitions(yBehavior) : yBehaviors.SelectMany(b => b.Transitions).ToList();

        private void CheckTransition(Edge e, Transition y)
        {
            var x = e.Transition;
            var special = x.Kind == TransitionKind.Time || x.Kind == TransitionKind.UserCancel || x.Kind == TransitionKind.SendingFailed;
            var openKind = !special && (x.Kind == TransitionKind.Other || open && y.Kind == TransitionKind.Other
                || e.Origins.Any(s => s.Kind == StateKind.Other || s.Kind == StateKind.Placeholder));
            if (!openKind && x.Kind != y.Kind)
            {
                context.Error("B4", x, y, "The " + Names.OfKind(y.Kind) + " transition " + Names.Quoted(y) + " cannot implement the "
                    + Names.OfKind(x.Kind) + " transition " + Describe(e) + ".");
                return;
            }
            if (x.Partner is { } partner)
            {
                var allowed = ImplementersOf(partner);
                // Without any it is reported with the subject.
                if (allowed.Count > 0 && !(open && y.Partner == null) && (y.Partner == null || !allowed.Contains(y.Partner)))
                {
                    context.Error("B4", x, y, Names.Quoted(y) + " has " + (y.Partner is { } other ? Names.Quoted(other) : "no subject")
                        + " as its partner, which does not implement " + Names.Quoted(partner) + ".");
                }
            }
            if (x.MessageType is { } message && (!open || y.MessageType != null))
            {
                var match = context.Messages.Match(y.MessageType, message);
                if (match != Match.Yes)
                {
                    var undecided = match == Match.Unknown && context.Mode == Mode.OpenWorld;
                    context.Add("N1", undecided ? Severity.NotChecked : Severity.Error, x, y, Names.Quoted(y) + " uses "
                        + (y.MessageType is { } own ? Names.Quoted(own) : "no message")
                        + (undecided ? ", whose parent is in neither model. It may be " : ", which neither implements nor is a sub-class of ")
                        + Names.Quoted(message) + ".");
                }
            }
            if (x.Timeout != null && x.Timeout != y.Timeout)
            {
                context.Add("B4", Severity.Warning, x, y, "The timeout of " + Names.Quoted(y) + " is " + (y.Timeout ?? "not set")
                    + ", in the specification it is " + x.Timeout + ".");
            }
        }

        /// <summary>Rule B14: a finalized state has exactly its exits.</summary>
        private void CheckFinalizedStates()
        {
            foreach (var x in xStates.Values)
            {
                if (!x.IsFinalized) continue;
                foreach (var y in OnePerState(impl[x.Iri]))
                {
                    foreach (var t in Exits(y))
                    {
                        if (!edges.Any(e => e.Type != AlpsTransitionType.FlowRestrictor && e.Origins.Contains(x) && ImplementsTransition(t, e.Transition)))
                        {
                            context.Error("B14", x, StateAt(y), "The state " + Names.Quoted(x) + " is finalized, but "
                                + Names.Quoted(StateAt(y)) + " has the additional exit " + Names.Quoted(t) + ".");
                        }
                    }
                    foreach (var guard in flow.AdditionalGuards(y))
                    {
                        context.Error("B23", x, StateAt(y), "The state " + Names.Quoted(x) + " is finalized, but the " + guardNames[guard]
                            + " can interrupt " + Names.Quoted(StateAt(y)) + " without returning to it.");
                    }
                }
            }
        }

        // ---------------------------------------------------------------- what must come after

        /// <summary>Rules B5, B7, B8, B12 and B16, from every state that implements the origin.</summary>
        private void CheckTriggers()
        {
            foreach (var x in xStates.Values)
            {
                var own = edges.Where(e => !e.FromGroup && e.Origins.Contains(x)).ToList();
                var demands = own.Where(e => e.Triggers && IsImplemented(e.Targets)).ToList();
                var known = own.Where(e => IsFlow(e.Transition)).ToList();
                if (demands.Count == 0) continue;
                // Additional exits may also lead to what a precedence transition of X leads to. Nothing can be said if an exit of
                // X leads to a placeholder.
                var outcomes = known.Where(e => IsImplemented(e.Targets)).ToList();
                var free = outcomes.Count < known.Count;
                foreach (var y in OnePerState(impl[x.Iri]))
                {
                    var owed = demands.Where(e => !IsMerged(y, e)).ToList();
                    if (owed.Count == 0) continue;
                    var strict = !free && owed.Count == demands.Count;
                    if (StateAt(y).IsEndState && !x.IsEndState && strict)
                    {
                        context.Add(owed[0].Rule, Severity.Error, owed[0].Transition, StateAt(y), "The process can end in "
                            + Names.Quoted(StateAt(y)) + ", but " + Demanded(outcomes) + " must come after it.", NamesAlong(flow.RunTo(y), new[] { y }));
                    }
                    if (strict)
                    {
                        CheckAbandoned(StateAt(y), impl[x.Iri], outcomes);
                        foreach (var guard in flow.AdditionalGuards(y)) CheckAdditionalExit(y, guard, Leaving(y, guard), outcomes);
                    }
                    foreach (var t in Exits(y))
                    {
                        var labelled = known.Where(e => ImplementsTransition(t, e.Transition)).ToList();
                        foreach (var e in labelled) CheckKnownExit(y, t, e);
                        if (labelled.Count > 0 || !strict) continue;
                        foreach (var start in After(t)) CheckAdditionalExit(y, start, Leaving(y, t), outcomes);
                    }
                }
            }
            // Precedence alone demands nothing after A, but its exit must be able to lead to B.
            foreach (var e in edges)
            {
                if (e.Type != AlpsTransitionType.Precedence || !IsImplemented(e.Targets) || !IsImplemented(e.Origins)) continue;
                foreach (var y in OnePerState(Impl(e.Origins)))
                {
                    foreach (var t in Exits(y))
                    {
                        if (!ImplementsTransition(t, e.Transition)) continue;
                        var reachable = flow.Reachable(After(t));
                        if (reachable.Count == 0) continue; // the state itself is never reached
                        if (reachable.Any(flow.IsGap)) continue;
                        foreach (var b in e.Targets)
                        {
                            if (!reachable.Any(impl[b.Iri].Contains))
                            {
                                context.Error("B16", e.Transition, StateAt(y), "After " + Leaving(y, t) + ", " + Names.Quoted(b)
                                    + " can never be reached.");
                            }
                        }
                    }
                }
            }
        }

        private void CheckKnownExit(int y, Transition t, Edge e)
        {
            if (!e.Triggers || !IsImplemented(e.Targets) || IsMerged(y, e)) return;
            var all = (1 << e.Targets.Count) - 1;
            bool Done(Flow.Step s) => s.Memory == all || flow.IsGap(s.State);
            foreach (var start in After(t))
            {
                Report(y, start, Leaving(y, t), new List<Edge> { e }, true, flow.Obligation(start, 0, Visiting(e.Targets), s => !Done(s), Done));
            }
        }

        /// <summary>
        /// A state in a path need not be left by its own exits: the path can be given up, or a timeout or a guard can end the
        /// whole segment while another path goes on. What must come after this state must come anyway.
        /// </summary>
        private void CheckAbandoned(State y, SortedSet<int> numbers, List<Edge> demands)
        {
            var around = ySegments.PathsAround(y);
            if (yPath != null) around = around.TakeWhile(p => !p.State.Equals(yPath.State)).ToList();
            if (around.Count == 0) return;
            var guarded = numbers.Any(n => StateAt(n).Equals(y) && flow.AdditionalGuards(n).Count > 0);
            var given = around.FirstOrDefault(p => p.OptionalToEnd || Situations.Exits(ySegments.SegmentOf(p)).Any(Situations.IsAnytime));
            if (given == null && !guarded) return;
            var path = given ?? around[0];
            var targets = demands.SelectMany(e => e.Targets).Distinct().ToList();
            if (targets.Count > 30) return; // reported with the exits
            var enough = Masks(demands.Select(e => e.Targets), targets, 1);
            bool Done(Flow.Step s) => enough.Any(m => (s.Memory & m) == m);
            foreach (var n in numbers)
            {
                if (!StateAt(n).Equals(y) || unreached.Contains(n)) continue;
                Report(n, n, (path.OptionalToEnd ? "giving up" : "interrupting") + " the path " + Names.Quoted(path.State) + " in " + Names.Quoted(y),
                    demands, false, flow.Obligation(n, 0, Visiting(targets), s => !Done(s), Done));
            }
        }

        /// <summary>For each of the lists of states one bit for every state in it, by its place among all.</summary>
        public static List<int> Masks(IEnumerable<List<State>> lists, List<State> all, int first) =>
            lists.Select(states => states.Aggregate(0, (mask, s) => mask | first << all.IndexOf(s))).ToList();

        /// <summary>An exit only Y has must lead to what one of the exits of X demands, or back to where it started (B8).</summary>
        private void CheckAdditionalExit(int y, int start, string leaving, List<Edge> demands)
        {
            var targets = demands.SelectMany(e => e.Targets).Distinct().ToList();
            if (targets.Count > 30)
            {
                context.NotSupported(true, demands[0].Transition, "The origin of " + Describe(demands[0])
                    + " has too many targets to check additional exits.");
                return;
            }
            var enough = Masks(demands.Select(e => e.Targets), targets, 1);
            bool Done(Flow.Step s) => IsSame(s.State, y) || flow.IsGap(s.State) || enough.Any(m => (s.Memory & m) == m);
            Report(y, start, leaving, demands, false, flow.Obligation(start, 0, Visiting(targets), s => !Done(s), Done));
        }

        /// <summary>
        /// Endless loops do not break the specification and only give a note, unless a transition of X
        /// (<paramref name="required"/>) leads nowhere else: then it is not implemented.
        /// </summary>
        private void Report(int y, int start, string leaving, List<Edge> demands, bool required, Flow.Failure? failure)
        {
            if (failure == null) return;
            var what = Demanded(demands);
            var e = demands[0];
            // In a choice segment the example must also lead to the right situation of the other paths.
            var known = situations.Count == 0 || !IsFlattened(StateAt(y));
            var before = new List<int>(flow.RunTo(known ? y : start));
            if (known) before.Add(y);
            var path = NamesAlong(before, failure.Run);
            switch (failure.Kind)
            {
                case Flow.FailureKind.Ends:
                    context.Add(e.Rule, Severity.Error, e.Transition, StateAt(y), "After " + leaving
                        + (abandoned.Contains(failure.Run[failure.Run.Count - 1]) ? " " + Names.Quoted(yBehavior) + " is given up" : " the process can end")
                        + " without " + what + ".", path);
                    break;
                case Flow.FailureKind.Unreachable:
                    context.Add("B16", required ? Severity.Error : Severity.Note, e.Transition, StateAt(y), "After " + leaving + ", "
                        + what + " can never be reached.", path);
                    break;
                default:
                    context.Add("B16", Severity.Note, e.Transition, StateAt(y), "After " + leaving
                        + " the process can get to where " + what + " can no longer be reached.", path);
                    break;
            }
        }

        private string Leaving(int y, Transition t) => "leaving " + Names.Quoted(StateAt(y)) + " by " + Names.Quoted(t);

        private string Leaving(int y, int guard) => "interrupting " + Names.Quoted(StateAt(y)) + " by the " + guardNames[guard];

        public static string Demanded(List<Edge> demands) => string.Join(" or ", demands.Select(e => NamesOf(e.Targets)).Distinct());

        /// <summary>Remembers which of the given states of X the run has visited, one bit each.</summary>
        private Func<int, int, int> Visiting(List<State> states)
        {
            var bits = states.Select(s => impl[s.Iri]).ToList();
            return (state, memory) =>
            {
                for (var i = 0; i < bits.Count; i++)
                {
                    if (bits[i].Contains(state)) memory |= 1 << i;
                }
                return memory;
            };
        }

        // ---------------------------------------------------------------- what must come before

        /// <summary>For every state of X the rules that say what must come before it.</summary>
        public LinkedHashMap<State, List<Edge>> EdgesBefore()
        {
            var before = new LinkedHashMap<State, List<Edge>>();
            foreach (var e in edges)
            {
                if (!e.Precedes) continue;
                foreach (var b in e.Targets) before.ComputeIfAbsent(b, () => new List<Edge>()).Add(e);
            }
            return before;
        }

        /// <summary>Rules B6 and B7: B only after one of its origins in X; for a group after all its members (B13).</summary>
        private void CheckPrecedences()
        {
            foreach (var before in EdgesBefore()) CheckPrecedence(before.Key, before.Value);
        }

        private void CheckPrecedence(State b, List<Edge> rules)
        {
            var targets = impl[b.Iri];
            if (targets.Count == 0 || b.IsInitialState || mayComeFirst.Contains(b.Iri)) return;
            if (!rules.All(e => IsImplemented(e.Origins))) return;
            // Single origins need no memory of their own: one bit for all of them. Groups need one bit per member.
            var single = new HashSet<int>(rules.Where(e => !e.FromGroup).SelectMany(e => Impl(e.Origins)));
            var groups = rules.Where(e => e.FromGroup).Select(e => e.Origins).ToList();
            var members = groups.SelectMany(g => g).Distinct().ToList();
            if (members.Count > MaxGroup)
            {
                context.NotSupported(true, b, "The groups before " + Names.Quoted(b) + " have too many states.");
                return;
            }
            var enough = Masks(groups, members, 2);
            var visited = Visiting(members);
            // Two more bits: in a guard that X has too, and in the state it led to, which may come without its origins.
            var bits = members.Count + 1;
            var guard = 1 << bits;
            var excused = 2 << bits;
            int Remember(int state, int memory)
            {
                var m = memory & (guard - 1);
                if (flow.IsPermitted(state)) return m | guard;
                // What is open about B itself comes after it.
                if (flow.IsGap(state) && !targets.Contains(state)) return m | 1;
                return visited(state, m >> 1) << 1 | m & 1 | (single.Contains(state) ? 1 : 0) | ((memory & guard) != 0 ? excused : 0);
            }

            bool Allowed(Flow.Step s) => (s.Memory & 1) != 0 || enough.Any(m => (s.Memory & m) == m);
            var run = flow.FindAll(flow.Initial, 0, Remember, s => targets.Contains(s.State) && !Allowed(s) && (s.Memory & excused) == 0, Allowed);
            if (run == null) return;
            var last = StateAt(run[run.Count - 1]);
            var origins = string.Join(" or ", rules.Select(r => NamesOf(r.Origins)).Distinct());
            context.Add(rules[0].Rule, Severity.Error, rules[0].Transition, last, Names.Quoted(last) + " can come without " + origins
                + " before it.", NamesAlong(run));
        }

        // ---------------------------------------------------------------- groups as origins

        /// <summary>Rule B13: once all members were visited, C must come; and all must be able to happen in one run.</summary>
        private void CheckGroupOrigins()
        {
            foreach (var e in edges)
            {
                if (!e.FromGroup || !IsFlow(e.Transition) || !IsImplemented(e.Origins)) continue;
                var all = (1 << e.Origins.Count) - 1;
                var visited = Visiting(e.Origins);
                var members = Impl(e.Origins);
                if (flow.FindAll(flow.Initial, 0, visited, s => s.Memory == all, s => false) == null)
                {
                    if (flow.Reachable(new[] { flow.Initial }).Any(flow.IsGap)) continue;
                    context.Error("B13", e.Transition, ySubject, "No run visits all of " + NamesOf(e.Origins) + ", but only together they lead to "
                        + NamesOf(e.Targets) + ".");
                    continue;
                }
                if (!e.Triggers || !IsImplemented(e.Targets)) continue;
                foreach (var c in e.Targets)
                {
                    var targets = impl[c.Iri];
                    var done = all + 1;
                    int Remember(int state, int memory)
                    {
                        var m = visited(state, memory & all);
                        if (targets.Contains(state) || flow.IsGap(state)) return m == all ? m | done : m;
                        return members.Contains(state) ? m : m | memory & done;
                    }

                    var failure = flow.Obligation(flow.Initial, 0, Remember, s => s.Memory == all, s => false);
                    if (failure == null) continue;
                    var ends = failure.Kind == Flow.FailureKind.Ends;
                    context.Add("B13", ends ? Severity.Error : Severity.Note, e.Transition, ySubject, "After " + NamesOf(e.Origins)
                        + " the process can " + (ends ? "end without " : "get to where it can no longer reach ") + Names.Quoted(c) + ".",
                        NamesAlong(failure.Run));
                }
            }
        }

        // ---------------------------------------------------------------- final transitions and flow restrictors

        /// <summary>Rule B9: a final transition is a standard one (checked with the others) that also leads directly to its target.</summary>
        private void CheckFinalTransitions()
        {
            foreach (var e in edges)
            {
                if (e.Type != AlpsTransitionType.Finalized || !IsImplemented(e.Origins) || !IsImplemented(e.Targets)) continue;
                var targets = StatesAt(Impl(e.Targets));
                foreach (var y in OnePerState(Impl(e.Origins)))
                {
                    foreach (var t in Exits(y))
                    {
                        if (ImplementsTransition(t, e.Transition) && !Members(t.Target!).Any(targets.Contains))
                        {
                            context.Add("B9", Severity.Error, e.Transition, t, "The final transition " + Describe(e)
                                + " must lead directly to " + NamesOf(e.Targets) + ".", NamesAlong(Step(y, t)));
                        }
                    }
                }
            }
        }

        public static bool IsBiDirectional(Edge e) => e.Transition.Values(Alps.isBiDirectional).Any(v => v == "true" || v == "1");

        /// <summary>Rule B10.</summary>
        private void CheckFlowRestrictors()
        {
            foreach (var e in edges)
            {
                if (e.Type != AlpsTransitionType.FlowRestrictor) continue;
                Restrict(e, e.Origins, e.Targets);
                if (IsBiDirectional(e)) Restrict(e, e.Targets, e.Origins);
            }
        }

        private void Restrict(Edge e, List<State> origins, List<State> targets)
        {
            var forbidden = Impl(targets);
            foreach (var y in Impl(origins))
            {
                foreach (var next in flow.Next(y))
                {
                    var run = flow.Find(next, 0, (s, m) => 0, s => forbidden.Contains(s.State), s => false);
                    if (run == null) continue;
                    context.Add("B10", Severity.Error, e.Transition, StateAt(y), Names.Quoted(StateAt(run[run.Count - 1])) + " can come after "
                        + Names.Quoted(StateAt(y)) + ", which a flow restrictor forbids.", NamesAlong(flow.RunTo(y), new[] { y }, run));
                    break;
                }
            }
        }

        private void CheckReachability()
        {
            if (open) return; // how a state is reached may be left open
            var reachable = StatesAt(flow.Reachable(new[] { flow.Initial }));
            foreach (var e in impl)
            {
                var x = xStates[e.Key];
                foreach (var y in StatesAt(e.Value))
                {
                    if (!reachable.Contains(y))
                    {
                        context.Add("M2", Severity.Warning, x, y, Names.Quoted(y) + " implements " + Names.Quoted(x) + ", but no run ever gets there.");
                    }
                }
            }
        }

        // ---------------------------------------------------------------- choice segments

        /// <summary>Rules H4 and H5: a choice segment of X is there in Y with the same paths, and each path is compared on its own.</summary>
        private void CheckSegments()
        {
            foreach (var x in xSegments.All)
            {
                if (!impl.ContainsKey(x.Iri)) continue; // in a path, compared with that
                foreach (var y in StatesAt(impl[x.Iri]))
                {
                    if (y.Kind == StateKind.ChoiceSegment) CheckSegment(x, y);
                }
            }
            if (!xSegments.IsEmpty && xPath == null) CheckPlaces();
        }

        /// <summary>Rule H8: a choice segment is not split up; one of the parts has it as a whole.</summary>
        private void CheckSegmentsTogether()
        {
            xSegments = Segments.Of(xBehavior);
            foreach (var x in xSegments.All)
            {
                var found = yBehaviors.SelectMany(States).Count(y => y.Kind == StateKind.ChoiceSegment && Context.Implemented(y).Contains(x.Iri));
                if (found == 1) continue;
                context.Error("H8", x, ySubject, "The choice segment " + Names.Quoted(x) + " must not be split up: exactly one of " + Who()
                    + " must have it as a whole, but " + (found == 0 ? "none" : "several") + " of them implement it.");
            }
            if (!xSegments.IsEmpty) CheckPlaces();
        }

        private void CheckPlaces()
        {
            var inside = new Dictionary<string, Segments.Path?>();
            foreach (var s in States(xBehavior))
            {
                if (xSegments.PathOf(s) is { } path) inside[s.Iri] = path;
            }
            foreach (var t in xBehavior.Transitions)
            {
                if (xSegments.IsInside(t)) inside[t.Iri] = xSegments.PathOf(t.Source!);
            }
            foreach (var b in yBehaviors)
            {
                var segments = Segments.Of(b);
                foreach (var s in States(b)) CheckPlace(s, segments.PathsAround(s), inside);
                foreach (var t in b.Transitions)
                {
                    if (t.Source is { } source) CheckPlace(t, segments.PathsAround(source), inside);
                }
            }
        }

        /// <summary>What implements something in a path of X must lie in the path that implements this one.</summary>
        private void CheckPlace(PassElement y, List<Segments.Path> places, Dictionary<string, Segments.Path?> inside)
        {
            foreach (var iri in Context.Implemented(y))
            {
                if (!inside.TryGetValue(iri, out var path) || path == null
                    || places.Any(p => Context.Implemented(p.State).Contains(path.State.Iri))) continue;
                var x = context.InX(iri)!;
                context.Error("H4", x, y, Names.Quoted(y) + " implements " + Names.Quoted(x) + ", but it does not lie in a path that implements "
                    + Names.Quoted(path.State) + ".");
            }
        }

        /// <summary>
        /// Rule H10: only what X has too can end a segment of X before its paths are finished. Everything else must come back to
        /// the segment. Returns whether there is something that does.
        /// </summary>
        private bool CheckInterruptions(State x, State y)
        {
            if (xSegments.Paths(x).All(p => p.OptionalToStart && p.OptionalToEnd)) return false;
            var active = new SortedDictionary<int, Situations.Place>();
            foreach (var s in situations.Values)
            {
                foreach (var known in s.Known)
                {
                    if (s.Find(known.Key, y) is { } place) active[known.Value] = place;
                }
            }
            var allowed = new HashSet<int>();
            foreach (var t in Situations.Exits(y))
            {
                if (Situations.IsAnytime(t) && Situations.Exits(x).Any(e => Situations.IsAnytime(e) && ImplementsTransition(t, e)))
                {
                    allowed.UnionWith(After(t));
                }
            }
            var any = situations.Values.First();
            bool Back(Flow.Step s) => active.ContainsKey(s.State) || flow.IsGap(s.State);
            var result = false;
            foreach (var now in active)
            {
                var n = now.Key;
                foreach (var next in flow.Next(n))
                {
                    if (active.ContainsKey(next) || allowed.Contains(next) || flow.IsPermitted(next) || flow.IsGap(next)
                        || any.IsFinished(now.Value)) continue;
                    result = true;
                    var failure = flow.Obligation(next, 0, (s, m) => 0, s => !Back(s), Back);
                    if (failure == null) continue;
                    context.Add("H10", Severity.Error, x, y, "The choice segment " + Names.Quoted(y) + " can be left before its paths are finished, "
                        + (guardNames.TryGetValue(next, out var guard) ? "by the " + guard : "to " + Names.Quoted(StateAt(next)))
                        + ", without coming back to it. " + Names.Quoted(x) + " does not allow that.", NamesAlong(flow.RunTo(n), new[] { n }, failure.Run));
                    return false; // said once is enough
                }
            }
            return result;
        }

        private void CheckSegment(State x, State y)
        {
            var interrupted = CheckInterruptions(x, y) || interruptedAbove;
            var yPaths = ySegments.Paths(y);
            foreach (var p in xSegments.Paths(x))
            {
                var found = yPaths.Where(o => Context.Implemented(o.State).Contains(p.State.Iri)).ToList();
                if (found.Count != 1)
                {
                    context.Error("H4", p.State, y, (found.Count == 0 ? "No path" : "More than one path") + " of the choice segment "
                        + Names.Quoted(y) + " implements the path " + Names.Quoted(p.State) + ".");
                    continue;
                }
                var q = found[0];
                if (p.OptionalToStart != q.OptionalToStart)
                {
                    context.Error("H4", p.State, q.State, "The path " + Names.Quoted(q.State) + " is " + (q.OptionalToStart ? "optional" : "mandatory")
                        + " to start, but " + Names.Quoted(p.State) + " is not.");
                }
                if (p.OptionalToEnd != q.OptionalToEnd)
                {
                    context.Error("H4", p.State, q.State, "The path " + Names.Quoted(q.State) + " is " + (q.OptionalToEnd ? "optional" : "mandatory")
                        + " to end, but " + Names.Quoted(p.State) + " is not.");
                }
                var check = new BehaviorCheck(this, p, q, parts[partOf[number[y]]]) { interruptedAbove = interrupted };
                if (check.ReadPath(open, interrupted))
                {
                    check.CheckRules();
                    check.CheckSegments();
                }
            }
            foreach (var q in yPaths)
            {
                var count = xSegments.Paths(x).Count(p => Context.Implemented(q.State).Contains(p.State.Iri));
                if (count == 1) continue;
                context.Error("H4", x, q.State, "The path " + Names.Quoted(q.State) + " implements " + (count == 0 ? "no path" : "several paths")
                    + " of the choice segment " + Names.Quoted(x) + ", which must stay as it is.");
            }
        }

        /// <summary>Rule B18: where X calls a macro, Y must call the same one, or one that implements it.</summary>
        private void CheckMacros()
        {
            foreach (var x in xStates.Values)
            {
                foreach (var macro in x.Related(StandardPass.referencesMacroBehavior))
                {
                    foreach (var y in StatesAt(impl[x.Iri])) CheckCall(x, macro, y);
                }
            }
        }

        private void CheckCall(State x, PassElement macro, State y)
        {
            var called = y.Related(StandardPass.referencesMacroBehavior);
            if (called.Any(c => c.Iri == macro.Iri))
            {
                var demands = context.InX(macro.Iri) is SubjectBehavior m && m.Transitions.Any(IsFlow);
                if (!demands) return;
                var i = top.InterruptersOf(y).Concat(TimeoutsOf(x, y)).FirstOrDefault(o => !o.Permitted && !o.Restarts);
                if (i != null)
                {
                    context.NotSupported(false, y, "The " + i.Name + " can interrupt the macro " + Names.Quoted(macro)
                        + " of the specification, which " + Names.Quoted(y) + " calls directly. Whether its rules still hold then is not checked yet.");
                }
                return;
            }
            var start = Names.Quoted(x) + " calls the macro " + Names.Quoted(macro) + ", but " + Names.Quoted(y);
            if (called.Count == 0)
            {
                context.Error("B18", x, y, start + " calls none.");
                return;
            }
            var own = y.MacroBehavior;
            if (own == null)
            {
                if (context.InX(called[0].Iri) != null)
                {
                    context.Error("B18", x, y, start + " calls the macro " + Names.Quoted(called[0]) + ".");
                }
                else
                {
                    context.Add("M5", context.Mode == Mode.Strict ? Severity.Error : Severity.NotChecked, x, y, start + " calls the macro <"
                        + called[0].Iri + ">, which is not available. It may or may not implement the required one.");
                }
            }
            else if (!context.ImplementedProvided(own).Contains(macro.Iri))
            {
                context.Error("B18", x, y, start + " calls the macro " + Names.Quoted(own) + ", which does not implement it.");
            }
            else if (context.InX(macro.Iri) is SubjectBehavior xMacro)
            {
                new BehaviorCheck(context, implementers, xExchanges, xSubject, parts[partOf[number[y]]], xMacro, own)
                {
                    interrupters = top.InterruptersOf(y).Concat(TimeoutsOf(x, y)).ToList(),
                    limited = top.LimitedIn(y),
                }.Run();
            }
            else
            {
                context.NotSupported(true, x, "The macro that " + Names.Quoted(x) + " calls is not available.");
            }
        }

        // ---------------------------------------------------------------- texts

        public static string Describe(Edge e) => Names.Quoted(e.Transition) + " (" + NamesOf(e.Origins) + " to " + NamesOf(e.Targets) + ")";

        public static string NamesOf(IEnumerable<State> states) => string.Join(" and ", states.Select(Names.Quoted));

        private List<string> NamesAlong(params IEnumerable<int>[] runs) => runs.SelectMany(r => r).Where(n => !between.Contains(n))
            .Select(n => guardNames.TryGetValue(n, out var name) ? name : Names.Of(StateAt(n))).ToList();
    }
}
