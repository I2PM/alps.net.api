using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using VDS.RDF;
using VDS.RDF.JsonLd;
using VDS.RDF.Parsing;

namespace Alps.Api.Internal
{
    /// <summary>
    /// Reading the four RDF formats with dotNetRDF's parsers. The parsed statements are copied into terms that keep
    /// IRIs as strings (<see cref="Uri.OriginalString"/>), so nothing depends on dotNetRDF's graph afterwards.
    /// </summary>
    internal static class RdfParsers
    {
        /// <summary>
        /// Parses text in a format into statements. Throws the parser's exception. JSON-LD that refers to an external
        /// context is refused unless <paramref name="remoteContexts"/>.
        /// </summary>
        public static List<RdfTriple> Parse(string text, RdfFormat format, string baseIri, bool remoteContexts = false)
        {
            var result = new List<RdfTriple>();
            var converter = new Converter();
            if (format == RdfFormat.JsonLd)
            {
                converter.Languages = LanguageTags.ForJsonLd(ref text);
                var store = new TripleStore();
                var options = new JsonLdProcessorOptions { Base = new Uri(baseIri) };
                Uri? refused = null;
                if (!remoteContexts)
                {
                    options.DocumentLoader = (address, _) =>
                    {
                        refused = address;
                        throw new FormatException("external contexts are not loaded");
                    };
                }
                try
                {
                    // dotNetRDF needs about 0.5 MB of stack for the deepest nesting allowed
                    var json = text;
                    OwnThread.Run("JSON-LD", 8 * 1024 * 1024, () =>
                    {
                        new JsonLdParser(options).Load(store, new StringReader(json));
                        return true;
                    });
                }
                catch (Exception e) when (refused != null)
                {
                    throw new FormatException($"it refers to the external context <{refused.OriginalString}>, which is only"
                        + " loaded with LoadOptions.AllowRemoteContexts", e);
                }
                // as Java: only the default graph (named graphs are ignored)
                foreach (var graph in store.Graphs)
                {
                    if (graph.Name != null) continue;
                    foreach (var t in graph.Triples) result.Add(converter.Triple(t));
                }
                return result;
            }
            // any language tag, as Jena reads it (dotNetRDF refuses tags that are not well-formed BCP 47)
            var factory = new NodeFactory(new NodeFactoryOptions { ValidateLanguageSpecifiers = false });
            var g = new Graph(null, factory) { BaseUri = new Uri(baseIri) };
            IRdfReader reader = format switch
            {
                RdfFormat.Turtle => new TurtleParser(TurtleSyntax.W3C, false),
                RdfFormat.NTriples => new NTriplesParser(NTriplesSyntax.Rdf11),
                _ => new RdfXmlParser(),
            };
            // RDF/XML: rdf:XMLLiteral values as Jena writes them (see XmlLiterals)
            var parsed = text;
            if (format == RdfFormat.RdfXml)
            {
                RequireWellFormed(text);
                converter.XmlLiterals = XmlLiterals.Prepare(ref parsed);
                parsed = WithPlainText(parsed);
            }
            reader.Load(g, new StringReader(parsed));
            // Turtle and RDF/XML: IRIs as written and resolved, not as System.Uri normalizes them
            if (format != RdfFormat.NTriples) converter.Iris = RawIris.Of(text, format, baseIri);
            converter.Languages = LanguageTags.Of(text, format);
            foreach (var t in g.Triples) result.Add(converter.Triple(t));
            return result;
        }

        /// <summary>Reads the XML to its end, which dotNetRDF does not: it ignores what follows the root element.</summary>
        private static void RequireWellFormed(string text)
        {
            var start = Internal.Text.StartsWithBom(text) ? text.Substring(1) : text;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(start), settings);
            while (reader.Read())
            {
            }
        }

