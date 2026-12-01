// ToolBelt test infrastructure — self-contained (BCL only). Not part of the shipping library.
using System.Runtime.InteropServices;

namespace ToolBelt.Tests.Framework
{
    /// <summary>Platform checks that compile on .NET Framework too (OperatingSystem.IsWindows is .NET 5+).</summary>
    public static class TestPlatform
    {
        // The guard attribute lets the platform analyzer see an IsWindows check: without it, the Windows-only calls
        // after one raised CA1416 (on the builds that ran the analyzer).
#if NET5_0_OR_GREATER
        [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
#endif
        public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
    }
}
