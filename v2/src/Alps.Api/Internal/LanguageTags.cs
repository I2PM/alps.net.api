using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Alps.Api.Internal
{
    /// <summary>
    /// Language tags as Jena (alps.java.api) reads them. Jena accepts any tag in RDF/XML, Turtle and N-Triples and
    /// writes it in its own case (LangTagX.formatLanguageTag): a tag that parses as RFC 5646 in the case of BCP 47
    /// (<c>EN-us</c> becomes <c>en-US</c>, <c>zh-hant-tw</c> <c>zh-Hant-TW</c>), else a tag of letters, digits and
    /// '-' subtag by subtag, else unchanged (<c>en_US</c>). JSON-LD (Titanium) keeps only well-formed tags, lowercased
    /// and then formatted. dotNetRDF lowercases every tag (and JSON-LD drops some well-formed ones), so the tags as
    /// written are collected from the text and given back in Jena's form. Checked against Jena on about 20,000 tags.
    /// </summary>
    internal sealed class LanguageTags
    {
        private static readonly string[] Grandfathered =
        {
            "en-GB-oed", "i-ami", "i-bnn", "i-default", "i-enochian", "i-hak", "i-klingon", "i-lux", "i-mingo", "i-navajo",
            "i-pwn", "i-tao", "i-tay", "i-tsu", "sgn-BE-FR", "sgn-BE-NL", "sgn-CH-DE", "art-lojban", "cel-gaulish",
            "no-bok", "no-nyn", "zh-guoyu", "zh-hakka", "zh-min", "zh-min-nan", "zh-xiang",
        };

        private static readonly Regex XmlLang = new Regex(@"xml:lang\s*=\s*(?:""([^""<]*)""|'([^'<]*)')");
        private static readonly Regex TurtleLang = new Regex(@"(?<=[""'])@([A-Za-z]+(?:-[A-Za-z0-9]+)*)");
        private static readonly Regex XmlReference = new Regex(@"&(#x[0-9A-Fa-f]+|#[0-9]+|amp|lt|gt|quot|apos);");

        // the tag as dotNetRDF gives it (lowercase) -> as Jena gives it; null where two written tags differ
        private readonly Dictionary<string, string?> byLowercase = new Dictionary<string, string?>(StringComparer.Ordinal);

        private LanguageTags()
        {
        }

        /// <summary>The language tags written in an RDF/XML, Turtle or N-Triples text.</summary>
        public static LanguageTags Of(string text, RdfFormat format)
        {
            var result = new LanguageTags();
            if (format == RdfFormat.RdfXml)
            {
                foreach (Match m in XmlLang.Matches(text)) result.Add(UnescapeXml(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value));
            }
            else
            {
                foreach (Match m in TurtleLang.Matches(text)) result.Add(m.Groups[1].Value);
            }
            return result;
        }

        private static readonly Regex JsonLanguage = new Regex(@"(""@language""\s*:\s*)""((?:[^""\\]|\\.)*)""");

        /// <summary>
        /// JSON-LD text whose "@language" values are replaced so that dotNetRDF reads them as Titanium does: a tag
        /// Titanium keeps becomes a placeholder dotNetRDF keeps too (and that <see cref="Restore"/> gives back in
        /// Jena's form), a tag Titanium drops becomes one dotNetRDF drops ("x"). Tags as keys of language maps are left
        /// to dotNetRDF.
        /// </summary>
        public static LanguageTags ForJsonLd(ref string text)
        {
            var result = new LanguageTags();
            var placeholders = new Dictionary<string, string>(StringComparer.Ordinal);
            text = JsonLanguage.Replace(text, m =>
            {
                string written;
                try
                {
                    written = Newtonsoft.Json.Linq.JToken.Parse("\"" + m.Groups[2].Value + "\"").ToString();
                }
                catch (Newtonsoft.Json.JsonException)
                {
                    return m.Value;
                }
                if (!IsWellFormedForJsonLd(written)) return m.Groups[1].Value + "\"x\"";
                var jena = Format(written.ToLowerInvariant());
                if (!placeholders.TryGetValue(jena, out var placeholder))
                {
                    placeholder = Placeholder(placeholders.Count);
                    placeholders[jena] = placeholder;
                    result.byLowercase[placeholder.ToLowerInvariant()] = jena;
                }
                return m.Groups[1].Value + "\"" + placeholder + "\"";
            });
            return result;
        }

        /// <summary>A distinct tag that dotNetRDF reads: a private-use language (qaa-qtz) and a script, qaa-Aaaa, qaa-Aaab, ...</summary>
        private static string Placeholder(int n)
        {
            var script = new char[4];
            for (var i = 3; i >= 0; i--)
            {
                script[i] = (char)('a' + n % 26);
                n /= 26;
            }
            script[0] = char.ToUpperInvariant(script[0]);
            return "q" + (char)('a' + n / 26 % 20) + (char)('a' + n % 26) + "-" + new string(script);
        }

        private void Add(string written)
        {
            var key = written.ToLowerInvariant();
            var jena = Format(written);
            if (byLowercase.TryGetValue(key, out var known))
            {
                if (known != jena) byLowercase[key] = null;
            }
            else
            {
                byLowercase[key] = jena;
            }
        }

        /// <summary>A tag as dotNetRDF gives it, as Jena gives it.</summary>
        public string Restore(string tag) =>
            byLowercase.TryGetValue(tag.ToLowerInvariant(), out var jena) && jena != null ? jena : Format(tag);

        /// <summary>Jena's LangTagX.formatLanguageTag.</summary>
        public static string Format(string tag)
        {
            if (tag.Length == 0) return tag;
            return Rfc5646(tag) ?? Basic(tag) ?? tag;
        }

        /// <summary>
        /// Whether JSON-LD (Titanium, as used by Jena) keeps a value with this tag: RFC 5646 well-formed, without the
        /// grandfathered tags; a value with another tag is dropped.
        /// </summary>
        public static bool IsWellFormedForJsonLd(string tag)
        {
            var parts = tag.Split('-');
            var n = parts.Length;
            foreach (var p in parts)
            {
                if (p.Length == 0) return false;
            }
            if (Lower(parts[0]) == "x") return n >= 2 && AllAlnum(parts, 1, 1, 8);
            var language = parts[0];
            if (!IsAlpha(language) || language.Length < 2 || language.Length > 8) return false;
            var i = 1;
            if (language.Length <= 3)
            {
                for (var k = 0; k < 3 && i < n && IsAlpha(parts[i]) && parts[i].Length == 3; k++) i++;
            }
            if (i < n && IsAlpha(parts[i]) && parts[i].Length == 4) i++;
            if (i < n && IsRegion(parts[i])) i++;
            while (i < n && (IsAlnum(parts[i], 5, 8) || (parts[i].Length == 4 && IsDigit(parts[i][0]) && IsAlnum(parts[i], 4, 4)))) i++;
            while (i < n && parts[i].Length == 1 && IsAlnum(parts[i], 1, 1) && Lower(parts[i]) != "x")
            {
                i++;
                var k = 0;
                for (; i < n && IsAlnum(parts[i], 2, 8); k++) i++;
                if (k == 0) return false;
            }
            if (i < n && Lower(parts[i]) == "x")
            {
                i++;
                var k = 0;
                for (; i < n && IsAlnum(parts[i], 1, 8); k++) i++;
                if (k == 0) return false;
            }
            return i == n;
        }

        /// <summary>Jena's RFC 5646 parse, formatted; null where it fails.</summary>
        private static string? Rfc5646(string tag)
        {
            foreach (var g in Grandfathered)
            {
                if (string.Equals(g, tag, StringComparison.OrdinalIgnoreCase)) return g;
            }
            var parts = tag.Split('-');
            var n = parts.Length;
            var out_ = new List<string>(n);
            if (Lower(parts[0]) == "x")
            {
                if (n < 2 || !AllAlnum(parts, 1, 1, 8)) return null;
                return Lower(tag);
            }
            var language = parts[0];
            if (!IsAlpha(language) || language.Length < 2 || language.Length > 8) return null;
            out_.Add(Lower(language));
            var i = 1;
            if (language.Length <= 3)
            {
                while (i < n && IsAlpha(parts[i]) && parts[i].Length == 3) out_.Add(Lower(parts[i++]));
            }
            if (i < n && IsAlpha(parts[i]) && parts[i].Length == 4)
            {
                out_.Add(Title(parts[i++]));
            }
            else if (i < n && parts[i].Length == 4 && IsAlnum(parts[i], 4, 4) && !IsDigit(parts[i][0]))
            {
                return null;
            }
            if (i < n && IsRegion(parts[i])) out_.Add(parts[i++].ToUpperInvariant());
            while (i < n && IsAlnum(parts[i], 4, 8)) out_.Add(Lower(parts[i++]));
            var singletons = new HashSet<string>(StringComparer.Ordinal);
            while (i < n && parts[i].Length == 1 && IsAlnum(parts[i], 1, 1) && Lower(parts[i]) != "x")
            {
                if (!singletons.Add(Lower(parts[i]))) return null;
                out_.Add(Lower(parts[i++]));
                var k = 0;
                for (; i < n && IsAlnum(parts[i], 2, 8); k++) out_.Add(Lower(parts[i++]));
                if (k == 0) return null;
            }
            if (i < n && Lower(parts[i]) == "x")
            {
                out_.Add("x");
                i++;
                var k = 0;
                for (; i < n && IsAlnum(parts[i], 1, 8); k++) out_.Add(Lower(parts[i++]));
                if (k == 0) return null;
            }
            return i == n ? string.Join("-", out_) : null;
        }

        /// <summary>Jena's LangTags.basicFormat; null where it fails (a character other than A-Z, 0-9, '-', or a final '-').</summary>
        private static string? Basic(string tag)
        {
            if (tag[tag.Length - 1] == '-') return null;
            foreach (var c in tag)
            {
                if (!(IsAsciiLetter(c) || IsDigit(c) || c == '-')) return null;
            }
            var parts = tag.Split('-');
            var out_ = new StringBuilder(tag.Length);
            var afterSingleton = false;
            for (var i = 0; i < parts.Length; i++)
            {
                var sub = parts[i];
                if (i > 0) out_.Append('-');
                if (i == 0 || afterSingleton) out_.Append(Lower(sub));
                else if (sub.Length == 2) out_.Append(sub.ToUpperInvariant());
                else if (sub.Length == 4) out_.Append(Title(sub));
                else out_.Append(Lower(sub));
                if (i > 0 && sub.Length == 1) afterSingleton = true;
            }
            return out_.ToString();
        }

        private static bool IsRegion(string s) => (s.Length == 2 && IsAlpha(s)) || (s.Length == 3 && IsDigit(s[0]) && IsDigit(s[1]) && IsDigit(s[2]));

        private static bool AllAlnum(string[] parts, int from, int min, int max)
        {
            for (var i = from; i < parts.Length; i++)
            {
                if (!IsAlnum(parts[i], min, max)) return false;
            }
            return true;
        }

        private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        private static bool IsDigit(char c) => c >= '0' && c <= '9';

        private static bool IsAlpha(string s)
        {
            if (s.Length == 0) return false;
            foreach (var c in s)
            {
                if (!IsAsciiLetter(c)) return false;
            }
            return true;
        }

        private static bool IsAlnum(string s, int min, int max)
        {
            if (s.Length < min || s.Length > max) return false;
            foreach (var c in s)
            {
                if (!IsAsciiLetter(c) && !IsDigit(c)) return false;
            }
            return true;
        }

        private static string Lower(string s)
        {
            var chars = s.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (chars[i] >= 'A' && chars[i] <= 'Z') chars[i] = (char)(chars[i] + 32);
            }
            return new string(chars);
        }

        private static string Title(string s)
        {
            var lower = Lower(s);
            return lower.Length == 0 ? lower : char.ToUpperInvariant(lower[0]) + lower.Substring(1);
        }

        private static string UnescapeXml(string s) => s.IndexOf('&') < 0 ? s : XmlReference.Replace(s, m =>
        {
            switch (m.Groups[1].Value)
            {
                case "amp": return "&";
                case "lt": return "<";
                case "gt": return ">";
                case "quot": return "\"";
                case "apos": return "'";
                default: return m.Value;
            }
        });
    }
}
