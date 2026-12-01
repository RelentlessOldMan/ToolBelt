using System;
using System.Collections.Generic;
using ToolBelt.Configuration;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Documents
{
    /// <summary>Regressions from review round 242 (documents and configuration, fifteenth pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview242Tests
    {
        private sealed class Timing { public TimeSpan Timeout { get; set; } = TimeSpan.FromHours(1); }

        // ---------- Durations: exponents near long.MinValue ----------

        // The term's scale, digits after the point minus the exponent, overflowed: "1e-9223372036854775808s" read 1 s,
        // "1.5e-9223372036854775807s" 15 s, and "1.55e-9223372036854775807s" threw from BigInteger.Pow(10, −1).
        public void Durations_ExponentsNearLongMinValue_Vanish()
        {
            foreach (string s in new[] { "1e-9223372036854775808s", "1.5e-9223372036854775807s", "0.5e-9223372036854775807m",
                "1.55e-9223372036854775807s", "123.456789e-9223372036854775800ms", "1e-9223372036854775807s" })
            {
                var env = EnvironmentVariables.From(new Dictionary<string, string> { ["T"] = s });
                Check.Equal(TimeSpan.Zero, env.GetTimeSpan("T"), s);
                Check.Equal(TimeSpan.Zero, ConfigBinder.Bind<Timing>(new Dictionary<string, string?> { ["Timeout"] = s }).Timeout, s);
                // Beside another term it adds nothing.
                Check.Equal(TimeSpan.FromSeconds(2), EnvironmentVariables.From(new Dictionary<string, string> { ["U"] = "2s " + s }).GetTimeSpan("U"), s);
            }
            // Guard: ordinary exponents still count.
            var ok = EnvironmentVariables.From(new Dictionary<string, string> { ["T"] = "1.5e1s", ["U"] = "25e-1ms" });
            Check.Equal(TimeSpan.FromSeconds(15), ok.GetTimeSpan("T"));
            Check.Equal(TimeSpan.FromTicks(25_000), ok.GetTimeSpan("U"));
        }

        // ---------- ConfigBinder: one casing rule on every runtime ----------

        private sealed class Micro { public int µ { get; set; } }

        private sealed class Greek { public int Σοφία { get; set; } public int Ωmega { get; set; } }

        // The binder matched keys by the runtime's ordinal ignore-case, which pairs µ with Μ on .NET 8 only: what
        // ConfigLayers resolved as two keys bound as a case conflict on .NET 8 and silently as 1 on .NET Framework, and a
        // lone "Μ" bound 7 on one and 0 on the other.
        public void Binder_OneWayCaseMappings_MatchOnlyThemselves()
        {
            IReadOnlyDictionary<string, string?> layered = new ConfigLayers()
                .Add("a", new Dictionary<string, string?> { ["µ"] = "1" })
                .Add("b", new Dictionary<string, string?> { ["Μ"] = "2" }).Resolve();
            Check.Equal(2, layered.Count);
            Check.Equal(1, ConfigBinder.Bind<Micro>(layered).µ);
            Check.Equal(0, ConfigBinder.Bind<Micro>(new Dictionary<string, string?> { ["Μ"] = "7" }).µ);
            Check.Equal(0, ConfigBinder.Bind<Micro>(new Dictionary<string, string?> { ["μ"] = "7" }).µ);
            Check.Equal(5, ConfigBinder.Bind<Micro>(new Dictionary<string, string?> { ["µ"] = "5" }).µ);
        }

        private sealed class Inner { public int X { get; set; } }

        private sealed class MicroSection { public Inner? µ { get; set; } }

        private sealed class MicroList { public List<int>? µ { get; set; } }

        // The same in section and index prefixes: on .NET 8 "Μ:X" made a section µ (empty), and "Μ:0" an index error on a list
        // µ and a "nested keys" error on an int µ.
        public void Binder_OneWayCaseMappings_InPrefixes_MatchOnlyThemselves()
        {
            Check.Null(ConfigBinder.Bind<MicroSection>(new Dictionary<string, string?> { ["Μ:X"] = "1" }).µ);
            Check.Null(ConfigBinder.Bind<MicroList>(new Dictionary<string, string?> { ["Μ:0"] = "1" }).µ);
            Check.Equal(0, ConfigBinder.Bind<Micro>(new Dictionary<string, string?> { ["Μ:0"] = "1" }).µ);   // no "nested keys" error
            Check.Equal(1, ConfigBinder.Bind<MicroSection>(new Dictionary<string, string?> { ["µ:x"] = "1" }).µ!.X);
            Check.Equal(1, ConfigBinder.Bind<MicroList>(new Dictionary<string, string?> { ["µ:0"] = "1" }).µ![0]);
        }

        // Guard: letters with a two-way pair still match their pair, in keys, sections and list indexes.
        public void Binder_TwoWayPairs_StillMatch()
        {
            var g = ConfigBinder.Bind<Greek>(new Dictionary<string, string?> { ["ΣΟΦΊΑ"] = "3", ["ωMEGA"] = "4" });
            Check.Equal(3, g.Σοφία);
            Check.Equal(4, g.Ωmega);
            var timing = ConfigBinder.Bind<Timing>(new Dictionary<string, string?> { ["TIMEOUT"] = "5s" });
            Check.Equal(TimeSpan.FromSeconds(5), timing.Timeout);
        }
    }
}
