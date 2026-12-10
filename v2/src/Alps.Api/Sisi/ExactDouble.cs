using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace Alps.Api.Sisi
{
    /// <summary>
    /// Conversions between decimal text and doubles done exactly with big integers, so they give the same results on
    /// every .NET runtime: .NET Framework's double.Parse is not always correctly rounded, and its "R" format is not
    /// always shortest. The results are those of Java's Double.parseDouble and of the digit choice of Double.toString
    /// (Java 19+): the shortest digits that read back as the same double, the closest of them if several are as short.
    /// </summary>
    internal static class ExactDouble
    {
        private static readonly Dictionary<int, BigInteger> TenPowers = new Dictionary<int, BigInteger>();
        private static readonly object Gate = new object();

        private static BigInteger Ten(int n)
        {
            lock (Gate)
            {
                if (!TenPowers.TryGetValue(n, out var p)) TenPowers[n] = p = BigInteger.Pow(10, n);
                return p;
            }
        }

        private static BigInteger Two(int n) => BigInteger.One << n;

        // ---------------------------------------------------------------- parsing

        /// <summary>
        /// A decimal number (<c>[+-]digits[.digits][e[+-]digits]</c>, as Java's regular expression for doubles admits) as
        /// the nearest double, ties to even; beyond the range infinity or zero, as in Java.
        /// </summary>
        public static double Parse(string text)
        {
            var i = 0;
            var negative = false;
            if (i < text.Length && (text[i] == '+' || text[i] == '-')) negative = text[i++] == '-';
            var digits = new System.Text.StringBuilder();
            var pointShift = 0;
            var afterPoint = false;
            for (; i < text.Length; i++)
            {
                var c = text[i];
                if (c >= '0' && c <= '9')
                {
                    digits.Append(c);
                    if (afterPoint) pointShift--;
                }
                else if (c == '.' && !afterPoint) afterPoint = true;
                else break;
            }
            long exponent = 0;
            if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
            {
                i++;
                var expNegative = false;
                if (i < text.Length && (text[i] == '+' || text[i] == '-')) expNegative = text[i++] == '-';
                for (; i < text.Length && text[i] >= '0' && text[i] <= '9'; i++)
                {
                    if (exponent < 100_000_000) exponent = exponent * 10 + (text[i] - '0');
                }
                if (expNegative) exponent = -exponent;
            }
            var value = Magnitude(digits.ToString(), exponent + pointShift);
            return negative ? -value : value;
        }

        /// <summary>The double nearest to <c>digits × 10^exponent</c>.</summary>
        private static double Magnitude(string digits, long exponent)
        {
            var start = 0;
            while (start < digits.Length && digits[start] == '0') start++;
            var end = digits.Length;
            while (end > start && digits[end - 1] == '0')
            {
                end--;
                exponent++;
            }
            if (start == end) return 0.0;
            var significant = digits.Substring(start, end - start);
            // more digits than can matter: keep 800, and a 1 for any non-zero rest so that ties are still told apart
            if (significant.Length > 800)
            {
                exponent += significant.Length - 801;
                significant = significant.Substring(0, 800) + "1";
            }
            var magnitude = significant.Length + exponent; // the value is below 10^magnitude and at least 10^(magnitude-1)
            if (magnitude > 310) return double.PositiveInfinity;
            if (magnitude < -325) return 0.0;
            var d = BigInteger.Parse(significant, CultureInfo.InvariantCulture);
            var e = (int)exponent;
            var num = e >= 0 ? d * Ten(e) : d;
            var den = e >= 0 ? BigInteger.One : Ten(-e);
            return Nearest(num, den);
        }

        /// <summary>The double nearest to num/den (both positive), ties to even.</summary>
        private static double Nearest(BigInteger num, BigInteger den)
        {
            // the binary exponent k with num/den in [2^52, 2^53) × 2^k, at least the subnormal exponent -1074
            var k = (int)(BitLength(num) - BitLength(den)) - 53;
            while (true)
            {
                var q = Quotient(num, den, k);
                if (q >= Two(53)) k++;
                else if (q < Two(52) && k > -1074) k--;
                else break;
            }
            if (k < -1074) k = -1074;
            var scaledNum = k < 0 ? num << -k : num;
            var scaledDen = k > 0 ? den << k : den;
            var mantissa = BigInteger.DivRem(scaledNum, scaledDen, out var rest);
            var twice = rest * 2;
            if (twice > scaledDen || (twice == scaledDen && !mantissa.IsEven)) mantissa += 1;
            if (mantissa == Two(53))
            {
                mantissa >>= 1;
                k++;
            }
            if (mantissa >= Two(52))
            {
                var biased = k + 52 + 1023;
                if (biased >= 2047) return double.PositiveInfinity;
                return BitConverter.Int64BitsToDouble(((long)biased << 52) | (long)(mantissa - Two(52)));
            }
            return BitConverter.Int64BitsToDouble((long)mantissa); // subnormal (k is -1074)
        }

        private static BigInteger Quotient(BigInteger num, BigInteger den, int k) =>
            k < 0 ? (num << -k) / den : num / (den << k);

        private static long BitLength(BigInteger v)
        {
            long bits = 0;
            var bytes = v.ToByteArray();
            var top = bytes[bytes.Length - 1];
            var i = bytes.Length - 1;
            if (top == 0 && i > 0)
            {
                i--;
                top = bytes[i];
            }
            bits = i * 8L;
            while (top != 0)
            {
                bits++;
                top >>= 1;
            }
            return bits;
        }

        // ---------------------------------------------------------------- shortest digits

        /// <summary>
        /// The shortest decimal digits (no trailing zeros) of a positive finite double that read back as the same double,
        /// the closest to it if several are equally short (ties: the even one), and the exponent of the first digit.
        /// </summary>
        public static (string Digits, int Exponent) ShortestDigits(double a)
        {
            var bits = BitConverter.DoubleToInt64Bits(a);
            var biased = (int)((bits >> 52) & 0x7FF);
            var fraction = bits & 0xFFFFFFFFFFFFFL;
            long m = biased == 0 ? fraction : fraction | (1L << 52);
            var e = biased == 0 ? -1074 : biased - 1075;
            // in units of 2^(e-2): the value and the bounds of the values that read back as it
            var value = new BigInteger(m) * 4;
            var high = value + 2;
            var low = fraction == 0 && biased > 1 ? value - 1 : value - 2;
            var inclusive = m % 2 == 0;
            var unit = e - 2;

            var e10 = (int)Math.Floor(Math.Log10(a));
            if (Compare(BigInteger.One, e10, value, unit) > 0) e10--; // 10^e10 > a
            else if (Compare(BigInteger.One, e10 + 1, value, unit) <= 0) e10++; // 10^(e10+1) <= a

            for (var precision = 1; precision <= 17; precision++)
            {
                var q = e10 - precision + 1;
                // the nearest integer to a / 10^q, ties to even
                var num = value * (unit > 0 ? Two(unit) : BigInteger.One) * (q < 0 ? Ten(-q) : BigInteger.One);
                var den = (unit < 0 ? Two(-unit) : BigInteger.One) * (q > 0 ? Ten(q) : BigInteger.One);
                var d0 = BigInteger.DivRem(num, den, out var rest);
                var twice = rest * 2;
                if (twice > den || (twice == den && !d0.IsEven)) d0 += 1;

                BigInteger? best = null;
                foreach (var d in new[] { d0, d0 - 1, d0 + 1 })
                {
                    if (d.Sign <= 0) continue;
                    var aboveLow = Compare(d, q, low, unit);
                    var belowHigh = Compare(d, q, high, unit);
                    var inside = inclusive ? aboveLow >= 0 && belowHigh <= 0 : aboveLow > 0 && belowHigh < 0;
                    if (!inside) continue;
                    if (best == null || Closer(d, best.Value, q, value, unit)) best = d;
                }
                if (best != null)
                {
                    var text = best.Value.ToString(CultureInfo.InvariantCulture);
                    var exponent = q + text.Length - 1;
                    var stripped = text.TrimEnd('0');
                    return (stripped.Length == 0 ? "0" : stripped, exponent);
                }
            }
            throw new InvalidOperationException("No digits found for " + a.ToString("R", CultureInfo.InvariantCulture));
        }

        /// <summary>Compares d × 10^q with b × 2^unit.</summary>
        private static int Compare(BigInteger d, int q, BigInteger b, int unit)
        {
            var left = d * (q > 0 ? Ten(q) : BigInteger.One) * (unit < 0 ? Two(-unit) : BigInteger.One);
            var right = b * (q < 0 ? Ten(-q) : BigInteger.One) * (unit > 0 ? Two(unit) : BigInteger.One);
            return left.CompareTo(right);
        }

        /// <summary>Whether d × 10^q is closer to the value than other × 10^q (ties: the even one).</summary>
        private static bool Closer(BigInteger d, BigInteger other, int q, BigInteger value, int unit)
        {
            var scale = (q > 0 ? Ten(q) : BigInteger.One) * (unit < 0 ? Two(-unit) : BigInteger.One);
            var target = value * (q < 0 ? Ten(-q) : BigInteger.One) * (unit > 0 ? Two(unit) : BigInteger.One);
            var dd = BigInteger.Abs(d * scale - target);
            var od = BigInteger.Abs(other * scale - target);
            var c = dd.CompareTo(od);
            return c < 0 || (c == 0 && d.IsEven && !other.IsEven);
        }
    }
}
