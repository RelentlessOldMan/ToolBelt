using System;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 391 (Signal analysis, fifty-third pass). Each test failed before its fix.
    public sealed class SignalReview391Tests
    {
        // Round 389's burst with every plain spin 1.4 times as long, as when the run shares one busy core: the slow side's
        // 2 ms was then under 1.5 times the plain side's best, so the helpers passed the burst (R390-1). At 4 ms they fail
        // it, as they must. Three helpers: round 385's, which passed once, and two others of the same form.
        public void Burst_PlainSpinsStretchedAsByPreemption_StillCaught()
        {
            string[] only = { "SignalReview370Tests", "SignalReview385Tests", "SignalReview388Tests" };
            var (checkedTypes, passed, failedEqual) = SignalReview389Tests.Burst(1.4, only);
            if (checkedTypes != only.Length) throw new CheckFailedException("only " + checkedTypes + " of the helpers found");
            if (passed.Length != 0) throw new CheckFailedException("CheckFast passed the burst with stretched plain spins:" + passed);
            if (failedEqual.Length != 0) throw new CheckFailedException("CheckFast failed two equal sides:" + failedEqual);
        }
    }
}
