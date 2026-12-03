using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using ToolBelt.Graphs;
using ToolBelt.Objects;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Objects
{
    // Round 285 (objects, functional, grids, graphs, intervals, fifteenth pass): each failed on the code before its fix.
    public sealed class ObjectsReview285Tests
    {
        // ---------- TypeUtils.TryConvert: text to double and float ----------

        // .NET Framework's parsers are not correctly rounded: "9007199254740993.0000000001" was 2^53 there (2^53 + 2 on
        // .NET), a float went through double, and text near the range's ends overflowed or underflowed. The nearest value
        // is found exactly on every framework now, and "infinity" reads in any case.
        public void TryConvert_TextToFloating_IsTheNearestOnEveryFramework()
        {
            Check.Equal(9007199254740994.0, Double("9007199254740993.0000000001"), "past 2^53's midpoint");
            Check.Equal(0x3F800001, Bits(Single("1.0000000596046447753906250001")), "past 1's float midpoint");
            Check.Equal(0x0010000000000000L, BitConverter.DoubleToInt64Bits(Double("2.2250738585072012e-308")), "smallest normal");
            Check.Equal(float.MaxValue, Single("3.4028235677973366e38"), "float.MaxValue");
            Check.Equal(float.Epsilon, Single("7.0064923216240854e-46"), "float.Epsilon");
            Check.False(TypeUtils.TryConvert("2.4703282292062327e-324", typeof(double), out _), "under half of double.Epsilon");
            Check.False(TypeUtils.TryConvert("1e400", typeof(double), out _), "past the range");
            Check.False(TypeUtils.TryConvert("1e99999999999999999999", typeof(double), out _), "far past the range");
            Check.False(TypeUtils.TryConvert("1e-99999999999999999999", typeof(float), out _), "far below the range");
            Check.Equal(double.PositiveInfinity, Double("infinity"), "infinity");
            Check.Equal(float.NegativeInfinity, Single(" -INFINITY "), "-INFINITY");
            Check.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(Double("-0e999999999999")), "-0");
            Check.Equal(1.0, Double("0." + new string('0', 1000) + "1e1001"), "leading zeros");
            Check.Equal(1.0, Double("1." + new string('0', 2000) + "1"), "trailing digits");
            Check.Equal(1.0, Double("1" + new string('0', 1000) + "e-1000"), "many whole digits");
            // Digits past the 800 kept still decide a tie: 2^53 + 1 is a tie (to 2^53), anything above it is not.
            Check.Equal(9007199254740994.0, Double("9007199254740993." + new string('0', 900) + "1"), "past a tie, far out");
            Check.Equal(9007199254740992.0, Double("9007199254740991.5"), "a carry into the next power of two");
            Check.Equal(16777216f, Single("16777215.5"), "a float carry");
            Check.Equal(0x3F800001, Bits(Single(" \t1.0000000596046447753906250001\r\n ")), "with white space");
            Check.False(TypeUtils.TryConvert("1e39", typeof(float), out _), "past float's range");
            Check.False(TypeUtils.TryConvert("1e309", typeof(double), out _), "just past double's range");
            // Past the top power of two but under the next: its bits would spell a NaN, not an infinity.
            Check.False(TypeUtils.TryConvert("2e308", typeof(double), out _), "between 2^1024 and 2^1025");
            Check.False(TypeUtils.TryConvert("5e38", typeof(float), out _), "between 2^128 and 2^129");
            Check.Equal(double.Epsilon, Double("4.9406564584124654e-324"), "double.Epsilon");
            Check.Equal(double.Epsilon, Double("3e-324"), "rounds up to double.Epsilon");
            Check.Equal(float.Epsilon, Single("1e-45"), "float.Epsilon");
            Check.False(TypeUtils.TryConvert("1e18446744073709551617", typeof(double), out _), "an exponent past 2^64");

            var rng = new Random(2851);
            for (int t = 0; t < 20000; t++)
            {
                bool single = t % 2 == 1;
                // A random positive finite value x and the one above it; the text of their exact midpoint, and of numbers
                // just below and just above it, must read as the even one, x and the one above.
                double x;
                if (single)
                {
                    float f;
                    do f = BitConverter.ToSingle(BitConverter.GetBytes(rng.Next(0x7F7FFFFF)), 0); while (f == 0);
                    x = f;
                }
                else
                {
                    do x = BitConverter.Int64BitsToDouble(((long)rng.Next(0x7FEFFFFF) << 32) | (uint)rng.Next()); while (x == 0);
                }
                long xb = single ? Bits((float)x) : BitConverter.DoubleToInt64Bits(x);
                double up = single ? BitConverter.ToSingle(BitConverter.GetBytes((int)xb + 1), 0) : BitConverter.Int64BitsToDouble(xb + 1);
                if (double.IsInfinity(up) || (single && float.IsInfinity((float)up))) continue;
                string mid = Midpoint(x, up, single);
                double even = (xb & 1) == 0 ? x : up;
                string below = Lower(mid), above = (mid.IndexOf('.') < 0 ? mid + "." : mid) + "000001";
                Check.Equal(even, Read(mid, single), "midpoint " + mid);
                Check.Equal(x, Read(below, single), "below " + below);
                Check.Equal(up, Read(above, single), "above " + above);
                string sci = Scientific(mid);
                Check.Equal(even, Read(sci, single), "midpoint " + sci);
            }
        }

        private static double Double(string text)
        {
            Check.True(TypeUtils.TryConvert(text, typeof(double), out object? r), text);
            return (double)r!;
        }

        private static float Single(string text)
        {
            Check.True(TypeUtils.TryConvert(text, typeof(float), out object? r), text);
            return (float)r!;
        }

        private static double Read(string text, bool single) => single ? Single(text) : Double(text);

        private static int Bits(float f) => BitConverter.ToInt32(BitConverter.GetBytes(f), 0);

        // The exact decimal expansion of (a + b) / 2, two adjacent positive finite values (a dyadic rational, so finite).
        private static string Midpoint(double a, double b, bool single)
        {
            Exact(a, single, out BigInteger ma, out int ea);
            Exact(b, single, out BigInteger mb, out int eb);
            int e = Math.Min(ea, eb) - 1;
            BigInteger m = (ma << (ea - e - 1)) + (mb << (eb - e - 1));   // (a + b) / 2 = m·2^e
            if (e >= 0) return (m << e).ToString(CultureInfo.InvariantCulture);
            string digits = (m * BigInteger.Pow(5, -e)).ToString(CultureInfo.InvariantCulture).PadLeft(-e + 1, '0');
            return digits.Substring(0, digits.Length + e) + "." + digits.Substring(digits.Length + e);
        }

        // value = m·2^e exactly.
        private static void Exact(double v, bool single, out BigInteger m, out int e)
        {
            if (single)
            {
                int b = Bits((float)v), be = (b >> 23) & 0xFF;
                m = b & 0x7FFFFF;
                if (be == 0) e = -149; else { m += 1 << 23; e = be - 150; }
            }
            else
            {
                long b = BitConverter.DoubleToInt64Bits(v);
                int be = (int)((b >> 52) & 0x7FF);
                m = b & 0xFFFFFFFFFFFFFL;
                if (be == 0) e = -1074; else { m += 1L << 52; e = be - 1075; }
            }
        }

        // A number just below the positive decimal text s (its last nonzero digit lowered, and 9s after it).
        private static string Lower(string s)
        {
            if (s.IndexOf('.') < 0) s += ".";
            char[] c = s.ToCharArray();
            int i = c.Length - 1;
            while (c[i] == '0' || c[i] == '.') i--;
            c[i]--;
            for (int j = i + 1; j < c.Length; j++)
                if (c[j] != '.') c[j] = '9';
            return new string(c) + "999999";
        }

        // The same positive decimal text in scientific form, "d.ddde±x".
        private static string Scientific(string s)
        {
            int point = s.IndexOf('.');
            string digits = point < 0 ? s : s.Remove(point, 1);
            int intLen = point < 0 ? s.Length : point;
            int lead = 0;
            while (digits[lead] == '0') lead++;
            string sig = digits.Substring(lead);
            int exp = intLen - lead - 1;
            return sig.Substring(0, 1) + "." + sig.Substring(1) + "e" + exp.ToString(CultureInfo.InvariantCulture);
        }

        // ---------- TypeUtils.TryConvert: text with no year to a date ----------

        // The parsers fill a missing date or year from the machine's clock: "12:00" was today and "3/4" this year, so the
        // same text named another day on each run. Text must write out its year in three or more digits now.
        public void TryConvert_DateTextWithoutItsYear_IsRefused()
        {
            foreach (Type type in new[] { typeof(DateTime), typeof(DateTime?), typeof(DateTimeOffset), typeof(DateTimeOffset?) })
            {
                // A fraction of a second spelling this year is not a year (the test reads the clock; the library does not).
                string thisYear = DateTime.Now.Year.ToString("0000", CultureInfo.InvariantCulture), utcYear = DateTime.UtcNow.Year.ToString("0000", CultureInfo.InvariantCulture);
                foreach (string text in new[] { "12:00", "12:00:00." + thisYear, "12:00:00." + utcYear, "3/4", "1.5", "1,5", "3/4/26", "Dec 3", "3 December", "10:30 PM" })
                    Check.False(TypeUtils.TryConvert(text, type, out _), type.Name + " " + text);
                // An offset that moves a DateTime into another year (as local time, in any zone) still writes its year.
                foreach (var (text, year) in new[] { ("2020-01-02T03:04:05.2026Z", 2020), ("Jan 2 2020", 2020), ("2 Jan 2020 10:00", 2020), ("12-03-2026", 2026),
                                                    ("10:00 2.1.2020", 2020), ("0099-01-01", 99), ("2020-01-01T00:30:00+14:00", 2020),
                                                    ("2019-12-31T23:30:00-12:00", 2019), ("2020-01-02 10:00:00.123", 2020) })
                {
                    Check.True(TypeUtils.TryConvert(text, type, out object? r), type.Name + " " + text);
                    if (r is DateTimeOffset dto) Check.Equal(year, dto.Year, type.Name + " " + text);
                    else if (text.IndexOf("+14", StringComparison.Ordinal) < 0 && text.IndexOf("-12:", StringComparison.Ordinal) < 0)
                        Check.Equal(year, ((DateTime)r!).Year, type.Name + " " + text);
                }
            }
        }

        // ---------- Flatten: a member name running into the separator ----------

        public sealed class B { public int b { get; set; } = 1; }
        public sealed class A { public B a_ { get; set; } = new B(); }
        public sealed class D { public int _b { get; set; } = 2; }
        public sealed class C { public D a { get; set; } = new D(); }
        public sealed class Holder { public List<B> Items { get; set; } = new List<B> { new B(), new B { b = 5 } }; }

        // With separator "__", a member a_ holding b spelled "a___b", which Unflatten read as a holding _b: a different tree,
        // silently. Flatten throws now; a name the separator starts after (a holding _b) and an index before it round-trip.
        public void FlattenSeparator_NameRunningIntoIt_Throws()
        {
            Check.Throws<InvalidOperationException>(() => FlattenObject.Flatten(new A(), "__"), "a_ with __");
            Check.Throws<InvalidOperationException>(() => FlattenObject.Flatten(new A(), "___"), "a_ with ___");
            Check.Equal(1, FlattenObject.Flatten(new A(), "_")["a__b"], "a_ with _ (it holds the separator: the documented limit)");
            Check.Equal(1, FlattenObject.Flatten(new A(), "-_")["a_-_b"], "a_ with -_");
            var c = FlattenObject.Flatten(new C(), "__");
            Check.Equal(2, c["a___b"], "a with __");
            var back = UnflattenObject.Unflatten(c, "__");
            Check.Equal(2, ((Dictionary<string, object?>)back["a"]!)["_b"], "a holding _b");
            foreach (string sep in new[] { "]]", "__", "]_" })
            {
                var tree = UnflattenObject.Unflatten(FlattenObject.Flatten(new Holder(), sep), sep);
                Check.True(DeepEquals.Equals(UnflattenObject.Unflatten(FlattenObject.Flatten(new Holder())), tree), "list with " + sep);
            }
        }

        // ---------- Edge<T>: equality ----------

        // Edge<T> had no Equals: .NET Framework compared an Edge<int>'s bits, so a weight of -0.0 did not equal 0.0 there
        // (and hashed apart), while it did for an Edge<string> and on .NET. Equal fields make equal edges on every framework.
        public void Edge_Equality_IsByField()
        {
            double otherNaN = BitConverter.Int64BitsToDouble(0x7FF8000000000123L);
            Check.True((object)new Edge<int>(1, 2, 0.0) is IEquatable<Edge<int>>, "IEquatable");
            foreach (var (a, b) in new[] { (-0.0, 0.0), (double.NaN, otherNaN), (1.5, 1.5) })
            {
                Check.True(new Edge<int>(1, 2, a).Equals(new Edge<int>(1, 2, b)), "int " + a);
                Check.True(new Edge<int>(1, 2, a).Equals((object)new Edge<int>(1, 2, b)), "int object " + a);
                Check.Equal(new Edge<int>(1, 2, a).GetHashCode(), new Edge<int>(1, 2, b).GetHashCode(), "int hash " + a);
                Check.True(new Edge<string>("x", "y", a).Equals(new Edge<string>("x", "y", b)), "string " + a);
                Check.Equal(new Edge<string>("x", "y", a).GetHashCode(), new Edge<string>("x", "y", b).GetHashCode(), "string hash " + a);
            }
            Check.False(new Edge<int>(1, 2, 1).Equals(new Edge<int>(2, 1, 1)), "reversed");
            Check.False(new Edge<int>(1, 2, 1).Equals(new Edge<int>(1, 2, 2)), "weight");
            Check.False(new Edge<int>(1, 2, 1).Equals(new Edge<int>(3, 2, 1)), "from");
            Check.False(new Edge<int>(1, 2, 1).Equals(new Edge<int>(1, 3, 1)), "to");
            Check.False(new Edge<int>(1, 2, 1).Equals((object)new Edge<int>(1, 2, 2)), "weight as object");
            Check.False(new Edge<int>(1, 2, 1).Equals((object)new Edge<long>(1, 2, 1)), "another type");
            Check.True(new Edge<string?>(null, null, 1).Equals(new Edge<string?>(null, null, 1)), "nulls");
            Check.Equal(new Edge<string?>(null, null, 1).GetHashCode(), new Edge<string?>(null, null, 1).GetHashCode(), "null hash");
            Check.True(new HashSet<Edge<int>> { new Edge<int>(1, 2, -0.0) }.Contains(new Edge<int>(1, 2, 0.0)), "set");
        }

        // ---------- TypeUtils.TryConvert: a whole double to decimal and back (the documented rule) ----------

        // The documentation still gave the shortest-text rule for a whole value; this pins the rule it gives now.
        public void TryConvert_WholeDoubleAndDecimal_FollowTheDocumentedRule()
        {
            Check.True(TypeUtils.TryConvert(1e23, typeof(decimal), out object? d), "1e23");
            Check.Equal(99999999999999991611392m, d, "1e23 exactly");
            Check.False(TypeUtils.TryConvert(100000000000000000000000m, typeof(double), out _), "1e23m is not a double");
            Check.True(TypeUtils.TryConvert(d, typeof(double), out object? back), "back");
            Check.Equal(1e23, back, "back exactly");
        }
    }
}
