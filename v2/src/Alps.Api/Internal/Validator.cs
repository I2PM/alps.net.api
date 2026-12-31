using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Alps.Api.Generated;

namespace Alps.Api.Internal
{
    /// <summary>
    /// Validation of a document (port of alps.java.api's Validator, via alps.typescript.api; see <see cref="Check"/>).
    /// Works on the graph with inferences, so links count in whichever direction they are stated. Never changes the
    /// document.
    /// </summary>
    /// <remarks>
    /// The STRUCTURE checks evaluate the bundled SHACL shapes. They use only a small part of SHACL (target classes,
    /// simple paths, sh:minCount, sh:maxCount, sh:class, and qualified value shapes holding a sh:class), which is
    /// evaluated here directly, following the SHACL specification, so validation needs no SHACL engine.
    /// </remarks>
    internal sealed class Validator
    {
        private const string Sh = "http://www.w3.org/ns/shacl#";
        private static readonly RdfTerm Type = RdfTerm.Iri(Hierarchy.RdfType);
        private static readonly string[] PassNamespaces = { StandardPass.NS, Alps.NS };

        /// <summary>The broad kinds of element a link's range is judged by (within one, any type is accepted).</summary>
        private static readonly string[] Kinds =
        {
            "PASSProcessModel", "ModelLayer", "Subject", "SubjectBehavior", "State", "Transition",
            "TransitionCondition", "MessageSpecification", "MessageExchange", "PayloadDescription", "FunctionSpecification",
            "DataMappingFunction", "DataTypeDefinition", "InputPoolConstraint", "CommunicationChannel", "CommunicationRestriction",
            "SubjectExecutionMapping", "PassiveObjectLifecycle", "POLState", "POLTransition", "POLStateConstraint",
            "AdditionalAttribute", "Simple2DVisualizationPathPoint",
        };

        /// <summary>Kinds whose elements a model cannot do without; dangling links to them are warnings.</summary>
        private static readonly HashSet<string> CoreKinds = new HashSet<string>(new[]
        {
            "State", "Transition", "Subject", "SubjectBehavior", "MessageSpecification", "MessageExchange", "TransitionCondition",
        }.Select(k => StandardPass.NS + k), StringComparer.Ordinal);

        private static readonly HashSet<TransitionKind> SendStateTransitions = new HashSet<TransitionKind>
            { TransitionKind.Send, TransitionKind.SendingFailed, TransitionKind.Time, TransitionKind.UserCancel };

        private static readonly HashSet<TransitionKind> ReceiveStateTransitions = new HashSet<TransitionKind>
            { TransitionKind.Receive, TransitionKind.Time, TransitionKind.UserCancel };

        private static readonly HashSet<string> DefinedClasses = new HashSet<string>(Schema.Classes, StringComparer.Ordinal);
        private static readonly HashSet<string> ObjectProperties = new HashSet<string>(Schema.ObjectProperties, StringComparer.Ordinal);
        private static readonly HashSet<string> Described = new HashSet<string>(Schema.Described, StringComparer.Ordinal);
        private static readonly Dictionary<string, List<string>> Ranges = BuildRanges();
        private static readonly List<string[]> Disjoint = Schema.DisjointWith
            .OrderBy(p => p[0] + " " + p[1], StringComparer.Ordinal).ToList();

        private static readonly Lazy<List<Shape>> ShapeList = new Lazy<List<Shape>>(LoadShapes);

        private readonly List<ValidationIssue> issues = new List<ValidationIssue>();
        private readonly PassDocument doc;
        private readonly ValidationOptions options;
        private readonly PassGraph graph;
        private readonly PassGraph raw;

        private Validator(PassDocument doc, ValidationOptions options)
        {
            this.doc = doc;
            this.options = options;
            graph = doc.Graph;
            raw = doc.RawGraph;
        }

