using System;
using System.Collections.Generic;
using System.Linq;
using Alps.Api.Internal;
using SP = Alps.Api.StandardPass;

namespace Alps.Api
{
    // ---------------------------------------------------------------- containers

    /// <summary>A process model or a layer: holds subjects, message specifications and message exchanges.</summary>
    public class InteractionContainer : PassElement
    {
        internal InteractionContainer(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>The elements the container lists directly (contains).</summary>
        public IReadOnlyList<PassElement> Contents => ObjectsOf<PassElement>(SP.contains);

        /// <summary>The subjects the container lists directly.</summary>
        public virtual IReadOnlyList<Subject> Subjects => ObjectsOf<Subject>(SP.contains);

        /// <summary>The message specifications (message types) the container lists directly.</summary>
        public virtual IReadOnlyList<MessageSpecification> MessageSpecifications => ObjectsOf<MessageSpecification>(SP.contains);

        /// <summary>The message exchanges the container lists directly.</summary>
        public virtual IReadOnlyList<MessageExchange> MessageExchanges => ObjectsOf<MessageExchange>(SP.contains);

        /// <summary>Adds a new subject, by default a fully specified one.</summary>
        public Subject CreateSubject(string id, SubjectKind kind = SubjectKind.FullySpecified) =>
            (Subject)CreatePart(id, KindClasses.ClassOf(KindClasses.Subject, kind));

        /// <summary>Adds a new message specification (a message type).</summary>
        public MessageSpecification CreateMessageSpecification(string id) =>
            (MessageSpecification)CreatePart(id, SP.MessageSpecification);

        /// <summary>Adds a new message exchange: sender may send message to receiver.</summary>
        public MessageExchange CreateMessageExchange(string id, Subject sender, Subject receiver, MessageSpecification message)
        {
            var exchange = (MessageExchange)CreatePart(id, SP.MessageExchange);
            exchange.Sender = sender;
            exchange.Receiver = receiver;
            exchange.MessageType = message;
            return exchange;
        }

        internal PassElement CreatePart(string id, string typeIri)
        {
            var part = Document.CreateElement(id, typeIri);
            Link(SP.contains, part);
            // PASS tools list an element created in a layer in its process model, too
            foreach (var model in SubjectsWith<ProcessModel>(SP.contains)) model.Link(SP.contains, part);
            return Document.View(part.Iri);
        }
    }

    /// <summary>A PASS process model (PASSProcessModel).</summary>
    public sealed class ProcessModel : InteractionContainer
    {
        internal ProcessModel(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>All elements in this model, directly or through layers and behaviors, sorted by IRI.</summary>
        public IReadOnlyList<PassElement> Elements() => Elements<PassElement>();

        /// <summary>All elements of a kind in this model, directly or through layers and behaviors, sorted by IRI.</summary>
        public IReadOnlyList<T> Elements<T>() where T : PassElement
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { Iri };
            var todo = new Stack<PassElement>();
            todo.Push(this);
            var result = new List<T>();
            while (todo.Count > 0)
            {
                foreach (var part in todo.Pop().Parts())
                {
                    if (!seen.Add(part.Iri)) continue;
                    todo.Push(part);
                    if (part is T t) result.Add(t);
                }
            }
            result.Sort((a, b) => string.CompareOrdinal(a.Iri, b.Iri));
            return result;
        }

        /// <summary>The model's layers.</summary>
        public IReadOnlyList<ModelLayer> Layers => ObjectsOf<ModelLayer>(SP.contains);

        /// <summary>All subjects of the model, directly or through layers.</summary>
        public override IReadOnlyList<Subject> Subjects => Elements<Subject>();

        /// <summary>All message specifications of the model, directly or through layers.</summary>
        public override IReadOnlyList<MessageSpecification> MessageSpecifications => Elements<MessageSpecification>();

        /// <summary>All message exchanges of the model, directly or through layers.</summary>
        public override IReadOnlyList<MessageExchange> MessageExchanges => Elements<MessageExchange>();

