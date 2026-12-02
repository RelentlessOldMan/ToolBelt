using System;
using System.IO;
using System.Reflection;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Review round 269 (Windows satellite, pass 19) regressions.
    public sealed class WindowsReview269Tests
    {
        // ---------- DriveAndVolumeInfo.GetSpace ----------

        // .NET does not lengthen a \\.\ path, so File.Exists said no to a file past 260 characters written that way (or
        // as //./ or //?/), and the file's name went to the API with a backslash added: Win32Exception, where the same
        // file spelled plainly or with \\?\, and the same long directory in every spelling, worked.
        public void GetSpace_LongFileWithADevicePrefix_Works()
        {
            string root = Path.Combine(Path.GetTempPath(), "ToolBelt.Windows.Tests." + Guid.NewGuid().ToString("N"));
            string dir = root;
            while (dir.Length < 320) dir += @"\" + new string('d', 60);
            string file = dir + @"\f.txt";
            Directory.CreateDirectory(@"\\?\" + dir);
            try
            {
                File.WriteAllText(@"\\?\" + file, "x");
                long total = DriveAndVolumeInfo.GetSpace(Path.GetPathRoot(root)!).TotalBytes;
                foreach (string path in new[]
                {
                    file, @"\\?\" + file, @"\\.\" + file, "//./" + file.Replace('\\', '/'), "//?/" + file.Replace('\\', '/'),
                    @"\\.\" + dir, @"\\.\" + dir + @"\..\" + Path.GetFileName(dir) + @"\f.txt",
                })
                    Check.Equal(total, DriveAndVolumeInfo.GetSpace(path).TotalBytes, path.Substring(0, 12) + "… (" + path.Length + ")");
            }
            finally
            {
                Directory.Delete(@"\\?\" + root, true);
            }
        }

        // ---------- PowerStatus ----------

        private static PowerStatusInfo FromRaw(byte ac, byte flag, byte percent, uint lifeTime)
        {
            Type? raw = typeof(PowerStatus).GetNestedType("SYSTEM_POWER_STATUS", BindingFlags.NonPublic);
            MethodInfo? m = typeof(PowerStatus).GetMethod("FromRaw", BindingFlags.NonPublic | BindingFlags.Static);
            Check.NotNull(raw, "SYSTEM_POWER_STATUS");
            Check.NotNull(m, "PowerStatus decodes the raw status in FromRaw");
            object s = Activator.CreateInstance(raw!)!;
            raw!.GetField("ACLineStatus")!.SetValue(s, ac);
            raw.GetField("BatteryFlag")!.SetValue(s, flag);
            raw.GetField("BatteryLifePercent")!.SetValue(s, percent);
            raw.GetField("BatteryLifeTime")!.SetValue(s, lifeTime);
            return (PowerStatusInfo)m!.Invoke(null, new[] { s })!;
        }

        // A driver's time was passed through on AC, with no battery (flag 128) and with the battery state unknown (255),
        // though the time is documented as null on AC and the charge is already null without a battery.
        public void PowerStatus_BatteryLifeRemaining_IsNullOnAcAndWithoutABattery()
        {
            Check.Equal(TimeSpan.FromSeconds(3600), FromRaw(0, 1, 80, 3600).BatteryLifeRemaining, "on battery");
            Check.Equal(TimeSpan.FromSeconds(3600), FromRaw(255, 1, 80, 3600).BatteryLifeRemaining, "line unknown, battery present");
            Check.Equal(null, FromRaw(0, 1, 80, 0xFFFFFFFF).BatteryLifeRemaining, "time unknown");
            Check.Equal(null, FromRaw(1, 1, 80, 3600).BatteryLifeRemaining, "on AC");
            Check.Equal(null, FromRaw(0, 128, 255, 3600).BatteryLifeRemaining, "no battery");
            Check.Equal(null, FromRaw(0, 255, 255, 3600).BatteryLifeRemaining, "battery state unknown");
            // Every combination against the rule: a time only on battery or an unknown line, with a battery known present.
            var rng = new Random(269);
            for (int trial = 0; trial < 3000; trial++)
            {
                byte ac = (byte)(rng.Next(4) == 0 ? rng.Next(256) : rng.Next(2) == 0 ? 255 : rng.Next(2));
                byte flag = (byte)rng.Next(256);
                uint time = rng.Next(4) == 0 ? 0xFFFFFFFF : (uint)rng.Next(100000);
                bool present = flag != 255 && (flag & 128) == 0;
                bool onAc = ac == 1;
                TimeSpan? expected = time == 0xFFFFFFFF || onAc || !present ? null : TimeSpan.FromSeconds(time);
                Check.Equal(expected, FromRaw(ac, flag, 50, time).BatteryLifeRemaining, $"ac {ac}, flag {flag}, time {time}");
            }
        }

        // ---------- PowerScheme ----------

        // A plan's name was decoded with Encoding.Unicode, so a lone surrogate read back as U+FFFD where the other readers
        // keep the stored code units. Graded on the decode alone (setting a plan's name would change the system).
        public void PowerScheme_NameWithALoneSurrogate_KeepsTheCodeUnits()
        {
            MethodInfo? name = typeof(PowerScheme).GetMethod("Name", BindingFlags.NonPublic | BindingFlags.Static);
            Check.NotNull(name, "PowerScheme decodes a plan's name in Name(byte[])");
            Func<byte[], string> decode = b => (string)name!.Invoke(null, new object[] { b })!;
            Check.Equal("Plan \uD800 x", decode(Bytes("Plan \uD800 x\0")));
            Check.Equal("\uDFFF", decode(Bytes("\uDFFF\0\0")));
            Check.Equal("", decode(Bytes("\0")));
            var rng = new Random(2691);
            for (int trial = 0; trial < 2000; trial++)
            {
                var chars = new char[rng.Next(40)];
                for (int i = 0; i < chars.Length; i++) chars[i] = (char)rng.Next(1, 0x10000);
                string s = new string(chars);
                Check.Equal(s, decode(Bytes(s + "\0")), "trial " + trial);
            }
        }

        private static byte[] Bytes(string s)
        {
            var b = new byte[s.Length * 2];
            for (int i = 0; i < s.Length; i++) { b[2 * i] = (byte)s[i]; b[2 * i + 1] = (byte)(s[i] >> 8); }
            return b;
        }
    }
}
