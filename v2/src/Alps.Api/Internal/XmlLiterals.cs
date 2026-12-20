using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace Alps.Api.Internal
{
    /// <summary>
    /// The values of <c>rdf:parseType="Literal"</c> property elements in RDF/XML (rdf:XMLLiteral) as Jena writes them,
    /// so that the lexical form is the reference's (dotNetRDF writes them differently: without whitespace, with
    /// <c>xmlns=""</c>). Jena's form: the element's content as written, with entities and CDATA sections resolved,
    /// line ends normalized; empty elements written with an end tag; on each element the namespace declarations
    /// it uses (its own prefix or the default namespace, its attributes' prefixes, <c>xml</c> included) and an
    /// output ancestor did not declare already, the default first, then by prefix, an empty default namespace never
    /// written; attributes sorted by qualified name; <c>&amp; &lt; &gt;</c> escaped in text, <c>&amp; &lt; "</c> in
    /// attribute values; comments as written; processing instructions as <c>&lt;?target data?&gt;</c> with one space.
    /// </summary>
    /// <remarks>
    /// The text given to dotNetRDF gets a placeholder in place of each such content (followed by the content's line
    /// breaks, so that line numbers stay); <see cref="Restore"/> gives the value for a parsed placeholder.
    /// </remarks>
    internal sealed class XmlLiterals
    {
        private const string RdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        private const string XmlnsNs = "http://www.w3.org/2000/xmlns/";
        internal const string XmlLiteralType = RdfNs + "XMLLiteral";
        private const string Marker = "alps-xml-literal-6c1f0e2a-";

        private readonly List<string> values;

        private XmlLiterals(List<string> values) => this.values = values;

        /// <summary>
        /// The text with placeholders, and the values; null (and the text unchanged) if the text has no XML literals
        /// or cannot be read here (dotNetRDF then reads and reports it).
        /// </summary>
        public static XmlLiterals? Prepare(ref string text)
        {
            if (text.IndexOf("Literal", StringComparison.Ordinal) < 0) return null;
            var start = Text.StartsWithBom(text) ? 1 : 0;
            List<(int From, int To)> ranges;
            List<string> values;
            try
            {
                if (!Scan(text, start, out ranges, out values)) return null;
            }
            catch (XmlException)
            {
                return null;
            }
            if (ranges.Count == 0) return null;
            var sb = new StringBuilder(text.Length);
            var at = 0;
            for (var i = 0; i < ranges.Count; i++)
            {
                var (from, to) = ranges[i];
                sb.Append(text, at, from - at).Append(Marker).Append(i).Append('.');
                for (var k = from; k < to; k++)
                {
                    var c = text[k];
                    if (c == '\n' || (c == '\r' && (k + 1 >= to || text[k + 1] != '\n'))) sb.Append('\n');
                }
                at = to;
            }
            sb.Append(text, at, text.Length - at);
            text = sb.ToString();
            return new XmlLiterals(values);
        }

        /// <summary>Jena's value for a parsed rdf:XMLLiteral, if it is one of the placeholders; else null.</summary>
        public string? Restore(string value)
        {
            if (!value.StartsWith(Marker, StringComparison.Ordinal)) return null;
            var dot = value.IndexOf('.', Marker.Length);
            if (dot < 0 || !int.TryParse(value.Substring(Marker.Length, dot - Marker.Length), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var index) || index >= values.Count) return null;
            return value.Substring(dot + 1).Trim().Length == 0 ? values[index] : null;
        }

        // ---------------------------------------------------------------- scanning

        private static bool Scan(string text, int start, out List<(int From, int To)> ranges, out List<string> values)
        {
            ranges = new List<(int, int)>();
            values = new List<string>();
            var lineStarts = LineStarts(text, start);
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse,
                XmlResolver = null,
                IgnoreComments = false,
                IgnoreProcessingInstructions = false,
                IgnoreWhitespace = false,
            };
            using var reader = XmlReader.Create(new StringReader(start > 0 ? text.Substring(start) : text), settings);
            var info = (IXmlLineInfo)reader;
            if (!info.HasLineInfo()) return false;
            int Offset(int line, int position) => line - 1 < lineStarts.Count ? lineStarts[line - 1] + position - 1 : -1;

            // the RDF/XML element structure: the root (rdf:RDF or a node element), node and property elements
            // alternate; only property elements can have rdf:parseType
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (reader.GetAttribute("parseType", RdfNs) != "Literal") continue;
                if (reader.IsEmptyElement) continue; // an empty literal: the same in dotNetRDF
                var name = reader.Name;
                var nameAt = Offset(info.LineNumber, info.LinePosition);
                if (nameAt < 0 || string.CompareOrdinal(text, nameAt, name, 0, name.Length) != 0) return false;
                var contentFrom = EndOfStartTag(text, nameAt + name.Length);
                if (contentFrom < 0) return false;
                var depth = reader.Depth;
                var value = new StringBuilder();
                var rendered = new List<Dictionary<string, string>> { new Dictionary<string, string>(StringComparer.Ordinal) };
                while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
                {
                    Write(reader, value, rendered);
                }
                if (reader.NodeType != XmlNodeType.EndElement) return false;
                var endAt = Offset(info.LineNumber, info.LinePosition) - 2;
                if (endAt < contentFrom || string.CompareOrdinal(text, endAt, "</" + name, 0, name.Length + 2) != 0) return false;
                ranges.Add((contentFrom, endAt));
                values.Add(value.ToString());
            }
            return true;
        }

        private static void Write(XmlReader reader, StringBuilder out_, List<Dictionary<string, string>> rendered)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    var empty = reader.IsEmptyElement;
                    var name = reader.Name;
                    var scope = new Dictionary<string, string>(rendered[rendered.Count - 1], StringComparer.Ordinal);
                    var used = new SortedDictionary<string, string>(StringComparer.Ordinal) { [reader.Prefix] = reader.NamespaceURI };
                    var attributes = new List<(string Name, string Value)>();
                    while (reader.MoveToNextAttribute())
                    {
                        if (reader.NamespaceURI == XmlnsNs) continue;
                        attributes.Add((reader.Name, reader.Value));
                        if (reader.Prefix.Length > 0) used[reader.Prefix] = reader.NamespaceURI;
                    }
                    reader.MoveToElement();
                    out_.Append('<').Append(name);
                    foreach (var u in used)
                    {
                        scope.TryGetValue(u.Key, out var known);
                        if (string.Equals(known ?? "", u.Value, StringComparison.Ordinal)) continue;
                        scope[u.Key] = u.Value;
                        if (u.Value.Length == 0) continue;
                        out_.Append(" xmlns").Append(u.Key.Length > 0 ? ":" + u.Key : "").Append("=\"").Append(u.Value).Append('"');
                    }
                    foreach (var a in attributes.OrderBy(a => a.Name, StringComparer.Ordinal))
                    {
                        out_.Append(' ').Append(a.Name).Append("=\"");
                        foreach (var c in a.Value)
                        {
                            switch (c)
                            {
                                case '&': out_.Append("&amp;"); break;
                                case '<': out_.Append("&lt;"); break;
                                case '"': out_.Append("&quot;"); break;
                                default: out_.Append(c); break;
                            }
                        }
                        out_.Append('"');
                    }
                    out_.Append('>');
                    if (empty) out_.Append("</").Append(name).Append('>');
                    else rendered.Add(scope);
                    break;
                case XmlNodeType.EndElement:
                    out_.Append("</").Append(reader.Name).Append('>');
                    rendered.RemoveAt(rendered.Count - 1);
                    break;
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    foreach (var c in reader.Value)
                    {
                        switch (c)
                        {
                            case '&': out_.Append("&amp;"); break;
                            case '<': out_.Append("&lt;"); break;
                            case '>': out_.Append("&gt;"); break;
                            default: out_.Append(c); break;
                        }
                    }
                    break;
                case XmlNodeType.Comment:
                    out_.Append("<!--").Append(reader.Value).Append("-->");
                    break;
                case XmlNodeType.ProcessingInstruction:
                    out_.Append("<?").Append(reader.Name).Append(' ').Append(reader.Value).Append("?>");
                    break;
            }
        }

        /// <summary>Offsets where lines start, as XML counts lines (CR LF, CR and LF end a line).</summary>
        private static List<int> LineStarts(string text, int start)
        {
            var starts = new List<int> { start };
            for (var i = start; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    starts.Add(i + 1);
                }
                else if (c == '\n')
                {
                    starts.Add(i + 1);
                }
            }
            return starts;
        }

        /// <summary>The offset after the '&gt;' that ends a start tag whose name ends at <paramref name="from"/>; -1 if none.</summary>
        private static int EndOfStartTag(string text, int from)
        {
            char quote = '\0';
            for (var i = from; i < text.Length; i++)
            {
                var c = text[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                }
                else if (c == '"' || c == '\'')
                {
                    quote = c;
                }
                else if (c == '>')
                {
                    return i + 1;
                }
            }
            return -1;
        }
    }
}