        /// <summary>The start subjects: named by hasStartSubject or typed StartSubject.</summary>
        public IReadOnlyList<Subject> StartSubjects => Union(ObjectsOf<Subject>(SP.hasStartSubject), Subjects.Where(s => s.IsStartSubject));

        /// <summary>
        /// Adds a new layer to this model. It gets the next priority number in the model (the highest + 1, or 1 for the
        /// first), as the PASS tools write it.
        /// </summary>
        public ModelLayer CreateLayer(string id, LayerKind kind = LayerKind.Standard)
        {
            // The PASS tools number the layers of a model 1, 2, ... in the order they are created.
            var priority = Layers.Select(l => l.Priority ?? 0).DefaultIfEmpty(0).Max() + 1;
            var layer = Document.CreateElement(id, KindClasses.ClassOf(KindClasses.Layer, kind));
            Link(SP.contains, layer);
            var view = (ModelLayer)Document.View(layer.Iri);
            view.Priority = priority;
            return view;
        }

        /// <summary>An immutable plain copy of this model for fast runtime use (see <see cref="ProcessSnapshot"/>).</summary>
        public ProcessSnapshot Snapshot() => new ProcessSnapshot(this);

        /// <summary>Everything inside the model goes with it, even elements another container shares.</summary>
        internal override IReadOnlyList<PassElement> Dependents() => Elements();
    }

    /// <summary>An ALPS model layer.</summary>
    public sealed class ModelLayer : InteractionContainer
    {
        internal ModelLayer(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>The layer's kind.</summary>
        public LayerKind Kind => KindOf(KindClasses.Layer, LayerKind.Standard);

        /// <summary>The process model the layer belongs to.</summary>
        public ProcessModel? ProcessModel => Enclosing<ProcessModel>();

        /// <summary>
        /// The priority number (hasPriorityNumber); setting writes an xsd:positiveInteger, replacing the previous one,
        /// null removes it. A new layer gets the next number in its process model (1 for the first), as the PASS tools
        /// write it.
        /// </summary>
        public int? Priority
        {
            get => IntegerOf(SP.hasPriorityNumber);
            set => SetInteger(SP.hasPriorityNumber, value, "positiveInteger");
        }

        /// <summary>The layers this one extends (alps:extends).</summary>
        public IReadOnlyList<ModelLayer> ExtendedLayers => ObjectsOf<ModelLayer>(Alps.extends);

        /// <summary>The layers this one guards (alps:guardsLayer).</summary>
        public IReadOnlyList<ModelLayer> GuardedLayers => ObjectsOf<ModelLayer>(Alps.guardsLayer);
    }

    // ---------------------------------------------------------------- subjects and behaviors

