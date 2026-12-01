// Explo, MIT License. See LICENSE.
// Derived from Chop (https://github.com/whostea/chop),
//   setup/Setup.cs
//   Copyright (c) 2026 whostea, MIT License.
// Changed for Explo: installs a folder (the embedded payload.zip) through Explo.Platform.Windows.Installation,
// shows the size and a Start-menu choice, and reports failures in the dialog.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Explo.Core;
using Explo.Platform.Windows;

namespace Explo.Setup;

/// <summary>
/// Per-user installer (no administrator rights) into %LOCALAPPDATA%\Programs\Explo.
/// Silent mode for scripts: Explo-Setup.exe /S [/D=dir] [/noshortcuts] [/noreg] [/norun]
/// Layout check: Explo-Setup.exe /shot=out.png renders the dialog into an image.
/// </summary>
static class Program
{
    static readonly Color Bg = Color.FromArgb(14, 15, 19), Text = Color.FromArgb(222, 226, 234), Dim = Color.FromArgb(128, 134, 148),
        Accent = Color.FromArgb(214, 100, 205);

    static Stream Payload() => Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
        ?? throw new InvalidOperationException("This setup carries no Explo files.");

    [STAThread]
    static int Main(string[] args)
    {
        string dir = Installation.DefaultDir;
        bool silent = false, shortcuts = true, reg = true, run = true;
        string? shot = null;
        foreach (string a in args)
        {
            if (a.Equals("/S", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)) dir = a[3..].Trim('"');
            else if (a.Equals("/noshortcuts", StringComparison.OrdinalIgnoreCase)) shortcuts = false;
            else if (a.Equals("/noreg", StringComparison.OrdinalIgnoreCase)) reg = false;
            else if (a.Equals("/norun", StringComparison.OrdinalIgnoreCase)) run = false;
            else if (a.StartsWith("/shot=", StringComparison.OrdinalIgnoreCase)) shot = a[6..].Trim('"');
        }
        if (silent)
        {
            try
            {
                using var p = Payload();
                Installation.Install(dir, p, AppInfo.Version, new InstallOptions(shortcuts, shortcuts, reg));
                if (run) Launch(dir);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Explo setup failed: " + ex.Message);
                return 1;
            }
        }
        ApplicationConfiguration.Initialize();
        if (shot != null)
        {
            // Render the dialog into an image instead of showing it (used to check the layout).
            using var f = new SetupForm(dir) { StartPosition = FormStartPosition.Manual, Location = new Point(-5000, -5000), ShowInTaskbar = false };
            f.Show(); Application.DoEvents();
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
            bmp.Save(shot);
            return 0;
        }
        Application.Run(new SetupForm(dir));
        return 0;
    }

    static void Launch(string dir) => Process.Start(new ProcessStartInfo(Path.Combine(dir, "Explo.exe")) { UseShellExecute = true });

    static long PayloadSize()
    {
        using var p = Payload();
        using var zip = new System.IO.Compression.ZipArchive(p);
        return zip.Entries.Sum(e => e.Length);
    }

    sealed class SetupForm : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public SetupForm(string dir)
        {
            float s = DeviceDpi / 96f;
            base.Text = "Explo Setup"; BackColor = Bg; ForeColor = Program.Text; Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size((int)(460 * s), (int)(262 * s));
            try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch (Exception) { }
            int x = (int)(24 * s);
            Controls.Add(new Label { Text = "Explo " + AppInfo.Version, Font = new Font("Segoe UI Semibold", 16f), AutoSize = true, Location = new Point(x, (int)(20 * s)) });
            Controls.Add(new Label
            {
                Text = $"Installs for the current user ({PayloadSize() / (1024 * 1024.0):0} MB) into\n{dir}\nNo administrator rights needed. Your settings stay when you uninstall.",
                ForeColor = Dim, AutoSize = true, Location = new Point(x, (int)(60 * s)),
            });
            var menu = new CheckBox { Text = "Start menu shortcut", Checked = true, AutoSize = true, Location = new Point(x, (int)(124 * s)) };
            var desk = new CheckBox { Text = "Desktop shortcut", Checked = true, AutoSize = true, Location = new Point(x, (int)(150 * s)) };
            var run = new CheckBox { Text = "Run Explo when done", Checked = true, AutoSize = true, Location = new Point(x, (int)(176 * s)) };
            Controls.Add(menu); Controls.Add(desk); Controls.Add(run);
            var status = new Label { ForeColor = Color.FromArgb(255, 120, 120), AutoSize = false, Location = new Point(x, (int)(206 * s)), Size = new Size((int)(270 * s), (int)(44 * s)) };
            Controls.Add(status);
            var go = new Button { Text = "Install", FlatStyle = FlatStyle.Flat, BackColor = Accent, ForeColor = Color.FromArgb(14, 15, 18), Size = new Size((int)(120 * s), (int)(34 * s)) };
            go.FlatAppearance.BorderSize = 0;
            go.Location = new Point(ClientSize.Width - go.Width - x, ClientSize.Height - go.Height - (int)(20 * s));
            Controls.Add(go);
            AcceptButton = go;
            go.Click += (_, _) =>
            {
                go.Enabled = false; UseWaitCursor = true; status.Text = "";
                try
                {
                    using (var p = Payload())
                        Installation.Install(dir, p, AppInfo.Version, new InstallOptions(menu.Checked, desk.Checked, Register: true));
                    if (run.Checked) Launch(dir);
                    Close();
                }
                catch (Exception ex)
                {
                    status.Text = "Installation failed: " + ex.Message;
                    go.Enabled = true; UseWaitCursor = false;
                }
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            DwmSetWindowAttribute(Handle, 20, ref on, 4);   // dark title bar
        }
    }
}
