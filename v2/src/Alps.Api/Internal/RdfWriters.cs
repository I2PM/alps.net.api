using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Alps.Api.Internal
{
    /// <summary>
    /// Writing the four RDF formats. The writers are the library's own, so that IRIs and literals are written exactly
    /// as the document holds them, and the output is the same on every run (subjects sorted by IRI).
    /// </summary>
    internal static class RdfWriters
    {
        private const string RdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        private static readonly Regex Urn = new Regex(
            "^urn:(?![xX]-)[A-Za-z0-9][A-Za-z0-9-]{0,30}[A-Za-z0-9]:[^?#]+(?:\\?[+=][^#]*)?(?:#.*)?\\z", RegexOptions.Singleline);
        private static readonly Regex HttpAuthority = new Regex("^https?://(?:[^@/?#]*@)?([^:/?#@]+|\\[[^\\]]*\\])(?::([0-9]*))?(?:[/?#]|\\z)");

        /// <summary>
        /// Whether Jena's RDF/XML writer takes an IRI as a namespace (its scheme-specific checks of IRI3986, as far as
        /// they concern namespaces: http, https, urn and file in lower case; http(s) with a host; urn with a
        /// namespace identifier of 2-32 characters, not starting with "x-", and a non-empty specific string).
        /// </summary>
        internal static bool IsRdfNamespace(string ns)
        {
            var colon = ns.IndexOf(':');
            if (colon <= 0) return false;
            var scheme = ns.Substring(0, colon);
            switch (scheme.ToLowerInvariant())
            {
                case "http":
                case "https":
                    return scheme == scheme.ToLowerInvariant() && HttpAuthority.IsMatch(ns);
                case "urn":
                    return Urn.IsMatch(ns);
                case "file":
                    return scheme == "file";
                default:
                    return true;
            }
        }
        private static readonly Regex TurtleLocal = new Regex("^[A-Za-z_][A-Za-z0-9_-]*\\z");

        /// <summary>Writes a graph in a format.</summary>
        public static string Write(PassGraph graph, RdfFormat format, IReadOnlyList<KeyValuePair<string, string>> prefixes)
        {
            var triples = Sorted(graph.Triples);
            var blanks = new BlankLabels();
            switch (format)
            {
                case RdfFormat.NTriples:
                    return NTriples(triples, blanks);
                case RdfFormat.Turtle:
                    return Turtle(triples, prefixes, blanks);
                case RdfFormat.JsonLd:
                    return JsonLd(triples, blanks);
                default:
                    return RdfXml(triples, prefixes, blanks);
            }
        }

        /// <summary>A term in N-Triples syntax.</summary>
        public static string Term(RdfTerm t) => Term(t, null);

        private static string Term(RdfTerm t, BlankLabels? blanks)
        {
            switch (t.Kind)
            {
                case TermKind.Iri:
                    return "<" + t.Value + ">";
                case TermKind.BlankNode:
                    return "_:" + (blanks == null ? t.Value : blanks.Label(t));
                default:
                    var s = "\"" + EscapeString(t.Value) + "\"";
                    if (t.Language.Length > 0) return s + "@" + t.Language;
                    return t.Datatype == RdfTerm.XsdString ? s : s + "^^<" + t.Datatype + ">";
            }
        }

        private static string EscapeString(string value)
        {
            var sb = new StringBuilder(value.Length + 2);
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == 0x7f) sb.Append("\\u").Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private sealed class BlankLabels
        {
            private readonly Dictionary<string, string> labels = new Dictionary<string, string>(StringComparer.Ordinal);

            public string Label(RdfTerm blank)
            {
                if (!labels.TryGetValue(blank.Value, out var label)) labels[blank.Value] = label = "b" + labels.Count;
                return label;
            }
        }

        private static string Key(RdfTerm t) => (t.IsBlankNode ? "_:" : "") + t.Value;

        private static List<RdfTriple> Sorted(IEnumerable<RdfTriple> triples) => triples
            .OrderBy(t => Key(t.Subject), StringComparer.Ordinal)
            .ThenBy(t => t.Predicate.Value, StringComparer.Ordinal)
            .ThenBy(t => Key(t.Object), StringComparer.Ordinal)
            .ThenBy(t => t.Object.Datatype, StringComparer.Ordinal)
            .ThenBy(t => t.Object.Language, StringComparer.Ordinal)
            .ToList();

        // ---------------------------------------------------------------- N-Triples

        private static string NTriples(List<RdfTriple> triples, BlankLabels blanks)
        {
            var sb = new StringBuilder();
            foreach (var t in triples)
            {
                sb.Append(Term(t.Subject, blanks)).Append(' ').Append(Term(t.Predicate, blanks)).Append(' ')
                    .Append(Term(t.Object, blanks)).Append(" .\n");
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- Turtle

        private static string Turtle(List<RdfTriple> triples, IReadOnlyList<KeyValuePair<string, string>> prefixes, BlankLabels blanks)
        {
            var sb = new StringBuilder();
            foreach (var p in prefixes) sb.Append("@prefix ").Append(p.Key).Append(": <").Append(p.Value).Append("> .\n");
            string Name(RdfTerm t)
            {
                if (t.IsBlankNode) return "_:" + blanks.Label(t);
                if (t.IsIri)
                {
                    foreach (var p in prefixes)
                    {
                        if (t.Value.Length > p.Value.Length && t.Value.StartsWith(p.Value, StringComparison.Ordinal)
                            && TurtleLocal.IsMatch(t.Value.Substring(p.Value.Length)))
                        {
                            return p.Key + ":" + t.Value.Substring(p.Value.Length);
                        }
                    }
                    return "<" + t.Value + ">";
                }
                var s = "\"" + EscapeString(t.Value) + "\"";
                if (t.Language.Length > 0) return s + "@" + t.Language;
                return t.Datatype == RdfTerm.XsdString ? s : s + "^^" + Name(RdfTerm.Iri(t.Datatype));
            }
            RdfTerm? subject = null;
            foreach (var t in triples)
            {
                if (!t.Subject.Equals(subject))
                {
                    if (subject != null) sb.Append(" .\n");
                    sb.Append('\n').Append(Name(t.Subject)).Append('\n');
                    subject = t.Subject;
                }
                else
                {
                    sb.Append(" ;\n");
                }
                var predicate = t.Predicate.Value == Hierarchy.RdfType ? "a" : Name(t.Predicate);
                sb.Append("    ").Append(predicate).Append(' ').Append(Name(t.Object));
            }
            if (subject != null) sb.Append(" .\n");
            return sb.ToString();
        }

        // ---------------------------------------------------------------- JSON-LD

        /// <summary>Expanded JSON-LD, one node object per subject, as jsonld's fromRDF writes it.</summary>
        private static string JsonLd(List<RdfTriple> triples, BlankLabels blanks)
        {
            string Id(RdfTerm t) => t.IsBlankNode ? "_:" + blanks.Label(t) : t.Value;
            var sb = new StringBuilder("[");
            var first = true;
            foreach (var group in triples.GroupBy(t => t.Subject))
            {
                sb.Append(first ? "\n" : ",\n");
                first = false;
                sb.Append("  {\n    \"@id\": ").Append(JsonText.Quote(Id(group.Key)));
                var types = group.Where(t => t.Predicate.Value == Hierarchy.RdfType && !t.Object.IsLiteral).ToList();
                if (types.Count > 0)
                {
                    sb.Append(",\n    \"@type\": [");
                    sb.Append(string.Join(",", types.Select(t => "\n      " + JsonText.Quote(Id(t.Object)))));
                    sb.Append("\n    ]");
                }
                foreach (var byPredicate in group.Where(t => !types.Contains(t)).GroupBy(t => t.Predicate.Value))
                {
                    sb.Append(",\n    ").Append(JsonText.Quote(byPredicate.Key)).Append(": [");
                    var firstValue = true;
                    foreach (var t in byPredicate)
                    {
                        sb.Append(firstValue ? "\n      {\n" : ",\n      {\n");
                        firstValue = false;
                        var o = t.Object;
                        if (!o.IsLiteral)
                        {
                            sb.Append("        \"@id\": ").Append(JsonText.Quote(Id(o)));
                        }
                        else
                        {
                            sb.Append("        \"@value\": ").Append(JsonText.Quote(o.Value));
                            if (o.Language.Length > 0) sb.Append(",\n        \"@language\": ").Append(JsonText.Quote(o.Language));
                            else if (o.Datatype != RdfTerm.XsdString) sb.Append(",\n        \"@type\": ").Append(JsonText.Quote(o.Datatype));
                        }
                        sb.Append("\n      }");
                    }
                    sb.Append("\n    ]");
                }
                sb.Append("\n  }");
            }
            sb.Append(first ? "]\n" : "\n]\n");
            return sb.ToString();
        }

        // ---------------------------------------------------------------- RDF/XML

        /// <summary>A plain RDF/XML serialization: one rdf:Description per subject, properties as elements.</summary>
        private static string RdfXml(List<RdfTriple> triples, IReadOnlyList<KeyValuePair<string, string>> prefixes, BlankLabels blanks)
        {
            var namespaces = new Dictionary<string, string>(StringComparer.Ordinal) { [RdfNs] = "rdf" };
            var order = new List<string> { RdfNs };
            foreach (var p in prefixes)
            {
                if (p.Key.Length > 0 && !namespaces.ContainsKey(p.Value))
                {
                    namespaces[p.Value] = p.Key;
                    order.Add(p.Value);
                }
            }
            (string, string) QName(string iri)
            {
                // split as Jena's RDF/XML writer does; refused where Jena refuses (the text could not be read back)
                var cut = Text.JenaSplit(iri);
                var ns = iri.Substring(0, cut);
                var local = iri.Substring(cut);
                if (local.Length == 0)
                {
                    throw new InvalidOperationException(
                        $"Could not write the document as RDF_XML: the property <{iri}> does not end in an XML name");
                }
                if (!namespaces.TryGetValue(ns, out var prefix))
                {
                    namespaces[ns] = prefix = "ns" + namespaces.Count;
                    order.Add(ns);
                }
                return (prefix, local);
            }
            // as Jena: the namespaces of all properties are checked before any local name
            var properties = triples.Select(t => t.Predicate.Value).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
            foreach (var p in properties)
            {
                var ns = p.Substring(0, Text.JenaSplit(p));
                if (!IsRdfNamespace(ns)) throw new InvalidOperationException($"Could not write the document as RDF_XML: Not an RDF IRI: <{ns}>");
            }
            // as Jena: a character XML 1.0 does not allow cannot be written (tab, LF and CR can)
            foreach (var t in triples)
            {
                foreach (var term in new[] { t.Subject, t.Predicate, t.Object })
                {
                    if (term.IsBlankNode) continue;
                    foreach (var text in new[] { term.Value, term.Datatype })
                    {
                        foreach (var c in text)
                        {
                            if ((c < 0x20 && c != '\t' && c != '\n' && c != '\r') || c == '\uFFFE' || c == '\uFFFF')
                            {
                                throw new InvalidOperationException(
                                    $"Could not write the document as RDF_XML: cannot encode (char) {c} in context XML");
                            }
                        }
                    }
                }
            }
            var body = new StringBuilder();
            foreach (var group in triples.GroupBy(t => t.Subject))
            {
                var about = group.Key.IsBlankNode ? $"rdf:nodeID=\"{Esc(blanks.Label(group.Key))}\"" : $"rdf:about=\"{Esc(group.Key.Value)}\"";
                body.Append("  <rdf:Description ").Append(about).Append(">\n");
                foreach (var q in group)
                {
                    var (prefix, local) = QName(q.Predicate.Value);
                    var name = prefix + ":" + local;
                    var o = q.Object;
                    if (o.IsIri) body.Append($"    <{name} rdf:resource=\"{Esc(o.Value)}\"/>\n");
                    else if (o.IsBlankNode) body.Append($"    <{name} rdf:nodeID=\"{Esc(blanks.Label(o))}\"/>\n");
                    else
                    {
                        var attrs = o.Language.Length > 0 ? $" xml:lang=\"{Esc(o.Language)}\""
                            : o.Datatype != RdfTerm.XsdString ? $" rdf:datatype=\"{Esc(o.Datatype)}\"" : "";
                        body.Append($"    <{name}{attrs}>{Esc(o.Value)}</{name}>\n");
                    }
                }
                body.Append("  </rdf:Description>\n");
            }
            var decls = string.Join("\n", order.Select(ns => $"    xmlns:{namespaces[ns]}=\"{Esc(ns)}\""));
            return $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<rdf:RDF\n{decls}>\n{body}</rdf:RDF>\n";
        }

        private static string Esc(string s) =>
            s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("\r", "&#13;");
    }
}
