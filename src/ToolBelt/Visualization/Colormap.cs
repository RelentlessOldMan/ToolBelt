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
        /// </summary>
        public Rgba MapFraction(double fraction)
        {
            double s = StartPosition, e = EndPosition;
            // The stops' own colors: with every stop at one position, Map(e) gave the first stop's color for 1.
            if (!(fraction > 0)) return _stops[0].Color;
            if (fraction >= 1) return _stops[_stops.Length - 1].Color;
            if (s == e) return Map(s);
            // In fraction space, the stops moved to [0, 1]: through s + fraction·span the fraction took the positions'
            // resolution, so stops at 1e16 and 1e16 + 16 gave 9 colours for 1001 fractions, and on a ±MaxValue span a
            // midpoint came out a hair low and rounded the wrong way.
            double span = e - s, prev = 0;
            for (int i = 1; i < _stops.Length; i++)
            {
                double p = _stops[i].Position;
                double f = i == _stops.Length - 1 ? 1
                    : double.IsInfinity(span) ? (p / 2 - s / 2) / (e / 2 - s / 2) : (p - s) / span;
                if (fraction <= f) return Lerp(_stops[i - 1].Color, _stops[i].Color, (fraction - prev) / (f - prev));
                prev = f;
            }
            return _stops[_stops.Length - 1].Color;
        }

        /// <summary>Maps <paramref name="t"/> (clamped to the stop range) to a color.</summary>
        public Rgba Map(double t)
        {
            if (double.IsNaN(t)) t = _stops[0].Position;
            if (t <= _stops[0].Position) return _stops[0].Color;
            if (t >= _stops[_stops.Length - 1].Position) return _stops[_stops.Length - 1].Color;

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
                    return Lerp(a.Color, b.Color, f);
                }
            }
            return _stops[_stops.Length - 1].Color;
        }

        private static Rgba Lerp(Rgba a, Rgba b, double f)
            => new Rgba(Channel(a.R, b.R, f), Channel(a.G, b.G, f), Channel(a.B, b.B, f), Channel(a.A, b.A, f));

        private static byte Channel(byte a, byte b, double f)
        {
            // Halves up, as the chart layers round: to even, the midpoint of 0..1 gave 0 and of 1..2 gave 2.
            double t = a + (b - a) * f;
            int v = (int)Math.Round(t, MidpointRounding.AwayFromZero);
            // The product and sum round before Math.Round does: 0 + 255·0.00196078431372549 came to exactly 0.5 and gave
            // 1, though the exact value is under a half. Rounding is monotone and half − a is exact, so the sum can land on
            // a half but never cross one: only then is the side settled exactly, on f's binary expansion.
            double half = Math.Floor(t) + 0.5;
            if (t == half)
            {
                long bits = BitConverter.DoubleToInt64Bits(f);
                int biased = (int)((bits >> 52) & 0x7FF), e = Math.Max(1, biased) - 1075;
                var m = new BigInteger((bits & 0xFFFFFFFFFFFFFL) | (biased == 0 ? 0 : 1L << 52));
                if (bits < 0) m = -m;
                // 2·(a + (b − a)·m·2^e) − 2·half, scaled by 2^−e (e < 0 for any |f| below 2^52).
                BigInteger diff = e < 0
                    ? (new BigInteger(2 * a) - new BigInteger(2 * half) << -e) + 2 * (b - a) * m
                    : new BigInteger(2 * a) - new BigInteger(2 * half) + (2 * (b - a) * m << e);
                int s = diff.Sign == 0 ? (half > 0 ? 1 : -1) : diff.Sign; // an exact half goes away from zero
                v = (int)(s > 0 ? half + 0.5 : half - 0.5);
            }
            return (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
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
