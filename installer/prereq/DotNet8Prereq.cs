using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace FixScreenshotHDR.Prereq
{
    internal static class Program
    {
        private const int ExitSuccess = 0;
        private const int ExitCheckMissing = 1;
        private const int ExitUserCancelled = 1602; // ERROR_INSTALL_USEREXIT for Windows Installer
        private const string OfficialDownloadUrl = "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                SetProcessDPIAware();
            }
            catch
            {
            }

            if (args != null && args.Length > 0)
            {
                if (string.Equals(args[0], "--check", StringComparison.OrdinalIgnoreCase))
                {
                    string found;
                    bool ok = IsDotNet8DesktopInstalled(out found);
                    Console.WriteLine(ok
                        ? "INSTALLED: .NET 8 Desktop Runtime (x64) detected at " + found
                        : "MISSING: .NET 8 Desktop Runtime (x64) not found.");
                    return ok ? ExitSuccess : ExitCheckMissing;
                }

                if (string.Equals(args[0], "--render-preview", StringComparison.OrdinalIgnoreCase) && args.Length >= 2)
                {
                    return RenderPreview(args[1]);
                }
            }

            string detectedPath;
            if (IsDotNet8DesktopInstalled(out detectedPath))
            {
                return ExitSuccess;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var form = new PrereqPromptForm())
            {
                DialogResult res = form.ShowDialog();
                return res == DialogResult.OK ? ExitSuccess : ExitUserCancelled;
            }
        }

        private static int RenderPreview(string outputPath)
        {
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var form = new PrereqPromptForm())
            {
                form.StartPosition = FormStartPosition.Manual;
                form.ShowInTaskbar = false;
                form.Location = new Point(-20000, -20000);
                form.Show();
                Application.DoEvents();

                using (var bmp = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppArgb))
                {
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(outputPath, ImageFormat.Png);
                }

                form.Close();
            }

            return ExitSuccess;
        }

        internal static bool IsDotNet8DesktopInstalled(out string detail)
        {
            var roots = new List<string>();

            string envRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (!string.IsNullOrEmpty(envRoot))
            {
                roots.Add(envRoot);
            }

            string progW6432 = Environment.GetEnvironmentVariable("ProgramW6432");
            if (!string.IsNullOrEmpty(progW6432))
            {
                roots.Add(Path.Combine(progW6432, "dotnet"));
            }

            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(progFiles))
            {
                roots.Add(Path.Combine(progFiles, "dotnet"));
            }

            roots.Add(@"C:\Program Files\dotnet");

            var checkedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < roots.Count; i++)
            {
                string fxBase = Path.Combine(roots[i], @"shared\Microsoft.WindowsDesktop.App");
                if (!checkedDirs.Add(fxBase) || !Directory.Exists(fxBase))
                {
                    continue;
                }

                try
                {
                    string[] versions = Directory.GetDirectories(fxBase, "8.*");
                    for (int v = 0; v < versions.Length; v++)
                    {
                        string verDir = versions[v];
                        if (File.Exists(Path.Combine(verDir, "WindowsBase.dll")) ||
                            File.Exists(Path.Combine(verDir, "System.Windows.Forms.dll")))
                        {
                            detail = verDir;
                            return true;
                        }
                    }
                }
                catch
                {
                }
            }

            // Fallback: query dotnet --list-runtimes in case runtime lives in a custom location on PATH.
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = "--list-runtimes",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (Process proc = Process.Start(psi))
                {
                    if (proc != null)
                    {
                        string output = proc.StandardOutput.ReadToEnd();
                        if (proc.WaitForExit(3000) && proc.ExitCode == 0)
                        {
                            string[] lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                            for (int i = 0; i < lines.Length; i++)
                            {
                                if (lines[i].IndexOf("Microsoft.WindowsDesktop.App 8.", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    detail = lines[i].Trim();
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            detail = string.Empty;
            return false;
        }

        internal static bool TryInstallViaWinget(Action<string> reportStatus)
        {
            string wingetExe = ResolveWingetPath();
            if (string.IsNullOrEmpty(wingetExe))
            {
                return false;
            }

            reportStatus("Running winget to install .NET 8 Desktop Runtime (x64)...");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = wingetExe,
                    Arguments = "install --id Microsoft.DotNet.DesktopRuntime.8 -e --architecture x64 --accept-source-agreements --accept-package-agreements",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using (Process proc = Process.Start(psi))
                {
                    if (proc != null)
                    {
                        proc.WaitForExit();
                        string unused;
                        return IsDotNet8DesktopInstalled(out unused);
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        internal static bool TryInstallViaDirectDownload(Action<string> reportStatus)
        {
            string tempInstaller = Path.Combine(
                Path.GetTempPath(),
                "FixScreenshotHDR-dotnet8-runtime-x64.exe");

            try
            {
                reportStatus("Downloading Microsoft .NET 8 Desktop Runtime (x64)...");
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;

                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromMinutes(5);
                    using (HttpResponseMessage resp = client.GetAsync(OfficialDownloadUrl, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                    {
                        resp.EnsureSuccessStatusCode();
                        using (Stream src = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        using (var dst = new FileStream(tempInstaller, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            src.CopyTo(dst);
                        }
                    }
                }

                reportStatus("Installing .NET 8 Desktop Runtime (approve UAC if prompted)...");
                var psi = new ProcessStartInfo
                {
                    FileName = tempInstaller,
                    Arguments = "/install /passive /norestart",
                    UseShellExecute = true
                };

                using (Process proc = Process.Start(psi))
                {
                    if (proc != null)
                    {
                        proc.WaitForExit();
                        string unused;
                        return IsDotNet8DesktopInstalled(out unused);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                try
                {
                    if (File.Exists(tempInstaller))
                    {
                        File.Delete(tempInstaller);
                    }
                }
                catch
                {
                }
            }

            return false;
        }

        private static string ResolveWingetPath()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localApp))
            {
                string candidate = Path.Combine(localApp, @"Microsoft\WindowsApps\winget.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] dirs = pathEnv.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < dirs.Length; i++)
            {
                try
                {
                    string p = Path.Combine(dirs[i].Trim(), "winget.exe");
                    if (File.Exists(p))
                    {
                        return p;
                    }
                }
                catch
                {
                }
            }

            return string.Empty;
        }
    }

    internal sealed class PrereqPromptForm : Form
    {
        private static readonly Color BgCanvas = Color.FromArgb(20, 20, 22);
        private static readonly Color BgCard = Color.FromArgb(32, 32, 36);
        private static readonly Color BorderHairline = Color.FromArgb(46, 46, 52);
        private static readonly Color TextPrimary = Color.FromArgb(245, 245, 247);
        private static readonly Color TextSecondary = Color.FromArgb(161, 161, 170);
        private static readonly Color AccentYellow = Color.FromArgb(250, 204, 21);
        private static readonly Color AccentLime = Color.FromArgb(163, 230, 53);
        private static readonly Color AccentGreen = Color.FromArgb(34, 197, 94);
        private static readonly Color DangerSoft = Color.FromArgb(255, 107, 122);

        private readonly Label _titleLabel;
        private readonly Label _bodyLabel;
        private readonly Label _statusLabel;
        private readonly ProgressBar _progressBar;
        private readonly GradientButton _installButton;
        private readonly GradientButton _cancelButton;
        private volatile bool _isInstalling;

        public PrereqPromptForm()
        {
            Text = "FixScreenshotHDR Setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.Font;
            Font = new Font("Segoe UI", 9.25f, FontStyle.Regular, GraphicsUnit.Point);
            BackColor = BgCanvas;
            ForeColor = TextPrimary;
            ClientSize = new Size(490, 272);

            var cardPanel = new Panel
            {
                Location = new Point(16, 16),
                Size = new Size(458, 186),
                BackColor = BgCard
            };
            cardPanel.Paint += delegate(object sender, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var full = new Rectangle(0, 0, cardPanel.Width - 1, cardPanel.Height - 1);
                using (var border = new Pen(BorderHairline, 1f))
                {
                    g.DrawRectangle(border, full);
                }

                var bar = new RectangleF(1f, 12f, 3.5f, cardPanel.Height - 24f);
                using (var grad = new LinearGradientBrush(bar, AccentYellow, AccentGreen, 90f))
                {
                    grad.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { AccentYellow, AccentLime, AccentGreen },
                        Positions = new[] { 0f, 0.5f, 1f }
                    };
                    g.FillRectangle(grad, bar);
                }
            };

            _titleLabel = new Label
            {
                Text = ".NET 8 Desktop Runtime (x64) Required",
                UseMnemonic = false,
                Font = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Point),
                ForeColor = TextPrimary,
                BackColor = BgCard,
                Location = new Point(18, 14),
                Size = new Size(424, 26)
            };

            _bodyLabel = new Label
            {
                Text = "FixScreenshotHDR requires Microsoft .NET 8 Desktop Runtime (x64) (~55 MB) to run.\n\nClick \"Install .NET 8 & Continue\" to install it automatically and proceed with updating FixScreenshotHDR, or Cancel to exit setup.",
                UseMnemonic = false,
                Font = new Font("Segoe UI", 9.0f, FontStyle.Regular, GraphicsUnit.Point),
                ForeColor = TextSecondary,
                BackColor = BgCard,
                Location = new Point(18, 46),
                Size = new Size(424, 90)
            };

            _statusLabel = new Label
            {
                Text = "Ready — choose Install .NET 8 & Continue or Cancel.",
                UseMnemonic = false,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point),
                ForeColor = Color.FromArgb(74, 222, 128),
                BackColor = BgCard,
                Location = new Point(18, 142),
                Size = new Size(424, 20)
            };

            _progressBar = new ProgressBar
            {
                Location = new Point(18, 166),
                Size = new Size(424, 8),
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 28,
                Visible = false
            };

            cardPanel.Controls.Add(_titleLabel);
            cardPanel.Controls.Add(_bodyLabel);
            cardPanel.Controls.Add(_statusLabel);
            cardPanel.Controls.Add(_progressBar);

            _installButton = new GradientButton(isPrimary: true)
            {
                Text = "Install .NET 8 & Continue",
                Location = new Point(16, 218),
                Size = new Size(216, 38)
            };
            _installButton.Click += OnInstallClicked;

            _cancelButton = new GradientButton(isPrimary: false)
            {
                Text = "Cancel",
                Location = new Point(364, 218),
                Size = new Size(110, 38)
            };
            _cancelButton.Click += delegate
            {
                if (_isInstalling)
                {
                    return;
                }
                DialogResult = DialogResult.Cancel;
                Close();
            };

            CancelButton = _cancelButton;

            Controls.Add(cardPanel);
            Controls.Add(_installButton);
            Controls.Add(_cancelButton);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_isInstalling && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        private void OnInstallClicked(object sender, EventArgs e)
        {
            if (_isInstalling)
            {
                return;
            }

            _isInstalling = true;
            _installButton.Enabled = false;
            _cancelButton.Enabled = false;
            _progressBar.Visible = true;
            _statusLabel.ForeColor = AccentLime;
            _statusLabel.Text = "Checking Windows Package Manager (winget)...";

            var worker = new Thread(delegate()
            {
                bool installed = Program.TryInstallViaWinget(UpdateStatusSafe);
                if (!installed)
                {
                    installed = Program.TryInstallViaDirectDownload(UpdateStatusSafe);
                }

                FinishInstallSafe(installed);
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        private void UpdateStatusSafe(string text)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!IsDisposed)
                    {
                        _statusLabel.Text = text;
                    }
                });
            }
            catch
            {
            }
        }

        private void FinishInstallSafe(bool installed)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed)
                    {
                        return;
                    }

                    _isInstalling = false;
                    _progressBar.Visible = false;

                    if (installed)
                    {
                        DialogResult = DialogResult.OK;
                        Close();
                    }
                    else
                    {
                        _installButton.Enabled = true;
                        _cancelButton.Enabled = true;
                        _statusLabel.ForeColor = DangerSoft;
                        _statusLabel.Text = "Install did not complete. Retry or click Cancel to exit setup.";
                    }
                });
            }
            catch
            {
            }
        }
    }

    internal sealed class GradientButton : Button
    {
        private readonly bool _isPrimary;
        private bool _hovered;
        private bool _pressed;

        public GradientButton(bool isPrimary)
        {
            _isPrimary = isPrimary;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            DoubleBuffered = true;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI", 9.0f, FontStyle.Bold, GraphicsUnit.Point);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs mevent) { _pressed = true; Invalidate(); base.OnMouseDown(mevent); }
        protected override void OnMouseUp(MouseEventArgs mevent) { _pressed = false; Invalidate(); base.OnMouseUp(mevent); }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Color.FromArgb(20, 20, 22));

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float d = Math.Max(4f, rect.Height);

            using (var path = new GraphicsPath())
            {
                path.AddArc(rect.X, rect.Y, d, d, 90f, 180f);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 180f);
                path.CloseFigure();

                Color fg;
                if (!Enabled)
                {
                    using (var dis = new SolidBrush(Color.FromArgb(36, 36, 42)))
                    using (var pen = new Pen(Color.FromArgb(52, 52, 60), 1f))
                    {
                        g.FillPath(dis, path);
                        g.DrawPath(pen, path);
                    }
                    fg = Color.FromArgb(113, 113, 122);
                }
                else if (_isPrimary)
                {
                    var y = Color.FromArgb(250, 204, 21);
                    var l = Color.FromArgb(163, 230, 53);
                    var gr = Color.FromArgb(34, 197, 94);
                    using (var grad = new LinearGradientBrush(rect, y, gr, 0f))
                    {
                        grad.InterpolationColors = new ColorBlend
                        {
                            Colors = new[] { y, l, gr },
                            Positions = new[] { 0f, 0.48f, 1f }
                        };
                        g.FillPath(grad, path);
                    }

                    if (_pressed)
                    {
                        using (var ov = new SolidBrush(Color.FromArgb(28, 0, 0, 0)))
                        {
                            g.FillPath(ov, path);
                        }
                    }
                    else if (_hovered)
                    {
                        using (var ov = new SolidBrush(Color.FromArgb(28, 255, 255, 255)))
                        {
                            g.FillPath(ov, path);
                        }
                    }
                    fg = Color.FromArgb(18, 20, 18);
                }
                else
                {
                    Color bg = _pressed
                        ? Color.FromArgb(52, 52, 60)
                        : (_hovered ? Color.FromArgb(44, 44, 50) : Color.FromArgb(36, 36, 42));
                    Color border = _hovered ? Color.FromArgb(110, 161, 161, 170) : Color.FromArgb(68, 68, 78);
                    using (var bgBrush = new SolidBrush(bg))
                    using (var pen = new Pen(border, 1f))
                    {
                        g.FillPath(bgBrush, path);
                        g.DrawPath(pen, path);
                    }
                    fg = Color.FromArgb(245, 245, 247);
                }

                TextRenderer.DrawText(
                    g,
                    Text,
                    Font,
                    ClientRectangle,
                    fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
        }
    }
}