    /// <summary>A subject.</summary>
    public sealed class Subject : PassElement
    {
        internal Subject(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>The subject's kind.</summary>
        public SubjectKind Kind => KindOf(KindClasses.Subject, SubjectKind.Other);

        /// <summary>Whether it is a FullySpecifiedSubject.</summary>
        public bool IsFullySpecified => Is(SP.FullySpecifiedSubject);

        /// <summary>
        /// Whether it is a start subject (typed StartSubject or named by its model's hasStartSubject). Setting it writes
        /// both; clearing removes both.
        /// </summary>
        public bool IsStartSubject
        {
            get => Is(SP.StartSubject) || SubjectsWith<ProcessModel>(SP.hasStartSubject).Count > 0;
            set
            {
                if (value)
                {
                    AddType(SP.StartSubject);
                    Enclosing<ProcessModel>()?.Link(SP.hasStartSubject, this);
                }
                else
                {
                    RemoveType(SP.StartSubject);
                    RemoveIncoming(SP.hasStartSubject);
                }
            }
        }

        /// <summary>Whether it is a MultiSubject.</summary>
        public bool IsMultiSubject => Is(SP.MultiSubject);

        /// <summary>Whether it is an ALPS AbstractSubject.</summary>
        public bool IsAbstract => Is(Alps.AbstractSubject);

        /// <summary>Whether it is an ALPS FinalizedSubject.</summary>
        public bool IsFinalized => Is(Alps.FinalizedSubject);

        /// <summary>hasMaximumSubjectInstanceRestriction; setting writes an xsd:nonNegativeInteger, null removes it.</summary>
        public int? MaximumInstances
        {
            get => IntegerOf(SP.hasMaximumSubjectInstanceRestriction);
            set => SetInteger(SP.hasMaximumSubjectInstanceRestriction, value, "nonNegativeInteger");
        }

        /// <summary>All behaviors of the subject.</summary>
        public IReadOnlyList<SubjectBehavior> Behaviors => Union(ObjectsOf<SubjectBehavior>(SP.containsBaseBehavior),
            ObjectsOf<SubjectBehavior>(SP.containsBehavior), SubjectsWith<SubjectBehavior>(SP.belongsTo));

        /// <summary>The base behavior (containsBaseBehavior).</summary>
        public SubjectBehavior? BaseBehavior => ObjectOf<SubjectBehavior>(SP.containsBaseBehavior);

        /// <summary>Adds the subject's base behavior, with priority 1. Throws if it already has one.</summary>
        public SubjectBehavior CreateBaseBehavior(string id) => CreateBehavior(id, BehaviorKind.Base);

        /// <summary>Adds a behavior of the given kind, with priority 1 (Base is the same as <see cref="CreateBaseBehavior"/>).</summary>
        public SubjectBehavior CreateBehavior(string id, BehaviorKind kind)
        {
            if (kind == BehaviorKind.Base && BaseBehavior != null) throw new InvalidOperationException($"{this} already has a base behavior");
            var containers = Containers.Where(c => c is InteractionContainer).ToList();
            var behavior = Document.CreateElement(id, KindClasses.ClassOf(KindClasses.Behavior, kind));
            Link(SP.containsBehavior, behavior);
            if (kind == BehaviorKind.Base) Link(SP.containsBaseBehavior, behavior);
            // PASS tools also list behaviors in the layers and models that hold the subject
            foreach (var container in containers) container.Link(SP.contains, behavior);
            var view = (SubjectBehavior)Document.View(behavior.Iri);
            view.Priority = 1;   // as the PASS tools write it
            return view;
        }

        /// <summary>The message exchanges the subject receives.</summary>
        public IReadOnlyList<MessageExchange> IncomingMessageExchanges =>
            Union(ObjectsOf<MessageExchange>(SP.hasIncomingMessageExchange), SubjectsWith<MessageExchange>(SP.hasReceiver));

        /// <summary>The message exchanges the subject sends.</summary>
        public IReadOnlyList<MessageExchange> OutgoingMessageExchanges =>
            Union(ObjectsOf<MessageExchange>(SP.hasOutgoingMessageExchange), SubjectsWith<MessageExchange>(SP.hasSender));

        /// <summary>The subject this one extends (alps:extends); setting replaces it, null removes it.</summary>
        public Subject? ExtendedSubject
        {
            get => ObjectOf<Subject>(Alps.extends);
            set => SetLink(Alps.extends, value);
        }

        /// <summary>The subjects this one implements (alps:implements).</summary>
        public IReadOnlyList<Subject> ImplementedSubjects => ObjectsOf<Subject>(Alps.implements);

        /// <summary>The subject this interface subject references (references); setting replaces it, null removes it.</summary>
        public Subject? ReferencedSubject
        {
            get => ObjectOf<Subject>(SP.references);
            set => SetLink(SP.references, value);
        }

        /// <summary>The member subjects of a subject group.</summary>
        public IReadOnlyList<Subject> Members => ObjectsOf<Subject>(SP.contains);

        internal override IReadOnlyList<PassElement> Dependents() => Union<PassElement>(IncomingMessageExchanges, OutgoingMessageExchanges);
    }

