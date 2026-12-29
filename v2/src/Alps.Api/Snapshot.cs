using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Alps.Api
{
    // Snapshots: immutable plain copies of a process model for fast runtime use (port of alps.java.api's snapshot layer,
    // via alps.typescript.api).
    //
    // A snapshot holds objects that point to each other directly (state.OutgoingTransitions, transition.Target,
    // transition.Partner, ...): no RDF, no inference and no lookups in a graph. That is meant for programs that read a
    // model many times, such as a workflow engine or a simulator.

    // ---------------------------------------------------------------- durations

    /// <summary>
    /// A day-time duration with nanosecond precision, read like Java's <c>Duration.parse</c> and written like
    /// <c>Duration.toString</c> (PT2H30M, PT48H, PT1.5S), so all PASS libraries agree on timeouts.
    /// </summary>
    public sealed class DayTimeDuration : IEquatable<DayTimeDuration>, IComparable<DayTimeDuration>
    {
        private static readonly Regex Pattern = new Regex(
            "^([-+]?)[Pp](?:([-+]?[0-9]+)[Dd])?([Tt](?:([-+]?[0-9]+)[Hh])?(?:([-+]?[0-9]+)[Mm])?(?:([-+]?[0-9]+)(?:[.,]([0-9]{0,9}))?[Ss])?)?\\z",
            RegexOptions.CultureInvariant);
        private static readonly BigInteger NanosPerSecond = 1_000_000_000;
        private static readonly BigInteger NanosPerMinute = 60 * NanosPerSecond;
        private static readonly BigInteger NanosPerHour = 3600 * NanosPerSecond;

        private DayTimeDuration(BigInteger nanoseconds)
        {
            Nanoseconds = nanoseconds;
        }

        /// <summary>The whole duration in nanoseconds.</summary>
        public BigInteger Nanoseconds { get; }

        /// <summary>The duration in milliseconds (fractions of a millisecond kept as decimals).</summary>
        public double Milliseconds => (double)Nanoseconds / 1e6;

        /// <summary>The duration in seconds.</summary>
        public double Seconds => (double)Nanoseconds / 1e9;

        /// <summary>A duration of so many nanoseconds.</summary>
        public static DayTimeDuration OfNanoseconds(BigInteger nanoseconds) => new DayTimeDuration(nanoseconds);

        /// <summary>The duration as a TimeSpan (to 100 ns, truncated towards zero).</summary>
        /// <exception cref="OverflowException">The duration is too long for a TimeSpan.</exception>
        public TimeSpan ToTimeSpan() => TimeSpan.FromTicks((long)(Nanoseconds / 100));

        /// <summary>
        /// A day-time duration (PT5M, P1DT2H); null if it cannot be read that way (year-month durations such as P1M,
        /// invalid values, or values Java's <c>Duration.parse</c> refuses because a number or a step of its arithmetic
        /// leaves the range of a long of seconds).
        /// </summary>
        public static DayTimeDuration? Parse(string text)
        {
            if (text == null) return null;
            var m = Pattern.Match(text);
            if (!m.Success) return null;
            var days = m.Groups[2];
            var hours = m.Groups[4];
            var minutes = m.Groups[5];
            var secs = m.Groups[6];
            if (!(days.Success || hours.Success || minutes.Success || secs.Success)) return null;
            if (m.Groups[3].Success && !(hours.Success || minutes.Success || secs.Success)) return null; // "P1DT": a T must be followed by a part
            // as Java's Duration.parse: no duration where a number or a step of its arithmetic leaves the range of a
            // long of seconds (FORMAT.md in alps.conformance)
            try
            {
                var seconds = Long(Part(days, 86400) + Long(Part(hours, 3600) + Long(Part(minutes, 60) + Part(secs, 1))));
                var fraction = m.Groups[7];
                var nanos = fraction.Success && fraction.Value.Length > 0
                    ? BigInteger.Parse((fraction.Value + "000000000").Substring(0, 9), CultureInfo.InvariantCulture)
                    : BigInteger.Zero;
                if (secs.Success && secs.Value.StartsWith("-", StringComparison.Ordinal)) nanos = -nanos;
                (seconds, nanos) = (Long(seconds + FloorDiv(nanos, NanosPerSecond)), FloorMod(nanos, NanosPerSecond)); // ofSeconds
                if (m.Groups[1].Value == "-")
                {
                    // negated(): exact; the whole seconds, truncated, must fit a long; then ofSeconds
                    var total = -(seconds * NanosPerSecond + nanos);
                    var whole = Long(BigInteger.Divide(total, NanosPerSecond)); // truncates
                    var rest = total - whole * NanosPerSecond;
                    (seconds, nanos) = (Long(whole + FloorDiv(rest, NanosPerSecond)), FloorMod(rest, NanosPerSecond));
                }
                return new DayTimeDuration(seconds * NanosPerSecond + nanos);
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        private static readonly BigInteger LongMin = long.MinValue;
        private static readonly BigInteger LongMax = long.MaxValue;

        /// <summary>The value if it fits a Java long; else an OverflowException (where Java's exact arithmetic throws).</summary>
        private static BigInteger Long(BigInteger value) =>
            value < LongMin || value > LongMax ? throw new OverflowException("beyond a Java long") : value;

        private static BigInteger Part(Group g, int unit) => g.Success ? Long(Long(Big(g)) * unit) : BigInteger.Zero;

        private static BigInteger FloorDiv(BigInteger a, BigInteger b)
        {
            var q = BigInteger.DivRem(a, b, out var r);
            return r.Sign < 0 ? q - 1 : q; // b is positive
        }

        private static BigInteger FloorMod(BigInteger a, BigInteger b) => a - FloorDiv(a, b) * b;

        private static BigInteger Big(Group g)
        {
            if (!g.Success) return BigInteger.Zero;
            var digits = g.Value.TrimStart('+', '-').TrimStart('0');
            if (digits.Length == 0) return BigInteger.Zero;
            // a long has at most 19 digits (reading very many takes quadratic time)
            if (digits.Length > 19) throw new OverflowException("beyond a Java long");
            var n = BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
            return g.Value[0] == '-' ? -n : n;
        }

        /// <summary>The duration as Java's <c>Duration.toString</c> writes it: PT26H30M, PT1.5S, PT0S.</summary>
        public override string ToString()
        {
            var n = Nanoseconds;
            if (n.IsZero) return "PT0S";
            var sign = n.Sign < 0 ? "-" : "";
            var abs = BigInteger.Abs(n);
            var hours = abs / NanosPerHour;
            var minutes = abs / NanosPerMinute % 60;
            var seconds = abs / NanosPerSecond % 60;
            var fraction = abs % NanosPerSecond;
            var text = new StringBuilder("PT");
            if (!hours.IsZero) text.Append(sign).Append(hours.ToString(CultureInfo.InvariantCulture)).Append('H');
            if (!minutes.IsZero) text.Append(sign).Append(minutes.ToString(CultureInfo.InvariantCulture)).Append('M');
            if (!seconds.IsZero || !fraction.IsZero)
            {
                text.Append(sign).Append(seconds.ToString(CultureInfo.InvariantCulture));
                if (!fraction.IsZero) text.Append('.').Append(fraction.ToString(CultureInfo.InvariantCulture).PadLeft(9, '0').TrimEnd('0'));
                text.Append('S');
            }
            return text.ToString();
        }

        /// <summary>Durations are equal when they are equally long.</summary>
        public bool Equals(DayTimeDuration? other) => other is not null && other.Nanoseconds == Nanoseconds;

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as DayTimeDuration);

        /// <inheritdoc />
        public override int GetHashCode() => Nanoseconds.GetHashCode();

        /// <summary>Orders by length.</summary>
        public int CompareTo(DayTimeDuration? other) => other is null ? 1 : Nanoseconds.CompareTo(other.Nanoseconds);
    }

    // ---------------------------------------------------------------- elements

    /// <summary>What every element of a snapshot has: a copy of the element's basic data.</summary>
    public abstract class ElementSnapshot
    {
        private readonly IReadOnlyDictionary<string, string> labels;
        private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> literals;

        private protected ElementSnapshot(PassElement source)
        {
            Iri = source.Iri;
            Id = source.Id;
            Comment = source.Comment;
            TypeIris = new ReadOnlyCollection<string>(source.TypeIris.ToList());
            labels = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(
                source.Labels.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal));
            literals = new ReadOnlyDictionary<string, IReadOnlyList<string>>(source.Literals()
                .ToDictionary(p => p.Key, p => (IReadOnlyList<string>)new ReadOnlyCollection<string>(p.Value.ToList()), StringComparer.Ordinal));
        }

        /// <summary>The element's IRI.</summary>
        public string Iri { get; }

        /// <summary>The model component ID (hasModelComponentID).</summary>
        public string? Id { get; }

        /// <summary>The hasModelComponentComment value.</summary>
        public string? Comment { get; }

        /// <summary>The types stated in the model (not inferred ones), sorted.</summary>
        public IReadOnlyList<string> TypeIris { get; }

        /// <summary>The label to show: the first English one (en or en-*), else the untagged one, else the first (as <see cref="PassElement.Label"/>).</summary>
        public string? Label
        {
            get
            {
                var sorted = labels.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
                foreach (var p in sorted)
                {
                    if (p.Key == "en" || p.Key.StartsWith("en-", StringComparison.Ordinal)) return p.Value;
                }
                if (labels.TryGetValue("", out var untagged)) return untagged;
                return sorted.Count > 0 ? sorted[0].Value : null;
            }
        }

        /// <summary>All labels by language tag ("" for none).</summary>
        public IReadOnlyDictionary<string, string> Labels => labels;

        /// <summary>All literal values stated for the element, by property IRI (values sorted), such as SimpleSim values.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> Literals => literals;

        /// <summary>The first (smallest) literal value of a property, or null.</summary>
        public string? Value(string propertyIri) => literals.TryGetValue(propertyIri, out var v) && v.Count > 0 ? v[0] : null;

        /// <summary>The ID if there is one, else the last part of the IRI: a short name for messages and logs.</summary>
        public string Name
        {
            get
            {
                if (Id != null) return Id;
                var cut = Math.Max(Iri.LastIndexOf('#'), Iri.LastIndexOf('/'));
                return cut >= 0 && cut < Iri.Length - 1 ? Iri.Substring(cut + 1) : Iri;
            }
        }

        /// <summary>The kind and the name, e.g. <c>State A</c>.</summary>
        public override string ToString()
        {
            var type = GetType().Name;
            return $"{(type.EndsWith("Snapshot", StringComparison.Ordinal) ? type.Substring(0, type.Length - 8) : type)} {Name}";
        }

        internal static IReadOnlyList<T> NoneOf<T>() => Array.AsReadOnly(Array.Empty<T>());
    }

    /// <summary>A subject in a snapshot.</summary>
    public sealed class SubjectSnapshot : ElementSnapshot
    {
        internal SubjectSnapshot(Subject source) : base(source)
        {
            Kind = source.Kind;
            IsStartSubject = source.IsStartSubject;
            IsMultiSubject = source.IsMultiSubject;
            IsAbstract = source.IsAbstract;
            MaximumInstances = source.MaximumInstances;
        }

        /// <summary>The subject's kind.</summary>
        public SubjectKind Kind { get; }

        /// <summary>Whether it is a start subject.</summary>
        public bool IsStartSubject { get; }

        /// <summary>Whether it is a MultiSubject.</summary>
        public bool IsMultiSubject { get; }

        /// <summary>Whether it is an ALPS AbstractSubject.</summary>
        public bool IsAbstract { get; }

        /// <summary>The maximum number of instances, if the model states one.</summary>
        public int? MaximumInstances { get; }

        /// <summary>All behaviors of the subject: base, guard, macro and extension behaviors.</summary>
        public IReadOnlyList<SubjectBehaviorSnapshot> Behaviors { get; internal set; } = NoneOf<SubjectBehaviorSnapshot>();

        /// <summary>The behavior the subject starts in.</summary>
        public SubjectBehaviorSnapshot? BaseBehavior { get; internal set; }

        /// <summary>Message exchanges in which this subject is the receiver.</summary>
        public IReadOnlyList<MessageExchangeSnapshot> IncomingMessageExchanges { get; internal set; } = NoneOf<MessageExchangeSnapshot>();

        /// <summary>Message exchanges in which this subject is the sender.</summary>
        public IReadOnlyList<MessageExchangeSnapshot> OutgoingMessageExchanges { get; internal set; } = NoneOf<MessageExchangeSnapshot>();

        /// <summary>For an interface subject: the fully specified subject it stands for, if it is in the same snapshot.</summary>
        public SubjectSnapshot? ReferencedSubject { get; internal set; }

        /// <summary>For a subject extension (ALPS): the subject it extends, if it is in the same snapshot.</summary>
        public SubjectSnapshot? ExtendedSubject { get; internal set; }
    }

    /// <summary>A subject behavior in a snapshot.</summary>
    public sealed class SubjectBehaviorSnapshot : ElementSnapshot
    {
        internal SubjectBehaviorSnapshot(SubjectBehavior source) : base(source)
        {
            Kind = source.Kind;
            Priority = source.Priority;
        }

        /// <summary>The behavior's kind.</summary>
        public BehaviorKind Kind { get; }

        /// <summary>The priority number, if the model states one.</summary>
        public int? Priority { get; }

        /// <summary>The subject the behavior belongs to (the extension, if the subject it extends lists the behavior too).</summary>
        public SubjectSnapshot? Subject { get; internal set; }

        /// <summary>All subjects that list the behavior: an extension and the subject it extends may both do.</summary>
        internal List<SubjectSnapshot> Owners { get; } = new List<SubjectSnapshot>();

        /// <summary>The states of the behavior.</summary>
        public IReadOnlyList<StateSnapshot> States { get; internal set; } = NoneOf<StateSnapshot>();

        /// <summary>The transitions of the behavior.</summary>
        public IReadOnlyList<TransitionSnapshot> Transitions { get; internal set; } = NoneOf<TransitionSnapshot>();

        /// <summary>Where an instance of the behavior starts.</summary>
        public StateSnapshot? InitialState { get; internal set; }

        /// <summary>The end states.</summary>
        public IReadOnlyList<StateSnapshot> EndStates { get; internal set; } = NoneOf<StateSnapshot>();

        /// <summary>The state with the given ID, or null.</summary>
        public StateSnapshot? State(string id) => States.FirstOrDefault(s => s.Id == id);
    }

    /// <summary>A state in a snapshot.</summary>
    public sealed class StateSnapshot : ElementSnapshot
    {
        internal StateSnapshot(State source) : base(source)
        {
            Kind = source.Kind;
            IsInitialState = source.IsInitialState;
            IsEndState = source.IsEndState;
            FunctionSpecificationIri = source.FunctionSpecification?.Iri;
        }

        /// <summary>The state's kind.</summary>
        public StateKind Kind { get; }

        /// <summary>Whether it is the initial state of its behavior.</summary>
        public bool IsInitialState { get; }

        /// <summary>Whether it is an end state.</summary>
        public bool IsEndState { get; }

        /// <summary>The IRI of the state's function specification (what a do state does), if any.</summary>
        public string? FunctionSpecificationIri { get; }

        /// <summary>The behavior the state belongs to.</summary>
        public SubjectBehaviorSnapshot? Behavior { get; internal set; }

        /// <summary>Transitions leaving this state: the choices an instance in this state has.</summary>
        public IReadOnlyList<TransitionSnapshot> OutgoingTransitions { get; internal set; } = NoneOf<TransitionSnapshot>();

        /// <summary>Transitions entering this state.</summary>
        public IReadOnlyList<TransitionSnapshot> IncomingTransitions { get; internal set; } = NoneOf<TransitionSnapshot>();

        /// <summary>For a macro state: the macro behavior it runs, if it is in the same snapshot.</summary>
        public SubjectBehaviorSnapshot? MacroBehavior { get; internal set; }

        /// <summary>States inside this one (the paths of a choice segment, the states of a path or group state).</summary>
        public IReadOnlyList<StateSnapshot> InnerStates { get; internal set; } = NoneOf<StateSnapshot>();

        /// <summary>For a choice segment path: the state its inner flow starts in.</summary>
        public StateSnapshot? InitialInnerState { get; internal set; }

        /// <summary>The state this one is inside (a choice segment path, choice segment or group state), if any.</summary>
        public StateSnapshot? ContainingState { get; internal set; }

        /// <summary>Whether it is a send state.</summary>
        public bool IsSend => Kind == StateKind.Send;

        /// <summary>Whether it is a receive state.</summary>
        public bool IsReceive => Kind == StateKind.Receive;

        /// <summary>Whether it is a do state.</summary>
        public bool IsDo => Kind == StateKind.Do;
    }

    /// <summary>A transition in a snapshot, with what its condition says.</summary>
    public sealed class TransitionSnapshot : ElementSnapshot
    {
        internal TransitionSnapshot(Transition source) : base(source)
        {
            Kind = source.Kind;
            AlpsType = source.AlpsType;
            Priority = source.Priority;
            Timeout = source.Timeout;
            TimeoutDuration = Timeout == null ? null : DayTimeDuration.Parse(Timeout);
        }

        /// <summary>The transition's kind.</summary>
        public TransitionKind Kind { get; }

        /// <summary>The ALPS transition type.</summary>
        public AlpsTransitionType AlpsType { get; }

        /// <summary>The priority number, if the model states one.</summary>
        public int? Priority { get; }

        /// <summary>For a time transition: the timeout as written in the model (an ISO 8601 duration or a date).</summary>
        public string? Timeout { get; }

        /// <summary>
        /// The timeout as a duration, if it is a day-time duration (PT5M, P1DT2H); null for year-month durations (P1M)
        /// and values that are no duration.
        /// </summary>
        public DayTimeDuration? TimeoutDuration { get; }

        /// <summary>The behavior the transition belongs to.</summary>
        public SubjectBehaviorSnapshot? Behavior { get; internal set; }

        /// <summary>The source state.</summary>
        public StateSnapshot? Source { get; internal set; }

        /// <summary>The target state.</summary>
        public StateSnapshot? Target { get; internal set; }

        /// <summary>For a send or receive transition: the message sent or received.</summary>
        public MessageSpecificationSnapshot? MessageType { get; internal set; }

        /// <summary>For a send transition the receiver, for a receive transition the sender.</summary>
        public SubjectSnapshot? Partner { get; internal set; }

        /// <summary>The message exchange the condition refers to, if it states one.</summary>
        public MessageExchangeSnapshot? MessageExchange { get; internal set; }

        /// <summary>Whether it is a send transition.</summary>
        public bool IsSend => Kind == TransitionKind.Send;

        /// <summary>Whether it is a receive transition.</summary>
        public bool IsReceive => Kind == TransitionKind.Receive;
    }

    /// <summary>A message specification (a message type) in a snapshot.</summary>
    public sealed class MessageSpecificationSnapshot : ElementSnapshot
    {
        internal MessageSpecificationSnapshot(MessageSpecification source) : base(source)
        {
            PayloadIris = new ReadOnlyCollection<string>(source.Payloads.Select(p => p.Iri).ToList());
        }

        /// <summary>The IRIs of the message's payload descriptions.</summary>
        public IReadOnlyList<string> PayloadIris { get; }
    }

    /// <summary>A message exchange in a snapshot.</summary>
    public sealed class MessageExchangeSnapshot : ElementSnapshot
    {
        internal MessageExchangeSnapshot(MessageExchange source) : base(source)
        {
        }

        /// <summary>The sending subject.</summary>
        public SubjectSnapshot? Sender { get; internal set; }

        /// <summary>The receiving subject.</summary>
        public SubjectSnapshot? Receiver { get; internal set; }

        /// <summary>The message type.</summary>
        public MessageSpecificationSnapshot? MessageType { get; internal set; }
    }

    // ---------------------------------------------------------------- the snapshot

    /// <summary>
    /// An immutable copy of one process model. Create one with <see cref="ProcessModel.Snapshot"/>.
    /// </summary>
    /// <remarks>
    /// It copies subjects, behaviors, states, transitions (with what their conditions say), message specifications and
    /// message exchanges, each with its ID, labels, comment, stated types and literal values. It does not change when
    /// the document changes afterwards: take a new snapshot then. Lists are sorted by IRI, so the same model always
    /// gives the same order. Layers are flattened: the snapshot holds the elements of all layers of the model. Links to
    /// elements outside the model are left empty (null). A snapshot can be read from several threads at once.
    /// </remarks>
    public sealed class ProcessSnapshot
    {
        private readonly IReadOnlyDictionary<string, ElementSnapshot> byIri;

        internal ProcessSnapshot(ProcessModel model)
        {
            var b = new SnapshotBuilder(model);
            Iri = model.Iri;
            Id = model.Id;
            Subjects = SnapshotBuilder.Sorted(b.Subjects);
            StartSubjects = SnapshotBuilder.All(model.StartSubjects, b.Subjects);
            MessageSpecifications = SnapshotBuilder.Sorted(b.Messages);
            MessageExchanges = SnapshotBuilder.Sorted(b.Exchanges);
            byIri = new ReadOnlyDictionary<string, ElementSnapshot>(b.ByIri);
        }

        /// <summary>The model's IRI.</summary>
        public string Iri { get; }

        /// <summary>The model's ID.</summary>
        public string? Id { get; }

        /// <summary>All subjects of the model.</summary>
        public IReadOnlyList<SubjectSnapshot> Subjects { get; }

        /// <summary>The subjects an instance of the process starts with.</summary>
        public IReadOnlyList<SubjectSnapshot> StartSubjects { get; }

        /// <summary>All message specifications of the model.</summary>
        public IReadOnlyList<MessageSpecificationSnapshot> MessageSpecifications { get; }

        /// <summary>All message exchanges of the model.</summary>
        public IReadOnlyList<MessageExchangeSnapshot> MessageExchanges { get; }

        /// <summary>How many elements the snapshot holds.</summary>
        public int Size => byIri.Count;

        /// <summary>Any element of the snapshot by IRI, or null.</summary>
        public ElementSnapshot? Element(string iri) => byIri.TryGetValue(iri, out var e) ? e : null;

        /// <summary>An element of one kind by IRI, e.g. <c>Element&lt;StateSnapshot&gt;(iri)</c>; null if there is none of that kind.</summary>
        public T? Element<T>(string iri) where T : ElementSnapshot => Element(iri) as T;

        /// <summary>The subject with the given ID, or null.</summary>
        public SubjectSnapshot? Subject(string id) => Subjects.FirstOrDefault(s => s.Id == id);

        /// <summary>The message specification with the given ID, or null.</summary>
        public MessageSpecificationSnapshot? MessageSpecification(string id) => MessageSpecifications.FirstOrDefault(m => m.Id == id);

        /// <summary>
        /// The receive transitions that can take the message a send transition sends: in the behaviors of its
        /// receiver, receiving the same message from the sending subject (or from any sender, if they name none).
        /// </summary>
        public IReadOnlyList<TransitionSnapshot> MatchingReceives(TransitionSnapshot send) => Counterparts(send, t => t.IsReceive);

        /// <summary>The send transitions whose message a receive transition can take (see <see cref="MatchingReceives"/>).</summary>
        public IReadOnlyList<TransitionSnapshot> MatchingSends(TransitionSnapshot receive) => Counterparts(receive, t => t.IsSend);

        private static IReadOnlyList<TransitionSnapshot> Counterparts(TransitionSnapshot t, Func<TransitionSnapshot, bool> kind)
        {
            var own = t.Behavior?.Owners;
            if (t.Partner == null || t.MessageType == null || own == null || own.Count == 0) return new List<TransitionSnapshot>();
            return t.Partner.Behaviors.SelectMany(b => b.Transitions.Where(other => kind(other)
                && ReferenceEquals(other.MessageType, t.MessageType) && (other.Partner == null || own.Any(s => Same(other.Partner, s))))).ToList();
        }

        private static bool Same(SubjectSnapshot a, SubjectSnapshot b) =>
            ReferenceEquals(a, b) || ReferenceEquals(a.ReferencedSubject, b) || ReferenceEquals(b.ReferencedSubject, a);

        /// <summary><c>ProcessSnapshot id (n subjects, m elements)</c>.</summary>
        public override string ToString() => $"ProcessSnapshot {Id ?? Iri} ({Subjects.Count} subjects, {Size} elements)";
    }

    /// <summary>Copies a model in two passes: first every element, then the links between them.</summary>
    internal sealed class SnapshotBuilder
    {
        public readonly Dictionary<string, ElementSnapshot> ByIri = new Dictionary<string, ElementSnapshot>(StringComparer.Ordinal);
        public readonly Dictionary<string, SubjectSnapshot> Subjects;
        public readonly Dictionary<string, SubjectBehaviorSnapshot> Behaviors;
        public readonly Dictionary<string, StateSnapshot> States;
        public readonly Dictionary<string, TransitionSnapshot> Transitions;
        public readonly Dictionary<string, MessageSpecificationSnapshot> Messages;
        public readonly Dictionary<string, MessageExchangeSnapshot> Exchanges;

        public SnapshotBuilder(ProcessModel model)
        {
            var subjectViews = model.Elements<Subject>();
            var behaviorViews = model.Elements<SubjectBehavior>();
            var stateViews = model.Elements<State>();
            var transitionViews = model.Elements<Transition>();
            var messageViews = model.Elements<MessageSpecification>();
            var exchangeViews = model.Elements<MessageExchange>();
            Subjects = Copy(subjectViews, v => new SubjectSnapshot(v));
            Behaviors = Copy(behaviorViews, v => new SubjectBehaviorSnapshot(v));
            States = Copy(stateViews, v => new StateSnapshot(v));
            Transitions = Copy(transitionViews, v => new TransitionSnapshot(v));
            Messages = Copy(messageViews, v => new MessageSpecificationSnapshot(v));
            Exchanges = Copy(exchangeViews, v => new MessageExchangeSnapshot(v));

            foreach (var s in subjectViews)
            {
                if (!Subjects.TryGetValue(s.Iri, out var snap)) continue;
                snap.Behaviors = All(s.Behaviors, Behaviors);
                foreach (var b in snap.Behaviors) b.Owners.Add(snap);
                snap.BaseBehavior = One(s.BaseBehavior, Behaviors);
                snap.IncomingMessageExchanges = All(s.IncomingMessageExchanges, Exchanges);
                snap.OutgoingMessageExchanges = All(s.OutgoingMessageExchanges, Exchanges);
                snap.ReferencedSubject = One(s.ReferencedSubject, Subjects);
                snap.ExtendedSubject = One(s.ExtendedSubject, Subjects);
            }
            foreach (var b in behaviorViews)
            {
                if (!Behaviors.TryGetValue(b.Iri, out var snap)) continue;
                snap.Subject = One(b.Subject, Subjects);
                snap.States = All(b.States, States);
                snap.Transitions = All(b.Transitions, Transitions);
                snap.InitialState = One(b.InitialState, States);
                snap.EndStates = All(b.EndStates, States);
            }
            foreach (var st in stateViews)
            {
                if (!States.TryGetValue(st.Iri, out var snap)) continue;
                snap.Behavior = One(st.Behavior, Behaviors);
                snap.OutgoingTransitions = All(st.OutgoingTransitions, Transitions);
                snap.IncomingTransitions = All(st.IncomingTransitions, Transitions);
                snap.MacroBehavior = One(st.MacroBehavior, Behaviors);
                snap.InnerStates = All(st.InnerStates, States);
                snap.InitialInnerState = One(st.InitialInnerState, States);
                snap.ContainingState = One(st.Containers.FirstOrDefault(c => c is State), States);
            }
            foreach (var t in transitionViews)
            {
                if (!Transitions.TryGetValue(t.Iri, out var snap)) continue;
                snap.Behavior = One(t.Behavior, Behaviors);
                snap.Source = One(t.Source, States);
                snap.Target = One(t.Target, States);
                snap.MessageType = One(t.MessageType, Messages);
                snap.Partner = One(t.Partner, Subjects);
                snap.MessageExchange = One(t.Condition?.MessageExchange, Exchanges);
            }
            foreach (var x in exchangeViews)
            {
                if (!Exchanges.TryGetValue(x.Iri, out var snap)) continue;
                snap.Sender = One(x.Sender, Subjects);
                snap.Receiver = One(x.Receiver, Subjects);
                snap.MessageType = One(x.MessageType, Messages);
            }
        }

        public static IReadOnlyList<T> Sorted<T>(Dictionary<string, T> snaps) where T : ElementSnapshot =>
            snaps.Values.OrderBy(s => s.Iri, StringComparer.Ordinal).ToList().AsReadOnly();

        public static IReadOnlyList<T> All<T>(IEnumerable<PassElement> views, Dictionary<string, T> snaps) where T : ElementSnapshot
        {
            var found = new Dictionary<string, T>(StringComparer.Ordinal);
            foreach (var v in views)
            {
                if (snaps.TryGetValue(v.Iri, out var s)) found[s.Iri] = s;
            }
            return Sorted(found);
        }

        private static T? One<T>(PassElement? view, Dictionary<string, T> snaps) where T : ElementSnapshot =>
            view != null && snaps.TryGetValue(view.Iri, out var s) ? s : null;

        private Dictionary<string, S> Copy<V, S>(IEnumerable<V> views, Func<V, S> factory) where V : PassElement where S : ElementSnapshot
        {
            var result = new Dictionary<string, S>(StringComparer.Ordinal);
            foreach (var v in views)
            {
                if (ByIri.ContainsKey(v.Iri)) continue; // an element with two kinds keeps the first
                var snap = factory(v);
                result[v.Iri] = snap;
                ByIri[v.Iri] = snap;
            }
            return result;
        }
    }
}
