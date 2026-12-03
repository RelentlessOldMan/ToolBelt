// ToolBelt.Windows drop-in — Windows-only (net8.0-windows), self-contained (Microsoft.Win32 registry, advapi32).
using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Win32;

namespace ToolBelt.Windows
{
    /// <summary>
    /// Convenience read/write/delete helpers over the Windows registry, taking a <see cref="RegistryHive"/>
    /// plus a subkey path so callers don't juggle base keys and <c>IDisposable</c> handles. Reads return a
    /// default when the key or value is missing; writes create the subkey as needed. Uses the default
    /// registry view (the process's native 32/64-bit view). A subkey path may start with a backslash (it is ignored).
    /// Reads return a REG_EXPAND_SZ value with its environment variables expanded, as <c>RegistryKey</c> does.
    /// </summary>
    public static class RegistryUtils
    {
        /// <summary>
        /// Reads a value, converting it to <typeparamref name="T"/> (strings parse culture-invariantly; a DWORD or QWORD
        /// converts as the unsigned number it is, so DWORD 0x80000000 reads as 2147483648 into <c>uint</c>, <c>long</c> or
        /// <c>double</c>; a type too narrow for that number, such as <c>short</c>, <c>int</c> or an enum backed by one,
        /// reads the stored bits as signed, so a negative one written through <see cref="SetValue"/> reads back).
        /// Nullable and enum targets work (an enum from its name or number); a <c>bool</c> reads a string "1" or "0" as well
        /// as "True" or "False", and a number as nonzero or zero. Returns
        /// <paramref name="defaultValue"/> if absent, not convertible, or the key cannot be read.
        /// </summary>
        public static T? GetValue<T>(RegistryHive hive, string subKey, string name, T? defaultValue = default)
        {
            object? raw = GetValue(hive, subKey, name, null);
            if (raw is null) return defaultValue;
            if (raw is T typed) return typed;
            Type target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            try
            {
                if (target.IsEnum && (raw is int || raw is long))
                {
                    // An enum as wide as the stored value takes its bits as they are: widened first, DWORD 0x80000001 overflowed
                    // an int-backed enum and read as the default.
                    Type underlying = Enum.GetUnderlyingType(target);
                    if ((raw is int && (underlying == typeof(int) || underlying == typeof(uint)))
                        || (raw is long && (underlying == typeof(long) || underlying == typeof(ulong))))
                        return (T)Enum.ToObject(target, raw);
                }
                // .NET returns REG_DWORD as int and REG_QWORD as long. They are unsigned: widen them first, or the high bit
                // read as negative and failed (or went negative) for every wider or floating-point target.
                object stored = raw;
                if (raw is int dword) raw = (long)unchecked((uint)dword);
                else if (raw is long qword && qword < 0) raw = unchecked((ulong)qword);
                try { return ConvertTo(raw); }
                // A target too narrow for the unsigned number reads the bits as signed: a negative short, or an int as a
                // QWORD, that SetValue stored by its bits overflowed and read back as the default.
                catch (OverflowException) when (!ReferenceEquals(stored, raw)) { return ConvertTo(stored); }
            }
            catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException || ex is ArgumentException)
            {
                return defaultValue;
            }

            // Exact case first, then case-insensitively, name by name: Enum.Parse ignoring case read "a" as A where the enum
            // has both, and flags "X, x" as X alone. Text typed in another case still reads.
            static object ParseEnum(Type target, string text)
            {
                if (Enum.TryParse(target, text, false, out object? exact)) return exact!;
                if (text.IndexOf(',') < 0) return Enum.Parse(target, text, ignoreCase: true);
                bool signed = Type.GetTypeCode(Enum.GetUnderlyingType(target)) is TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64;
                ulong bits = 0;
                foreach (string part in text.Split(','))
                {
                    string name = part.Trim();
                    object one = Enum.TryParse(target, name, false, out object? e) ? e! : Enum.Parse(target, name, ignoreCase: true);
                    bits |= signed ? unchecked((ulong)System.Convert.ToInt64(one, CultureInfo.InvariantCulture)) : System.Convert.ToUInt64(one, CultureInfo.InvariantCulture);
                }
                return Enum.ToObject(target, bits);
            }

