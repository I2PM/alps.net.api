using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Alps.Api.Internal;

namespace Alps.Api
{
    /// <summary>
    /// Any element of a PASS document. The more specific views (<see cref="Subject"/>, <see cref="State"/>, ...) add
    /// typed properties.
    /// </summary>
    /// <remarks>
    /// An element object is a thin view on the document's graph: every property reads the graph, so changes are
    /// visible at once through all views. Reads go through the inferred graph, so links can be read from both ends and
    /// types respect the class hierarchy. Lists are new lists, sorted by IRI; missing values are null.
    /// </remarks>
    public class PassElement : IEquatable<PassElement>
    {
        private const string Xsd = "http://www.w3.org/2001/XMLSchema#";
        private static readonly RdfTerm Type = RdfTerm.Iri(Hierarchy.RdfType);
        private static readonly Regex IntegerText = new Regex("^[+-]?[0-9]+\\z");
        internal static readonly string[] Containment = { StandardPass.contains, StandardPass.containsBehavior, StandardPass.containsBaseBehavior };

        /// <summary>Which view class an element gets: the one registered for its most specific type.</summary>
        internal static readonly (string Type, Func<PassDocument, string, PassElement> Create)[] ViewTypes =
        {
            (StandardPass.PASSProcessModel, (d, i) => new ProcessModel(d, i)),
            (Alps.ModelLayer, (d, i) => new ModelLayer(d, i)),
            (StandardPass.Subject, (d, i) => new Subject(d, i)),
            (StandardPass.SubjectBehavior, (d, i) => new SubjectBehavior(d, i)),
            (StandardPass.State, (d, i) => new State(d, i)),
            (StandardPass.Transition, (d, i) => new Transition(d, i)),
            (StandardPass.TransitionCondition, (d, i) => new TransitionCondition(d, i)),
            (StandardPass.MessageExchange, (d, i) => new MessageExchange(d, i)),
            (StandardPass.MessageSpecification, (d, i) => new MessageSpecification(d, i)),
        };

        internal PassElement(PassDocument document, string iri)
        {
            Document = document;
            Iri = iri;
            Node = RdfTerm.Iri(iri);
        }

        /// <summary>The document the element belongs to.</summary>
        public PassDocument Document { get; }

        /// <summary>The element's IRI.</summary>
        public string Iri { get; }

        /// <summary>The element's node, for direct work with the graph.</summary>
        public RdfTerm Node { get; }

        /// <summary>Views are equal when they show the same IRI of the same document.</summary>
        public bool Equals(PassElement? other) => other is not null && ReferenceEquals(other.Document, Document) && other.Iri == Iri;

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as PassElement);

