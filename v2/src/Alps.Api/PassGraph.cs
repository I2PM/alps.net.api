using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api
{
    /// <summary>
    /// A set of RDF statements with indexes for every pattern of subject, predicate and object. A document's
    /// <see cref="PassDocument.RawGraph"/> and its inferred <see cref="PassDocument.Graph"/> are PassGraphs.
    /// </summary>
    /// <remarks>
    /// Terms are kept exactly as written (see <see cref="RdfTerm"/>). Lookups return new lists, so a graph may be
    /// changed while going through a result. <see cref="ToDotNetRdf"/> copies the statements into a dotNetRDF graph.
    /// </remarks>
    public sealed class PassGraph
    {
        private readonly Dictionary<RdfTerm, Dictionary<RdfTerm, HashSet<RdfTerm>>> spo = new();
        private readonly Dictionary<RdfTerm, Dictionary<RdfTerm, HashSet<RdfTerm>>> pos = new();
        private readonly Dictionary<RdfTerm, Dictionary<RdfTerm, HashSet<RdfTerm>>> osp = new();
        private bool readOnly;

        /// <summary>An empty graph.</summary>
        public PassGraph()
        {
        }

        /// <summary>A graph holding the statements.</summary>
        public PassGraph(IEnumerable<RdfTriple> triples)
        {
            foreach (var t in triples) Add(t);
        }

        /// <summary>The number of statements.</summary>
        public int Count { get; private set; }

        /// <summary>
        /// A number that grows with every change (each added or removed statement); equal numbers mean an unchanged
        /// graph.
        /// </summary>
        public long Version { get; private set; }

        /// <summary>Whether the graph refuses changes (true for a document's inferred graph).</summary>
        public bool IsReadOnly => readOnly;

        internal PassGraph Freeze()
        {
            readOnly = true;
            return this;
        }

        /// <summary>Adds a statement; false if the graph already has it.</summary>
        public bool Add(RdfTerm subject, RdfTerm predicate, RdfTerm obj)
        {
            CheckWritable();
            return AddUnchecked(subject, predicate, obj);
        }

        /// <summary>Adds a statement even to a read-only graph: for the document, which keeps its inferred graph up to date.</summary>
        internal bool AddUnchecked(RdfTerm subject, RdfTerm predicate, RdfTerm obj)
        {
            if (!Insert(spo, subject, predicate, obj)) return false;
            Insert(pos, predicate, obj, subject);
            Insert(osp, obj, subject, predicate);
            Count++;
            Version++;
            return true;
        }

        /// <summary>Adds a statement; false if the graph already has it.</summary>
        public bool Add(RdfTriple triple) => Add(triple.Subject, triple.Predicate, triple.Object);

        /// <summary>Removes a statement; false if the graph does not have it.</summary>
        public bool Remove(RdfTerm subject, RdfTerm predicate, RdfTerm obj)
        {
            CheckWritable();
            return RemoveUnchecked(subject, predicate, obj);
        }

        /// <summary>The properties of the statements from <paramref name="subject"/> to <paramref name="obj"/>.</summary>
        internal IEnumerable<RdfTerm> PredicatesBetween(RdfTerm subject, RdfTerm obj)
        {
            if (!spo.TryGetValue(subject, out var ps)) yield break;
            foreach (var entry in ps)
            {
                if (entry.Value.Contains(obj)) yield return entry.Key;
            }
        }

        /// <summary>Removes a statement even from a read-only graph: for the document, which keeps its inferred graph up to date.</summary>
        internal bool RemoveUnchecked(RdfTerm subject, RdfTerm predicate, RdfTerm obj)
        {
            if (!Delete(spo, subject, predicate, obj)) return false;
            Delete(pos, predicate, obj, subject);
            Delete(osp, obj, subject, predicate);
            Count--;
            Version++;
            return true;
        }

        /// <summary>Removes a statement; false if the graph does not have it.</summary>
        public bool Remove(RdfTriple triple) => Remove(triple.Subject, triple.Predicate, triple.Object);

        /// <summary>Removes all statements that match a pattern (null: any); returns how many were removed.</summary>
        public int RemoveAll(RdfTerm? subject, RdfTerm? predicate, RdfTerm? obj)
        {
            var n = 0;
            foreach (var t in Find(subject, predicate, obj))
            {
                if (Remove(t)) n++;
            }
            return n;
        }

        /// <summary>Whether the graph has the statement.</summary>
        public bool Contains(RdfTerm subject, RdfTerm predicate, RdfTerm obj) =>
            spo.TryGetValue(subject, out var ps) && ps.TryGetValue(predicate, out var os) && os.Contains(obj);

        /// <summary>Whether the graph has the statement.</summary>
        public bool Contains(RdfTriple triple) => Contains(triple.Subject, triple.Predicate, triple.Object);

        /// <summary>All statements.</summary>
        public IReadOnlyList<RdfTriple> Triples => Find(null, null, null);

        /// <summary>The statements that match a pattern; null matches any term.</summary>
        public IReadOnlyList<RdfTriple> Find(RdfTerm? subject, RdfTerm? predicate, RdfTerm? obj)
        {
            var result = new List<RdfTriple>();
            if (subject != null)
            {
                if (!spo.TryGetValue(subject, out var ps)) return result;
                if (predicate != null)
                {
                    if (!ps.TryGetValue(predicate, out var os)) return result;
                    if (obj != null)
                    {
                        if (os.Contains(obj)) result.Add(new RdfTriple(subject, predicate, obj));
                        return result;
                    }
                    foreach (var o in os) result.Add(new RdfTriple(subject, predicate, o));
                    return result;
                }
                if (obj != null)
                {
                    if (osp.TryGetValue(obj, out var ss) && ss.TryGetValue(subject, out var preds))
                    {
                        foreach (var p in preds) result.Add(new RdfTriple(subject, p, obj));
                    }
                    return result;
                }
                foreach (var pair in ps)
                {
                    foreach (var o in pair.Value) result.Add(new RdfTriple(subject, pair.Key, o));
                }
                return result;
            }
            if (predicate != null)
            {
                if (!pos.TryGetValue(predicate, out var os)) return result;
                if (obj != null)
                {
                    if (os.TryGetValue(obj, out var ss))
                    {
                        foreach (var s in ss) result.Add(new RdfTriple(s, predicate, obj));
                    }
                    return result;
                }
                foreach (var pair in os)
                {
                    foreach (var s in pair.Value) result.Add(new RdfTriple(s, predicate, pair.Key));
                }
                return result;
            }
            if (obj != null)
            {
                if (!osp.TryGetValue(obj, out var ss)) return result;
                foreach (var pair in ss)
                {
                    foreach (var p in pair.Value) result.Add(new RdfTriple(pair.Key, p, obj));
                }
                return result;
            }
            foreach (var sp in spo)
            {
                foreach (var pair in sp.Value)
                {
                    foreach (var o in pair.Value) result.Add(new RdfTriple(sp.Key, pair.Key, o));
                }
            }
            return result;
        }

        /// <summary>The number of statements that match a pattern; null matches any term.</summary>
        public int CountMatches(RdfTerm? subject, RdfTerm? predicate, RdfTerm? obj)
        {
            if (subject == null && predicate == null && obj == null) return Count;
            if (subject != null && predicate == null && obj == null)
            {
                return spo.TryGetValue(subject, out var ps) ? ps.Values.Sum(s => s.Count) : 0;
            }
            if (subject == null && predicate == null)
            {
                return osp.TryGetValue(obj!, out var ss) ? ss.Values.Sum(s => s.Count) : 0;
            }
            if (subject == null && obj == null)
            {
                return pos.TryGetValue(predicate!, out var os) ? os.Values.Sum(s => s.Count) : 0;
            }
            return Find(subject, predicate, obj).Count;
        }

        /// <summary>The objects of the statements with this subject and predicate.</summary>
        public IReadOnlyList<RdfTerm> Objects(RdfTerm subject, RdfTerm predicate) =>
            spo.TryGetValue(subject, out var ps) && ps.TryGetValue(predicate, out var os) ? os.ToList() : new List<RdfTerm>();

        /// <summary>The subjects of the statements with this predicate and object.</summary>
        public IReadOnlyList<RdfTerm> Subjects(RdfTerm predicate, RdfTerm obj) =>
            pos.TryGetValue(predicate, out var os) && os.TryGetValue(obj, out var ss) ? ss.ToList() : new List<RdfTerm>();

        /// <summary>All predicates used in the graph.</summary>
        public IReadOnlyList<RdfTerm> Predicates() => pos.Keys.ToList();

        /// <summary>All subjects of the graph.</summary>
        public IReadOnlyList<RdfTerm> AllSubjects() => spo.Keys.ToList();

        /// <summary>Whether a term occurs as subject, predicate or object.</summary>
        public bool Mentions(RdfTerm term) => spo.ContainsKey(term) || pos.ContainsKey(term) || osp.ContainsKey(term);

        /// <summary>
        /// The statements as a new dotNetRDF graph. dotNetRDF keeps IRIs as <see cref="Uri"/> objects, which may
        /// normalize unusual IRIs.
        /// </summary>
        public VDS.RDF.IGraph ToDotNetRdf()
        {
            var g = new VDS.RDF.Graph();
            var blanks = new Dictionary<string, VDS.RDF.INode>(StringComparer.Ordinal);
            VDS.RDF.INode Node(RdfTerm t)
            {
                switch (t.Kind)
                {
                    case TermKind.Iri:
                        return g.CreateUriNode(new Uri(t.Value, UriKind.RelativeOrAbsolute));
                    case TermKind.BlankNode:
                        if (!blanks.TryGetValue(t.Value, out var b)) blanks[t.Value] = b = g.CreateBlankNode();
                        return b;
                    default:
                        return t.Language.Length > 0 ? g.CreateLiteralNode(t.Value, t.Language)
                            : g.CreateLiteralNode(t.Value, new Uri(t.Datatype));
                }
            }
            foreach (var t in Triples) g.Assert(new VDS.RDF.Triple(Node(t.Subject), Node(t.Predicate), Node(t.Object)));
            return g;
        }

        private void CheckWritable()
        {
            if (readOnly) throw new InvalidOperationException("This graph is read only");
        }

        private static bool Insert(Dictionary<RdfTerm, Dictionary<RdfTerm, HashSet<RdfTerm>>> index, RdfTerm a, RdfTerm b, RdfTerm c)
        {
            if (!index.TryGetValue(a, out var level)) index[a] = level = new Dictionary<RdfTerm, HashSet<RdfTerm>>();
            if (!level.TryGetValue(b, out var set)) level[b] = set = new HashSet<RdfTerm>();
            return set.Add(c);
        }

        private static bool Delete(Dictionary<RdfTerm, Dictionary<RdfTerm, HashSet<RdfTerm>>> index, RdfTerm a, RdfTerm b, RdfTerm c)
        {
            if (!index.TryGetValue(a, out var level) || !level.TryGetValue(b, out var set) || !set.Remove(c)) return false;
            if (set.Count == 0)
            {
                level.Remove(b);
                if (level.Count == 0) index.Remove(a);
            }
            return true;
        }
    }
}