        public static ValidationReport Validate(PassDocument doc, ValidationOptions options)
        {
            var v = new Validator(doc, options);
            if (options.Enabled)
            {
                if (options.Runs(Check.Structure))
                {
                    v.Structure();
                    v.UnknownClasses();
                    v.IgnoredNumbers();
                }
                if (options.Runs(Check.Contradictions)) v.Contradictions();
                if (options.Runs(Check.LinkTypes)) v.LinkTypes();
                if (options.Runs(Check.Behavior)) v.Behavior();
                if (options.Runs(Check.Interaction)) v.Interaction();
            }
            var seen = new HashSet<ValidationIssue>();
            var unique = v.issues.Where(seen.Add).ToList();
            // findings that tie in severity, rule and element are ordered by message (ordinal: UTF-16 code units, as
            // Java's String.compareTo); the sort is stable for the rest
            var sorted = unique.Select((issue, index) => (issue, index))
                .OrderByDescending(x => x.issue.Severity)
                .ThenBy(x => x.issue.Rule, StringComparer.Ordinal)
                .ThenBy(x => x.issue.ElementIri, StringComparer.Ordinal)
                .ThenBy(x => x.issue.Message, StringComparer.Ordinal)
                .ThenBy(x => x.index)
                .Select(x => x.issue).ToList();
            return new ValidationReport(sorted.AsReadOnly());
        }

        private void Report(Check check, string rule, Severity severity, PassElement element, string message) =>
            Report(check, rule, severity, element.Iri, $"{Describe(element)}: {message}");

        private void Report(Check check, string rule, Severity severity, string iri, string message)
        {
            if (!options.Runs(check) || options.IsDisabled(rule) || severity < options.MinimumSeverity) return;
            issues.Add(new ValidationIssue(severity, rule, check, iri, message));
        }

        private string DescribeIri(string iri)
        {
            var element = doc.Element(iri);
            return element != null ? Describe(element) : $"<{iri}>";
        }

        private bool HasType(RdfTerm node, string type) => !node.IsLiteral && graph.Contains(node, Type, RdfTerm.Iri(type));

        // ---------------------------------------------------------------- STRUCTURE

        private void Structure()
        {
            foreach (var shape in ShapeList.Value)
            {
                foreach (var focus in graph.Subjects(Type, RdfTerm.Iri(shape.TargetClass)).OrderBy(f => f.Value, StringComparer.Ordinal))
                {
                    // only elements of this document, not individuals of the ontologies
                    if (!focus.IsIri) continue;
                    // (in any position, as Jena's containsResource: subject, predicate or object)
                    if (raw.CountMatches(focus, null, null) == 0 && raw.CountMatches(null, focus, null) == 0
                        && raw.CountMatches(null, null, focus) == 0) continue;
                    var values = Unique(graph.Objects(focus, RdfTerm.Iri(shape.Path)));
                    void Result(RdfTerm? value)
                    {
                        var message = $"{DescribeIri(focus.Value)}: {shape.Message}";
                        if (value != null) message += $" (found {(value.IsIri ? DescribeIri(value.Value) : value.Value)})";
                        Report(Check.Structure, shape.Rule, shape.Severity, focus.Value, message);
                    }
                    if (shape.MinCount != null && values.Count < shape.MinCount) Result(null);
                    if (shape.MaxCount != null && values.Count > shape.MaxCount) Result(null);
                    if (shape.Class != null)
                    {
                        foreach (var value in values)
                        {
                            if (!HasType(value, shape.Class)) Result(value);
                        }
                    }
                    if (shape.QualifiedClass != null)
                    {
                        var conforming = values.Count(value => HasType(value, shape.QualifiedClass));
                        if (shape.QualifiedMin != null && conforming < shape.QualifiedMin) Result(null);
                        if (shape.QualifiedMax != null && conforming > shape.QualifiedMax) Result(null);
                    }
                }
            }
        }

        /// <summary>Types in the Standard PASS or ALPS namespace that the ontologies do not define (a typo, another version).</summary>
        private void UnknownClasses()
        {
            foreach (var q in raw.Find(null, Type, null))
            {
                if (!q.Subject.IsIri || !InPassNamespace(q.Object) || DefinedClasses.Contains(q.Object.Value)) continue;
                Report(Check.Structure, "unknown-class", Severity.Warning, q.Subject.Value, $"{DescribeIri(q.Subject.Value)}:"
                    + $" is typed {Text.JenaLocalName(q.Object.Value)}, which Standard PASS 1.1.0 and ALPS 0.9.1 do not define (in the"
                    + $" namespace <{Text.JenaNamespace(q.Object.Value)}>)");
            }
        }

