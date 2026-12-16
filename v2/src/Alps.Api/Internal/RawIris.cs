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
        // <...> in Turtle (with \u and \U escapes); attribute values in RDF/XML
        private static readonly Regex TurtleIri = new Regex(@"<((?:[^<>""{}|^`\\\x00-\x20]|\\u[0-9A-Fa-f]{4}|\\U[0-9A-Fa-f]{8})*)>");
        private static readonly Regex TurtleBase = new Regex(@"(?:@base|(?<![\w:])BASE)\s*<([^<>\s]*)>", RegexOptions.IgnoreCase);
        private static readonly Regex XmlAttribute = new Regex(@"([\w.:-]+)\s*=\s*(?:""([^""<]*)""|'([^'<]*)')");
        private static readonly Regex XmlReference = new Regex(@"&(#x[0-9A-Fa-f]+|#[0-9]+|amp|lt|gt|quot|apos);");
        private static readonly Regex Uric = new Regex(@"^(?:([A-Za-z][A-Za-z0-9+.-]*):)?(?://([^/?#]*))?([^?#]*)(?:\?([^#]*))?(?:#(.*))?$", RegexOptions.Singleline);

        private readonly Dictionary<string, string?> byDotNetForm = new Dictionary<string, string?>(StringComparer.Ordinal);
        private readonly HashSet<string> written = new HashSet<string>(StringComparer.Ordinal);

        // namespaces (written IRIs ending in '#' or '/') that dotNetRDF writes differently: prefixed names and XML
        // element names are the namespace's form followed by the local name as written
        private readonly List<KeyValuePair<string, string>> namespaces = new List<KeyValuePair<string, string>>();

        private RawIris()
        {
        }

        /// <summary>The IRIs written in a Turtle or RDF/XML text, resolved against the base and the bases the text sets.</summary>
        public static RawIris Of(string text, RdfFormat format, string baseIri)
        {
            var result = new RawIris();
            var references = new List<string>();
            var bases = new List<string> { baseIri };
            if (format == RdfFormat.Turtle)
            {
                foreach (Match m in TurtleIri.Matches(text)) references.Add(UnescapeTurtle(m.Groups[1].Value));
                foreach (Match m in TurtleBase.Matches(text)) bases.Add(Resolve(baseIri, UnescapeTurtle(m.Groups[1].Value)));
            }
            else
            {
                foreach (Match m in XmlAttribute.Matches(text))
                {
                    var value = UnescapeXml(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                    var name = m.Groups[1].Value;
                    if (name == "ID" || name.EndsWith(":ID", StringComparison.Ordinal)) value = "#" + value;
                    references.Add(value);
                    if (name == "xml:base") bases.Add(Resolve(baseIri, value));
                }
            }
            foreach (var reference in references)
            {
                foreach (var b in bases) result.Add(Resolve(b, reference));
            }
            return result;
        }

        /// <summary>The IRI as Jena reads it, for an IRI as dotNetRDF gives it.</summary>
        public string Restore(string iri)
        {
            if (written.Contains(iri)) return iri;
            if (byDotNetForm.TryGetValue(iri, out var raw)) return raw ?? iri;
            KeyValuePair<string, string>? best = null;
            foreach (var ns in namespaces)
            {
                if (iri.StartsWith(ns.Key, StringComparison.Ordinal) && (best == null || ns.Key.Length > best.Value.Key.Length)) best = ns;
            }
            return best == null ? iri : best.Value.Value + iri.Substring(best.Value.Key.Length);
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
                    namespaces.Add(new KeyValuePair<string, string>(dotNet, iri));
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
            var input = path;
            var output = new StringBuilder(path.Length);
            while (input.Length > 0)
            {
                if (input.StartsWith("../", StringComparison.Ordinal)) input = input.Substring(3);
                else if (input.StartsWith("./", StringComparison.Ordinal)) input = input.Substring(2);
                else if (input.StartsWith("/./", StringComparison.Ordinal)) input = input.Substring(2);
                else if (input == "/.") input = "/";
                else if (input.StartsWith("/../", StringComparison.Ordinal) || input == "/..")
                {
                    input = input == "/.." ? "/" : input.Substring(3);
                    var s = output.ToString();
                    var cut = s.LastIndexOf('/');
                    output.Length = cut < 0 ? 0 : cut;
                }
                else if (input == "." || input == "..") input = "";
                else
                {
                    var next = input.IndexOf('/', input[0] == '/' ? 1 : 0);
                    var segment = next < 0 ? input : input.Substring(0, next);
                    output.Append(segment);
                    input = next < 0 ? "" : input.Substring(next);
                }
            }
            return output.ToString();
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
                    var code = long.Parse(s.Substring(i + 2, n), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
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
