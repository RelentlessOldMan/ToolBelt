// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Runtime.CompilerServices;

namespace ToolBelt.Signal
{
    /// <summary>
    /// A peak-following envelope detector with separate attack and release time constants — the cheap, streaming
    /// alternative to the Hilbert envelope (which needs the whole record): it rises quickly toward a growing |x| and decays
    /// slowly when the signal falls, like an audio level meter or a compressor's detector. Each time constant is the time
    /// to cover 1 − 1/e (63%) of a step. Works sample by sample (<see cref="Next"/>) or over an array (<see cref="Process"/>).
    /// Not thread-safe.
    /// </summary>
    public sealed class EnvelopeFollower
    {
        // The weights of the new level (1 − a for the pole a), kept rather than a: once τ·fs passed about 2^53, a rounded to 1
        // and the envelope froze (τ·fs = 1e17 left it at 0 after a million samples).
        private readonly double _attack, _release;
        // Per weight, where Next is worked 2^600 up and the scaled step under which the product rounds to 0 (see Near); the
        // larger of the two weights' near and product for Next's tests.
        private readonly double _attackNear, _attackProduct, _attackZero, _releaseNear, _releaseProduct, _releaseZero;
        private readonly double _near, _product;

        /// <param name="sampleRate">Samples per second.</param>
        /// <param name="attackSeconds">Rise time constant (0 = follow rises instantly).</param>
        /// <param name="releaseSeconds">Decay time constant (0 = follow falls instantly).</param>
        public EnvelopeFollower(double sampleRate, double attackSeconds, double releaseSeconds)
        {
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
            if (!(attackSeconds >= 0) || double.IsInfinity(attackSeconds)) throw new ArgumentOutOfRangeException(nameof(attackSeconds), attackSeconds, "Must be non-negative and finite.");
            if (!(releaseSeconds >= 0) || double.IsInfinity(releaseSeconds)) throw new ArgumentOutOfRangeException(nameof(releaseSeconds), releaseSeconds, "Must be non-negative and finite.");
            _attack = Coefficient(attackSeconds, sampleRate);
            _release = Coefficient(releaseSeconds, sampleRate);
            Near(_attack, out _attackNear, out _attackProduct, out _attackZero);
            Near(_release, out _releaseNear, out _releaseProduct, out _releaseZero);
            _near = Math.Max(_attackNear, _releaseNear);
            _product = Math.Max(_attackProduct, _releaseProduct);
        }

        /// <summary>The current envelope value.</summary>
        public double Value { get; private set; }

        /// <summary>Feeds one sample and returns the updated envelope. The sample must be finite: one NaN or ∞ would stay in the state for good.</summary>
        public double Next(double sample)
        {
            if (double.IsNaN(sample) || double.IsInfinity(sample)) throw new ArgumentOutOfRangeException(nameof(sample), sample, "Samples must be finite.");
            double level = Math.Abs(sample);
            double size = Math.Abs(Value);
            // where an operand, the difference or the product can be subnormal (R380-1: with the level or the envelope over
            // 2^-900 a subnormal product was still 8.7 to 9.1 times as long); two predictable tests are all an ordinary record
            // or silence pays (choosing between the weights' bounds, or taking the smaller of the two, made a record of random
            // rises and falls 1.2 times as long)
            if ((level < _near && level != 0) || (size < _near && size != 0))
            {
                // With one of them at least 2^-968 the difference is 0 or normal (over the smaller's ulp, or half the
                // larger), and so is the new envelope (at least (1 − g)·|Value| falling, with 1 − g at least 2^-53, or the
                // envelope plus the product rising), so the difference is formed to test it: worked 2^600 up only where the
                // product can be subnormal (a difference under product), as subnormal levels under an envelope near 1,
                // every operation normal, were 1.9 to 2.7 times as long 2^600 up (R381-3). Under 2^-968 the difference can
                // itself be subnormal: formed first, a held level near 1e-300 was 5 times as long.
                double difference;
                if ((level < 4.008336720017946E-292 && size < 4.008336720017946E-292)                // 2^-968
                    || ((difference = Math.Abs(level - Value)) < _product && difference != 0))
                {
                    double scaled = TinyNext(level, size);
                    if (!double.IsNaN(scaled)) return scaled;
                }
            }
            _scaled = false;
            double g = level > Value ? _attack : _release;
            if (g == 1) Value = level;
            else
            {
                double step = level - Value;                             // can overflow only after Reset to a huge negative
                // The convex form can't overflow either (Value + (g·level − g·Value) did once g > 0.5: ∞ after Reset(−Max)).
                Value = double.IsInfinity(step) ? (1 - g) * Value + g * level : Value + g * step;
            }
            return Value;
        }

