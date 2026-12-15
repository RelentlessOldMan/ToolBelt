// ToolBelt drop-in — also copy Visualization/ImageBuffer.cs (for Rgba).
using System;
using System.Numerics;

namespace ToolBelt.Visualization
{
    /// <summary>
    /// Maps a value to a color by linearly interpolating between color stops (the presets' stops span [0, 1]; the
    /// renderers map their data range onto the whole stop range with <see cref="MapFraction"/>). Ships with
    /// a few presets, including a perceptually-uniform Viridis <i>approximation</i> (anchor points, not the
    /// full 256-entry table). Construct your own from custom stops.
    /// </summary>
    public sealed class Colormap
    {
        private readonly (double Position, Rgba Color)[] _stops;

        public Colormap(params (double Position, Rgba Color)[] stops)
        {
            if (stops is null) throw new ArgumentNullException(nameof(stops));
            if (stops.Length < 2) throw new ArgumentException("A colormap needs at least two stops.", nameof(stops));
            foreach (var st in stops)
                if (double.IsNaN(st.Position) || double.IsInfinity(st.Position)) // a NaN stop sorted anywhere
                    throw new ArgumentException("Stop positions must be finite.", nameof(stops));
            // A stable sort: two stops at one position (a hard edge) must keep their order, and Array.Sort is unstable.
            var order = new int[stops.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) => { int c = stops[a].Position.CompareTo(stops[b].Position); return c != 0 ? c : a.CompareTo(b); });
            _stops = new (double, Rgba)[stops.Length];
            for (int i = 0; i < order.Length; i++) _stops[i] = stops[order[i]];
        }

        /// <summary>The first stop's position (0 for the presets).</summary>
        public double StartPosition => _stops[0].Position;

        /// <summary>The last stop's position (1 for the presets).</summary>
        public double EndPosition => _stops[_stops.Length - 1].Position;

        /// <summary>
        /// Maps a fraction of the stop range to a color: 0 is the first stop and 1 the last, whatever their positions
        /// (clamped; NaN takes the first). For the presets, whose stops span [0, 1], it is the same as <see cref="Map"/>.
        /// Each channel is the exact interpolation at <paramref name="fraction"/>, rounded half away from zero.
        /// </summary>
        public Rgba MapFraction(double fraction) => MapExact(fraction, new Ratio(fraction, 0, 1));

        /// <summary>
        /// Maps <paramref name="value"/> to the color at its fraction (value − min) / (max − min) of the stop range, as
        /// <see cref="MapFraction"/> does, but with each channel rounded on the exact fraction: as a double, 1/510 is a
        /// hair off, so 1 on a 0 … 510 grayscale gave 0 where the exact 127.5/255 of 255 rounds to 1. Clamped; NaN takes the
        /// first stop and ±∞ the end colors. <paramref name="min"/> and <paramref name="max"/> must be finite, with min
        /// below max.
        /// </summary>
        public Rgba MapBetween(double value, double min, double max)
        {
            if (double.IsNaN(min) || double.IsInfinity(min)) throw new ArgumentOutOfRangeException(nameof(min), min, "Min must be finite.");
            if (double.IsNaN(max) || double.IsInfinity(max)) throw new ArgumentOutOfRangeException(nameof(max), max, "Max must be finite.");
            if (!(max > min)) throw new ArgumentException("Max must be above min.", nameof(max));
            if (double.IsNaN(value) || value <= min) return _stops[0].Color;
            if (value >= max) return _stops[_stops.Length - 1].Color;
            double span = max - min; // halved past the double range (±1e308)
            double fraction = double.IsInfinity(span) ? (value / 2 - min / 2) / (max / 2 - min / 2) : (value - min) / span;
            return MapExact(fraction, new Ratio(value, min, max));
        }

