// ToolBelt.Windows drop-in — Windows-only (net8.0-windows), self-contained (Win32 shlwapi).
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ToolBelt.Windows
{
    /// <summary>
    /// Looks up the program associated with a file extension via the Win32 <c>AssocQueryString</c> API.
    /// Read-only — it reports the current association without changing it. A method returns null only when
    /// the shell yields no value; note that for <i>unregistered</i> extensions Windows commonly supplies a
    /// fallback (the "Open With" chooser for the executable) rather than failing, so a non-null result does not
    /// by itself prove a real association. The extension may be given with or without a leading dot. One with a dot is
    /// read as the extension of a file named "a" followed by it, as the shell reads it: trailing spaces and dots are
    /// ignored, as Windows ignores them in file names (".txt " and ".txt." are .txt), and the type is what follows the last
    /// remaining dot ("..txt", " .txt", ". .txt", "x.txt" and "tar.gz" are .txt, .txt, .txt, .txt and .gz; ". txt" is
    /// ". txt", as in a. txt). One without a dot ignores leading spaces too (" txt" is .txt). One that is nothing else
    /// (" ", ".", "..") throws <see cref="ArgumentException"/>.
    /// </summary>
    public static class FileAssociation
    {
        /// <summary>
        /// The full path of the program file the shell names for this extension's open command (the "Open With" chooser if
        /// unregistered). For a command run through rundll32 that is the DLL (cryptext.dll for .cer), not rundll32.exe. Null
        /// for a type whose files run themselves (.exe, .bat, .cmd, .com: their open command is <c>"%1" %*</c>), or when the
        /// shell yields nothing (a command whose program no longer exists).
        /// </summary>
        public static string? GetAssociatedExecutable(string extension)
        {
            string? exe = Query(ASSOCSTR_EXECUTABLE, extension);
            // The shell answers with the command's first token, which for these is the placeholder "%1", not a path.
            return exe != null && exe.Length == 2 && exe[0] == '%' ? null : exe;
        }

        /// <summary>The friendly display name of the default app (e.g. "Notepad"), or null if none.</summary>
        public static string? GetFriendlyAppName(string extension) => Query(ASSOCSTR_FRIENDLYAPPNAME, extension);

        /// <summary>The command line used to open the file (with argument placeholders), or null if none.</summary>
        public static string? GetOpenCommand(string extension) => Query(ASSOCSTR_COMMAND, extension);

        /// <summary>The ProgID associated with the extension (e.g. "txtfile"), or null if none.</summary>
        public static string? GetProgId(string extension) => Query(ASSOCSTR_PROGID, extension);

        private static string? Query(int str, string extension)
        {
            if (extension is null) throw new ArgumentNullException(nameof(extension));
            if (extension.Length == 0) throw new ArgumentException("Extension must not be empty.", nameof(extension));
            // The API ends the text at a NUL: .txt + NUL + "x" answered for .txt.
            if (extension.IndexOf('\0') >= 0) throw new ArgumentException("Extension must not contain a NUL character.", nameof(extension));
            // A path is not an extension: C:\x\y.txt was queried as ".C:\x\y.txt", and the shell answered for .txt.
            if (extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Extension must not contain path separators or other characters invalid in a file name.", nameof(extension));
            // ".txt " and ".txt." were answered as unknown types, though a file named a.txt. is a .txt file to Windows.
            string trimmed = extension.TrimEnd(' ', '.');
            // "..txt", " .txt" and ". .txt" were answered as unknown types, though a..txt, "a .txt" and "a. .txt" are .txt
            // files: the shell's type is what follows a name's last dot.
            int dot = trimmed.LastIndexOf('.');
            string name = dot >= 0 ? trimmed.Substring(dot + 1) : trimmed.TrimStart(' ');
            if (name.Length == 0)
                throw new ArgumentException("Extension must name a type: it is blank, or only dots.", nameof(extension));
            string assoc = "." + name;

            uint length = 0;
            // First call: ask for the required buffer length.
            int hr = AssocQueryString(ASSOCF_NONE, str, assoc, null, null, ref length);
            if (length == 0)
                return null; // no association
            var sb = new StringBuilder((int)length);
            hr = AssocQueryString(ASSOCF_NONE, str, assoc, null, sb, ref length);
            if (hr != 0)
                return null; // S_OK == 0; anything else means not found / not available
            string value = sb.ToString();
            return value.Length == 0 ? null : value;
        }

        private const int ASSOCF_NONE = 0;
        private const int ASSOCSTR_COMMAND = 1;
        private const int ASSOCSTR_EXECUTABLE = 2;
        private const int ASSOCSTR_FRIENDLYAPPNAME = 4;
        private const int ASSOCSTR_PROGID = 20;   // (11 is ASSOCSTR_INFOTIP, a property list)

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, SetLastError = false)]
        private static extern int AssocQueryString(
            int flags, int str, string pszAssoc, string? pszExtra, StringBuilder? pszOut, ref uint pcchOut);
    }
}
