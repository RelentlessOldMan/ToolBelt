using System;
using System.Numerics;
using ToolBelt.Objects;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Objects
{
    // Round 282 (objects, functional, grids, graphs, intervals, confirmation pass): each failed on the code before its fix.
    public sealed class ObjectsReview282Tests
    {
        public sealed class Box
        {
            public float F { get; set; }
            public double D { get; set; }
        }

        // ---------- DeepEquals and PropertyDiff: FloatTolerance ----------

        // Two floats were subtracted in float, so float.MaxValue and -float.MaxValue differed by infinity and failed any
        // finite tolerance, and 3e38 and -1e38 failed a tolerance of exactly their difference.
        public void FloatTolerance_FloatDifferenceBeyondFloatRange_IsMeasured()
        {
            var huge = new ObjectComparisonOptions { FloatTolerance = double.MaxValue };
            Check.True(DeepEquals.Equals(float.MaxValue, -float.MaxValue, huge), "MaxValue and -MaxValue");
            Check.True(DeepEquals.Equals(3e38f, -1e38f, new ObjectComparisonOptions { FloatTolerance = (double)3e38f + 1e38f }), "difference exactly the tolerance");
            Check.Equal(0, PropertyDiff.Compare(new Box { F = float.MaxValue }, new Box { F = -float.MaxValue }, huge).Count, "PropertyDiff");
        }

        // The rounded difference was compared, so 1e17 and -3 passed a tolerance of 1e17 (their difference is 1e17 + 3).
        // Graded against the exact difference over random pairs, with the tolerance on and next to the rounded one.
        public void FloatTolerance_IsExact()
        {
            Check.False(DeepEquals.Equals(1e17, -3.0, new ObjectComparisonOptions { FloatTolerance = 1e17 }), "1e17 and -3");
            Check.False(DeepEquals.Equals(1e8f, -3f, new ObjectComparisonOptions { FloatTolerance = 1e8 }), "1e8f and -3f");
            var rng = new Random(2821);
            for (int t = 0; t < 40000; t++)
            {
                bool single = t % 2 == 1;
                double a = Pick(rng, single), b = rng.Next(3) == 0 ? Pick(rng, single) : Near(rng, a, single);
                double d = Math.Abs(a - b);
                double tol;
                switch (rng.Next(6))
                {
                    case 0: tol = d; break;
                    case 1: tol = Step(d, 1); break;
                    case 2: tol = Step(d, -1); break;
                    case 3: tol = double.PositiveInfinity; break;
                    case 4: tol = double.MaxValue; break;
                    default: tol = Math.Abs(Pick(rng, false)); break;
                }
                if (!(tol > 0)) continue;
                bool want = Reference(a, b, tol);
                var opt = new ObjectComparisonOptions { FloatTolerance = tol };
                string what = $"trial {t}: {a:R} and {b:R} within {tol:R} ({(single ? "float" : "double")})";
                if (single)
                {
                    Check.Equal(want, DeepEquals.Equals((float)a, (float)b, opt), what);
                    Check.Equal(want ? 0 : 1, PropertyDiff.Compare(new Box { F = (float)a }, new Box { F = (float)b }, opt).Count, "PropertyDiff, " + what);
                }
                else
                {
                    Check.Equal(want, DeepEquals.Equals(a, b, opt), what);
                    Check.Equal(want ? 0 : 1, PropertyDiff.Compare(new Box { D = a }, new Box { D = b }, opt).Count, "PropertyDiff, " + what);
                }
            }
        }

        // A NaN or negative tolerance was taken and meant exact comparison.
        public void FloatTolerance_NegativeOrNaN_IsRefused()
        {
            foreach (double bad in new[] { double.NaN, -1.0, -double.Epsilon, double.NegativeInfinity })
            {
                var opt = new ObjectComparisonOptions();
                var ex = Check.Throws<ArgumentOutOfRangeException>(() => opt.FloatTolerance = bad, bad.ToString("R"));
                Check.Equal("value", ex.ParamName, "ParamName");
                Check.Equal(0.0, opt.FloatTolerance, "unchanged");
            }
            foreach (double ok in new[] { 0.0, -0.0, double.Epsilon, 1.0, double.PositiveInfinity })
                Check.Equal(ok, new ObjectComparisonOptions { FloatTolerance = ok }.FloatTolerance, ok.ToString("R"));
            Check.True(DeepEquals.Equals(double.PositiveInfinity, double.NegativeInfinity, new ObjectComparisonOptions { FloatTolerance = double.PositiveInfinity }), "an infinite tolerance accepts any two numbers");
            Check.False(DeepEquals.Equals(double.NaN, 1.0, new ObjectComparisonOptions { FloatTolerance = double.PositiveInfinity }), "but not NaN and a number");
        }

        // ---------- TypeUtils.TryConvert: a number to bool ----------

        // Convert.ChangeType made every nonzero number true, so 2.5, 7 and NaN converted, losing the number. Only 0 and 1
        // convert now, from every numeric type, an enum's number included.
        public enum Small : sbyte { Zero = 0, One = 1, Two = 2, Minus = -1 }

        public void TryConvert_NumberToBool_OnlyZeroAndOne()
        {
            var rng = new Random(2822);
            Func<double, object>[] make =
            {
                x => (byte)Math.Abs(x), x => (sbyte)x, x => (short)x, x => (ushort)Math.Abs(x), x => (int)x, x => (uint)Math.Abs(x),
                x => (long)x, x => (ulong)Math.Abs(x), x => (float)x, x => x, x => (decimal)x, x => (Small)(sbyte)x,
            };
            double[] values = { 0, 1, -1, 2, 7, 0.5, 2.5, 1.0000001, 0.9999999, -0.0, double.NaN, double.PositiveInfinity, 255, 1e-300 };
            for (int t = 0; t < 4000; t++)
            {
                double x = rng.Next(3) == 0 ? Math.Round(rng.NextDouble() * 4 - 1, rng.Next(3)) : values[rng.Next(values.Length)];
                int k = rng.Next(make.Length);
                if ((double.IsNaN(x) || double.IsInfinity(x) || Math.Abs(x) < 1e-200 && x != 0) && k != 8 && k != 9) continue;
                object v;
                try { v = make[k](x); } catch (OverflowException) { continue; }
                decimal n = v is double dv ? (decimal)(dv == 0 ? 0 : dv == 1 ? 1 : 2) : v is float fv ? (fv == 0 ? 0 : fv == 1 ? 1 : 2)
                    : Convert.ToDecimal(v is Enum ? (object)(sbyte)(Small)v : v, System.Globalization.CultureInfo.InvariantCulture);
                bool ok = TypeUtils.TryConvert(v, typeof(bool), out object? r);
                string what = $"{v} ({v.GetType().Name})";
                Check.Equal(n == 0 || n == 1, ok, what);
                if (ok) Check.Equal((object)(n == 1), r, what);
                Check.Equal(ok, TypeUtils.TryConvert(v, typeof(bool?), out _), "bool?, " + what);
            }
            Check.True(TypeUtils.TryConvert("true", typeof(bool), out object? text) && (bool)text!, "text still parses");
        }

        // ---------- PropertyPath: a null path ----------

        // A null path threw ArgumentException, where a null argument throws ArgumentNullException.
        public void PropertyPath_NullPath_ThrowsArgumentNull()
        {
            var box = new Box();
            Check.Equal("path", Check.Throws<ArgumentNullException>(() => PropertyPath.Get(box, null!), "Get").ParamName, "Get");
            Check.Equal("path", Check.Throws<ArgumentNullException>(() => PropertyPath.Set(box, null!, 1.0), "Set").ParamName, "Set");
            Check.False(PropertyPath.TryGet(box, null!, out _), "TryGet");
            Check.Equal("path", Check.Throws<ArgumentException>(() => PropertyPath.Get(box, ""), "empty").ParamName, "empty");
        }

        // |a - b| <= tol in exact arithmetic: each value as an integer count of 2^-1074.
        private static bool Reference(double a, double b, double tol)
        {
            if (a.Equals(b)) return true;
            if (double.IsNaN(a) || double.IsNaN(b)) return false;
            if (double.IsInfinity(a) || double.IsInfinity(b) || double.IsPositiveInfinity(tol)) return double.IsPositiveInfinity(tol);
            return BigInteger.Abs(Exact(a) - Exact(b)) <= Exact(tol);
        }

        private static BigInteger Exact(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long frac = bits & ((1L << 52) - 1);
            BigInteger m = exp == 0 ? frac : frac | (1L << 52);
            m <<= exp == 0 ? 0 : exp - 1;
            return bits < 0 ? -m : m;
        }

        // A value of random sign and magnitude, now and then a special or extreme one.
        private static double Pick(Random rng, bool single)
        {
            double[] odd = single
                ? new double[] { 0.0, -0.0, float.MaxValue, -float.MaxValue, float.Epsilon, -float.Epsilon, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e-38 }
                : new double[] { 0.0, -0.0, double.MaxValue, -double.MaxValue, double.Epsilon, -double.Epsilon, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 2.2250738585072014e-308 };
            if (rng.Next(8) == 0) return Round(odd[rng.Next(odd.Length)], single);
            int span = single ? 120 : 1000;
            double x = (rng.NextDouble() + 0.5) * Math.Pow(2, rng.Next(-span, span + 1));
            return Round(rng.Next(2) == 0 ? -x : x, single);
        }

        // A value a few steps from a, or of the opposite sign with a small magnitude, so the difference rounds.
        private static double Near(Random rng, double a, bool single)
        {
            if (double.IsNaN(a) || double.IsInfinity(a)) return Pick(rng, single);
            if (rng.Next(2) == 0) return Round(-Math.Sign(a == 0 ? 1 : a) * rng.Next(1, 9) * Math.Pow(2, rng.Next(-60, 4)), single);
            double x = a;
            for (int i = rng.Next(1, 4); i > 0; i--) x = single ? (float)Step((float)x, rng.Next(2) * 2 - 1, true) : Step(x, rng.Next(2) * 2 - 1);
            return x;
        }

        private static double Round(double x, bool single) => single ? (float)x : x;

        // The next representable double (or float) up or down in magnitude.
        private static double Step(double x, int dir, bool single = false)
        {
            if (single)
            {
                float f = (float)x;
                if (float.IsInfinity(f) || float.IsNaN(f)) return f;
                int fb = BitConverter.ToInt32(BitConverter.GetBytes(f), 0);
                if (dir < 0 && (fb & 0x7FFFFFFF) == 0) return f;
                return BitConverter.ToSingle(BitConverter.GetBytes(fb + dir), 0);
            }
            if (double.IsInfinity(x) || double.IsNaN(x)) return x;
            long bits = BitConverter.DoubleToInt64Bits(x);
            if (dir < 0 && (bits & long.MaxValue) == 0) return x;
            return BitConverter.Int64BitsToDouble(bits + dir);
        }
    }
}