            T? ConvertTo(object raw)
            {
                if (target.IsEnum)
                {
                    object value = raw is string text
                        ? ParseEnum(target, text.Trim())
                        : Enum.ToObject(target, System.Convert.ChangeType(raw, Enum.GetUnderlyingType(target), CultureInfo.InvariantCulture)!);
                    return (T)value;
                }
                // ChangeType only parses "True"/"False", but flags stored as text are mostly "1"/"0".
                if (target == typeof(bool) && raw is string flag)
                {
                    string t = flag.Trim();
                    if (t == "1") return (T)(object)true;
                    if (t == "0") return (T)(object)false;
                }
                // Text SetValue wrote: ChangeType can't make a Guid, TimeSpan, DateTimeOffset, Half, Int128, BigInteger or
                // DateOnly at all (each read back as the default), and read a DateTime without its kind.
                if (raw is string s && TryParseText(s, target, out object? parsed)) return (T)parsed!;
                // Without group separators: ChangeType's float styles take a ',' anywhere, so "1,5" (1.5 as SetValue wrote it
                // under de-DE before it wrote invariantly) read as 15, where an integer type refuses it.
                if (raw is string f && (target == typeof(double) || target == typeof(float) || target == typeof(decimal)))
                    return (T)(target == typeof(double) ? double.Parse(f, NumberStyles.Float, CultureInfo.InvariantCulture)
                        : target == typeof(float) ? float.Parse(f, NumberStyles.Float, CultureInfo.InvariantCulture)
                        : (object)decimal.Parse(f, NumberStyles.Float, CultureInfo.InvariantCulture));
                // A word read into a number type that is not IConvertible (Int128, UInt128, BigInteger, nint, nuint, Half):
                // ChangeType threw and it read as the default, though SetValue stores these by their bits. Its invariant
                // text parses. Only those: any other type with a Parse read DWORD 5 as 5 days, or as IP address 0.0.0.5.
                if ((raw is long || raw is ulong || raw is int) && IsWideNumber(target)
                    && TryParseText(((IFormattable)raw).ToString(null, CultureInfo.InvariantCulture), target, out object? wide))
                {
                    // Half.Parse gives ∞ for a number past its range where the others throw, so a negative word stored by
                    // its bits read as +∞: that is the overflow that sends it to the signed reading.
                    if (wide is Half h && Half.IsInfinity(h)) throw new OverflowException();
                    return (T)wide!;
                }
                // ChangeType rejects Nullable<T> targets, so convert to the underlying type (boxing it is a boxed T?).
                return (T)System.Convert.ChangeType(raw, target, CultureInfo.InvariantCulture);
            }
        }

        private static bool IsWideNumber(Type t)
            => t == typeof(Int128) || t == typeof(UInt128) || t == typeof(System.Numerics.BigInteger)
            || t == typeof(IntPtr) || t == typeof(UIntPtr) || t == typeof(Half);