        /// <summary>
        /// Values that should be a number but are read as none, so that nobody loses a priority without noticing. The
        /// Visio stencils write <c>*</c> for "unlimited", which is fine as a maximum or an upper bound.
        /// </summary>
        private void IgnoredNumbers()
        {
            foreach (var e in doc.Elements())
            {
                switch (e)
                {
                    case ModelLayer _:
                    case SubjectBehavior _:
                    case Transition _:
                        CheckNumber(e, StandardPass.hasPriorityNumber, false);
                        break;
                    case Subject _:
                        CheckNumber(e, StandardPass.hasMaximumSubjectInstanceRestriction, true);
                        break;
                    case TransitionCondition _:
                        CheckNumber(e, StandardPass.hasMultiSendLowerBound, false);
                        CheckNumber(e, StandardPass.hasMultiSendUpperBound, true);
                        CheckNumber(e, StandardPass.hasMultiReceiveLowerBound, false);
                        CheckNumber(e, StandardPass.hasMultiReceiveUpperBound, true);
                        break;
                }
            }
        }

        private void CheckNumber(PassElement e, string property, bool unlimitedAllowed)
        {
            if (e.IntegerOf(property) != null || (unlimitedAllowed && e.IsUnlimited(property))) return;
            var text = e.StringOf(property);
            var value = $"\"{text}\"";
            if (text == null) // no literal: a link, or nothing at all
            {
                var links = graph.Objects(e.Node, RdfTerm.Iri(property)).ToList();
                if (links.Count == 0) return;
                var iri = links.Where(o => o.IsIri).Select(o => o.Value).OrderBy(v => v, StringComparer.Ordinal).FirstOrDefault();
                value = iri == null ? "a blank node" : $"<{iri}>";
            }
            Report(Check.Structure, "ignored-number", Severity.Warning, e, $"{Text.JenaLocalName(property)} is ignored: {value}"
                + " is not a whole number in the digits 0-9 that fits into 32 bits");
        }

        // ---------------------------------------------------------------- CONTRADICTIONS

        private void Contradictions()
        {
            foreach (var e in doc.Elements())
            {
                foreach (var pair in Disjoint)
                {
                    if (HasType(e.Node, pair[0]) && HasType(e.Node, pair[1]))
                    {
                        Report(Check.Contradictions, "disjoint-types", Severity.Error, e,
                            $"is both {Text.JenaLocalName(pair[0])} and {Text.JenaLocalName(pair[1])}, which the ontology declares disjoint");
                    }
                }
            }
        }

        // ---------------------------------------------------------------- LINK_TYPES

        private void LinkTypes()
        {
            foreach (var q in raw.Triples)
            {
                var target = q.Object;
                var p = q.Predicate.Value;
                if (!target.IsIri || p == Hierarchy.RdfType || !PassNamespaces.Contains(Text.JenaNamespace(p))) continue;
                if (!ObjectProperties.Contains(p)) continue;
                var subject = q.Subject.IsIri ? doc.Element(q.Subject.Value) : null;
                if (subject == null) continue;
                var ranges = Ranges.TryGetValue(p, out var r) ? r : new List<string>();
                if (raw.CountMatches(target, null, null) == 0)
                {
                    // ontology individuals (such as send types) are described in the ontology, not the model
                    if (Described.Contains(target.Value)) continue;
                    // a dangling link to a core element is a broken model; to anything else (Visio's function
                    // definitions, for example) it is usually a reference that was never filled in
                    var core = ranges.Any(range => CoreKinds.Contains(KindOf(range)));
                    Report(Check.LinkTypes, "link-target-missing", core ? Severity.Warning : Severity.Info, subject,
                        $"{Text.JenaLocalName(p)} points to <{target.Value}>, which is not described in this document");
                    continue;
                }
                var types = graph.Objects(target, Type);
                var hasPassType = types.Any(InPassNamespace);
                if (hasPassType && !types.Any(t => InPassNamespace(t) && DefinedClasses.Contains(t.Value))) continue; // see unknown-class
                if (!hasPassType)
                {
                    Report(Check.LinkTypes, "link-target-unknown-type", Severity.Info, subject,
                        $"{Text.JenaLocalName(p)} points to <{target.Value}>, which has no Standard PASS or ALPS type");
                    continue;
                }
                foreach (var range in ranges)
                {
                    var expected = KindOf(range);
                    if (!HasType(target, expected))
                    {
                        Report(Check.LinkTypes, "link-target-kind", Severity.Warning, subject,
                            $"{Text.JenaLocalName(p)} should point to a {Text.JenaLocalName(expected)}, but points to {DescribeIri(target.Value)}");
                    }
                }
            }
        }

        /// <summary>The broad kind a range belongs to (see <see cref="Kinds"/>), or the range itself.</summary>
        private string KindOf(string range)
        {
            var hierarchy = doc.Hierarchy;
            foreach (var name in Kinds)
            {
                foreach (var ns in PassNamespaces)
                {
                    var kind = ns + name;
                    if (DefinedClasses.Contains(kind) && hierarchy.IsSubClassOf(range, kind)) return kind;
                }
            }
            return range;
        }

