using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Regressions from review round 353 (Windows satellite, twenty-fourth pass): each test failed before its fix.
    public sealed class WindowsReview353Tests
    {
        // ---------- SingleInstanceApp.Forward: a connect that succeeds as the wait runs out ----------

        // The cancel timer was due at once, so its cancel raced the pid read: the launch was lost (13 of 150) to a primary
        // that had accepted the connection and was alive, which Start neither retries nor takes over from.
        public void SingleInstance_ConnectAtTheDeadline_StillDelivers()
        {
            string id = "ToolBeltTest." + Guid.NewGuid().ToString("N");
            using var primary = SingleInstanceApp.Start(id, Array.Empty<string>());
            Check.True(primary.IsPrimary);
            var got = new BlockingCollection<string>();
            primary.SecondInstanceStarted += (_, e) => got.Add(string.Join("|", e.Args));
            var flags = BindingFlags.NonPublic | BindingFlags.Static;
            string pipe = (string)typeof(SingleInstanceApp).GetField("_pipeName", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(primary)!;
            MethodInfo forward = typeof(SingleInstanceApp).GetMethod("Forward", flags)!;
            Type deadlineType = typeof(SingleInstanceApp).GetNestedType("Deadline", BindingFlags.NonPublic)!;
            for (int t = 0; t < 150; t++)
            {
                // The listener builds its next pipe after each client: a zero-wait connect needs it up.
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (!Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith(@"\" + pipe, StringComparison.OrdinalIgnoreCase)))
                {
                    Check.True(wait.ElapsedMilliseconds < 5000, "the listener's pipe never came back");
                    Thread.Yield();
                }
                object deadline = Activator.CreateInstance(deadlineType, false, TimeSpan.Zero)!;
                var parameters = new object?[] { pipe, new[] { "launch", t.ToString(System.Globalization.CultureInfo.InvariantCulture) }, deadline, null };
                bool ok = (bool)forward.Invoke(null, parameters)!;
                Check.True(ok, $"trial {t}: sent = {parameters[3]}");
                Check.True(got.TryTake(out string? args, 5000), $"trial {t}: nothing delivered");
                Check.Equal("launch|" + t.ToString(System.Globalization.CultureInfo.InvariantCulture), args);
            }
        }

        // ---------- PowerScheme: a friendly name of an odd byte count ----------

        // The last byte of an odd-sized buffer was dropped ({0x41, 0, 0x42, 0, 0x43} read "AB"); RegistryKey reads it as
        // the low byte of a last code unit.
        public void PowerScheme_OddNameBuffer_KeepsTheLastByte()
        {
            var name = typeof(PowerScheme).GetMethod("Name", BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(byte[]) }, null)!;
            Check.Equal("ABC", (string)name.Invoke(null, new object[] { new byte[] { 0x41, 0, 0x42, 0, 0x43 } })!);
            Check.Equal("ABC", (string)name.Invoke(null, new object[] { new byte[] { 0x41, 0, 0x42, 0, 0x43, 0 } })!);
            Check.Equal("", (string)name.Invoke(null, new object[] { new byte[0] })!);
            var rng = new Random(3531);
            for (int trial = 0; trial < 5000; trial++)
            {
                var bytes = new byte[rng.Next(0, 40)];
                rng.NextBytes(bytes);
                // Code units little-endian, an odd last byte zero-padded, trailing NULs dropped.
                var units = new List<char>();
                for (int i = 0; i < bytes.Length; i += 2) units.Add((char)(bytes[i] | (i + 1 < bytes.Length ? bytes[i + 1] << 8 : 0)));
                while (units.Count > 0 && units[units.Count - 1] == '\0') units.RemoveAt(units.Count - 1);
                Check.Equal(new string(units.ToArray()), (string)name.Invoke(null, new object[] { bytes })!, BitConverter.ToString(bytes));
            }
        }

        // ---------- EventLogWriter: a name past the registry's 255-character limit ----------

        // RegistryKey rejected it with ParamName "name", a parameter of no method here. Unregistering has nothing to remove;
        // registering throws for the parameter, before the registry is touched.
        public void EventLogWriter_OverlongName_NamesTheParameter()
        {
            foreach (int length in new[] { 256, 300, 40000 })
            {
                string longName = new string('s', length);
                EventLogWriter.UnregisterSource(longName);
                EventLogWriter.UnregisterSource("ToolBeltReview353", log: longName);
                Check.Equal("source", Check.Throws<ArgumentException>(() => EventLogWriter.RegisterSource(longName)).ParamName);
                Check.Equal("log", Check.Throws<ArgumentException>(() => EventLogWriter.RegisterSource("ToolBeltReview353", log: longName)).ParamName);
                Check.False(EventLogWriter.IsSourceRegistered(longName));
            }
        }

        // ---------- FileAssociation.GetAssociatedExecutable: types whose files run themselves ----------

        // .exe answered "%1", the placeholder its open command ("%1" %*) starts with, as the executable's full path.
        public void FileAssociation_SelfRunningType_HasNoExecutable()
        {
            Check.Null(FileAssociation.GetAssociatedExecutable(".exe"));
            Check.Null(FileAssociation.GetAssociatedExecutable("exe"));
            foreach (string ext in new[] { ".exe", ".bat", ".cmd", ".com", ".txt", ".ini", ".log", ".xml", ".htm" })
            {
                string? command = FileAssociation.GetOpenCommand(ext), exe = FileAssociation.GetAssociatedExecutable(ext);
                if (exe == null) continue;
                Check.False(exe.TrimStart('"').StartsWith("%", StringComparison.Ordinal), $"{ext}: {exe} (command {command})");
            }
        }

        // ---------- StorageDeviceInfo.Describe: spellings that are not drives, and missing drives ----------

        // 1:\ and ß:\ (char.IsLetter) and a letter with no drive threw a bare Win32Exception; \\?\UNC\… was called an
        // unsupported device path where \\server\share is a network path.
        public void StorageDevice_NotADrive_ThrowsForThePath()
        {
            foreach (string p in new[] { @"1:\", @"ß:\x", @"\\?\ß:\x", @"\\.\ß:\x", @"\\?\1:\", @"é:", @"Ω:\a\b" })
                Check.Equal("path", Check.Throws<ArgumentException>(() => StorageDeviceInfo.Describe(p)).ParamName, p);
            foreach (string p in new[] { @"\\?\UNC\localhost\c$", @"\\.\UNC\localhost\c$\x", @"\\?\unc\server\share" })
            {
                var ex = Check.Throws<ArgumentException>(() => StorageDeviceInfo.Describe(p));
                Check.Equal("path", ex.ParamName, p);
                Check.True(ex.Message.StartsWith("Network paths", StringComparison.Ordinal), $"{p}: {ex.Message}");
            }

            // Every letter that is no drive at all (not even a remembered mapping).
            var present = new HashSet<char>(Environment.GetLogicalDrives().Select(d => char.ToUpperInvariant(d[0])));
            int missing = 0;
            for (char c = 'A'; c <= 'Z'; c++)
            {
                if (present.Contains(c) || StorageDeviceInfo.GetUncPath(c + @":\") != null) continue;
                missing++;
                Check.Throws<DriveNotFoundException>(() => StorageDeviceInfo.Describe(c + @":\"));
                Check.Throws<DriveNotFoundException>(() => StorageDeviceInfo.Describe(char.ToLowerInvariant(c) + @":\x\y"));
                Check.Throws<DriveNotFoundException>(() => StorageDeviceInfo.Describe(@"\\?\" + c + @":\x"));
            }
            Check.True(missing > 0, "no free drive letter to test");
            // A real drive still works.
            string system = Path.GetPathRoot(Environment.SystemDirectory)!;
            Check.Equal(system.TrimEnd('\\'), StorageDeviceInfo.Describe(system).Volume);
        }
    }
}