    /// <summary>A subject behavior.</summary>
    public sealed class SubjectBehavior : PassElement
    {
        internal SubjectBehavior(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>The behavior's kind; a behavior its subject names with containsBaseBehavior is Base.</summary>
        public BehaviorKind Kind
        {
            get
            {
                var kind = KindOf(KindClasses.Behavior, BehaviorKind.Other);
                if (kind == BehaviorKind.Other && SubjectsWith<Subject>(SP.containsBaseBehavior).Count > 0) return BehaviorKind.Base;
                return kind;
            }
        }

        /// <summary>
        /// The subject the behavior belongs to. Tools also list the behavior of an extension in the subject it extends,
        /// for tools that only know standard PASS: it belongs to the extension then.
        /// </summary>
        public Subject? Subject
        {
            get
            {
                var owners = Owners();
                if (owners.Count < 2) return owners.FirstOrDefault();
                var extended = owners.Where(s => s.ExtendedSubject != null && !s.Equals(s.ExtendedSubject)).Select(s => s.ExtendedSubject!).ToList();
                var outermost = owners.Where(s => !extended.Contains(s)).ToList();
                if (outermost.Count == 0) outermost = owners.ToList(); // subjects extending each other
                return outermost.FirstOrDefault(IsExtension) ?? outermost[0];
            }
        }

        /// <summary>All subjects that list this behavior: an extension and the subject it extends may both do.</summary>
        internal IReadOnlyList<Subject> Owners() => Union(ObjectsOf<Subject>(SP.belongsTo), SubjectsWith<Subject>(SP.containsBehavior),
            SubjectsWith<Subject>(SP.containsBaseBehavior));

        private static bool IsExtension(Subject s)
        {
            var kind = s.Kind;
            return kind == SubjectKind.Extension || kind == SubjectKind.GuardExtension || kind == SubjectKind.MacroExtension
                || s.ExtendedSubject != null;
        }

        /// <summary>
        /// The priority number (hasPriorityNumber); setting writes an xsd:positiveInteger, replacing the previous one,
        /// null removes it. New behaviors get 1, as the PASS tools write it.
        /// </summary>
        public int? Priority
        {
            get => IntegerOf(SP.hasPriorityNumber);
            set => SetInteger(SP.hasPriorityNumber, value, "positiveInteger");
        }

        /// <summary>The states of the behavior.</summary>
        public IReadOnlyList<State> States => Union(ObjectsOf<State>(SP.contains), SubjectsWith<State>(SP.belongsTo));

        /// <summary>The transitions of the behavior.</summary>
        public IReadOnlyList<Transition> Transitions => Union(ObjectsOf<Transition>(SP.contains), SubjectsWith<Transition>(SP.belongsTo));

        /// <summary>The initial state (hasInitialState, else a state typed InitialStateOfBehavior).</summary>
        public State? InitialState => ObjectOf<State>(SP.hasInitialState) ?? States.FirstOrDefault(s => s.IsInitialState);

        /// <summary>The end states.</summary>
        public IReadOnlyList<State> EndStates => Union(ObjectsOf<State>(SP.hasEndState), States.Where(s => s.IsEndState));

        /// <summary>The states a guard behavior guards.</summary>
        public IReadOnlyList<State> GuardedStates => ObjectsOf<State>(SP.guardsState);

        /// <summary>The behaviors a guard behavior guards.</summary>
        public IReadOnlyList<SubjectBehavior> GuardedBehaviors => ObjectsOf<SubjectBehavior>(SP.guardsBehavior);

        /// <summary>Adds a state. The first state of a behavior becomes its initial state.</summary>
        public State CreateState(string id, StateKind kind)
        {
            if (kind == StateKind.Other) throw new ArgumentException("Choose a specific state kind; Other has no ontology class to create", nameof(kind));
            var first = InitialState == null;
            var state = Document.CreateElement(id, KindClasses.ClassOf(KindClasses.State, kind));
            Link(SP.contains, state);
            var view = (State)Document.View(state.Iri);
            if (first) view.IsInitialState = true;
            return view;
        }

        /// <summary>
        /// Adds a transition. Without a kind, it follows from the source state: send states get send transitions,
        /// receive states receive transitions, all others do transitions. Time creates a day-time timer transition.
        /// </summary>
        public Transition CreateTransition(string id, State source, State target, TransitionKind? kind = null)
        {
            Own(source);
            Own(target);
            var k = kind ?? (source.Kind == StateKind.Send ? TransitionKind.Send
                : source.Kind == StateKind.Receive ? TransitionKind.Receive : TransitionKind.Do);
            var type = k == TransitionKind.Time ? SP.DayTimeTimerTransition : KindClasses.ClassOf(KindClasses.Transition, k);
            var transition = Document.CreateElement(id, type);
            Link(SP.contains, transition);
            var view = (Transition)Document.View(transition.Iri);
            view.Source = source;
            view.Target = target;
            return view;
        }
    }

