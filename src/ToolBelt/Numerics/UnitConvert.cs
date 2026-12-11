// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// Table-driven unit conversion for length, mass, time, angle and data size, plus temperature (which is
    /// affine, not a simple factor, and is handled specially). Conversions go through each category's base
    /// unit, so every pair is consistent by construction. Unit names are case-sensitive (SI convention). A temperature
    /// below absolute zero (under 0 K, −273.15 °C or −459.67 °F) is not one, and throws.
    /// </summary>
    public static class UnitConvert
    {
        // unit -> (category, factor-to-base). Temperature units carry a sentinel factor and route specially.
        private static readonly Dictionary<string, (string Category, double ToBase)> Units =
            new Dictionary<string, (string, double)>(StringComparer.Ordinal)
            {
                // length, base metre
                ["m"] = ("length", 1), ["km"] = ("length", 1000), ["cm"] = ("length", 0.01),
                ["mm"] = ("length", 0.001), ["um"] = ("length", 1e-6),
                ["mi"] = ("length", 1609.344), ["yd"] = ("length", 0.9144),
                ["ft"] = ("length", 0.3048), ["in"] = ("length", 0.0254), ["nmi"] = ("length", 1852),
                // mass, base kilogram
                ["kg"] = ("mass", 1), ["g"] = ("mass", 0.001), ["mg"] = ("mass", 1e-6),
                ["t"] = ("mass", 1000), ["lb"] = ("mass", 0.45359237), ["oz"] = ("mass", 0.028349523125),
                // time, base second
                ["s"] = ("time", 1), ["ms"] = ("time", 0.001), ["us"] = ("time", 1e-6), ["ns"] = ("time", 1e-9),
                ["min"] = ("time", 60), ["h"] = ("time", 3600), ["d"] = ("time", 86400), ["wk"] = ("time", 604800),
                // angle, base radian
                ["rad"] = ("angle", 1), ["deg"] = ("angle", Math.PI / 180),
                ["grad"] = ("angle", Math.PI / 200), ["turn"] = ("angle", 2 * Math.PI),
                // data size, base byte
                ["B"] = ("data", 1), ["KB"] = ("data", 1e3), ["MB"] = ("data", 1e6),
                ["GB"] = ("data", 1e9), ["TB"] = ("data", 1e12),
                ["KiB"] = ("data", 1024d), ["MiB"] = ("data", 1024d * 1024),
                ["GiB"] = ("data", 1024d * 1024 * 1024), ["TiB"] = ("data", 1024d * 1024 * 1024 * 1024),
                // temperature (affine): factor is unused, presence marks the category
                ["C"] = ("temperature", double.NaN), ["F"] = ("temperature", double.NaN), ["K"] = ("temperature", double.NaN),
            };

        public static double Convert(double value, string fromUnit, string toUnit)
        {
            if (fromUnit is null) throw new ArgumentNullException(nameof(fromUnit));
            if (toUnit is null) throw new ArgumentNullException(nameof(toUnit));
            if (!Units.TryGetValue(fromUnit, out var from)) throw new ArgumentException($"Unknown unit '{fromUnit}'.", nameof(fromUnit));
            if (!Units.TryGetValue(toUnit, out var to)) throw new ArgumentException($"Unknown unit '{toUnit}'.", nameof(toUnit));
            if (from.Category != to.Category)
                throw new ArgumentException($"Cannot convert '{fromUnit}' ({from.Category}) to '{toUnit}' ({to.Category}).", nameof(toUnit));

            if (from.Category == "temperature")
            {
                // −500 °C came back as −226.85 K.
                double zero = AbsoluteZero(fromUnit);
                if (value < zero)
                    throw new ArgumentOutOfRangeException(nameof(value), value, $"Below absolute zero in {fromUnit}.");
                // The double nearest absolute zero stands for it: −459.67 °F is 1.6e-14 °F below it, and came back as
                // a negative kelvin.
                if (value == zero) return AbsoluteZero(toUnit);
                // After that check: taken first, it let −500 °C to °C through.
                if (fromUnit == toUnit) return value;
                return Temperature(value, fromUnit, toUnit);
            }

            if (fromUnit == toUnit) return value; // exact: the round trip through the base unit was not

            // Ratio first: value · factor overflowed for 1e308 km. The table's factors are short decimals, so their ratio
            // is taken in decimal: in doubles 0.3048 / 0.0254 is 12.000000000000002 and 0.001 / 1e-6 is 999.9999999999999.
            // Angles carry π and stay in doubles, unless neither side is radians: then the ratio is a fraction of whole
            // numbers (degrees, gradians and turns per turn), and π/180 over π/200 made 90 deg 99.99999999999999 grad.
            if (from.Category == "angle" && fromUnit != "rad" && toUnit != "rad")
                return ExactRatio(value, PerTurn(toUnit), PerTurn(fromUnit));
            if (from.Category == "angle") return value * (from.ToBase / to.ToBase);
            // And then value·num/den rounded once, for the ratio as a fraction of whole numbers: the ratio rounded to a
            // double and multiplied rounded twice, so 9 m was 0.009000000000000001 km.
            if (WholeRatio(from.ToBase, to.ToBase, out double num, out double den)) return ExactRatio(value, num, den);
            return value * (double)((decimal)from.ToBase / (decimal)to.ToBase);
        }

        // from / to as num / den in lowest terms, both whole numbers to 2^53 (so exact doubles); false if larger. The
        // factors are short decimals: F / 10^sf over T / 10^st is F·10^st / (T·10^sf).
        private static bool WholeRatio(double from, double to, out double num, out double den)
        {
            decimal n = (decimal)from, d = (decimal)to;
            int scale = ((decimal.GetBits(n)[3] >> 16) & 0xFF) + ((decimal.GetBits(d)[3] >> 16) & 0xFF);
            for (int i = 0; i < scale; i++) { n *= 10; d *= 10; }
            decimal x = n, y = d;
            while (y != 0) { decimal r = x % y; x = y; y = r; }
            n /= x;
            d /= x;
            num = den = 0;
            if (n != decimal.Truncate(n) || d != decimal.Truncate(d) || n > 9007199254740992m || d > 9007199254740992m) return false;
            num = (double)n;
            den = (double)d;
            return true;
        }

        /// <summary>Parses a "value unit" string such as "5 km" or "3.2kg" into its number and unit. Returns false
        /// unless the unit is one <see cref="Convert"/> knows (and so for a bare number or trailing junk).</summary>
        public static bool TryParse(string text, out double value, out string unit)
        {
            value = 0;
            unit = string.Empty;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string s = text.Trim();
            int i = 0;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == '-' || s[i] == '+' || s[i] == 'e' || s[i] == 'E'))
                i++;

            string numberPart = s.Substring(0, i);
            // Read exactly: .NET Framework's parse is not correctly rounded ("5.39205e252 m" came back an ulp low, and
            // "22239411142300540e-334 m", a subnormal, about 1,000 ulps off), so the same text gave different doubles. Nor
            // does either runtime's parse balance a long run of digits against a long exponent ("1", 1,200,000 zeros and
            // "e-1500000" is 1e-300000, which rounds to 0, and was refused), so it is not asked to validate either.
            // A finite number only: the scanner above cannot spell "Infinity", so an infinite value is an overflow.
            if (!TryDecimal(numberPart, out value) || double.IsInfinity(value)) { value = 0; return false; }
            // "5 bananas" and "3,5 kg" (unit ",5 kg") used to succeed and fail later in Convert.
            string rest = s.Substring(i).Trim();
            if (!Units.ContainsKey(rest)) { value = 0; return false; }
            unit = rest;
            return true;
        }

        // The nearest double to a decimal ([sign] digits [. digits] [e [sign] digits], a digit somewhere before the 'e':
        // what double.TryParse's NumberStyles.Float takes from these characters). At most 800 significant digits are
        // kept, with a sticky 1 for any non-zero digit past them, which rounds the same: a double's halfway points have
        // at most 768.
        private static bool TryDecimal(string s, out double value)
        {
            value = 0;
            int i = 0, n = s.Length, fraction = 0, dropped = 0;
            bool negative = false, point = false, sticky = false, any = false;
            if (i < n && (s[0] == '+' || s[0] == '-')) negative = s[i++] == '-';
            const int Kept = 800;
            var digits = new System.Text.StringBuilder();
            for (; i < n; i++)
            {
                char c = s[i];
                if (c >= '0' && c <= '9')
                {
                    any = true;
                    if (digits.Length >= Kept) { dropped++; sticky |= c != '0'; }
                    else if (digits.Length > 0 || c != '0') digits.Append(c);
                    if (point) fraction++;
                }
                else if (c == '.' && !point) point = true;
                else break;
            }
            if (!any) return false;
            long own = 0;
            if (i < n && (s[i] == 'e' || s[i] == 'E'))
            {
                i++;
                bool down = false;
                if (i < n && (s[i] == '+' || s[i] == '-')) down = s[i++] == '-';
                if (i == n) return false;
                // Saturated past 1e12, not 1e6: the digits' own shift (up to the text's length, under 2^31) is taken off after, so
                // "0.", a million zeros and "1e1000005" read as 0.1, not 1e4.
                for (; i < n && s[i] >= '0' && s[i] <= '9'; i++) own = Math.Min(own * 10 + (s[i] - '0'), 1_000_000_000_000);
                if (down) own = -own;
            }
            if (i != n) return false;
            double r;
            long exponent = own - fraction + dropped;   // of the last digit kept
            if (sticky) { digits.Append('1'); exponent--; }
            if (digits.Length == 0 || exponent + digits.Length < -400) r = 0;
            else if (exponent + digits.Length > 400) r = double.PositiveInfinity;
            else
            {
                var m = BigInteger.Parse(digits.ToString(), CultureInfo.InvariantCulture);
                var ten = BigInteger.Pow(10, (int)Math.Abs(exponent));
                r = exponent >= 0 ? Round(m * ten, BigInteger.One) : Round(m, ten);
            }
            value = negative ? -r : r;
            return true;
        }

        private static double AbsoluteZero(string unit) => unit == "K" ? 0 : unit == "C" ? -273.15 : -459.67;

        // value·p/q + c rounded once, with the scales' constants exact (273.15 is a definition, not the double nearest
        // it): in doubles 300 K was 26.850000000000023 °C, not 26.85, and 0.1 °C went via a rounded 0.18 to °F.
        private static double Temperature(double value, string fromUnit, string toUnit)
        {
            int p = 1, q = 1;
            long cn, cd;
            switch (fromUnit + toUnit)
            {
                case "CK": cn = 27315; cd = 100; break;
                case "KC": cn = -27315; cd = 100; break;
                case "CF": p = 9; q = 5; cn = 32; cd = 1; break;
                case "FC": p = 5; q = 9; cn = -160; cd = 9; break;      // (F − 32)·5/9
                case "FK": p = 5; q = 9; cn = 229835; cd = 900; break;  // (F − 32)·5/9 + 273.15
                default: p = 9; q = 5; cn = -229835; cd = 500; break;   // KF: (K − 273.15)·9/5 + 32
            }
            if (double.IsNaN(value) || double.IsInfinity(value)) return value * p / q + (double)cn / cd;
            Exact(value, out BigInteger vn, out BigInteger vd);
            return Round(vn * p * cd + cn * q * vd, vd * q * cd);
        }

        // A finite double as vn / vd exactly, vd a power of two.
        private static void Exact(double value, out BigInteger vn, out BigInteger vd)
        {
            long bits = BitConverter.DoubleToInt64Bits(value);
            int exponent = (int)((bits >> 52) & 0x7FF);
            long mantissa = bits & 0xFFFFFFFFFFFFFL;
            if (exponent == 0) exponent = 1; else mantissa |= 1L << 52;
            int e = exponent - 1075;
            vn = new BigInteger(bits < 0 ? -mantissa : mantissa);
            vd = BigInteger.One;
            if (e >= 0) vn <<= e; else vd <<= -e;
        }

        // n / d (d > 0) rounded once to the nearest double, ties to even, through the subnormals and past MaxValue to ∞.
        private static double Round(BigInteger n, BigInteger d)
        {
            if (n.IsZero) return 0;
            bool negative = n.Sign < 0;
            if (negative) n = -n;
            int s = 53 - (BitLength(n) - BitLength(d));
            BigInteger q = Quotient(n, d, s, out BigInteger r, out BigInteger den);
            if (q >= Two53) { s--; q = Quotient(n, d, s, out r, out den); }
            if (s > 1074) { s = 1074; q = Quotient(n, d, s, out r, out den); } // the subnormals' last bit is 2⁻¹⁰⁷⁴
            int c = (r << 1).CompareTo(den);
            if (c > 0 || (c == 0 && !q.IsEven)) q += 1;
            double m = (double)q; // q ≤ 2⁵³, so exact
            double v = m * Math.Pow(2, -s); // 2⁻ˢ is exact from 2⁻¹⁰⁷⁴ up, and the product overflows only to ∞
            return negative ? -v : v;
        }

        private static readonly BigInteger Two53 = BigInteger.One << 53;

        // ⌊n·2ˢ / d⌋ with its remainder over the denominator used.
        private static BigInteger Quotient(BigInteger n, BigInteger d, int s, out BigInteger r, out BigInteger den)
        {
            if (s >= 0) n <<= s; else d <<= -s;
            den = d;
            return BigInteger.DivRem(n, d, out r);
        }

        private static int BitLength(BigInteger x)
        {
            byte[] bytes = x.ToByteArray(); // little-endian two's complement; x > 0, so a zero top byte (the sign) adds none
            int top = bytes.Length - 1;
            int bits = top * 8;
            for (int b = bytes[top]; b != 0; b >>= 1) bits++;
            return bits;
        }

        // value·num/den, multiplying first (as before, for ordinary values) unless that overflows: 9e307 °C is 1.62e308 °F,
        // but came back as ∞ through 8.1e308.
        private static double PerTurn(string unit) => unit == "deg" ? 360 : unit == "grad" ? 400 : 1;

        // value·num/den rounded once (num and den small whole numbers): the product is kept exactly as a pair (Dekker's
        // two-product, so no FMA is needed on netstandard2.0) and the quotient corrected by its remainder. Outside the
        // range where the split is exact it rounds the fraction itself: Ratio rounded twice there (and Convert's
        // decimal ratio did past 1e250, so 3.6995235694104446E+264 m was 3.699523569410445E+261 km, not …444E+261).
        private static double ExactRatio(double value, double num, double den)
        {
            double a = Math.Abs(value);
            // The split overflows past 1e250 once num reaches 2⁵³ (1.75e286 wk came back NaN in ns), so the range is
            // the one that leaves room for any whole ratio Convert passes.
            if (!(a > 1e-250 && a < 1e250))
            {
                if (a == 0 || double.IsNaN(a) || double.IsInfinity(a)) return Ratio(value, num, den);
                Exact(value, out BigInteger vn, out BigInteger vd);
                return Round(vn * new BigInteger(num), vd * new BigInteger(den));
            }
            var (p, pe) = TwoProduct(value, num);
            double q = p / den;
            var (t, te) = TwoProduct(q, den);
            return q + (((p - t) - te) + pe) / den;
        }

        private static (double Product, double Error) TwoProduct(double a, double b)
        {
            double p = a * b;
            double ca = 134217729.0 * a, ah = ca - (ca - a), al = a - ah;
            double cb = 134217729.0 * b, bh = cb - (cb - b), bl = b - bh;
            return (p, ((ah * bh - p) + ah * bl + al * bh) + al * bl);
        }

        private static double Ratio(double value, double num, double den)
        {
            double r = value * num / den;
            return double.IsInfinity(r) && !double.IsInfinity(value) ? value / den * num : r;
        }
    }
}
