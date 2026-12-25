using System;
using System.Reflection;
using ToolBelt.Tests.Framework;
using ToolBelt.Visualization;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 386: plain Math.Round on .NET Framework, which gives 0 for 0.5000000000000001 (R374-3).
    public sealed class ChartsReview386Tests
    {
        // A dashed line clipped at its start keeps the dash phase of the part cut off, rounded to whole pixels: from
        // (-2.5, 0) to (10, 12.500000000000002) the cut part is 0.5000000000000001 px along the steep axis, one pixel.
        // .NET Framework's Math.Round can give 0 for it, which shifts the dashes a pixel back; whether it does depends on
        // the JIT, and on the 64- and 32-bit JITs tried this call site rounded correctly, so this test guards the phase but
        // passed on the old code too. Reached through the private StyledLine.
        public void DashedLine_CutJustOverHalfAPixel_KeepsOnePixelOfPhase()
        {
            var method = typeof(Annotations).GetMethod("StyledLine", BindingFlags.NonPublic | BindingFlags.Static)!;
            var image = new ImageBuffer(20, 20, new Rgba(255, 255, 255));
            var frame = new PlotFrame(0, 0, 20, 20, 0, 1, 0, 1);
            var black = new Rgba(0, 0, 0);
            method.Invoke(null, new object[] { image, frame, -2.5, 0.0, 10.0, 12.500000000000002, black, LineDash.Dashed, 1 });
            // the pixels from (-2, 1) step diagonally, phase 1: (-2 + i, 1 + i) is drawn for (i + 1) mod 10 under 6
            for (int i = 2; i <= 12; i++)
                Check.Equal((i + 1) % 10 < 6, image.GetPixel(-2 + i, 1 + i).Equals(black));
        }
    }
}
