// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace ToolBelt.Objects
{
    /// <summary>
    /// Small type-reflection helpers that the mapper, binder and comparer all lean on and that callers
    /// otherwise re-derive: friendly display names (including generic arguments, which the framework renders
    /// unreadably), a type's default value, nullable unwrapping, numeric detection, safe conversion with a
    /// fallback, and enumerating derived or attributed types in an assembly.
    /// </summary>
    public static class TypeUtils
    {
        private static readonly Dictionary<Type, string> Aliases = new Dictionary<Type, string>
        {
            [typeof(void)] = "void", [typeof(object)] = "object", [typeof(string)] = "string",
            [typeof(bool)] = "bool", [typeof(char)] = "char", [typeof(decimal)] = "decimal",
            [typeof(byte)] = "byte", [typeof(sbyte)] = "sbyte",
            [typeof(short)] = "short", [typeof(ushort)] = "ushort",
            [typeof(int)] = "int", [typeof(uint)] = "uint",
            [typeof(long)] = "long", [typeof(ulong)] = "ulong",
            [typeof(float)] = "float", [typeof(double)] = "double",
        };

        private static readonly HashSet<Type> NumericTypes = new HashSet<Type>
        {
            typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
            typeof(int), typeof(uint), typeof(long), typeof(ulong),
            typeof(float), typeof(double), typeof(decimal),
        };

        /// <summary>
        /// A readable type name, e.g. <c>Dictionary&lt;string, List&lt;int&gt;&gt;</c> or <c>int?</c>. A type nested
        /// thousands of generic levels deep throws <see cref="InsufficientExecutionStackException"/> (each level is a
        /// call; without the check, about 2,400 levels overflowed the stack and ended the process).
        /// </summary>
        public static string FriendlyName(Type type)
        {
            if (type is null) throw new ArgumentNullException(nameof(type));
            RuntimeHelpers.EnsureSufficientExecutionStack();

            Type? nullableUnderlying = Nullable.GetUnderlyingType(type);
            if (nullableUnderlying != null)
                return FriendlyName(nullableUnderlying) + "?";

            // Type.Name spelled these from the element's raw name: Int32*, List`1&.
            if (type.IsPointer) return FriendlyName(type.GetElementType()!) + "*";
            if (type.IsByRef) return FriendlyName(type.GetElementType()!) + "&";

            if (type.IsArray)
            {
                // C# writes the outermost rank first: int[][,] is a one-dimensional array of int[,].
                var suffix = new StringBuilder();
                Type element = type;
                while (element.IsArray)
                {
                    int rank = element.GetArrayRank();
                    // A multi-dimensional array of rank 1 (int[*], lower bounds allowed) is not int[]: C# has no syntax for
                    // it, so it is spelled as the runtime does.
                    if (rank == 1 && element != element.GetElementType()!.MakeArrayType()) suffix.Append("[*]");
                    else suffix.Append('[').Append(',', rank - 1).Append(']');
                    element = element.GetElementType()!;
                }
                return FriendlyName(element) + suffix;
            }

            if (Aliases.TryGetValue(type, out string? alias))
                return alias;

            if (type.IsGenericType)
            {
                // A type nested in a generic type carries its outer type's arguments first: Outer<int>.Inner<string> has
                // the arguments (int, string), and Outer<int>.Plain is "generic" with just (int).
                Type[] args = type.GetGenericArguments();
                var chain = new List<Type>();
                for (Type? t = type; t != null; t = t.IsNested ? t.DeclaringType : null) chain.Add(t);
                var sb = new StringBuilder();
                int used = 0;
                for (int c = chain.Count - 1; c >= 0; c--)
                {
                    Type part = chain[c];
                    int total = part.IsGenericType ? part.GetGenericArguments().Length : 0;
                    int own = Math.Max(0, total - used);
                    bool outerGeneric = c > 0 && total > 0;
                    if (c > 0 && !outerGeneric && sb.Length == 0) continue;   // non-generic outer types are omitted, as before
                    if (sb.Length > 0) sb.Append('.');
                    string name = part.Name;
                    int tick = name.IndexOf('`');
                    sb.Append(tick >= 0 ? name.Substring(0, tick) : name);
                    if (own > 0)
                    {
                        sb.Append('<');
                        for (int i = used; i < used + own; i++)
                        {
                            if (i > used) sb.Append(", ");
                            sb.Append(FriendlyName(args[i]));
                        }
                        sb.Append('>');
                    }
                    used += own;
                }
                return sb.ToString();
            }

            return type.Name;
        }

        /// <summary>
        /// The value of <c>default(T)</c> for a runtime <see cref="Type"/> (a struct's parameterless constructor is not run). Throws <see cref="ArgumentException"/> for a type
        /// that has no values (void, an open generic type, or a by-ref type) or whose default cannot be boxed (a by-ref-like
        /// struct such as <c>Span&lt;T&gt;</c>).
        /// </summary>
        public static object? DefaultValue(Type type)
        {
            if (type is null) throw new ArgumentNullException(nameof(type));
            if (type == typeof(void) || type.ContainsGenericParameters || type.IsByRef)
                throw new ArgumentException($"{type} has no default value.", nameof(type));
            if (IsByRefLike(type))
                throw new ArgumentException($"{type} is a by-ref-like type; its default cannot be boxed.", nameof(type));
            // default(T), not new T(): Activator ran a struct's explicit parameterless constructor (C# 10), so the
            // "default" of struct S { int X; S() { X = 42; } } had X = 42, and a constructor that threw escaped TryConvert.
            return type.IsValueType && Nullable.GetUnderlyingType(type) == null
                ? DefaultOfMethod.MakeGenericMethod(type).Invoke(null, null)
                : null;
        }

        private static readonly MethodInfo DefaultOfMethod = typeof(TypeUtils).GetMethod(nameof(DefaultOf), BindingFlags.NonPublic | BindingFlags.Static)!;

        private static object? DefaultOf<T>() => default(T);

        /// <summary>Returns the underlying type of a <see cref="Nullable{T}"/>, or the type itself.</summary>
        public static Type UnwrapNullable(Type type)
        {
            if (type is null) throw new ArgumentNullException(nameof(type));
            return Nullable.GetUnderlyingType(type) ?? type;
        }

        /// <summary>True if the type (or its nullable underlying type) is a numeric type.</summary>
        public static bool IsNumeric(Type type)
        {
            if (type is null) throw new ArgumentNullException(nameof(type));
            return NumericTypes.Contains(UnwrapNullable(type));
        }

        /// <summary>
        /// Attempts to convert <paramref name="value"/> to <paramref name="targetType"/>, with no exception on failure. Text
        /// parses with the invariant culture, including to Guid, TimeSpan, DateTimeOffset (text with no offset is UTC), Version
        /// and Uri, and those types (like any formattable value) convert to text. Text converts to DateTime or DateTimeOffset
        /// only if it writes out its year in three or more digits ("12:00" and "3/4" do not take today's date or year, and
        /// "3/4/26" is refused), and to double or float as the nearest value on every target framework. A number converts to an enum only if it fits the enum's underlying
        /// type, and text converts to a floating type only if it is in range (or is an infinity). Conversions do not lose
        /// information silently: a fractional number does not convert to an integer type (2.5 is not rounded to 2), a finite
        /// double beyond float's range does not become an infinity, a nonzero number (or text) does not underflow to zero,
        /// an integer converts to a floating type only if it is exactly representable (2^53 + 1 is not a double), a whole
        /// double or float converts to decimal as the integer it is exactly (1e23 is 99999999999999991611392, though its
        /// text is "1E+23") and a fraction only if its shortest round-trip text spells a decimal, and a decimal converts to
        /// double or float only if it converts back the same way (a whole decimal only if the floating value is exactly it,
        /// so 1e23m is refused, and a fraction only if it is the floating value's shortest text),
        /// a double or float converts to its shortest round-trip text, and a DateTime or DateTimeOffset to its round-trip
        /// "O" text. Text "-0" is negative zero on every target framework. Half (.NET 5 and later) converts to the other
        /// numeric types through double.
        /// </summary>
        public static bool TryConvert(object? value, Type targetType, out object? result)
        {
            if (targetType is null) throw new ArgumentNullException(nameof(targetType));
            Type underlying = UnwrapNullable(targetType);

            if (value is null)
            {
                result = null;
                return !targetType.IsValueType || Nullable.GetUnderlyingType(targetType) != null;
            }
            if (targetType.IsInstanceOfType(value))
            {
                result = value;
                return true;
            }

            // Half is not IConvertible, so ChangeType refused it; double holds every Half exactly.
            if (value.GetType().FullName == "System.Half" && underlying != typeof(string) && HalfToDouble(value) is double half)
                return TryConvert(half, targetType, out result);

            try
            {
                if (underlying.IsEnum)
                {
                    if (value is string s)
                    {
                        result = ParseEnum(underlying, s);
                        return true;
                    }
                    // Enum.ToObject reinterprets a double's bits on .NET 8 (1.0 became Sunday) and takes bool and char;
                    // only integers, and floating values that are whole numbers, convert.
                    if (!EnumNumber(value, out object? number)) return Fail(targetType, out result);
                    // Enum.ToObject wraps a number too wide for the enum (2^32 + 1 became Monday): range-check it first.
                    object fitted = Convert.ChangeType(number!, Enum.GetUnderlyingType(underlying), CultureInfo.InvariantCulture);
                    result = Enum.ToObject(underlying, fitted);
                    return true;
                }
                if (underlying == typeof(string) && (value is IFormattable || value is Uri || value is Version))
                {
                    // Guid, TimeSpan, Version and Uri are not IConvertible, so ChangeType failed for them.
                    // A date's default text dropped fractions of a second (and a DateTime's Kind).
                    result = value is double d ? RoundTrip(d) : value is float fl ? RoundTrip(fl)
                        : value is DateTime dt ? dt.ToString("O", CultureInfo.InvariantCulture)
                        : value is DateTimeOffset dto ? dto.ToString("O", CultureInfo.InvariantCulture)
                        : value is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : value.ToString();
                    return true;
                }
                if (underlying == typeof(decimal) && (value is double || value is float))
                {
                    // Convert.ToDecimal(double) rounds to 15 significant digits (0.1 + 0.2 became 0.3) and underflows to 0.
                    // A whole value is the integer it is exactly: its shortest text named another (2^31f became 2147483600m,
                    // which is not 2^31f), as a whole decimal must be the double exactly to convert the other way.
                    double xv = value is double dd ? dd : (float)value;
                    if (double.IsNaN(xv) || double.IsInfinity(xv)) return Fail(targetType, out result);
                    if (Math.Floor(xv) == xv && Math.Abs(xv) < 79228162514264337593543950336.0)
                    {
                        result = xv == 0 ? 0m : (decimal)new System.Numerics.BigInteger(xv);
                        return true;
                    }
                    string r = value is double ? RoundTrip(xv) : RoundTrip((float)value);
                    if (!decimal.TryParse(r, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal m)) return Fail(targetType, out result);
                    // Checked exactly: .NET Framework's parser can miss by an ulp.
                    int[] mb = decimal.GetBits(m);
                    var md = (new System.Numerics.BigInteger(unchecked((uint)mb[2])) << 64) | (new System.Numerics.BigInteger(unchecked((uint)mb[1])) << 32) | unchecked((uint)mb[0]);
                    if (md.IsZero || !RoundsTo(md, -((mb[3] >> 16) & 0xFF), Math.Abs(xv), single: value is float))
                        return Fail(targetType, out result);
                    result = m;
                    return true;
                }
                if (value is decimal dec && (underlying == typeof(double) || underlying == typeof(float)))
                {
                    // ChangeType rounded: 16777217m became 16777216f, though the int 16777217 is refused. As a double goes
                    // to decimal, a fraction must be spelled exactly by the floating value's shortest round-trip text; a whole
                    // number must be the floating value exactly, as an integer must (the shortest text of a float near
                    // -538396200 is -5.383962E+08, and 2^56 + 8 is a double whose shortest text names another number).
                    object f = underlying == typeof(double) ? (object)NearestDouble(dec) : (float)dec;
                    double fv = f is double fd ? fd : (float)f;
                    bool exact;
                    if (decimal.Truncate(dec) == dec)
                        exact = !double.IsInfinity(fv) && new System.Numerics.BigInteger(fv) == new System.Numerics.BigInteger(dec);
                    else
                        exact = decimal.TryParse(f is double ? RoundTrip(fv) : RoundTrip((float)f), NumberStyles.Float,
                                                 CultureInfo.InvariantCulture, out decimal back) && back == dec;
                    if (!exact) return Fail(targetType, out result);
                    result = f;
                    return true;
                }
                if (IsIntegral(underlying) && !IsWhole(value)) return Fail(targetType, out result);
                if (underlying == typeof(float) && value is double big && !double.IsInfinity(big) && !double.IsNaN(big)
                    && float.IsInfinity((float)big)) return Fail(targetType, out result);
                // 1e-50 became 0f.
                if (underlying == typeof(float) && value is double tiny && tiny != 0 && (float)tiny == 0) return Fail(targetType, out result);
                // And any other double whose float's shortest text does not name it: 0.123456789012 became 0.12345679f and
                // 16777217.0 16777216f, though the same values as long or decimal are refused. 0.1 and 1e30 convert, as
                // the decimals 0.1m and 1e28m do.
                if (underlying == typeof(float) && value is double narrow && !double.IsNaN(narrow) && !double.IsInfinity(narrow)
                    && (double)(float)narrow != narrow && !FloatNamesDouble((float)narrow, narrow))
                    return Fail(targetType, out result);
                // An enum is checked as its number: (LongEnum)(2^53 + 1) became 2^53.
                object numeric = value is Enum ? Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture) : value;
                if ((underlying == typeof(double) || underlying == typeof(float)) && !IntegerFits(numeric, underlying))
                    return Fail(targetType, out result);
                // ChangeType made every nonzero number true (2.5, 7 and NaN among them): only 0 and 1 name a bool.
                if (underlying == typeof(bool) && !(numeric is bool) && IsNumeric(numeric.GetType())
                    && !(numeric is double nd ? nd == 0 || nd == 1 : numeric is float nf ? nf == 0 || nf == 1
                         : Convert.ToDecimal(numeric, CultureInfo.InvariantCulture) is decimal nm && (nm == 0 || nm == 1)))
                    return Fail(targetType, out result);
                if (value is string str && ParseSpecial(str, underlying, out result)) return true;
                // A floating target parses without thousands separators: the invariant "1,5" was 15, not a failure.
                if (value is string text && (underlying == typeof(double) || underlying == typeof(float) || underlying == typeof(decimal)))
                {
                    // .NET Core reads a signed "-NaN" as NaN where .NET Framework refuses it: NaN on both.
                    string bare = text.Trim();
                    if (bare.Length > 0 && (bare[0] == '-' || bare[0] == '+')) bare = bare.Substring(1);
                    if (underlying != typeof(decimal) && string.Equals(bare, "NaN", StringComparison.OrdinalIgnoreCase))
                    {
                        result = underlying == typeof(double) ? (object)double.NaN : float.NaN;
                        return true;
                    }
                    // .NET Framework read only "Infinity" spelled so, .NET any case: any case on both.
                    if (underlying != typeof(decimal) && string.Equals(bare, "Infinity", StringComparison.OrdinalIgnoreCase))
                    {
                        bool minus = text.Trim().StartsWith("-", StringComparison.Ordinal);
                        result = underlying == typeof(double) ? (object)(minus ? double.NegativeInfinity : double.PositiveInfinity)
                            : minus ? float.NegativeInfinity : float.PositiveInfinity;
                        return true;
                    }
                    // .NET Framework's parsers are not correctly rounded (a float went through double, and some text near
                    // the range's ends overflowed or underflowed), so the same text gave other values there: the nearest
                    // value is found exactly from the digits, on every framework.
                    if (underlying != typeof(decimal) && Digits(text, out var sig, out long exp10, out bool negative))
                    {
                        double near = sig.IsZero ? 0 : Nearest(sig, exp10, underlying == typeof(float));
                        // "1e400" is past the range and "1e-400" underflows to zero: neither is the number the text names.
                        if (double.IsInfinity(near) || (near == 0 && !sig.IsZero)) return Fail(targetType, out result);
                        if (negative) near = -near;
                        result = underlying == typeof(double) ? (object)near : (float)near;
                        return true;
                    }
                    result = underlying == typeof(double) ? double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)
                        : underlying == typeof(float) ? float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)
                        : (object)decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                    // .NET Core parses an out-of-range "1e400" to infinity where .NET Framework throws: fail on both.
                    bool infinite = result is double dr ? double.IsInfinity(dr) : result is float fr && float.IsInfinity(fr);
                    if (infinite && text.IndexOf("Infinity", StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf('\u221E') < 0)
                        return Fail(targetType, out result);
                    bool zero = result is double d0 ? d0 == 0 : result is float f0 ? f0 == 0 : (decimal)result! == 0;
                    if (zero)
                    {
                        // "1e-400" underflowed to 0, which is not the number the text names.
                        if (NonzeroMantissa(text)) return Fail(targetType, out result);
                        // .NET Framework dropped the sign of "-0", so the text of -0.0 did not round-trip.
                        if (text.TrimStart().StartsWith("-", StringComparison.Ordinal))
                        {
                            if (underlying == typeof(double)) result = -0.0;
                            else if (underlying == typeof(float)) result = -0.0f;
                        }
                    }
                    return true;
                }
                result = Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
                return true;
            }
            // NotSupportedException: an IConvertible may refuse a conversion that way.
            catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException || ex is ArgumentException
                                       || ex is NotSupportedException)
            {
                return Fail(targetType, out result);
            }
        }

        // Reads invariant NumberStyles.Float text ([white][sign]digits[.digits][e[sign]digits][white]) as sig·10^exp10,
        // keeping 800 significant digits and a sticky 1 for any nonzero digit dropped (that decides a rounding as the
        // whole would: a double's midpoint has fewer than 800). False for any other text, which the framework parses.
        private static bool Digits(string text, out System.Numerics.BigInteger sig, out long exp10, out bool negative)
        {
            sig = System.Numerics.BigInteger.Zero;
            exp10 = 0;
            negative = false;
            int i = 0, n = text.Length;
            // Trailing NULs, then white space: the framework takes NULs only after everything else ("1 \0", not "1\0 ").
            while (n > 0 && text[n - 1] == '\0') n--;
            while (n > 0 && IsNumberWhite(text[n - 1])) n--;
            while (i < n && IsNumberWhite(text[i])) i++;
            if (i < n && (text[i] == '+' || text[i] == '-')) negative = text[i++] == '-';
            var kept = new StringBuilder();
            bool any = false, point = false, sticky = false;
            long shift = 0;
            for (; i < n; i++)
            {
                char c = text[i];
                if (c == '.' && !point) { point = true; continue; }
                if (c < '0' || c > '9') break;
                any = true;
                if (kept.Length == 0 && c == '0') { if (point) shift--; continue; }
                if (kept.Length < 800) { kept.Append(c); if (point) shift--; }
                else { if (c != '0') sticky = true; if (!point) shift++; }
            }
            if (!any) return false;
            if (i < n && (text[i] == 'e' || text[i] == 'E'))
            {
                i++;
                bool minus = false;
                if (i < n && (text[i] == '+' || text[i] == '-')) minus = text[i++] == '-';
                int start = i;
                long e = 0;
                for (; i < n && text[i] >= '0' && text[i] <= '9'; i++)
                    e = Math.Min(e * 10 + (text[i] - '0'), 1000000000000L);   // past 1e12 it overflows or underflows alike: the
                                                                              // digits' shift is under 2^31 (a 1e9 cap was not)
                if (i == start) return false;
                exp10 = minus ? -e : e;
            }
            if (i != n) return false;
            if (sticky) { kept.Append('1'); shift--; }
            if (kept.Length > 0) sig = System.Numerics.BigInteger.Parse(kept.ToString(), CultureInfo.InvariantCulture);
            exp10 += shift;
            return true;
        }

        // The white space NumberStyles.AllowLeadingWhite and AllowTrailingWhite take.
        private static bool IsNumberWhite(char c) => c == ' ' || (c >= '\t' && c <= '\r');

        // The double (or, if single, the float, held exactly as a double) nearest sig·10^exp10 (sig positive), ties to
        // even, found exactly: infinity past the range and zero below half the smallest subnormal.
        private static double Nearest(System.Numerics.BigInteger sig, long exp10, bool single)
        {
            int bits = single ? 24 : 53, minE = single ? -149 : -1074, maxBiased = single ? 255 : 2047;
            long digits = sig.ToString(CultureInfo.InvariantCulture).Length;
            if (exp10 + digits > 400) return double.PositiveInfinity;
            if (exp10 + digits < -400) return 0;
            System.Numerics.BigInteger num = sig, den = System.Numerics.BigInteger.One;
            if (exp10 >= 0) num *= System.Numerics.BigInteger.Pow(10, (int)exp10); else den = System.Numerics.BigInteger.Pow(10, (int)-exp10);
            // value = num/den = q·2^e with q of the given bits (fewer below the normal range), rounded half to even.
            int e = Math.Max(BitLength(num) - BitLength(den) - bits, minE);
            var q = Divide(num, den, e, out System.Numerics.BigInteger rem, out System.Numerics.BigInteger d);
            if (q >= System.Numerics.BigInteger.One << bits) { e++; q = Divide(num, den, e, out rem, out d); }
            else if (e > minE && q < System.Numerics.BigInteger.One << (bits - 1)) { e--; q = Divide(num, den, e, out rem, out d); }
            int half = (rem * 2).CompareTo(d);
            if (half > 0 || (half == 0 && !q.IsEven)) q++;
            if (q == System.Numerics.BigInteger.One << bits) { q >>= 1; e++; }
            long m = (long)q;
            long biased = m < 1L << (bits - 1) ? 0 : e - minE + 1;
            if (biased >= maxBiased) return double.PositiveInfinity;
            if (single)
                return BitConverter.ToSingle(BitConverter.GetBytes((int)((biased << 23) | (m & 0x7FFFFF))), 0);
            return BitConverter.Int64BitsToDouble((biased << 52) | (m & 0xFFFFFFFFFFFFFL));
        }

        // floor(num / (den·2^e)), with its remainder and divisor.
        private static System.Numerics.BigInteger Divide(System.Numerics.BigInteger num, System.Numerics.BigInteger den, int e,
            out System.Numerics.BigInteger rem, out System.Numerics.BigInteger d)
        {
            if (e < 0) num <<= -e; else den <<= e;
            d = den;
            return System.Numerics.BigInteger.DivRem(num, den, out rem);
        }

        // The number of bits in a positive v.
        private static int BitLength(System.Numerics.BigInteger v)
        {
            byte[] b = v.ToByteArray();
            int top = b.Length - 1;
            while (top > 0 && b[top] == 0) top--;
            int n = top * 8;
            for (int x = b[top]; x != 0; x >>= 1) n++;
            return n;
        }

        // Whether the digits before any exponent include a nonzero one.
        private static bool NonzeroMantissa(string text)
        {
            foreach (char c in text)
            {
                if (c == 'e' || c == 'E') break;
                if (c >= '1' && c <= '9') return true;
            }
            return false;
        }

        // An integer converts to double or float only if the floating value is exactly that integer: 2^53 + 1 became
        // 2^53. The floating value is checked through double, which holds every float exactly.
        private static bool IntegerFits(object value, Type target)
        {
            const double TwoTo63 = 9223372036854775808.0, TwoTo64 = 18446744073709551616.0;
            switch (value)
            {
                case long l:
                {
                    double r = target == typeof(float) ? (float)l : (double)l;
                    return r < TwoTo63 && (long)r == l;
                }
                case ulong u:
                {
                    double r = target == typeof(float) ? (float)u : (double)u;
                    return r < TwoTo64 && (ulong)r == u;
                }
                case int i:
                {
                    double r = (float)i;
                    return target == typeof(double) || (r < 2147483648.0 && (int)r == i);
                }
                case uint ui:
                {
                    double r = (float)ui;
                    return target == typeof(double) || (r < 4294967296.0 && (uint)r == ui);
                }
                default: return true;
            }
        }

        // System.Half's explicit conversion to double, by reflection (Half is not in netstandard2.0).
        private static object? HalfToDouble(object half)
        {
            foreach (MethodInfo m in half.GetType().GetMethods(BindingFlags.Public | BindingFlags.Static))
                if (m.Name == "op_Explicit" && m.ReturnType == typeof(double) && m.GetParameters().Length == 1
                    && m.GetParameters()[0].ParameterType == half.GetType())
                    return m.Invoke(null, new[] { half });
            return null;
        }

        // .NET Framework's default and even "R" formats can drop a digit; fall back to all the digits when they do.
        // The shortest text that reads back as the value, the nearest such on a tie of lengths, found exactly with
        // BigInteger and spelled as .NET's "R" spells it. .NET Framework's "R" is not the shortest (double.Epsilon was
        // "4.94065645841247E-324", float.MaxValue "3.40282347E+38"), so the same value converted to different text and
        // different decimals there.
        private static string RoundTrip(double d) => Shortest(d, single: false);

        private static string RoundTrip(float f) => Shortest(f, single: true);

        private static string Shortest(double x, bool single)
        {
            var inv = CultureInfo.InvariantCulture;
            if (double.IsNaN(x) || double.IsInfinity(x)) return x.ToString(inv);
            if (x == 0) return double.IsNegativeInfinity(1 / x) ? "-0" : "0";
            double ax = Math.Abs(x);
            long bits = BitConverter.DoubleToInt64Bits(ax);
            int be = (int)((bits >> 52) & 0x7FF);
            var mant = new System.Numerics.BigInteger(be == 0 ? bits & 0xFFFFFFFFFFFFFL : (bits & 0xFFFFFFFFFFFFFL) | (1L << 52));
            int e2 = be == 0 ? -1074 : be - 1075;
            // ax = mant·2^e2 = num / den.
            System.Numerics.BigInteger num = e2 >= 0 ? mant << e2 : mant, den = e2 >= 0 ? System.Numerics.BigInteger.One : System.Numerics.BigInteger.One << -e2;
            int k = (int)Math.Floor(Math.Log10(ax));
            if (Compare(num, den, k) < 0) k--;
            else if (Compare(num, den, k + 1) >= 0) k++;
            for (int p = 1; p <= (single ? 9 : 17); p++)
            {
                int exp = k - p + 1;
                // q = ax / 10^exp, split into its floor and the remainder.
                System.Numerics.BigInteger n = num, dd = den;
                if (exp >= 0) dd *= System.Numerics.BigInteger.Pow(10, exp); else n *= System.Numerics.BigInteger.Pow(10, -exp);
                var q = System.Numerics.BigInteger.DivRem(n, dd, out System.Numerics.BigInteger rem);
                int half = (rem * 2).CompareTo(dd);
                var lo = q; var hi = q + 1;
                System.Numerics.BigInteger[] order = half > 0 ? new[] { hi, lo } : half < 0 ? new[] { lo, hi } : lo.IsEven ? new[] { lo, hi } : new[] { hi, lo };
                foreach (var c in order)
                    if (!c.IsZero && RoundsTo(c, exp, ax, single))
                        return Spell(c, exp, x < 0, single);
            }
            return x.ToString(single ? "G9" : "G17", inv);
        }

        // The sign of num/den − 10^k.
        private static int Compare(System.Numerics.BigInteger num, System.Numerics.BigInteger den, int k) =>
            k >= 0 ? num.CompareTo(den * System.Numerics.BigInteger.Pow(10, k)) : (num * System.Numerics.BigInteger.Pow(10, -k)).CompareTo(den);

        // digits·10^exp as "R" spells it: plain from 0.0001 up to 17 places before the point for a double and 9 for a float (more if the digits fill them).
        private static string Spell(System.Numerics.BigInteger digits, int exp, bool negative, bool single)
        {
            var inv = CultureInfo.InvariantCulture;
            string s = digits.ToString(inv).TrimEnd('0');
            exp += digits.ToString(inv).Length - s.Length;
            int lead = exp + s.Length - 1;
            string text;
            if (lead >= Math.Max(s.Length, single ? 9 : 17) || lead < -4)
                text = s.Substring(0, 1) + (s.Length > 1 ? "." + s.Substring(1) : "") + "E" + (lead < 0 ? "-" : "+") + Math.Abs(lead).ToString("00", inv);
            else if (exp >= 0) text = s + new string('0', exp);
            else if (lead >= 0) text = s.Substring(0, lead + 1) + "." + s.Substring(lead + 1);
            else text = "0." + new string('0', -lead - 1) + s;
            return negative ? "-" + text : text;
        }

        // The double nearest dec. The (double) cast is not correctly rounded (139017551150303m became 139017551150303.02),
        // and .NET Framework's parser can miss by an ulp, so the parsed value is checked exactly and stepped if it misses.
        private static double NearestDouble(decimal dec)
        {
            double d = double.Parse(dec.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
            if (dec == 0) return d;
            int[] bits = decimal.GetBits(dec);
            var digits = (new System.Numerics.BigInteger(unchecked((uint)bits[2])) << 64) | (new System.Numerics.BigInteger(unchecked((uint)bits[1])) << 32) | unchecked((uint)bits[0]);
            int exp = -((bits[3] >> 16) & 0xFF);
            long b = BitConverter.DoubleToInt64Bits(Math.Abs(d));
            for (int step = 0; step <= 4; step++)
                foreach (long c in new[] { b + step, b - step })
                    if (c > 0 && RoundsTo(digits, exp, BitConverter.Int64BitsToDouble(c), single: false))
                        return dec < 0 ? -BitConverter.Int64BitsToDouble(c) : BitConverter.Int64BitsToDouble(c);
            return d;
        }

        // True if the shortest decimal that reads back as f also reads back as d. Found exactly with BigInteger, so every
        // framework agrees: .NET Framework's float "R" can give nine digits where eight do.
        private static bool FloatNamesDouble(float f, double d)
        {
            if (f == 0 || float.IsInfinity(f) || float.IsNaN(f)) return false;
            var inv = CultureInfo.InvariantCulture;
            float af = Math.Abs(f);
            for (int p = 1; p <= 9; p++)
            {
                string s = af.ToString("E" + (p - 1).ToString(inv), inv);
                int ePos = s.IndexOf('E');
                var digits = System.Numerics.BigInteger.Parse(s.Substring(0, ePos).Replace(".", ""), inv);
                int exp = int.Parse(s.Substring(ePos + 1), NumberStyles.AllowLeadingSign, inv) - (p - 1);
                if (RoundsTo(digits, exp, af, single: true)) return RoundsTo(digits, exp, Math.Abs(d), single: false);
            }
            return false;
        }

        // True if digits·10^exp (positive) rounds to the positive finite x as a float (single) or a double: it lies within
        // half an ulp of x, and on the boundary only if x's mantissa is even.
        private static bool RoundsTo(System.Numerics.BigInteger digits, int exp, double x, bool single)
        {
            long m;
            int e2, be;
            if (single)
            {
                int b = BitConverter.ToInt32(BitConverter.GetBytes((float)x), 0);
                be = (b >> 23) & 0xFF;
                m = b & 0x7FFFFF;
                if (be == 0) e2 = -149; else { m |= 1L << 23; e2 = be - 150; }
            }
            else
            {
                long b = BitConverter.DoubleToInt64Bits(x);
                be = (int)((b >> 52) & 0x7FF);
                m = b & 0xFFFFFFFFFFFFFL;
                if (be == 0) e2 = -1074; else { m |= 1L << 52; e2 = be - 1075; }
            }
            // x = m·2^e2. The midpoints to its neighbours are (2m ± 1)·2^(e2 − 1), or (4m − 1)·2^(e2 − 2) below a power of
            // two, where the spacing halves.
            bool narrowBelow = be > 1 && m == (single ? 1L << 23 : 1L << 52);
            var mm = new System.Numerics.BigInteger(m);
            int up = Compare(digits, exp, 2 * mm + 1, e2 - 1);
            int down = narrowBelow ? Compare(digits, exp, 4 * mm - 1, e2 - 2) : Compare(digits, exp, 2 * mm - 1, e2 - 1);
            bool even = (m & 1) == 0;
            return (up < 0 || (up == 0 && even)) && (down > 0 || (down == 0 && even));
        }

        // The sign of digits·10^exp − v·2^shift.
        private static int Compare(System.Numerics.BigInteger digits, int exp, System.Numerics.BigInteger v, int shift)
        {
            System.Numerics.BigInteger a = digits, b = v;
            if (exp >= 0) a *= System.Numerics.BigInteger.Pow(10, exp); else b *= System.Numerics.BigInteger.Pow(10, -exp);
            if (shift >= 0) b <<= shift; else a <<= -shift;
            return a.CompareTo(b);
        }

        private static bool IsIntegral(Type t)
            => t == typeof(sbyte) || t == typeof(byte) || t == typeof(short) || t == typeof(ushort) || t == typeof(int)
               || t == typeof(uint) || t == typeof(long) || t == typeof(ulong) || t == typeof(char);

        // False for a fractional (or non-finite) double, float or decimal; true for anything else.
        private static bool IsWhole(object value) => value switch
        {
            double d => Math.Floor(d) == d && !double.IsInfinity(d),
            float f => Math.Floor(f) == f && !float.IsInfinity(f),
            decimal m => decimal.Truncate(m) == m,
            _ => true,
        };

        // The failure result: the type's default, or null for a type that has none (void, open generic, by-ref), which
        // made DefaultValue throw out of a method that promises not to.
        private static bool Fail(Type targetType, out object? result)
        {
            result = targetType == typeof(void) || targetType.ContainsGenericParameters || targetType.IsByRef || targetType.IsPointer
                || IsByRefLike(targetType)
                ? null
                : DefaultValue(targetType);
            return false;
        }

        // Span<T> and other ref structs: Activator cannot create one, and no value of one can be boxed.
        private static bool IsByRefLike(Type type)
        {
            if (!type.IsValueType) return false;
            // .NET Framework does not mark its own by-ref-like types with the attribute.
            if (type == typeof(TypedReference) || type.FullName == "System.ArgIterator" || type.FullName == "System.RuntimeArgumentHandle") return true;
            foreach (object a in type.GetCustomAttributes(false))
                if (a.GetType().FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute") return true;
            return false;
        }

        // Text to the common value types ChangeType does not parse (it has no IConvertible route to them).
        private static bool ParseSpecial(string text, Type type, out object? result)
        {
            result = null;
            if (type == typeof(Guid)) result = Guid.Parse(text);
            // ChangeType parsed "...Z" and "+05:00" text as local time (Kind Local, shifted by the machine's zone), so a
            // DateTime's own "O" text did not convert back to it.
            else if (type == typeof(DateTime))
            {
                var dt = DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                if (!WritesYear(text, dt)) throw new FormatException("The text does not write out its year.");
                result = dt;
            }
            else if (type == typeof(TimeSpan)) result = TimeSpan.Parse(text, CultureInfo.InvariantCulture);
            // Text with no offset took the machine's own, so the same text gave a different instant on each machine.
            else if (type == typeof(DateTimeOffset))
            {
                var dto = DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                if (!WritesYear(text, dto.DateTime)) throw new FormatException("The text does not write out its year.");
                result = dto;
            }
            else if (type == typeof(Version)) result = Version.Parse(text);
            else if (type == typeof(Uri)) result = new Uri(text, UriKind.RelativeOrAbsolute);
            return result != null;
        }

        // Whether the text writes out the year it was read as (a run of digits of that value). The parsers fill a missing date or
        // year from the machine's clock ("12:00" was today, "3/4" and "1.5" this year), so the same text named another
        // day on each run; and "3/26" read as this year cannot be told from "3/4/26" by its digits, so a two-digit year is
        // refused too. The year is the text's own clock time's (an offset's text read as a DateTime moved to local time);
        // the digits of a fraction of a second ("10:00:00.2026") do not count.
        private static bool WritesYear(string text, DateTime parsed)
        {
            int year = DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var own)
                ? own.Year : parsed.Year;
            for (int i = 0; i < text.Length;)
            {
                if (text[i] < '0' || text[i] > '9') { i++; continue; }
                int start = i;
                long value = 0;
                for (; i < text.Length && text[i] >= '0' && text[i] <= '9'; i++)
                    value = Math.Min(value * 10 + (text[i] - '0'), 100000);
                if (value != year) continue;
                // A fraction: digits after "ss." or "ss,", where ss follows a ':'.
                int j = start - 2;
                while (j >= 0 && text[j] >= '0' && text[j] <= '9') j--;
                bool fraction = start >= 2 && (text[start - 1] == '.' || text[start - 1] == ',') && j < start - 2 && j >= 0 && text[j] == ':';
                if (!fraction) return true;
            }
            return false;
        }

        // An exact name first, then ignoring case: with names A and a, ignoring case alone turned "a" into A.
        private static object ParseEnum(Type type, string text)
        {
            try { return Enum.Parse(type, text, ignoreCase: false); }
            catch (ArgumentException) { return Enum.Parse(type, text, ignoreCase: true); }
        }

        private static bool EnumNumber(object value, out object? number)
        {
            number = null;
            switch (value)
            {
                case Enum _:
                case sbyte _: case byte _: case short _: case ushort _:
                case int _: case uint _: case long _: case ulong _:
                    number = value;
                    return true;
                case float f:
                    return WholeLong(f, out number);
                case double d:
                    return WholeLong(d, out number);
                case decimal m:
                    // Up to ulong.MaxValue: a ulong-backed enum's upper half was refused.
                    if (decimal.Truncate(m) != m || m < long.MinValue || m > ulong.MaxValue) return false;
                    number = m > long.MaxValue ? (object)decimal.ToUInt64(m) : decimal.ToInt64(m);
                    return true;
                default:
                    return false;
            }
        }

        private static bool WholeLong(double d, out object? number)
        {
            number = null;
            // −2^63 ≤ d < 2^64, a whole number (NaN fails both tests); from 2^63 a ulong, for a ulong-backed enum.
            if (!(d >= -9223372036854775808.0 && d < 18446744073709551616.0) || Math.Floor(d) != d) return false;
            number = d < 9223372036854775808.0 ? (object)(long)d : (ulong)d;
            return true;
        }

        /// <summary>Converts if possible, otherwise returns <paramref name="fallback"/>.</summary>
        public static object? ConvertOrDefault(object? value, Type targetType, object? fallback = null)
            => TryConvert(value, targetType, out object? result) ? result : fallback;

        /// <summary>Concrete, non-abstract, closed (not open generic) types in the assembly assignable to <paramref name="baseType"/>.</summary>
        public static IReadOnlyList<Type> GetDerivedTypes(Type baseType, Assembly assembly)
        {
            if (baseType is null) throw new ArgumentNullException(nameof(baseType));
            if (assembly is null) throw new ArgumentNullException(nameof(assembly));
            var result = new List<Type>();
            foreach (Type t in SafeGetTypes(assembly))
                if (t != baseType && !t.IsAbstract && !t.IsInterface && !t.ContainsGenericParameters && baseType.IsAssignableFrom(t))
                    result.Add(t);
            return result;
        }

        /// <summary>Types in the assembly decorated with <typeparamref name="TAttribute"/>.</summary>
        public static IReadOnlyList<Type> GetTypesWithAttribute<TAttribute>(Assembly assembly) where TAttribute : Attribute
        {
            if (assembly is null) throw new ArgumentNullException(nameof(assembly));
            var result = new List<Type>();
            foreach (Type t in SafeGetTypes(assembly))
                // IsDefined: GetCustomAttribute throws AmbiguousMatchException for an attribute applied twice (AllowMultiple).
                if (t.IsDefined(typeof(TAttribute), inherit: true))
                    result.Add(t);
            return result;
        }

        private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex)
            {
                var loaded = new List<Type>();
                foreach (Type? t in ex.Types)
                    if (t != null) loaded.Add(t);
                return loaded;
            }
        }
    }
}
