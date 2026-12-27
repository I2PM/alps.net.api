using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Alps.Api.Sisi
{
    /// <summary>An element read by <see cref="MiniXml"/>: its tag name and its children (elements and text).</summary>
    internal sealed class XmlNode
    {
        public XmlNode(string name, List<object> children)
        {
            Name = name;
            Children = children;
        }

        /// <summary>The tag name as written (with its prefix, if any).</summary>
        public string Name { get; }

        /// <summary>Child elements (<see cref="XmlNode"/>) and texts (string), in document order.</summary>
        public List<object> Children { get; }

        /// <summary>All text inside the element, in document order (like ElementTree's itertext).</summary>
        public string Text()
        {
            // without recursion: the elements may be nested deeper than the stack
            var sb = new StringBuilder();
            var todo = new Stack<object>();
            todo.Push(this);
            while (todo.Count > 0)
            {
                var next = todo.Pop();
                if (next is XmlNode n)
                {
                    for (var k = n.Children.Count - 1; k >= 0; k--) todo.Push(n.Children[k]);
                }
                else
                {
                    sb.Append((string)next);
                }
            }
            return sb.ToString();
        }

        /// <summary>The element children.</summary>
        public List<XmlNode> Elements()
        {
            var list = new List<XmlNode>();
            foreach (var c in Children)
            {
                if (c is XmlNode n) list.Add(n);
            }
            return list;
        }

        /// <summary>The tag name without its prefix.</summary>
        public string LocalName => Name.Substring(Name.IndexOf(':') + 1);
    }

    /// <summary>
    /// A minimal XML reader for the SimpleSim response definitions of interface subjects (port of alps.typescript.api's
    /// src/sisi/xml.ts, so the libraries accept the same texts and word their messages alike): elements, attributes,
    /// text, character and the predefined entity references, CDATA sections, comments and processing instructions.
    /// Document type declarations are not read (the caller refuses them). Throws a <see cref="FormatException"/> for
    /// text that is not well-formed.
    /// </summary>
    internal sealed class MiniXml
    {
        private readonly string text;
        private int i;

        private MiniXml(string text)
        {
            this.text = text;
        }

        /// <summary>Parses a document and returns its root element.</summary>
        public static XmlNode Parse(string text)
        {
            var reader = new MiniXml(text);
            reader.Misc();
            if (reader.i >= text.Length) reader.Fail("no element found");
            var root = reader.Element();
            reader.Misc();
            if (reader.i < text.Length) reader.Fail("junk after document element");
            return root;
        }

        private void Fail(string what)
        {
            var before = text.Substring(0, Math.Min(i, text.Length));
            var line = 1;
            foreach (var c in before)
            {
                if (c == '\n') line++;
            }
            var column = i - (before.LastIndexOf('\n') + 1);
            throw new FormatException($"{what}: line {line.ToString(CultureInfo.InvariantCulture)}, column {column.ToString(CultureInfo.InvariantCulture)}");
        }

        private static bool IsNameStart(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_' || c == ':' || c >= (char)0xC0;

        private static bool IsNameChar(char c) => IsNameStart(c) || c == '-' || (c >= '0' && c <= '9') || c == '.' || c == (char)0xB7;

        private bool At(string s) => i + s.Length <= text.Length && string.CompareOrdinal(text, i, s, 0, s.Length) == 0;

        private char Current => i < text.Length ? text[i] : '\0';

        private string Name()
        {
            if (i >= text.Length || !IsNameStart(text[i])) Fail("not well-formed (invalid token)");
            var start = i;
            i++;
            while (i < text.Length && IsNameChar(text[i])) i++;
            return text.Substring(start, i - start);
        }

        private void Spaces()
        {
            while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\r' || text[i] == '\n')) i++;
        }

        private string Decode(string raw)
        {
            var sb = new StringBuilder(raw.Length);
            var p = 0;
            while (p < raw.Length)
            {
                var amp = raw.IndexOf('&', p);
                if (amp < 0)
                {
                    sb.Append(raw, p, raw.Length - p);
                    break;
                }
                sb.Append(raw, p, amp - p);
                var end = amp + 1;
                while (end < raw.Length && raw[end] != ';' && raw[end] != '&' && raw[end] != '<') end++;
                if (end >= raw.Length || raw[end] != ';') Fail("not well-formed (invalid token)");
                var reference = raw.Substring(amp + 1, end - amp - 1);
                if (reference.StartsWith("#x", StringComparison.Ordinal)) sb.Append(CodePoint(reference.Substring(2), 16));
                else if (reference.StartsWith("#", StringComparison.Ordinal)) sb.Append(CodePoint(reference.Substring(1), 10));
                else
                {
                    switch (reference)
                    {
                        case "lt": sb.Append('<'); break;
                        case "gt": sb.Append('>'); break;
                        case "amp": sb.Append('&'); break;
                        case "quot": sb.Append('"'); break;
                        case "apos": sb.Append('\''); break;
                        default: Fail($"undefined entity &{reference};"); break;
                    }
                }
                p = end + 1;
            }
            return sb.ToString();
        }

        /// <summary>String.fromCodePoint(parseInt(digits, radix)) of JavaScript: leading valid digits count.</summary>
        private static string CodePoint(string digits, int radix)
        {
            long value = 0;
            var any = false;
            foreach (var c in digits)
            {
                var d = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'z' ? c - 'a' + 10 : c >= 'A' && c <= 'Z' ? c - 'A' + 10 : 99;
                if (d >= radix) break;
                any = true;
                value = value * radix + d;
                if (value > 0x10FFFF) break;
            }
            if (!any) throw new FormatException("Invalid code point NaN");
            if (value > 0x10FFFF) throw new FormatException($"Invalid code point {value.ToString(CultureInfo.InvariantCulture)}");
            return value < 0xD800 || value > 0xDFFF ? char.ConvertFromUtf32((int)value) : ((char)value).ToString(); // JavaScript allows lone surrogates
        }

        /// <summary>Skips comments, processing instructions and white space outside the root element.</summary>
        private void Misc()
        {
            for (;;)
            {
                Spaces();
                if (At("<?"))
                {
                    var end = text.IndexOf("?>", i + 2, StringComparison.Ordinal);
                    if (end < 0) Fail("unclosed token");
                    i = end + 2;
                }
                else if (At("<!--"))
                {
                    var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    if (end < 0) Fail("unclosed token");
                    i = end + 3;
                }
                else
                {
                    return;
                }
            }
        }

        /// <summary>Reads an element with everything in it, without recursion: elements may be nested deeper than the stack.</summary>
        private XmlNode Element()
        {
            var root = StartTag(out var isEmpty);
            if (isEmpty) return root;
            var open = new Stack<XmlNode>();
            open.Push(root);
            for (;;)
            {
                var children = open.Peek().Children;
                if (i >= text.Length) Fail("no element found");
                if (At("</"))
                {
                    i += 2;
                    var closing = Name();
                    if (closing != open.Peek().Name) Fail("mismatched tag");
                    Spaces();
                    if (i >= text.Length || text[i] != '>') Fail("not well-formed (invalid token)");
                    i++;
                    open.Pop();
                    if (open.Count == 0) return root;
                }
                else if (At("<!--"))
                {
                    var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    if (end < 0) Fail("unclosed token");
                    i = end + 3;
                }
                else if (At("<![CDATA["))
                {
                    var end = text.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                    if (end < 0) Fail("unclosed CDATA section");
                    children.Add(text.Substring(i + 9, end - i - 9));
                    i = end + 3;
                }
                else if (At("<?"))
                {
                    var end = text.IndexOf("?>", i + 2, StringComparison.Ordinal);
                    if (end < 0) Fail("unclosed token");
                    i = end + 2;
                }
                else if (text[i] == '<')
                {
                    var child = StartTag(out isEmpty);
                    children.Add(child);
                    if (!isEmpty) open.Push(child);
                }
                else
                {
                    var end = text.IndexOf('<', i);
                    if (end < 0) end = text.Length;
                    children.Add(Decode(text.Substring(i, end - i)));
                    i = end;
                }
            }
        }

        private XmlNode StartTag(out bool isEmpty)
        {
            isEmpty = true;
            if (Current != '<' || i >= text.Length) Fail("syntax error");
            i++;
            var tag = Name();
            for (;;)
            {
                Spaces();
                if (At("/>"))
                {
                    i += 2;
                    return new XmlNode(tag, new List<object>());
                }
                if (i < text.Length && text[i] == '>')
                {
                    i++;
                    isEmpty = false;
                    return new XmlNode(tag, new List<object>());
                }
                Name();
                Spaces();
                if (i >= text.Length || text[i] != '=') Fail("not well-formed (invalid token)");
                i++;
                Spaces();
                var quote = Current;
                if (i >= text.Length || (quote != '"' && quote != '\'')) Fail("not well-formed (invalid token)");
                var end = text.IndexOf(quote, i + 1);
                if (end < 0) Fail("unclosed token");
                Decode(text.Substring(i + 1, end - i - 1));
                i = end + 1;
            }
        }
    }
}
