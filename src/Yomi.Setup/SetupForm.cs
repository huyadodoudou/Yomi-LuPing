using System;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Windows.Forms;

namespace Yomi.Setup
{
    /// <summary>
    /// Single-window installer UI: pick a directory (a default is offered),
    /// choose whether to create a desktop shortcut and whether to start the app
    /// right away - the questions a "real" installer asks, without any runtime
    /// dependency on the target machine.
    /// </summary>
    internal sealed class SetupForm : Form
    {
        private static readonly Color Bg = Color.FromArgb(16, 16, 16);
        private static readonly Color Panel = Color.FromArgb(28, 28, 28);
        private static readonly Color TextColor = Color.FromArgb(237, 237, 237);
        private static readonly Color Muted = Color.FromArgb(138, 138, 138);
        private static readonly Color Red = Color.FromArgb(218, 41, 42);
        private static readonly Color Border = Color.FromArgb(56, 56, 56);

        private readonly TextBox _dirBox;
        private readonly Button _browse;
        private readonly CheckBox _desktopCheck;
        private readonly CheckBox _runCheck;
        private readonly Button _install;
        private readonly Button _cancel;
        private readonly ProgressBar _progress;
        private readonly Label _status;

        private bool _busy;

        public SetupForm(bool silent, string directory, bool desktop, bool run)
        {
            Silent = silent;
            Text = "安装 " + InstallInfo.AppName;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(620, 404);
            BackColor = Bg;
            ForeColor = TextColor;
            Font = UiFont(9f);
            DoubleBuffered = true;

            Controls.Add(new Label
            {
                Text = InstallInfo.AppName,
                Font = UiFont(20f, FontStyle.Bold),
                ForeColor = TextColor,
                BackColor = Bg,
                AutoSize = true,
                Location = new Point(26, 18),
            });

            Controls.Add(new Label
            {
                Text = "轻量 Apex 录屏  ·  GPU 零拷贝  ·  不注入、不挂钩子",
                Font = UiFont(7.5f),
                ForeColor = Muted,
                BackColor = Bg,
                AutoSize = true,
                Location = new Point(28, 56),
            });

            Controls.Add(new Panel { BackColor = Red, Location = new Point(0, 82), Size = new Size(620, 2) });

            Controls.Add(new Label
            {
                Text = "安装位置",
                ForeColor = TextColor,
                BackColor = Bg,
                Font = UiFont(9f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(26, 100),
            });

            _dirBox = new TextBox
            {
                Location = new Point(26, 124),
                Width = 480,
                Text = string.IsNullOrEmpty(directory) ? InstallInfo.DefaultDirectory : directory,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Panel,
                ForeColor = TextColor,
                Font = UiFont(9.5f),
            };
            Controls.Add(_dirBox);

            _browse = new Button
            {
                Text = "浏览...",
                Location = new Point(514, 122),
                Size = new Size(80, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Panel,
                ForeColor = TextColor,
                Font = UiFont(9f),
            };
            _browse.FlatAppearance.BorderColor = Border;
            _browse.Click += (s, e) => Browse();
            Controls.Add(_browse);

            Controls.Add(new Label
            {
                Text = "默认装在当前用户目录,不需要管理员权限。也可以改到 D 盘等任意可写目录。",
                ForeColor = Muted,
                BackColor = Bg,
                Font = UiFont(8f),
                AutoSize = true,
                Location = new Point(26, 156),
            });

            _desktopCheck = new CheckBox
            {
                Text = "创建桌面快捷方式",
                Checked = desktop,
                ForeColor = TextColor,
                BackColor = Bg,
                Font = UiFont(9f),
                AutoSize = true,
                Location = new Point(26, 186),
            };
            Controls.Add(_desktopCheck);

            _runCheck = new CheckBox
            {
                Text = "安装完成后立即启动 Yomi",
                Checked = run,
                ForeColor = TextColor,
                BackColor = Bg,
                Font = UiFont(9f),
                AutoSize = true,
                Location = new Point(26, 214),
            };
            Controls.Add(_runCheck);

            var license = new Button
            {
                Text = "查看许可协议 (非商业)",
                Location = new Point(26, 246),
                Size = new Size(150, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(21, 21, 21),
                ForeColor = Muted,
                Font = UiFont(8f),
            };
            license.FlatAppearance.BorderColor = Border;
            license.Click += (s, e) => ShowLicense();
            Controls.Add(license);

            _progress = new ProgressBar
            {
                Location = new Point(26, 288),
                Size = new Size(568, 8),
                Style = ProgressBarStyle.Continuous,
                Visible = false,
            };
            Controls.Add(_progress);

            _status = new Label
            {
                Text = "",
                ForeColor = Muted,
                BackColor = Bg,
                Font = UiFont(8f),
                AutoSize = false,
                Size = new Size(568, 18),
                Location = new Point(26, 300),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            Controls.Add(_status);

            _install = new Button
            {
                Text = "安装",
                Location = new Point(26, 340),
                Size = new Size(360, 42),
                FlatStyle = FlatStyle.Flat,
                BackColor = Red,
                ForeColor = Color.White,
                Font = UiFont(11f, FontStyle.Bold),
            };
            _install.FlatAppearance.BorderSize = 0;
            _install.Click += (s, e) => BeginInstall();
            Controls.Add(_install);

            _cancel = new Button
            {
                Text = "取消",
                Location = new Point(398, 340),
                Size = new Size(196, 42),
                FlatStyle = FlatStyle.Flat,
                BackColor = Panel,
                ForeColor = TextColor,
                Font = UiFont(11f),
            };
            _cancel.FlatAppearance.BorderColor = Border;
            _cancel.Click += (s, e) => { if (!_busy) Close(); };
            Controls.Add(_cancel);

            var installed = InstallInfo.InstalledDirectory;
            if (installed != null)
            {
                if (string.IsNullOrEmpty(directory)) _dirBox.Text = installed;
                _status.Text = "检测到已安装的版本,继续会覆盖安装(设置与录像不会丢失)。";
            }

            AcceptButton = _install;
            CancelButton = _cancel;
        }

        public bool Silent { get; private set; }

        /// <summary>Pixel-sized font: the dialog looks the same at 100 %, 150 % and 200 % DPI.</summary>
        private static Font UiFont(float size, FontStyle style = FontStyle.Regular)
        {
            var pixels = size * 96f / 72f;
            try { return new Font("Microsoft YaHei UI", pixels, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, pixels, style, GraphicsUnit.Pixel); }
        }

        private void Browse()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择 " + InstallInfo.AppName + " 的安装目录";
                dialog.SelectedPath = _dirBox.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK) _dirBox.Text = dialog.SelectedPath;
            }
        }

        private void ShowLicense()
        {
            try
            {
                var text = ReadPayloadText(InstallInfo.LicenseFileName);
                using (var dialog = new Form())
                {
                    dialog.Text = "许可协议 (PolyForm Noncommercial 1.0.0)";
                    dialog.ClientSize = new Size(700, 520);
                    dialog.StartPosition = FormStartPosition.CenterParent;
                    dialog.BackColor = Bg;
                    dialog.ForeColor = TextColor;
                    dialog.Font = UiFont(8.5f);
                    dialog.Controls.Add(new TextBox
                    {
                        Multiline = true,
                        ReadOnly = true,
                        ScrollBars = ScrollBars.Vertical,
                        Dock = DockStyle.Fill,
                        BackColor = Panel,
                        ForeColor = TextColor,
                        BorderStyle = BorderStyle.None,
                        Font = UiFont(8.5f),
                        Text = text,
                    });
                    dialog.ShowDialog(this);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "读取许可协议失败: " + ex.Message, InstallInfo.AppName);
            }
        }

        private static string ReadPayloadText(string entryName)
        {
            using (var stream = typeof(Installer).Assembly.GetManifestResourceStream("payload.zip"))
            {
                if (stream == null) return "(安装包损坏:找不到内置文件)";
                using (var payload = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    var entry = payload.GetEntry(entryName);
                    if (entry == null) return "(安装包里没有找到 " + entryName + ")";
                    using (var reader = new StreamReader(entry.Open()))
                        return reader.ReadToEnd();
                }
            }
        }

        private void BeginInstall()
        {
            if (_busy) return;
            var directory = (_dirBox.Text ?? "").Trim().Trim('"');
            if (directory.Length == 0)
            {
                MessageBox.Show(this, "请先选择安装位置。", InstallInfo.AppName);
                return;
            }
            string full;
            try { full = Path.GetFullPath(directory); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "安装路径无效: " + ex.Message, InstallInfo.AppName);
                return;
            }
            if (!ValidateDirectory(full)) return;

            _busy = true;
            _install.Enabled = false;
            _browse.Enabled = false;
            _dirBox.Enabled = false;
            _desktopCheck.Enabled = false;
            _runCheck.Enabled = false;
            _progress.Visible = true;
            _progress.Value = 0;
            _status.Text = "正在安装...";

            var desktop = _desktopCheck.Checked;
            var run = _runCheck.Checked;
            new Thread(() => RunInstall(full, desktop, run)) { IsBackground = true }.Start();
        }