        // A date keeps its kind or offset ("O" is how SetValue writes one); any other type that is not IConvertible but has
        // a Parse(string, IFormatProvider) (Guid, TimeSpan, Half, Int128, BigInteger, DateOnly, TimeOnly) parses
        // invariantly. Its FormatException or OverflowException surfaces as itself, so a bad value reads as the default.
        private static bool TryParseText(string s, Type target, out object? value)
        {
            value = null;
            if (target == typeof(DateTime)) { value = DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind); return true; }
            if (target == typeof(DateTimeOffset)) { value = DateTimeOffset.Parse(s, CultureInfo.InvariantCulture); return true; }
            if (typeof(IConvertible).IsAssignableFrom(target)) return false;
            // SetValue writes a Complex as "<1; 2>", which Complex.Parse refuses (OverflowException), so it read back as the
            // default.
            if (target == typeof(System.Numerics.Complex) && s.TrimStart().StartsWith("<", StringComparison.Ordinal))
            {
                string t = s.Trim();
                int semi = t.IndexOf(';');
                if (semi < 0 || !t.EndsWith(">", StringComparison.Ordinal)) throw new FormatException("Not a complex number.");
                value = new System.Numerics.Complex(
                    double.Parse(t.Substring(1, semi - 1), NumberStyles.Float, CultureInfo.InvariantCulture),
                    double.Parse(t.Substring(semi + 1, t.Length - semi - 2), NumberStyles.Float, CultureInfo.InvariantCulture));
                return true;
            }
            // BigInteger.Parse is quadratic: a 4-million-digit value (8 MB, which the registry holds) took 35 s to read.
            if (target == typeof(System.Numerics.BigInteger) && TryParseLongInteger(s, out System.Numerics.BigInteger big)) { value = big; return true; }
            // Half.Parse with a provider allows group separators: "1,5" read as 15.
            if (target == typeof(Half)) { value = Half.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture); return true; }
            // A Uri has no Parse at all, and read back as the default.
            if (target == typeof(Uri)) { value = Uri.TryCreate(s, UriKind.RelativeOrAbsolute, out Uri? uri) ? uri : throw new FormatException("Not a URI."); return true; }
            System.Reflection.MethodInfo? parse = target.GetMethod("Parse", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                null, new[] { typeof(string), typeof(IFormatProvider) }, null);
            // Version and IPAddress have only Parse(string), and read back as the default; their text has no culture.
            bool withProvider = parse != null && parse.ReturnType == target;
            if (!withProvider)
                parse = target.GetMethod("Parse", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                    null, new[] { typeof(string) }, null);
            if (parse is null || parse.ReturnType != target) return false;
            try { value = parse.Invoke(null, withProvider ? new object[] { s, CultureInfo.InvariantCulture } : new object[] { s }); return true; }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        // Long plain decimal text (white space, a sign, digits: what BigInteger.Parse takes invariantly) by halves, so the
        // multiplications do the work; anything shorter or else goes to BigInteger.Parse. 10^k is built as 5^k shifted, but
        // multiplied whole: .NET's fast multiply needs operands of like size, and multiplying by 5^k then shifting was six
        // times slower. 4 million digits: 31 s down to 5 s; the rest is .NET's multiply.
        private static bool TryParseLongInteger(string s, out System.Numerics.BigInteger value)
        {
            value = default;
            const int Short = 2000;
            if (s.Length <= Short) return false;
            int start = 0, end = s.Length;
            static bool Space(char c) => c == ' ' || (c >= '\t' && c <= '\r');
            // Trailing NULs first, as BigInteger.Parse takes them (registry text often ends in one): "digits\0" went to the
            // quadratic Parse.
            while (end > start && s[end - 1] == '\0') end--;
            while (start < end && Space(s[start])) start++;
            while (end > start && Space(s[end - 1])) end--;
            bool negative = start < end && s[start] == '-';
            if (start < end && (s[start] == '-' || s[start] == '+')) start++;
            if (end - start <= Short) return false;
            for (int i = start; i < end; i++) if (s[i] < '0' || s[i] > '9') return false;
            var powers = new Dictionary<int, System.Numerics.BigInteger>();
            System.Numerics.BigInteger Digits(int from, int count)
            {
                if (count <= Short) return System.Numerics.BigInteger.Parse(s.AsSpan(from, count), NumberStyles.None, CultureInfo.InvariantCulture);
                int low = count / 2;
                if (!powers.TryGetValue(low, out System.Numerics.BigInteger p)) powers[low] = p = System.Numerics.BigInteger.Pow(5, low) << low;
                return Digits(from, count - low) * p + Digits(from + count - low, low);
            }
            value = Digits(start, end - start);
            if (negative) value = -value;
            return true;
        }

        /// <summary>Reads a raw value, or <paramref name="defaultValue"/> if the key/value is absent or the key cannot be read.</summary>
        public static object? GetValue(RegistryHive hive, string subKey, string name, object? defaultValue = null)
        {
            if (subKey is null) throw new ArgumentNullException(nameof(subKey));
            subKey = subKey.TrimStart('\\');   // a leading backslash read as absent but failed to write
            if (name is null) throw new ArgumentNullException(nameof(name));
            using RegistryKey baseKey = OpenBase(hive);
            if (name.IndexOf('\0') >= 0) return defaultValue;   // no value has such a name; Win32 read the name up to the NUL
            using RegistryKey? key = OpenForRead(baseKey, subKey, out _);
            return key?.GetValue(name, defaultValue) ?? defaultValue;
        }

        // Opens a subkey for reading; a key that exists but this account may not read (HKLM\SECURITY, other users' hives)
        // threw SecurityException out of every read helper. It reads as null, with denied telling the two cases apart. A
        // path no key can have (a segment over 255 characters) reads as absent too: it threw naming "name".
        // A NUL reads as absent too: Win32 ends the path there, so "a\0b" opened "a".
        private static RegistryKey? OpenForRead(RegistryKey baseKey, string subKey, out bool denied)
        {
            denied = false;
            // An empty path is the hive itself. OpenSubKey("") opens it for every hive but PerformanceData, whose values
            // all read as absent. The caller disposes both keys, and disposing one twice does nothing.
            if (subKey.Length == 0) return baseKey;
            if (subKey.IndexOf('\0') >= 0) return null;
            try { return OpenPath(baseKey, subKey, writable: false); }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException)
            {
                denied = true;
                return null;
            }
            catch (ArgumentException) { return null; }
        }

        // Win32 opens at most 32 levels in one call (the tree goes to 512), so a key deeper than that read as absent and
        // could not be deleted: a longer path is opened a few levels at a time.
        private const int LevelsPerOpen = 16;

        private static string[] Parts(string subKey) => subKey.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);

        private static RegistryKey? OpenPath(RegistryKey baseKey, string subKey, bool writable)
        {
            string[] parts = Parts(subKey);
            if (parts.Length <= LevelsPerOpen) return baseKey.OpenSubKey(subKey, writable);
            RegistryKey? key = null;
            for (int i = 0; i < parts.Length; i += LevelsPerOpen)
            {
                int n = Math.Min(LevelsPerOpen, parts.Length - i);
                string path = string.Join("\\", parts, i, n);
                RegistryKey? next;
                // A key on the way is opened with whatever rights it grants, as one Win32 open of the whole path checks only
                // the last key: opened for reading, a key that denied it made every key below read as absent (and a missing
                // one as existing), though writes went through.
                try { next = i + n == parts.Length ? (key ?? baseKey).OpenSubKey(path, writable) : OpenOnTheWay(key ?? baseKey, path); }
                finally { key?.Dispose(); }
                if (next is null) return null;
                key = next;
            }
            return key;
        }

        // A path no key can have (a segment over 255 characters) for a delete: there is nothing to delete. It threw
        // ArgumentException although DeleteKey and DeleteValue return false for a key that does not exist.
        private static RegistryKey? OpenToDelete(RegistryKey baseKey, string subKey, bool writable)
        {
            // A NUL is refused, as for writes: Win32 ends the path there, so a delete reached the key named up to it.
            if (subKey.IndexOf('\0') >= 0) throw new ArgumentException("A registry key path may not contain a NUL character.", nameof(subKey));
            try { return OpenPath(baseKey, subKey, writable); }
            catch (ArgumentException ex) when (!(ex is ArgumentNullException)) { return null; }
        }

        // An undefined hive threw IndexOutOfRangeException from inside RegistryKey.
        private static RegistryKey OpenBase(RegistryHive hive)
        {
            if (!Enum.IsDefined(typeof(RegistryHive), hive)) throw new ArgumentOutOfRangeException(nameof(hive), hive, "Unknown registry hive.");
            return RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        }

        // For writes and deletes: an over-long segment threw ArgumentException naming "name", the value-name parameter.
        // A NUL is refused: Win32 ends the path there, so DeleteKey(@"App\victim" + "\0other") deleted all of App\victim.
        private static T ForSubKey<T>(string subKey, Func<T> f)
        {
            if (subKey.IndexOf('\0') >= 0) throw new ArgumentException("A registry key path may not contain a NUL character.", nameof(subKey));
            try { return f(); }
            catch (ArgumentException ex) when (ex.ParamName != nameof(subKey) && !(ex is ArgumentNullException))
            {
                throw new ArgumentException($"'{subKey}' is not a valid registry key path: {ex.Message}", nameof(subKey), ex);
            }
        }

        /// <summary>
        /// Writes a value, creating the subkey if necessary. A <c>uint</c> or <c>ulong</c> is stored as the DWORD or QWORD
        /// with the same bits (when <paramref name="kind"/> is <see cref="RegistryValueKind.Unknown"/> or that kind), so it
        /// reads back through <see cref="GetValue{T}"/> unchanged. Any other integer, enum, whole number or integer text
        /// given DWord or QWord is stored by its bits when it fits as signed or unsigned. A negative one reads back
        /// unchanged into a type too narrow for the unsigned reading (<c>sbyte</c>, <c>short</c>, <c>int</c>, and
        /// <c>long</c> for a QWORD); a wider one reads the unsigned number with those bits (-1L as a DWORD reads back
        /// into <c>long</c> as 4294967295). Other numbers, dates and enums stored as text are written in the invariant
        /// culture, as <see cref="GetValue{T}"/> reads them. A floating-point number reads back exactly, except that any
        /// NaN is written as the text "NaN" and reads back as the standard NaN: its sign and payload bits are not kept
        /// (store the bits as a QWORD, via <see cref="BitConverter.DoubleToInt64Bits"/>, when they matter). A
        /// <c>string[]</c> is stored as a REG_MULTI_SZ, so none of its strings may contain a NUL; it and a <c>byte[]</c> are
        /// refused for a text kind rather than stored as their type name.
        /// </summary>
        public static void SetValue(RegistryHive hive, string subKey, string name, object value,
            RegistryValueKind kind = RegistryValueKind.Unknown)
        {
            if (subKey is null) throw new ArgumentNullException(nameof(subKey));
            subKey = subKey.TrimStart('\\');   // a leading backslash read as absent but failed to write
            if (name is null) throw new ArgumentNullException(nameof(name));
            if (value is null) throw new ArgumentNullException(nameof(value));
            // Win32 ends a value name at a NUL, so "real\0shadow" overwrote "real".
            if (name.IndexOf('\0') >= 0) throw new ArgumentException("A value name may not contain a NUL character.", nameof(name));
            // RegistryKey threw ArgumentException with no parameter name for a null in a REG_MULTI_SZ array.
            if (value is string?[] lines && Array.IndexOf(lines, null) >= 0)
                throw new ArgumentException("A string array may not contain null.", nameof(value));
            // REG_MULTI_SZ ends an element at a NUL, so ["a\0b"] read back as ["a", "b"].
            if (value is string[] multi && Array.Exists(multi, line => line.IndexOf('\0') >= 0))
                throw new ArgumentException("A string array's elements may not contain a NUL character.", nameof(value));
            // RegistryKey range-checks a DWORD against int and a QWORD against long, and stored an unknown-kind uint as text:
            // 0x80000000u threw, or became REG_SZ "2147483648", although GetValue reads DWORDs as unsigned.
            if (value is uint u && (kind == RegistryValueKind.Unknown || kind == RegistryValueKind.DWord))
            { value = unchecked((int)u); kind = RegistryValueKind.DWord; }
            else if (value is ulong ul && (kind == RegistryValueKind.Unknown || kind == RegistryValueKind.QWord))
            { value = unchecked((long)ul); kind = RegistryValueKind.QWord; }
            // Any integer (or enum) given DWORD or QWORD is stored by its bits when it fits as signed or unsigned: a DWORD
            // 0xFFFFFFFF read back into long as 4294967295 could not be written back. A fraction is refused, not rounded.
            else if (kind == RegistryValueKind.DWord || kind == RegistryValueKind.QWord)
                value = ToWord(value, kind == RegistryValueKind.QWord);
            // A Uri went through ToString(), which unescapes ("%20" became a space): its original text reads back exactly.
            // ExpandString too: http://x/a%20b was stored as "http://x/a b".
            else if (value is Uri uri && (kind == RegistryValueKind.Unknown || kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString))
            { value = uri.OriginalString; if (kind == RegistryValueKind.Unknown) kind = RegistryValueKind.String; }
            // A collection other than string[] and byte[] was stored as its type name.
            else if (value is System.Collections.IEnumerable && !(value is string) && !(value is byte[]) && !(value is string[]))
                throw new ArgumentException($"A {value.GetType().Name} cannot be stored; pass a string[] or byte[].", nameof(value));
            // So was a string[] or byte[] given a text kind: "System.String[]" was stored and the call returned normally.
            else if ((value is byte[] || value is string[]) && (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString))
                throw new ArgumentException($"A {value.GetType().Name} cannot be stored as {kind}; pass a string.", nameof(value));
            // Anything else stored as text went through ToString() in the current culture, but GetValue<T> parses it
            // invariantly: under de-DE 1.5 was written "1,5" and read back as 15 (and -5L under sv-SE had a Unicode minus).
            else if (value is IFormattable formattable && ((kind == RegistryValueKind.Unknown && !(value is int))
                || kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString))
            {
                // Dates and times in a round-trip form: "G" dropped a DateTime's milliseconds and kind.
                string? format = value is DateTime || value is DateTimeOffset || value is DateOnly || value is TimeOnly ? "O"
                    : value is TimeSpan ? "c" : null;
                value = formattable.ToString(format, CultureInfo.InvariantCulture);
                if (kind == RegistryValueKind.Unknown) kind = RegistryValueKind.String;
            }
            // Checked before the subkey is created: a write RegistryKey then refused left the new (nested) keys behind, and
            // an undefined kind was reported as RegistryKey's own "valueKind".
            if (!Enum.IsDefined(typeof(RegistryValueKind), kind))
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a registry value kind.");
            if (name.Length > MaxValueNameLength)
                throw new ArgumentException($"A value name may be at most {MaxValueNameLength} characters.", nameof(name));
            if (kind == RegistryValueKind.MultiString && !(value is string[]))
                throw new ArgumentException($"A {value.GetType().Name} cannot be stored as {kind}; pass a string[].", nameof(value));
            if ((kind == RegistryValueKind.Binary || kind == RegistryValueKind.None) && !(value is byte[]))
                throw new ArgumentException($"A {value.GetType().Name} cannot be stored as {kind}; pass a byte[].", nameof(value));
            using RegistryKey baseKey = OpenBase(hive);
            using RegistryKey key = ForSubKey(subKey, () => CreateOrUndo(baseKey, subKey))
                ?? throw new InvalidOperationException($"Could not open or create subkey '{subKey}'.");
            try
            {
                if (kind == RegistryValueKind.Unknown)
                    key.SetValue(name, value);
                else
                    key.SetValue(name, value, kind);
            }
            catch (ArgumentException ex) when (ex.ParamName is null)
            {
                // A value that does not fit its kind threw with no parameter name.
                throw new ArgumentException($"A {value.GetType().Name} cannot be stored as {kind}: {ex.Message}", nameof(value), ex);
            }
        }

        // CreateSubKey, undoing what it made when Windows refuses the path part way: 600 levels threw IOException ("The
        // parameter is incorrect") after creating 30 of them. The first missing level is found one level at a time from
        // its parent's handle (a full-path open can miss a deep key that exists), the missing levels are created from
        // there LevelsPerOpen at a time (one call refused more than 32, so a key 40 deep could not be written), and the
        // first one's tree is deleted on failure.
        private static RegistryKey? CreateOrUndo(RegistryKey baseKey, string subKey)
        {
            RegistryKey current = baseKey;
            string? firstNew = null;
            string[] parts = Parts(subKey);
            int found = 0;
            bool walked = true;
            try
            {
                for (; found < parts.Length; found++)
                {
                    RegistryKey? next;
                    try { next = current.OpenSubKey(parts[found], writable: true); }
                    catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException
                                               || ex is ArgumentException || ex is System.IO.IOException) { walked = false; break; }
                    if (next == null) { firstNew = parts[found]; break; }
                    if (current != baseKey) current.Dispose();
                    current = next;
                }
                RegistryKey? made = null;
                try
                {
                    if (!walked || parts.Length == 0) return baseKey.CreateSubKey(subKey, writable: true);
                    if (found == parts.Length)
                    {
                        // It all exists: hand over the key itself.
                        RegistryKey whole = current;
                        current = baseKey;
                        return whole;
                    }
                    for (int i = found; i < parts.Length; i += LevelsPerOpen)
                    {
                        int n = Math.Min(LevelsPerOpen, parts.Length - i);
                        RegistryKey? next = (made ?? current).CreateSubKey(string.Join("\\", parts, i, n), writable: true);
                        made?.Dispose();
                        made = next;
                        if (made is null) return null;
                    }
                    RegistryKey result = made!;
                    made = null;
                    return result;
                }
                catch (System.IO.IOException ex)
                {
                    made?.Dispose();
                    made = null;
                    if (firstNew != null)
                    {
                        try { current.DeleteSubKeyTree(firstNew, throwOnMissingSubKey: false); }
                        catch (Exception undo) when (undo is System.IO.IOException || undo is System.Security.SecurityException
                                                     || undo is UnauthorizedAccessException || undo is ArgumentException) { }
                    }
                    throw new ArgumentException($"Windows refused to create '{subKey}' (too deep or too long?): {ex.Message}",
                        nameof(subKey), ex);
                }
            }
            finally { if (current != baseKey) current.Dispose(); }
        }

        // Win32's limit on a value name (RegistryKey refuses a longer one).
        private const int MaxValueNameLength = 16383;

        // An integer, enum or whole number for a DWORD (int bits) or QWORD (long bits), in the signed or unsigned range.
        private static object ToWord(object value, bool qword)
        {
            if (value is Enum) value = Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);
            System.Numerics.BigInteger n;
            switch (value)
            {
                case sbyte v: n = v; break;
                case byte v: n = v; break;
                case short v: n = v; break;
                case ushort v: n = v; break;
                case int v: n = v; break;
                case uint v: n = v; break;
                case long v: n = v; break;
                case ulong v: n = v; break;
                case char v: n = v; break;
                // The other integer types (the doc's "any other integer"): each was refused as a type RegistryKey cannot store.
                case nint v: n = v; break;
                case nuint v: n = v; break;
                case Int128 v: n = (System.Numerics.BigInteger)v; break;
                case UInt128 v: n = (System.Numerics.BigInteger)v; break;
                case System.Numerics.BigInteger v: n = v; break;
                case Half h when !Half.IsNaN(h) && !Half.IsInfinity(h) && Math.Floor((double)h) == (double)h: n = new System.Numerics.BigInteger((double)h); break;
                case Half _:
                    throw new ArgumentException($"{Convert.ToString(value, CultureInfo.InvariantCulture)} is not a whole number.", nameof(value));
                case float f when !float.IsNaN(f) && !float.IsInfinity(f) && Math.Floor(f) == f: n = new System.Numerics.BigInteger(f); break;
                case double d when !double.IsNaN(d) && !double.IsInfinity(d) && Math.Floor(d) == d: n = new System.Numerics.BigInteger(d); break;
                case decimal m when decimal.Floor(m) == m: n = new System.Numerics.BigInteger(m); break;
                case float _: case double _: case decimal _:
                    throw new ArgumentException($"{Convert.ToString(value, CultureInfo.InvariantCulture)} is not a whole number.", nameof(value));
                // Integer text by the same rule: RegistryKey range-checked it as signed only ("4294967295" was refused but
                // "-1" taken), in the current culture. Other text is not a number.
                case string s:
                    if (!System.Numerics.BigInteger.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                        throw new ArgumentException($"'{s}' is not an integer.", nameof(value));
                    break;
                // The rest as RegistryKey converts them (Convert.ToInt32/ToInt64, invariant), but here, before the subkey is
                // created: a byte[], Guid or DateTime it then refused left the new (nested) keys behind.
                default:
                    try { n = qword ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : Convert.ToInt32(value, CultureInfo.InvariantCulture); }
                    catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException)
                    {
                        throw new ArgumentException($"A {value.GetType().Name} cannot be stored as {(qword ? "QWORD" : "DWORD")}: {ex.Message}", nameof(value), ex);
                    }
                    break;
            }
            int bits = qword ? 64 : 32;
            if (n < -(System.Numerics.BigInteger.One << (bits - 1)) || n >= System.Numerics.BigInteger.One << bits)
                throw new ArgumentOutOfRangeException(nameof(value), value, $"Does not fit a {(qword ? "QWORD" : "DWORD")}.");
            if (n.Sign < 0) return qword ? (object)(long)n : (int)n;
            return qword ? (object)unchecked((long)(ulong)n) : unchecked((int)(uint)n);
        }

        /// <summary>Deletes a single value. Returns false if the key or value did not exist.</summary>
        public static bool DeleteValue(RegistryHive hive, string subKey, string name)
        {
            if (subKey is null) throw new ArgumentNullException(nameof(subKey));
            subKey = subKey.TrimStart('\\');   // a leading backslash read as absent but failed to write
            if (name is null) throw new ArgumentNullException(nameof(name));
            // Win32 ends a value name at a NUL, so this deleted the value named up to it.
            if (name.IndexOf('\0') >= 0) throw new ArgumentException("A value name may not contain a NUL character.", nameof(name));
            using RegistryKey baseKey = OpenBase(hive);
            using RegistryKey? key = OpenToDelete(baseKey, subKey, writable: true);
            if (key is null) return false;
            // Not GetValue(name) is null: that is also null for a kind .NET does not read (REG_RESOURCE_LIST, REG_LINK),
            // which was then reported missing and left in place.
            try { key.DeleteValue(name, throwOnMissingValue: true); }
            catch (ArgumentException) { return false; }
            return true;
        }

        /// <summary>
        /// Deletes a subkey and everything under it. Returns false if it did not exist. A path naming the hive itself
        /// (empty, or only backslashes) is rejected.
        /// </summary>
        public static bool DeleteKey(RegistryHive hive, string subKey)
        {
            if (subKey is null) throw new ArgumentNullException(nameof(subKey));
            subKey = subKey.TrimStart('\\');   // a leading backslash read as absent but failed to write
            // RegistryKey refuses "" but not "\": its hive guard runs before it trims the backslashes, so DeleteKey(hive, @"\")
            // deleted everything in the hive.
            if (subKey.Trim('\\').Length == 0) throw new ArgumentException("The subkey must name a key below the hive.", nameof(subKey));
            // Before the delete as well as the open: "\0" got past the guard above and named the hive itself.
            if (subKey.IndexOf('\0') >= 0) throw new ArgumentException("A registry key path may not contain a NUL character.", nameof(subKey));
            using RegistryKey baseKey = OpenBase(hive);
            using (RegistryKey? existing = OpenToDelete(baseKey, subKey, writable: false))
                if (existing is null) return false;
            string[] parts = Parts(subKey);
            if (parts.Length <= LevelsPerOpen) { baseKey.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false); return true; }
            using (RegistryKey? parent = OpenPath(baseKey, string.Join("\\", parts, 0, parts.Length - 1), writable: true))
                parent?.DeleteSubKeyTree(parts[parts.Length - 1], throwOnMissingSubKey: false);
            return true;
        }

        /// <summary>True if the subkey exists (including one this account may not read).</summary>
        public static bool KeyExists(RegistryHive hive, string subKey)
        {
            if (subKey is null) throw new ArgumentNullException(nameof(subKey));
            subKey = subKey.TrimStart('\\');   // a leading backslash read as absent but failed to write
            using RegistryKey baseKey = OpenBase(hive);
            using RegistryKey? key = OpenForRead(baseKey, subKey, out bool denied);
            return key is not null || denied;
        }

        /// <summary>The value names directly under the subkey (empty if the key is absent or cannot be read).</summary>
        public static IReadOnlyList<string> GetValueNames(RegistryHive hive, string subKey)
        {
            if (subKey is null) throw new ArgumentNullException(nameof(subKey));
            subKey = subKey.TrimStart('\\');   // a leading backslash read as absent but failed to write
            using RegistryKey baseKey = OpenBase(hive);
            using RegistryKey? key = OpenForRead(baseKey, subKey, out _);
            return key is null ? Array.Empty<string>() : key.GetValueNames();
        }

        /// <summary>The immediate child subkey names (empty if the key is absent or cannot be read).</summary>
        public static IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey)
        {
            if (subKey is null) throw new ArgumentNullException(nameof(subKey));
            subKey = subKey.TrimStart('\\');   // a leading backslash read as absent but failed to write
            using RegistryKey baseKey = OpenBase(hive);
            using RegistryKey? key = OpenForRead(baseKey, subKey, out _);
            return key is null ? Array.Empty<string>() : key.GetSubKeyNames();
        }

        // Win32 refuses an open that asks for no rights; MAXIMUM_ALLOWED opens a key with whatever this account has on it.
        // An error maps as OpenSubKey's does: access denied throws SecurityException, anything else reads as absent.
        private static RegistryKey? OpenOnTheWay(RegistryKey parent, string path)
        {
            int view = parent.View == RegistryView.Registry64 ? KEY_WOW64_64KEY : parent.View == RegistryView.Registry32 ? KEY_WOW64_32KEY : 0;
            int error = RegOpenKeyExW(parent.Handle, path, 0, MAXIMUM_ALLOWED | view, out Microsoft.Win32.SafeHandles.SafeRegistryHandle handle);
            if (error == 0) return RegistryKey.FromHandle(handle, parent.View);
            handle.Dispose();
            if (error == ERROR_ACCESS_DENIED || error == ERROR_BAD_IMPERSONATION_LEVEL)
                throw new System.Security.SecurityException("Requested registry access is not allowed.");
            return null;
        }

        private const int MAXIMUM_ALLOWED = 0x02000000, KEY_WOW64_64KEY = 0x0100, KEY_WOW64_32KEY = 0x0200;
        private const int ERROR_ACCESS_DENIED = 5, ERROR_BAD_IMPERSONATION_LEVEL = 1346;

        [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int RegOpenKeyExW(Microsoft.Win32.SafeHandles.SafeRegistryHandle hKey, string lpSubKey, int ulOptions,
            int samDesired, out Microsoft.Win32.SafeHandles.SafeRegistryHandle phkResult);
    }
}
