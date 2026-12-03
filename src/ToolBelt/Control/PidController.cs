// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Control
{
    /// <summary>
    /// A proportional-integral-derivative controller with output clamping, conditional-integration
    /// anti-windup, and derivative-on-measurement (to avoid the derivative "kick" when the setpoint
    /// changes). The time step is passed explicitly to <see cref="Update"/>, so behaviour is fully
    /// deterministic and testable against a simulated plant. Not thread-safe.
    /// Anti-windup judges the whole tentative output: a step whose proportional or derivative part alone takes the output
    /// past a limit (with derivative on error, the kick of a setpoint step) integrates only up to that limit, or not at
    /// all when the output is already past it.
    /// </summary>
    public sealed class PidController
    {
        private readonly double _kp, _ki, _kd, _min, _max;
        private readonly bool _derivativeOnMeasurement;
        // The integral keeps an unbounded exponent: past double.MaxValue (a small Ki with wide limits) or below the normal
        // range (a large Ki) its term Ki·∫ is still exact to 53 bits.
        private Ext _integral;
        private double _lastMeasurement, _lastSetpoint;
        private bool _hasLast;

        public PidController(double kp, double ki, double kd,
            double outputMin = double.NegativeInfinity, double outputMax = double.PositiveInfinity,
            bool derivativeOnMeasurement = true)
        {
            CheckFinite(kp, nameof(kp)); CheckFinite(ki, nameof(ki)); CheckFinite(kd, nameof(kd));
            if (double.IsNaN(outputMin)) throw new ArgumentOutOfRangeException(nameof(outputMin), outputMin, "Output limit must not be NaN.");
            if (double.IsNaN(outputMax)) throw new ArgumentOutOfRangeException(nameof(outputMax), outputMax, "Output limit must not be NaN.");
            if (outputMin > outputMax) throw new ArgumentException("outputMin must not exceed outputMax.", nameof(outputMin));
            // Both limits at +∞ (or both at −∞) pinned every output to infinity.
            if (double.IsPositiveInfinity(outputMin)) throw new ArgumentOutOfRangeException(nameof(outputMin), outputMin, "The lower output limit must be below +∞.");
            if (double.IsNegativeInfinity(outputMax)) throw new ArgumentOutOfRangeException(nameof(outputMax), outputMax, "The upper output limit must be above −∞.");
            _kp = kp; _ki = ki; _kd = kd;
            _min = outputMin; _max = outputMax;
            _derivativeOnMeasurement = derivativeOnMeasurement;
        }

        /// <summary>The target value the controller drives the measurement toward. Must be finite.</summary>
        public double Setpoint
        {
            get => _setpoint;
            set { CheckFinite(value, nameof(value)); _setpoint = value; }
        }

        private double _setpoint;

        /// <summary>
        /// Computes the control output for the latest <paramref name="measurement"/> after <paramref name="dt"/> seconds.
        /// A non-finite measurement or time step is rejected (and leaves the state untouched) rather than poisoning the
        /// integral for good; skip a bad sensor reading at the call site.
        /// </summary>
        public double Update(double measurement, double dt)
        {
            if (!(dt > 0) || double.IsInfinity(dt)) throw new ArgumentOutOfRangeException(nameof(dt), dt, "Time step must be positive and finite.");
            CheckFinite(measurement, nameof(measurement));

            // The terms and the integral are formed with an unbounded exponent (see Ext), so an error, product or integral
            // past double.MaxValue or below the normal range keeps its sign and 53 bits.
            Ext m = Ext.From(measurement), step = Ext.From(dt), ki = Ext.From(_ki);
            Ext error = Ext.From(Setpoint) - m;
            Ext proportional = Ext.From(_kp) * error;

            Ext derivative = default;
            if (_hasLast && _kd != 0)
            {
                // With derivative on error, the error's change is summed exactly from the four values when the setpoint moved:
                // the difference of the two rounded errors lost a small change next to a large error (setpoint 1e17,
                // measurement 0 then 1 gave a derivative of 0, not −1), and so did the setpoint's change less the
                // measurement's when both rounded alike (setpoint 9e295 to 2e-298 as the measurement went to 8e-78).
                Ext change = _derivativeOnMeasurement || Setpoint == _lastSetpoint
                    ? -(m - Ext.From(_lastMeasurement))
                    : Ext.ExactSum(Setpoint, -_lastSetpoint, -measurement, _lastMeasurement);
                derivative = Ext.From(_kd) * change / step;
            }

            // Conditional integration: the integral step stops at the saturation limit. The direction is that of the
            // integral's contribution, ki·error, so reverse-acting (negative) gains unwind too. Skipping the whole step
            // instead stalled the loop short of the limit whenever one step would cross it (an I-only controller with
            // error·ki·dt past the limit never moved).
            Ext integral = _integral + error * step;
            Ext tentative = proportional + ki * integral + derivative;
            // By signs: ki·error underflowed to 0 at tiny scales (ki 1e-200), so neither test fired and the integral wound up.
            int push = Math.Sign(_ki) * error.Sign;
            bool windupHigh = push > 0 && !double.IsPositiveInfinity(_max) && (tentative - Ext.From(_max)).Sign > 0;
            bool windupLow = push < 0 && !double.IsNegativeInfinity(_min) && (tentative - Ext.From(_min)).Sign < 0;
            bool heldAtLimit = false;
            if (windupHigh || windupLow)
            {
                // The integral that puts the output exactly at the limit, taken only if it moves with the step (when the
                // output was already past the limit, it stays). A step whose proportional or derivative part alone passes
                // the limit integrates only up to it, or not at all.
                Ext atLimit = (Ext.From(windupHigh ? _max : _min) - proportional - derivative) / ki;
                if ((atLimit - _integral).Sign * error.Sign > 0)
                {
                    _integral = atLimit;
                    heldAtLimit = true;
                }
            }
            else if (_ki != 0)
            {
                _integral = integral;
            }

            // The integral was chosen to put the output at the limit, but that integral can round: P + D at 1e234 against
            // a limit of -1 needs -1 - 1e234, which is -1e234, and the sum then came out 0 where it is -1 by construction.
            double output = heldAtLimit ? (windupHigh ? _max : _min) : (proportional + ki * _integral + derivative).ToDouble();

            _lastMeasurement = measurement;
            _lastSetpoint = Setpoint;
            _hasLast = true;

            return Clamp(output);
        }

        /// <summary>Clears the integral term and derivative history.</summary>
        public void Reset()
        {
            _integral = default;
            _lastMeasurement = 0;
            _lastSetpoint = 0;
            _hasLast = false;
        }

        private static void CheckFinite(double v, string name)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) throw new ArgumentOutOfRangeException(name, v, "Value must be finite.");
        }

        private double Clamp(double v) => v < _min ? _min : (v > _max ? _max : v);

        // A double with an unbounded exponent: M·2^E with 0.5 ≤ |M| < 1, or M = ±0 and E = 0 (the default is +0). Each
        // operation rounds once to 53 bits, as a double does, so results agree with plain arithmetic wherever it neither
        // overflows nor goes subnormal. It replaced fallbacks in units of 2^-600 and 2^1200 and a vote by logarithms, each
        // losing something at an extreme: a measurement change of 1e-200 times 2^-600 underflowed, so kd·Δ/dt at -1e400 gave
        // 0; with derivative on error two rounded errors cancelled and P set the sign of a D-dominated output; an integral
        // of -1e-320 kept 13 bits, so Ki 1e300 gave -9.99989e-21, not -1e-20.
        private readonly struct Ext
        {
            private readonly double _m;
            private readonly int _e;

            private Ext(double m, int e) { _m = m; _e = e; }

            public int Sign => Math.Sign(_m);

            public static Ext From(double x)
            {
                if (x == 0) return new Ext(x, 0);
                // Scaled first if subnormal (or close), which is exact, so the bit pattern below is that of a normal double.
                return Math.Abs(x) < 1e-290 ? Normal(x * Pow2(600), -600) : Normal(x, 0);
            }

            // A normal, nonzero x times 2^shift, with its exponent moved out of the double.
            private static Ext Normal(double x, int shift)
            {
                long bits = BitConverter.DoubleToInt64Bits(x);
                int biased = (int)((bits >> 52) & 0x7FF);
                double m = BitConverter.Int64BitsToDouble((bits & ~(0x7FFL << 52)) | (1022L << 52));
                return new Ext(m, biased - 1022 + shift);
            }

            public static Ext operator -(Ext a) => new Ext(-a._m, a._e);

            public static Ext operator -(Ext a, Ext b) => a + -b;

            public static Ext operator +(Ext a, Ext b)
            {
                if (a._m == 0) return b._m == 0 ? new Ext(a._m + b._m, 0) : b;
                if (b._m == 0) return a;
                if (a._e < b._e) { Ext t = a; a = b; b = t; }
                int d = b._e - a._e;
                // Below a quarter of an ulp of the larger: the sum rounds to it (no tie is possible).
                if (d < -60) return a;
                double r = a._m + b._m * Pow2(d);
                return r == 0 ? default : Normal(r, a._e);
            }

            public static Ext operator *(Ext a, Ext b)
            {
                double r = a._m * b._m;
                return r == 0 ? new Ext(r, 0) : Normal(r, a._e + b._e);
            }

            // b is never zero here (a time step, or a nonzero Ki).
            public static Ext operator /(Ext a, Ext b)
            {
                double r = a._m / b._m;
                return r == 0 ? new Ext(r, 0) : Normal(r, a._e - b._e);
            }

            // a + b + c + d rounded once: each is a whole number of 2^-1074, so they are summed as integers.
            public static Ext ExactSum(double a, double b, double c, double d)
            {
                BigInteger sum = Units(a) + Units(b) + Units(c) + Units(d);
                if (sum.IsZero) return default;
                bool negative = sum.Sign < 0;
                if (negative) sum = -sum;
                int shift = Math.Max(0, BitLength(sum) - 53);
                BigInteger kept = sum >> shift;
                if (shift > 0)
                {
                    BigInteger rest = sum - (kept << shift), half = BigInteger.One << (shift - 1);
                    if (rest > half || (rest == half && !kept.IsEven)) kept += 1;
                }
                Ext r = From((double)(long)kept);   // at most 2^53, so exact
                return new Ext(negative ? -r._m : r._m, r._e + shift - 1074);
            }

            private static BigInteger Units(double x)
            {
                long bits = BitConverter.DoubleToInt64Bits(x);
                int biased = (int)((bits >> 52) & 0x7FF);
                long mantissa = biased == 0 ? bits & 0xFFFFFFFFFFFFFL : (bits & 0xFFFFFFFFFFFFFL) | (1L << 52);
                BigInteger v = (BigInteger)mantissa << Math.Max(biased - 1, 0);
                return bits < 0 ? -v : v;
            }

            private static int BitLength(BigInteger v)
            {
                byte[] bytes = v.ToByteArray();
                int i = bytes.Length - 1;
                while (i > 0 && bytes[i] == 0) i--;
                int n = 8 * i;
                for (int t = bytes[i]; t != 0; t >>= 1) n++;
                return n;
            }

            // Rounded once to the nearest double: ±∞ past double.MaxValue, subnormal or ±0 below the normal range.
            public double ToDouble()
            {
                if (_m == 0) return _m;
                if (_e > 1024) return _m > 0 ? double.PositiveInfinity : double.NegativeInfinity;
                if (_e >= -1021) return _m * 2 * Pow2(_e - 1);
                if (_e < -1621) return _m > 0 ? 0.0 : -0.0;
                return _m * Pow2(_e + 600) * Pow2(-600);
            }

            // 2^k for -1022 ≤ k ≤ 1023.
            private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);
        }
    }
}
