using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 365 (Signal analysis, twenty-seventh pass). Each test failed before its fix. The timing
    // tests time the slow and the plain input in turns, so a burst of load slows both.
    public sealed class SignalReview365Tests
    {
        // The best of five runs of each, in turns, after three of each to warm up: (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            for (int i = 0; i < 3; i++) { slow(); plain(); }
            double a = double.MaxValue, b = double.MaxValue;
            for (int i = 0; i < 5; i++)
            {
                var watch = Stopwatch.StartNew();
                slow();
                a = Math.Min(a, watch.Elapsed.TotalMilliseconds);
                watch.Restart();
                plain();
                b = Math.Min(b, watch.Elapsed.TotalMilliseconds);
            }
            return (a, b);
        }

        // Three attempts, each side's best over all of them compared once: load only slows code, and passing on
        // any one attempt let a burst that slowed only the plain runs pass slow code (R387-1, round 389).
        private static void CheckFast(Action slow, Action plain, double bound, double slack, string what)
        {
            string seen = "";
            double a = double.MaxValue, b = double.MaxValue;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var (x, y) = TimePair(slow, plain);
                a = Math.Min(a, x);
                b = Math.Min(b, y);
                seen += " " + x + "/" + y + " ms";
            }
            if (!(a < bound * b + slack)) throw new CheckFailedException(what + ", slow/plain:" + seen);
        }

        private static void CheckClose(double want, double got, double tolerance, string what)
        {
            if (!(Math.Abs(got - want) <= tolerance * Math.Abs(want)))
                throw new CheckFailedException(what + ": " + got.ToString("R") + " for " + want.ToString("R"));
        }

        // ---------- WelchPsd and Multitaper: quiet bins beside loud ones ----------

        // |X|² was squared at the segment's scale: a quiet bin in a segment with a loud one underflowed. Here DC and
        // Nyquist are exactly ±2e-140 (the loud samples cancel), so their density is 4e-280/4.
        public void Welch_QuietBinsBesideLoud_AreKept()
        {
            var (_, psd) = WelchPsd.Estimate(new[] { 1e150, 1e-140, -1e150, 1e-140 }, 1, 4, 0, WindowType.Rectangular);
            CheckClose(1e-280, psd[0], 1e-14, "DC");
            CheckClose(2e300, psd[1], 1e-14, "middle");
            CheckClose(1e-280, psd[2], 1e-14, "Nyquist");
            // 1e300 beside 1: DC and Nyquist are 1, the middle bin ∞ (|2e300|²/4)
            (_, psd) = WelchPsd.Estimate(new[] { 1e300, 1, -1e300, 1 }, 1, 4, 0, WindowType.Rectangular);
            CheckClose(1, psd[0], 1e-14, "DC beside 1e300");
            Check.True(double.IsPositiveInfinity(psd[1]), "middle beside 1e300: " + psd[1]);
            CheckClose(1, psd[2], 1e-14, "Nyquist beside 1e300");
            // 2^-60 beside 1e300 is subnormal once the segment is scaled (exactly, a power of two): DC is 2^-59, so 2^-120
            double t = Math.Pow(2, -60);
            (_, psd) = WelchPsd.Estimate(new[] { 1e300, t, -1e300, t }, 1, 4, 0, WindowType.Rectangular);
            Check.Equal(Math.Pow(2, -120), psd[0]);
        }

        // Against an FFT of the same tapered record unscaled: the loud samples' tapered values cancel exactly, so the even
        // bins hold only the quiet sample's 1e-140 (densities near 1e-281, which the record's scale squared to 0).
        public void Multitaper_QuietBinsBesideLoud_AreKept()
        {
            const int n = 16;
            double amplitude = Math.Sqrt(2.0 / (n + 1));
            Func<int, double> taper = i => Math.Sin(Math.PI * (i + 1) / (n + 1));
            var y = new double[n];
            y[1] = 1e150;
            y[3] = 1e-140;
            double t1 = y[1] * amplitude * taper(1), start = -1e150 * taper(1) / taper(9);
            bool found = false;
            for (int k = -200; k <= 200 && !found; k++)
            {
                y[9] = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(start) + k);
                found = y[9] * amplitude * taper(9) == -t1;
            }
            Check.True(found, "no cancelling sample");
            var tapered = new double[n];
            for (int i = 0; i < n; i++) tapered[i] = y[i] * amplitude * taper(i);
            var fft = Fft.Forward(tapered);
            var (_, psd) = Multitaper.Estimate(y, 1, 1);
            int even = 0;
            for (int b = 0; b <= n / 2; b++)
            {
                double want = (b == 0 || b == n / 2 ? 1 : 2) * fft[b].Magnitude * fft[b].Magnitude;
                if (want < 1e-200) even++;
                CheckClose(want, psd[b], 1e-12, "bin " + b);
            }
            Check.True(even >= 4, "only " + even + " quiet bins");
        }

        // The quiet sample 2^-60 beside 1e300 is subnormal once the record is scaled, and so are the quiet bins: against the
        // unscaled FFT to the subnormal grid's precision.
        public void Multitaper_SubnormalBinsBesideLoud_AreKept()
        {
            const int n = 16;
            double amplitude = Math.Sqrt(2.0 / (n + 1));
            Func<int, double> taper = i => Math.Sin(Math.PI * (i + 1) / (n + 1));
            var y = new double[n];
            y[1] = 1e300;
            y[3] = Math.Pow(2, -60);
            double t1 = y[1] * amplitude * taper(1), start = -1e300 * taper(1) / taper(9);
            bool found = false;
            for (int k = -200; k <= 200 && !found; k++)
            {
                y[9] = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(start) + k);
                found = y[9] * amplitude * taper(9) == -t1;
            }
            Check.True(found, "no cancelling sample");
            var tapered = new double[n];
            for (int i = 0; i < n; i++) tapered[i] = y[i] * amplitude * taper(i);
            var fft = Fft.Forward(tapered);
            var (_, psd) = Multitaper.Estimate(y, 1, 1);
            for (int b = 0; b <= n / 2; b += 2)
                CheckClose((b == 0 || b == n / 2 ? 1 : 2) * fft[b].Magnitude * fft[b].Magnitude, psd[b], 1e-3, "bin " + b);
        }

        // Five tapers over records of every scale, against FFTs of the tapered records unscaled: the bins' exponents differ
        // from taper to taper, so each bin's sum is kept at its own.
        public void Multitaper_SeveralTapers_MatchUnscaled()
        {
            var rng = new Random(3652);
            const int n = 64, tapers = 5;
            double amplitude = Math.Sqrt(2.0 / (n + 1));
            foreach (double level in new[] { 1.0, 1e-150, 1e150, 1e-300 })
            {
                var y = new double[n];
                for (int i = 0; i < n; i++) y[i] = (rng.NextDouble() - 0.5) * level * (i % 7 == 0 ? 1 : 1e-6);
                var want = new double[n / 2 + 1];
                var factor = level < 1e-200 ? Math.Pow(2, 600) : 1;   // the reference's own |X|² kept normal
                for (int k = 1; k <= tapers; k++)
                {
                    var tapered = new double[n];
                    for (int i = 0; i < n; i++) tapered[i] = y[i] * factor * amplitude * Math.Sin(Math.PI * k * (i + 1) / (n + 1));
                    var fft = Fft.Forward(tapered);
                    for (int b = 0; b <= n / 2; b++) want[b] += (b == 0 || b == n / 2 ? 1 : 2) * fft[b].Magnitude * fft[b].Magnitude;
                }
                var (_, psd) = Multitaper.Estimate(y, 1, tapers);
                for (int b = 0; b <= n / 2; b++)
                    CheckClose(want[b] / tapers / factor / factor, psd[b], 1e-12, "level " + level + " bin " + b);
            }
        }

        // ---------- Convolution: a power-of-two result ----------

        // The rounding was checked against the smaller of the gaps either side: at a power of two the error on the wide
        // side failed it, and every element of a derivative kernel over a ramp of slope 1 or 2 (results ±1, ±2) went
        // exact, 4 to 35 times as long as over a ramp of slope 0.37.
        public void Convolve_PowerOfTwoResults_AreFast()
        {
            var kernel = new[] { -0.2, -0.1, 0, 0.1, 0.2 };
            int n = 200000;
            var one = new double[n];
            var two = new double[n];
            var other = new double[n];
            for (int i = 0; i < n; i++) { one[i] = i; two[i] = 2.0 * i; other[i] = 0.37 * i; }
            var r = Convolution.Convolve(one, kernel);
            // past index 1,700 the terms cancel by 2^-10 and the sum, −10·0.1 in doubles, is rounded once
            for (int i = 2000; i < n; i++) Check.Equal(-1.0, r[i]);
            CheckFast(() => Convolution.Convolve(one, kernel), () => Convolution.Convolve(other, kernel), 2, 5, "slope 1");
            CheckFast(() => Convolution.Convolve(two, kernel), () => Convolution.Convolve(other, kernel), 2, 5, "slope 2");
        }

        // Each side against its own gap, against the exact sum rounded once: sums a hair either side of a power of two's
        // midpoints, and next to MaxValue.
        public void Convolve_PowerOfTwoResults_MatchExact()
        {
            double half = Math.Pow(2, -53), quarter = Math.Pow(2, -54);
            foreach (double p in new[] { 1.0, 2.0, 0.5, Math.Pow(2, 900), Math.Pow(2, -900) })
            {
                foreach (double sign in new[] { 1.0, -1.0 })
                {
                    // p ± p·2^-53 is a midpoint above and the point below at a quarter of p's upper gap
                    foreach (double off in new[] { quarter, -quarter, half, -half, half * 0.75, -half * 0.75, quarter * 0.75, -quarter * 0.75 })
                    {
                        // [p, p·off] ∗ [1, 1] gives p + p·off at index 1 (exact products)
                        double a = sign * p, b = sign * p * off;
                        double got = Convolution.Convolve(new[] { a, b }, new[] { 1.0, 1.0 })[1];
                        double want = Exact(a, b);
                        if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                            throw new CheckFailedException(a.ToString("R") + " + " + b.ToString("R") + ": " + got.ToString("R") + " for " + want.ToString("R"));
                    }
                }
            }
            // x·y + p + o − x'·y' with inexact products (their errors are carried and bounded), o swept across p's
            // midpoints either side
            var rng = new Random(3653);
            foreach (double p in new[] { 1.0, 2.0, Math.Pow(2, 300), Math.Pow(2, -300) })
            {
                for (int trial = 0; trial < 60; trial++)
                {
                    double x = (1 + rng.NextDouble()) * 64 * Math.Sqrt(p), y = (1 + rng.NextDouble()) * 32 * Math.Sqrt(p);
                    double x2 = x * (1 + rng.NextDouble() * 1e-3), y2 = x * y / x2;
                    var (mx, ex) = Decompose(x); var (my, ey) = Decompose(y); var (mx2, ex2) = Decompose(x2); var (my2, ey2) = Decompose(y2);
                    // R = x·y − x2·y2 exactly, in units of 2^e0
                    int e0 = Math.Min(ex + ey, ex2 + ey2) - 200;
                    BigInteger r = (new BigInteger(mx) * my << (ex + ey - e0)) - (new BigInteger(mx2) * my2 << (ex2 + ey2 - e0));
                    double side = trial % 2 == 0 ? 0.25 : -0.125;             // the midpoint above p, or the one below
                    var (mp, ep) = Decompose(p);
                    BigInteger target = (new BigInteger(mp) << (ep - e0)) + (new BigInteger(mp) << (ep - e0)) / (side > 0 ? (BigInteger.One << 53) : -(BigInteger.One << 54));
                    double o0 = Nearest(target - (new BigInteger(mp) << (ep - e0)) - r, e0);
                    for (int step = -40; step <= 40; step++)
                    {
                        double o = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(o0) + step);
                        var (mo, eo) = Decompose(o);
                        BigInteger sum = (new BigInteger(mp) << (ep - e0)) + (new BigInteger(mo) << (eo - e0)) + r;
                        double want = Nearest(sum, e0);
                        double got = Convolution.Convolve(new[] { x, p, o, -x2 }, new[] { y2, 1.0, 1.0, y })[3];
                        if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                            throw new CheckFailedException($"p {p:R} x {x:R} y {y:R} x2 {x2:R} y2 {y2:R} o {o:R}: {got:R} for {want:R}");
                    }
                }
            }
            // p − p·2^-54 is the midpoint below p and rounds up to it, so the sum's double-double rests exactly there; a third
            // term too small for the compensation to hold (under half its ulp) settles which side the exact sum is on. ±2^20·p
            // either side cancel, so the element is re-summed (a sum without cancellation keeps the plain one).
            foreach (double p in new[] { 1.0, 2.0, Math.Pow(2, 900), Math.Pow(2, -900) })
            {
                foreach (double sign in new[] { 1.0, -1.0 })
                {
                    foreach (double k in new[] { 1.0, 1.5, 1.9, -1.0, -1.9 })
                    {
                        double big = sign * p * 1048576;
                        double[] terms = { big, sign * p, -sign * p * quarter, -sign * p * k * Math.Pow(2, -108), -big };
                        BigInteger sum = BigInteger.Zero;
                        foreach (double t in terms)
                        {
                            var (mt, et) = Decompose(t);
                            sum += new BigInteger(mt) << (et + 1300);
                        }
                        double want = Nearest(sum, -1300);
                        double got = Convolution.Convolve(terms, new[] { 1.0, 1.0, 1.0, 1.0, 1.0 })[4];
                        if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                            throw new CheckFailedException($"p {sign * p:R}, k {k}: {got:R} for {want:R}");
                    }
                }
            }
            // Sixteen inexact products that nearly cancel, so the errors' own sum rounds: o swept across the midpoint below p
            // and the one above, where that rounding can carry the double-double sum across.
            for (int trial = 0; trial < 40; trial++)
            {
                double p = trial % 2 == 0 ? 1.0 : Math.Pow(2, 200);
                var xs = new double[16];
                var ys = new double[16];
                for (int i = 0; i < 8; i++)
                {
                    xs[i] = (1 + rng.NextDouble()) * 12 * Math.Sqrt(p);
                    ys[i] = (1 + rng.NextDouble()) * 12 * Math.Sqrt(p);
                    xs[i + 8] = -xs[i] * (1 + rng.NextDouble() * 1e-3);
                    ys[i + 8] = xs[i] * ys[i] / -xs[i + 8];
                }
                int e0 = -1200;
                BigInteger r = BigInteger.Zero;
                for (int i = 0; i < 16; i++)
                {
                    var (mx, ex) = Decompose(xs[i]);
                    var (my, ey) = Decompose(ys[i]);
                    r += new BigInteger(mx) * my << (ex + ey - e0);
                }
                var (mp, ep) = Decompose(p);
                BigInteger pe = new BigInteger(mp) << (ep - e0);
                BigInteger target = trial % 4 < 2 ? pe - (pe >> 54) : pe + (pe >> 53);
                double o0 = Nearest(target - pe - r, e0);
                for (int step = -600; step <= 600; step += 3)
                {
                    double o = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(o0) + step);
                    var (mo, eo) = Decompose(o);
                    double want = Nearest(pe + (new BigInteger(mo) << (eo - e0)) + r, e0);
                    var a = new double[18];
                    var b = new double[18];
                    for (int i = 0; i < 16; i++) { a[i] = xs[i]; b[17 - i] = ys[i]; }
                    a[16] = p; b[1] = 1;
                    a[17] = o; b[0] = 1;
                    double got = Convolution.Convolve(a, b)[17];
                    if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                        throw new CheckFailedException($"trial {trial}, o {o:R}: {got:R} for {want:R}");
                }
            }
            double max = double.MaxValue, ulp = Math.Pow(2, 971);
            Check.Equal(max, Convolution.Convolve(new[] { max, ulp * 0.4999 }, new[] { 1.0, 1.0 })[1]);
            Check.True(double.IsPositiveInfinity(Convolution.Convolve(new[] { max, ulp * 0.5 }, new[] { 1.0, 1.0 })[1]), "MaxValue + half an ulp");
        }

        // ---------- Resample.Decimate: blocks of subnormal samples ----------

        // A mean taken 2^600 up and under 2^-422 there (subnormal once scaled back) was never kept: every block of samples
        // near 1e-310 went exact, and each step on them cost a microcode assist: 3 times as long as samples near 1 at a factor of 2.
        public void Decimate_SubnormalBlocks_AreFast()
        {
            var rng = new Random(3653);
            var plain = new double[2_000_000];
            var tiny = new double[plain.Length];
            for (int i = 0; i < plain.Length; i++) { plain[i] = rng.NextDouble() - 0.3; tiny[i] = plain[i] * 1e-310; }
            foreach (int factor in new[] { 2, 8 })
                CheckFast(() => Resample.Decimate(tiny, factor), () => Resample.Decimate(plain, factor), 2.5, 10, "factor " + factor);
        }

        // Against the exact mean rounded once, signed zeros included: blocks of subnormals and of samples either side of
        // 2^-1022, with their means near and on the grid's midpoints.
        public void Decimate_SubnormalMeans_MatchExact()
        {
            Check.Equal(0.0, 1 / Resample.Decimate(new[] { double.Epsilon, -double.Epsilon }, 2)[0] > 0 ? 0.0 : 1.0);
            Check.Equal(1.0, 1 / Resample.Decimate(new[] { -double.Epsilon, 0 }, 2)[0] < 0 ? 1.0 : 0.0);   // −ε/2: −0
            Check.Equal(2 * double.Epsilon, Resample.Decimate(new[] { 3 * double.Epsilon, 0 }, 2)[0]);   // 1.5ε: even
            var rng = new Random(3654);
            for (int trial = 0; trial < 20000; trial++)
            {
                int factor = 2 + rng.Next(trial % 4 == 0 ? 60 : 10);
                var block = new double[factor];
                long top = trial % 3 == 0 ? 64 : trial % 3 == 1 ? 1L << 40 : 1L << 54;   // in units of ε
                for (int j = 0; j < factor; j++)
                    block[j] = (rng.Next(3) == 0 ? -1 : 1) * (long)(rng.NextDouble() * top) * double.Epsilon;
                if (Array.TrueForAll(block, x => x == 0)) continue;
                BigInteger sum = BigInteger.Zero;
                foreach (double x in block) sum += (long)Math.Round(x / double.Epsilon);
                BigInteger q = BigInteger.DivRem(BigInteger.Abs(sum) << 80, factor, out BigInteger rem);
                q = (q << 1) | (rem.IsZero ? BigInteger.Zero : BigInteger.One);
                double want = Nearest(sum.Sign < 0 ? -q : q, -1074 - 81);
                double got = Resample.Decimate(block, factor)[0];
                if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                    throw new CheckFailedException($"trial {trial} (factor {factor}, first {block[0]:R}): {got:R} for {want:R}");
            }
        }

        // a + b rounded once, ties to even (C#'s own addition is that; kept apart to say what is meant).
        private static double Exact(double a, double b)
        {
            var (ma, ea) = Decompose(a);
            var (mb, eb) = Decompose(b);
            int e = Math.Min(ea, eb);
            BigInteger sum = (new BigInteger(ma) << (ea - e)) + (new BigInteger(mb) << (eb - e));
            return Nearest(sum, e);
        }

        // ---------- PhaseUnwrap.Wrap: remainders near ±π ----------

        // Only remainders under 3.1415926 were kept by the double paths: every odd multiple of π went exact, 10 to 30 times
        // as long as an angle 0.1 off it.
        public void Wrap_OddMultiplesOfPi_AreFast()
        {
            var odd = new double[100000];
            var off = new double[odd.Length];
            for (int i = 0; i < odd.Length; i++) { odd[i] = (2 * i + 1) * Math.PI; off[i] = odd[i] + 0.1; }
            double sink = 0;
            CheckFast(() => { foreach (double x in odd) sink += PhaseUnwrap.Wrap(x); }, () => { foreach (double x in off) sink += PhaseUnwrap.Wrap(x); }, 2.5, 3, "odd multiples of π (" + sink + ")");
        }

        // Against the exact remainder modulo 2π (π to 1,400 bits) rounded once, with −Math.PI taken as Math.PI: angles a few
        // ulps from odd multiples of π, below 2^40 and above it.
        public void Wrap_NearOddMultiplesOfPi_MatchExact()
        {
            var rng = new Random(3651);
            BigInteger twoPi = TwoPi(1400);
            int nearPi = 0;
            for (int trial = 0; trial < 40000; trial++)
            {
                double turns = trial % 2 == 0 ? rng.Next(0, 1 << 20) : Math.Floor(rng.NextDouble() * Math.Pow(2, rng.Next(20, 60)));
                double odd = (2 * turns + 1) * Math.PI;
                double angle = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(odd) + rng.Next(-4, 5));
                if (rng.Next(2) == 0) angle = -angle;
                if (!(Math.Abs(angle) > Math.PI)) continue;
                var (m, e) = Decompose(angle);
                BigInteger scaled = e + 1400 >= 0 ? new BigInteger(m) << (e + 1400) : new BigInteger(m) >> -(e + 1400);
                BigInteger r = BigInteger.Remainder(scaled, twoPi);
                if (r > twoPi / 2) r -= twoPi;
                else if (r < -(twoPi / 2)) r += twoPi;
                double want = Nearest(r, -1400);
                if (want <= -Math.PI || want > Math.PI) want = Math.PI;
                if (Math.Abs(want) > 3.1415926) nearPi++;
                double got = PhaseUnwrap.Wrap(angle);
                if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                    throw new CheckFailedException($"Wrap({angle:R}): {got:R} for {want:R}");
            }
            Check.True(nearPi > 5000, "only " + nearPi + " remainders near π");
            // Every double below 2^40 within 2.4e-16 of an odd multiple of π (a search of them all): the remainder rounds to
            // ±Math.PI, and comes out Math.PI. Those a hair above one (29π + 1.2e-18 the first) reduce to −Math.PI in doubles;
            // those a hair below go the long way round.
            foreach (double a in new[] { 91.106186954104, 3397346.5699258847, 1430784699.9669847, 64205521575.28536,
                642615.9188844458, 28922353.34055676, 11696476555.083485, 87598474685.45233 })
            {
                Check.Equal(Math.PI, PhaseUnwrap.Wrap(a));
                Check.Equal(Math.PI, PhaseUnwrap.Wrap(-a));
            }
        }

        // 2π·2^bits rounded, from π = 16·atan(1/5) − 4·atan(1/239) with 64 guard bits.
        private static BigInteger TwoPi(int bits)
        {
            BigInteger one = BigInteger.One << (bits + 64);
            BigInteger pi = 16 * Atan(5, one) - 4 * Atan(239, one);
            return (2 * pi + (BigInteger.One << 63)) >> 64;
        }

        private static BigInteger Atan(int x, BigInteger one)
        {
            BigInteger power = one / x, sum = power;
            for (int n = 1; !power.IsZero; n++)
            {
                power /= x * x;
                sum += (n % 2 == 0 ? 1 : -1) * (power / (2 * n + 1));
            }
            return sum;
        }

        // A finite x as an integer mantissa times a power of two.
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        // v·2^e rounded once to the nearest double, ties to even, subnormals and overflow included; 0 as +0.
        private static double Nearest(BigInteger v, int e)
        {
            if (v.IsZero) return 0;
            BigInteger m = BigInteger.Abs(v);
            int length = 0;
            for (BigInteger t = m; !t.IsZero; t >>= 1) length++;
            int ulp = Math.Max(length + e - 53, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rem = m - (q << shift), halfUnit = BigInteger.One << (shift - 1);
                if (rem > halfUnit || (rem == halfUnit && !q.IsEven)) q++;
            }
            double r = (double)q * Math.Pow(2, Math.Max(ulp, -1022)) * Math.Pow(2, Math.Min(0, ulp + 1022));
            return v.Sign < 0 ? -r : r;
        }
    }
}
