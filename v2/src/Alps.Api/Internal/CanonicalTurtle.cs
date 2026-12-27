using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Alps.Api.Internal
{
    /// <summary>
    /// Writes a graph in the canonical Turtle form of alps.conformance's FORMAT.md: one statement per line, sorted, with
    /// fixed prefixes and blank node names computed from their content, so that every PASS library writes the same
    /// text for the same statements. Made for git: a change to a model changes single lines. A port of alps.java.api's
    /// CanonicalTurtle.
    /// </summary>
    internal static class CanonicalTurtle
    {
        private const string RdfType = "http://www.w3.org/1999/02/22-rdf-syntax-ns#type";

        private static readonly KeyValuePair<string, string>[] FixedPrefixes =
        {
            new KeyValuePair<string, string>("alps", "http://www.imi.kit.edu/abstract-pass-ont#"),
            new KeyValuePair<string, string>("owl", "http://www.w3.org/2002/07/owl#"),
            new KeyValuePair<string, string>("pass", "http://www.i2pm.net/standard-pass-ont#"),
            new KeyValuePair<string, string>("rdf", "http://www.w3.org/1999/02/22-rdf-syntax-ns#"),
            new KeyValuePair<string, string>("rdfs", "http://www.w3.org/2000/01/rdf-schema#"),
            new KeyValuePair<string, string>("xsd", "http://www.w3.org/2001/XMLSchema#"),
        };

        private static readonly Regex Local = new Regex("^[A-Za-z_][A-Za-z0-9_-]*\\z");

        /// <summary>The language tags Turtle can write (its LANGTAG production).</summary>
        private static readonly Regex TurtleLanguage = new Regex("^[a-zA-Z]+(-[a-zA-Z0-9]+)*\\z");

        /// <summary>
        /// The canonical Turtle text of <paramref name="graph"/>. <paramref name="processModelIris"/> decide the
        /// default prefix <c>:</c>.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The blank nodes do not form trees (one is the object of several statements, or can reach itself), or a
        /// language tag cannot be written in Turtle (such as <c>en_US</c>, possible from RDF/XML).
        /// </exception>
        public static string Write(PassGraph graph, IEnumerable<string> processModelIris)
        {
            var statements = graph.Triples;
            var names = BlankNodeNames(statements);

            var prefixes = new List<KeyValuePair<string, string>>(); // prefix name -> namespace, in the order written
            var ns = SharedNamespace(processModelIris);
            if (ns != null) prefixes.Add(new KeyValuePair<string, string>("", ns));
            prefixes.AddRange(FixedPrefixes);

            var lines = new List<(string Key, string Subject, string Text)>(statements.Count);
            foreach (var s in statements)
            {
                var subject = Term(s.Subject, names);
                var key = subject + " " + Iri(s.Predicate.Value) + " " + Term(s.Object, names) + " .";
                var text = ShortTerm(s.Subject, names, prefixes) + " "
                    + (s.Predicate.Value == RdfType ? "a" : ShortIri(s.Predicate.Value, prefixes)) + " "
                    + ShortTerm(s.Object, names, prefixes) + " .";
                lines.Add((key, subject, text));
            }
            lines.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

            var out_ = new StringBuilder();
            foreach (var p in prefixes) out_.Append("@prefix ").Append(p.Key).Append(": ").Append(Iri(p.Value)).Append(" .\n");
            string? previous = null;
            foreach (var l in lines)
            {
                if (!string.Equals(l.Subject, previous, StringComparison.Ordinal)) out_.Append('\n');
                out_.Append(l.Text).Append('\n');
                previous = l.Subject;
            }
            return out_.ToString();
        }

        /// <summary>A statement as its three canonical terms (full IRIs, canonical blank node names), as in the sort key.</summary>
        internal sealed class Terms
        {
            public Terms(string subject, string predicate, string obj)
            {
                Subject = subject;
                Predicate = predicate;
                Object = obj;
            }

            public string Subject { get; }
            public string Predicate { get; }
            public string Object { get; }

            /// <summary>The sort key: the N-Triples line.</summary>
            public string Line => Subject + " " + Predicate + " " + Object + " .";
        }

        /// <summary>The statements of <paramref name="graph"/> as canonical terms, with the same refusals as <see cref="Write"/>.</summary>
        /// <exception cref="InvalidOperationException">As <see cref="Write"/>.</exception>
        public static List<Terms> StatementTerms(PassGraph graph)
        {
            var statements = graph.Triples;
            var names = BlankNodeNames(statements);
            var result = new List<Terms>(statements.Count);
            foreach (var s in statements) result.Add(new Terms(Term(s.Subject, names), Iri(s.Predicate.Value), Term(s.Object, names)));
            return result;
        }

        /// <summary>The full term of an IRI, as in the sort key.</summary>
        public static string IriTerm(string iri) => Iri(iri);

        /// <summary>The lowercase hexadecimal SHA-256 of the UTF-8 bytes of <paramref name="text"/>.</summary>
        public static string Sha256(string text) => Sha256(new UTF8Encoding(false).GetBytes(text));

        /// <summary>The lowercase hexadecimal SHA-256 of the bytes.</summary>
        public static string Sha256(byte[] bytes)
        {
            byte[] digest;
            using (var sha = SHA256.Create()) digest = sha.ComputeHash(bytes);
            var hex = new StringBuilder(64);
            foreach (var b in digest) hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return hex.ToString();
        }

        // ---------------------------------------------------------------- blank nodes

        private static Dictionary<RdfTerm, string> BlankNodeNames(IReadOnlyList<RdfTriple> statements)
        {
            var outgoing = new Dictionary<RdfTerm, List<RdfTriple>>();
            var incoming = new Dictionary<RdfTerm, RdfTriple>();
            var blank = new HashSet<RdfTerm>();
            foreach (var s in statements)
            {
                if (s.Subject.IsBlankNode)
                {
                    blank.Add(s.Subject);
                    if (!outgoing.TryGetValue(s.Subject, out var list)) outgoing[s.Subject] = list = new List<RdfTriple>();
                    list.Add(s);
                }
                if (s.Object.IsBlankNode)
                {
                    blank.Add(s.Object);
                    if (incoming.ContainsKey(s.Object))
                    {
                        throw new InvalidOperationException(
                            "Cannot write canonical Turtle: a blank node is the object of several statements");
                    }
                    incoming[s.Object] = s;
                }
            }
            var names = new Dictionary<RdfTerm, string>();
            if (blank.Count == 0) return names;

            // First the blank nodes that hang on nothing or on an IRI, then, level by level, those below them. As each is
            // the object of at most one statement, this finds every blank node once, except those on a cycle.
            var levels = new List<List<RdfTerm>>();
            var reached = 0;
            var next = blank.Where(b => !incoming.TryGetValue(b, out var i) || !i.Subject.IsBlankNode).ToList();
            while (next.Count > 0)
            {
                var level = next;
                levels.Add(level);
                reached += level.Count;
                next = new List<RdfTerm>();
                foreach (var b in level)
                {
                    if (!outgoing.TryGetValue(b, out var list)) continue;
                    foreach (var s in list)
                    {
                        if (s.Object.IsBlankNode) next.Add(s.Object);
                    }
                }
            }
            if (reached != blank.Count)
            {
                throw new InvalidOperationException("Cannot write canonical Turtle: blank nodes that can reach themselves");
            }

            // from the innermost level outwards, without recursion: nesting may be deeper than the stack
            var content = new Dictionary<RdfTerm, string>();
            for (var i = levels.Count - 1; i >= 0; i--)
            {
                foreach (var b in levels[i]) content[b] = Content(b, outgoing, content);
            }

            foreach (var level in levels)
            {
                var byKey = new Dictionary<string, List<RdfTerm>>(StringComparer.Ordinal);
                foreach (var b in level)
                {
                    var key = incoming.TryGetValue(b, out var i)
                        ? Sha256(Term(i.Subject, names) + " " + Iri(i.Predicate.Value) + " " + content[b])
                        : content[b];
                    if (!byKey.TryGetValue(key, out var group)) byKey[key] = group = new List<RdfTerm>();
                    group.Add(b);
                }
                foreach (var entry in byKey)
                {
                    for (var n = 0; n < entry.Value.Count; n++)
                    {
                        names[entry.Value[n]] = "b" + entry.Key.Substring(0, 16) + (n == 0 ? "" : "_" + (n + 1).ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
            return names;
        }

        /// <summary>The content hash of a blank node, once those of the blank nodes below it are known.</summary>
        private static string Content(RdfTerm b, Dictionary<RdfTerm, List<RdfTriple>> outgoing, Dictionary<RdfTerm, string> content)
        {
            var lines = new List<string>();
            if (outgoing.TryGetValue(b, out var list))
            {
                foreach (var s in list)
                {
                    var o = s.Object;
                    var obj = o.IsBlankNode ? "_:" + content[o] : Term(o, null);
                    lines.Add(Iri(s.Predicate.Value) + " " + obj + "\n");
                }
            }
            lines.Sort(string.CompareOrdinal);
            return Sha256(string.Concat(lines));
        }

        // ---------------------------------------------------------------- terms

        /// <summary>The full form of a term, as in the sort key.</summary>
        private static string Term(RdfTerm t, Dictionary<RdfTerm, string>? names)
        {
            switch (t.Kind)
            {
                case TermKind.BlankNode: return "_:" + names![t];
                case TermKind.Iri: return Iri(t.Value);
                default: return Literal(t, null);
            }
        }

        private static string ShortTerm(RdfTerm t, Dictionary<RdfTerm, string> names, List<KeyValuePair<string, string>> prefixes)
        {
            switch (t.Kind)
            {
                case TermKind.BlankNode: return "_:" + names[t];
                case TermKind.Iri: return ShortIri(t.Value, prefixes);
                default: return Literal(t, prefixes);
            }
        }

        private static string ShortIri(string iri, List<KeyValuePair<string, string>> prefixes)
        {
            string? bestName = null;
            var bestNs = "";
            foreach (var p in prefixes)
            {
                var ns = p.Value;
                if (ns.Length > bestNs.Length && iri.StartsWith(ns, StringComparison.Ordinal) && Local.IsMatch(iri.Substring(ns.Length)))
                {
                    bestName = p.Key;
                    bestNs = ns;
                }
            }
            return bestName == null ? Iri(iri) : bestName + ":" + iri.Substring(bestNs.Length);
        }

        private static string Iri(string iri)
        {
            var out_ = new StringBuilder(iri.Length + 2).Append('<');
            for (var i = 0; i < iri.Length; i++)
            {
                var c = iri[i];
                if (c <= 0x20 || "<>\"{}|^`\\".IndexOf(c) >= 0) out_.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                else i = AppendChar(out_, iri, i);
            }
            return out_.Append('>').ToString();
        }

        private static string Literal(RdfTerm literal, List<KeyValuePair<string, string>>? prefixes)
        {
            var out_ = new StringBuilder().Append('"');
            var text = literal.Value;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                switch (c)
                {
                    case '\b': out_.Append("\\b"); break;
                    case '\t': out_.Append("\\t"); break;
                    case '\n': out_.Append("\\n"); break;
                    case '\f': out_.Append("\\f"); break;
                    case '\r': out_.Append("\\r"); break;
                    case '"': out_.Append("\\\""); break;
                    case '\\': out_.Append("\\\\"); break;
                    default:
                        if (c < 0x20 || c == 0x7F) out_.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                        else i = AppendChar(out_, text, i);
                        break;
                }
            }
            out_.Append('"');
            if (literal.Language.Length > 0)
            {
                if (!TurtleLanguage.IsMatch(literal.Language))
                {
                    throw new InvalidOperationException(
                        $"Cannot write canonical Turtle: the language tag \"{literal.Language}\" cannot be written in Turtle");
                }
                out_.Append('@').Append(literal.Language);
            }
            else if (literal.Datatype.Length > 0 && literal.Datatype != RdfTerm.XsdString)
            {
                out_.Append("^^").Append(prefixes == null ? Iri(literal.Datatype) : ShortIri(literal.Datatype, prefixes));
            }
            return out_.ToString();
        }

        /// <summary>
        /// Appends the character at <paramref name="i"/>, a surrogate pair as a whole, and an unpaired surrogate (possible
        /// in text from JSON-LD) as U+FFFD; returns the index of the last char used.
        /// </summary>
        private static int AppendChar(StringBuilder out_, string text, int i)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                out_.Append(c).Append(text[i + 1]);
                return i + 1;
            }
            out_.Append(char.IsSurrogate(c) ? '\uFFFD' : c);
            return i;
        }

        /// <summary>The namespace all process models share, or null.</summary>
        private static string? SharedNamespace(IEnumerable<string> processModelIris)
        {
            string? shared = null;
            foreach (var iri in processModelIris)
            {
                var cut = iri.LastIndexOf('#');
                if (cut < 0) cut = iri.LastIndexOf('/');
                if (cut < 0) return null;
                var ns = iri.Substring(0, cut + 1);
                if (shared != null && shared != ns) return null;
                shared = ns;
            }
            return shared;
        }
    }
}