        /// <inheritdoc />
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Iri);

        /// <summary><c>ViewClass(iri)</c>.</summary>
        public override string ToString() => $"{GetType().Name}({Iri})";

        // ---------------------------------------------------------------- basic data

        /// <summary>The model component ID (hasModelComponentID); setting null removes it. The IRI does not change.</summary>
        public string? Id
        {
            get => StringOf(StandardPass.hasModelComponentID);
            set => SetString(StandardPass.hasModelComponentID, value);
        }

        /// <summary>
        /// All labels (hasModelComponentLabel) by language tag ("" for none; tags in Jena's case), in the order of the
        /// tags (ordinal); per tag the smallest text (ordinal), as in all PASS libraries.
        /// </summary>
        public IReadOnlyDictionary<string, string> Labels
        {
            get
            {
                var smallest = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var l in LiteralsOf(StandardPass.hasModelComponentLabel).OrderBy(l => l.Value, StringComparer.Ordinal))
                {
                    if (!smallest.ContainsKey(l.Language)) smallest[l.Language] = l.Value;
                }
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var p in smallest.OrderBy(p => p.Key, StringComparer.Ordinal)) result[p.Key] = p.Value;
                return result;
            }
        }

        /// <summary>The label to show: the first English one (tag en or en-*), else the untagged one, else the first.</summary>
        public string? Label
        {
            get
            {
                var labels = Labels.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
                foreach (var p in labels)
                {
                    if (p.Key == "en" || p.Key.StartsWith("en-", StringComparison.Ordinal)) return p.Value;
                }
                foreach (var p in labels)
                {
                    if (p.Key.Length == 0) return p.Value;
                }
                return labels.Count > 0 ? labels[0].Value : null;
            }
        }

        /// <summary>The hasModelComponentComment value; setting null removes it.</summary>
        public string? Comment
        {
            get => StringOf(StandardPass.hasModelComponentComment);
            set => SetString(StandardPass.hasModelComponentComment, value);
        }

        /// <summary>The IRIs of the types stated for this element in the document (not inferred ones; see <see cref="HasType"/>), sorted.</summary>
        public IReadOnlyList<string> TypeIris => Document.RawGraph.Objects(Node, Type).Where(t => t.IsIri).Select(t => t.Value)
            .Distinct().OrderBy(t => t, StringComparer.Ordinal).ToList();

        /// <summary>Whether the element has this type, directly or through the ontologies' class hierarchy.</summary>
        public bool HasType(string typeIri) => Document.Graph.Contains(Node, Type, RdfTerm.Iri(typeIri));

        /// <summary>The elements that contain this one directly (contains, belongsTo, containsBehavior).</summary>
        public IReadOnlyList<PassElement> Containers =>
            Union(Containment.Select(p => SubjectsWith<PassElement>(p)).Append(ObjectsOf<PassElement>(StandardPass.belongsTo)).ToArray());

        // ---------------------------------------------------------------- generic property access

        /// <summary>The lexical forms of all literal values of a property, e.g. a SimpleSim duration, sorted.</summary>
        public IReadOnlyList<string> Values(string propertyIri) =>
            LiteralsOf(propertyIri).Select(l => l.Value).OrderBy(v => v, StringComparer.Ordinal).ToList();

        /// <summary>The first (smallest) literal value of a property, or null.</summary>
        public string? Value(string propertyIri) => Values(propertyIri).FirstOrDefault();

        /// <summary>All literal values the document states for this element, by property IRI (both sorted).</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> Literals()
        {
            var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var q in Document.RawGraph.Find(Node, null, null))
            {
                if (!q.Object.IsLiteral) continue;
                if (!result.TryGetValue(q.Predicate.Value, out var list)) result[q.Predicate.Value] = list = new List<string>();
                list.Add(q.Object.Value);
            }
            var sorted = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var p in result.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                sorted[p.Key] = p.Value.OrderBy(v => v, StringComparer.Ordinal).ToList();
            }
            return sorted;
        }

        /// <summary>The elements this element points to with a property (in either stated direction).</summary>
        public IReadOnlyList<PassElement> Related(string propertyIri) => ObjectsOf<PassElement>(propertyIri);

        // ---------------------------------------------------------------- generic editing

        /// <summary>Replaces all values of a property with one literal; null removes the values.</summary>
        public void SetValue(string propertyIri, string? value, string? datatypeIri = null)
        {
            Document.RemoveLinks(Iri, propertyIri, null);
            if (value != null) Document.Add(Node, propertyIri, RdfTerm.Literal(value, datatypeIri));
        }

        /// <summary>Sets the label for one language ("" for untagged), replacing any previous label in that language; null only removes it.</summary>
        public void SetLabel(string? text, string language = "")
        {
            foreach (var l in Document.RawGraph.Objects(Node, RdfTerm.Iri(StandardPass.hasModelComponentLabel)).Where(o => o.IsLiteral))
            {
                if (string.Equals(l.Language, language, StringComparison.OrdinalIgnoreCase)) Document.Remove(Node, StandardPass.hasModelComponentLabel, l);
            }
            if (text != null) Document.Add(Node, StandardPass.hasModelComponentLabel, RdfTerm.LangLiteral(text, language));
        }

        /// <summary>Adds a link to another element of the same document; the reverse of an inverse property is read automatically.</summary>
        public void AddRelated(string propertyIri, PassElement target) => Document.Add(Node, propertyIri, Own(target).Node);

        /// <summary>Removes the link to target, in whichever direction or sub-property the document states it.</summary>
        public void RemoveRelated(string propertyIri, PassElement target) => Document.RemoveLinks(Iri, propertyIri, Own(target).Node);

        /// <summary>Adds a type (rdf:type).</summary>
        public void AddType(string typeIri) => Document.Add(Node, Hierarchy.RdfType, RdfTerm.Iri(typeIri));

        /// <summary>Removes a type the document states; inferred types cannot be removed.</summary>
        public void RemoveType(string typeIri) => Document.Remove(Node, Hierarchy.RdfType, RdfTerm.Iri(typeIri));

        /// <summary>
        /// Removes this element from the document, with the parts that only exist for it, and every statement that
        /// refers to any of them: a subject takes its behaviors and message exchanges, a behavior its states,
        /// transitions and conditions, a state its transitions, a message its exchanges and payload descriptions.
        /// Views of deleted elements must not be used afterwards.
        /// </summary>
        public void Delete() => Document.Delete(this);

        // ---------------------------------------------------------------- helpers for the views

        internal bool Is(string typeIri) => HasType(typeIri);

        internal IReadOnlyList<T> ObjectsOf<T>(string prop) where T : PassElement =>
            Unique(Document.Graph.Objects(Node, RdfTerm.Iri(prop)).Where(o => o.IsIri).Select(o => Document.View(o.Value)).OfType<T>());

        internal T? ObjectOf<T>(string prop) where T : PassElement => ObjectsOf<T>(prop).FirstOrDefault();

        internal IReadOnlyList<T> SubjectsWith<T>(string prop) where T : PassElement =>
            Unique(Document.Graph.Subjects(RdfTerm.Iri(prop), Node).Where(s => s.IsIri).Select(s => Document.View(s.Value)).OfType<T>());

        internal string? StringOf(string prop) =>
            LiteralsOf(prop).Select(l => l.Value).OrderBy(v => v, StringComparer.Ordinal).FirstOrDefault();

        internal int? IntegerOf(string prop)
        {
            var text = StringOf(prop);
            if (text == null) return null;
            var trimmed = Internal.Text.JsTrim(text);
            if (!IntegerText.IsMatch(trimmed)) return null;
            return long.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
                && n >= int.MinValue && n <= int.MaxValue ? (int)n : (int?)null;
        }

        /// <summary>Whether the value is <c>*</c>, with white space around it as for a number.</summary>
        internal bool IsUnlimited(string prop) => StringOf(prop) is { } text && Internal.Text.JsTrim(text) == "*";

        internal K KindOf<K>(IReadOnlyList<KeyValuePair<K, string>> table, K fallback)
        {
            foreach (var pair in table)
            {
                if (Is(pair.Value)) return pair.Key;
            }
            return fallback;
        }

        /// <summary>All elements that contain this one, directly or indirectly, nearest first.</summary>
        internal List<PassElement> Ancestors()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<PassElement>();
            var todo = new Queue<PassElement>(Containers);
            while (todo.Count > 0)
            {
                var e = todo.Dequeue();
                if (e.Iri == Iri || !seen.Add(e.Iri)) continue;
                result.Add(e);
                foreach (var c in e.Containers) todo.Enqueue(c);
            }
            return result;
        }

        internal T? Enclosing<T>() where T : PassElement => Ancestors().OfType<T>().FirstOrDefault();

        internal IReadOnlyList<PassElement> Parts() =>
            Union(Containment.Select(p => ObjectsOf<PassElement>(p)).Append(SubjectsWith<PassElement>(StandardPass.belongsTo)).ToArray());

        internal T Own<T>(T other) where T : PassElement
        {
            if (!ReferenceEquals(other.Document, Document)) throw new ArgumentException($"{other} belongs to another document");
            return other;
        }

        internal void Link(string prop, PassElement target) => Document.Add(Node, prop, Own(target).Node);

        /// <summary>Replaces all links of prop with one to target; null only removes them.</summary>
        internal void SetLink(string prop, PassElement? target)
        {
            if (target != null) Own(target);
            Document.RemoveLinks(Iri, prop, null);
            if (target != null) Link(prop, target);
        }

        internal void RemoveAll(string prop) => Document.RemoveLinks(Iri, prop, null);

        internal void RemoveIncoming(string prop) => Document.RemoveLinks(null, prop, Node);

        internal void SetString(string prop, string? value)
        {
            RemoveAll(prop);
            if (value != null) Document.Add(Node, prop, RdfTerm.Literal(value));
        }

        internal void SetInteger(string prop, int? value, string datatype)
        {
            RemoveAll(prop);
            if (value != null) Document.Add(Node, prop, RdfTerm.Literal(value.Value.ToString(CultureInfo.InvariantCulture), Xsd + datatype));
        }

        /// <summary>Elements that must be deleted together with this one, beyond the parts it contains.</summary>
        internal virtual IReadOnlyList<PassElement> Dependents() => Array.Empty<PassElement>();

        private IEnumerable<RdfTerm> LiteralsOf(string prop) => Document.Graph.Objects(Node, RdfTerm.Iri(prop)).Where(o => o.IsLiteral);

        internal static IReadOnlyList<T> Unique<T>(IEnumerable<T> elements) where T : PassElement
        {
            var map = new Dictionary<string, T>(StringComparer.Ordinal);
            foreach (var e in elements)
            {
                if (!map.ContainsKey(e.Iri)) map[e.Iri] = e;
            }
            var list = map.Values.ToList();
            list.Sort((a, b) => string.CompareOrdinal(a.Iri, b.Iri));
            return list;
        }

        internal static IReadOnlyList<T> Union<T>(params IEnumerable<T>[] lists) where T : PassElement => Unique(lists.SelectMany(l => l));
    }
}
