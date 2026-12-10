using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Alps.Api.Sisi
{
    /// <summary>
    /// Helpers that behave like the Java operations the Java port of SiSi uses, so all ports give identical results and
    /// messages: number formatting and parsing, whitespace handling, Math.max/min/round and DoubleStream.sum (port of
    /// alps.typescript.api's src/sisi/java.ts). Independent of the machine's culture and of the .NET runtime.
    /// </summary>
    internal static class JavaMath
    {
        private static readonly Regex JavaWhitespace = new Regex("[ \t\n\u000b\f\r]+", RegexOptions.CultureInvariant);
        private static readonly Regex JavaDouble = new Regex(
            "^[+-]?(NaN|Infinity|(([0-9]+\\.?[0-9]*|\\.[0-9]+)([eE][+-]?[0-9]+)?))[fFdD]?\\z", RegexOptions.CultureInvariant);

        /// <summary>String.trim(): removes characters up to U+0020 at both ends.</summary>
        public static string Trim(string s)
        {
            var start = 0;
            var end = s.Length;
            while (start < end && s[start] <= ' ') start++;
            while (end > start && s[end - 1] <= ' ') end--;
            return s.Substring(start, end - start);
        }

        /// <summary>s.replaceAll("\\s+", " ").</summary>
        public static string CollapseWhitespace(string s) => JavaWhitespace.Replace(s, " ");

        /// <summary>Double.parseDouble (decimal forms); null where Java throws a NumberFormatException.</summary>
        public static double? ParseDouble(string text)
        {
            var t = Trim(text);
            if (!JavaDouble.IsMatch(t)) return null;
            t = t.TrimEnd('f', 'F', 'd', 'D');
            var negative = t.StartsWith("-", StringComparison.Ordinal);
            var unsigned = t.TrimStart('+', '-');
            if (unsigned == "Infinity") return negative ? double.NegativeInfinity : double.PositiveInfinity;
            if (unsigned == "NaN") return double.NaN;
            return ParseDecimal(t);
        }

        /// <summary>A decimal number as the nearest double (beyond the range: infinity or zero, as in Java).</summary>
        internal static double ParseDecimal(string t)
        {
            try
            {
                return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                // .NET Framework throws for values beyond the double range, .NET Core and Java give infinity
                return t.StartsWith("-", StringComparison.Ordinal) ? double.NegativeInfinity : double.PositiveInfinity;
            }
        }

        /// <summary>
        /// The shortest decimal digits of a positive finite double (no trailing zeros) that read back as the same double,
        /// the closest to it if several are equally short, and the exponent of the first digit: what JavaScript and Java
        /// 19+ write. Computed the same way on every .NET runtime (.NET Framework's "R" format is not always shortest).
        /// </summary>
        internal static (string Digits, int Exponent) ShortestDigits(double a)
        {
            for (var precision = 1; precision <= 17; precision++)
            {
                var (digits, exponent) = Digits(a, precision);
                if (ReadsBack(digits, exponent, a)) return Strip(digits, exponent);
                // at a power of two the interval of values reading back is not symmetric: a neighbour of the nearest
                // digits may still read back
                foreach (var delta in new[] { -1, 1 })
                {
                    var neighbour = BigInteger.Parse(digits, CultureInfo.InvariantCulture) + delta;
                    if (neighbour.Sign <= 0) continue;
                    var text = neighbour.ToString(CultureInfo.InvariantCulture);
                    var e = exponent + (text.Length - digits.Length); // 99..9 + 1 and 10..0 - 1 change the length
                    if (ReadsBack(text, e, a)) return Strip(text, e);
                }
            }
            var (all, exp) = Digits(a, 17);
            return Strip(all, exp);
        }

        /// <summary>The digits of a rounded to a number of significant digits, and the exponent of the first digit.</summary>
        private static (string Digits, int Exponent) Digits(double a, int precision)
        {
            var text = a.ToString("E" + (precision - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            var e = text.IndexOf('E');
            var mantissa = text.Substring(0, e).Replace(".", "");
            var exponent = int.Parse(text.Substring(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            return (mantissa, exponent);
        }

        private static bool ReadsBack(string digits, int exponent, double a)
        {
            var text = digits.Substring(0, 1) + "." + (digits.Length > 1 ? digits.Substring(1) : "0") + "E"
                + exponent.ToString(CultureInfo.InvariantCulture);
            return ParseDecimal(text) == a;
        }

        private static (string, int) Strip(string digits, int exponent)
        {
            var d = digits.TrimEnd('0');
            return (d.Length == 0 ? "0" : d, exponent);
        }

        /// <summary>Double.toString(x): the shortest digits that identify x, as 0.875, 1.0, 1.0E-7 or 1.234E7.</summary>
        public static string DoubleToString(double x)
        {
            if (double.IsNaN(x)) return "NaN";
            if (double.IsInfinity(x)) return x > 0 ? "Infinity" : "-Infinity";
            if (x == 0) return IsNegativeZero(x) ? "-0.0" : "0.0";
            var a = Math.Abs(x);
            var sign = x < 0 ? "-" : "";
            if (a == double.Epsilon) return sign + "4.9E-324"; // Java's special case for the smallest double
            var (digits, exponent) = ShortestDigits(a);
            if (a >= 1e-3 && a < 1e7)
            {
                var point = exponent + 1; // digits before the decimal point
                string text;
                if (point <= 0) text = "0." + new string('0', -point) + digits;
                else if (point >= digits.Length) text = digits + new string('0', point - digits.Length) + ".0";
                else text = digits.Substring(0, point) + "." + digits.Substring(point);
                return sign + text;
            }
            var mantissa = digits.Substring(0, 1) + "." + (digits.Length > 1 ? digits.Substring(1) : "0");
            return sign + mantissa + "E" + exponent.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>String.format(Locale.ROOT, "%.Nf", x): rounds the shortest decimal form half-up (exact decimal arithmetic).</summary>
        public static string Fixed(double x, int decimals)
        {
            if (double.IsNaN(x)) return "NaN";
            if (double.IsInfinity(x)) return x > 0 ? "Infinity" : "-Infinity";
            var sign = x < 0 || IsNegativeZero(x) ? "-" : "";
            var a = Math.Abs(x);
            string digits;
            int intLength; // digits before the decimal point
            if (a == 0)
            {
                digits = "0";
                intLength = 1;
            }
            else
            {
                var (d, exponent) = ShortestDigits(a);
                digits = d;
                intLength = exponent + 1;
                if (intLength < 1)
                {
                    digits = new string('0', 1 - intLength) + digits;
                    intLength = 1;
                }
            }
            var keepLength = intLength + decimals;
            if (digits.Length <= keepLength) digits += new string('0', keepLength + 1 - digits.Length);
            var kept = digits.Substring(0, keepLength);
            if (digits[keepLength] >= '5') // the first dropped digit is 5 or more: half-up
            {
                var increased = (BigInteger.Parse(kept, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
                kept = increased.PadLeft(kept.Length, '0');
                if (kept.Length > keepLength) intLength++;
            }
            var integer = kept.Substring(0, intLength).TrimStart('0');
            if (integer.Length == 0) integer = "0";
            var fraction = kept.Substring(intLength);
            return sign + integer + (decimals > 0 ? "." + fraction : "");
        }

        private static bool IsNegativeZero(double x) => x == 0 && BitConverter.DoubleToInt64Bits(x) < 0;

        /// <summary>Math.max: NaN wins.</summary>
        public static double Max(double a, double b)
        {
            if (double.IsNaN(a) || double.IsNaN(b)) return double.NaN;
            return a >= b ? a : b;
        }

        /// <summary>Math.min: NaN wins.</summary>
        public static double Min(double a, double b)
        {
            if (double.IsNaN(a) || double.IsNaN(b)) return double.NaN;
            return a <= b ? a : b;
        }

        private const double LongMax = 9223372036854775808.0; // 2^63

        /// <summary>
        /// Math.round(double): the closest long, ties toward positive infinity; NaN gives 0, values beyond the long range
        /// are clamped (computed exactly, unlike floor(x + 0.5)).
        /// </summary>
        public static long Round(double x)
        {
            if (double.IsNaN(x)) return 0;
            if (x >= LongMax) return long.MaxValue;
            if (x <= -LongMax) return long.MinValue;
            var floor = Math.Floor(x);
            var result = x - floor >= 0.5 ? floor + 1 : floor; // x - floor is exact
            return result >= LongMax ? long.MaxValue : (long)result;
        }

        /// <summary>DoubleStream.sum(): Java's compensated summation, which can differ in the last digit from a plain sum.</summary>
        public static double StreamSum(IEnumerable<double> values)
        {
            var total = 0.0;
            var compensation = 0.0;
            var simple = 0.0;
            foreach (var v in values)
            {
                var tmp = v - compensation;
                var velvel = total + tmp;
                compensation = (velvel - total) - tmp;
                total = velvel;
                simple += v;
            }
            var result = total - compensation;
            if (double.IsNaN(result) && double.IsInfinity(simple)) return simple;
            return result;
        }

        /// <summary>JavaScript's toLowerCase/Java's toLowerCase(Locale.ROOT) for the texts SiSi compares.</summary>
        public static string Lower(string s) => s.ToLowerInvariant();
    }

    /// <summary>
    /// A map that keeps the order in which keys were first added, as JavaScript's Map and Java's LinkedHashMap do (the
    /// order decides the order of findings and the order of floating-point sums). Enumeration sees entries added while
    /// it runs, as in JavaScript.
    /// </summary>
    internal sealed class OrderedMap<TKey, TValue> where TKey : notnull
    {
        private readonly Dictionary<TKey, int> index;
        private readonly List<TKey> keys = new List<TKey>();
        private readonly List<TValue> values = new List<TValue>();

        public OrderedMap(IEqualityComparer<TKey>? comparer = null)
        {
            index = new Dictionary<TKey, int>(comparer ?? EqualityComparer<TKey>.Default);
        }

        public int Count => keys.Count;

        public bool ContainsKey(TKey key) => index.ContainsKey(key);

        public bool TryGetValue(TKey key, out TValue value)
        {
            if (index.TryGetValue(key, out var i))
            {
                value = values[i];
                return true;
            }
            value = default!;
            return false;
        }

        /// <summary>The value of a key, or the default (null) if there is none.</summary>
        public TValue? Get(TKey key) => index.TryGetValue(key, out var i) ? values[i] : default;

        /// <summary>Sets a value; a key already present keeps its place.</summary>
        public void Set(TKey key, TValue value)
        {
            if (index.TryGetValue(key, out var i))
            {
                values[i] = value;
                return;
            }
            index[key] = keys.Count;
            keys.Add(key);
            values.Add(value);
        }

        /// <summary>The value of a key, added first with <paramref name="create"/> if there is none.</summary>
        public TValue GetOrAdd(TKey key, Func<TValue> create)
        {
            if (index.TryGetValue(key, out var i)) return values[i];
            var value = create();
            Set(key, value);
            return value;
        }

        public IEnumerable<TKey> Keys
        {
            get
            {
                for (var i = 0; i < keys.Count; i++) yield return keys[i];
            }
        }

        public IEnumerable<TValue> Values
        {
            get
            {
                for (var i = 0; i < values.Count; i++) yield return values[i];
            }
        }

        public IEnumerable<KeyValuePair<TKey, TValue>> Entries
        {
            get
            {
                for (var i = 0; i < keys.Count; i++) yield return new KeyValuePair<TKey, TValue>(keys[i], values[i]);
            }
        }
    }

    /// <summary>A set that keeps the order in which elements were first added (JavaScript's Set, Java's LinkedHashSet).</summary>
    internal sealed class OrderedSet<T> : IEnumerable<T> where T : notnull
    {
        private readonly HashSet<T> members;
        private readonly List<T> order = new List<T>();

        public OrderedSet(IEqualityComparer<T>? comparer = null)
        {
            members = new HashSet<T>(comparer ?? EqualityComparer<T>.Default);
        }

        public OrderedSet(IEnumerable<T> items, IEqualityComparer<T>? comparer = null) : this(comparer)
        {
            foreach (var item in items) Add(item);
        }

        public int Count => order.Count;

        public bool Contains(T item) => members.Contains(item);

        public bool Add(T item)
        {
            if (!members.Add(item)) return false;
            order.Add(item);
            return true;
        }

        public IEnumerator<T> GetEnumerator()
        {
            for (var i = 0; i < order.Count; i++) yield return order[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>JSON strings escaped as alps-sisi's Json.string (Java) and JSON.stringify escape them.</summary>
    internal static class SisiJson
    {
        public static string Quote(string s)
        {
            var sb = new StringBuilder(s.Length + 2).Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