        // For the weight g: near, the smaller of the level and |Value| under which Next is worked 2^600 up; product, the size
        // under which g·size is subnormal; zero, the step 2^600 up under which g·step rounds to 0 (under 2^-476/g, so the
        // product is under 2^-475, half the grid's unit there). Where the smaller is at least 2^-968/g (and not 0) neither is
        // subnormal, and the difference is 0 or over the smaller's ulp, over 2^-1021/g, so it and the product are normal: no
        // subnormal operand anywhere but in a sum that crosses 0 after a Reset to a negative value. A weight of 1 sets the
        // level, with no arithmetic, a subnormal weight is a subnormal operand 2^600 up too (R381-1), and with a weight of 0
        // the plain step on a subnormal record is as fast as on the record 2^600 up (scaled it was 1.8 times, R381-3): never.
        private static void Near(double g, out double near, out double product, out double zero)
        {
            if (g == 1 || g < 2.2250738585072014E-308) { near = product = zero = 0; return; }            // 2^-1022
            near = 4.008336720017946E-292 / g;                                                 // 2^-968
            product = 4.4501477170144028E-308 / g;                                             // 2^-1021
            zero = 5.1253327236687385E-144 / g;                                                 // 2^-476
        }

        private double _up;                                                 // Value·2^600 while _scaled
        private bool _scaled;

        // Next where an operand, the difference, the product or the sum can be subnormal, a microcode assist each (even for a
        // product that rounds to 0): a subnormal record took 6.4 times as long as the same 2^600 up (R374-1). It is worked
        // 2^600 up, where every operand is normal (the sizes are under 2^1000 there), and the envelope kept there while it
        // stays on this path, so scaling it is off the chain from step to step: the difference is exact or rounded as it
        // was, a product that rounds to 0 is not formed (2^600 up it could itself be subnormal), one under 2^-422 is
        // rounded onto the grid 2^-1074 is there (as a subnormal product rounds, Dekker's error deciding a tie),
        // and the sum is then exact or rounded as it was: the same bits. About 1.5 times as long as the record 2^600 up; in
        // one method, as three calls a step and the grid rounding by magnitude and scale left it 2.8 times.
#if !NETSTANDARD2_0
        // optimized at once: on one busy core the runtime left it at tier 0 for good, 3.3 times as long as the record 2^600 up
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
#endif
        private double TinyNext(double level, double size)
        {
            // NaN where this step is not worked here: where neither level nor size (|Value|) is under the weight's near; with
            // one of them 0, where the other is 0 or not under product (a record of zeros or an envelope decaying in silence
            // was 1.5 times as long 2^600 up); and past 2^400, where 2^600 up would overflow. One method with one branch on
            // the direction, as a second call per step and min/max selects that mispredicted on random rises and falls made
            // the levels near 1e-270 of SubnormalProduct_IsNotSlow 3 times as long as 2^600 up.
            double g, near, zero, product;
            if (level > Value) { g = _attack; near = _attackNear; zero = _attackZero; product = _attackProduct; }
            else { g = _release; near = _releaseNear; zero = _releaseZero; product = _releaseProduct; }
            if (!((level < near || size < near) && level < 2.5822498780869086E+120 && size < 2.5822498780869086E+120))
                return double.NaN;                                                              // 2^400
            if (level == 0 ? !(size != 0 && size < product) : size == 0 && !(level < product)) return double.NaN;
            double up = level < 2.2250738585072014E-308                     // 2^-1022: a subnormal from its mantissa
                ? (BitConverter.DoubleToInt64Bits(level) & 0xFFFFFFFFFFFFFL) * 2.0501330894674953E-143   // 2^-474
                : level * 4.149515568880993E+180;                           // 2^600
            double v = _scaled ? _up : ScaleUp(Value);
            double step = up - v, p;
            if (Math.Abs(step) < zero) p = 0;                               // +0: v is ±0 only with a step of +0 or more
            else if (Math.Abs(p = g * step) < 4.616489308892868E-128)       // 2^-423
            {
                // (p + c) − c, c = 1.5·2^-422: the sum lies in [2^-422, 2^-421] (an end only for p within 2^-476 of
                // ±2^-423), where the doubles are the multiples of 2^-474, and c is an even one, so p is rounded to the
                // grid, ties to even, in two additions
                double r = (p + 1.3849467926678604E-127) - 1.3849467926678604E-127, d = p - r;   // d exact
                if (d == 1.0250665447337477E-143 || d == -1.0250665447337477E-143)               // half of 2^-474: a tie in p
                    r = Tie(r, d, g, step, p);
                p = r;
            }
            else if (Math.Abs(p) < 9.232978617785736E-128)                  // 2^-422
                p = OnGrid(p, g, step);
            v += p;
            _up = v;
            _scaled = true;
            // v·2^-600: a multiple of 2^-474 under 2^-422 is a subnormal from its bits
            double a = Math.Abs(v);
            if (a < 9.232978617785736E-128)
            {
                long units = (long)(a * 4.877732109868738E+142);            // 2^474, a whole number
                Value = BitConverter.Int64BitsToDouble(v < 0 ? units | long.MinValue : units);
            }
            else Value = v * 2.409919865102884E-181;                        // 2^-600
            return Value;
        }

