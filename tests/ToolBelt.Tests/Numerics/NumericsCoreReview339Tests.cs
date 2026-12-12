using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 339 (numerics core, thirty-third pass): each test failed before its fix.
    public sealed class NumericsCoreReview339Tests
    {
        // ---------- Polynomial.Evaluate: the retry's running exponent ----------

        // The retry holds m·2^e, and e grows by ~1,024 a term near 1e308: as an int it wrapped after ~2 million terms,
        // was reset to 0, and the leading part was dropped (x^3000000 + 5 at 1e308 gave 5; a checked build threw).
        public void Evaluate_LongOverflowingPolynomial_StaysInfinite()
        {
            foreach (int degree in new[] { 2_100_000, 3_000_000, 3_000_001 })
            {
                var c = new double[degree + 1];
                c[0] = 5;
                c[degree] = 1;
                var p = new Polynomial(c);
                Check.Equal(double.PositiveInfinity, p.Evaluate(1e308), $"degree {degree} at 1e308");
                Check.Equal(degree % 2 == 0 ? double.PositiveInfinity : double.NegativeInfinity, p.Evaluate(-1e308), $"degree {degree} at -1e308");
                Check.Equal(degree % 2 == 0 ? double.PositiveInfinity : double.NegativeInfinity, p.Evaluate(-2), $"degree {degree} at -2");
                c[degree] = -0.5;
                p = new Polynomial(c);
                Check.Equal(double.NegativeInfinity, p.Evaluate(1e308), $"degree {degree}, -0.5 leading, at 1e308");
                Check.Equal(5.0, p.Evaluate(0.5), $"degree {degree} at 0.5");
                // With no constant no coefficient is scaled by 2^-e; the last step scales the value up by 2^e.
                c[0] = 0;
                c[degree] = 1;
                p = new Polynomial(c);
                Check.Equal(double.PositiveInfinity, p.Evaluate(1e308), $"degree {degree}, no constant, at 1e308");
            }
        }

        // ---------- RootFinding.Newton: a supplied derivative that returns NaN ----------

        // The derivative returning NaN was reported as having vanished.
        public void Newton_SuppliedDerivativeNaN_SaysSo()
        {
            var r = RootFinding.Newton(x => x - 1, 5, x => double.NaN);
            Check.False(r.Converged);
            Check.True(r.Message.Contains("NaN") && !r.Message.Contains("vanished"), r.Message);
            r = RootFinding.Newton(x => x - 1, 5, x => 0);
            Check.False(r.Converged);
            Check.True(r.Message.Contains("vanished"), r.Message);
            // A residual within tolerance at a sign change still converges, as it did for either.
            Check.True(RootFinding.Newton(x => x - 1, 1 + 1e-14, x => double.NaN).Converged);
        }

        // ---------- LookupTable.InverseLookup: one check, a binary search ----------

        // Every call checked all of y for monotonicity and scanned for the segment: 2 ms a call at 2 million points.
        // Graded against the scan it replaced (the first segment that reaches y, interpolated alone), over tables with
        // flat runs, rising and falling, at knots, between them and on the runs.
        public void InverseLookup_MatchesTheScan_AndIsFast()
        {
            var rng = new Random(339);
            int checkedLookups = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 2 + rng.Next(trial < 2000 ? 12 : 200);
                var x = new double[n];
                var y = new double[n];
                double xv = rng.NextDouble() * 10 - 5, yv = rng.NextDouble() * 10 - 5;
                bool down = rng.Next(2) == 0;
                for (int i = 0; i < n; i++)
                {
                    x[i] = xv;
                    y[i] = yv;
                    xv += rng.Next(4) == 0 ? Math.Pow(2, -rng.Next(40)) : rng.NextDouble() * 3 + 1e-9;
                    double step = rng.Next(3) == 0 ? 0 : rng.NextDouble() * (rng.Next(5) == 0 ? 1e-12 : 5);
                    yv += down ? -step : step;
                }
                if (rng.Next(50) == 0) for (int i = 0; i < n; i++) y[i] = y[0]; // all flat
                var table = new LookupTable(x, y);
                for (int q = 0; q < 20; q++)
                {
                    double target;
                    int k = rng.Next(n);
                    switch (rng.Next(3))
                    {
                        case 0: target = y[k]; break;
                        case 1: target = k + 1 < n ? y[k] + (y[k + 1] - y[k]) * rng.NextDouble() : y[k]; break;
                        default: target = Math.Min(y[0], y[n - 1]) + Math.Abs(y[n - 1] - y[0]) * rng.NextDouble(); break;
                    }
                    Check.Equal(Scan(x, y, target), table.InverseLookup(target), $"trial {trial}, y = {target:R}");
                    checkedLookups++;
                }
            }
            Check.True(checkedLookups == 60000, $"checked {checkedLookups}");

            // Still refused when y is not monotone, and out of range or NaN still named.
            var bumpy = new LookupTable(new[] { 0.0, 1, 2 }, new[] { 0.0, 2, 1 });
            Check.Throws<InvalidOperationException>(() => bumpy.InverseLookup(1));
            var line = new LookupTable(new[] { 0.0, 1, 2 }, new[] { 4.0, 2, 0 });
            Check.Equal("y", Check.Throws<ArgumentOutOfRangeException>(() => line.InverseLookup(5)).ParamName);
            Check.Equal("y", Check.Throws<ArgumentOutOfRangeException>(() => line.InverseLookup(double.NaN)).ParamName);
            Check.Equal(0.5, line.InverseLookup(3));

            int big = 2_000_000;
            var bx = new double[big];
            for (int i = 0; i < big; i++) bx[i] = i;
            var identity = new LookupTable(bx, bx);
            double sum = 0;
            double interpolate = Fastest(() => { for (int i = 0; i < 2000; i++) sum += identity.Interpolate(i * 997 + 0.5); });
            double inverse = Fastest(() => { for (int i = 0; i < 2000; i++) sum += identity.InverseLookup(i * 997 + 0.5); });
            Check.True(inverse < 20 * interpolate + 100, $"inverse {inverse} ms, interpolate {interpolate} ms");
            Check.Equal(1_000_000.25, identity.InverseLookup(1_000_000.25));
        }

        // The scan InverseLookup used: the first segment whose y range holds the target, interpolated alone.
        private static double Scan(double[] x, double[] y, double target)
        {
            for (int i = 1; i < y.Length; i++)
            {
                double a = y[i - 1], b = y[i];
                if (target >= Math.Min(a, b) && target <= Math.Max(a, b))
                    return new LookupTable(new[] { x[i - 1], x[i] }, new[] { a, b }).InverseLookup(target);
            }
            throw new InvalidOperationException("no segment");
        }

        // ---------- Percentile and EmpiricalDistribution.Quantile: the rank from a decimal ----------

        // A P of 13–15 places ranked m·(n − 1) / 10^(k+2) in doubles, where m·(n − 1) passed 2^53 and m itself could be
        // rounded: an ulp off in about 1 case in 4 at 15 places; Quantile likewise for p of 13–15 places, and p of 16–17
        // places (P of 14–15) was not read as a decimal at all, so the two disagreed. On data 0 .. n − 1 the value is
        // the rank itself; graded against the exact rank of the decimal (the one with fewest places whose nearest double
        // is the argument), rounded once.
        public void PercentileAndQuantile_RankFromTheDecimal_RoundedOnce()
        {
            var rng = new Random(3391);
            int graded = 0, agreed = 0;
            for (int trial = 0; trial < 6000; trial++)
            {
                int n = 2 + rng.Next(trial % 3 == 0 ? 30 : 5000), last = n - 1;
                int k = rng.Next(16);
                BigInteger m = RandomDigits(rng, k + 2);
                if (rng.Next(20) == 0) m = BigInteger.Pow(10, k) * 100;
                if (m.IsZero) continue;
                double P = Nearest(m, BigInteger.Pow(10, k));
                var data = Enumerable.Range(0, n).Select(i => (double)i).ToArray();
                double rankP = ExpectedRank(P, last, 100);
                Check.Equal(rankP, Percentile.Compute(data, P), $"trial {trial}: n {n}, P {m}/10^{k}");
                double p = Nearest(m, BigInteger.Pow(10, k + 2));
                double rankQ = ExpectedRank(p, last, 1);
                Check.Equal(rankQ, new EmpiricalDistribution(data).Quantile(p), $"trial {trial}: n {n}, p {m}/10^{k + 2}");
                graded++;
                // Where both are read as the same decimal (p's is P's over 100), the two agree on any data.
                if (rankP == rankQ)
                {
                    var noisy = data.Select(i => i * 1e6 + rng.NextDouble()).ToArray();
                    Check.Equal(Percentile.Compute(noisy, P), new EmpiricalDistribution(noisy).Quantile(p), $"trial {trial} agree");
                    agreed++;
                }
            }
            Check.True(graded > 5800 && agreed > 5000, $"graded {graded}, agreed {agreed}");
            // The reviewers' cases.
            Check.Equal(169.4154083865758, new EmpiricalDistribution(Enumerable.Range(0, 1571).Select(i => (double)i).ToArray()).Quantile(0.10790790343094));
            Check.Equal(29.175177245016492, Percentile.Compute(Enumerable.Range(0, 307).Select(i => (double)i).ToArray(), 9.5343716486982));
            // Ties: 64 + 2^-15 is 6400003051757812.5 / 10^14, and both 14-place neighbours round to it; the even one is
            // read. Likewise 0.5 + 2^-17 at 16 places. With 3·2^-15 and 3·2^-17 the even neighbour is the upper one.
            foreach (int odd in new[] { 1, 3 })
            {
                double tieP = 64 + odd * Math.Pow(2, -15), tieQ = 0.5 + odd * Math.Pow(2, -17);
                for (int n = 2; n < 400; n++)
                {
                    var data = Enumerable.Range(0, n).Select(i => (double)i).ToArray();
                    Check.Equal(ExpectedRank(tieP, n - 1, 100), Percentile.Compute(data, tieP), $"tie {odd} P, n {n}");
                    Check.Equal(ExpectedRank(tieQ, n - 1, 1), new EmpiricalDistribution(data).Quantile(tieQ), $"tie {odd} p, n {n}");
                }
            }
        }

        private static BigInteger RandomDigits(Random rng, int digits)
        {
            BigInteger v = 0;
            for (int i = 0; i < digits; i++) v = v * 10 + rng.Next(10);
            return v;
        }

        // The rank of v (a percentile when scale is 100, a probability when 1) over last + 1 points, as documented: k where
        // v is the nearest double to scale·k / last; otherwise the decimal with fewest places (up to 17, the nearest of
        // its places) whose nearest double is v, times last / scale, rounded once.
        private static double ExpectedRank(double v, int last, int scale)
        {
            var (a, b) = Rational(v);
            BigInteger kk = Round(a * last, b * scale);
            if (!kk.IsZero && Nearest(kk * scale, last) == v) return (double)kk;
            for (int places = 0; places <= 17; places++)
            {
                BigInteger pow = BigInteger.Pow(10, places), md = Round(a * pow, b);
                if (!md.IsZero && Nearest(md, pow) == v) return Nearest(md * last, pow * scale);
            }
            throw new InvalidOperationException("no decimal");
        }

        // v = a / b exactly, b a power of two.
        private static (BigInteger, BigInteger) Rational(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int e = (int)((bits >> 52) & 0x7FF);
            long mant = bits & 0xFFFFFFFFFFFFFL;
            if (e != 0) mant |= 1L << 52; else e = 1;
            e -= 1075;
            return e >= 0 ? (new BigInteger(mant) << e, BigInteger.One) : (new BigInteger(mant), BigInteger.One << -e);
        }

        // n / d to the nearest integer, ties to even (n ≥ 0, d > 0).
        private static BigInteger Round(BigInteger n, BigInteger d)
        {
            BigInteger q = BigInteger.DivRem(n, d, out BigInteger r);
            int c = (r * 2).CompareTo(d);
            return c > 0 || (c == 0 && !q.IsEven) ? q + 1 : q;
        }

        // The double nearest n / d (n, d > 0, in the normal range), ties to even: a guess, walked to the nearest neighbour
        // by exact comparison.
        private static double Nearest(BigInteger n, BigInteger d)
        {
            if (n.IsZero) return 0;
            double c = Math.Exp(BigInteger.Log(n) - BigInteger.Log(d));
            for (int step = 0; step < 100000; step++)
            {
                double up = Next(c, 1), down = Next(c, -1);
                if (Closer(up, c, n, d)) c = up;
                else if (Closer(down, c, n, d)) c = down;
                else return c;
            }
            throw new InvalidOperationException("did not settle");
        }

        // The neighbouring double of a positive c (Math.BitIncrement is not on .NET Framework).
        private static double Next(double c, int dir) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(c) + dir);

        // Whether u is nearer n / d than c (on a tie, whether u is even).
        private static bool Closer(double u, double c, BigInteger n, BigInteger d)
        {
            var (ua, ub) = Rational(u);
            var (ca, cb) = Rational(c);
            BigInteger du = BigInteger.Abs(ua * d - n * ub) * cb, dc = BigInteger.Abs(ca * d - n * cb) * ub;
            int cmp = du.CompareTo(dc);
            return cmp < 0 || (cmp == 0 && (BitConverter.DoubleToInt64Bits(u) & 1) == 0);
        }

        // ---------- AkimaSpline: slopes held in scaled units ----------

        // A slope is held at 2^1016 in scaled units, which was far less in the caller's once x was scaled down (or tiny y
        // up): {0, 1e-160, 1, 1e301} scaled x by 2^-501, so the slope 1.5e160 was held at 3.2e155, the curve changed with
        // a knot three segments away, and Derivative (which held the rise term too) disagreed with Interpolate. Graded
        // against a naive Akima in the caller's units, wherever every step of that is finite and normal.
        public void Akima_SlopesHeldInScaledUnits_AreTheTrueOnes()
        {
            foreach (bool modified in new[] { false, true })
            {
                var near = new AkimaSpline(new[] { 0, 1e-160, 1, 1e100 }, new[] { 0.0, 1, 0, 0 }, modified);
                var far = new AkimaSpline(new[] { 0, 1e-160, 1, 1e301 }, new[] { 0.0, 1, 0, 0 }, modified);
                for (int i = 0; i < 3; i++) Check.Equal(near.Slopes[i], far.Slopes[i], $"slope {i}");
                Check.Equal(near.Interpolate(5e-161), far.Interpolate(5e-161));
                Check.Equal(near.Derivative(2.5e-161), far.Derivative(2.5e-161));
            }
            var spike = new AkimaSpline(new[] { 0, 1e-160, 1, 1e301 }, new[] { 0.0, 1, 0, 0 });
            Check.Equal(1.5e160, spike.Slopes[0]);
            Check.Close(1.40625, spike.Derivative(2.5e-161) / 1e160, 1e-14);

            var rng = new Random(3392);
            int graded = 0;
            for (int trial = 0; trial < 4000; trial++)
            {
                int n = 4 + rng.Next(5);
                var x = new double[n];
                var y = new double[n];
                bool tinyY = trial % 4 == 3;
                double yScale = tinyY ? Math.Pow(10, -295 - rng.Next(6)) : 1;
                double xv = 0;
                int tiny = rng.Next(n - 2);
                for (int i = 0; i < n; i++)
                {
                    x[i] = xv;
                    y[i] = Math.Round(rng.NextDouble() * 8 - 4, 3) * yScale;
                    xv += i == tiny ? Math.Pow(10, tinyY ? -rng.Next(1, 8) : -rng.Next(100, 300)) * (1 + rng.NextDouble())
                        : 0.5 + rng.NextDouble();
                }
                if (!tinyY) x[n - 1] = Math.Pow(10, rng.Next(151, 308)) * (1 + rng.NextDouble()); // the far knot scales x
                bool modified = rng.Next(2) == 0;
                double[]? t = NaiveAkima(x, y, modified);
                if (t == null) continue;
                var spline = new AkimaSpline(x, y, modified);
                for (int i = 0; i < n; i++) Check.True(Math.Abs(t[i] - spline.Slopes[i]) <= 1e-12 * Math.Abs(t[i]), $"trial {trial} slope {i}: {spline.Slopes[i]:R} for {t[i]:R}");
                for (int q = 0; q < 5; q++)
                {
                    int i = rng.Next(n - 1);
                    double h = x[i + 1] - x[i], at = x[i] + rng.NextDouble() * h;
                    if (!(at > x[i] && at < x[i + 1])) continue;
                    double s = (at - x[i]) / h;
                    double d01 = -6 * s * s + 6 * s, d10 = 3 * s * s - 4 * s + 1, d11 = 3 * s * s - 2 * s;
                    double rise = (y[i + 1] - y[i]) / h;
                    double expected = d01 * rise + d10 * t[i] + d11 * t[i + 1];
                    double size = Math.Abs(d01 * rise) + Math.Abs(d10 * t[i]) + Math.Abs(d11 * t[i + 1]);
                    double got = spline.Derivative(at);
                    Check.True(Math.Abs(got - expected) <= 1e-9 * size, $"trial {trial} derivative at {at:R}: {got:R} for {expected:R}");
                    graded++;
                }
            }
            Check.True(graded > 8000, $"graded {graded}");

            // A width that overflows: the unscaled slope was y / ∞ = 0, not 1e300 / 2e308.
            var wide = new AkimaSpline(new[] { -1e308, 1e308 }, new[] { 0.0, 1e300 });
            Check.Equal(5e-9, wide.Slopes[0]);
            Check.Close(5e-9, wide.Derivative(0), 1e-14);
            Check.Equal(5e299, wide.Interpolate(0));
            // A width and a rise that both overflow.
            var diagonal = new AkimaSpline(new[] { -1e308, 1e308 }, new[] { -1e308, 1e308 });
            Check.Equal(1.0, diagonal.Slopes[0]);
            Check.Close(1.0, diagonal.Derivative(5e307), 1e-14);

            // Away from a held slope the scaled slopes stand: unscaled, these far ones are subnormal and lose bits. The
            // same knots with no held slope (x[1] = 0.5, which only points 0 to 3 read) give the same far slopes.
            for (int trial = 0; trial < 300; trial++)
            {
                var xs = new[] { 0, 1e-160, 1, 2, 3, 4, 5, 6, 1e301 };
                var ys = new double[9];
                ys[1] = 1;
                for (int i = 3; i < 8; i++) ys[i] = rng.Next(-100000, 100000) * 37 * double.Epsilon;
                var held = new AkimaSpline(xs, ys);
                xs[1] = 0.5;
                var plain = new AkimaSpline(xs, ys);
                for (int i = 4; i < xs.Length; i++) Check.Equal(plain.Slopes[i], held.Slopes[i], $"trial {trial} far slope {i}");
                for (int q = 0; q < 10; q++)
                {
                    double at = 4 + 2.5 * rng.NextDouble();
                    Check.Equal(plain.Interpolate(at), held.Interpolate(at), $"trial {trial} at {at:R}");
                }
            }

            // Both ends of a segment that a held slope reaches are worked unscaled: point 2 reads the held slope only as
            // a weight (1e160 against 1), and its slope is 1e-160; scaled at point 3, the segment from it used the held
            // weight and gave 4.7e-156 for the derivative there.
            var ax = new[] { 0, 1e-160, 1, 2, 3, 1e301 };
            var reach = new AkimaSpline(ax, new[] { 0.0, 1, 2, 2, 3, 3 });
            Check.Equal(1e-160, reach.Slopes[2]);
            for (int i = 0; i < 5; i++) Check.Equal(reach.Slopes[i], reach.Derivative(ax[i]), $"knot {i}");
            // The mirror image: the held segment is the last, and point 2 is a neighbour of the last point to read it.
            var mx = new[] { -1e301, -3, -2, -1, -1e-160, 0 };
            var mirror = new AkimaSpline(mx, new[] { 3.0, 3, 2, 2, 1, 0 });
            Check.Close(-1, mirror.Slopes[3] / 1e-160, 1e-14);
            for (int i = 1; i < 6; i++) Check.Equal(mirror.Slopes[i], mirror.Derivative(mx[i]), $"mirror knot {i}");
            // Point 4 reads the held slope (1e160) only as a weight, so its slope is 1e120 beside point 3's 1e130; worked in
            // scaled units, the held weight made it 3e124 and moved the curve between them by 3e-5. The values are exact
            // Akima, worked in rationals.
            var steep = new AkimaSpline(new[] { 0, 1e-150, 2e-150, 3e-150, 4e-150, 5e-150, 5e-150 + 1e-160, 6e-150, 1e301 },
                new[] { 1, 1, -1e-10, 0, 0, 1e-10, 1 + 1e-10, 1 + 1e-10, 1 + 1e-10 });
            Check.Close(1, steep.Slopes[4] / 1.0000026643557426e+120, 1e-13);
            Check.Close(1, steep.Interpolate(3.25e-150) / 1.4062499995312496e-21, 1e-13);
            Check.Close(1, steep.Interpolate(3.875e-150) / 1.367187498632803e-22, 1e-13);
            Check.Close(1, steep.Derivative(3.5e-150) / -2.4999999994999982e+129, 1e-13);

            // y scaled down by its largest flushes the small values beside it, and a held slope elsewhere (1e308 over the
            // smallest step) does not stop the unscaled slopes standing there.
            var beside = new AkimaSpline(new[] { -6, -5, -4, -3, -2, -1, 0, double.Epsilon }, new[] { 1e-300, 2e-300, 3e-300, 4e-300, 5e-300, 1e308, 0, 1e308 });
            Check.Close(1.5, beside.Interpolate(-5.5) / 1e-300, 1e-14);
            Check.Close(1, beside.Slopes[0] / 1e-300, 1e-14);
            Check.Close(1, beside.Derivative(-5.5) / 1e-300, 1e-14);
        }

        // Akima's slopes as written, in the caller's units; null where a step is not finite or a slope not normal.
        private static double[]? NaiveAkima(double[] x, double[] y, bool modified)
        {
            int n = x.Length;
            var m = new double[n + 3];
            for (int i = 0; i < n - 1; i++) m[i + 2] = (y[i + 1] - y[i]) / (x[i + 1] - x[i]);
            m[1] = 2 * m[2] - m[3]; m[0] = 2 * m[1] - m[2];
            m[n + 1] = 2 * m[n] - m[n - 1]; m[n + 2] = 2 * m[n + 1] - m[n];
            foreach (double v in m)
                if (double.IsNaN(v) || double.IsInfinity(v) || (v != 0 && Math.Abs(v) < 1e-305)) return null;
            var t = new double[n];
            for (int i = 0; i < n; i++)
            {
                double w1 = Math.Abs(m[i + 3] - m[i + 2]), w2 = Math.Abs(m[i + 1] - m[i]);
                if (modified) { w1 += Math.Abs(m[i + 3] + m[i + 2]) / 2; w2 += Math.Abs(m[i + 1] + m[i]) / 2; }
                if (double.IsInfinity(w1 + w2)) return null;
                t[i] = w1 + w2 == 0 ? (m[i + 1] + m[i + 2]) / 2 : (w1 / (w1 + w2)) * m[i + 1] + (w2 / (w1 + w2)) * m[i + 2];
                if (double.IsNaN(t[i]) || double.IsInfinity(t[i])) return null;
            }
            return t;
        }

        private static double Fastest(Action run)
        {
            double best = double.MaxValue;
            for (int i = 0; i < 3; i++)
            {
                var watch = Stopwatch.StartNew();
                run();
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }
            return best;
        }
    }
}
