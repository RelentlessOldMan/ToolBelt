using System;
using System.Linq;
using System.Numerics;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 265 (charts, eighteenth pass): each test failed before its fix.
    public sealed class ChartsReview265Tests
    {
        // ---------- PlotFrame, log axes ----------

        // Log10 rounded both ends of a range a few ulps wide to one value, so the range read as flat: every value mapped to
        // the centre (1 and 1e-300 on [1e300, 1e300 + 1 ulp] too) and every pixel unmapped to the minimum. Over so narrow a
        // range the log map is the linear map to well under a millionth of a pixel.
        public void LogAxis_NarrowRange_MapsAsTheLinearAxis()
        {
            var rng = new Random(265);
            for (int trial = 0; trial < 3000; trial++)
            {
                double min = Math.Pow(10, -300 + rng.NextDouble() * 600);
                long bits = BitConverter.DoubleToInt64Bits(min);
                double max = BitConverter.Int64BitsToDouble(bits + rng.Next(1, 1000));
                var log = new PlotFrame(0, 0, 1000, 100, min, max, 1, 10, logX: true);
                var lin = new PlotFrame(0, 0, 1000, 100, min, max, 1, 10);
                long span = BitConverter.DoubleToInt64Bits(max) - bits;
                double v = BitConverter.Int64BitsToDouble(bits + (long)(rng.NextDouble() * (span + 1)));
                string what = $"{min:R} {max:R} {v:R}";
                Check.Close(lin.MapX(v), log.MapX(v), 1e-6, what);
                double back = log.UnmapX(log.MapX(v));
                Check.True(Math.Abs(back - v) <= 8 * Ulp(v), what + " back " + back.ToString("R"));
                Check.True(log.MapX(min / 10) < 0 && log.MapX(max * 10) > 1000, what + " outside");
            }
            var f = new PlotFrame(0, 0, 100, 100, 1e300, BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(1e300) + 1), 1, 10, logX: true);
            Check.True(f.MapX(1) < 0 && f.MapX(1e-300) < f.MapX(1) && !double.IsInfinity(f.MapX(1e-300)), "far below");
            Check.Equal(f.XMax, f.UnmapX(100));
        }

        // The ratio form keeps wide ranges where they were.
        public void LogAxis_WideRange_AgreesWithLog10()
        {
            var rng = new Random(2651);
            for (int trial = 0; trial < 3000; trial++)
            {
                double min = Math.Pow(10, -300 + rng.NextDouble() * 590), max = min * Math.Pow(10, 1 + rng.NextDouble() * 9);
                double v = min * Math.Pow(10, (rng.NextDouble() * 1.4 - 0.2) * Math.Log10(max / min));
                var f = new PlotFrame(10, 0, 1000, 100, min, max, 1, 10, logX: true);
                double expected = 10 + 1000 * (Math.Log10(v) - Math.Log10(min)) / (Math.Log10(max) - Math.Log10(min));
                Check.Close(expected, f.MapX(v), 1e-8, $"{min:R} {max:R} {v:R}");
                Check.True(Math.Abs(f.UnmapX(f.MapX(v)) - v) <= 1e-12 * v, $"back {min:R} {max:R} {v:R}");
            }
            Check.Close(510, new PlotFrame(10, 0, 1000, 100, 1, 100, 1, 10, logX: true).MapX(10), 1e-12);
            // Where min · e^(t·ln(max/min)) overflows partway: [1e-300, 1e300] unmapped at its right edge.
            var whole = new PlotFrame(0, 0, 1000, 100, 1e-300, 1e300, 1, 10, logX: true);
            Check.Close(1, whole.UnmapX(1000) / 1e300, 1e-12);
            Check.Close(1, whole.UnmapX(750) / 1e150, 1e-12);
        }

        private static double Ulp(double v)
            => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + 1) - v;

        // ---------- Colormap.MapFraction ----------

        // Through s + fraction·span the fraction took the positions' resolution: stops at 1e16 and 1e16 + 16 gave 9 colours
        // for 1001 fractions. Stops at offset + 16k map exactly as the same colours at k/n.
        public void MapFraction_StopsFarFromZero_MapAsTheirFractions()
        {
            var rng = new Random(2652);
            for (int trial = 0; trial < 500; trial++)
            {
                int n = rng.Next(1, 6);
                double offset = Math.Pow(2, 40 + rng.Next(13)) * (rng.Next(2) == 0 ? 1 : -1);
                var colours = Enumerable.Range(0, n + 1).Select(_ => new Rgba((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256))).ToArray();
                var far = new Colormap(Enumerable.Range(0, n + 1).Select(k => (offset + 16.0 * k, colours[k])).ToArray());
                var unit = new Colormap(Enumerable.Range(0, n + 1).Select(k => ((double)k / n, colours[k])).ToArray());
                for (int q = 0; q < 50; q++)
                {
                    double fr = rng.NextDouble();
                    Check.Equal(unit.Map(fr), far.MapFraction(fr), $"{offset:R} {n} {fr:R}");
                }
            }
            var grey = new Colormap((1e16, Rgba.Black), (1e16 + 16, Rgba.White));
            // 0x4C: the double 0.3 is just under 3/10, so 255 · 0.3 is just under 76.5 exactly (0x4D until round 272 came
            // from the product rounding up to 76.5 before the half-up rounding).
            Check.Equal(new Rgba(0x4C, 0x4C, 0x4C), grey.MapFraction(0.3));
        }

        // Every stop at one position: the first stop's colour short of 1, as Map gives at that position.
        public void MapFraction_StopsAtOnePosition_KeepTheFirstColour()
        {
            var red = new Rgba(255, 0, 0);
            var map = new Colormap((5e15, Rgba.Black), (5e15, red), (5e15, Rgba.White));
            Check.Equal(Rgba.Black, map.MapFraction(0.5));
            Check.Equal(Rgba.White, map.MapFraction(1));
        }

        // On a ±MaxValue span, 0.75 is the exact midpoint of the second segment, but the position rounded a hair low and
        // the halved channels (127.5) rounded down.
        public void MapFraction_OverflowingSpan_HitsTheMidpoint()
        {
            var red = new Rgba(255, 0, 0);
            var map = new Colormap((-double.MaxValue, Rgba.Black), (0, red), (double.MaxValue, Rgba.White));
            Check.Equal(new Rgba(255, 128, 128), map.MapFraction(0.75));
            Check.Equal(new Colormap((-1, Rgba.Black), (0, red), (1, Rgba.White)).MapFraction(0.75), map.MapFraction(0.75));
        }

        // ---------- HexBin.Compute ----------

        // px / dx and the squared distances round, so a point within rounding of a hexagon edge could go to the farther
        // centre (2.8e-14 px farther). Graded against an exact nearest-centre search (ties to the lower row, then column).
        public void Compute_PointsNearAnEdge_GoToTheExactlyNearestCentre()
        {
            var frame = new PlotFrame(0, 0, 300, 200, 0, 300, 0, 200);
            var one = HexBin.Compute(new[] { (184.4754263005613, 75.74190679424996) }, frame, 11.834104114833337).Single();
            Check.Equal(194.72406109503692, one.CenterX);
            var rng = new Random(2653);
            // Neighbours: (1, 0) and (-1, 0) in the row; (0, ±1) and (1, ±1) in the next row, shifted per row parity.
            var steps = new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1) };
            for (int trial = 0; trial < 3000; trial++)
            {
                double r = 3 + rng.NextDouble() * 20, dx = r * Math.Sqrt(3), dy = r * 1.5;
                int i = rng.Next(1, (int)(300 / dx) - 1), j = rng.Next(1, (int)(200 / dy) - 1);
                var (si, sj) = steps[rng.Next(steps.Length)];
                int i2 = i + si + ((sj != 0 && (j & 1) == 0) ? -1 : 0) * Math.Abs(sj), j2 = j + sj;
                var (ax, ay) = HexBin.Center(i, j, dx, dy);
                var (bx, by) = HexBin.Center(i2, j2, dx, dy);
                double along = (rng.NextDouble() - 0.5) * 0.8 * r, nudge = (rng.Next(41) - 20) * 1e-14;
                double ex = -(by - ay), ey = bx - ax, len = Math.Sqrt(ex * ex + ey * ey);
                double px = (ax + bx) / 2 + along * ex / len + nudge * (bx - ax), py = (ay + by) / 2 + along * ey / len + nudge * (by - ay);
                double x = px, y = 200 - py;
                double mx = frame.MapX(x), my = frame.MapY(y);
                var cell = HexBin.Compute(new[] { (x, y) }, frame, r).Single();
                var (ci, cj) = ExactNearest(mx, my, dx, dy);
                var (cx, cy) = HexBin.Center(ci, cj, dx, dy);
                Check.True(cell.CenterX == cx && cell.CenterY == cy, $"{r:R} {x:R} {y:R}: got {cell.CenterX:R},{cell.CenterY:R} want {cx:R},{cy:R}");
            }
        }

        private static (int, int) ExactNearest(double px, double py, double dx, double dy)
        {
            int j0 = (int)Math.Floor(py / dy), i0 = (int)Math.Floor(px / dx);
            (int, int) best = (0, 0);
            BigInteger bestD = -1;
            for (int j = j0 - 2; j <= j0 + 2; j++)
                for (int i = i0 - 3; i <= i0 + 3; i++)
                {
                    var (cx, cy) = HexBin.Center(i, j, dx, dy);
                    BigInteger a = Exact(px) - Exact(cx), b = Exact(py) - Exact(cy), d = a * a + b * b;
                    if (bestD < 0 || d < bestD) { bestD = d; best = (i, j); }
                }
            return best;
        }

        // v · 2^1074 as an integer.
        private static BigInteger Exact(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int e = (int)((bits >> 52) & 0x7FF);
            long m = bits & ((1L << 52) - 1);
            BigInteger x = e == 0 ? m : (BigInteger)(m | (1L << 52)) << (e - 1);
            return bits < 0 ? -x : x;
        }

        // ---------- TimingSignal.Clock ----------

        // At start 1000 the period resolves, but a phase of duty 1 − 2^-53 (or 2^-60) rounds away, and the error blamed
        // the period, which is fine there. A period no phase can resolve still names the period.
        public void Clock_DutyThatLosesAPhase_IsNamed()
        {
            foreach (double duty in new[] { 1 - Math.Pow(2, -53), Math.Pow(2, -60) })
            {
                var e = Check.Throws<ArgumentException>(() => TimingSignal.Clock("clk", 1, 1000, 1010, duty));
                Check.Equal("duty", e.ParamName, duty.ToString("R"));
            }
            var p = Check.Throws<ArgumentException>(() => TimingSignal.Clock("clk", 1e-14, 1000, 1000 + 1e-12));
            Check.Equal("period", p.ParamName);
        }
    }
}