    // ---------------------------------------------------------------- states, transitions, conditions

    /// <summary>A state of a behavior.</summary>
    public sealed class State : PassElement
    {
        internal State(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>The state's kind.</summary>
        public StateKind Kind => KindOf(KindClasses.State, StateKind.Other);

        /// <summary>The behavior the state belongs to.</summary>
        public SubjectBehavior? Behavior => Enclosing<SubjectBehavior>();

        /// <summary>
        /// Whether it is the initial state of its behavior. Setting it makes this state the initial state (replacing the
        /// previous one); clearing removes that role.
        /// </summary>
        public bool IsInitialState
        {
            get => Is(SP.InitialStateOfBehavior) || SubjectsWith<SubjectBehavior>(SP.hasInitialState).Count > 0;
            set
            {
                if (value)
                {
                    var behavior = Behavior ?? throw new InvalidOperationException($"{this} belongs to no behavior");
                    foreach (var s in behavior.States)
                    {
                        if (!s.Equals(this) && s.IsInitialState) s.IsInitialState = false;
                    }
                    behavior.RemoveAll(SP.hasInitialState);
                    AddType(SP.InitialStateOfBehavior);
                    behavior.Link(SP.hasInitialState, this);
                    RemoveAll(SP.isInitialStateOf);
                    Link(SP.isInitialStateOf, behavior);
                }
                else
                {
                    RemoveType(SP.InitialStateOfBehavior);
                    RemoveIncoming(SP.hasInitialState);
                    RemoveAll(SP.isInitialStateOf);
                }
            }
        }

        /// <summary>Whether it is an end state; setting writes the EndState type and the behavior's hasEndState link.</summary>
        public bool IsEndState
        {
            get => Is(SP.EndState) || SubjectsWith<SubjectBehavior>(SP.hasEndState).Count > 0;
            set
            {
                if (value)
                {
                    var behavior = Behavior ?? throw new InvalidOperationException($"{this} belongs to no behavior");
                    AddType(SP.EndState);
                    behavior.Link(SP.hasEndState, this);
                }
                else
                {
                    RemoveType(SP.EndState);
                    RemoveIncoming(SP.hasEndState);
                    RemoveAll(SP.isEndStateOf);
                }
            }
        }

        /// <summary>Whether it is an ALPS AbstractState.</summary>
        public bool IsAbstract => Is(Alps.AbstractState);

        /// <summary>Whether it is an ALPS FinalizedState.</summary>
        public bool IsFinalized => Is(Alps.FinalizedState);

        /// <summary>The transitions leaving the state.</summary>
        public IReadOnlyList<Transition> OutgoingTransitions =>
            Union(ObjectsOf<Transition>(SP.hasOutgoingTransition), SubjectsWith<Transition>(SP.hasSourceState));

        /// <summary>The transitions entering the state.</summary>
        public IReadOnlyList<Transition> IncomingTransitions =>
            Union(ObjectsOf<Transition>(SP.hasIncomingTransition), SubjectsWith<Transition>(SP.hasTargetState));

        /// <summary>The function specification (hasFunctionSpecification).</summary>
        public PassElement? FunctionSpecification => ObjectOf<PassElement>(SP.hasFunctionSpecification);

        /// <summary>The macro behavior a macro state references.</summary>
        public SubjectBehavior? MacroBehavior => ObjectOf<SubjectBehavior>(SP.referencesMacroBehavior);

        /// <summary>The state a state reference references.</summary>
        public State? ReferencedState => ObjectOf<State>(SP.references);

        /// <summary>The states inside a choice segment (path) or group state.</summary>
        public IReadOnlyList<State> InnerStates => Union(ObjectsOf<State>(SP.contains), SubjectsWith<State>(SP.belongsTo));

        /// <summary>The initial inner state of a choice segment path or group state.</summary>
        public State? InitialInnerState => ObjectOf<State>(SP.hasInitialState);

        internal override IReadOnlyList<PassElement> Dependents()
        {
            var result = new List<PassElement>(Union<PassElement>(OutgoingTransitions, IncomingTransitions));
            // an Action groups a state with its outgoing transitions; without the state it is meaningless
            result.AddRange(Containers.Where(c => c.Is(SP.Action)));
            return result;
        }
    }

