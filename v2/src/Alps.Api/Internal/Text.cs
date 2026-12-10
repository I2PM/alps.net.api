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

        /// <summary>The part after the last '#' or '/'.</summary>
        public static string LocalName(string text) =>
            text.Substring(Math.Max(text.LastIndexOf('#'), text.LastIndexOf('/')) + 1);
    }
}
