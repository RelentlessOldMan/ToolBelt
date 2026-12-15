// ToolBelt drop-in — fully self-contained (BCL only).
using System;
#if !NETSTANDARD2_0
using System.Buffers;
#endif

namespace ToolBelt.Runtime
{
    /// <summary>Factory for <see cref="ArrayPoolScope{T}"/> (lets the element type be stated once).</summary>
    public static class ArrayPoolScope
    {
        /// <summary>
        /// Rents a scratch array of at least <paramref name="length"/> elements; dispose the scope (with <c>using</c>)
        /// to return it. Set <paramref name="clearOnReturn"/> when the buffer held anything sensitive.
        /// </summary>
        public static ArrayPoolScope<T> Rent<T>(int length, bool clearOnReturn = false)
            => new ArrayPoolScope<T>(length, clearOnReturn);
    }

    /// <summary>
    /// A self-returning rented array: the scratch-buffer pattern without the bookkeeping. On targets with a shared
    /// array pool it rents from <c>ArrayPool&lt;T&gt;.Shared</c> and returns on <see cref="Dispose"/>; on
    /// netstandard2.0 (no in-box pool) it simply allocates, so calling code is identical everywhere.
    /// <para>
    /// Two rules come with pooling. First, <see cref="Array"/> may be <b>longer</b> than requested and may hold
    /// <b>stale data</b> from a previous renter — use <see cref="Length"/>, <see cref="Segment"/> or
    /// <c>Span</c>, and never assume zeroes. Second, never keep a reference to the array after disposal: another
    /// renter may already own it. To make that second mistake loud, every accessor that reaches the array
    /// (<see cref="Array"/>, <see cref="Segment"/>, <c>Span</c>, <c>Memory</c> and the indexer) throws
    /// <see cref="ObjectDisposedException"/> once the scope is disposed (<see cref="Length"/> and <see cref="IsPooled"/>
    /// still answer), and disposal is idempotent so a double
    /// <c>Dispose</c> can never return the same array to the pool twice (which would hand it to two renters at
    /// once). It is a class rather than a struct for exactly that reason — a copied struct could double-return.
    /// Not thread-safe; one owner at a time.
    /// </para>
    /// </summary>
    public sealed class ArrayPoolScope<T> : IDisposable
    {
        private T[]? _array;
        private readonly bool _clearOnReturn;
#if !NETSTANDARD2_0
        private const int MaxPooledLength = 1 << 30; // ArrayPool<T>.Shared's largest bucket on .NET 6 and later
#endif

        internal ArrayPoolScope(int length, bool clearOnReturn)
        {
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length), length, "Length must be non-negative.");
            // Past Array.MaxLength the rent (or allocation) threw OutOfMemoryException.
            if (length > 0x7FFFFFC7) throw new ArgumentOutOfRangeException(nameof(length), length, "Length must be at most Array.MaxLength (0x7FFFFFC7).");
            Length = length;
            _clearOnReturn = clearOnReturn;
#if NETSTANDARD2_0
            // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF, and whether T is one byte is not known
            // here, so a length in between is tried. Its OutOfMemoryException there (refused before anything is allocated) is
            // the length limit, not memory.
            try { _array = length == 0 ? new T[0] : new T[length]; }
            catch (OutOfMemoryException) when (length > 0x7FEFFFFF
                && System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal))
            {
                throw new ArgumentOutOfRangeException(nameof(length), length, "Length is past .NET Framework's array limit (0x7FEFFFFF for this type).");
            }
            IsPooled = false;
#else
            _array = length == 0 ? System.Array.Empty<T>() : ArrayPool<T>.Shared.Rent(length);
            // Past the shared pool's largest bucket Rent just allocates, and Return drops the array (without clearing it).
            IsPooled = length != 0 && length <= MaxPooledLength;
#endif
        }

        /// <summary>The requested length — the usable region is <c>[0, Length)</c>.</summary>
        public int Length { get; }

        /// <summary>True if the array came from (and will return to) a shared pool; false when it was simply allocated.</summary>
        public bool IsPooled { get; }

        /// <summary>True once <see cref="Dispose"/> has run.</summary>
        public bool IsDisposed => _array is null;

        /// <summary>The underlying array. May be longer than <see cref="Length"/> and may contain stale data.</summary>
        public T[] Array => _array ?? throw new ObjectDisposedException(nameof(ArrayPoolScope<T>));

        /// <summary>The usable region <c>[0, Length)</c> as a segment (works on every target).</summary>
        public ArraySegment<T> Segment => new ArraySegment<T>(Array, 0, Length);

#if !NETSTANDARD2_0
        /// <summary>The usable region <c>[0, Length)</c> as a span.</summary>
        public Span<T> Span => new Span<T>(Array, 0, Length);

        /// <summary>The usable region <c>[0, Length)</c> as memory.</summary>
        public Memory<T> Memory => new Memory<T>(Array, 0, Length);
#endif

        /// <summary>Gets or sets an element of the usable region (bounds-checked against <see cref="Length"/>).</summary>
        public T this[int index]
        {
            get
            {
                T[] array = Array;
                if (unchecked((uint)index >= (uint)Length)) throw new ArgumentOutOfRangeException(nameof(index));
                return array[index];
            }
            set
            {
                T[] array = Array;
                if (unchecked((uint)index >= (uint)Length)) throw new ArgumentOutOfRangeException(nameof(index));
                array[index] = value;
            }
        }

        /// <summary>Returns the array to the pool (if pooled). Safe to call more than once.</summary>
        public void Dispose()
        {
            T[]? array = _array;
            if (array is null)
                return;
            _array = null;
#if NETSTANDARD2_0
            if (_clearOnReturn)
                System.Array.Clear(array, 0, array.Length);
#else
            // Cleared here, not by Return(clearArray): the pool skipped the clear for an array it doesn't keep (longer than
            // its largest bucket), leaving the data in place after Dispose.
            if (_clearOnReturn)
                System.Array.Clear(array, 0, array.Length);
            if (IsPooled)
                ArrayPool<T>.Shared.Return(array);
#endif
        }
    }
}