    /// <summary>A transition condition.</summary>
    public sealed class TransitionCondition : PassElement
    {
        private static readonly string[] TimeValues =
        {
            SP.hasDayTimeDurationTimeOutTime, SP.hasYearMonthDurationTimeOutTime, SP.hasBusinessDayDurationTimeOutTime,
            SP.hasDurationTimeOutTime, SP.hasCalendarBasedFrequencyOrDate, SP.hasTimeBasedReoccuranceFrequencyOrDate,
            SP.hasReoccuranceFrequenyOrDate, SP.hasTimeValue,
        };

        internal TransitionCondition(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>The condition's kind.</summary>
        public ConditionKind Kind => KindOf(KindClasses.Condition, ConditionKind.Other);

        /// <summary>The transition that has this condition.</summary>
        public Transition? Transition => SubjectsWith<Transition>(SP.hasTransitionCondition).FirstOrDefault();

        /// <summary>The message sent or received.</summary>
        public MessageSpecification? MessageType => Union(ObjectsOf<MessageSpecification>(SP.requiresSendingOfMessage),
            ObjectsOf<MessageSpecification>(SP.requiresReceptionOfMessage)).FirstOrDefault();

        /// <summary>The subject the message is sent to or received from.</summary>
        public Subject? Partner => Union(ObjectsOf<Subject>(SP.requiresMessageSentTo), ObjectsOf<Subject>(SP.requiresMessageSentFrom)).FirstOrDefault();

        /// <summary>The message exchange the condition requires.</summary>
        public MessageExchange? MessageExchange => ObjectOf<MessageExchange>(SP.requiresPerformedMessageExchange);

        /// <summary>The timeout as written (the first time value property that has a value).</summary>
        public string? Timeout
        {
            get
            {
                foreach (var prop in TimeValues)
                {
                    var value = StringOf(prop);
                    if (value != null) return value;
                }
                return null;
            }
        }

        /// <summary>The lower bound of a multi send or receive.</summary>
        public int? MultiLowerBound => IntegerOf(SP.hasMultiSendLowerBound) ?? IntegerOf(SP.hasMultiReceiveLowerBound);

        /// <summary>The upper bound of a multi send or receive.</summary>
        public int? MultiUpperBound => IntegerOf(SP.hasMultiSendUpperBound) ?? IntegerOf(SP.hasMultiReceiveUpperBound);
    }

