using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Alps.Api.Internal
{
    /// <summary>
    /// The lines of invalid literals as the reference (alps.java.api on Apache Jena) names them, from a light scan of
    /// the text (port of alps.rust.api's turtle_scan and literal_lines). Turtle: the line where the (first) literal
    /// starts, as the parser reads it. RDF/XML: the line where the element of the (first) literal is closed. Other
    /// formats: none (the line is then searched in the text). Values the scan cannot place are left out, and a scan
    /// that cannot make sense of the text gives none: loading never fails because of it.
    /// </summary>
    internal static class LiteralLines
    {
        /// <summary>The line of each invalid literal value the scan can place.</summary>
        public static Dictionary<string, int> Find(RdfFormat format, string? text, IEnumerable<RdfTriple> triples)
        {
            var lines = new Dictionary<string, int>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text)) return lines;
            try
            {
                if (format == RdfFormat.Turtle)
                {
                    var invalid = new HashSet<string>(triples.Where(q => q.Object.IsLiteral && !LiteralCheck.IsValid(q.Object))
                        .Select(q => q.Object.Value), StringComparer.Ordinal);
                    if (invalid.Count == 0) return lines;
                    var tokens = TurtleScan.Scan(text!);
                    if (tokens == null) return lines;
                    foreach (var token in tokens)
                    {
                        if (token.Typed && invalid.Contains(token.Value) && !lines.ContainsKey(token.Value)) lines[token.Value] = token.Line;
                    }
                }
                else if (format == RdfFormat.RdfXml)
                {
                    if (!triples.Any(q => q.Object.IsLiteral && !LiteralCheck.IsValid(q.Object))) return lines;
                    var literals = RdfXmlScan.Scan(text!);
                    if (literals == null) return lines;
                    foreach (var literal in literals)
                    {
                        if (!lines.ContainsKey(literal.Value) && !LiteralCheck.IsValid(RdfTerm.Literal(literal.Value, literal.Datatype)))
                        {
                            lines[literal.Value] = literal.Line;
                        }
                    }
                }
            }
            catch (Exception)
            {
                lines.Clear(); // the scan is only a help: the text search is the fallback
            }
            return lines;
        }
    }

    /// <summary>A string literal of Turtle text: the line it starts on, its value (escapes resolved), whether a datatype follows.</summary>
    internal sealed class StringToken
    {
        public StringToken(int line, string value, bool typed)
        {
            Line = line;
            Value = value;
            Typed = typed;
        }

        public int Line { get; }
        public string Value { get; }
        public bool Typed { get; }
    }

    /// <summary>A light token scan of Turtle text for its string literals (comments and IRIs are skipped).</summary>
    internal static class TurtleScan
    {
        /// <summary>The string literals in the order of the text; null if the text cannot be scanned.</summary>
        public static List<StringToken>? Scan(string text)
        {
            var tokens = new List<StringToken>();
            var line = 1;
            var i = 0;
            var n = text.Length;
            while (i < n)
            {
                var c = text[i];
                if (c == '\n')
                {
                    line++;
                    i++;
                }
                else if (c == '#')
                {
                    while (i < n && text[i] != '\n') i++;
                }
                else if (c == '<')
                {
                    if (i + 1 < n && text[i + 1] == '<')
                    {
                        i += 2; // a triple term or quoted triple, not an IRI
                        continue;
                    }
                    i++;
                    while (i < n && text[i] != '>')
                    {
                        if (text[i] == '\n') return null; // not an IRI as Jena reads it
                        i++;
                    }
                    if (i >= n) return null;
                    i++;
                }
                else if (c == '"' || c == '\'')
                {
                    var startLine = line;
                    var q = c;
                    var isLong = i + 2 < n && text[i + 1] == q && text[i + 2] == q;
                    i += isLong ? 3 : 1;
                    var value = new StringBuilder();
                    while (true)
                    {
                        if (i >= n) return null;
                        var d = text[i];
                        if (d == '\\')
                        {
                            var length = Escape(text, i, value);
                            i += length;
                            continue;
                        }
                        if (d == q && (!isLong || (i + 2 < n && text[i + 1] == q && text[i + 2] == q)))
                        {
                            i += isLong ? 3 : 1;
                            break;
                        }
                        if (d == '\n' || d == '\r')
                        {
                            if (!isLong) return null;
                            if (d == '\n') line++;
                        }
                        value.Append(d);
                        i++;
                    }
                    // a long string may end in further quotes that belong to it ("""a"""" is a"): rare, ignored
                    var k = i;
                    while (k < n && (text[k] == ' ' || text[k] == '\t' || text[k] == '\r' || text[k] == '\n')) k++;
                    var typed = k + 1 < n && text[k] == '^' && text[k + 1] == '^';
                    tokens.Add(new StringToken(startLine, value.ToString(), typed));
                }
                else
                {
                    i++;
                }
            }
            return tokens;
        }

        /// <summary>Appends the escape sequence at <paramref name="at"/> (a backslash) resolved; returns its length.</summary>
        private static int Escape(string s, int at, StringBuilder value)
        {
            if (at + 1 >= s.Length)
            {
                value.Append('\\');
                return 1;
            }
            var e = s[at + 1];
            switch (e)
            {
                case 't': value.Append('\t'); return 2;
                case 'b': value.Append((char)0x08); return 2;
                case 'n': value.Append('\n'); return 2;
                case 'r': value.Append('\r'); return 2;
                case 'f': value.Append((char)0x0C); return 2;
                case '"':
                case '\'':
                case '\\':
                    value.Append(e);
                    return 2;
                case 'u':
                case 'U':
                    var digits = e == 'u' ? 4 : 8;
                    if (at + 2 + digits <= s.Length && int.TryParse(s.Substring(at + 2, digits), NumberStyles.AllowHexSpecifier,
                            CultureInfo.InvariantCulture, out var code) && code >= 0 && code <= 0x10FFFF && (code < 0xD800 || code > 0xDFFF))
                    {
                        value.Append(char.ConvertFromUtf32(code));
                        return 2 + digits;
                    }
                    value.Append(s, at, 2); // the parser will refuse it
                    return 2;
                default:
                    // an escape the parser will refuse: kept as written
                    value.Append(s, at, 2);
                    return 2;
            }
        }
    }

    /// <summary>A literal of RDF/XML text with rdf:datatype: the line where its element is closed, its value and its datatype.</summary>
    internal sealed class XmlLiteral
    {
        public XmlLiteral(int line, string value, string datatype)
        {
            Line = line;
            Value = value;
            Datatype = datatype;
        }

        public int Line { get; }
        public string Value { get; }
        public string Datatype { get; }
    }

    /// <summary>
    /// A light scan of RDF/XML text for the elements with an rdf:datatype attribute (for every prefix bound to the RDF
    /// namespace): their text content (character and predefined entity references and CDATA sections resolved,
    /// comments and processing instructions left out, line ends normalized as XML does) and the line of their end tag.
    /// Internal entities are expected expanded (<see cref="IriRepair.ExpandInternalEntities"/>).
    /// </summary>
    internal static class RdfXmlScan
    {
        private const string RdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

        private sealed class Open
        {
            public Open(string name, Dictionary<string, string> namespaces, string? datatype)
            {
                Name = name;
                Namespaces = namespaces;
                Datatype = datatype;
            }

            public string Name { get; }
            public Dictionary<string, string> Namespaces { get; }
            public string? Datatype { get; set; }
            public StringBuilder Content { get; } = new StringBuilder();
        }

        /// <summary>The typed literals in document order; null if the text cannot be scanned.</summary>
        public static List<XmlLiteral>? Scan(string text)
        {
            var result = new List<XmlLiteral>();
            var stack = new List<Open>();
            var rootNamespaces = new Dictionary<string, string>(StringComparer.Ordinal);
            var line = 1;
            var i = 0;
            var n = text.Length;

            // advances to the end of a marker (exclusive end at the returned index), counting lines; -1 if none
            int SkipTo(string marker, int from)
            {
                var at = text.IndexOf(marker, from, StringComparison.Ordinal);
                if (at < 0) return -1;
                for (var k = from; k < at + marker.Length; k++)
                {
                    if (text[k] == '\n') line++;
                }
                return at + marker.Length;
            }

            Open? Capturing() => stack.Count > 0 && stack[stack.Count - 1].Datatype != null ? stack[stack.Count - 1] : null;

            while (i < n)
            {
                var c = text[i];
                if (c == '<')
                {
                    if (string.CompareOrdinal(text, i, "<!--", 0, 4) == 0)
                    {
                        i = SkipTo("-->", i + 4);
                        if (i < 0) return null;
                    }
                    else if (string.CompareOrdinal(text, i, "<![CDATA[", 0, 9) == 0)
                    {
                        var start = i + 9;
                        var end = text.IndexOf("]]>", start, StringComparison.Ordinal);
                        if (end < 0) return null;
                        Capturing()?.Content.Append(NormalizeLineEnds(text.Substring(start, end - start)));
                        i = SkipTo("]]>", i);
                    }
                    else if (i + 1 < n && text[i + 1] == '?')
                    {
                        i = SkipTo("?>", i + 2);
                        if (i < 0) return null;
                    }
                    else if (i + 1 < n && text[i + 1] == '!')
                    {
                        i = SkipDeclaration(text, i, ref line);
                        if (i < 0) return null;
                    }
                    else if (i + 1 < n && text[i + 1] == '/')
                    {
                        var close = text.IndexOf('>', i);
                        if (close < 0) return null;
                        var name = text.Substring(i + 2, close - i - 2).Trim();
                        for (var k = i; k < close; k++)
                        {
                            if (text[k] == '\n') line++;
                        }
                        if (stack.Count == 0 || stack[stack.Count - 1].Name != name) return null;
                        var top = stack[stack.Count - 1];
                        stack.RemoveAt(stack.Count - 1);
                        if (top.Datatype != null) result.Add(new XmlLiteral(line, top.Content.ToString(), top.Datatype));
                        i = close + 1;
                    }
                    else
                    {
                        var parent = Capturing();
                        if (parent != null) parent.Datatype = null; // markup inside: not a typed literal
                        var open = StartTag(text, i, ref line, stack.Count > 0 ? stack[stack.Count - 1].Namespaces : rootNamespaces,
                            out var selfClosing, out var next);
                        if (open == null) return null;
                        if (selfClosing)
                        {
                            if (open.Datatype != null) result.Add(new XmlLiteral(line, "", open.Datatype));
                        }
                        else
                        {
                            stack.Add(open);
                        }
                        i = next;
                    }
                }
                else if (c == '&')
                {
                    var semi = text.IndexOf(';', i);
                    if (semi < 0) return null;
                    var decoded = Reference(text.Substring(i + 1, semi - i - 1));
                    var target = Capturing();
                    if (target != null)
                    {
                        if (decoded == null) target.Datatype = null; // an entity the scan does not know
                        else target.Content.Append(decoded);
                    }
                    i = semi + 1;
                }
                else
                {
                    if (c == '\n') line++;
                    var target = Capturing();
                    if (target != null)
                    {
                        if (c == '\r')
                        {
                            target.Content.Append('\n');
                            if (i + 1 < n && text[i + 1] == '\n')
                            {
                                line++;
                                i++;
                            }
                        }
                        else
                        {
                            target.Content.Append(c);
                        }
                    }
                    i++;
                }
            }
            return result;
        }

        /// <summary>Skips a declaration such as &lt;!DOCTYPE ...&gt; with an internal subset; the index after it, or -1.</summary>
        private static int SkipDeclaration(string text, int i, ref int line)
        {
            var depth = 0;
            char quote = (char)0;
            for (var k = i + 2; k < text.Length; k++)
            {
                var c = text[k];
                if (c == '\n') line++;
                if (quote != 0)
                {
                    if (c == quote) quote = (char)0;
                }
                else if (c == '"' || c == '\'') quote = c;
                else if (c == '[') depth++;
                else if (c == ']') depth--;
                else if (c == '>' && depth <= 0) return k + 1;
            }
            return -1;
        }

        /// <summary>Reads a start tag at <paramref name="i"/>; null if it cannot be read.</summary>
        private static Open? StartTag(string text, int i, ref int line, Dictionary<string, string> inherited, out bool selfClosing, out int next)
        {
            selfClosing = false;
            next = -1;
            var n = text.Length;
            var k = i + 1;
            var nameStart = k;
            while (k < n && !IsSpace(text[k]) && text[k] != '>' && text[k] != '/') k++;
            var name = text.Substring(nameStart, k - nameStart);
            if (name.Length == 0) return null;
            var attributes = new List<(string Name, string Value)>();
            while (true)
            {
                while (k < n && IsSpace(text[k]))
                {
                    if (text[k] == '\n') line++;
                    k++;
                }
                if (k >= n) return null;
                if (text[k] == '>')
                {
                    next = k + 1;
                    break;
                }
                if (text[k] == '/' && k + 1 < n && text[k + 1] == '>')
                {
                    selfClosing = true;
                    next = k + 2;
                    break;
                }
                var attrStart = k;
                while (k < n && text[k] != '=' && !IsSpace(text[k]) && text[k] != '>') k++;
                var attrName = text.Substring(attrStart, k - attrStart);
                while (k < n && IsSpace(text[k]))
                {
                    if (text[k] == '\n') line++;
                    k++;
                }
                if (k >= n || text[k] != '=' || attrName.Length == 0) return null;
                k++;
                while (k < n && IsSpace(text[k]))
                {
                    if (text[k] == '\n') line++;
                    k++;
                }
                if (k >= n || (text[k] != '"' && text[k] != '\'')) return null;
                var quote = text[k];
                var end = text.IndexOf(quote, k + 1);
                if (end < 0) return null;
                var raw = text.Substring(k + 1, end - k - 1);
                foreach (var ch in raw)
                {
                    if (ch == '\n') line++;
                }
                var value = DecodeAttribute(raw);
                if (value == null) return null;
                attributes.Add((attrName, value));
                k = end + 1;
            }
            var namespaces = inherited;
            foreach (var (attrName, value) in attributes)
            {
                if (!attrName.StartsWith("xmlns:", StringComparison.Ordinal)) continue;
                if (ReferenceEquals(namespaces, inherited)) namespaces = new Dictionary<string, string>(inherited, StringComparer.Ordinal);
                namespaces[attrName.Substring(6)] = value;
            }
            string? datatype = null;
            foreach (var (attrName, value) in attributes)
            {
                var colon = attrName.IndexOf(':');
                if (colon <= 0 || attrName.Substring(colon + 1) != "datatype") continue;
                if (namespaces.TryGetValue(attrName.Substring(0, colon), out var ns) && ns == RdfNs) datatype = value;
            }
            return new Open(name, namespaces, datatype);
        }

        private static bool IsSpace(char c) => c == ' ' || c == '\t' || c == '\n' || c == '\r';

        /// <summary>An attribute value as XML reads it (references resolved, white space as spaces); null if it cannot be.</summary>
        private static string? DecodeAttribute(string raw)
        {
            var sb = new StringBuilder();
            for (var k = 0; k < raw.Length; k++)
            {
                var c = raw[k];
                if (c == '&')
                {
                    var semi = raw.IndexOf(';', k);
                    if (semi < 0) return null;
                    var decoded = Reference(raw.Substring(k + 1, semi - k - 1));
                    if (decoded == null) return null;
                    sb.Append(decoded);
                    k = semi;
                }
                else if (c == '\r')
                {
                    sb.Append(' ');
                    if (k + 1 < raw.Length && raw[k + 1] == '\n') k++;
                }
                else
                {
                    sb.Append(c == '\n' || c == '\t' ? ' ' : c);
                }
            }
            return sb.ToString();
        }

        /// <summary>A predefined entity or character reference (without &amp; and ;) resolved; null for any other.</summary>
        internal static string? Reference(string name)
        {
            switch (name)
            {
                case "lt": return "<";
                case "gt": return ">";
                case "amp": return "&";
                case "quot": return "\"";
                case "apos": return "'";
            }
            if (name.Length < 2 || name[0] != '#') return null;
            var hex = name[1] == 'x';
            var digits = name.Substring(hex ? 2 : 1);
            if (digits.Length == 0) return null;
            if (!int.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var code)) return null;
            if (code < 0 || code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF)) return null;
            return char.ConvertFromUtf32(code);
        }

        private static string NormalizeLineEnds(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');
    }
}
