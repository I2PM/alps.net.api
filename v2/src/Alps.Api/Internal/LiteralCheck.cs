using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Alps.Api.Internal
{
    /// <summary>
    /// Finds literals that do not match their datatype (port of alps.java.api's LiteralCheck). Such values are kept
    /// unchanged and only reported, because applications that compute with them would fail.
    /// </summary>
    internal static class LiteralCheck
    {
        private const string Xsd = "http://www.w3.org/2001/XMLSchema#";

        // The patterns of alps.typescript.api, with JavaScript's ASCII \d spelled out and \z for JavaScript's $.
        private static readonly Regex Integer = new Regex("^[+-]?[0-9]+\\z");
        private const string DecimalPattern = "^[+-]?([0-9]+(\\.[0-9]*)?|\\.[0-9]+)\\z";
        private const string FloatPattern = "^([+-]?([0-9]+(\\.[0-9]*)?|\\.[0-9]+)([eE][+-]?[0-9]+)?|[+-]?INF|NaN)\\z";
        private const string Timezone = "(Z|[+-](0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?";
        private const string Date = "-?([1-9][0-9]{3,}|0[0-9]{3})-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])";
        private const string Time = "(([01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](\\.[0-9]+)?|24:00:00(\\.0+)?)";

        // The XSD duration types: their XML Schema form, ASCII digits, and at most 2,147,483,647 years, months, days,
        // hours and minutes each (Jena's limit; seconds have none); spaces, tabs, line feeds and carriage returns at
        // either end (FORMAT.md in alps.conformance). The named groups are the numbers that have the limit.
        private const string Ws = "[ \\t\\n\\r]*";
        private const string Seconds = "(?:[0-9]+(?:\\.[0-9]+)?S)?";
        private static readonly Dictionary<string, Regex> Durations = new Dictionary<string, Regex>(StringComparer.Ordinal)
        {
            [Xsd + "duration"] = new Regex("^" + Ws + "-?P(?=[0-9]|T[0-9])(?:(?<n>[0-9]+)Y)?(?:(?<n>[0-9]+)M)?(?:(?<n>[0-9]+)D)?(?:T(?=[0-9])(?:(?<n>[0-9]+)H)?(?:(?<n>[0-9]+)M)?" + Seconds + ")?" + Ws + "\\z"),
            [Xsd + "dayTimeDuration"] = new Regex("^" + Ws + "-?P(?=[0-9]|T[0-9])(?:(?<n>[0-9]+)D)?(?:T(?=[0-9])(?:(?<n>[0-9]+)H)?(?:(?<n>[0-9]+)M)?" + Seconds + ")?" + Ws + "\\z"),
            [Xsd + "yearMonthDuration"] = new Regex("^" + Ws + "-?P(?=[0-9])(?:(?<n>[0-9]+)Y)?(?:(?<n>[0-9]+)M)?" + Ws + "\\z"),
        };

        private static readonly Dictionary<string, Regex> Patterns = new Dictionary<string, Regex>(StringComparer.Ordinal)
        {
            [Xsd + "decimal"] = new Regex(DecimalPattern),
            [Xsd + "double"] = new Regex(FloatPattern),
            [Xsd + "float"] = new Regex(FloatPattern),
            [Xsd + "boolean"] = new Regex("^(true|false|1|0)\\z"),
            [Xsd + "dateTime"] = new Regex($"^{Date}T{Time}{Timezone}\\z"),
            [Xsd + "date"] = new Regex($"^{Date}{Timezone}\\z"),
            [Xsd + "time"] = new Regex($"^{Time}{Timezone}\\z"),
            [Xsd + "gYear"] = new Regex($"^-?([1-9][0-9]{{3,}}|0[0-9]{{3}}){Timezone}\\z"),
        };

        /// <summary>No bound of a datatype has more digits.</summary>
        private const int MaxDigits = 20;

        /// <summary>Integer types with their inclusive bounds (null: unbounded).</summary>
        private static readonly Dictionary<string, (BigInteger? Min, BigInteger? Max)> IntegerTypes =
            new Dictionary<string, (BigInteger?, BigInteger?)>(StringComparer.Ordinal)
            {
                [Xsd + "integer"] = (null, null),
                [Xsd + "nonNegativeInteger"] = (0, null),
                [Xsd + "positiveInteger"] = (1, null),
                [Xsd + "nonPositiveInteger"] = (null, 0),
                [Xsd + "negativeInteger"] = (null, -1),
                [Xsd + "long"] = (long.MinValue, long.MaxValue),
                [Xsd + "int"] = (int.MinValue, int.MaxValue),
                [Xsd + "short"] = (short.MinValue, short.MaxValue),
                [Xsd + "byte"] = (sbyte.MinValue, sbyte.MaxValue),
                [Xsd + "unsignedLong"] = (0, ulong.MaxValue),
                [Xsd + "unsignedInt"] = (0, uint.MaxValue),
                [Xsd + "unsignedShort"] = (0, ushort.MaxValue),
                [Xsd + "unsignedByte"] = (0, byte.MaxValue),
            };

        /// <summary>Whether a literal's lexical form is valid for its datatype (datatypes the check does not know are valid).</summary>
        public static bool IsValid(RdfTerm literal)
        {
            var datatype = literal.Datatype;
            if (datatype.Length == 0 || datatype == RdfTerm.XsdString || datatype == RdfTerm.RdfLangString) return true;
            var value = literal.Value;
            if (IntegerTypes.TryGetValue(datatype, out var bounds))
            {
                if (!Integer.IsMatch(value)) return false;
                // with more digits than any bound has, the sign decides (reading them all takes quadratic time)
                var digits = value.TrimStart('+', '-').TrimStart('0');
                if (digits.Length > MaxDigits) return (value[0] == '-' ? bounds.Min : bounds.Max) == null;
                var n = digits.Length == 0 ? 0 : BigInteger.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
                if (value[0] == '-') n = -n;
                return (bounds.Min == null || n >= bounds.Min) && (bounds.Max == null || n <= bounds.Max);
            }
            if (Durations.TryGetValue(datatype, out var duration))
            {
                var m = duration.Match(value);
                return m.Success && m.Groups["n"].Captures.Cast<Capture>().Select(c => c.Value.TrimStart('0'))
                    .All(n => n.Length == 0 || (n.Length <= MaxDigits
                        && BigInteger.Parse(n, System.Globalization.CultureInfo.InvariantCulture) <= int.MaxValue));
            }
            return !Patterns.TryGetValue(datatype, out var pattern) || pattern.IsMatch(value);
        }

        /// <summary>
        /// One issue per distinct (value, datatype), ordered by line. The line of a value is the one the scan of the
        /// text placed (<see cref="LiteralLines"/>), else that of its first occurrence in the source text.
        /// </summary>
        public static List<LoadIssue> Check(IEnumerable<RdfTriple> triples, string? sourceText, IReadOnlyDictionary<string, int>? literalLines = null)
        {
            var found = new Dictionary<(string, string), Found>();
            var order = new List<(string, string)>();
            foreach (var q in triples)
            {
                if (!q.Object.IsLiteral || IsValid(q.Object)) continue;
                var element = q.Subject.IsIri ? $"<{q.Subject.Value}>" : "a blank node";
                var key = (q.Object.Value, q.Object.Datatype);
                if (!found.TryGetValue(key, out var entry))
                {
                    found[key] = entry = new Found(q.Object.Value, q.Object.Datatype, LocalName(q.Predicate.Value), element);
                    order.Add(key);
                }
                else if (string.CompareOrdinal(element, entry.Element) < 0)
                {
                    // name the same element whatever order the graph lists statements in
                    entry.Property = LocalName(q.Predicate.Value);
                    entry.Element = element;
                }
                entry.Count++;
            }
            var lines = order.Count > 0 && !string.IsNullOrEmpty(sourceText) ? new LineIndex(sourceText!) : null;
            var issues = order.Select(k => found[k]).Select(f => new LoadIssue(LoadIssueKind.LiteralInvalid,
                literalLines != null && literalLines.TryGetValue(f.Value, out var line) ? line : lines?.LineOf(f.Value) ?? 0,
                f.Value, "", f.Count, $"for {ShortName(f.Datatype)} in {f.Property} of {f.Element}")).ToList();
            return issues.Select((issue, i) => (issue, i))
                .OrderBy(x => x.issue.Line == 0 ? 1_000_000_000 : x.issue.Line)
                .ThenBy(x => x.issue.Original, StringComparer.Ordinal)
                .ThenBy(x => x.i)
                .Select(x => x.issue).ToList();
        }

        private sealed class Found
        {
            public Found(string value, string datatype, string property, string element)
            {
                Value = value;
                Datatype = datatype;
                Property = property;
                Element = element;
            }

            public string Value { get; }
            public string Datatype { get; }
            public string Property { get; set; }
            public string Element { get; set; }
            public int Count { get; set; }
        }

        private static string ShortName(string datatype) =>
            datatype.StartsWith(Xsd, StringComparison.Ordinal) ? "xsd:" + datatype.Substring(Xsd.Length) : $"<{datatype}>";

        private static string LocalName(string iri) => Text.JenaLocalName(iri);
    }
}
