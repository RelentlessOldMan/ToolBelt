// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Collections
{
    /// <summary>Per-group summary statistics.</summary>
    public sealed class GroupSummary<TKey>
    {
        internal GroupSummary(TKey key, int count, double sum, double mean, double min, double max, double stdDev)
        {
            Key = key; Count = count; Sum = sum; Mean = mean; Min = min; Max = max; StandardDeviation = stdDev;
        }

        public TKey Key { get; }
        public int Count { get; }
        public double Sum { get; }
        public double Mean { get; }
        public double Min { get; }
        public double Max { get; }
        /// <summary>Sample standard deviation (n-1); 0 for a single-element group.</summary>
        public double StandardDeviation { get; }
    }

    /// <summary>
    /// Group-by aggregation — the most common analysis operation people perform by hand with dictionaries.
    /// <see cref="Summarize"/> produces per-group count/sum/mean/min/max/stddev; <see cref="Pivot"/> turns
    /// long-form rows into a wide row×column grid with a chosen aggregator. Groups are returned in first-seen
    /// order for reproducible output.
    /// </summary>
    public static class Aggregation
    {
        // .NET Framework hashes a double or float NaN by its bits and a decimal by its scale, so equal keys (NaNs with
        // other payloads, 1.0m and 1.00m) fell into separate buckets: one key counted twice. Keys of those types hash
        // by value, and so do such values inside a tuple or an object key; everything else uses the default comparer.
        private static class ValueKeys
        {
            public static IEqualityComparer<TK> For<TK>()
            {
#if NETSTANDARD2_0
                object? c = typeof(TK) == typeof(double) ? DoubleKeys.Instance
                    : typeof(TK) == typeof(float) ? SingleKeys.Instance
                    : typeof(TK) == typeof(decimal) ? DecimalKeys.Instance
                    : typeof(TK) == typeof(double?) ? new NullableKeys<double>(DoubleKeys.Instance)
                    : typeof(TK) == typeof(float?) ? new NullableKeys<float>(SingleKeys.Instance)
                    : typeof(TK) == typeof(decimal?) ? new NullableKeys<decimal>(DecimalKeys.Instance)
                    : IsTuple(typeof(TK)) || (!typeof(TK).IsValueType && !typeof(TK).IsSealed) ? new DeepKeys<TK>()
                    : (object?)null;
                if (c is not null) return (IEqualityComparer<TK>)c;
#endif
                return EqualityComparer<TK>.Default;
            }
#if NETSTANDARD2_0

            private sealed class DoubleKeys : IEqualityComparer<double>
            {
                public static readonly DoubleKeys Instance = new DoubleKeys();
                public bool Equals(double x, double y) => x.Equals(y);
                public int GetHashCode(double v) => double.IsNaN(v) ? -1 : v.GetHashCode();
            }

            private sealed class SingleKeys : IEqualityComparer<float>
            {
                public static readonly SingleKeys Instance = new SingleKeys();
                public bool Equals(float x, float y) => x.Equals(y);
                public int GetHashCode(float v) => float.IsNaN(v) ? -1 : v.GetHashCode();
            }

            private sealed class DecimalKeys : IEqualityComparer<decimal>
            {
                public static readonly DecimalKeys Instance = new DecimalKeys();
                public bool Equals(decimal x, decimal y) => x == y;
                // Not through double: the conversion can round 1.0m and 1.00m-style pairs apart (the Framework's own bug).
                // Dividing by one drops trailing zeros, so equal nonzero decimals have one representation.
                public int GetHashCode(decimal v)
                {
                    if (v == 0) return 0;   // 0m and -0m
                    int[] b = decimal.GetBits(v / 1.000000000000000000000000000000000m);
                    return unchecked(b[0] ^ (b[1] * 31) ^ (b[2] * 961) ^ b[3]);
                }
            }

            private sealed class NullableKeys<TV> : IEqualityComparer<TV?> where TV : struct
            {
                private readonly IEqualityComparer<TV> _inner;
                public NullableKeys(IEqualityComparer<TV> inner) => _inner = inner;
                public bool Equals(TV? x, TV? y) => x.HasValue ? y.HasValue && _inner.Equals(x.Value, y.Value) : !y.HasValue;
                public int GetHashCode(TV? v) => v.HasValue ? _inner.GetHashCode(v.Value) : 0;
            }

            // Tuples (System.ValueTuple and System.Tuple, nested too) and keys of a type that can hold a boxed value
            // (object, an interface, an unsealed class) hashed a NaN inside them by its bits as well: (NaN, 1) and
            // (NaN with another payload, 1) are Equals but counted twice, and SequenceComparer gave them different hashes.
            // Equality stays the default; the hash walks tuples and hashes doubles, floats and decimals by value.
            private sealed class DeepKeys<TV> : IEqualityComparer<TV>
            {
                private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Func<object, object?>[]?> Members =
                    new System.Collections.Concurrent.ConcurrentDictionary<Type, Func<object, object?>[]?>();

                public bool Equals(TV x, TV y) => EqualityComparer<TV>.Default.Equals(x, y);
                public int GetHashCode(TV v) => Hash(v);

                private static int Hash(object? o)
                {
                    if (o is null) return 0;
                    if (o is double d) return DoubleKeys.Instance.GetHashCode(d);
                    if (o is float f) return SingleKeys.Instance.GetHashCode(f);
                    if (o is decimal m) return DecimalKeys.Instance.GetHashCode(m);
                    Func<object, object?>[]? items = Members.GetOrAdd(o.GetType(), TupleItems);
                    if (items is null) return o.GetHashCode();
                    int h = 17;
                    foreach (Func<object, object?> item in items)
                        h = unchecked(h * 31 + Hash(item(o)));
                    return h;
                }

                // The items of a tuple type, in a fixed order; null for any other type.
                private static Func<object, object?>[]? TupleItems(Type t)
                {
                    if (!IsTuple(t)) return null;
                    var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
                    System.Reflection.MemberInfo[] members = t.IsValueType ? t.GetFields(flags) : (System.Reflection.MemberInfo[])t.GetProperties(flags);
                    Array.Sort(members, (a, b) => string.CompareOrdinal(a.Name, b.Name));
                    var items = new Func<object, object?>[members.Length];
                    for (int i = 0; i < members.Length; i++)
                        items[i] = members[i] is System.Reflection.FieldInfo field
                            ? (Func<object, object?>)field.GetValue
                            : ((System.Reflection.PropertyInfo)members[i]).GetValue;
                    return items;
                }
            }

            private static bool IsTuple(Type t)
            {
                if (!t.IsGenericType) return false;
                string? name = t.GetGenericTypeDefinition().FullName;
                return name is not null && (name.StartsWith("System.ValueTuple`", StringComparison.Ordinal)
                    || name.StartsWith("System.Tuple`", StringComparison.Ordinal));
            }
#endif
        }

        public static IReadOnlyList<GroupSummary<TKey>> Summarize<TItem, TKey>(
            IEnumerable<TItem> items, Func<TItem, TKey> keySelector, Func<TItem, double> valueSelector,
            IEqualityComparer<TKey>? comparer = null)
            where TKey : notnull
        {
            if (items is null) throw new ArgumentNullException(nameof(items));
            if (keySelector is null) throw new ArgumentNullException(nameof(keySelector));
            if (valueSelector is null) throw new ArgumentNullException(nameof(valueSelector));

            // One running accumulator per group: every value of every group was kept (20 million items held 384 MB).
            var order = new List<TKey>();
            var groups = new Dictionary<TKey, Running>(comparer ?? ValueKeys.For<TKey>());
            foreach (TItem item in items)
            {
                TKey key = keySelector(item);
                if (key is null) throw new ArgumentException("keySelector returned null for an item.", nameof(keySelector));   // the dictionary threw ArgumentNullException("key")
                if (!groups.TryGetValue(key, out var acc))
                {
                    acc = new Running();
                    groups[key] = acc;
                    order.Add(key);
                }
                acc.Add(valueSelector(item));
            }

            var result = new List<GroupSummary<TKey>>(order.Count);
            foreach (TKey key in order)
                result.Add(groups[key].Summary(key));
            return result;
        }

        // Count, min and max as plain running values; the sum exactly; and Welford's squared deviations on the values scaled
        // by 2^-k, where 2^k is near the largest |v| so far (rescaled, exactly, by a power of two when a larger one comes).
        // Scaled values stay near 1, so finite values whose squared deviations overflow (1e308 and −1e308) or underflow
        // (1e-200 and 2e-200 had a deviation of 0) keep their spread. Welford runs on the distance from the first value
        // (the shift): its running mean, rounded at the size of the values, put that rounding into deviations far smaller
        // ([1e10 + 4, 1e10 + 1, 1e10 − 1, ...] gave a deviation of 2.0000002622604196, not 2).
        private sealed class Running
        {
            private long _count;
            private double _min = double.PositiveInfinity, _max = double.NegativeInfinity;
            // With a NaN or ±∞ the sum is NaN, +∞ or −∞ by which of them were seen. A plain running sum, as it was, depended
            // on the order: {1e308, 1e308, −∞} overflowed to +∞ first and gave ∞ − ∞ = NaN, where {−∞, 1e308, 1e308} gave −∞.
            private bool _nonFinite, _nan, _posInf, _negInf;
            private int _k = int.MinValue;   // no nonzero finite value yet
            private double _scaledMean, _scaledM2, _shift;   // _scaledMean is the mean of x − _shift
            private long _scaledCount;
            // The exact sum of the finite values, as non-overlapping partials (Shewchuk) in two tiers, as RunningStatistics
            // keeps it: values of at least 2^-958 scaled by 2^-64 (exact, and no count overflows them) and smaller values
            // unscaled. The sum was a plain running one ([1e16, 1, −1e16] summed to 0 while the mean was 1/3), and the mean
            // came from a sum scaled to the largest value, where values 2^1074 times smaller underflowed to nothing
            // ([1e-300, 2e-300, 1e300, −1e300] had a mean of 0).
            private double[]? _big, _small;
            private int _nBig, _nSmall;
            private const double BigFrom = 4.1045368012983762e-289;   // 2^-958: scaled by 2^-64 it is still normal

            public void Add(double v)
            {
                if (_count == int.MaxValue) throw new OverflowException("A group has more than int.MaxValue items.");
                _count++;
                if (double.IsNaN(v)) { _min = _max = double.NaN; _nonFinite = _nan = true; return; }
                // A NaN min/max stays NaN: comparisons with NaN are false. Of two zeros, −0 is the min and +0 the max ({−0, +0}
                // had a max of −0).
                if (v < _min || (v == 0 && _min == 0 && IsNegative(v))) _min = v;
                if (v > _max || (v == 0 && _max == 0 && !IsNegative(v))) _max = v;
                if (double.IsInfinity(v)) { _nonFinite = true; if (v > 0) _posInf = true; else _negInf = true; return; }
                if (v != 0)
                {
                    if (Math.Abs(v) >= BigFrom) Accumulate(ref _big, ref _nBig, v * (1.0 / 18446744073709551616.0));
                    else Accumulate(ref _small, ref _nSmall, v);
                    // Log2 of a value near double.MaxValue rounds to 1024, and 2^1024 is ∞; 2^1023 still scales exactly.
                    int e = Math.Min(1023, (int)Math.Floor(Math.Log(Math.Abs(v), 2)));
                    if (_k == int.MinValue) _k = e;
                    else if (e > _k)
                    {
                        _scaledMean = Scale(_scaledMean, _k - e);
                        _shift = Scale(_shift, _k - e);
                        _scaledM2 = Scale(Scale(_scaledM2, _k - e), _k - e);
                        _k = e;
                    }
                }
                double x = _k == int.MinValue ? v : Scale(v, -_k);   // v is a signed zero there
                _scaledCount++;
                if (_shift == 0 && x != 0)
                {
                    // The first nonzero value (zeros before it gave a shift of 0); moving the shift moves the mean only.
                    _scaledMean -= x;
                    _shift = x;
                }
                double y = x - _shift;
                double d = y - _scaledMean;
                _scaledMean += d / _scaledCount;
                _scaledM2 += d * (y - _scaledMean);
            }

            public GroupSummary<TKey> Summary<TKey>(TKey key)
            {
                int n = (int)_count;
                double sum, mean, stdDev;
                if (_nonFinite)
                {
                    sum = mean = _nan || (_posInf && _negInf) ? double.NaN : _posInf ? double.PositiveInfinity : double.NegativeInfinity;
                    stdDev = n > 1 ? double.NaN : 0;   // ∞ − ∞ (or a NaN) in the deviations
                }
                else
                {
                    int k = _k == int.MinValue ? 0 : _k;
                    stdDev = n > 1 ? Scale(Math.Sqrt(_scaledM2 / (n - 1)), k) : 0;
                    // The exact sum rounded once, and the exact sum over n rounded once: with 128 guard bits and n below
                    // 2^31 the truncated quotient rounds as the exact ratio (a remainder below n can't turn an exact half
                    // into more than half). A zero sum is −0 only when every value was −0 (then the max is −0).
                    BigInteger total = ExactTotal(_big, _nBig, 64, _small, _nSmall, out int min);
                    if (total.IsZero)
                    {
                        sum = mean = _max == 0 ? _max : 0.0;
                    }
                    else
                    {
                        sum = RoundToDouble(total, min);
                        BigInteger q = BigInteger.Abs(total) << 128;
                        q /= n;
                        mean = RoundToDouble(total.Sign < 0 ? -q : q, (long)min - 128);
                    }
                }
                return new GroupSummary<TKey>(key, n, sum, mean, _min, _max, stdDev);
            }

            private static bool IsNegative(double v) => BitConverter.DoubleToInt64Bits(v) < 0;

            // Adds v to the exact sum held as non-overlapping partials, smallest first (Shewchuk; Python's math.fsum).
            private static void Accumulate(ref double[]? partials, ref int count, double v)
            {
                partials ??= new double[4];
                int k = 0;
                for (int i = 0; i < count; i++)
                {
                    double y = partials[i];
                    if (Math.Abs(v) < Math.Abs(y)) { double t = v; v = y; y = t; }
                    double hi = v + y;
                    double lo = y - (hi - v);
                    if (lo != 0) partials[k++] = lo;
                    v = hi;
                }
                if (k == partials.Length) Array.Resize(ref partials, 2 * k);
                partials[k++] = v;
                count = k;
            }

            // The exact sum of a·2^shiftA (each partial) and b, as sum·2^min.
            private static BigInteger ExactTotal(double[]? a, int na, int shiftA, double[]? b, int nb, out int min)
            {
                var mant = new long[na + nb];
                var exp = new int[na + nb];
                min = int.MaxValue;
                for (int i = 0; i < na + nb; i++)
                {
                    Split(i < na ? a![i] : b![i - na], out mant[i], out exp[i]);
                    if (i < na) exp[i] += shiftA;
                    if (mant[i] != 0) min = Math.Min(min, exp[i]);
                }
                if (min == int.MaxValue) { min = 0; return BigInteger.Zero; }
                BigInteger sum = BigInteger.Zero;
                for (int i = 0; i < mant.Length; i++)
                    if (mant[i] != 0) sum += (BigInteger)mant[i] << (exp[i] - min);
                return sum;
            }

            // x = mantissa·2^exponent exactly.
            private static void Split(double x, out long mantissa, out int exponent)
            {
                long bits = BitConverter.DoubleToInt64Bits(x);
                int be = (int)((bits >> 52) & 0x7FF);
                long m = bits & 0xFFFFFFFFFFFFFL;
                if (be == 0) be = 1; else m |= 1L << 52;
                exponent = be - 1075;
                mantissa = bits < 0 ? -m : m;
            }

            // m·2^e rounded once to the nearest double (ties to even), subnormals and overflow included.
            private static double RoundToDouble(BigInteger m, long e)
            {
                bool neg = m.Sign < 0;
                if (neg) m = -m;
                long top = BitLength(m) - 1 + e;               // floor(log2 |m·2^e|)
                if (top > 1023) return neg ? double.NegativeInfinity : double.PositiveInfinity;
                long q = Math.Max(top - 52, -1074);            // the result's ulp
                long shift = q - e;
                BigInteger kept;
                if (shift <= 0) kept = m << (int)-shift;
                else
                {
                    kept = m >> (int)shift;
                    BigInteger rest = m - (kept << (int)shift), half = BigInteger.One << (int)(shift - 1);
                    if (rest > half || (rest == half && !kept.IsEven)) kept += 1;
                }
                double r = (long)kept;                         // at most 2^53, so exact; 2^53·2^971 overflows to ∞
                r = q >= -1022 ? r * Pow2((int)q) : r * Pow2(-1022) * Pow2((int)(q + 1022));
                return neg ? -r : r;
            }

            private static long BitLength(BigInteger m)
            {
                byte[] bytes = m.ToByteArray();
                int i = bytes.Length - 1;
                while (i > 0 && bytes[i] == 0) i--;
                long n = 8L * i;
                for (int t = bytes[i]; t != 0; t >>= 1) n++;
                return n;
            }

            private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);

            // x·2^e, in steps that each stay in range (2^±k alone can pass it).
            private static double Scale(double x, int e)
            {
                while (e > 1000) { x *= Math.Pow(2, 1000); e -= 1000; }
                while (e < -1000) { x *= Math.Pow(2, -1000); e += 1000; }
                return x * Math.Pow(2, e);
            }
        }

        public static Dictionary<TRow, Dictionary<TCol, double>> Pivot<TItem, TRow, TCol>(
            IEnumerable<TItem> items,
            Func<TItem, TRow> rowSelector, Func<TItem, TCol> colSelector, Func<TItem, double> valueSelector,
            Func<IReadOnlyList<double>, double> aggregator)
            where TRow : notnull
            where TCol : notnull
        {
            if (items is null) throw new ArgumentNullException(nameof(items));
            if (rowSelector is null) throw new ArgumentNullException(nameof(rowSelector));
            if (colSelector is null) throw new ArgumentNullException(nameof(colSelector));
            if (valueSelector is null) throw new ArgumentNullException(nameof(valueSelector));
            if (aggregator is null) throw new ArgumentNullException(nameof(aggregator));

            var cells = new Dictionary<TRow, Dictionary<TCol, List<double>>>(ValueKeys.For<TRow>());
            foreach (TItem item in items)
            {
                TRow row = rowSelector(item);
                if (row is null) throw new ArgumentException("rowSelector returned null for an item.", nameof(rowSelector));   // the dictionary threw ArgumentNullException("key")
                TCol col = colSelector(item);
                if (col is null) throw new ArgumentException("colSelector returned null for an item.", nameof(colSelector));   // the dictionary threw ArgumentNullException("key")
                if (!cells.TryGetValue(row, out var cols))
                {
                    cols = new Dictionary<TCol, List<double>>(ValueKeys.For<TCol>());
                    cells[row] = cols;
                }
                if (!cols.TryGetValue(col, out var list))
                {
                    list = new List<double>();
                    cols[col] = list;
                }
                list.Add(valueSelector(item));
            }

            var result = new Dictionary<TRow, Dictionary<TCol, double>>(ValueKeys.For<TRow>());
            foreach (var rowEntry in cells)
            {
                var aggregated = new Dictionary<TCol, double>(ValueKeys.For<TCol>());
                // Read-only in fact, not just in type: an aggregator that cast the list back and added to it changed the cell.
                foreach (var colEntry in rowEntry.Value)
                    aggregated[colEntry.Key] = aggregator(colEntry.Value.AsReadOnly());
                result[rowEntry.Key] = aggregated;
            }
            return result;
        }
    }
}
