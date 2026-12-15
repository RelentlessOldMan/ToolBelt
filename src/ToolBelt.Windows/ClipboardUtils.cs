// ToolBelt.Windows drop-in — Windows-only (net8.0-windows), Win32 clipboard API; also copy ScreenCapture.cs (ScreenImage).
using System;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ToolBelt.Windows
{
    /// <summary>
    /// Reads and writes Unicode text, file lists (Explorer copy/paste) and images on the Windows clipboard via the raw
    /// Win32 clipboard API — no WinForms/WPF
    /// dependency. Each open-based operation runs on a short-lived STA thread (the reliable apartment
    /// for clipboard work), and because the clipboard is a single shared OS resource, opening briefly
    /// retries (up to ~1s) when another process holds it. The operations are not safe to call concurrently
    /// from multiple threads in one process.
    /// </summary>
    public static class ClipboardUtils
    {
        private const uint CF_UNICODETEXT = 13;
        private const uint GMEM_MOVEABLE = 0x0002;
        // The clipboard is contended on modern Windows — the Clipboard History / cloud-clipboard service
        // opens it to read every change — so retry (up to ~1s, matching WinForms) before giving up.
        private const int OpenAttempts = 20;
        private const int OpenRetryDelayMs = 50;

        /// <summary>True if the clipboard currently holds Unicode text.</summary>
        public static bool ContainsText() => IsClipboardFormatAvailable(CF_UNICODETEXT);

        /// <summary>Returns the clipboard's Unicode text, or null if it holds no text.</summary>
        public static string? GetText() => RunSta(GetTextCore);

        /// <summary>
        /// Replaces the clipboard contents with <paramref name="text"/> (an empty string is valid). The text may not hold a
        /// NUL: Unicode clipboard text ends at the first one.
        /// </summary>
        public static void SetText(string text)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            // "a\0b" was stored whole and read back by GetText (and every other program) as "a", without a word.
            if (text.IndexOf('\0') >= 0) throw new ArgumentException("Clipboard text ends at a NUL, so it must not contain one.", nameof(text));
            RunSta<object?>(() => { SetTextCore(text); return null; });
        }

        /// <summary>Empties the clipboard.</summary>
        public static void Clear() => RunSta<object?>(() => { ClearCore(); return null; });

        private static string? GetTextCore()
        {
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT))
                return null;

            OpenOrThrow();
            try
            {
                IntPtr handle = GetClipboardData(CF_UNICODETEXT);
                if (handle == IntPtr.Zero)
                    return null;
                IntPtr ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero)
                    return null;
                try
                {
                    // Bounded by the block: text placed without a terminating NUL must not read past it.
                    long chars = (long)GlobalSize(handle).ToUInt64() / 2;
                    long length = TextLength(ptr, chars);
                    // A string holds at most 0x3FFFFFDF characters: past that (not int.MaxValue) the read threw OutOfMemoryException.
                    if (length > MaxStringLength) throw new InvalidOperationException("The clipboard text is too large.");
                    return Marshal.PtrToStringUni(ptr, (int)length);
                }
                finally { GlobalUnlock(handle); }
            }
            finally { CloseClipboard(); }
        }

        internal const int MaxStringLength = 0x3FFFFFDF;

        // Characters before the first NUL in a block of `chars` UTF-16 units (all of them when it has none).
        internal static long TextLength(IntPtr ptr, long chars)
        {
            var buffer = new char[(int)Math.Min(chars, 1 << 16)];
            for (long done = 0; done < chars;)
            {
                int n = (int)Math.Min(buffer.Length, chars - done);
                Marshal.Copy((IntPtr)((nint)ptr + (nint)(done * 2)), buffer, 0, n);
                int nul = Array.IndexOf(buffer, '\0', 0, n);
                if (nul >= 0) return done + nul;
                done += n;
            }
            return chars;
        }

        private static void SetTextCore(string text)
        {
            // UTF-16 payload including the terminating null, as raw code units: Encoding.Unicode turned a lone surrogate
            // into U+FFFD, so the text pasted back was not the text set (the read side copies code units as they are).
            byte[] bytes = RawUtf16(text + '\0');
            IntPtr hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
            if (hGlobal == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalAlloc failed.");

            bool ownershipTransferred = false;
            try
            {
                IntPtr target = GlobalLock(hGlobal);
                if (target == IntPtr.Zero)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalLock failed.");
                try { Marshal.Copy(bytes, 0, target, bytes.Length); }
                finally { GlobalUnlock(hGlobal); }

                OpenOrThrow();
                try
                {
                    EmptyOrThrow();
                    if (SetClipboardData(CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetClipboardData failed.");
                    ownershipTransferred = true; // the clipboard now owns hGlobal; must NOT free it
                }
                finally { CloseClipboard(); }
            }
            finally
            {
                if (!ownershipTransferred)
                    GlobalFree(hGlobal);
            }
        }

        private static void ClearCore()
        {
            OpenOrThrow();
            try { EmptyOrThrow(); }
            finally { CloseClipboard(); }
        }

        private static void EmptyOrThrow()
        {
            if (!EmptyClipboard())
                throw new Win32Exception(Marshal.GetLastWin32Error(), "EmptyClipboard failed.");
        }

        // ---------- file lists (CF_HDROP) ----------

        /// <summary>True if the clipboard holds a file list (files copied in Explorer).</summary>
        public static bool ContainsFileDropList() => IsClipboardFormatAvailable(CF_HDROP);

        /// <summary>The copied file and folder paths, or null if the clipboard holds no file list.</summary>
        public static string[]? GetFileDropList() => RunSta(() =>
        {
            byte[]? block = CopyBlock(CF_HDROP, "file list");
            return block is null ? null : DecodeDropFiles(block);
        });

        /// <summary>
        /// Decodes a CF_HDROP payload (a DROPFILES header, then NUL-separated paths ending in an empty one) to its paths.
        /// Throws <see cref="InvalidOperationException"/> when the header points outside the block, or the block ends before
        /// the empty name that closes the list (inside a name or between two).
        /// </summary>
        public static string[] DecodeDropFiles(byte[] block)
        {
            // Untrusted data (any process can put a file list on the clipboard), so it is parsed here, within the block,
            // instead of by DragQueryFile, which follows the header's offset wherever it points.
            if (block is null) throw new ArgumentNullException(nameof(block));
            if (block.Length < 20) throw new InvalidOperationException("Clipboard file list is truncated.");
            uint start = BitConverter.ToUInt32(block, 0);
            bool wide = BitConverter.ToInt32(block, 16) != 0;
            if (start < 20 || start > block.Length) throw new InvalidOperationException("Clipboard file list has an invalid offset.");
            var files = new System.Collections.Generic.List<string>();
            int unit = wide ? 2 : 1, pos = (int)start;
            // Until the empty name: a block that ended between two names was returned as a complete (shorter) list.
            while (true)
            {
                int end = pos;
                while (end + unit <= block.Length && (wide ? block[end] | block[end + 1] : block[end]) != 0) end += unit;
                // A name the block cut off was returned as far as it went (C:\lo for C:\long-name.txt), naming another file.
                if (end + unit > block.Length) throw new InvalidOperationException("Clipboard file list is truncated.");
                if (end == pos) break;   // the empty name that ends the list
                // Raw code units, as the file system stores names: a lone surrogate (legal in an NTFS name) became U+FFFD,
                // naming a file that does not exist.
                files.Add(wide ? new string(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(block.AsSpan(pos, end - pos)))
                               : AnsiString(block, pos, end - pos));
                pos = end + unit;
            }
            return files.ToArray();
        }

        // UTF-16LE bytes of the string's code units as they are (lone surrogates included).
        private static byte[] RawUtf16(string s) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.AsSpan()).ToArray();

        // The system ANSI code page, as DragQueryFileA would read it.
        private static string AnsiString(byte[] bytes, int index, int count)
        {
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try { return Marshal.PtrToStringAnsi(handle.AddrOfPinnedObject() + index, count); }
            finally { handle.Free(); }
        }

        // Copies a clipboard format's whole block (bounded by its size) and closes the clipboard before the caller parses
        // it, so decoding a large or hostile block never keeps every other program from copying and pasting.
        private static byte[]? CopyBlock(uint format, string what)
        {
            if (!IsClipboardFormatAvailable(format)) return null;
            OpenOrThrow();
            try
            {
                IntPtr h = GetClipboardData(format);
                if (h == IntPtr.Zero) return null;
                IntPtr p = GlobalLock(h);
                if (p == IntPtr.Zero) return null;
                try
                {
                    ulong blockSize = GlobalSize(h).ToUInt64();
                    if (blockSize > (ulong)Array.MaxLength) throw new InvalidOperationException($"The clipboard {what} is too large.");
                    var bytes = new byte[(int)blockSize];
                    Marshal.Copy(p, bytes, 0, bytes.Length);
                    return bytes;
                }
                finally { GlobalUnlock(h); }
            }
            finally { CloseClipboard(); }
        }

        /// <summary>
        /// Puts a file list on the clipboard so Explorer's Paste copies those files (marked as a copy, not a cut). Paths
        /// should be absolute.
        /// </summary>
        public static void SetFileDropList(System.Collections.Generic.IEnumerable<string> paths)
        {
            if (paths is null) throw new ArgumentNullException(nameof(paths));
            var list = new System.Collections.Generic.List<string>();
            foreach (string p in paths)
            {
                if (string.IsNullOrEmpty(p) || p.IndexOf('\0') >= 0) throw new ArgumentException("Paths must be non-empty and contain no NUL.", nameof(paths));
                list.Add(p);
            }
            if (list.Count == 0) throw new ArgumentException("Need at least one path.", nameof(paths));
            // DROPFILES { DWORD pFiles; POINT pt; BOOL fNC; BOOL fWide; } then double-NUL-terminated UTF-16 paths.
            byte[] names = RawUtf16(string.Join("\0", list) + "\0\0");
            var data = new byte[20 + names.Length];
            BitConverter.GetBytes(20).CopyTo(data, 0);
            BitConverter.GetBytes(1).CopyTo(data, 16);
            names.CopyTo(data, 20);
            uint dropEffect = RegisterClipboardFormat("Preferred DropEffect");
            if (dropEffect == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClipboardFormat failed.");
            RunSta<object?>(() =>
            {
                SetData(new[] { (CF_HDROP, data), (dropEffect, BitConverter.GetBytes(1)) });   // DROPEFFECT_COPY
                return null;
            });
        }

        // ---------- images (CF_DIB) ----------

        /// <summary>True if the clipboard holds a bitmap image.</summary>
        public static bool ContainsImage() => IsClipboardFormatAvailable(CF_DIB);

        /// <summary>
        /// The clipboard image as BGRA top-down pixels, or null if there is none. Reads 24- and 32-bit DIBs (what screenshots
        /// and most apps put there); alpha is kept only when the source declares an alpha mask, otherwise set to 255.
        /// </summary>
        public static ScreenImage? GetImage() => RunSta<ScreenImage?>(() =>
        {
            byte[]? dib = CopyBlock(CF_DIB, "image");
            return dib is null ? null : DecodeDib(dib);
        });

        /// <summary>
        /// Puts an image (BGRA top-down) on the clipboard as a 32-bit DIB, pasteable into Paint, Word, Teams, etc. Each side
        /// may be at most 65536 pixels, the limit <see cref="DecodeDib"/> (and so <see cref="GetImage"/>) reads back.
        /// </summary>
        public static void SetImage(ScreenImage image)
        {
            if (image.Pixels is null) throw new ArgumentException("Image has no pixels.", nameof(image));
            int w = image.Width, h = image.Height;
            // The same limits DecodeDib applies, so an image that goes on the clipboard also comes off it.
            if (w > 1 << 16 || h > 1 << 16)
                throw new ArgumentException("Each side of the image must be at most 65536 pixels.", nameof(image));
            if (40 + (long)w * h * 4 > Array.MaxLength)
                throw new ArgumentException("The image is too large for one clipboard bitmap.", nameof(image));
            var dib = new byte[40 + w * h * 4];
            BitConverter.GetBytes(40).CopyTo(dib, 0);                                // BITMAPINFOHEADER
            BitConverter.GetBytes(w).CopyTo(dib, 4);
            BitConverter.GetBytes(h).CopyTo(dib, 8);                                 // positive = bottom-up (most compatible)
            BitConverter.GetBytes((short)1).CopyTo(dib, 12);
            BitConverter.GetBytes((short)32).CopyTo(dib, 14);
            BitConverter.GetBytes(w * h * 4).CopyTo(dib, 20);
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(image.Pixels, y * w * 4, dib, 40 + (h - 1 - y) * w * 4, w * 4);
            // An image with alpha 0 throughout (GDI bitmaps, which have none) would paste fully transparent in apps that
            // honour alpha.
            bool allTransparent = true;
            for (int i = 43; i < dib.Length && allTransparent; i += 4) allTransparent = dib[i] == 0;
            if (allTransparent) for (int i = 43; i < dib.Length; i += 4) dib[i] = 255;
            RunSta<object?>(() => { SetData(new[] { (CF_DIB, dib) }); return null; });
        }

        /// <summary>Decodes a CF_DIB payload (BITMAPINFOHEADER + pixels; 24/32-bit, BI_RGB or BI_BITFIELDS) to BGRA top-down.</summary>
        public static ScreenImage DecodeDib(byte[] dib)
        {
            // Untrusted data (any process can put a DIB on the clipboard): validate every field, compute sizes in long.
            if (dib is null) throw new ArgumentNullException(nameof(dib));
            if (dib.Length < 40) throw new InvalidOperationException("Clipboard DIB is truncated.");
            int headerSize = BitConverter.ToInt32(dib, 0), w = BitConverter.ToInt32(dib, 4), rawH = BitConverter.ToInt32(dib, 8);
            int bpp = BitConverter.ToInt16(dib, 14), compression = BitConverter.ToInt32(dib, 16), colorsUsed = BitConverter.ToInt32(dib, 32);
            if (headerSize < 40 || headerSize > dib.Length) throw new InvalidOperationException("Clipboard DIB has an invalid header size.");
            if (w <= 0 || rawH == 0 || rawH == int.MinValue || w > 1 << 16 || Math.Abs(rawH) > 1 << 16)
                throw new InvalidOperationException("Clipboard DIB has an invalid size.");
            if (bpp != 24 && bpp != 32) throw new NotSupportedException($"Clipboard DIBs of {bpp} bits per pixel are not supported.");
            if (compression != 0 && !(compression == 3 && bpp == 32)) throw new NotSupportedException("Compressed clipboard DIBs are not supported.");
            if (colorsUsed < 0 || colorsUsed > 256) throw new InvalidOperationException("Clipboard DIB has an invalid colour-table size.");
            int h = Math.Abs(rawH);
            bool hasAlpha = false;
            if (compression == 3)
            {
                // The three colour masks follow a 40-byte header, or sit inside a V2-V5 header (52 bytes or more) at the
                // same offset. A size between (44, say) put the masks across the header's end, and the mask bytes were
                // read as pixels.
                if (headerSize != 40 && headerSize < 52) throw new InvalidOperationException("Clipboard DIB has an invalid header size.");
                if (dib.Length < 52) throw new InvalidOperationException("Clipboard DIB is truncated.");
                uint r = BitConverter.ToUInt32(dib, 40), g = BitConverter.ToUInt32(dib, 44), b = BitConverter.ToUInt32(dib, 48);
                if (r != 0x00FF0000 || g != 0x0000FF00 || b != 0x000000FF)
                    throw new NotSupportedException("Only BGR-ordered 32-bit bitfield DIBs are supported.");
                hasAlpha = headerSize >= 56 && dib.Length >= 56 && BitConverter.ToUInt32(dib, 52) == 0xFF000000;
            }
            long offset = (long)headerSize + (compression == 3 && headerSize == 40 ? 12 : 0) + (long)colorsUsed * 4;
            long stride = ((long)w * bpp / 8 + 3) & ~3L;
            // The last row's pixels must be there, not its padding: a DIB ending at its last pixel was refused.
            if (offset + stride * (h - 1) + (long)w * (bpp / 8) > dib.Length) throw new InvalidOperationException("Clipboard DIB is truncated.");
            // A 24-bit DIB near the 2 GB array limit expands past it at 4 bytes a pixel.
            if ((long)w * h * 4 > Array.MaxLength) throw new InvalidOperationException("Clipboard DIB is too large to decode.");
            var pixels = new byte[(long)w * h * 4];
            for (int y = 0; y < h; y++)
            {
                long src = offset + (rawH > 0 ? h - 1 - y : y) * stride;
                for (int x = 0; x < w; x++)
                {
                    long sIdx = src + (long)x * (bpp / 8);
                    long d = ((long)y * w + x) * 4;
                    pixels[d] = dib[sIdx]; pixels[d + 1] = dib[sIdx + 1]; pixels[d + 2] = dib[sIdx + 2];
                    pixels[d + 3] = bpp == 32 && hasAlpha ? dib[sIdx + 3] : (byte)255;
                }
            }
            return new ScreenImage(w, h, pixels);
        }

        // Replaces the clipboard contents with the given formats in one open/empty/set/close.
        private static void SetData((uint Format, byte[] Bytes)[] items)
        {
            var handles = new IntPtr[items.Length];
            try
            {
                for (int i = 0; i < items.Length; i++)
                {
                    handles[i] = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)items[i].Bytes.Length);
                    if (handles[i] == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalAlloc failed.");
                    IntPtr target = GlobalLock(handles[i]);
                    if (target == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalLock failed.");
                    try { Marshal.Copy(items[i].Bytes, 0, target, items[i].Bytes.Length); }
                    finally { GlobalUnlock(handles[i]); }
                }
                OpenOrThrow();
                try
                {
                    EmptyOrThrow();
                    try
                    {
                        for (int i = 0; i < items.Length; i++)
                        {
                            if (SetClipboardData(items[i].Format, handles[i]) == IntPtr.Zero)
                                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetClipboardData failed.");
                            handles[i] = IntPtr.Zero;                                   // owned by the clipboard now
                        }
                    }
                    catch
                    {
                        // All or nothing: a failure part way left the formats already set (file paths with no drop effect).
                        EmptyClipboard();
                        throw;
                    }
                }
                finally { CloseClipboard(); }
            }
            finally
            {
                foreach (IntPtr h in handles) if (h != IntPtr.Zero) GlobalFree(h);
            }
        }

        private const uint CF_DIB = 8, CF_HDROP = 15;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterClipboardFormat(string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern UIntPtr GlobalSize(IntPtr hMem);

        // Clipboard work is most reliable on an STA thread; run each operation on a fresh one.
        private static T RunSta<T>(Func<T> func)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return func();

            T result = default!;
            ExceptionDispatchInfo? captured = null;
            var thread = new Thread(() =>
            {
                try { result = func(); }
                catch (Exception ex) { captured = ExceptionDispatchInfo.Capture(ex); }
            })
            { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            captured?.Throw();
            return result;
        }

        private static void OpenOrThrow()
        {
            for (int attempt = 0; attempt < OpenAttempts; attempt++)
            {
                if (OpenClipboard(IntPtr.Zero))
                    return;
                // Another process holds the clipboard: back off briefly. The one kind of Thread.Sleep the house rules allow: a
                // bounded retry inside a synchronous Win32 wrapper that takes no token (about 1 s in all).
                Thread.Sleep(OpenRetryDelayMs);
            }
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open the clipboard (held by another process).");
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalUnlock(IntPtr hMem);
    }
}
