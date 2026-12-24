using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Alps.Api.Internal
{
    /// <summary>
    /// A valid http(s) address, kept as it was given. <see cref="Uri"/> alone does not do: it repairs invalid addresses
    /// silently and rewrites valid ones.
    /// </summary>
    internal sealed class HttpAddress
    {
        /// <summary>This version of .NET would rewrite the address; nothing was sent.</summary>
        internal sealed class CannotRequestException : IOException
        {
            public CannotRequestException(string message) : base(message)
            {
            }
        }

        // RFC 3986, plus characters outside ASCII, which are sent percent-encoded; the same addresses as in Java
        private const string Other = "[\\u00A1-\\uFFFF-[\\p{Z}\\p{Cc}]]";
        private const string PathChar = "(?:[A-Za-z0-9_.!~'()*,;:$&+=@/-]|%[0-9A-Fa-f]{2}|" + Other + ")";
        private const string QueryChar = "(?:[A-Za-z0-9_.!~'()*,;:$&+=@/?\\[\\]-]|%[0-9A-Fa-f]{2}|" + Other + ")";
        private const string Label = "[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?";

        private static readonly Regex Syntax = new Regex(
            "\\A(?<scheme>[Hh][Tt][Tt][Pp][Ss]?)://"
            + "(?<authority>(?<host>(?:" + Label + "\\.)*[A-Za-z](?:[A-Za-z0-9-]*[A-Za-z0-9])?\\.?|[0-9]{1,3}(?:\\.[0-9]{1,3}){3}|\\[[0-9A-Fa-f:.]+\\])(?::[0-9]*)?)"
            + "(?<path>/" + PathChar + "*)?(?:\\?(?<query>" + QueryChar + "*))?\\z",
            RegexOptions.CultureInvariant);

        private static readonly Regex UserInfo = new Regex("\\A[^/?#]*//[^/?#]*@", RegexOptions.CultureInvariant);

        private static readonly Regex AbsoluteIri = new Regex(
            "\\A[A-Za-z][A-Za-z0-9+.-]*:[^\\x00-\\x20\\x7F<>\"{}|\\\\^`]*\\z", RegexOptions.CultureInvariant);

        private readonly string path;

        private HttpAddress(string text, Match match)
        {
            Text = text;
            Host = match.Groups["host"].Value;
            IsHttps = match.Groups["scheme"].Length == 5;
            path = match.Groups["path"].Value;
            Query = match.Groups["query"].Success ? match.Groups["query"].Value : null;
            foreach (var part in (Query ?? "").Split('&'))
            {
                if (!part.StartsWith("graph=", StringComparison.Ordinal)) continue;
                Graph = WebUtility.UrlDecode(part.Substring(6));
                break;
            }
        }

        public string Text { get; }

        public string Host { get; }

        public bool IsHttps { get; }

        /// <summary>The query as given, without the question mark; null if there is none.</summary>
        public string? Query { get; }

        /// <summary>The graph a Graph Store Protocol address names, or null.</summary>
        private string? Graph { get; }

        /// <exception cref="ArgumentException">Not a valid address, or one with a user name or password.</exception>
        public static HttpAddress Parse(string address)
        {
            // Messages leave out an address that may contain a password: "https://user:a/b@host/" has one, too.
            if (UserInfo.IsMatch(address))
            {
                throw new ArgumentException("An address must not contain a user name or password; use credentials", nameof(address));
            }
            var match = Syntax.Match(address);
            if (match.Success && IsUsable(address, match.Groups["host"].Value)) return new HttpAddress(address, match);
            throw new ArgumentException("Not a valid http(s) address of a model (are special characters percent-encoded?)"
                + (address.IndexOf('@') < 0 ? ": " + address : ""), nameof(address));
        }

        private static bool IsUsable(string address, string host) =>
            Uri.TryCreate(address, UriKind.Absolute, out _) && (host[0] < '0' || host[0] > '9' || host.Trim("0123456789.".ToCharArray()).Length > 0
                || IPAddress.TryParse(host, out _));

        /// <summary>Whether the host is this computer, by its name or literal address; names are not looked up.</summary>
        public bool IsThisComputer => IsLocal(Host);

        public static bool IsLocal(string host)
        {
            var h = host.ToLowerInvariant();
            return h == "localhost" || h.EndsWith(".localhost", StringComparison.Ordinal) || h == "[::1]"
                || Regex.IsMatch(h, "\\A127\\.[0-9]{1,3}\\.[0-9]{1,3}\\.[0-9]{1,3}\\z");
        }

        /// <summary>The base IRI of the stored model: its graph's IRI, else its address.</summary>
        public string BaseIri
        {
            get
            {
                if (Graph != null && AbsoluteIri.IsMatch(Graph)) return Graph;
                var query = Text.IndexOf('?');
                return query < 0 ? Text : Text.Substring(0, query);
            }
        }

        /// <summary>The format the address's file name tells; null for a graph or an unknown extension.</summary>
        public RdfFormat? FormatByName
        {
            get
            {
                if (Graph != null) return null;
                var decoded = Uri.UnescapeDataString(path);
                return RdfFormats.FromFileName(decoded.Substring(decoded.LastIndexOf('/') + 1));
            }
        }

        /// <summary>The format to write: that of the file name, else canonical Turtle.</summary>
        public RdfFormat FormatToWrite
        {
            get
            {
                var byName = FormatByName ?? RdfFormat.Turtle;
                return byName == RdfFormat.Turtle ? RdfFormat.CanonicalTurtle : byName;
            }
        }

        /// <summary>A query parameter's value, percent-encoded exactly as the other libraries do.</summary>
        public static string EncodeParameter(string value)
        {
            var result = new StringBuilder();
            foreach (var b in Encoding.UTF8.GetBytes(value))
            {
                if (IsAsciiLetterOrDigit((char)b) || b == '.' || b == '-' || b == '*' || b == '_') result.Append((char)b);
                else AppendEscaped(result, b);
            }
            return result.ToString();
        }

        // ---------------------------------------------------------------- requests

        /// <summary>
        /// The <see cref="Uri"/> to request, which the server gets exactly as given (characters a request cannot have are
        /// percent-encoded).
        /// </summary>
        /// <exception cref="CannotRequestException">This version of .NET would ask for another address.</exception>
        public static Uri RequestUri(string address)
        {
            var text = Escape(address);
            var start = text.IndexOf("//", StringComparison.Ordinal) + 2;
            var target = text.IndexOfAny(new[] { '/', '?' }, start);
            if (target < 0) text += "/";
            else if (text[target] == '?') text = text.Insert(target, "/");
#if NET8_0_OR_GREATER
            return new Uri(text, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
#else
            // Uri decodes needlessly encoded letters and writes %c3 as %C3, which means the same. But it resolves "/../", and .NET Framework
            // also turns %2F into / if the program was not made for 4.5 or later, as with some hosts of add-ins.
            var uri = new Uri(text);
            var given = text.Substring(target < 0 ? text.Length - 1 : target);
            if (Equivalent(uri.PathAndQuery) != Equivalent(given))
            {
                throw new CannotRequestException("This version of .NET cannot ask for " + address + ": it would ask for " + uri.PathAndQuery + " instead");
            }
            return uri;
#endif
        }

        /// <summary>The address to follow a redirect to; null if it is not http(s) or leads from https to http.</summary>
        public static string? Redirected(string address, string location)
        {
            string result;
            var pathStart = address.IndexOfAny(new[] { '/', '?' }, address.IndexOf("//", StringComparison.Ordinal) + 2);
            var origin = pathStart < 0 ? address : address.Substring(0, pathStart);
            if (location.StartsWith("//", StringComparison.Ordinal)) result = address.Substring(0, address.IndexOf(':') + 1) + location;
            else if (location.StartsWith("/", StringComparison.Ordinal)) result = origin + location;
            else if (Regex.IsMatch(location, "\\A[A-Za-z][A-Za-z0-9+.-]*:")) result = location;
            else if (Uri.TryCreate(new Uri(address), location, out var uri)) result = uri.AbsoluteUri;
            else return null;
            var fragment = result.IndexOf('#');
            if (fragment >= 0) result = result.Substring(0, fragment);
            var allowed = address.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ? "\\Ahttps://" : "\\Ahttps?://";
            return Regex.IsMatch(result, allowed, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                && !UserInfo.IsMatch(result) && Uri.TryCreate(result, UriKind.Absolute, out _) ? result : null;
        }

        private static string Escape(string address)
        {
            var result = new StringBuilder();
            foreach (var b in Encoding.UTF8.GetBytes(address))
            {
                if (b <= ' ' || b > '~' || "\"<>\\^`{|}".IndexOf((char)b) >= 0) AppendEscaped(result, b);
                else result.Append((char)b);
            }
            return result.ToString();
        }

#if !NET8_0_OR_GREATER
        /// <summary>The same text for all ways to write an address that RFC 3986 calls equivalent, but with "/../" as given.</summary>
        private static string Equivalent(string text) => Regex.Replace(text, "%[0-9A-Fa-f]{2}", m =>
        {
            var c = (char)Convert.ToInt32(m.Value.Substring(1), 16);
            return IsAsciiLetterOrDigit(c) || c == '-' || c == '.' || c == '_' || c == '~' ? c.ToString() : m.Value.ToUpperInvariant();
        });
#endif

        private static bool IsAsciiLetterOrDigit(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';

        private static void AppendEscaped(StringBuilder result, byte b) =>
            result.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
    }
}
