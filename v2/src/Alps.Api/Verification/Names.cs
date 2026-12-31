using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Alps.Api.Verification
{
    /// <summary>Names of elements for people.</summary>
    internal static class Names
    {
        /// <summary>Java's \s.</summary>
        private static readonly Regex Whitespace = new Regex("[ \t\n\u000b\f\r]+", RegexOptions.CultureInvariant);

        /// <summary>The label, else the ID, else the local name; on one line.</summary>
        public static string Of(PassElement e)
        {
            var name = e.Label;
            if (IsBlank(name)) name = e.Id;
            if (IsBlank(name)) name = Local(e.Iri);
            return Whitespace.Replace(Strip(name!), " ");
        }

        public static string Quoted(PassElement e) => "\"" + Of(e) + "\"";

        /// <summary>The names in quotation marks, separated by commas.</summary>
        public static string Quoted(IEnumerable<PassElement> elements) => string.Join(", ", elements.Select(Quoted));

        public static string Local(string iri) => iri.Substring(Namespace(iri).Length);

        /// <summary>The IRI up to and including the last #, or else the last /.</summary>
        public static string Namespace(string iri)
        {
            var cut = iri.LastIndexOf('#');
            return iri.Substring(0, (cut >= 0 ? cut : iri.LastIndexOf('/')) + 1);
        }

        /// <summary>The name of a kind in a text: "choice segment".</summary>
        public static string OfKind(Enum kind) => kind.ToConstantName().ToLowerInvariant().Replace('_', ' ');

        /// <summary>A list as Java writes it: [a, b].</summary>
        public static string List(IEnumerable<string> texts) => "[" + string.Join(", ", texts) + "]";

        private static bool IsBlank(string? s) => s == null || Strip(s).Length == 0;

        /// <summary>Java's String.strip, which keeps no-break spaces.</summary>
        public static string Strip(string s)
        {
            int start = 0, end = s.Length;
            while (start < end && IsWhitespace(s[start])) start++;
            while (end > start && IsWhitespace(s[end - 1])) end--;
            return s.Substring(start, end - start);
        }

        /// <summary>Java's Character.isWhitespace.</summary>
        private static bool IsWhitespace(char c) => c == ' ' || c >= '\t' && c <= '\r' || c >= '\u001c' && c <= '\u001f' || c == '\u1680'
            || c >= '\u2000' && c <= '\u200a' && c != '\u2007' || c == '\u2028' || c == '\u2029' || c == '\u205f' || c == '\u3000';
    }
}
