using System;
using System.Globalization;
using System.Numerics;
using ToolBelt.Control;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Control
{
    /// <summary>Round 292 review regressions (filters and control, fourteenth pass).</summary>
    public sealed class FiltersControlReview292Tests
    {
        // An exact rational, n/d with d > 0.
        private readonly struct Q
        {
            public readonly BigInteger N, D;
            public Q(BigInteger n, BigInteger d) { if (d.Sign < 0) { n = -n; d = -d; } N = n; D = d; }
            public int Sign => N.Sign;
            public static Q From(double x)
            {
                long bits = BitConverter.DoubleToInt64Bits(x);
                int exp = (int)((bits >> 52) & 0x7FF);
                long mant = bits & 0xFFFFFFFFFFFFFL;
                BigInteger m = exp == 0 ? mant : mant | (1L << 52);
                int e = Math.Max(exp, 1) - 1075;
                if (bits < 0) m = -m;
                return e >= 0 ? new Q(m << e, BigInteger.One) : new Q(m, BigInteger.One << -e);
            }
            public static Q operator +(Q a, Q b) => new Q(a.N * b.D + b.N * a.D, a.D * b.D);
            public static Q operator -(Q a, Q b) => new Q(a.N * b.D - b.N * a.D, a.D * b.D);
            public static Q operator -(Q a) => new Q(-a.N, a.D);
            public static Q operator *(Q a, Q b) => new Q(a.N * b.N, a.D * b.D);
            public static Q operator /(Q a, Q b) => new Q(a.N * b.D, a.D * b.N);
            public Q Abs() => new Q(BigInteger.Abs(N), D);
            public static Q Zero => new Q(BigInteger.Zero, BigInteger.One);
        }

        private static long BitLength(BigInteger v)
        {
            byte[] b = BigInteger.Abs(v).ToByteArray();
            int i = b.Length - 1;
            while (i > 0 && b[i] == 0) i--;
            long n = 8L * i;
            for (int t = b[i]; t != 0; t >>= 1) n++;
            return n;
        }

        // The rational rounded once to the nearest double (ties to even), with subnormals and overflow.
        private static double Round(Q q)
        {
            if (q.N.IsZero) return 0;
            BigInteger n = BigInteger.Abs(q.N), d = q.D;
            long k = BitLength(n) - BitLength(d) - 53;
            if (k < -1074) k = -1074;
            for (; ; )
            {
                BigInteger num = k >= 0 ? n : n << (int)-k, den = k >= 0 ? d << (int)k : d;
                BigInteger whole = BigInteger.DivRem(num, den, out BigInteger rem);
                if (whole >= (BigInteger.One << 53)) { k++; continue; }
                if (whole < (BigInteger.One << 52) && k > -1074) { k--; continue; }
                int c = (rem * 2).CompareTo(den);
                if (c > 0 || (c == 0 && !whole.IsEven)) whole += 1;
                if (k + BitLength(whole) > 1024) return q.Sign > 0 ? double.PositiveInfinity : double.NegativeInfinity;
                double r = (double)(long)whole;
                for (long left = k; left != 0; )
                {
                    long s = Math.Max(-500, Math.Min(500, left));
                    r *= Math.Pow(2, s);
                    left -= s;
                }
                return q.Sign > 0 ? r : -r;
            }
        }

        // The documented algorithm in exact arithmetic. Iabs bounds the size of what the integral was built from, so the
        // grade allows for its rounding; an ambiguous windup decision (within the tolerance of a limit) ends the trial.
        private sealed class Model
        {
            private readonly Q _kp, _ki, _kd;
            private readonly double _min, _max;
            private readonly bool _onMeasurement;
            private Q _integral = Q.Zero, _iabs = Q.Zero, _lastM, _lastSp;
            private bool _hasLast;
            public const double Eps = 1e-12;

            public Model(double kp, double ki, double kd, double min, double max, bool onMeasurement)
            {
                _kp = Q.From(kp); _ki = Q.From(ki); _kd = Q.From(kd); _min = min; _max = max; _onMeasurement = onMeasurement;
            }

            private static bool Near(Q a, Q b, Q scale) => ((a - b).Abs() - scale * Q.From(Eps)).Sign <= 0;

            // The output's lowest and highest acceptable values, or false if the step is ambiguous.
            public bool Step(double setpoint, double measurement, double dt, out double lo, out double hi)
            {
                lo = hi = 0;
                Q sp = Q.From(setpoint), m = Q.From(measurement), h = Q.From(dt);
                Q e = sp - m, p = _kp * e, der = Q.Zero;
                if (_hasLast && !_kd.N.IsZero)
                    der = _kd * (_onMeasurement ? -(m - _lastM) : (sp - _lastSp) - (m - _lastM)) / h;
                Q integral = _integral + e * h, iabs = _iabs + (e * h).Abs();
                Q tentative = p + _ki * integral + der;
                Q scale = p.Abs() + _ki.Abs() * iabs + der.Abs();
                int push = _ki.Sign * e.Sign;
                bool high = false, low = false;
                if (push > 0 && !double.IsPositiveInfinity(_max))
                {
                    if (Near(tentative, Q.From(_max), scale)) return false;
                    high = (tentative - Q.From(_max)).Sign > 0;
                }
                if (push < 0 && !double.IsNegativeInfinity(_min))
                {
                    if (Near(tentative, Q.From(_min), scale)) return false;
                    low = (tentative - Q.From(_min)).Sign < 0;
                }
                bool held = false;
                if (high || low)
                {
                    Q limit = Q.From(high ? _max : _min);
                    Q atLimit = (limit - p - der) / _ki;
                    Q atScale = (limit.Abs() + p.Abs() + der.Abs()) / _ki.Abs();
                    if (Near(atLimit, _integral, atScale + _iabs)) return false;
                    if ((atLimit - _integral).Sign * e.Sign > 0) { _integral = atLimit; _iabs = atScale; held = true; }
                }
                else if (!_ki.N.IsZero) { _integral = integral; _iabs = iabs; }
                _lastM = m; _lastSp = sp; _hasLast = true;
                if (held) { lo = hi = high ? _max : _min; return true; }
                Q output = p + _ki * _integral + der;
                Q slack = (p.Abs() + _ki.Abs() * _iabs + der.Abs()) * Q.From(Eps);
                lo = Clamp(Round(output - slack)); hi = Clamp(Round(output + slack));
                return true;
            }

            private double Clamp(double v) => v < _min ? _min : (v > _max ? _max : v);
        }

        private static double Magnitude(Random rng, int maxExp)
        {
            int kind = rng.Next(12);
            if (kind == 0) return 0;
            double v = kind == 1
                ? BitConverter.Int64BitsToDouble(1 + (long)(rng.NextDouble() * 0xFFFFFFFFFFFFEL))   // subnormal
                : Math.Pow(10, rng.NextDouble() * 2 * maxExp - maxExp) * (1 + rng.NextDouble());
            return rng.Next(2) == 0 ? -v : v;
        }

        // The fallbacks for overflow and underflow lost a small measurement change (C1), formed the derivative on error from
        // two rounded errors (C2) and kept a subnormal integral to a few bits (C3). Graded against the exact model over
        // random extreme gains, signals and time steps.
        public void PidController_ExtremeMagnitudes_MatchAnExactModel()
        {
            var rng = new Random(292);
            int graded = 0, bad = 0;
            string first = "";
            for (int trial = 0; trial < 3000; trial++)
            {
                double kp = Magnitude(rng, 300), ki = Magnitude(rng, 300), kd = Magnitude(rng, 300);
                double min = double.NegativeInfinity, max = double.PositiveInfinity;
                int lim = rng.Next(3);
                if (lim == 1) { max = Math.Abs(Magnitude(rng, 300)); min = -max; }
                else if (lim == 2) { double a = Magnitude(rng, 300), b = Magnitude(rng, 300); min = Math.Min(a, b); max = Math.Max(a, b); }
                bool onMeasurement = rng.Next(2) == 0;
                var pid = new PidController(kp, ki, kd, min, max, onMeasurement);
                var model = new Model(kp, ki, kd, min, max, onMeasurement);
                double sp = Magnitude(rng, 300);
                string log = string.Format(CultureInfo.InvariantCulture, "kp {0:R} ki {1:R} kd {2:R} [{3:R}, {4:R}] {5}", kp, ki, kd, min, max, onMeasurement);
                for (int step = 0; step < 4; step++)
                {
                    if (rng.Next(3) == 0) sp = Magnitude(rng, 300);
                    double meas = rng.Next(3) == 0 ? sp + Magnitude(rng, 300) : Magnitude(rng, 300);
                    if (double.IsInfinity(meas)) meas = sp;
                    double dt = Math.Abs(Magnitude(rng, 300));
                    if (dt == 0) dt = 1;
                    pid.Setpoint = sp;
                    double got = pid.Update(meas, dt);
                    log += string.Format(CultureInfo.InvariantCulture, "; sp {0:R} m {1:R} dt {2:R} -> {3:R}", sp, meas, dt, got);
                    if (!model.Step(sp, meas, dt, out double lo, out double hi)) break;
                    graded++;
                    if (!(got >= lo && got <= hi))
                    {
                        if (bad++ == 0)
                            first = string.Format(CultureInfo.InvariantCulture, "trial {0} step {1}: {2:R} not in [{3:R}, {4:R}] ({5})", trial, step, got, lo, hi, log);
                    }
                }
            }
            Check.True(graded > 9000, graded.ToString(CultureInfo.InvariantCulture));
            Check.True(bad == 0, bad + " wrong; first " + first);
        }

        // C1: kd 1e300 over a change of 1e-200 in dt 1e-300 is -1e400; the change underflowed in units of 2^-600, giving 0.
        public void PidController_TinyChangeOverTinyStep_SaturatesTheRightWay()
        {
            var pid = new PidController(0, 0, 1e300);
            pid.Update(0, 1);
            Check.Equal(double.NegativeInfinity, pid.Update(1e-200, 1e-300));
            var limited = new PidController(0, 0, 1e300, -1, 1);
            limited.Update(0, 1);
            Check.Equal(-1.0, limited.Update(1e-200, 1e-300));
        }

        // C2: P is about 1e500 and D about -1e650; the two rounded errors cancelled, so D read as 0 and P set the sign.
        public void PidController_DerivativeOnError_DominatingOverflowedP_SetsTheSign()
        {
            foreach (bool limited in new[] { false, true })
            {
                var pid = limited ? new PidController(1e200, 0, 1e200, -1, 1, false) : new PidController(1e200, 0, 1e200, derivativeOnMeasurement: false);
                pid.Setpoint = 1e300;
                pid.Update(0, 1);
                Check.Equal(limited ? -1.0 : double.NegativeInfinity, pid.Update(1e250, 1e-200));
            }
        }

        // With derivative on error, the setpoint's change (9e295 to 2e-298) and the measurement's (9e295 to 8e-78) rounded
        // alike, so the error's change of -8e-78 read as 0: D, -0.5 times it over 1e-99, is 4e21.
        public void PidController_DerivativeOnError_ChangesThatRoundAlike_AreSummedExactly()
        {
            var pid = new PidController(1e-136, 0, -0.5, derivativeOnMeasurement: false);
            pid.Setpoint = 9e295;
            pid.Update(9e295, 1);
            pid.Setpoint = 2e-298;
            double got = pid.Update(8e-78, 1e-99);
            Check.True(Math.Abs(got / 4e21 - 1) < 1e-14, got.ToString("R", CultureInfo.InvariantCulture));
            // The exact changes 2^54 - (2^53 - 1) = 2^53 + 1 and 2^54 - (2^53 - 3) = 2^53 + 3 are ties, rounded to even.
            foreach (var (measurement, expected) in new[] { (9007199254740991.0, 9007199254740992.0), (9007199254740989.0, 9007199254740996.0) })
            {
                var tie = new PidController(0, 0, 1, derivativeOnMeasurement: false);
                tie.Update(0, 1);
                tie.Setpoint = 18014398509481984.0;
                Check.Equal(expected, tie.Update(measurement, 1));
            }
        }

        // C3: the integral -1e-320 was subnormal, 13 bits, so Ki 1e300 gave -9.99989e-21.
        public void PidController_SubnormalIntegral_KeepsFullPrecision()
        {
            var pid = new PidController(0, 1e300, 0, -1e-10, double.PositiveInfinity);
            double got = pid.Update(1e-200, 1e-120);
            Check.True(Math.Abs(got / -1e-20 - 1) < 1e-15, got.ToString("R", CultureInfo.InvariantCulture));
        }
    }
}
