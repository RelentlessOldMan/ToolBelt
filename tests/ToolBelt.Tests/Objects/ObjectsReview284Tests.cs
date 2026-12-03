using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using ToolBelt.Objects;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Objects
{
    // Round 284 (objects, functional, grids, graphs, intervals, fourteenth pass): each failed on the code before its fix.
    public sealed class ObjectsReview284Tests
    {
        // ---------- TypeUtils.TryConvert: decimal to double ----------

        // The checks judged (double)dec, which is not correctly rounded: 139017551150303.000m converted to
        // 139017551150303.02, -0.0000000000004536562817886734m to a double one ulp from the nearest, and decimals spelled
        // by a double's own text (471.96558023428804m) were refused. A conversion gives the nearest double, graded exactly.
        public void TryConvert_DecimalToDouble_IsTheNearestDouble()
        {
            Check.True(TypeUtils.TryConvert(139017551150303.000m, typeof(double), out object? whole), "whole");
            Check.Equal(139017551150303.0, whole, "whole value");
            Check.True(TypeUtils.TryConvert(471.96558023428804m, typeof(double), out object? spelled), "spelled");
            Check.Equal(471.96558023428804, spelled, "spelled value");
            var rng = new Random(2841);
            for (int t = 0; t < 30000; t++)
            {
                decimal dec = Random(rng);
                if (TypeUtils.TryConvert(dec, typeof(double), out object? r))
                    Check.Equal(Nearest(dec), (double)r!, "nearest double to " + dec.ToString(CultureInfo.InvariantCulture));
            }
        }

        // A decimal read from a double's shortest text converts back to that double.
        public void TryConvert_DecimalFromDoubleText_ConvertsBack()
        {
            var rng = new Random(2842);
            for (int t = 0; t < 30000; t++)
            {
                double x = (rng.NextDouble() + 0.1) * Math.Pow(10, rng.Next(-10, 16)) * (rng.Next(2) == 0 ? -1 : 1);
                if (rng.Next(4) == 0) x = Math.Round(x);
                // Its shortest text (.NET Framework's "R" is not the shortest; the string conversion is, as tested above).
                Check.True(TypeUtils.TryConvert(x, typeof(string), out object? text), "text");
                if (!decimal.TryParse((string)text!, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal dec) || dec == 0) continue;
                if (decimal.Truncate(dec) == dec && Math.Abs(x) >= 9007199254740992.0) continue;
                Check.True(TypeUtils.TryConvert(dec, typeof(double), out object? r), $"{dec} (from {x:R})");
                Check.Equal(x, (double)r!, $"{dec} back");
            }
        }

        // ---------- TypeUtils.TryConvert: double and float to string and decimal ----------

        // .NET Framework's "R" is not the shortest text, so double.Epsilon converted to "4.94065645841247E-324" there and
        // "5E-324" on .NET, and 2^31f to 2147483650m there and 2147483600m on .NET. The text is the shortest on both now,
        // spelled as .NET's "R" spells it.
        public void TryConvert_FloatingToString_IsShortestOnEveryFramework()
        {
            (object Value, string Text)[] known =
            {
                (double.Epsilon, "5E-324"), (-double.Epsilon, "-5E-324"), (float.MaxValue, "3.4028235E+38"), (float.Epsilon, "1E-45"),
                (double.MaxValue, "1.7976931348623157E+308"), (0.1 + 0.2, "0.30000000000000004"), (9223372036854775808.0, "9.223372036854776E+18"),
                (1e16, "10000000000000000"), (1e17, "1E+17"), (1e-5, "1E-05"), (1e-4, "0.0001"), (1e7f, "10000000"), (1e9f, "1E+09"), (1e6f, "1000000"),
                (16777216f, "16777216"), (-0.0, "-0"), (0.0, "0"), (123.456, "123.456"), (2.5e-7f, "2.5E-07"),
            };
            foreach (var (v, text) in known)
            {
                Check.True(TypeUtils.TryConvert(v, typeof(string), out object? r), text);
                Check.Equal(text, r, text);
            }
#if NET
            var rng = new Random(2843);
            for (int t = 0; t < 40000; t++)
            {
                long bits = ((long)rng.Next() << 33) ^ ((long)rng.Next() << 2) ^ rng.Next(4);
                if (t % 2 == 0)
                {
                    double d = BitConverter.Int64BitsToDouble(bits);
                    TypeUtils.TryConvert(d, typeof(string), out object? r);
                    Check.Equal(d.ToString("R", CultureInfo.InvariantCulture), r, "double bits " + bits);
                }
                else
                {
                    float f = BitConverter.Int32BitsToSingle((int)bits);
                    TypeUtils.TryConvert(f, typeof(string), out object? r);
                    Check.Equal(f.ToString("R", CultureInfo.InvariantCulture), r, "float bits " + (int)bits);
                }
            }
#endif
        }

        // A whole double or float went through its shortest text, which names another number: 2^31f became 2147483600m (not
        // 2^31f), so about a third of whole doubles converted to a decimal that is not their value. A whole value is its
        // integer exactly; a fraction is its shortest text, and either converts back to the same value.
        public void TryConvert_FloatingToDecimal_WholeIsExact()
        {
            Check.True(TypeUtils.TryConvert(2147483648f, typeof(decimal), out object? w), "2^31f");
            Check.Equal(2147483648m, w, "2^31f value");
            Check.True(TypeUtils.TryConvert(9223372036854775808.0, typeof(decimal), out object? w2), "2^63");
            Check.Equal(9223372036854775808m, w2, "2^63 value");
            var rng = new Random(2844);
            for (int t = 0; t < 40000; t++)
            {
                bool single = t % 2 == 1;
                double x = (rng.NextDouble() + 0.5) * Math.Pow(2, rng.Next(-100, 96)) * (rng.Next(2) == 0 ? -1 : 1);
                if (rng.Next(2) == 0) x = Math.Floor(x);
                object v = single ? (object)(float)x : x;
                double xv = single ? (float)x : x;
                if (Math.Abs(xv) >= 79228162514264337593543950335.0) continue;
                bool ok = TypeUtils.TryConvert(v, typeof(decimal), out object? r);
                if (Math.Floor(xv) == xv)
                {
                    Check.True(ok, "whole " + xv.ToString("R"));
                    Check.Equal(decimal.Parse(new BigInteger(xv).ToString(), CultureInfo.InvariantCulture), r, "whole " + xv.ToString("R"));
                }
                if (!ok) continue;
                Check.True(TypeUtils.TryConvert(r, single ? typeof(float) : typeof(double), out object? back), "back " + r);
                Check.Equal(v, back, "back " + r);
            }
        }

        // ---------- Flatten and Unflatten: a separator holding '[' ----------

        public sealed class Inner
        {
            public int B { get; set; } = 2;
            public List<int> L { get; set; } = new List<int> { 7, 8 };
        }

        public sealed class Outer
        {
            public int A { get; set; } = 1;
            public Inner In { get; set; } = new Inner();
            public Dictionary<string, int> D { get; set; } = new Dictionary<string, int> { ["k"] = 3 };
        }

        private static readonly Dictionary<string, object?> Dotted = UnflattenObject.Unflatten(FlattenObject.Flatten(new Outer()));

        // Flatten took a separator holding '[', whose output Unflatten could not read ("In[B" threw FormatException).
        // Such a separator is refused by both; every other one round-trips to the tree the default separator gives.
        public void FlattenSeparator_HoldingBracket_IsRefused_OthersRoundTrip()
        {
            foreach (string sep in new[] { ".", "/", "__", "->", "]", "]]", "x]", ".]", "\"", "'", " ", "[", "[x", "[0]", "x[", ".[" })
            {
                if (sep.IndexOf('[') >= 0)
                {
                    Check.Equal("separator", Check.Throws<ArgumentException>(() => FlattenObject.Flatten(new Outer(), sep), "Flatten " + sep).ParamName, "Flatten " + sep);
                    Check.Equal("separator", Check.Throws<ArgumentException>(() => UnflattenObject.Unflatten(new Dictionary<string, object?>(), sep), "Unflatten " + sep).ParamName, "Unflatten " + sep);
                    continue;
                }
                var tree = UnflattenObject.Unflatten(FlattenObject.Flatten(new Outer(), sep), sep);
                Check.True(DeepEquals.Equals(Dotted, tree), "separator " + sep + ": " + string.Join(";", FlattenObject.Flatten(tree).Select(kv => kv.Key + "=" + kv.Value)));
            }
        }

        // ---------- AttributeCache: a member that returns attributes of other types ----------

        private sealed class Loose : MemberInfo
        {
            public override Type DeclaringType => typeof(object);
            public override MemberTypes MemberType => MemberTypes.Custom;
            public override string Name => "Loose";
            public override Type ReflectedType => typeof(object);
            public override object[] GetCustomAttributes(bool inherit) => new Attribute[] { new ObsoleteAttribute("x"), new SerializableAttribute() };
            public override object[] GetCustomAttributes(Type attributeType, bool inherit) => GetCustomAttributes(inherit);
            public override bool IsDefined(Type attributeType, bool inherit) => true;
        }

        // A custom MemberInfo need not filter by the type asked for: Has<T> was true while Get<T> and GetAll<T> threw
        // InvalidCastException. Only attributes of the type asked for count now.
        public void AttributeCache_CustomMemberOfOtherTypes_FiltersByType()
        {
            var m = new Loose();
            Check.False(AttributeCache.Has<FlagsAttribute>(m), "Has absent");
            Check.Equal(null, AttributeCache.Get<FlagsAttribute>(m), "Get absent");
            Check.Equal(0, AttributeCache.GetAll<FlagsAttribute>(m).Count, "GetAll absent");
            Check.True(AttributeCache.Has<ObsoleteAttribute>(m), "Has present");
            Check.Equal("x", AttributeCache.Get<ObsoleteAttribute>(m)!.Message, "Get present");
            Check.Equal(1, AttributeCache.GetAll<SerializableAttribute>(m).Count, "GetAll present");
            Check.Equal(2, AttributeCache.GetAll<Attribute>(m).Count, "GetAll base type");
        }

        // A decimal of random digits and scale.
        private static decimal Random(Random rng)
        {
            int lo = rng.Next(), mid = rng.Next(4) == 0 ? 0 : rng.Next(), hi = rng.Next(3) == 0 ? 0 : rng.Next(1 << rng.Next(1, 31));
            byte scale = (byte)rng.Next(29);
            var d = new decimal(lo, mid, hi, rng.Next(2) == 0, scale);
            return rng.Next(3) == 0 ? decimal.Truncate(d) * 1.000m : d;
        }

        // The double nearest dec, ties to even, in exact arithmetic.
        private static double Nearest(decimal dec)
        {
            int[] bits = decimal.GetBits(dec);
            BigInteger n = (new BigInteger((uint)bits[2]) << 64) | (new BigInteger((uint)bits[1]) << 32) | (uint)bits[0];
            if (n.IsZero) return dec < 0 ? -0.0 : 0.0;
            BigInteger den = BigInteger.Pow(10, (bits[3] >> 16) & 0xFF);
            // Scale so the quotient has 53 bits before rounding: q = n·2^-e / den in [2^52, 2^53).
            int e = (int)Math.Floor(BigInteger.Log(n, 2) - BigInteger.Log(den, 2)) - 52;
            BigInteger q, rem, num = e < 0 ? n << -e : n, d = e > 0 ? den << e : den;
            q = BigInteger.DivRem(num, d, out rem);
            while (q >= BigInteger.One << 53) { e++; d = e > 0 ? den << e : den; num = e < 0 ? n << -e : n; q = BigInteger.DivRem(num, d, out rem); }
            while (q < BigInteger.One << 52) { e--; d = e > 0 ? den << e : den; num = e < 0 ? n << -e : n; q = BigInteger.DivRem(num, d, out rem); }
            int c = (rem * 2).CompareTo(d);
            if (c > 0 || (c == 0 && !q.IsEven)) q++;
            double v = (double)q * Math.Pow(2, e);
            return dec < 0 ? -v : v;
        }
    }
}