        // ---------------------------------------------------------------- BEHAVIOR

        private void Behavior()
        {
            foreach (var s in doc.Elements<State>())
            {
                if (s.Behavior == null) Report(Check.Behavior, "state-without-behavior", Severity.Error, s, "belongs to no subject behavior");
            }
            foreach (var t in doc.Elements<Transition>())
            {
                if (t.Behavior == null)
                {
                    Report(Check.Behavior, "transition-without-behavior", Severity.Error, t, "belongs to no subject behavior");
                }
                var start = t.Source?.Behavior;
                var end = t.Target?.Behavior;
                if (start != null && end != null && !start.Equals(end))
                {
                    Report(Check.Behavior, "transition-crosses-behaviors", Severity.Error, t, "connects states of two different behaviors");
                }
            }
            foreach (var b in doc.Elements<SubjectBehavior>()) CheckStates(b);
            foreach (var s in doc.Elements<Subject>())
            {
                var behaviors = s.Behaviors;
                if (s.Kind == SubjectKind.FullySpecified && behaviors.Count == 0)
                {
                    Report(Check.Behavior, "subject-without-behavior", Severity.Warning, s, "is fully specified but has no behavior");
                }
                var baseCount = behaviors.Count(b => b.Kind == BehaviorKind.Base);
                if (baseCount > 1)
                {
                    Report(Check.Behavior, "subject-base-behaviors", Severity.Error, s, $"has {baseCount} base behaviors; a subject has at most one");
                }
            }
        }

        private void CheckStates(SubjectBehavior b)
        {
            var states = b.States.Where(s => !s.Containers.Any(c => c is State)).ToList();
            if (states.Count > 0 && b.EndStates.Count == 0 && b.Kind != BehaviorKind.Guard)
            {
                Report(Check.Behavior, "behavior-without-end-state", Severity.Info, b, "has no end state");
            }
            var initial = b.InitialState;
            if (initial == null && states.Count > 0)
            {
                Report(Check.Behavior, "behavior-without-initial-state", Severity.Error, b, "has states but no initial state");
            }
            if (initial != null)
            {
                var reached = Reachable(initial);
                foreach (var s in states)
                {
                    if (!reached.Contains(s.Iri))
                    {
                        Report(Check.Behavior, "state-unreachable", Severity.Warning, s, "cannot be reached from the initial state of its behavior");
                    }
                }
            }
            foreach (var s in states)
            {
                var outgoing = s.OutgoingTransitions;
                var kind = s.Kind;
                if (outgoing.Count == 0 && !s.IsEndState && kind != StateKind.ReturnToOrigin)
                {
                    Report(Check.Behavior, "state-dead-end", Severity.Warning, s, "has no outgoing transition and is not an end state");
                }
                foreach (var t in outgoing)
                {
                    var k = t.Kind;
                    if (kind == StateKind.Send && !SendStateTransitions.Contains(k))
                    {
                        Report(Check.Behavior, "send-state-transition", Severity.Warning, t, $"leaves a send state but is a {k.ToConstantName()} transition");
                    }
                    if (kind == StateKind.Receive && !ReceiveStateTransitions.Contains(k))
                    {
                        Report(Check.Behavior, "receive-state-transition", Severity.Warning, t, $"leaves a receive state but is a {k.ToConstantName()} transition");
                    }
                }
            }
        }

        // ---------------------------------------------------------------- INTERACTION

