using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Alps.Api.Internal
{
    /// <summary>The text after an IRI scan, and what it found.</summary>
    internal sealed class ScanResult
    {
        public ScanResult(string text, List<LoadIssue> issues)
        {
            Text = text;
            Issues = issues;
        }

        public string Text { get; }

        public List<LoadIssue> Issues { get; }
    }

    /// <summary>
    /// Repairs invalid IRIs in RDF/XML and JSON-LD text before it is parsed (port of alps.java.api's IriRepair and
    /// JsonLdIriRepair, through alps.typescript.api). The same invalid IRI is always repaired the same way, so repaired
    /// IRIs are stable across loads. Works on the text, so line numbers are those of the source.
    /// </summary>
    internal static class IriRepair
    {
        private const string RdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        private const string W = "A-Za-z0-9_"; // JavaScript's \w

        private static readonly Regex Entity = new Regex($"<!ENTITY\\s+[{W}.-]+\\s+([\"'])(.*?)\\1\\s*>", RegexOptions.Singleline);
        private static readonly Regex XmlEncoding = new Regex($"^<\\?xml[^>]*encoding\\s*=\\s*[\"']([{W}.:-]+)[\"']");
        private static readonly Regex Reference = new Regex($"^#?[{W}.:-]+\\z");
        private static readonly Regex RdfPrefix = new Regex(
            $"xmlns:([{W}.-]+)\\s*=\\s*([\"'])(?:{Regex.Escape(RdfNs)}|&rdf;)\\2");
        private static readonly Regex Doctype = new Regex("<!DOCTYPE[^\\[>]*\\[(.*?)\\]\\s*>", RegexOptions.Singleline);
        private static readonly Regex EntityDefinition = new Regex($"<!ENTITY\\s+([{W}.-]+)\\s+([\"'])(.*?)\\2\\s*>", RegexOptions.Singleline);
        private static readonly Regex EntityReference = new Regex($"&([{W}.-]+);");
        private static readonly Regex PercentReference = new Regex("&#37;|&#x25;", RegexOptions.IgnoreCase);

        /// <summary>Characters that are never allowed in an IRI (except brackets in an IPv6 host).</summary>
        private const string Forbidden = " \t\r\n[]{}|\\^`\"<>";

        static IriRepair()
        {
#if NET
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
        }

        /// <summary>Decodes RDF/XML bytes, honoring a byte order mark and the XML declaration's encoding.</summary>
        public static string Decode(byte[] data)
        {
            if (data.Length >= 3 && data[0] == 0xef && data[1] == 0xbb && data[2] == 0xbf) return Utf8(data, 3);
            if (data.Length >= 2 && data[0] == 0xfe && data[1] == 0xff) return new UnicodeEncoding(true, false).GetString(data, 2, data.Length - 2);
            if (data.Length >= 2 && data[0] == 0xff && data[1] == 0xfe) return new UnicodeEncoding(false, false).GetString(data, 2, data.Length - 2);
            var head = new StringBuilder();
            for (var i = 0; i < Math.Min(200, data.Length); i++) head.Append((char)data[i]);
            var match = XmlEncoding.Match(head.ToString());
            if (match.Success)
            {
                var decoded = DecodeAs(match.Groups[1].Value, data);
                if (decoded != null) return decoded;
            }
            return Utf8(data, 0);
        }

        /// <summary>UTF-8 text from bytes, without a byte order mark; invalid bytes become U+FFFD.</summary>
        public static string DecodeUtf8(byte[] data) =>
            data.Length >= 3 && data[0] == 0xef && data[1] == 0xbb && data[2] == 0xbf ? Utf8(data, 3) : Utf8(data, 0);

        private static string Utf8(byte[] data, int start) => new UTF8Encoding(false, false).GetString(data, start, data.Length - start);

        // Java's names and aliases of the encodings it decodes (lowercase); other names go to Encoding.GetEncoding
        private static readonly HashSet<string> Utf8Names = new HashSet<string> { "utf-8", "utf8", "unicode-1-1-utf-8" };
        private static readonly HashSet<string> Utf16BeNames = new HashSet<string>
        {
            "utf-16", "utf_16", "utf16", "unicode", "unicodebig", "utf-16be", "utf_16be", "x-utf-16be", "iso-10646-ucs-2",
            "unicodebigunmarked",
        };
        private static readonly HashSet<string> Utf16LeNames = new HashSet<string> { "utf-16le", "utf_16le", "x-utf-16le", "unicodelittleunmarked" };
        private static readonly HashSet<string> Latin1Names = new HashSet<string>
        {
            "iso-8859-1", "iso8859_1", "iso_8859_1", "iso_8859-1", "iso8859-1", "8859_1", "latin1", "l1", "ibm819", "ibm-819",
            "cp819", "csisolatin1", "819", "iso-ir-100", "iso_8859-1:1987",
        };
        private static readonly HashSet<string> AsciiNames = new HashSet<string>
        {
            "us-ascii", "ascii", "iso646-us", "us", "cp367", "ibm367", "csascii", "default", "646", "iso_646.irv:1983",
            "ansi_x3.4-1968", "ansi_x3.4-1986", "iso_646.irv:1991", "iso-ir-6",
        };
        private static readonly HashSet<string> Windows1252Names = new HashSet<string> { "windows-1252", "cp1252", "cp5348", "ibm-1252", "ibm1252" };

        // as Java's windows-1252: the five unassigned bytes become U+FFFD
        private static readonly char[] Windows1252High =
        {
            (char)0x20AC, (char)0xFFFD, (char)0x201A, (char)0x0192, (char)0x201E, (char)0x2026, (char)0x2020, (char)0x2021,
            (char)0x02C6, (char)0x2030, (char)0x0160, (char)0x2039, (char)0x0152, (char)0xFFFD, (char)0x017D, (char)0xFFFD,
            (char)0xFFFD, (char)0x2018, (char)0x2019, (char)0x201C, (char)0x201D, (char)0x2022, (char)0x2013, (char)0x2014,
            (char)0x02DC, (char)0x2122, (char)0x0161, (char)0x203A, (char)0x0153, (char)0xFFFD, (char)0x017E, (char)0x0178,
        };

        /// <summary>
        /// Text in the encoding a label names, decoded as Java decodes it: ISO-8859-1 maps every byte to the same code
        /// point, US-ASCII and windows-1252 turn unassigned bytes into U+FFFD, UTF-16 without a byte order mark is
        /// big-endian. Null for an encoding that is not known: the text is then read as UTF-8.
        /// </summary>
        private static string? DecodeAs(string label, byte[] data)
        {
            var l = label.Trim().ToLowerInvariant();
            if (Utf8Names.Contains(l)) return Utf8(data, 0);
            if (Utf16BeNames.Contains(l)) return new UnicodeEncoding(true, false).GetString(data);
            if (Utf16LeNames.Contains(l)) return new UnicodeEncoding(false, false).GetString(data);
            if (Latin1Names.Contains(l)) return SingleBytes(data, b => (char)b);
            if (AsciiNames.Contains(l)) return SingleBytes(data, b => b < 0x80 ? (char)b : (char)0xFFFD);
            if (Windows1252Names.Contains(l)) return SingleBytes(data, b => b >= 0x80 && b < 0xA0 ? Windows1252High[b - 0x80] : (char)b);
            try
            {
                return Encoding.GetEncoding(l).GetString(data);
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (NotSupportedException)
            {
                return null;
            }
        }

        private static string SingleBytes(byte[] data, Func<byte, char> map)
        {
            var chars = new char[data.Length];
            for (var i = 0; i < data.Length; i++) chars[i] = map(data[i]);
            return new string(chars);
        }

        /// <summary>Percent-encodes the characters that make an IRI invalid; leaves entity and character references alone.</summary>
        public static string Encode(string iri)
        {
            var (hostStart, hostEnd) = Ipv6HostRange(iri);
            var out_ = new StringBuilder(iri.Length + 16);
            for (var i = 0; i < iri.Length; i++)
            {
                var c = iri[i];
                if (c == '&')
                {
                    var semi = iri.IndexOf(';', i);
                    if (semi > i && Reference.IsMatch(iri.Substring(i + 1, semi - i - 1)))
                    {
                        out_.Append(iri, i, semi + 1 - i); // &entity; or &#123;
                        i = semi;
                        continue;
                    }
                }
                var inIpv6Host = i >= hostStart && i < hostEnd;
                if (c == '%' && !(i + 2 < iri.Length && IsHex(iri[i + 1]) && IsHex(iri[i + 2])))
                {
                    out_.Append("%25");
                }
                else if ((Forbidden.IndexOf(c) >= 0 && !((c == '[' || c == ']') && inIpv6Host)) || c < 0x20 || c == 0x7f)
                {
                    out_.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
                }
                else
                {
                    out_.Append(c);
                }
            }
            return out_.ToString();
        }

        /// <summary>
        /// Scans RDF/XML text for invalid IRIs in rdf:about, rdf:resource, rdf:ID, rdf:datatype (for every prefix bound
        /// to the RDF namespace), xml:base, namespace declarations and &lt;!ENTITY&gt; definitions. With repair the
        /// result holds the repaired text and IriRepaired issues; without, the text is unchanged and the issues are
        /// IriInvalid.
        /// </summary>
        public static ScanResult ScanRdfXml(string text, bool repair)
        {
            var prefixes = new SortedSet<string>(StringComparer.Ordinal) { "rdf" };
            foreach (Match m in RdfPrefix.Matches(text)) prefixes.Add(m.Groups[1].Value);
            var names = $"(?:{string.Join("|", prefixes.Select(Regex.Escape))}):(?:about|resource|ID|datatype)|xml:base|xmlns(?::[{W}.-]+)?";
            var attributes = new Regex($"(?<=\\s)({names})\\s*=\\s*([\"'])(.*?)\\2", RegexOptions.Singleline);

            // spans: start, end, inside an <!ENTITY> definition
            var spans = new List<(int Start, int End, bool InEntity)>();
            foreach (Match m in attributes.Matches(text))
            {
                var g = m.Groups[3];
                spans.Add((g.Index, g.Index + g.Length, false));
            }
            foreach (Match m in Entity.Matches(text))
            {
                var g = m.Groups[2];
                spans.Add((g.Index, g.Index + g.Length, true));
            }
            // a stable sort by start, as JavaScript's Array.sort
            spans = spans.Select((s, i) => (s, i)).OrderBy(x => x.s.Start).ThenBy(x => x.i).Select(x => x.s).ToList();

            var lineStarts = new List<int> { 0 };
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n') lineStarts.Add(i + 1);
            }
            var found = new Dictionary<string, (int Line, string Repaired, int Count)>(StringComparer.Ordinal);
            var order = new List<string>();
            var out_ = new StringBuilder(text.Length + 64);
            var pos = 0;
            foreach (var (start, end, inEntity) in spans)
            {
                if (start < pos) continue; // overlapping match (cannot normally happen)
                var value = text.Substring(start, end - start);
                var fixedValue = Encode(value);
                out_.Append(text, pos, start - pos);
                if (fixedValue != value)
                {
                    if (!found.TryGetValue(value, out var entry))
                    {
                        entry = (LineOf(lineStarts, start), fixedValue, 0);
                        order.Add(value);
                    }
                    found[value] = (entry.Line, entry.Repaired, entry.Count + 1);
                    // In a DTD entity value '%' starts a parameter entity reference; write it as a character reference.
                    var written = inEntity ? fixedValue.Replace("%", "&#37;") : fixedValue;
                    out_.Append(repair ? written : value);
                }
                else
                {
                    out_.Append(value);
                }
                pos = end;
            }
            out_.Append(text, pos, text.Length - pos);
            var kind = repair ? LoadIssueKind.IriRepaired : LoadIssueKind.IriInvalid;
            var issues = order.Select(o => new LoadIssue(kind, found[o].Line, o, found[o].Repaired, found[o].Count)).ToList();
            return new ScanResult(repair ? out_.ToString() : text, issues);
        }

        /// <summary>
        /// Replaces references to the document's own internal entities (<c>&amp;sid;</c> after
        /// <c>&lt;!ENTITY sid "..."&gt;</c>) by their values, so that parsing does not depend on how an XML parser
        /// handles a DTD (the character reference <c>&amp;#37;</c> the IRI repair writes into entity values, for
        /// example). Predefined entities and character references outside entity values are left to the parser. The
        /// DTD becomes as many line breaks as it had, so line numbers stay the same.
        /// </summary>
        public static string ExpandInternalEntities(string text)
        {
            var doctype = Doctype.Match(text);
            if (!doctype.Success) return text;
            var entities = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match m in EntityDefinition.Matches(doctype.Groups[1].Value))
            {
                if (!entities.ContainsKey(m.Groups[1].Value)) entities[m.Groups[1].Value] = PercentReference.Replace(m.Groups[3].Value, "%");
            }
            if (entities.Count == 0) return text;
            string Expand(string s, int depth) => depth > 8 ? s : EntityReference.Replace(s,
                m => entities.TryGetValue(m.Groups[1].Value, out var v) ? Expand(v, depth + 1) : m.Value);
            var end = doctype.Index + doctype.Length;
            var lineBreaks = new string('\n', doctype.Value.Count(c => c == '\n'));
            return text.Substring(0, doctype.Index) + lineBreaks + EntityReference.Replace(text.Substring(end),
                m => entities.TryGetValue(m.Groups[1].Value, out var v) ? Expand(v, 0) : m.Value);
        }

        private static readonly HashSet<string> IriKeywords = new HashSet<string>(StringComparer.Ordinal) { "@id", "@type", "@base", "@vocab" };
        private static readonly HashSet<string> WalkedKeywords = new HashSet<string>(StringComparer.Ordinal)
            { "@list", "@set", "@graph", "@reverse", "@included", "@nest" };

        /// <summary>Reads JSON text as JavaScript's JSON.parse does (strings stay strings, numbers keep their text).</summary>
        public static JToken ParseJson(string text)
        {
            using var reader = new JsonTextReader(new System.IO.StringReader(text))
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Decimal,
            };
            var token = JToken.ReadFrom(reader);
            while (reader.Read())
            {
                if (reader.TokenType != JsonToken.Comment) throw new JsonReaderException("Additional text after the JSON value");
            }
            return token;
        }

        /// <summary>
        /// Scans JSON-LD text for invalid IRIs: the values of @id, @type, @base and @vocab, term definitions inside
        /// @context, and compact IRIs used as keys. Never touched: @value and other literal values.
        /// </summary>
        public static ScanResult ScanJsonLd(string text, bool repair)
        {
            var root = ParseJson(text);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var order = new List<string>();
            var repaired = Walk(root, false, counts, order);
            var kind = repair ? LoadIssueKind.IriRepaired : LoadIssueKind.IriInvalid;
            var issues = order.Select(original =>
            {
                var at = text.IndexOf(JsonText.Quote(original), StringComparison.Ordinal);
                var line = at < 0 ? 0 : text.Substring(0, at).Count(c => c == '\n') + 1;
                return new LoadIssue(kind, line, original, Encode(original), counts[original]);
            }).ToList();
            return new ScanResult(repair && issues.Count > 0 ? repaired.ToString(Formatting.None) : text, issues);
        }

        private static JToken Walk(JToken element, bool inContext, Dictionary<string, int> counts, List<string> order)
        {
            if (element is JArray array) return new JArray(array.Select(e => Walk(e, inContext, counts, order)));
            if (element is not JObject obj) return element.DeepClone();
            var copy = new JObject();
            foreach (var property in obj.Properties())
            {
                var key = property.Name;
                var value = property.Value;
                JToken newValue;
                if (IriKeywords.Contains(key)) newValue = RepairStrings(value, counts, order);
                else if (key == "@context") newValue = Walk(value, true, counts, order);
                else if (key.StartsWith("@", StringComparison.Ordinal)) newValue = WalkedKeywords.Contains(key) ? Walk(value, inContext, counts, order) : value.DeepClone();
                else if (inContext && value.Type == JTokenType.String) newValue = new JValue(RepairString((string)value!, counts, order));
                else newValue = Walk(value, inContext, counts, order);
                var newKey = key.StartsWith("@", StringComparison.Ordinal) || key.IndexOf(':') < 0 ? key : RepairString(key, counts, order);
                if (copy.TryGetValue(newKey, out var existing))
                {
                    // a repaired key now equals an existing one: merge the values
                    var merged = new JArray();
                    foreach (var e in existing is JArray ea ? ea.ToList() : new List<JToken> { existing }) merged.Add(e);
                    foreach (var e in newValue is JArray na ? na.ToList() : new List<JToken> { newValue }) merged.Add(e);
                    copy[newKey] = merged;
                }
                else
                {
                    copy[newKey] = newValue;
                }
            }
            return copy;
        }

        private static JToken RepairStrings(JToken value, Dictionary<string, int> counts, List<string> order)
        {
            if (value.Type == JTokenType.String) return new JValue(RepairString((string)value!, counts, order));
            if (value is JArray array) return new JArray(array.Select(v => RepairStrings(v, counts, order)));
            return value.DeepClone();
        }

        private static string RepairString(string iri, Dictionary<string, int> counts, List<string> order)
        {
            var fixedIri = Encode(iri);
            if (fixedIri != iri)
            {
                if (counts.TryGetValue(iri, out var n)) counts[iri] = n + 1;
                else
                {
                    counts[iri] = 1;
                    order.Add(iri);
                }
            }
            return fixedIri;
        }

        private static (int, int) Ipv6HostRange(string iri)
        {
            var scheme = iri.IndexOf("://", StringComparison.Ordinal);
            if (scheme > 0 && scheme + 3 < iri.Length && iri[scheme + 3] == '[')
            {
                var close = iri.IndexOf(']', scheme + 3);
                if (close > 0) return (scheme + 3, close + 1);
            }
            return (0, 0);
        }

        private static int LineOf(List<int> lineStarts, int offset)
        {
            int lo = 0, hi = lineStarts.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (lineStarts[mid] <= offset) lo = mid + 1;
                else hi = mid;
            }
            return lo; // 1-based
        }

        private static bool IsHex(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
    }
}