    /// <summary>A transition between two states.</summary>
    public sealed class Transition : PassElement
    {
        internal Transition(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>The transition's kind.</summary>
        public TransitionKind Kind => KindOf(KindClasses.Transition, TransitionKind.Other);

        /// <summary>The ALPS transition type.</summary>
        public AlpsTransitionType AlpsType => KindOf(KindClasses.AlpsType, AlpsTransitionType.None);

        /// <summary>The behavior the transition belongs to.</summary>
        public SubjectBehavior? Behavior => Enclosing<SubjectBehavior>();

        /// <summary>
        /// The priority number (hasPriorityNumber); setting writes an xsd:positiveInteger, replacing the previous one,
        /// null removes it.
        /// </summary>
        public int? Priority
        {
            get => IntegerOf(SP.hasPriorityNumber);
            set => SetInteger(SP.hasPriorityNumber, value, "positiveInteger");
        }

        /// <summary>The source state; setting removes both directions of the old link and writes hasSourceState.</summary>
        public State? Source
        {
            get => Union(ObjectsOf<State>(SP.hasSourceState), SubjectsWith<State>(SP.hasOutgoingTransition)).FirstOrDefault();
            set
            {
                // remove both directions of the old link, then write the direction PASS tools write
                if (value != null) Own(value);
                RemoveAll(SP.hasSourceState);
                RemoveIncoming(SP.hasOutgoingTransition);
                if (value != null) Link(SP.hasSourceState, value);
            }
        }

        /// <summary>The target state; setting removes both directions of the old link and writes hasTargetState.</summary>
        public State? Target
        {
            get => Union(ObjectsOf<State>(SP.hasTargetState), SubjectsWith<State>(SP.hasIncomingTransition)).FirstOrDefault();
            set
            {
                if (value != null) Own(value);
                RemoveAll(SP.hasTargetState);
                RemoveIncoming(SP.hasIncomingTransition);
                if (value != null) Link(SP.hasTargetState, value);
            }
        }

        /// <summary>The transition condition.</summary>
        public TransitionCondition? Condition => ObjectOf<TransitionCondition>(SP.hasTransitionCondition);

        /// <summary>The message the condition names.</summary>
        public MessageSpecification? MessageType => Condition?.MessageType;

        /// <summary>The partner subject the condition names.</summary>
        public Subject? Partner => Condition?.Partner;

        /// <summary>The timeout the condition names, as written.</summary>
        public string? Timeout => Condition?.Timeout;

        /// <summary>
        /// Sets what a send or receive transition sends or receives, and to or from whom. Writes the transition
        /// condition the PASS tools write, and links it to the matching message exchange (created if there is none).
        /// Throws for other kinds of transition.
        /// </summary>
        public void SetMessage(Subject? partner, MessageSpecification? message)
        {
            var kind = Kind;
            if (kind != TransitionKind.Send && kind != TransitionKind.Receive)
            {
                throw new InvalidOperationException($"{this} is a {kind.ToConstantName()} transition; only send and receive transitions carry messages");
            }
            // check both before changing anything, so a rejected call leaves the model as it was
            if (partner != null) Own(partner);
            if (message != null) Own(message);
            var send = kind == TransitionKind.Send;
            var condition = ConditionOfType(send ? SP.SendTransitionCondition : SP.ReceiveTransitionCondition);
            condition.SetLink(send ? SP.requiresSendingOfMessage : SP.requiresReceptionOfMessage, message);
            condition.SetLink(send ? SP.requiresMessageSentTo : SP.requiresMessageSentFrom, partner);
            var behavior = Behavior;
            var own = behavior?.Subject;
            MessageExchange? exchange = null;
            if (behavior != null && own != null && partner != null && message != null)
            {
                // a message exchange of another subject listing the behavior (the extended one) serves as well
                exchange = new[] { own }.Concat(behavior.Owners())
                    .Select(s => send ? FindExchange(s, partner, message) : FindExchange(partner, s, message)).FirstOrDefault(e => e != null)
                    ?? (send ? CreateExchange(own, partner, message) : CreateExchange(partner, own, message));
            }
            condition.SetLink(SP.requiresPerformedMessageExchange, exchange);
        }

        /// <summary>Sets the timeout of a time transition, as an ISO 8601 day-time duration (e.g. "PT2H30M").</summary>
        public void SetTimeout(string duration)
        {
            if (Kind != TransitionKind.Time)
            {
                throw new InvalidOperationException($"{this} is a {Kind.ToConstantName()} transition; only time transitions have timeouts");
            }
            var condition = ConditionOfType(SP.DayTimeTimerTransitionCondition);
            condition.SetValue(SP.hasDayTimeDurationTimeOutTime, duration, "http://www.w3.org/2001/XMLSchema#dayTimeDuration");
        }

        private PassElement ConditionOfType(string typeIri)
        {
            var existing = Condition;
            if (existing != null) return existing;
            var baseId = Internal.Text.LocalName(Id ?? Iri) + "_condition";
            var condition = Document.CreateElement(Document.FreshId(baseId), typeIri);
            Link(SP.hasTransitionCondition, condition);
            Behavior?.Link(SP.contains, condition);
            return Document.View(condition.Iri);
        }

        private static MessageExchange? FindExchange(Subject sender, Subject receiver, MessageSpecification message) =>
            sender.OutgoingMessageExchanges.FirstOrDefault(e => receiver.Equals(e.Receiver) && message.Equals(e.MessageType));

        private MessageExchange CreateExchange(Subject sender, Subject receiver, MessageSpecification message)
        {
            // create it where the sending subject lives, preferring its layer over the whole model (a stable sort)
            var home = sender.Containers.Select((c, i) => (c, i)).OrderBy(x => x.c is ModelLayer ? 0 : 1).ThenBy(x => x.i)
                .Select(x => x.c).OfType<InteractionContainer>().FirstOrDefault()
                ?? throw new InvalidOperationException($"{sender} is in no process model or layer");
            var id = Document.FreshId($"{Internal.Text.LocalName(message.Id ?? message.Iri)}_from_{Internal.Text.LocalName(sender.Id ?? sender.Iri)}"
                + $"_to_{Internal.Text.LocalName(receiver.Id ?? receiver.Iri)}");
            return home.CreateMessageExchange(id, sender, receiver, message);
        }

        /// <summary>Only take the condition along if no other transition uses it.</summary>
        internal override IReadOnlyList<PassElement> Dependents()
        {
            var condition = Condition;
            if (condition != null && condition.SubjectsWith<Transition>(SP.hasTransitionCondition).Count == 1) return new PassElement[] { condition };
            return Array.Empty<PassElement>();
        }
    }