        private void Interaction()
        {
            foreach (var m in doc.Elements<ProcessModel>())
            {
                // info only: the PASS tools do not export start subjects so far
                if (m.StartSubjects.Count == 0 && m.Elements<Subject>().Count > 0)
                {
                    Report(Check.Interaction, "model-without-start-subject", Severity.Info, m, "has no start subject");
                }
            }
            var transitions = doc.Elements<Transition>();
            var sends = transitions.Where(t => t.Kind == TransitionKind.Send).ToList();
            var receives = transitions.Where(t => t.Kind == TransitionKind.Receive).ToList();
            var sent = sends.SelectMany(Communication.AllOf).ToList();
            var received = receives.SelectMany(Communication.AllOf).ToList();

            foreach (var t in sends)
            {
                var c = Communication.Of(t);
                if (c != null && c.Partner.Behaviors.Count > 0 && !Matches(t, received))
                {
                    Report(Check.Interaction, "send-without-receive", Severity.Warning, t, $"sends {Describe(c.Message)} to"
                        + $" {Describe(c.Partner)}, whose behaviors never receive it from {Describe(c.Subject)}");
                }
            }
            foreach (var t in receives)
            {
                var c = Communication.Of(t);
                if (c != null && c.Partner.Behaviors.Count > 0 && !Matches(t, sent))
                {
                    Report(Check.Interaction, "receive-without-send", Severity.Warning, t, $"receives {Describe(c.Message)} from"
                        + $" {Describe(c.Partner)}, whose behaviors never send it to {Describe(c.Subject)}");
                }
            }
            foreach (var x in doc.Elements<MessageExchange>())
            {
                var sender = x.Sender;
                var receiver = x.Receiver;
                var message = x.MessageType;
                if (sender == null || receiver == null || message == null) continue;
                var used = sent.Any(c => c.Subject.Equals(sender) && c.Partner.Equals(receiver) && c.Message.Equals(message))
                    || received.Any(c => c.Subject.Equals(receiver) && c.Partner.Equals(sender) && c.Message.Equals(message));
                if (!used && (sender.Behaviors.Count > 0 || receiver.Behaviors.Count > 0))
                {
                    Report(Check.Interaction, "exchange-unused", Severity.Info, x, "no send or receive transition exchanges this message");
                }
            }
            foreach (var condition in doc.Elements<TransitionCondition>()) CheckConditionExchange(condition);
        }

        private void CheckConditionExchange(TransitionCondition condition)
        {
            var x = condition.MessageExchange;
            if (x == null) return;
            var problems = new List<string>();
            var message = condition.MessageType;
            var xMessage = x.MessageType;
            if (message != null && xMessage != null && !message.Equals(xMessage))
            {
                problems.Add($"its message is {Describe(message)}, the exchange's {Describe(xMessage)}");
            }
            var kind = condition.Kind;
            var partnerInExchange = kind == ConditionKind.Send ? x.Receiver : kind == ConditionKind.Receive ? x.Sender : null;
            var partner = condition.Partner;
            if (partner != null && partnerInExchange != null && !Same(partner, partnerInExchange))
            {
                problems.Add($"its partner is {Describe(partner)}, the exchange's {Describe(partnerInExchange)}");
            }
            if (problems.Count > 0)
            {
                Report(Check.Interaction, "condition-exchange-mismatch", Severity.Error, condition,
                    $"disagrees with its message exchange {Describe(x)}: {string.Join("; ", problems)}");
            }
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>What a message calls an element: its view and its ID (else the end of its IRI).</summary>
        internal static string Describe(PassElement e)
        {
            var kind = e switch
            {
                ProcessModel => "ProcessModel",
                ModelLayer => "ModelLayer",
                Subject => "Subject",
                SubjectBehavior => "SubjectBehavior",
                State => "State",
                Transition => "Transition",
                TransitionCondition => "TransitionCondition",
                MessageExchange => "MessageExchange",
                MessageSpecification => "MessageSpecification",
                _ => "Element",
            };
            return $"{kind} '{e.Id ?? LocalName(e.Iri)}'";
        }

        /// <summary>GraphDocument.localName of alps.java.api (not Jena's split: see <see cref="Text.JenaLocalName"/>).</summary>
        internal static string LocalName(string iri) => Text.LocalName(iri);

        /// <summary>Whether a type is in the Standard PASS or ALPS namespace, as Jena splits its IRI.</summary>
        private static bool InPassNamespace(RdfTerm term) => term.IsIri && PassNamespaces.Contains(Text.JenaNamespace(term.Value));

        private static HashSet<string> Reachable(State start)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Stack<State>();
            todo.Push(start);
            while (todo.Count > 0)
            {
                var s = todo.Pop();
                if (!seen.Add(s.Iri)) continue;
                foreach (var t in s.OutgoingTransitions)
                {
                    var target = t.Target;
                    if (target != null) todo.Push(target);
                }
                foreach (var inner in s.InnerStates) todo.Push(inner); // entering a state enters the states nested in it
            }
            return seen;
        }

        /// <summary>Whether the partner of a transition has a transition for the same message with one of the transition's subjects.</summary>
        private static bool Matches(Transition t, List<Communication> communications) =>
            Communication.AllOf(t).Any(c => Matches(c.Partner, c.Subject, c.Message, communications));