        // The segment is found on the double fraction, and on the exact one where the double is within its error of a stop;
        // the channels are rounded on the exact one.
        private Rgba MapExact(double fraction, Ratio exact)
        {
            double s = StartPosition, e = EndPosition;
            // A NaN of either sign is the first stop: a positive one read as an underflowed fraction and took the color past
            // a hard edge at 0.
            if (double.IsNaN(fraction)) return _stops[0].Color;
            // The stops' own colors: with every stop at one position, Map(e) gave the first stop's color for 1. Only an exact
            // fraction of 1 is the last: MapBetween(1 − 2^-53, −3, 1) rounds its fraction up to 1 and took it.
            if (s == e) return !(fraction > 0) ? _stops[0].Color : fraction >= 1 && exact.AtMax ? _stops[_stops.Length - 1].Color : Map(s);
            // A fraction that underflowed to 0 or rounded up to 1 is still inside: past a hard edge at either end it takes
            // the inner color.
            if (!(fraction > 0)) { if (exact.Compare(s, s, e) <= 0) return _stops[0].Color; fraction = double.Epsilon; }
            if (fraction >= 1) { if (exact.Compare(e, s, e) >= 0) return _stops[_stops.Length - 1].Color; fraction = 1 - 1.0 / (1L << 53); }
            // In fraction space, the stops moved to [0, 1]: through s + fraction·span the fraction took the positions'
            // resolution, so stops at 1e16 and 1e16 + 16 gave 9 colours for 1001 fractions, and on a ±MaxValue span a
            // midpoint came out a hair low and rounded the wrong way.
            double span = e - s, prev = 0;
            for (int i = 1; i < _stops.Length; i++)
            {
                double p = _stops[i].Position;
                double f = i == _stops.Length - 1 ? 1
                    : double.IsInfinity(span) ? (p / 2 - s / 2) / (e / 2 - s / 2) : (p - s) / span;
                // fraction, f and prev are each a few ulps of 1 off, and g magnifies that by 1 / (f − prev): in a 1e-7 wide
                // segment a channel 3e-9 above a half came out 2.5e-7 below it and rounded down.
                // Within its error of the stop, the side is the exact fraction's: 27.750000000000004 on -30 … 54 is a hair past
                // a hard edge at 0.6875, but the double fraction is 0.6875 and took the color before it.
                if (Math.Abs(fraction - f) <= 1e-14 && i < _stops.Length - 1 ? exact.Compare(p, s, e) <= 0 : fraction <= f)
                    return Lerp(_stops[i - 1], _stops[i], (fraction - prev) / (f - prev), 1e-14 / (f - prev), exact, s, e);
                prev = f;
            }
            return _stops[_stops.Length - 1].Color;
        }

        /// <summary>Maps <paramref name="t"/> (clamped to the stop range) to a color.</summary>
        public Rgba Map(double t)
        {
            if (double.IsNaN(t)) t = _stops[0].Position;
            double s = StartPosition, e = EndPosition;
            if (t <= s) return _stops[0].Color;
            if (t >= e) return _stops[_stops.Length - 1].Color;

            for (int i = 1; i < _stops.Length; i++)
            {
                if (t <= _stops[i].Position)
                {
                    var a = _stops[i - 1];
                    var b = _stops[i];
                    double span = b.Position - a.Position;
                    double f = double.IsInfinity(span) // stops ±1e308 apart: ∞/∞ was NaN, a transparent black
                        ? (t / 2 - a.Position / 2) / (b.Position / 2 - a.Position / 2)
                        : (t - a.Position) / span;
                    return Lerp(a, b, f, 1e-14, new Ratio(t, s, e), s, e); // t and the stops are exact: f is a few ulps off
                }
            }
            return _stops[_stops.Length - 1].Color;
        }

        private static Rgba Lerp((double Position, Rgba Color) a, (double Position, Rgba Color) b, double g, double gError, Ratio exact, double s, double e)
        {
            Rgba ca = a.Color, cb = b.Color;
            double p0 = a.Position, p1 = b.Position;
            return new Rgba(exact.Channel(ca.R, cb.R, g, gError, s, e, p0, p1), exact.Channel(ca.G, cb.G, g, gError, s, e, p0, p1),
                exact.Channel(ca.B, cb.B, g, gError, s, e, p0, p1), exact.Channel(ca.A, cb.A, g, gError, s, e, p0, p1));
        }

