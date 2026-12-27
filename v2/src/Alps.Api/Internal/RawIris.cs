using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Alps.Api.Internal
{
    /// <summary>
    /// IRIs as Jena reads them from Turtle and RDF/XML. dotNetRDF resolves IRIs in these formats through
    /// <see cref="Uri.AbsoluteUri"/>, which percent-encodes non-ASCII characters (<c>#ÜberSubject</c> becomes
    /// <c>#%C3%9CberSubject</c>), lowercases the scheme and host, drops a default port and decodes escaped unreserved
    /// characters. Jena keeps an IRI as written, only resolved against the base (RFC 3986, with dot segments removed).
    /// This collects the IRIs written in the text, resolves them as Jena does, and maps dotNetRDF's form of each back
    /// to it. An IRI that is not found (or whose form two written IRIs share) keeps dotNetRDF's form.
    /// </summary>
    internal sealed class RawIris
    {
        // <...> in Turtle (with \u and \U escapes); attribute values in RDF/XML (names are only tried from their start:
        // else a long text without '=' would take quadratic time)
        private static readonly Regex TurtleIri = new Regex(@"^<((?:[^<>""{}|^`\\\x00-\x20]|\\u[0-9A-Fa-f]{4}|\\U[0-9A-Fa-f]{8})*)>\z");
        private static readonly Regex XmlAttribute = new Regex(@"(?<![\w.:-])([\w.:-]+)\s*=\s*(?:""([^""<]*)""|'([^'<]*)')");
        private static readonly Regex XmlReference = new Regex(@"&(#x[0-9A-Fa-f]+|#[0-9]+|amp|lt|gt|quot|apos);");
        private static readonly Regex Uric = new Regex(@"^(?:([A-Za-z][A-Za-z0-9+.-]*):)?(?://([^/?#]*))?([^?#]*)(?:\?([^#]*))?(?:#(.*))?$", RegexOptions.Singleline);

        private readonly Dictionary<string, string?> byDotNetForm = new Dictionary<string, string?>(StringComparer.Ordinal);
        private readonly HashSet<string> written = new HashSet<string>(StringComparer.Ordinal);

        // namespaces (written IRIs ending in '#' or '/') that dotNetRDF writes differently: prefixed names and XML
        // element names are the namespace's form followed by the local name as written
        private readonly List<Namespace> namespaces = new List<Namespace>();

        private RawIris()
        {
        }

        /// <summary>The IRIs written in a Turtle or RDF/XML text, each resolved against the base in force where it is.</summary>
        public static RawIris Of(string text, RdfFormat format, string baseIri)
        {
            var result = new RawIris();
            if (format == RdfFormat.Turtle) result.AddTurtle(text, baseIri);
            else result.AddXml(text, baseIri);
            result.LinkNamespaces();
            return result;
        }

        private void AddTurtle(string text, string baseIri)
        {
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\\') i++;
                else if (c == '#') i = DocumentLimits.After(text, "\n", i) - 1;
                else if (c == '"' || c == '\'') i = DocumentLimits.TurtleStringEnd(text, i) - 1;
                else if (c == '<' && !DocumentLimits.At(text, i, "<<"))
                {
                    var end = DocumentLimits.After(text, ">", i);
                    var m = TurtleIri.Match(text.Substring(i, end - i));
                    if (m.Success)
                    {
                        var iri = Resolve(baseIri, UnescapeTurtle(m.Groups[1].Value));
                        Add(iri);
                        if (IsAfterBase(text, i)) baseIri = iri;
                    }
                    i = end - 1;
                }
            }
        }

        /// <summary>Whether the IRI at <paramref name="i"/> follows <c>@base</c> or <c>BASE</c>.</summary>
        private static bool IsAfterBase(string text, int i)
        {
            while (i > 0 && char.IsWhiteSpace(text[i - 1])) i--;
            return i >= 4 && string.Compare(text, i - 4, "base", 0, 4, StringComparison.OrdinalIgnoreCase) == 0
                && (i == 4 || text[i - 5] == '@' || !(char.IsLetterOrDigit(text[i - 5]) || text[i - 5] == '_' || text[i - 5] == ':'));
        }

        private void AddXml(string text, string baseIri)
        {
            var bases = new Stack<string>(); // of the open elements
            bases.Push(baseIri);
            for (var i = text.IndexOf('<'); i >= 0 && i < text.Length; i = text.IndexOf('<', i))
            {
                var end = DocumentLimits.MarkupEnd(text, i, out var isTag);
                if (isTag && DocumentLimits.At(text, i, "</"))
                {
                    if (bases.Count > 1) bases.Pop();
                }
                else if (isTag)
                {
                    var current = bases.Peek();
                    var references = new List<string>();
                    foreach (Match m in XmlAttribute.Matches(text.Substring(i, end - i)))
                    {
                        var value = UnescapeXml(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                        var name = m.Groups[1].Value;
                        if (name == "ID" || name.EndsWith(":ID", StringComparison.Ordinal)) value = "#" + value;
                        references.Add(value);
                        if (name == "xml:base") current = Resolve(bases.Peek(), value);
                    }
                    foreach (var reference in references) Add(Resolve(current, reference));
                    if (text[end - 2] != '/') bases.Push(current);
                }
                i = end;
            }
        }

        /// <summary>The IRI as Jena reads it, for an IRI as dotNetRDF gives it.</summary>
        public string Restore(string iri)
        {
            if (written.Contains(iri)) return iri;
            if (byDotNetForm.TryGetValue(iri, out var raw)) return raw ?? iri;
            // The longest namespace the IRI starts with. In sorted order, the last one not after the IRI starts with it,
            // too, and what both have in common shows which of its enclosing namespaces it is.
            int lo = 0, hi = namespaces.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (string.CompareOrdinal(namespaces[mid].Form, iri) <= 0) lo = mid + 1;
                else hi = mid;
            }
            if (lo == 0) return iri;
            var ns = namespaces[lo - 1];
            var common = 0;
            while (common < ns.Form.Length && common < iri.Length && ns.Form[common] == iri[common]) common++;
            while (ns != null && ns.Form.Length > common) ns = ns.Enclosing;
            return ns == null ? iri : ns.Written + iri.Substring(ns.Form.Length);
        }

        /// <summary>Sorts the namespaces and links each to the longest other one it starts with.</summary>
        private void LinkNamespaces()
        {
            namespaces.Sort((a, b) => string.CompareOrdinal(a.Form, b.Form));
            Namespace? previous = null;
            foreach (var ns in namespaces)
            {
                while (previous != null && !ns.Form.StartsWith(previous.Form, StringComparison.Ordinal)) previous = previous.Enclosing;
                ns.Enclosing = previous;
                previous = ns;
            }
        }

        private sealed class Namespace
        {
            public Namespace(string form, string written)
            {
                Form = form;
                Written = written;
            }

            /// <summary>As dotNetRDF writes it.</summary>
            public string Form { get; }

            public string Written { get; }

            public Namespace? Enclosing { get; set; }
        }

        private void Add(string iri)
        {
            if (!written.Add(iri)) return;
            string dotNet;
            try
            {
                var uri = new Uri(iri, UriKind.RelativeOrAbsolute);
                if (!uri.IsAbsoluteUri) return;
                dotNet = uri.AbsoluteUri;
            }
            catch (UriFormatException)
            {
                return;
            }
            if (dotNet == iri) return;
            if (byDotNetForm.TryGetValue(dotNet, out var known))
            {
                if (known != iri) byDotNetForm[dotNet] = null; // two written IRIs with the same form: undecided
            }
            else
            {
                byDotNetForm[dotNet] = iri;
                if (iri.EndsWith("#", StringComparison.Ordinal) || iri.EndsWith("/", StringComparison.Ordinal))
                {
                    namespaces.Add(new Namespace(dotNet, iri));
                }
            }
        }

        /// <summary>Resolves a reference against a base as RFC 3986 (section 5.2) and Jena do, without normalizing.</summary>
        internal static string Resolve(string baseIri, string reference)
        {
            var r = Uric.Match(reference);
            if (!r.Success) return reference;
            string? scheme, authority, path, query;
            if (r.Groups[1].Success)
            {
                scheme = r.Groups[1].Value;
                authority = r.Groups[2].Success ? r.Groups[2].Value : null;
                path = RemoveDotSegments(r.Groups[3].Value);
                query = r.Groups[4].Success ? r.Groups[4].Value : null;
            }
            else
            {
                var b = Uric.Match(baseIri);
                if (!b.Success || !b.Groups[1].Success) return reference;
                scheme = b.Groups[1].Value;
                if (r.Groups[2].Success)
                {
                    authority = r.Groups[2].Value;
                    path = RemoveDotSegments(r.Groups[3].Value);
                    query = r.Groups[4].Success ? r.Groups[4].Value : null;
                }
                else
                {
                    authority = b.Groups[2].Success ? b.Groups[2].Value : null;
                    var refPath = r.Groups[3].Value;
                    if (refPath.Length == 0)
                    {
                        path = b.Groups[3].Value;
                        query = r.Groups[4].Success ? r.Groups[4].Value : b.Groups[4].Success ? b.Groups[4].Value : null;
                    }
                    else
                    {
                        if (refPath[0] == '/')
                        {
                            path = RemoveDotSegments(refPath);
                        }
                        else
                        {
                            var basePath = b.Groups[3].Value;
                            var merged = authority != null && basePath.Length == 0
                                ? "/" + refPath
                                : basePath.Substring(0, basePath.LastIndexOf('/') + 1) + refPath;
                            path = RemoveDotSegments(merged);
                        }
                        query = r.Groups[4].Success ? r.Groups[4].Value : null;
                    }
                }
            }
            var out_ = new StringBuilder(reference.Length + baseIri.Length);
            out_.Append(scheme).Append(':');
            if (authority != null) out_.Append("//").Append(authority);
            out_.Append(path);
            if (query != null) out_.Append('?').Append(query);
            if (r.Groups[5].Success) out_.Append('#').Append(r.Groups[5].Value);
            return out_.ToString();
        }

        /// <summary>RFC 3986 section 5.2.4.</summary>
        private static string RemoveDotSegments(string path)
        {
            if (path.IndexOf('.') < 0) return path;
            var output = new char[path.Length + 1];
            var n = 0;
            var i = 0;
            bool Rest(string s) => path.Length - i == s.Length && DocumentLimits.At(path, i, s);
            while (i < path.Length)
            {
                if (DocumentLimits.At(path, i, "../")) i += 3;
                else if (DocumentLimits.At(path, i, "./") || DocumentLimits.At(path, i, "/./")) i += 2;
                else if (Rest("/."))
                {
                    output[n++] = '/';
                    break;
                }
                else if (DocumentLimits.At(path, i, "/../") || Rest("/.."))
                {
                    while (n > 0 && output[--n] != '/')
                    {
                    }
                    i += 3;
                    if (i < path.Length) continue;
                    output[n++] = '/';
                }
                else if (Rest(".") || Rest("..")) break;
                else
                {
                    do output[n++] = path[i++];
                    while (i < path.Length && path[i] != '/');
                }
            }
            return new string(output, 0, n);
        }

        private static string UnescapeTurtle(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var out_ = new StringBuilder(s.Length);
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length && (s[i + 1] == 'u' || s[i + 1] == 'U'))
                {
                    var n = s[i + 1] == 'u' ? 4 : 8;
                    var code = long.Parse(s.Substring(i + 2, n), NumberStyles.HexNumber, CultureInfo.InvariantCulture); // checked by TurtleIri
                    if (code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF)) return s; // not an IRI the parser reads
                    out_.Append(char.ConvertFromUtf32((int)code));
                    i += n + 1;
                }
                else
                {
                    out_.Append(s[i]);
                }
            }
            return out_.ToString();
        }

        private static string UnescapeXml(string s) => s.IndexOf('&') < 0 ? s : XmlReference.Replace(s, m =>
        {
            var name = m.Groups[1].Value;
            switch (name)
            {
                case "amp": return "&";
                case "lt": return "<";
                case "gt": return ">";
                case "quot": return "\"";
                case "apos": return "'";
            }
            var hex = name.StartsWith("#x", StringComparison.Ordinal);
            if (!long.TryParse(name.Substring(hex ? 2 : 1), hex ? NumberStyles.HexNumber : NumberStyles.None,
                    CultureInfo.InvariantCulture, out var code)) return m.Value;
            return code <= 0x10FFFF && (code < 0xD800 || code > 0xDFFF) ? char.ConvertFromUtf32((int)code) : m.Value;
        });
    }
}
