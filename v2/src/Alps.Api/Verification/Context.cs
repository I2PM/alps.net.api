using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Alps.Api.Verification
{
    /// <summary>The two models, the links between them and the findings so far. X is the specification, Y the implementing model.</summary>
    internal sealed class Context
    {
        private static readonly HashSet<string> KnownTypes = ReadKnownTypes();

        private readonly Dictionary<string, PassElement> xElements = new Dictionary<string, PassElement>();
        private readonly List<Finding> findings = new List<Finding>();
        private readonly HashSet<(string, Severity, string, string, string)> reported = new HashSet<(string, Severity, string, string, string)>();
        /// <summary>What <see cref="ImplementedProvided"/> has found.</summary>
        private readonly Dictionary<string, LinkedHashSet<string>> provided = new Dictionary<string, LinkedHashSet<string>>();

        public Context(ProcessModel x, ProcessModel y, Mode mode, IReadOnlyList<ProcessModel> others)
        {
            Others = others;
            X = x;
            Y = y;
            Mode = mode;
            xElements[x.Iri] = x;
            foreach (var e in x.Elements()) xElements[e.Iri] = e;
            Messages = new Messages(this);
        }

        public ProcessModel X { get; }

        public ProcessModel Y { get; }

        public Mode Mode { get; }

        /// <summary>Further specifications that are checked too, each on its own (C1).</summary>
        public IReadOnlyList<ProcessModel> Others { get; }

        public Messages Messages { get; }

        /// <summary>Pairs of behaviors already compared, so that a macro called twice is compared once.</summary>
        public HashSet<string> Compared { get; } = new HashSet<string>();

        // ---------------------------------------------------------------- findings

        public void Add(string rule, Severity severity, PassElement? inX, PassElement? inY, string message, IEnumerable<string>? path = null)
        {
            // Comparing a macro for several callers shows the same problem again.
            if (!reported.Add((rule, severity, inX?.Iri ?? "", inY?.Iri ?? "", message))) return;
            findings.Add(new Finding(rule, severity, inX == null ? null : Finding.Element.Of(inX), inY == null ? null : Finding.Element.Of(inY),
                message, path ?? Enumerable.Empty<string>()));
        }

        public void Error(string rule, PassElement? inX, PassElement? inY, string message) => Add(rule, Severity.Error, inX, inY, message);

        public void Add(Extensions.Remark r, bool spec)
        {
            switch (r.Kind)
            {
                case Extensions.RemarkKind.Error:
                    Add(r.Rule, spec ? Severity.SpecificationError : Severity.Error, spec ? r.Element : null, spec ? null : r.Element, r.Message);
                    break;
                case Extensions.RemarkKind.NotChecked:
                    NotSupported(spec, r.Element, r.Message);
                    break;
                default:
                    Add(r.Rule, Severity.Note, spec ? r.Element : null, spec ? null : r.Element, r.Message);
                    break;
            }
        }

        public IReadOnlyList<Finding> Findings => findings;

        // ---------------------------------------------------------------- links

        /// <summary>
        /// The IRIs an element implements. Not <see cref="Subject.ImplementedSubjects"/>: that leaves out targets that are not
        /// in the same document.
        /// </summary>
        public static LinkedHashSet<string> Implemented(PassElement e) => new LinkedHashSet<string>(e.Related(Alps.implements).Select(t => t.Iri));

        public PassElement? InX(string iri) => xElements.TryGetValue(iri, out var e) ? e : null;

        /// <summary>Rule M5 for all links of Y.</summary>
        public void CheckLinks()
        {
            var own = Names.Namespace(X.Iri);
            var foreign = new SortedDictionary<string, List<PassElement>>(StringComparer.Ordinal);
            foreach (var e in Y.Elements().Concat(new PassElement[] { Y }))
            {
                foreach (var iri in Implemented(e))
                {
                    var target = InX(iri);
                    if (target != null)
                    {
                        if (Sort(e) != Sort(target))
                        {
                            Error("M5", target, e, Names.Quoted(e) + " (" + Sort(e) + ") cannot implement "
                                + Names.Quoted(target) + " (" + Sort(target) + ").");
                        }
                    }
                    else if (Names.Namespace(iri) == own)
                    {
                        Unknown("M5", e, Names.Quoted(e) + " implements <" + iri + ">, which does not exist in the specification.");
                    }
                    else
                    {
                        if (!foreign.TryGetValue(Names.Namespace(iri), out var list)) foreign[Names.Namespace(iri)] = list = new List<PassElement>();
                        list.Add(e);
                    }
                }
            }
            foreach (var o in Others) foreign.Remove(Names.Namespace(o.Iri));
            foreach (var f in foreign)
            {
                Unknown("M5", f.Value[0], f.Value.Count + " link(s) point to elements of <" + f.Key
                    + ">, which is not available, for example from " + Names.Quoted(f.Value[0]) + ". They cannot be checked.");
            }
        }

        /// <summary>Rule C1: what X itself implements must be checked as well.</summary>
        public void CheckOwnSpecifications()
        {
            var missing = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var e in X.Elements().Concat(new PassElement[] { X }))
            {
                foreach (var iri in Implemented(e)) missing.Add(Names.Namespace(iri));
            }
            missing.Remove(Names.Namespace(X.Iri));
            missing.Remove(Names.Namespace(Y.Iri));
            foreach (var o in Others) missing.Remove(Names.Namespace(o.Iri));
            foreach (var ns in missing)
            {
                Add("C1", Mode == Mode.Strict ? Severity.NotChecked : Severity.Warning, X, null, Names.Quoted(X)
                    + " implements a specification itself, <" + ns + ">. Its rules stay in force, but it was not given, so they were not checked.");
            }
        }

        private void Unknown(string rule, PassElement inY, string message) =>
            Add(rule, Mode == Mode.Strict ? Severity.Error : Severity.Warning, null, inY, message);

        private static string Sort(PassElement e)
        {
            switch (e)
            {
                case Subject: return "subject";
                case State: return "state";
                case Transition: return "transition";
                case SubjectBehavior: return "behavior";
                case MessageSpecification: return "message";
                case ModelLayer:
                case ProcessModel: return "model or layer";
                default: return "other element";
            }
        }

        // ---------------------------------------------------------------- what is not supported

        /// <summary>Reports types the ontology does not know.</summary>
        public void CheckSupport(ProcessModel model)
        {
            var spec = model.Equals(X);
            foreach (var e in model.Elements())
            {
                if (Exchange.LegacyType(e) != null) continue;
                var pass = e.TypeIris.Where(t => t.StartsWith(StandardPass.NS, StringComparison.Ordinal)
                    || t.StartsWith(Alps.NS, StringComparison.Ordinal)).ToList();
                if (pass.Count > 0 && !pass.Any(KnownTypes.Contains))
                {
                    NotSupported(spec, e, Names.Quoted(e) + " has the type " + Names.Local(pass[0]) + ", which the ontology does not know.");
                }
            }
        }

        public void NotSupported(bool inSpecification, PassElement e, string message) =>
            Add("-", Severity.NotChecked, inSpecification ? e : null, inSpecification ? null : e,
                (inSpecification ? "Specification: " : "Implementing model: ") + message);

        /// <summary>
        /// The macros or guards of X that a macro or guard of Y implements. The link usually stands at the subject that only
        /// holds it (an extension or a stand-alone macro subject), but may also stand at the behavior itself.
        /// </summary>
        public LinkedHashSet<string> ImplementedProvided(SubjectBehavior behavior) =>
            provided.ComputeIfAbsent(behavior.Iri, () => FindProvided(behavior));

        private LinkedHashSet<string> FindProvided(SubjectBehavior behavior)
        {
            var result = Implemented(behavior);
            foreach (var holder in Y.Subjects)
            {
                if (!SubjectCheck.IsProvider(holder) || !Own(holder, Y).SequenceEqual(new[] { behavior })) continue;
                foreach (var iri in Implemented(holder))
                {
                    if (InX(iri) is Subject s && SubjectCheck.IsProvider(s))
                    {
                        result.AddAll(Own(s, X).Where(b => Guard.IsGuard(b) == Guard.IsGuard(behavior)).Select(b => b.Iri));
                    }
                }
            }
            return result;
        }

        /// <summary>The behaviors of a subject, without those of its extensions, which Visio lists at the extended subject too.</summary>
        private static List<SubjectBehavior> Own(Subject holder, ProcessModel model)
        {
            var result = holder.Behaviors.ToList();
            foreach (var s in model.Subjects)
            {
                if (!holder.Equals(s.ExtendedSubject)) continue;
                var theirs = s.Behaviors;
                result.RemoveAll(b => theirs.Contains(b));
            }
            return result;
        }

        /// <summary>Rule M5 for macro calls of Y: the macro may be in Y or in X.</summary>
        public void CheckCalls()
        {
            foreach (var s in Y.Elements<State>())
            {
                foreach (var macro in s.Related(StandardPass.referencesMacroBehavior))
                {
                    if (s.MacroBehavior == null && InX(macro.Iri) == null)
                    {
                        Unknown("M5", s, Names.Quoted(s) + " calls the macro <" + macro.Iri + ">, which is not available.");
                    }
                }
            }
        }

        /// <summary>
        /// Rules B17 and B21: only a macro or guard that implements one of X may contain something that implements its states
        /// and transitions. Reported once for each behavior.
        /// </summary>
        public void CheckProvidedLinks()
        {
            foreach (var behavior in Y.Elements<SubjectBehavior>()) CheckProvidedLinks(behavior);
        }

        private void CheckProvidedLinks(SubjectBehavior behavior)
        {
            var inside = IsProvided(behavior);
            var allowed = inside ? ImplementedProvided(behavior) : new LinkedHashSet<string>();
            foreach (var e in BehaviorCheck.States(behavior).Concat<PassElement>(behavior.Transitions))
            {
                foreach (var target in Implemented(e).Select(InX))
                {
                    var home = target is State s ? s.Behavior : target is Transition t ? t.Behavior : null;
                    if (home == null || allowed.Contains(home.Iri) || !inside && !IsProvided(home)) continue;
                    var what = Guard.IsGuard(inside ? behavior : home) ? "guard" : "macro";
                    Error(what == "guard" ? "B21" : "B17", target, e, inside
                        ? Names.Quoted(e) + " is inside the " + what + " " + Names.Quoted(behavior) + ", so it cannot implement "
                            + Names.Quoted(target!) + ". Only a " + what + " that implements a " + what
                            + " of the specification may do so, for the elements of that " + what + "."
                        : Names.Quoted(e) + " implements " + Names.Quoted(target!) + ", which is inside a " + what
                            + " of the specification. Only a " + what + " that implements that " + what + " may contain it.");
                    return;
                }
            }
        }

        /// <summary>Whether a behavior is a macro or a guard, which can end by returning to where it came from.</summary>
        public static bool IsProvided(SubjectBehavior b) => b.Kind == BehaviorKind.Macro || Guard.IsGuard(b);

        private static HashSet<string> ReadKnownTypes() => new HashSet<string>(new[] { typeof(StandardPass), typeof(Alps) }
            .SelectMany(v => v.GetFields(BindingFlags.Public | BindingFlags.Static)).Where(f => f.FieldType == typeof(string))
            .Select(f => (string)f.GetValue(null)!));
    }
}