        /// <summary>
        /// RDF/XML without CDATA sections, comments and processing instructions: dotNetRDF refuses a value that consists of
        /// several parts, such as <c>a&lt;![CDATA[b]]&gt;c</c>. The line breaks of what is left out move into the next tag,
        /// so that line numbers stay.
        /// </summary>
        private static string WithPlainText(string text)
        {
            var i = DocumentLimits.AfterProlog(text);
            if (text.IndexOf("<!", i, StringComparison.Ordinal) < 0 && text.IndexOf("<?", i, StringComparison.Ordinal) < 0) return text;
            var out_ = new StringBuilder(text.Length).Append(text, 0, i);
            var lines = 0;
            var afterTag = false;
            while (i < text.Length)
            {
                var end = text[i] == '<' ? DocumentLimits.MarkupEnd(text, i, out var isTag) : text.IndexOf('<', i);
                if (end < 0) end = text.Length;
                if (text[i] != '<')
                {
                    out_.Append(text, i, end - i);
                }
                else if (DocumentLimits.At(text, i, "<![CDATA["))
                {
                    // dotNetRDF drops a value of white space only, but not from a CDATA section
                    var keep = afterTag && DocumentLimits.At(text, end, "</") && string.IsNullOrWhiteSpace(text.Substring(i + 9, end - i - 12));
                    if (keep) out_.Append(text, i, end - i);
                    for (var k = i + 9; !keep && k < end - 3; k++)
                    {
                        switch (text[k])
                        {
                            case '&': out_.Append("&amp;"); break;
                            case '<': out_.Append("&lt;"); break;
                            case '>': out_.Append("&gt;"); break;
                            default: out_.Append(text[k]); break;
                        }
                    }
                }
                else if (DocumentLimits.At(text, i, "<!") || DocumentLimits.At(text, i, "<?"))
                {
                    for (var k = i; k < end; k++)
                    {
                        if (text[k] == '\n') lines++;
                    }
                }
                else
                {
                    var close = text[end - 2] == '/' ? end - 2 : end - 1;
                    out_.Append(text, i, close - i).Append('\n', lines).Append(text, close, end - close);
                    lines = 0;
                }
                afterTag = text[i] == '<' && text[end - 1] == '>' && !DocumentLimits.At(text, i, "<!") && !DocumentLimits.At(text, i, "<?");
                i = end;
            }
            return out_.ToString();
        }

        /// <summary>
        /// Turtle and N-Triples by extension; otherwise the content decides ('&lt;' RDF/XML, '[' or '{' JSON-LD).
        /// </summary>
        public static RdfFormat? DetectFormat(string text, RdfFormat? byName)
        {
            if (byName == RdfFormat.Turtle || byName == RdfFormat.NTriples) return byName;
            var start = Internal.Text.StartsWithBom(text) ? text.Substring(1) : text;
            var n = Math.Min(start.Length, 4096);
            for (var i = 0; i < n; i++)
            {
                var c = start[i];
                if (c == '\0' || c == (char)0xFFFE || Text.IsJsWhitespace(c)) continue;
                if (c == '<') return RdfFormat.RdfXml;
                if (c == '[' || c == '{') return RdfFormat.JsonLd;
                break;
            }
            return byName;
        }

        private sealed class Converter
        {
            private readonly Dictionary<INode, RdfTerm> cache = new Dictionary<INode, RdfTerm>();

            public RawIris? Iris { get; set; }

            public LanguageTags? Languages { get; set; }

            public XmlLiterals? XmlLiterals { get; set; }

            private string Iri(Uri uri) => Iris?.Restore(uri.OriginalString) ?? uri.OriginalString;

            public RdfTriple Triple(Triple t) => new RdfTriple(Term(t.Subject), Term(t.Predicate), Term(t.Object));

            private RdfTerm Term(INode node)
            {
                if (cache.TryGetValue(node, out var term)) return term;
                switch (node)
                {
                    case IUriNode u:
                        term = RdfTerm.Iri(Iri(u.Uri));
                        break;
                    case IBlankNode b:
                        term = RdfTerm.BlankNode(b.InternalID);
                        break;
                    case ILiteralNode l:
                        term = !string.IsNullOrEmpty(l.Language)
                            ? RdfTerm.LangLiteral(l.Value, Languages?.Restore(l.Language) ?? LanguageTags.Format(l.Language))
                            : RdfTerm.Literal(XmlLiteralValue(l) ?? l.Value, l.DataType == null ? null : Iri(l.DataType));
                        break;
                    default:
                        throw new UnreadableDocumentException($"Unsupported RDF node: {node}");
                }
                cache[node] = term;
                return term;
            }

            private string? XmlLiteralValue(ILiteralNode l) =>
                XmlLiterals != null && l.DataType?.OriginalString == XmlLiterals.XmlLiteralType ? XmlLiterals.Restore(l.Value) : null;
        }
    }
}
