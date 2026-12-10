using System;
using System.Collections.Generic;
using System.Linq;
using Alps.Api.Generated;

namespace Alps.Api.Internal
{
    /// <summary>A way a statement of a property holds: with Property, in the same (false) or the opposite (true) direction.</summary>
    internal readonly struct Entailment
    {
        public Entailment(string property, bool inverse)
        {
            Property = property;
            Inverse = inverse;
        }

        public string Property { get; }

        public bool Inverse { get; }
    }

    /// <summary>
    /// Class and property hierarchies and inverses, closed transitively, for one set of hierarchy statements (port of
    /// alps.java.api's PassInference through alps.typescript.api): as in RDFS without domain and range, plus the inverse
    /// of every owl:inverseOf pair.
    /// </summary>
    internal sealed class Hierarchy
    {
        public const string RdfType = "http://www.w3.org/1999/02/22-rdf-syntax-ns#type";
        public const string SubClass = "http://www.w3.org/2000/01/rdf-schema#subClassOf";
        public const string SubProperty = "http://www.w3.org/2000/01/rdf-schema#subPropertyOf";
        public const string Inverse = "http://www.w3.org/2002/07/owl#inverseOf";
        public static readonly string[] HierarchyProperties = { SubClass, SubProperty, Inverse };

        private static readonly HashSet<string> Empty = new HashSet<string>();
        private static Hierarchy? schemaHierarchy;
        private readonly Dictionary<string, List<Entailment>> entailedCache = new Dictionary<string, List<Entailment>>(StringComparer.Ordinal);

        public Hierarchy(IEnumerable<(string S, string P, string O)> statements)
        {
            var subClass = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var subProperty = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var inverses = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var (s, p, o) in statements)
            {
                if (p == SubClass) AddTo(subClass, s, o);
                else if (p == SubProperty) AddTo(subProperty, s, o);
                else if (p == Inverse)
                {
                    AddSet(inverses, s, o);
                    AddSet(inverses, o, s);
                }
            }
            SuperClasses = Closure(subClass);
            SuperProperties = Closure(subProperty);
            Inverses = inverses;
        }

        public Dictionary<string, HashSet<string>> SuperClasses { get; }

        public Dictionary<string, HashSet<string>> SuperProperties { get; }

        public Dictionary<string, HashSet<string>> Inverses { get; }

        public bool IsSubClassOf(string sub, string sup) =>
            sub == sup || (SuperClasses.TryGetValue(sub, out var set) && set.Contains(sup));

        public IEnumerable<string> SuperClassesOf(string cls) => SuperClasses.TryGetValue(cls, out var set) ? set : Empty;

        /// <summary>Everything <c>a prop b</c> makes true: (q, false) for <c>a q b</c>, (q, true) for <c>b q a</c>; includes prop itself.</summary>
        public List<Entailment> Entailed(string prop)
        {
            if (entailedCache.TryGetValue(prop, out var result)) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            result = new List<Entailment>();
            var todo = new Stack<Entailment>();
            todo.Push(new Entailment(prop, false));
            while (todo.Count > 0)
            {
                var next = todo.Pop();
                var key = next.Property + (next.Inverse ? "^" : "");
                if (!seen.Add(key)) continue;
                result.Add(next);
                if (SuperProperties.TryGetValue(next.Property, out var sups))
                {
                    foreach (var sup in sups) todo.Push(new Entailment(sup, next.Inverse));
                }
                if (Inverses.TryGetValue(next.Property, out var invs))
                {
                    foreach (var inv in invs) todo.Push(new Entailment(inv, !next.Inverse));
                }
            }
            entailedCache[prop] = result;
            return result;
        }

        private static IEnumerable<(string, string, string)> SchemaStatements() =>
            Schema.SubClassOf.Select(p => (p[0], SubClass, p[1]))
                .Concat(Schema.SubPropertyOf.Select(p => (p[0], SubProperty, p[1])))
                .Concat(Schema.InverseOf.Select(p => (p[0], Inverse, p[1])));

        /// <summary>The hierarchy of the ontologies plus the hierarchy statements of a document (if it has any).</summary>
        public static Hierarchy For(PassGraph raw)
        {
            var own = new List<(string, string, string)>();
            foreach (var p in HierarchyProperties)
            {
                foreach (var q in raw.Find(null, RdfTerm.Iri(p), null))
                {
                    if (q.Subject.IsIri && q.Object.IsIri) own.Add((q.Subject.Value, p, q.Object.Value));
                }
            }
            if (own.Count == 0) return schemaHierarchy ??= new Hierarchy(SchemaStatements());
            return new Hierarchy(SchemaStatements().Concat(own));
        }

        /// <summary>The document's statements plus types from the class hierarchy, super-properties and inverses.</summary>
        public static PassGraph Materialize(PassGraph raw, Hierarchy hierarchy)
        {
            var inferred = new PassGraph();
            foreach (var q in raw.Triples) InferFrom(q, hierarchy, inferred);
            return inferred.Freeze();
        }

        /// <summary>
        /// Adds one statement and everything it entails to an inferred graph (also a read-only one). As the hierarchies
        /// are closed in advance, what a statement entails does not depend on the other statements: materializing is
        /// this for every statement, and adding a statement to a document only needs this for it. Not for hierarchy
        /// statements (subClassOf, subPropertyOf, inverseOf), which change the hierarchy itself.
        /// </summary>
        public static void InferFrom(RdfTriple q, Hierarchy hierarchy, PassGraph inferred)
        {
            foreach (var c in Conclusions(q, hierarchy)) inferred.AddUnchecked(c.Subject, c.Predicate, c.Object);
        }