    // ---------------------------------------------------------------- messages

    /// <summary>A message specification (a message type).</summary>
    public sealed class MessageSpecification : PassElement
    {
        internal MessageSpecification(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>The payload descriptions (containsPayloadDescription).</summary>
        public IReadOnlyList<PassElement> Payloads => ObjectsOf<PassElement>(SP.containsPayloadDescription);

        /// <summary>The message exchanges of this message type.</summary>
        public IReadOnlyList<MessageExchange> Exchanges => SubjectsWith<MessageExchange>(SP.hasMessageType);

        internal override IReadOnlyList<PassElement> Dependents() => Union<PassElement>(Exchanges, Payloads);
    }

    /// <summary>A message exchange: a sender may send a message to a receiver.</summary>
    public sealed class MessageExchange : PassElement
    {
        internal MessageExchange(PassDocument document, string iri) : base(document, iri)
        {
        }

        /// <summary>The sending subject; setting replaces it in both directions, null removes it.</summary>
        public Subject? Sender
        {
            get => Union(ObjectsOf<Subject>(SP.hasSender), SubjectsWith<Subject>(SP.hasOutgoingMessageExchange)).FirstOrDefault();
            set
            {
                if (value != null) Own(value);
                RemoveAll(SP.hasSender);
                RemoveIncoming(SP.hasOutgoingMessageExchange);
                if (value != null) Link(SP.hasSender, value);
            }
        }

        /// <summary>The receiving subject; setting replaces it in both directions, null removes it.</summary>
        public Subject? Receiver
        {
            get => Union(ObjectsOf<Subject>(SP.hasReceiver), SubjectsWith<Subject>(SP.hasIncomingMessageExchange)).FirstOrDefault();
            set
            {
                if (value != null) Own(value);
                RemoveAll(SP.hasReceiver);
                RemoveIncoming(SP.hasIncomingMessageExchange);
                if (value != null) Link(SP.hasReceiver, value);
            }
        }

        /// <summary>The message type; setting replaces it, null removes it.</summary>
        public MessageSpecification? MessageType
        {
            get => ObjectOf<MessageSpecification>(SP.hasMessageType);
            set => SetLink(SP.hasMessageType, value);
        }
    }
}
