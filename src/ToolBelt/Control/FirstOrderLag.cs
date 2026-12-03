// ToolBelt drop-in — fully self-contained (BCL only).
using System;

namespace ToolBelt.Control
{
    /// <summary>
    /// A first-order low-pass defined by a time constant τ rather than a per-sample factor, so it behaves the same at any
    /// (even irregular) update rate: each <see cref="Update"/> moves the output a fraction 1 − e^(−dt/τ) of the way to the
    /// input, the exact response of an RC filter to an input held over the step. The output reaches 63.2% of a step
    /// after τ seconds; the −3 dB frequency is 1/(2πτ). The first sample initialises the output. Not thread-safe.
    /// </summary>
    public sealed class FirstOrderLag
    {
        public FirstOrderLag(double timeConstant)
        {
            if (!(timeConstant >= 0) || double.IsInfinity(timeConstant)) throw new ArgumentOutOfRangeException(nameof(timeConstant), timeConstant, "Time constant must be non-negative and finite (0 = pass-through).");
            TimeConstant = timeConstant;
        }

        /// <summary>A lag with its −3 dB point at <paramref name="cutoffHz"/>.</summary>
        public static FirstOrderLag FromCutoff(double cutoffHz)
        {
            if (!(cutoffHz > 0) || double.IsInfinity(cutoffHz)) throw new ArgumentOutOfRangeException(nameof(cutoffHz), cutoffHz, "Cutoff must be positive and finite.");
            double tau = 1 / (2 * Math.PI) / cutoffHz;      // 2π·cutoff overflowed past 2.9e307, giving a pass-through
            if (double.IsInfinity(tau)) throw new ArgumentOutOfRangeException(nameof(cutoffHz), cutoffHz, "Cutoff is too small to represent.");
            return new FirstOrderLag(tau);
        }

        public double TimeConstant { get; }

        public double Value { get; private set; }

        public bool HasValue { get; private set; }

        /// <summary>Advances by <paramref name="dt"/> seconds toward <paramref name="input"/> and returns the output.</summary>
        public double Update(double input, double dt)
        {
            if (double.IsNaN(input) || double.IsInfinity(input)) throw new ArgumentOutOfRangeException(nameof(input), input, "Input must be finite.");
            if (!(dt >= 0) || double.IsInfinity(dt)) throw new ArgumentOutOfRangeException(nameof(dt), dt, "Time step must be non-negative and finite.");
            if (!HasValue)
            {
                Value = input;
                HasValue = true;
                return Value;
            }
            double alpha = TimeConstant == 0 ? 1 : -Expm1(-dt / TimeConstant);   // 1 − e^(−dt/τ), accurate for tiny dt
            // e^(−dt/τ) itself, not 1 − alpha, which cancelled for a long step: decaying toward 0 over 40τ gave exactly 0,
            // not e^-40 = 4.2e-18 (and 30τ was off by 1.7e-4).
            double keep = TimeConstant == 0 ? 0 : Math.Exp(-dt / TimeConstant);
            // input − Value overflowed for far-apart finite values (∞, or NaN with dt = 0); interpolating can't.
            // Where e^(−dt/τ) underflows the kept part need not (1e300 after 800τ is 3.7e-48, not 0): it is applied in
            // thirds, each e^(−x/3) normal while the result can be.
            double kept = keep * Value;
            if (Math.Abs(keep) < 2.2250738585072014e-308 && Value != 0)
            {
                double third = Math.Exp(-dt / TimeConstant / 3);
                kept = Value * third * third * third;
            }
            // Where dt/τ is below the normal range, 1 − e^(−dt/τ) is dt/τ to far better than an ulp, but as a double it kept
            // a few bits or none: τ 5.9e244 and dt 1.5e-182 left the output at -4.4e-180, not 2.4e-176. The input's share
            // is then input·dt/τ, formed with the exponents apart.
            double moved = alpha * input;
            double ratio = dt / TimeConstant;
            if (TimeConstant != 0 && dt != 0 && input != 0 && ratio < 2.2250738585072014e-308) moved = MulDiv(input, dt, TimeConstant);
            double next = kept + moved;
            Value = Math.Max(Math.Min(Value, input), Math.Min(Math.Max(Value, input), next));
            return Value;
        }

        public void Reset(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Value must be finite.");
            Value = value;
            HasValue = true;
        }

        public void Reset()
        {
            Value = 0;
            HasValue = false;
        }

        // a·b/c for finite nonzero a, b and c with b/c below the normal range, so |a·b/c| < 4: one rounding of the
        // significands and one of the result.
        private static double MulDiv(double a, double b, double c)
        {
            Split(a, out double ma, out int ea); Split(b, out double mb, out int eb); Split(c, out double mc, out int ec);
            double m = ma * mb / mc;                                    // 0.25 < |m| < 2: never over- or underflows
            int e = ea + eb - ec;
            if (e < -1200) return m > 0 ? 0.0 : -0.0;                  // below 2^-1075 (the bound itself is loose)
            if (e < -1000) { m *= Pow2(-600); e += 600; }              // exact; the last step rounds once
            return m * Pow2(e);
        }

        // x = m·2^e with 0.5 ≤ |m| < 1, for a finite nonzero x.
        private static void Split(double x, out double m, out int e)
        {
            int shift = 0;
            if (Math.Abs(x) < 2.2250738585072014e-308) { x *= Pow2(600); shift = -600; }
            long bits = BitConverter.DoubleToInt64Bits(x);
            m = BitConverter.Int64BitsToDouble((bits & ~(0x7FFL << 52)) | (1022L << 52));
            e = (int)((bits >> 52) & 0x7FF) - 1022 + shift;
        }

        // 2^k for -1022 ≤ k ≤ 1023.
        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);

        // e^x − 1 without cancellation (Math has no expm1, on either target). Kahan's form is good to a few ulps at every
        // x; a series below 1e-5 and Exp(x) − 1 above lost about 2500 ulps just past the switch.
        private static double Expm1(double x)
        {
            double u = Math.Exp(x);
            if (u == 1) return x;
            double um1 = u - 1;
            if (um1 == -1) return -1;
            return um1 * x / Math.Log(u);
        }
    }
}