        /// <summary>A statement and everything it entails by itself (the statement included).</summary>
        public static List<RdfTriple> Conclusions(RdfTriple q, Hierarchy hierarchy)
        {
            var result = new List<RdfTriple> { q };
            var p = q.Predicate.Value;
            if (p == RdfType)
            {
                if (q.Object.IsIri)
                {
                    var type = RdfTerm.Iri(RdfType);
                    foreach (var sup in hierarchy.SuperClassesOf(q.Object.Value)) result.Add(new RdfTriple(q.Subject, type, RdfTerm.Iri(sup)));
                }
                return result;
            }
            foreach (var e in hierarchy.Entailed(p))
            {
                if (!e.Inverse) result.Add(new RdfTriple(q.Subject, RdfTerm.Iri(e.Property), q.Object));
                else if (!q.Object.IsLiteral) result.Add(new RdfTriple(q.Object, RdfTerm.Iri(e.Property), q.Subject));
            }
            return result;
        }

        /// <summary>
        /// Takes statements that were removed from the document out of an inferred graph (also a read-only one), with
        /// what they entailed, but keeps every conclusion that a remaining statement still entails (a receive state
        /// that stops being the initial state is still a state). As each conclusion follows from a single statement,
        /// the statements that could still support it are few and found by index: the other types of the same element,
        /// or the links stated between the same two elements in either direction. <paramref name="raw"/> is the
        /// document after the removal. Not for hierarchy statements.
        /// </summary>
        public static void Withdraw(IEnumerable<RdfTriple> removed, PassGraph raw, Hierarchy hierarchy, PassGraph inferred)
        {
            foreach (var q in removed)
            {
                foreach (var c in Conclusions(q, hierarchy))
                {
                    if (!Supported(c, raw, hierarchy)) inferred.RemoveUnchecked(c.Subject, c.Predicate, c.Object);
                }
            }
        }

        /// <summary>Whether a statement of the document entails <paramref name="c"/>.</summary>
        private static bool Supported(RdfTriple c, PassGraph raw, Hierarchy hierarchy)
        {
            if (c.Predicate.Value == RdfType)
            {
                if (!c.Object.IsIri) return raw.Contains(c);
                foreach (var type in raw.Objects(c.Subject, c.Predicate))
                {
                    if (type.IsIri && hierarchy.IsSubClassOf(type.Value, c.Object.Value)) return true;
                }
                return false;
            }
            // the links the document states between the two elements (usually one or two), in either direction
            var p = c.Predicate.Value;
            foreach (var q in raw.PredicatesBetween(c.Subject, c.Object))
            {
                foreach (var e in hierarchy.Entailed(q.Value)) if (!e.Inverse && e.Property == p) return true;
            }
            if (c.Object.IsLiteral) return false;
            foreach (var q in raw.PredicatesBetween(c.Object, c.Subject))
            {
                foreach (var e in hierarchy.Entailed(q.Value)) if (e.Inverse && e.Property == p) return true;
            }
            return false;
        }

        /// <summary>
        /// A copy of the statements with the reverse direction of links added: for each link, every reverse form it
        /// entails whose property has an inverse of its own (for <c>s containsBehavior b</c> that is
        /// <c>b belongsTo s</c>). Iterated to a fixpoint, so saving is stable. Neither types nor generic
        /// super-properties are added. The rule of alps.java.api.
        /// </summary>
        public static PassGraph WithInverseLinks(PassGraph raw, Hierarchy hierarchy)
        {
            var result = new PassGraph(raw.Triples);
            var todo = new Stack<RdfTriple>(raw.Triples);
            while (todo.Count > 0)
            {
                var q = todo.Pop();
                if (q.Object.IsLiteral) continue;
                foreach (var e in hierarchy.Entailed(q.Predicate.Value))
                {
                    if (!e.Inverse || !hierarchy.Inverses.ContainsKey(e.Property)) continue;
                    var reverse = new RdfTriple(q.Object, RdfTerm.Iri(e.Property), q.Subject);
                    if (result.Add(reverse)) todo.Push(reverse);
                }
            }
            return result;
        }

        private static void AddTo(Dictionary<string, List<string>> map, string k, string v)
        {
            if (!map.TryGetValue(k, out var list)) map[k] = list = new List<string>();
            if (!list.Contains(v)) list.Add(v);
        }

        private static void AddSet(Dictionary<string, HashSet<string>> map, string k, string v)
        {
            if (!map.TryGetValue(k, out var set)) map[k] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(v);
        }

        private static Dictionary<string, HashSet<string>> Closure(Dictionary<string, List<string>> direct)
        {
            var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var start in direct.Keys)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var todo = new Stack<string>(direct[start]);
                while (todo.Count > 0)
                {
                    var next = todo.Pop();
                    if (next == start || !seen.Add(next)) continue;
                    if (direct.TryGetValue(next, out var more))
                    {
                        foreach (var m in more) todo.Push(m);
                    }
                }
                result[start] = seen;
            }
            return result;
        }
    }
}
