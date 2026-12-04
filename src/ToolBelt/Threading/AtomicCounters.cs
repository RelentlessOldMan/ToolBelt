// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Globalization;
using System.Threading;

namespace ToolBelt.Threading
{
    /// <summary>
    /// A lock-free 64-bit integer counter using interlocked operations. Directly needed wherever many
    /// threads tally the same value (a metrics registry, throughput counters).
    /// </summary>
    public sealed class AtomicLong
    {
        private long _value;

        public AtomicLong(long initial = 0) => _value = initial;

        public long Value
        {
            get => Interlocked.Read(ref _value);
            set => Interlocked.Exchange(ref _value, value);
        }

        public long Increment() => Interlocked.Increment(ref _value);
        public long Decrement() => Interlocked.Decrement(ref _value);
        public long Add(long amount) => Interlocked.Add(ref _value, amount);
        public long Exchange(long newValue) => Interlocked.Exchange(ref _value, newValue);
        public long CompareExchange(long newValue, long comparand) => Interlocked.CompareExchange(ref _value, newValue, comparand);

        /// <summary>The value in the invariant culture (the current one gave "~5" where the minus sign is "~").</summary>
        public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A lock-free double counter. <see cref="Add"/> uses a compare-and-swap loop because the framework has
    /// no interlocked add for <see cref="double"/>.
    /// </summary>
    public sealed class AtomicDouble
    {
        private double _value;

        public AtomicDouble(double initial = 0) => _value = initial;

        public double Value
        {
            get => Interlocked.CompareExchange(ref _value, 0d, 0d); // atomic read without mutation
            set => Interlocked.Exchange(ref _value, value);
        }

        public double Add(double amount)
        {
            while (true)
            {
                double current = Interlocked.CompareExchange(ref _value, 0d, 0d);
                double next = current + amount;
                // Compare bit patterns, as the swap does: NaN never equals itself, and -0.0 equals +0.0.
                double seen = Interlocked.CompareExchange(ref _value, next, current);
                if (BitConverter.DoubleToInt64Bits(seen) == BitConverter.DoubleToInt64Bits(current))
                    return next;
            }
        }

        public double Exchange(double newValue) => Interlocked.Exchange(ref _value, newValue);
        /// <summary>
        /// Swaps in <paramref name="newValue"/> if the value is <paramref name="comparand"/>, returning the value seen. Bit
        /// patterns are compared, as <see cref="Interlocked.CompareExchange(ref double, double, double)"/> does: a stored -0.0
        /// does not match 0.0, and a stored NaN matches a NaN with the same bits.
        /// </summary>
        public double CompareExchange(double newValue, double comparand) => Interlocked.CompareExchange(ref _value, newValue, comparand);

        /// <summary>The value in the invariant culture, round-trippable (de-DE gave "1,5"; .NET Framework kept 15 digits).</summary>
        public override string ToString()
        {
            double v = Value;
            // .NET Framework's "R" printed 0.84551240822557006 as "0.84551240822557", which reads back one ulp lower, and
            // -0.0 as "0"; G17 always reads back, so it is the fallback when the shorter text does not.
            if (v == 0 && BitConverter.DoubleToInt64Bits(v) < 0) return "-0";
            string s = v.ToString("R", CultureInfo.InvariantCulture);
            if (double.IsNaN(v) || double.IsInfinity(v)) return s;
            return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture) == v ? s : v.ToString("G17", CultureInfo.InvariantCulture);
        }
    }
}
