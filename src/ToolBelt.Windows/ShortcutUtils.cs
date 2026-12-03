// ToolBelt.Windows drop-in — Windows-only (net8.0-windows), self-contained (COM IShellLink).
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace ToolBelt.Windows
{
    /// <summary>The contents of a Windows <c>.lnk</c> shortcut.</summary>
    public readonly struct ShortcutInfo
    {
        internal ShortcutInfo(string target, string arguments, string workingDirectory, string description, string iconPath, int iconIndex)
        {
            TargetPath = target;
            Arguments = arguments;
            WorkingDirectory = workingDirectory;
            Description = description;
            IconPath = iconPath;
            IconIndex = iconIndex;
        }

        /// <summary>
        /// The target: a file path, or for a URL or shell-namespace target (<c>https://…</c>, the Recycle Bin) its shell
        /// parsing name (<c>https://…</c>, <c>::{645FF040-…}</c>), which <see cref="ShortcutUtils.Create"/> takes back.
        /// </summary>
        public string TargetPath { get; }
        public string Arguments { get; }
        public string WorkingDirectory { get; }
        public string Description { get; }
        public string IconPath { get; }
        public int IconIndex { get; }

        public override string ToString() =>
            string.IsNullOrEmpty(Arguments) ? TargetPath ?? "" : $"{TargetPath} {Arguments}";
    }

    /// <summary>
    /// Creates and reads Windows shell shortcuts (<c>.lnk</c>) through the shell's <c>IShellLink</c> COM
    /// interface — no WScript / third-party dependency. <see cref="Create"/> writes a shortcut file;
    /// <see cref="Read"/> parses one back into a <see cref="ShortcutInfo"/>. The shell stores at most 259 characters
    /// of target path, 1,023 of arguments and 260 of each other field, so <see cref="Create"/> rejects anything longer;
    /// the shortcut file's own full path is limited to 259 characters too. <see cref="Read"/> gives a longer field from
    /// another tool's file as the shell does, cut to 260 characters (arguments whole), and the fields after it whole.
    /// Paths must not be empty or blank, and no value may contain a NUL (the shell
    /// ends each one there).
    /// </summary>
    public static class ShortcutUtils
    {
        private const int MaxPath = 260;                // the shell's per-field limit (a target must also leave room for its NUL)
        private const int MaxArguments = 1024;          // INFOTIPSIZE, with the NUL
        private const int ReadBuffer = 1024;
        private const uint SlgpRawPath = 0x4;

        private static void CheckPath(string path, string paramName)
        {
            // A blank path threw COM's bare "Value does not fall within the expected range" (Read: ParamName "path").
            if (path.Trim().Length == 0) throw new ArgumentException("The path must not be empty or blank.", paramName);
            CheckNoNul(path, paramName);
        }

        // The shortcut file itself: IPersistFile cuts its name at MAX_PATH, so Save of a 395-character path returned
        // normally after overwriting whatever file the first 259 characters named (and Load read that file).
        private static void CheckShortcutPath(string path)
        {
            CheckPath(path, "shortcutPath");
            string full;
            try { full = System.IO.Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is System.IO.PathTooLongException)
            {
                throw new ArgumentException("The shortcut path is not valid: " + ex.Message, "shortcutPath", ex);
            }
            if (full.Length >= MaxPath) throw new ArgumentException($"The shell reads and writes a shortcut file path of at most {MaxPath - 1} characters.", "shortcutPath");
            // .NET Core's GetFullPath no longer refuses characters a file name cannot hold: "a|b.lnk" reached the shell and
            // came out as FileNotFoundException (ERROR_INVALID_NAME).
            int start = full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal) ? 4 : 0;
            for (int i = start; i < full.Length; i++)
                if (full[i] < ' ' || full[i] == '<' || full[i] == '>' || full[i] == '|' || full[i] == '"' || full[i] == '*' || full[i] == '?')
                    throw new ArgumentException($"The shortcut path holds a character a file name cannot have (U+{(int)full[i]:X4}).", "shortcutPath");
        }

        // The shell rooted a relative target at the drive root (sub\x.exe, ..\x.exe and \sub\x.exe all became C:\...) and
        // a bare name it could not find on the PATH at the Desktop.
        private static string ResolveTarget(string target)
        {
            // The shell refuses the extended-length prefix (E_INVALIDARG): \\?\C:\x.exe is C:\x.exe, \\?\UNC\s\x is \\s\x.
            // The device prefix \\.\ the same: \\.\C:\x.exe was written as \\C:\x.exe, a share on a server named "C:".
            // Either separator: //?/C:/x.exe and //./C:/x.exe name the same file, and were refused.
            if (target.Length >= 4 && IsSeparator(target[0]) && IsSeparator(target[1]) && (target[2] == '?' || target[2] == '.') && IsSeparator(target[3]))
            {
                string rest = target.Substring(4);
                if (rest.Length >= 4 && rest.StartsWith("UNC", StringComparison.OrdinalIgnoreCase) && IsSeparator(rest[3]))
                    target = @"\\" + rest.Substring(4);
                else if (rest.Length > 2 && rest[1] == ':')
                    target = rest;
            }
            // A shell item's parsing name, as Read reports one (::{645FF040-...}), was resolved as a relative file name.
            if (target.IndexOf('%') >= 0 || target.StartsWith("::", StringComparison.Ordinal) || System.IO.Path.IsPathFullyQualified(target))
                return target;
            // A scheme or a shell namespace ("shell:", "https://") is not a file path. A colon after a separator is not a
            // scheme: sub\a:b (a stream of a relative file) was kept as written, and the shell refused it.
            int colon = target.IndexOf(':');
            if (colon > 1 && target.IndexOfAny(new[] { '\\', '/' }, 0, colon) < 0) return target;
            string full;
            try { full = System.IO.Path.GetFullPath(target); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is System.IO.PathTooLongException)
            {
                throw new ArgumentException("The target path is not valid: " + ex.Message, "targetPath", ex);
            }
            bool bare = target.IndexOfAny(new[] { '\\', '/' }) < 0 && colon < 0;
            return !bare || System.IO.File.Exists(full) || System.IO.Directory.Exists(full) ? full : target;
        }

        private static bool IsSeparator(char c) => c == '\\' || c == '/';

        private static void CheckNoNul(string? value, string paramName)
        {
            if (value != null && value.IndexOf('\0') >= 0) throw new ArgumentException("The value must not contain a NUL character.", paramName);
        }

        /// <summary>
        /// Creates (or overwrites) a shortcut at <paramref name="shortcutPath"/> pointing at <paramref name="targetPath"/>.
        /// An <paramref name="iconIndex"/> without an <paramref name="iconPath"/> picks that icon from the target. A
        /// relative target is resolved against the current directory, as <c>Process.Start</c> does (the shell put
        /// <c>sub\x.exe</c> at the drive root); a bare file name is too when that file exists, and is otherwise left for
        /// the shell to find on the PATH. A target holding <c>%</c> is kept as written for the shell to expand.
        /// </summary>
        public static void Create(
            string shortcutPath, string targetPath,
            string? arguments = null, string? workingDirectory = null, string? description = null,
            string? iconPath = null, int iconIndex = 0)
        {
            if (shortcutPath is null) throw new ArgumentNullException(nameof(shortcutPath));
            if (targetPath is null) throw new ArgumentNullException(nameof(targetPath));
            // An empty target wrote a shortcut to nothing; an empty path threw DirectoryNotFoundException; a NUL cut any value
            // short (a shortcut path with one wrote the file named by its first part).
            CheckShortcutPath(shortcutPath);
            CheckPath(targetPath, nameof(targetPath));
            CheckNoNul(arguments, nameof(arguments));
            CheckNoNul(workingDirectory, nameof(workingDirectory));
            CheckNoNul(description, nameof(description));
            CheckNoNul(iconPath, nameof(iconPath));
            targetPath = ResolveTarget(targetPath);
            if (targetPath.Length >= MaxPath) throw TooLong(nameof(targetPath), MaxPath - 1);
            // SetArguments takes up to INFOTIPSIZE (1,024) characters with the NUL since Vista; 261 to 1,023 were refused.
            if (arguments?.Length >= MaxArguments) throw TooLong(nameof(arguments), MaxArguments - 1);
            if (workingDirectory?.Length > MaxPath) throw TooLong(nameof(workingDirectory), MaxPath);
            if (description?.Length > MaxPath) throw TooLong(nameof(description), MaxPath);
            if (iconPath?.Length > MaxPath) throw TooLong(nameof(iconPath), MaxPath);

            IShellLinkW link = NewShellLink();
            try
            {
                // The shell's own refusal (E_INVALIDARG) came out as an ArgumentException naming no parameter.
                try { link.SetPath(targetPath); }
                catch (ArgumentException ex) { throw new ArgumentException("The shell does not accept this target: " + ex.Message, nameof(targetPath), ex); }
                if (!string.IsNullOrEmpty(arguments)) link.SetArguments(arguments);
                if (!string.IsNullOrEmpty(workingDirectory)) link.SetWorkingDirectory(workingDirectory);
                if (!string.IsNullOrEmpty(description)) link.SetDescription(description);
                // An index alone was dropped (it read back as 0); the shell's default icon file is the target.
                if (!string.IsNullOrEmpty(iconPath)) link.SetIconLocation(iconPath, iconIndex);
                else if (iconIndex != 0) link.SetIconLocation(targetPath, iconIndex);

                ((IPersistFile)link).Save(shortcutPath, true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        /// <summary>
        /// Reads the shortcut at <paramref name="shortcutPath"/> into a <see cref="ShortcutInfo"/>. Throws
        /// <see cref="System.IO.InvalidDataException"/> if the file is not a readable shortcut, or is cut short. A missing
        /// file throws <see cref="System.IO.FileNotFoundException"/>, and a directory or a file that cannot be opened
        /// <see cref="UnauthorizedAccessException"/> or <see cref="System.IO.IOException"/>.
        /// </summary>
        public static ShortcutInfo Read(string shortcutPath)
        {
            if (shortcutPath is null) throw new ArgumentNullException(nameof(shortcutPath));
            CheckShortcutPath(shortcutPath);

            // A file shorter than the 76-byte link header (an empty one after a failed write) loaded as a shortcut with no
            // target, where text or random bytes are refused.
            var file = new System.IO.FileInfo(shortcutPath);
            if (file.Exists && file.Length < 0x4C) throw new System.IO.InvalidDataException("The file is not a readable shortcut.");
            var stored = new StoredString?[5];
            int longest = 0;
            if (file.Exists && !IsWhole(shortcutPath, stored, out longest)) throw new System.IO.InvalidDataException("The shortcut file is cut short.");
            IShellLinkW link = NewShellLink();
            try
            {
                // A corrupt file came out as a bare COMException: E_FAIL, or ERROR_NOT_FOUND for a valid header over zeros.
                // A missing or locked file is not a COMException (FileNotFoundException, IOException) and passes through.
                try { ((IPersistFile)link).Load(shortcutPath, 0 /* STGM_READ */); }
                catch (Exception ex) when (ex is COMException || ex is ArgumentException)
                {
                    throw new System.IO.InvalidDataException("The file is not a readable shortcut.", ex);
                }

                // Buffers larger than the longest string the file stores: a MAX_PATH buffer silently cut a 260-character field
                // short, and a fixed 1,024 cut longer arguments (another tool, or the shell itself, writes them) at 1,023.
                int size = Math.Max(ReadBuffer, longest + 1);
                var buffer = new StringBuilder(size);
                link.GetPath(buffer, buffer.Capacity, IntPtr.Zero, SlgpRawPath);
                string target = buffer.ToString();
                // A URL or shell-namespace target is stored as an item ID list with no file path: https://x read back as "".
                if (target.Length == 0) target = ParsingName(link) ?? "";
                // The shell cuts a path it builds from an item ID list at 259 characters with no error, whatever the
                // buffer: a 2,012-character target read back as its first 259. The list's parsing name is whole.
                else if (target.Length >= MaxPath - 1 && ParsingName(link) is string whole && whole.Length > target.Length
                    && whole.StartsWith(target, StringComparison.OrdinalIgnoreCase)) target = whole;

                // The shell resolves an "@file,-id" string in the arguments, working directory and icon location too:
                // arguments "@response.rsp" threw a bare COMException (E_FAIL) out of Read, and such an icon path read back
                // as "". A stored field starting with '@' is returned as stored, as the description is.
                // The shell reads at most 260 characters of the description, relative path and working directory and reads
                // on from there, mid-field: a 261-character description gave arguments "\u0004ARGS\u000BC:\ICON.ico" (the
                // next fields' counts as text) and no icon. After such a field every field is taken as stored.
                bool shifted = false;
                for (int field = 0; field < StoredArguments; field++) if (stored[field] is StoredString f && f.Length > MaxPath) shifted = true;
                string? AsStored(int field) =>
                    stored[field] is StoredString f && (shifted || f.Text.StartsWith('@')) ? Cut(f.Text, field) : null;

                buffer = new StringBuilder(size);
                string args = AsStored(StoredArguments) ?? Get(() => link.GetArguments(buffer, buffer.Capacity));

                buffer = new StringBuilder(size);
                string workDir = AsStored(StoredWorkingDirectory) ?? Get(() => link.GetWorkingDirectory(buffer, buffer.Capacity));
                string Get(Action read) { read(); return buffer.ToString(); }

                // As stored: the shell resolves an "@file,-id" description, so a resource it could not load threw a bare
                // COMException (E_FAIL) out of Read, and one it could came back as the resource's text, not what was set.
                string description;
                StoredString? name = stored[StoredName];
                if (name is null) description = "";
                // The stored code units as they are: Encoding.Unicode turned a lone surrogate into U+FFFD, where every
                // other field kept it.
                // And an ANSI one starting with '@' as the other fields: the shell resolved it there, so
                // "@%SystemRoot%\system32\shell32.dll,-21769" read back as "Desktop" from an ANSI file only.
                // Cut where the shell cuts it: a 261-character Unicode description read back whole, where the shell (and the
                // same file in ANSI) gave 260, and Create refused it.
                else if (name.Unicode || name.Text.StartsWith('@')) description = Cut(name.Text, StoredName);
                else
                {
                    buffer = new StringBuilder(size);
                    try { link.GetDescription(buffer, buffer.Capacity); description = buffer.ToString(); }
                    catch (COMException) { description = name.Text; }
                }

                buffer = new StringBuilder(size);
                link.GetIconLocation(buffer, buffer.Capacity, out int iconIndex);
                string iconPath = AsStored(StoredIconLocation) ?? buffer.ToString();

                return new ShortcutInfo(target, args, workDir, description, iconPath, iconIndex);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        // Whether a file with a shortcut header holds every structure its flags announce, through the terminal block
        // ([MS-SHLLINK] 2.1 to 2.5). The shell loads a cut-short file without complaint: cut anywhere from byte 77 on, a
        // shortcut read back as the Desktop, an empty target, a made-up CLSID or half a folder name. Another header is
        // left to the shell, which refuses it.
        private sealed class StoredString
        {
            public StoredString(byte[] bytes, bool unicode) { Bytes = bytes; Unicode = unicode; }
            public byte[] Bytes { get; }
            public bool Unicode { get; }
            // In characters, as the file counts them.
            public int Length => Unicode ? Bytes.Length / 2 : Bytes.Length;
            // The stored code units as they are (Encoding.Unicode turned a lone surrogate into U+FFFD). ANSI text in the
            // ANSI code page, as the shell reads every other field: Latin-1 read byte 0x80 as U+0080 where the shell gives €.
            // Up to the first NUL, where the shell ends each field: the stored ones kept it ("Da\0b" beside arguments "Ar"
            // from the same file), and Create refused what Read gave back.
            public string Text { get { string t = Unicode ? new string(MemoryMarshal.Cast<byte, char>(Bytes)) : Ansi(Bytes); int nul = t.IndexOf('\0'); return nul < 0 ? t : t.Substring(0, nul); } }
        }

        // A stored field as the shell gives it: at most 260 characters, but for the arguments (an icon location of 418
        // starting with '@' read back whole, where the same one without it came back as its first 260, and Create refused
        // it).
        private static string Cut(string text, int field) =>
            field != StoredArguments && text.Length > MaxPath ? text.Substring(0, MaxPath) : text;

        // StringData fields in file order ([MS-SHLLINK] 2.4), indexes into IsWhole's stored strings.
        private const int StoredName = 0, StoredWorkingDirectory = 2, StoredArguments = 3, StoredIconLocation = 4;

        // Also fills the stored strings (description, relative path, working directory, arguments, icon location; each null
        // when absent or the header is not a link's) and gives the longest one's length in characters.
        private static bool IsWhole(string path, StoredString?[] stored, out int longest)
        {
            longest = 0;
            using var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
            long length = fs.Length;
            var header = new byte[0x4C];
            if (Fill(fs, header) < header.Length) return false;
            if (BitConverter.ToUInt32(header, 0) != 0x4C || new Guid(new ReadOnlySpan<byte>(header, 4, 16)) != LinkClsid) return true;
            uint flags = BitConverter.ToUInt32(header, 20);
            long at = 0x4C;
            var size = new byte[4];
            bool Read(int bytes, out uint value)
            {
                value = 0;
                if (at + bytes > length) return false;
                fs.Position = at;
                if (Fill(fs, size, bytes) < bytes) return false;
                value = bytes == 2 ? BitConverter.ToUInt16(size, 0) : BitConverter.ToUInt32(size, 0);
                return true;
            }
            if ((flags & 0x1) != 0)   // HasLinkTargetIDList: a 2-byte size, then the list
            {
                if (!Read(2, out uint n)) return false;
                at += 2 + n;
            }
            if ((flags & 0x2) != 0)   // HasLinkInfo: a 4-byte size that counts itself
            {
                if (!Read(4, out uint n) || n < 4) return false;
                at += n;
            }
            int unit = (flags & 0x80) != 0 ? 2 : 1;   // IsUnicode
            for (int field = 0; field < 5; field++)   // name, relative path, working directory, arguments, icon location
                if ((flags & (0x4u << field)) != 0)
                {
                    if (!Read(2, out uint n)) return false;
                    longest = Math.Max(longest, (int)n);
                    if (at + 2 + (long)n * unit > length) return false;
                    var bytes = new byte[n * unit];
                    fs.Position = at + 2;
                    if (Fill(fs, bytes) < bytes.Length) return false;
                    stored[field] = new StoredString(bytes, unit == 2);
                    at += 2 + (long)n * unit;
                }
            while (true)   // extra data blocks, each a 4-byte size that counts itself, ended by one under 4
            {
                if (!Read(4, out uint n)) return false;
                if (n < 4) return true;
                at += n;
            }
        }

        private static int Fill(System.IO.Stream s, byte[] buffer, int count = -1)
        {
            if (count < 0) count = buffer.Length;
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buffer, got, count - got);
                if (n == 0) break;
                got += n;
            }
            return got;
        }

        private static readonly Guid LinkClsid = new Guid("00021401-0000-0000-C000-000000000046");

        private static string? ParsingName(IShellLinkW link)
        {
            IntPtr pidl = IntPtr.Zero, name = IntPtr.Zero;
            try
            {
                link.GetIDList(out pidl);
                if (pidl == IntPtr.Zero || SHGetNameFromIDList(pidl, SigdnDesktopAbsoluteParsing, out name) != 0 || name == IntPtr.Zero)
                    return null;
                return Marshal.PtrToStringUni(name);
            }
            catch (COMException) { return null; }
            finally
            {
                if (name != IntPtr.Zero) Marshal.FreeCoTaskMem(name);
                if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
            }
        }

        private const uint SigdnDesktopAbsoluteParsing = 0x80028000;

        // ANSI bytes as the shell decodes them (CP_ACP).
        private static string Ansi(byte[] bytes)
        {
            if (bytes.Length == 0) return "";
            int n = MultiByteToWideChar(0, 0, bytes, bytes.Length, null, 0);
            if (n <= 0) return Encoding.Latin1.GetString(bytes);
            var chars = new char[n];
            n = MultiByteToWideChar(0, 0, bytes, bytes.Length, chars, n);
            return n <= 0 ? Encoding.Latin1.GetString(bytes) : new string(chars, 0, n);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]   // the chars are UTF-16 (the default marshals them as ANSI)
        private static extern int MultiByteToWideChar(uint codePage, uint flags, byte[] multiByte, int count, [Out] char[]? wide, int wideCount);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdnName, out IntPtr ppszName);

        private static ArgumentException TooLong(string param, int max) =>
            new ArgumentException($"A shortcut stores at most {max} characters here.", param);

        private static IShellLinkW NewShellLink()
        {
            Type? t = Type.GetTypeFromCLSID(CLSID_ShellLink);
            if (t is null)
                throw new InvalidOperationException("Shell link COM class is unavailable.");
            return (IShellLinkW)Activator.CreateInstance(t)!;
        }

        private static readonly Guid CLSID_ShellLink = new Guid("00021401-0000-0000-C000-000000000046");

        [ComImport]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [Guid("0000010B-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, int dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile(out IntPtr ppszFileName);
        }
    }
}
