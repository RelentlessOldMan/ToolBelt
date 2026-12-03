using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using ToolBelt.Tests.Framework;
using ToolBelt.WinForms;

namespace ToolBelt.WinForms.Tests
{
    /// <summary>Round 290 review regressions (WinForms, tooling and docs, confirmation pass).</summary>
    public sealed class WinFormsReview290Tests
    {
        // ---------- PlotPictureBox ----------

        // GDI+ moved a fractional destination to a whole pixel, so a smooth view at zoom 1 or below was drawn up to 0.9 px
        // from where ContentToView put it (offset 5.4 drawn at 4.6). The image is a ramp in both directions, red = 4x and
        // green = 8y, so a pixel's colour reads back the content position it shows.
        public void PlotPictureBox_SmoothShrunkView_SitsWhereContentToViewPutsIt()
        {
            RunSta(() =>
            {
                using var image = new Bitmap(64, 32);
                for (int x = 0; x < 64; x++)
                    for (int y = 0; y < 32; y++) image.SetPixel(x, y, Color.FromArgb(255, x * 4, y * 8, 0));
                var rng = new Random(290);
                double worst = 0;
                for (int trial = 0; trial < 40; trial++)
                {
                    using var pb = new PlotPictureBox { Size = new Size(90, 50), MinZoom = 0.01, Smooth = true, Image = image };
                    pb.ResetView();
                    double zoom = trial == 0 ? 1 : 0.3 + rng.NextDouble() * 0.7;
                    if (zoom != 1) pb.ZoomAt(new PointF(0, 0), zoom);
                    pb.PanBy((float)(rng.NextDouble() * 20 - 4), (float)(rng.NextDouble() * 10 - 2));
                    using var shot = new Bitmap(90, 50);
                    pb.DrawToBitmap(shot, new Rectangle(0, 0, 90, 50));
                    double z = pb.Zoom, ox = pb.Offset.X, oy = pb.Offset.Y;
                    int row = (int)(oy + 16 * z), col = (int)(ox + 32 * z);
                    for (int vx = 0; vx < 90; vx++)
                    {
                        double c = (vx + 0.5 - ox) / z;
                        if (c < 4 || c >= 60) continue;
                        worst = Math.Max(worst, Math.Abs(shot.GetPixel(vx, row).R / 4.0 - (c - 0.5)) * z);
                    }
                    for (int vy = 0; vy < 50; vy++)
                    {
                        double c = (vy + 0.5 - oy) / z;
                        if (c < 4 || c >= 28) continue;
                        worst = Math.Max(worst, Math.Abs(shot.GetPixel(col, vy).G / 8.0 - (c - 0.5)) * z);
                    }
                }
                Check.True(worst < 0.3, $"worst placement error {worst:F2} view px");   // was 0.9
            });
        }

        // ---------- MenuShortcut ----------

        // Keys.LineFeed is VK 0x0A, which Windows reserves (Ctrl+Enter arrives as Return), so the shortcut never fired.
        public void MenuShortcut_LineFeed_IsNotAKey()
        {
            Check.False(MenuShortcut.TryParse("Ctrl+LineFeed", out _));   // was true
            Check.False(MenuShortcut.TryParse("Alt+Shift+LineFeed", out _));
            Check.True(MenuShortcut.TryParse("Ctrl+Enter", out Keys k));
            Check.Equal(Keys.Control | Keys.Return, k);
        }

        private static void RunSta(Action body)
        {
            Exception? error = null;
            var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } }) { IsBackground = true };
            t.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (error is not null) throw error;
        }
    }
}