        // r, p on the grid's midpoint d from it, moved a step of 2^-474 towards the exact product g·step where that lies past p.
        private static double Tie(double r, double d, double g, double step, double p)
        {
            double error = ProductError(g, step, p);
            if (d > 0 && error > 0) return r + 2.0501330894674953E-143;
            if (d < 0 && error < 0) return r - 2.0501330894674953E-143;
            return r;
        }

        // x·2^600, exactly; a subnormal from its mantissa, an integer times 2^-474.
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < 2.2250738585072014E-308)) return x * 4.149515568880993E+180;   // 2^-1022; 2^600
            long bits = BitConverter.DoubleToInt64Bits(x);
            double mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * 2.0501330894674953E-143;                 // 2^-474
        }

        // p = g·step rounded, under 2^-422, rounded to the nearest multiple of 2^-474 (ties to even), with the exact product
        // deciding where p is itself a tie. p is the nearest double to the product and the multiples' midpoints are doubles
        // there, so no midpoint lies strictly between them: rounding p is rounding the product, except at a midpoint. The
        // rounding is (a + 2^52) − 2^52 on the magnitude, without a branch: one on the fraction cost a misprediction a step.
        private static double OnGrid(double p, double g, double step)
        {
            double a = Math.Abs(p) * 4.877732109868738E+142;                // 2^474, exact, under 2^52
            double r = (a + 4503599627370496.0) - 4503599627370496.0;       // 2^52: a rounded, ties to even
            double d = a - r;                                               // exact
            if (d == 0.5 || d == -0.5)
            {
                // a tie in p: the exact product's magnitude is a plus the error's part away from 0
                double error = ProductError(g, step, p);
                double outward = p < 0 ? -error : error;
                if (outward > 0 && d > 0) r += 1;
                else if (outward < 0 && d < 0) r -= 1;
            }
            double n = r * 2.0501330894674953E-143;                         // 2^-474, exact
            return p < 0 ? -n : n;
        }

        // g·step − p exactly (Dekker): it is used where p is between 2^-476 and 2^-422, so step is at most 2^-422/g, at most
        // 2^600 as g is normal, and no split overflows; the partial products are about p·2^-54 at least, so none
        // underflows (the low half of a g near 2^-1022 is subnormal but exact).
        private static double ProductError(double g, double step, double p)
        {
            const double Split = 134217729;                                 // 2^27 + 1
            double t = Split * g, gh = t - (t - g), gl = g - gh;
            t = Split * step;
            double sh = t - (t - step), sl = step - sh;
            return ((gh * sh - p) + gh * sl + gl * sh) + gl * sl;
        }

        /// <summary>Restarts from <paramref name="value"/>.</summary>
        public void Reset(double value = 0)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "The envelope must be finite.");
            Value = value;
            _scaled = false;
        }

        /// <summary>The envelope of a whole array, starting from zero.</summary>
        public static double[] Process(double[] samples, double sampleRate, double attackSeconds, double releaseSeconds)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            var f = new EnvelopeFollower(sampleRate, attackSeconds, releaseSeconds);
            var result = new double[samples.Length];
            // Checked here so the error names this method's argument and the bad element ("sample" named Next's).
            for (int i = 0; i < samples.Length; i++)
                if (double.IsNaN(samples[i]) || double.IsInfinity(samples[i]))
                    throw new ArgumentOutOfRangeException(nameof(samples), samples[i], $"samples[{i}] is {samples[i]}; samples must be finite.");
            for (int i = 0; i < samples.Length; i++) result[i] = f.Next(samples[i]);
            return result;
        }

        // 1 − a for the one-pole smoothing coefficient a = e^(−1/(τ·fs)), whose step response reaches 1 − 1/e after τ seconds;
        // −expm1(−x) where 1 − e^(−x) would cancel. Below 1 it is 2u/(1 + u) with u = tanh(x/2), which has no cancellation: the
        // series stopped at 1e-5, and just above it 1 − e^(−x) lost five digits (1.0000000000000001e-5 came out 2e-12 off).
        private static double Coefficient(double tau, double fs)
        {
            if (tau == 0) return 1;
            // τ·fs past double.MaxValue made x 0 and the envelope froze (τ = 1e300 at 1e10 Hz): x is then 1/τ/fs.
            double product = tau * fs;
            double x = double.IsInfinity(product) ? 1 / tau / fs : 1 / product;
            if (x >= 1) return 1 - Math.Exp(-x);
            // 1 − e^(−x) = x(1 − x/2 + …) rounds to x itself below 2^-60, and x/2 below 2^-1022 dropped x's last bit
            // (τ = 3.98e307 at 1 Hz gave 2.5126548745776643e-308 for 2.512654874577665e-308).
            if (x < 8.673617379884035E-19) return x;
            double u = Math.Tanh(x / 2);
            return 2 * u / (1 + u);
        }
    }
}
