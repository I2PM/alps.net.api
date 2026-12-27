using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Alps.Api.Internal
{
    /// <summary>
    /// Protects loading against files made to do harm: small files that become huge in memory (XML entities that
    /// contain entities), and nesting so deep that a parser runs out of stack, which ends the whole process in .NET. The
    /// limits are far above what models need, and the same in every PASS library (alps.conformance's FORMAT.md), so a
    /// file is refused everywhere or nowhere. A port of alps.java.api's DocumentLimits.
    /// </summary>
    /// <remarks>
    /// XML entities are replaced here, before the XML parser sees the document. The parser then gets no DTD at all, so
    /// external entities are never read. All refusals are <see cref="FormatException"/>s, which
    /// <see cref="PassDocument"/> reports as an unreadable document.
    /// </remarks>
    internal static class DocumentLimits
    {
        /// <summary>Entities may add this many characters to a document, or ten times its length if that is more.</summary>
        internal const int MaxEntityGrowth = 10_000_000;

        /// <summary>How deep entities may contain entities.</summary>
        internal const int MaxEntityDepth = 20;

        /// <summary>Open XML elements, or open brackets in Turtle and N-Triples.</summary>
        internal const int MaxNesting = 100;

        /// <summary>Open objects and arrays in JSON-LD.</summary>
        internal const int MaxJsonNesting = 60;

        private const string DoctypeStart = "<!DOCTYPE";

        private static readonly Regex InternalEntity =
            new Regex("^<!ENTITY[ \\t\\n\\v\\f\\r]+([^ \\t\\n\\v\\f\\r\"'<>&;%]+)[ \\t\\n\\v\\f\\r]+(?:\"([^\"]*)\"|'([^']*)')[ \\t\\n\\v\\f\\r]*>\\z");
        private static readonly Regex PercentReference = new Regex("&#(?:37|[xX]25);");
        private static readonly Regex AmpersandReference = new Regex("&#(?:38|[xX]26);");
        private static readonly HashSet<string> Predefined = new HashSet<string>(StringComparer.Ordinal) { "amp", "lt", "gt", "quot", "apos" };

        // ---------------------------------------------------------------- the DTD

        /// <summary>
        /// Where the document type declaration before the root element is, from <c>&lt;!DOCTYPE</c> to after its
        /// <c>&gt;</c>, or null; refuses one that does not end.
        /// </summary>
        public static (int Start, int End)? Doctype(string text)
        {
            var i = AfterProlog(text);
            if (!At(text, i, DoctypeStart)) return null;
            var start = i;
            var inSubset = false;
            i += DoctypeStart.Length;
            while (i < text.Length)
            {
                var c = text[i];
                if (At(text, i, "<!--")) i = After(text, "-->", i + 4);
                else if (At(text, i, "<?")) i = After(text, "?>", i + 2);
                else if (c == '"' || c == '\'') i = After(text, c, i + 1);
                else if (inSubset && At(text, i, "<!")) i = DeclarationEnd(text, i);
                else if (c == '>' && !inSubset) return (start, i + 1);
                else
                {
                    if (c == '[') inSubset = true;
                    else if (c == ']') inSubset = false;
                    i++;
                }
            }
            throw new FormatException("the document type declaration does not end");
        }

        /// <summary>The index after the white space, byte order mark, comments and processing instructions at the start.</summary>
        public static int AfterProlog(string text)
        {
            var i = 0;
            while (i < text.Length)
            {
                if (char.IsWhiteSpace(text[i]) || text[i] == (char)0xFEFF) i++;
                else if (At(text, i, "<?")) i = After(text, "?>", i + 2);
                else if (At(text, i, "<!--")) i = After(text, "-->", i + 4);
                else break;
            }
            return i;
        }

        private static int DeclarationEnd(string text, int i)
        {
            for (i += 2; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '>') return i + 1;
                if (c == '"' || c == '\'') i = After(text, c, i + 1) - 1;
            }
            return i;
        }

        public static bool At(string text, int i, string s) => string.CompareOrdinal(text, i, s, 0, s.Length) == 0;

        /// <summary>The index after the next <paramref name="end"/>, or the text's length.</summary>
        public static int After(string text, string end, int from)
        {
            var at = from >= text.Length ? -1 : text.IndexOf(end, from, StringComparison.Ordinal);
            return at < 0 ? text.Length : at + end.Length;
        }

        private static int After(string text, char end, int from)
        {
            var at = from >= text.Length ? -1 : text.IndexOf(end, from);
            return at < 0 ? text.Length : at + 1;
        }

        // ---------------------------------------------------------------- entities

        /// <summary>
        /// The document without its DTD and with its own entities (<c>&amp;sid;</c> after
        /// <c>&lt;!ENTITY sid "..."&gt;</c>) replaced by their values. The DTD becomes as many line breaks as it had, so
        /// line numbers stay the same. Predefined entities and character references are left to the parser. Without a
        /// DTD, the text itself.
        /// </summary>
        /// <exception cref="FormatException">
        /// Entities make the document too large, contain themselves, or are not defined in the document (external
        /// entities are never read).
        /// </exception>
        public static string ExpandEntities(string text)
        {
            if (!(Doctype(text) is { } dtd)) return text;
            var entities = new Entities(Math.Max(MaxEntityGrowth, 10L * text.Length));
            var i = dtd.Start + DoctypeStart.Length;
            while (i < dtd.End)
            {
                if (At(text, i, "<!--")) i = After(text, "-->", i + 4);
                else if (At(text, i, "<?")) i = After(text, "?>", i + 2);
                else if (At(text, i, "<!"))
                {
                    var end = DeclarationEnd(text, i);
                    var m = InternalEntity.Match(text.Substring(i, end - i));
                    if (m.Success) entities.Define(m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                    i = end;
                }
                else i++;
            }

            var out_ = new StringBuilder(text.Length + 64).Append(text, 0, dtd.Start);
            for (var k = dtd.Start; k < dtd.End; k++)
            {
                if (text[k] == '\n') out_.Append('\n');
            }
            i = dtd.End;
            while (i < text.Length)
            {
                int end;
                if (text[i] == '<')
                {
                    end = MarkupEnd(text, i, out var isTag);
                    if (isTag) entities.Replace(text, i, end, true, out_, 0);
                    else out_.Append(text, i, end - i);
                }
                else
                {
                    end = text.IndexOf('<', i);
                    if (end < 0) end = text.Length;
                    entities.Replace(text, i, end, false, out_, 0);
                }
                i = end;
            }
            return out_.ToString();
        }

        /// <summary>
        /// The index after the markup that starts with the <c>&lt;</c> at <paramref name="i"/>: a comment, CDATA section
        /// or processing instruction, or else a tag (a <c>&gt;</c> inside an attribute value does not end it).
        /// </summary>
        public static int MarkupEnd(string text, int i, out bool isTag)
        {
            isTag = false;
            if (At(text, i, "<!--")) return After(text, "-->", i + 4);
            if (At(text, i, "<![CDATA[")) return After(text, "]]>", i + 9);
            if (At(text, i, "<?")) return After(text, "?>", i + 2);
            isTag = true;
            return DeclarationEnd(text, i - 1);
        }

        private sealed class Entities
        {
            private readonly Dictionary<string, string> stated = new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly Dictionary<string, string> expanded = new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly HashSet<string> open = new HashSet<string>(StringComparer.Ordinal);
            private long left;

            public Entities(long growth) => left = growth;

            /// <summary>The first definition of a name counts; references to <c>&amp;</c> and <c>%</c> count when it is defined.</summary>
            public void Define(string name, string value)
            {
                if (Predefined.Contains(name) || stated.ContainsKey(name)) return;
                stated[name] = AmpersandReference.Replace(PercentReference.Replace(value, "%"), "&");
            }

            /// <summary>Appends a part of a text with its entity references replaced; in a tag, quotes in values are escaped.</summary>
            public void Replace(string text, int from, int to, bool inTag, StringBuilder out_, int depth)
            {
                var copied = from;
                int amp;
                for (var next = from; next < to && (amp = text.IndexOf('&', next, to - next)) >= 0; next = amp + 1)
                {
                    var end = amp + 1;
                    while (end < to && IsNameCharacter(text[end])) end++;
                    if (end == amp + 1 || end >= to || text[end] != ';') continue; // &#38; or not a reference
                    var name = text.Substring(amp + 1, end - amp - 1);
                    if (Predefined.Contains(name)) continue;
                    var value = Value(name, depth);
                    if (inTag) value = value.Replace("\"", "&#34;").Replace("'", "&#39;");
                    left -= value.Length;
                    if (left < 0) throw new FormatException("its entities make the document too large");
                    out_.Append(text, copied, amp - copied).Append(value);
                    copied = end + 1;
                }
                out_.Append(text, copied, to - copied);
            }

            private string Value(string name, int depth)
            {
                if (expanded.TryGetValue(name, out var known)) return known;
                if (!stated.TryGetValue(name, out var value))
                {
                    throw new FormatException($"the entity &{name}; is not defined in the document (external entities are not read)");
                }
                if (!open.Add(name)) throw new FormatException($"the entity &{name}; contains itself");
                if (depth >= MaxEntityDepth) throw new FormatException($"entities contain entities more than {MaxEntityDepth} levels deep");
                var out_ = new StringBuilder();
                Replace(value, 0, value.Length, false, out_, depth + 1);
                open.Remove(name);
                return expanded[name] = out_.ToString();
            }

            private static bool IsNameCharacter(char c) => c > ' ' && "\"'<>&;%#".IndexOf(c) < 0;
        }

        // ---------------------------------------------------------------- nesting

        /// <summary>Refuses RDF/XML with more than <see cref="MaxNesting"/> open elements.</summary>
        public static void CheckXmlNesting(string text)
        {
            var depth = 0;
            var i = 0;
            while (i < text.Length && (i = text.IndexOf('<', i)) >= 0)
            {
                var end = MarkupEnd(text, i, out var isTag);
                if (isTag)
                {
                    if (At(text, i, "</")) depth--;
                    else if (!At(text, i, "<!") && !(end - i > 2 && text[end - 2] == '/') && ++depth > MaxNesting) throw TooDeep(MaxNesting);
                }
                i = end;
            }
        }

        /// <summary>Refuses Turtle or N-Triples with more than <see cref="MaxNesting"/> open brackets.</summary>
        public static void CheckTurtleNesting(string text)
        {
            var depth = 0;
            for (var i = 0; i < text.Length; i++)
            {
                switch (text[i])
                {
                    case '\\': // an escaped character of a name
                        i++;
                        break;
                    case '#': // a comment
                        i = After(text, '\n', i) - 1;
                        break;
                    case '"':
                    case '\'':
                        i = TurtleStringEnd(text, i) - 1;
                        break;
                    case '<':
                        if (At(text, i, "<<"))
                        {
                            i++;
                            depth++;
                        }
                        else i = After(text, '>', i) - 1; // an IRI
                        break;
                    case '>':
                        if (At(text, i, ">>")) i++;
                        depth--;
                        break;
                    case '[':
                    case '(':
                    case '{':
                        depth++;
                        break;
                    case ']':
                    case ')':
                    case '}':
                        depth--;
                        break;
                }
                if (depth > MaxNesting) throw TooDeep(MaxNesting);
            }
        }

        /// <summary>The index after the Turtle string that starts with the quote at <paramref name="i"/>.</summary>
        public static int TurtleStringEnd(string text, int i)
        {
            var quote = text[i];
            var three = new string(quote, 3);
            var isLong = At(text, i, three);
            for (i += isLong ? 3 : 1; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\\') i++;
                else if (isLong ? c == quote && At(text, i, three) : c == quote || c == '\n') return i + (isLong ? 3 : 1);
            }
            return text.Length;
        }

        /// <summary>Refuses JSON with more than <see cref="MaxJsonNesting"/> open objects and arrays.</summary>
        public static void CheckJsonNesting(string text)
        {
            var depth = 0;
            var inString = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                }
                else if (c == '"') inString = true;
                else if (c == '{' || c == '[')
                {
                    if (++depth > MaxJsonNesting) throw TooDeep(MaxJsonNesting);
                }
                else if (c == '}' || c == ']') depth--;
            }
        }

        private static FormatException TooDeep(int limit) => new FormatException($"nested more than {limit} levels deep");
    }
}