        private static bool Matches(Subject subject, Subject partner, MessageSpecification message, List<Communication> communications) =>
            communications.Any(c => c.Message.Equals(message) && Same(c.Subject, subject) && Same(c.Partner, partner));

        /// <summary>The same subject, or one an interface subject stands for.</summary>
        private static bool Same(Subject a, Subject b) =>
            a.Equals(b) || (a.ReferencedSubject?.Equals(b) ?? false) || (b.ReferencedSubject?.Equals(a) ?? false);

        /// <summary>The distinct values, a literal counted once per lexical form and datatype (whatever its language).</summary>
        private static List<RdfTerm> Unique(IEnumerable<RdfTerm> terms)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<RdfTerm>();
            foreach (var t in terms.OrderBy(t => t.Value, StringComparer.Ordinal))
            {
                if (seen.Add($"{t.Kind} {t.Value} {(t.IsLiteral ? t.Datatype : "")}")) result.Add(t);
            }
            return result;
        }

        private static Dictionary<string, List<string>> BuildRanges()
        {
            var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var pair in Schema.Range)
            {
                if (!result.TryGetValue(pair[0], out var list)) result[pair[0]] = list = new List<string>();
                list.Add(pair[1]);
            }
            foreach (var list in result.Values) list.Sort(StringComparer.Ordinal);
            return result;
        }

        // ---------------------------------------------------------------- the SHACL shapes

        private sealed class Shape
        {
            public string Rule = "";
            public string TargetClass = "";
            public string Path = "";
            public int? MinCount;
            public int? MaxCount;
            public string? Class;
            public string? QualifiedClass;
            public int? QualifiedMin;
            public int? QualifiedMax;
            public Severity Severity;
            public string Message = "";
        }

        private static List<Shape> LoadShapes()
        {
            var graph = new PassGraph(RdfParsers.Parse(Shapes.Turtle, RdfFormat.Turtle, "urn:alps:shapes"));
            RdfTerm? Value(RdfTerm s, string p) =>
                graph.Objects(s, RdfTerm.Iri(Sh + p)).OrderBy(o => o.Value, StringComparer.Ordinal).FirstOrDefault();
            int? Number(RdfTerm s, string p)
            {
                var v = Value(s, p);
                return v == null ? (int?)null : int.Parse(v.Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }
            var result = new List<Shape>();
            foreach (var s in graph.Subjects(Type, RdfTerm.Iri(Sh + "PropertyShape")).OrderBy(s => s.Value, StringComparer.Ordinal))
            {
                var qualified = Value(s, "qualifiedValueShape");
                var severity = Value(s, "severity")?.Value ?? Sh + "Violation";
                result.Add(new Shape
                {
                    Rule = s.IsIri ? LocalName(s.Value) : "shape",
                    TargetClass = Value(s, "targetClass")!.Value,
                    Path = Value(s, "path")!.Value,
                    MinCount = Number(s, "minCount"),
                    MaxCount = Number(s, "maxCount"),
                    Class = Value(s, "class")?.Value,
                    QualifiedClass = qualified == null ? null : Value(qualified, "class")?.Value,
                    QualifiedMin = Number(s, "qualifiedMinCount"),
                    QualifiedMax = Number(s, "qualifiedMaxCount"),
                    Severity = severity.EndsWith("#Info", StringComparison.Ordinal) ? Severity.Info
                        : severity.EndsWith("#Warning", StringComparison.Ordinal) ? Severity.Warning : Severity.Error,
                    Message = Value(s, "message")?.Value ?? "",
                });
            }
            return result;
        }

        private sealed class Communication
        {
            private Communication(Subject subject, Subject partner, MessageSpecification message)
            {
                Subject = subject;
                Partner = partner;
                Message = message;
            }

            public Subject Subject { get; }

            public Subject Partner { get; }

            public MessageSpecification Message { get; }

            public static Communication? Of(Transition t)
            {
                var subject = t.Behavior?.Subject;
                var partner = t.Partner;
                var message = t.MessageType;
                return subject != null && partner != null && message != null ? new Communication(subject, partner, message) : null;
            }

            /// <summary>The same for every subject that lists the behavior: an extension and the subject it extends may both do.</summary>
            public static IEnumerable<Communication> AllOf(Transition t)
            {
                var behavior = t.Behavior;
                var partner = t.Partner;
                var message = t.MessageType;
                if (behavior == null || partner == null || message == null) return Enumerable.Empty<Communication>();
                return behavior.Owners().Select(s => new Communication(s, partner, message));
            }
        }
    }
}
