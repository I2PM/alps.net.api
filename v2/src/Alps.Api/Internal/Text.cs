using System;

namespace Alps.Api.Internal
{
    /// <summary>String helpers that behave like their JavaScript counterparts in alps.typescript.api.</summary>
    internal static class Text
    {
        /// <summary>Whether a character is white space for JavaScript (\s, String.prototype.trim).</summary>
        public static bool IsJsWhitespace(char c)
        {
            switch (c)
            {
                case '\t':
                case '\n':
                case '\v':
                case '\f':
                case '\r':
                case ' ':
                case (char)0x00A0:
                case (char)0x1680:
                case (char)0x2028:
                case (char)0x2029:
                case (char)0x202F:
                case (char)0x205F:
                case (char)0x3000:
                case (char)0xFEFF:
                    return true;
                default:
                    return c >= (char)0x2000 && c <= (char)0x200A;
            }
        }

        /// <summary>Whether the text starts with a byte order mark (U+FEFF).</summary>
        public static bool StartsWithBom(string text) => text.Length > 0 && text[0] == (char)0xFEFF;

        /// <summary>String.prototype.trim.</summary>
        public static string JsTrim(string s)
        {
            int start = 0, end = s.Length;
            while (start < end && IsJsWhitespace(s[start])) start++;
            while (end > start && IsJsWhitespace(s[end - 1])) end--;
            return start == 0 && end == s.Length ? s : s.Substring(start, end - start);
        }

        /// <summary>String.prototype.trimStart.</summary>
        public static string JsTrimStart(string s)
        {
            var start = 0;
            while (start < s.Length && IsJsWhitespace(s[start])) start++;
            return start == 0 ? s : s.Substring(start);
        }

        /// <summary>
        /// The part after the last '#' or '/', unless that is empty (then the whole text): GraphDocument.localName of
        /// alps.java.api.
        /// </summary>
        public static string LocalName(string text)
        {
            var cut = Math.Max(text.LastIndexOf('#'), text.LastIndexOf('/'));
            return cut >= 0 && cut < text.Length - 1 ? text.Substring(cut + 1) : text;
        }

        /// <summary>
        /// Where Jena splits an IRI into namespace and local name (Util.splitNamespaceXML, that is SplitIRI.splitXML
        /// with XML 1.1 names): the local name is the longest NCName at the end that starts with a name start
        /// character, and does not split a %-escape. The length of the IRI when there is no local name.
        /// </summary>
        public static int JenaSplit(string iri)
        {
            var lg = iri.Length;
            if (lg == 0) return 0;
            var i = lg - 1;
            for (; i >= 1; i--)
            {
                if (!IsXml11NCNameChar(iri[i])) break;
            }
            var j = i + 1;
            if (j >= lg) return lg;
            // do not split a %-encoding
            if (j >= 2 && iri[j - 2] == '%') j++;
            if (j >= 1 && iri[j - 1] == '%')
            {
                j += 2;
                if (j > lg) return lg;
            }
            // the local name starts with a name start character ("mailto:me" splits as "mailto:m" and "e")
            for (; j < lg; j++)
            {
                if (IsXml11NCNameStart(iri[j]) && !(j == 7 && iri.StartsWith("mailto:", StringComparison.Ordinal))) break;
            }
            return j;
        }

        /// <summary>Jena's Resource.getLocalName: the part after <see cref="JenaSplit"/> (possibly empty).</summary>
        public static string JenaLocalName(string iri) => iri.Substring(JenaSplit(iri));

        /// <summary>Jena's Resource.getNameSpace: the part before <see cref="JenaSplit"/>.</summary>
        public static string JenaNamespace(string iri) => iri.Substring(0, JenaSplit(iri));

        /// <summary>XML 1.1 NCNameStartChar for one UTF-16 code unit (surrogates are not), as Jena's XML11Char.</summary>
        private static bool IsXml11NCNameStart(char c) =>
            (c >= 'A' && c <= 'Z') || c == '_' || (c >= 'a' && c <= 'z')
            || (c >= 0xC0 && c <= 0xD6) || (c >= 0xD8 && c <= 0xF6) || (c >= 0xF8 && c <= 0x2FF)
            || (c >= 0x370 && c <= 0x37D) || (c >= 0x37F && c <= 0x1FFF) || (c >= 0x200C && c <= 0x200D)
            || (c >= 0x2070 && c <= 0x218F) || (c >= 0x2C00 && c <= 0x2FEF) || (c >= 0x3001 && c <= 0xD7FF)
            || (c >= 0xF900 && c <= 0xFDCF) || (c >= 0xFDF0 && c <= 0xFFFD);

        /// <summary>XML 1.1 NCNameChar for one UTF-16 code unit, as Jena's XML11Char.</summary>
        private static bool IsXml11NCNameChar(char c) =>
            IsXml11NCNameStart(c) || c == '-' || c == '.' || (c >= '0' && c <= '9') || c == 0xB7
            || (c >= 0x300 && c <= 0x36F) || (c >= 0x203F && c <= 0x2040);
    }
}