        private bool ValidateDirectory(string full)
        {
            try
            {
                var root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                {
                    MessageBox.Show(this, "这个路径所在的磁盘不存在:\n\n" + full, InstallInfo.AppName);
                    return false;
                }
                if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar),
                        root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this,
                        "不能直接装到磁盘根目录(" + root + ")。\n\n" +
                        "请新建一个子文件夹,例如 " + Path.Combine(root, "Yomi") + "。",
                        InstallInfo.AppName);
                    return false;
                }
                if (Directory.Exists(full))
                {
                    var existing = Directory.GetFileSystemEntries(full);
                    if (existing.Length > 0 && !Installer.IsExistingInstall(full))
                    {
                        MessageBox.Show(this,
                            "这个文件夹里已经有其他文件:\n\n" + full + "\n\n" +
                            "请换一个空文件夹,或者新建一个子文件夹(例如 " + Path.Combine(full, "Yomi") + ")。",
                            InstallInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return false;
                    }
                }
                Directory.CreateDirectory(full);
                var probe = Path.Combine(full, ".yomi-write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "这个目录不可写,请换一个位置(例如默认的当前用户目录或 D 盘):\n\n" + full + "\n\n" + ex.Message,
                    InstallInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        private void RunInstall(string directory, bool desktop, bool run)
        {
            try
            {
                var result = Installer.Install(directory, desktop, run, Report);
                Finish(result);
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private void Report(string message, int percent)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    _status.Text = message;
                    _progress.Value = Math.Max(0, Math.Min(100, percent));
                }));
            }
            catch (InvalidOperationException) { }
        }

        private void Finish(Installer.Result result)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    _busy = false;
                    if (Silent) { Close(); return; }
                    MessageBox.Show(this,
                        "安装完成。\n\n位置: " + result.Directory + "\n文件: " + result.Files + " 个\n\n" +
                        "卸载:Windows 设置 → 应用 → 已安装的应用 → " + InstallInfo.AppName + "\n" +
                        "或者运行安装目录里的 " + InstallInfo.UninstallerName + "。\n\n" +
                        "录像不会随卸载删除(默认在 视频\\Yomi)。",
                        InstallInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    Close();
                }));
            }
            catch (InvalidOperationException) { }
        }

        private void Fail(Exception ex)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    _busy = false;
                    _install.Enabled = true;
                    _browse.Enabled = true;
                    _dirBox.Enabled = true;
                    _desktopCheck.Enabled = true;
                    _runCheck.Enabled = true;
                    _progress.Visible = false;
                    _status.Text = "安装失败";
                    MessageBox.Show(this, "安装失败:\n\n" + ex.Message, InstallInfo.AppName,
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }));
            }
            catch (InvalidOperationException) { }
        }
    }
}
