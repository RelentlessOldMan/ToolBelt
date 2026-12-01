// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DiagnosticsProcess = System.Diagnostics.Process; // avoid clash with the ToolBelt.Process namespace

namespace ToolBelt.Diagnostics
{
    /// <summary>
    /// A one-call snapshot of everything worth putting in a bug report — application and runtime versions,
    /// OS, processor count and architecture, working set, culture, current directory, uptime, command line
    /// and a curated set of environment variables. Every support request wants this and nobody has it ready.
    /// Environment variables are NOT dumped wholesale (that leaks secrets): pass the names you want, or accept
    /// the small non-sensitive default set.
    /// </summary>
    public sealed class EnvironmentReport
    {
        private static readonly string[] DefaultVariableNames =
            { "OS", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "LANG", "DOTNET_ENVIRONMENT" };

        public DateTimeOffset CapturedAt { get; private set; }
        public string? ApplicationVersion { get; private set; }
        public string RuntimeVersion { get; private set; } = "";
        public string FrameworkDescription { get; private set; } = "";
        public string OSDescription { get; private set; } = "";
        public Architecture OSArchitecture { get; private set; }
        public Architecture ProcessArchitecture { get; private set; }
        public int ProcessorCount { get; private set; }
        public bool Is64BitProcess { get; private set; }
        public bool Is64BitOperatingSystem { get; private set; }
        public long WorkingSetBytes { get; private set; }
        public TimeSpan Uptime { get; private set; }
        public string MachineName { get; private set; } = "";
        public string UserName { get; private set; } = "";
        public string CurrentDirectory { get; private set; } = "";
        public string CommandLine { get; private set; } = "";
        public string Culture { get; private set; } = "";
        public string UICulture { get; private set; } = "";
        public IReadOnlyDictionary<string, string> EnvironmentVariables { get; private set; } = new Dictionary<string, string>();

        // Names are case-insensitive only on Windows: elsewhere PATH and path are two variables, and one dictionary
        // ignoring case kept just one of them.
        internal static Dictionary<string, string> CollectVariables(IEnumerable<string> names, Func<string, string?> get, bool windows)
        {
            var vars = new Dictionary<string, string>(windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (string name in names)
            {
                // The OS reads a name only up to a NUL: "PATH\0X" was reported with PATH's value. No variable has one. Nor
                // an '=' past the first character (Windows keeps hidden ones such as "=C:"): "A=B" matched the entry
                // "A=B=val" of variable A, reporting "val" for a variable that does not exist.
                if (name.IndexOf('\0') >= 0 || name.IndexOf('=', 1) >= 0) continue;
                string? value = get(name);
                if (value != null) vars[name] = value;
            }
            return vars;
        }

        /// <summary>Captures the current environment. Supply variable names to include, or null for the default safe set.</summary>
        public static EnvironmentReport Capture(IReadOnlyCollection<string>? environmentVariableNames = null)
        {
            // A null name threw from the BCL, naming its own parameter ("variable").
            if (environmentVariableNames != null)
                foreach (string name in environmentVariableNames)
                    if (string.IsNullOrEmpty(name))
                        throw new ArgumentException("Variable names must not be null or empty.", nameof(environmentVariableNames));
            long workingSet = 0;
            TimeSpan uptime = TimeSpan.Zero;
            try
            {
                using DiagnosticsProcess process = DiagnosticsProcess.GetCurrentProcess();
                workingSet = process.WorkingSet64;
                uptime = DateTime.UtcNow - process.StartTime.ToUniversalTime(); // local times would be off by an hour across a DST change
                if (uptime < TimeSpan.Zero) uptime = TimeSpan.Zero;
            }
            catch { /* some hosts restrict process self-inspection */ }

            Dictionary<string, string> vars = CollectVariables(environmentVariableNames ?? DefaultVariableNames,
                Environment.GetEnvironmentVariable, RuntimeInformation.IsOSPlatform(OSPlatform.Windows));

            return new EnvironmentReport
            {
                CapturedAt = DateTimeOffset.Now,
                ApplicationVersion = (Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly()).GetName().Version?.ToString(),
                RuntimeVersion = Environment.Version.ToString(),
                FrameworkDescription = RuntimeInformation.FrameworkDescription,
                OSDescription = RuntimeInformation.OSDescription,
                OSArchitecture = RuntimeInformation.OSArchitecture,
                ProcessArchitecture = RuntimeInformation.ProcessArchitecture,
                ProcessorCount = Environment.ProcessorCount,
                Is64BitProcess = Environment.Is64BitProcess,
                Is64BitOperatingSystem = Environment.Is64BitOperatingSystem,
                WorkingSetBytes = workingSet,
                Uptime = uptime,
                MachineName = SafeGet(() => Environment.MachineName),
                UserName = SafeGet(() => Environment.UserName),
                CurrentDirectory = SafeGet(() => Environment.CurrentDirectory),
                CommandLine = SafeGet(() => Environment.CommandLine),
                Culture = CultureInfo.CurrentCulture.Name,
                UICulture = CultureInfo.CurrentUICulture.Name,
                EnvironmentVariables = vars,
            };
        }

        /// <summary>A readable multi-line report suitable for pasting into a bug report.</summary>
        public string ToText()
        {
            var sb = new StringBuilder();
            // A value of several lines (an environment variable, the command line, a directory name) had its later lines
            // at column 0, where they read as entries of their own; they are indented.
            void Line(string label, object? value)
            {
                sb.Append(label).Append(": ");
                AppendLines(sb, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty, "  ");
                sb.AppendLine();
            }

            Line("Captured", CapturedAt.ToString("o", CultureInfo.InvariantCulture));
            Line("Application version", ApplicationVersion);
            Line("Runtime version", RuntimeVersion);
            Line("Framework", FrameworkDescription);
            Line("OS", OSDescription);
            Line("OS architecture", OSArchitecture);
            Line("Process architecture", ProcessArchitecture);
            Line("64-bit process / OS", $"{Is64BitProcess} / {Is64BitOperatingSystem}");
            Line("Processors", ProcessorCount);
            Line("Working set", WorkingSetBytes + " bytes");
            Line("Uptime", Uptime);
            Line("Machine", MachineName);
            Line("User", UserName);
            Line("Current directory", CurrentDirectory);
            Line("Command line", CommandLine);
            Line("Culture / UI culture", $"{Culture} / {UICulture}");
            if (EnvironmentVariables.Count > 0)
            {
                sb.AppendLine("Environment:");
                foreach (var kv in EnvironmentVariables)
                {
                    sb.Append("  ");
                    AppendLines(sb, kv.Key ?? string.Empty, "    ");
                    sb.Append(" = ");
                    AppendLines(sb, kv.Value ?? string.Empty, "    ");
                    sb.AppendLine();
                }
            }
            // Only the last line break: trimming all white space changed the last value ("value  " came out "value").
            sb.Length -= Environment.NewLine.Length;
            return sb.ToString();
        }

        // Appends text, each later line of it (after CR LF, CR or LF) starting with the indent. An empty line gets none: a
        // value ending in a line break, or with a blank line, wrote lines of only spaces (as ExceptionUtils did).
        private static void AppendLines(StringBuilder sb, string text, string indent)
        {
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '\r' && c != '\n') continue;
                sb.Append(text, start, i - start).AppendLine();
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                start = i + 1;
                if (start < text.Length && text[start] != '\r' && text[start] != '\n') sb.Append(indent);
            }
            sb.Append(text, start, text.Length - start);
        }

        private static string SafeGet(Func<string> read)
        {
            try { return read() ?? string.Empty; }
            catch { return string.Empty; }
        }
    }
}