        // The exact fraction (v − mn) / (mx − mn) of the stop range s … e that a color is for: MapFraction's is the
        // fraction itself, Map's (t − s) / (e − s), MapBetween's the data's. Channels round half away from zero, as the
        // chart layers round. A channel the doubles put within 1e-9 of a half, plus (b − a) times g's error bound, is settled on
        // the sign of the exact a + (b − a)·g − half, where g, the fraction's place in the segment p0 … p1, is
        // ((v − mn)(e − s)/(mx − mn) − (p0 − s))/(p1 − p0); cleared of its positive denominators,
        // (a − half)(p1 − p0)(mx − mn) + (b − a)((v − mn)(e − s) − (p0 − s)(mx − mn)). Before, only a sum that landed on a
        // half was settled, and on g as a double: 0.000815… in Hot's first segment (3/8 wide) gave red 1 where the exact
        // 0.4999… gives 0.
        private readonly struct Ratio
        {
            private readonly double _v, _mn, _mx;
            public Ratio(double v, double mn, double mx) { _v = v; _mn = mn; _mx = mx; }

            // The exact fraction is 1 (or past it).
            public bool AtMax => _v >= _mx;

            // The sign of the exact fraction's position s + (v − mn)(e − s)/(mx − mn) less p.
            public int Compare(double p, double s, double e)
            {
                Dy diff = Dy.Of(_v).Sub(Dy.Of(_mn)).Mul(Dy.Of(e).Sub(Dy.Of(s))).Sub(Dy.Of(p).Sub(Dy.Of(s)).Mul(Dy.Of(_mx).Sub(Dy.Of(_mn))));
                return diff.M.Sign;
            }

            public byte Channel(byte a, byte b, double g, double gError, double s, double e, double p0, double p1)
            {
                double t = a + (b - a) * g, half = Math.Floor(t) + 0.5;
                int v;
                // Where g's error spans a quarter level or more (a segment a few ulps wide), t is no guide to the nearest
                // half: the channel is the exact a + (b − a)·g, rounded. A 29-ulp segment gave 0x61 for 0x64. Stops that
                // share a double fraction make g 0/0 and the bound 0·∞, a NaN that skipped both exact paths: alpha 255 at
                // both stops of 0.3 and 0.1 + 0.2 came out 0.
                if (!(Math.Abs(b - a) * gError < 0.25) && p1 > p0)
                {
                    Dy d = Dy.Of(_mx).Sub(Dy.Of(_mn));
                    Dy den = Dy.Of(p1).Sub(Dy.Of(p0)).Mul(d);
                    Dy num = Dy.Of(a).Mul(den)
                        .Add(Dy.Of(b - a).Mul(Dy.Of(_v).Sub(Dy.Of(_mn)).Mul(Dy.Of(e).Sub(Dy.Of(s))).Sub(Dy.Of(p0).Sub(Dy.Of(s)).Mul(d))));
                    BigInteger nm = num.M, dm = den.M;
                    if (num.E >= den.E) nm <<= num.E - den.E; else dm <<= den.E - num.E;
                    // dm > 0; a half rounds up, away from zero, as the channel is not negative there.
                    v = nm.Sign <= 0 ? 0 : (int)BigInteger.Min(BigInteger.Divide(2 * nm + dm, 2 * dm), 255);
                }
                else if (Math.Abs(t - half) <= 1e-9 + Math.Abs(b - a) * gError && p1 > p0)
                {
                    Dy d = Dy.Of(_mx).Sub(Dy.Of(_mn));
                    Dy diff = Dy.Of(a).Sub(Dy.Of(half)).Mul(Dy.Of(p1).Sub(Dy.Of(p0))).Mul(d)
                        .Add(Dy.Of(b - a).Mul(Dy.Of(_v).Sub(Dy.Of(_mn)).Mul(Dy.Of(e).Sub(Dy.Of(s))).Sub(Dy.Of(p0).Sub(Dy.Of(s)).Mul(d))));
                    int sign = diff.M.Sign == 0 ? (half > 0 ? 1 : -1) : diff.M.Sign; // an exact half goes away from zero
                    v = (int)(sign > 0 ? half + 0.5 : half - 0.5);
                }
                else v = (int)Math.Round(t, MidpointRounding.AwayFromZero);
                return (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
            }
        }

        // A double as the exact M·2^E, with exact sums and products.
        private readonly struct Dy
        {
            public readonly BigInteger M;
            public readonly int E;
            private Dy(BigInteger m, int e) { M = m; E = e; }

            public static Dy Of(double x)
            {
                long bits = BitConverter.DoubleToInt64Bits(x);
                int biased = (int)((bits >> 52) & 0x7FF);
                var m = new BigInteger((bits & 0xFFFFFFFFFFFFFL) | (biased == 0 ? 0 : 1L << 52));
                return new Dy(bits < 0 ? -m : m, Math.Max(1, biased) - 1075);
            }

            public Dy Mul(Dy o) => new Dy(M * o.M, E + o.E);
            public Dy Sub(Dy o) => Add(new Dy(-o.M, o.E));
            public Dy Add(Dy o) => E >= o.E ? new Dy((M << (E - o.E)) + o.M, o.E) : new Dy(M + (o.M << (o.E - E)), E);
        }

        public static readonly Colormap Grayscale = new Colormap(
            (0.0, Rgba.Black), (1.0, Rgba.White));

        /// <summary>Black → red → yellow → white.</summary>
        public static readonly Colormap Hot = new Colormap(
            (0.0, Rgba.Black), (0.375, new Rgba(230, 0, 0)), (0.75, new Rgba(255, 230, 0)), (1.0, Rgba.White));

        /// <summary>Cyan → magenta.</summary>
        public static readonly Colormap Cool = new Colormap(
            (0.0, new Rgba(0, 255, 255)), (1.0, new Rgba(255, 0, 255)));

        /// <summary>A perceptually-uniform Viridis approximation (anchor sampling).</summary>
        public static readonly Colormap Viridis = new Colormap(
            (0.00, new Rgba(68, 1, 84)),
            (0.25, new Rgba(59, 82, 139)),
            (0.50, new Rgba(33, 145, 140)),
            (0.75, new Rgba(94, 201, 98)),
            (1.00, new Rgba(253, 231, 37)));
    }
}
