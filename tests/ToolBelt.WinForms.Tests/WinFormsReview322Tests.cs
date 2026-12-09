using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using ToolBelt.Tests.Framework;
using ToolBelt.WinForms;

namespace ToolBelt.WinForms.Tests
{
    /// <summary>Round 322 review regressions (found while fixing the IO section's link resolution).</summary>
    public sealed class WinFormsReview322Tests
    {
        // ResolveLinkTarget joined a missing target rooted on the drive ("\dir\file") onto the link's folder, so SaveCsv
        // through such a link failed (the folder under it does not exist) and wrote nothing.
        public void SaveCsv_LinkToMissingDriveRootedTarget_WritesTheTarget()
        {
            RunSta(() =>
            {
                using var form = new Form();
                var grid = new DataGridView { AllowUserToAddRows = false };
                form.Controls.Add(grid);
                grid.Columns.Add("A", "A");
                grid.Rows.Add("x");
                string dir = Path.Combine(Path.GetTempPath(), "tb-r322-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(Path.Combine(dir, "sub"));
                // The target rooted on the drive is on the link's drive: with the current directory on another drive, a
                // path resolved against it is caught.
                string saved = Environment.CurrentDirectory;
                foreach (DriveInfo d in DriveInfo.GetDrives())
                    if (d.DriveType == DriveType.Fixed && d.IsReady && !string.Equals(d.RootDirectory.FullName, Path.GetPathRoot(dir), StringComparison.OrdinalIgnoreCase))
                    {
                        Environment.CurrentDirectory = d.RootDirectory.FullName;
                        break;
                    }
                try
                {
                    string real = Path.Combine(dir, "real.csv"), link = Path.Combine(dir, "sub", "link.csv");
                    string[] specs = { real.Substring(2), @"..\real.csv", real };
                    foreach (string spec in specs)
                    {
                        if (File.Exists(real)) File.Delete(real);
                        if (File.Exists(link)) File.Delete(link);
                        try { File.CreateSymbolicLink(link, spec); }
                        catch (IOException) { return; }                 // no symlink privilege (Developer Mode off)
                        catch (UnauthorizedAccessException) { return; }
                        grid.SaveCsv(link);
                        Check.Equal("A\r\nx\r\n", File.ReadAllText(real), spec);
                        Check.Equal(spec, new FileInfo(link).LinkTarget, spec);
                        Check.False(Directory.Exists(Path.Combine(dir, "sub", real.Substring(3, real.IndexOf('\\', 3) - 3))), spec);
                    }
                }
                finally { Environment.CurrentDirectory = saved; Directory.Delete(dir, true); }
            });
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
