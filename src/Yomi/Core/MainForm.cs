using System.Diagnostics;
using System.Drawing.Drawing2D;
using Yomi.Controls;
using Yomi.Graphics;
using Yomi.Media;

namespace Yomi.Core;

/// <summary>
/// Apex-inspired dark UI: near-black surfaces, Apex red accents, angular header.
/// Borderless window with a self-drawn title bar and owner-drawn controls.
/// </summary>
public sealed class MainForm : Form
{
    private readonly AppConfig _config;
    private D3DContext? _d3d;
    private Recorder? _recorder;
    private HotkeyWindow? _hotkey;
    private NotifyIcon? _tray;
    private System.Windows.Forms.Timer? _uiTimer;
    private List<CaptureTarget> _targets = new();

    private ApexDropdown _windowCombo = null!;
    private ApexDropdown _fpsCombo = null!;
    private ApexDropdown _bitrateCombo = null!;
    private ApexDropdown _codecCombo = null!;
    private ApexCheckBox _cursorCheck = null!;
    private ApexCheckBox _gameAudioCheck = null!;
    private ApexCheckBox _micCheck = null!;
    private ApexCheckBox _splitAudioCheck = null!;
    private TextBox _outputBox = null!;
    private ApexButton _recordButton = null!;
    private Label _statusLabel = null!;
    private Label _sizeHint = null!;
    private ApexCheckBox _replayCheck = null!;
    private ApexDropdown _replaySecondsCombo = null!;
    private ApexButton _saveReplayButton = null!;
    private bool _checkingUpdate;
    private HotkeyBox _recordHotkeyBox = null!;
    private HotkeyBox _replayHotkeyBox = null!;
    private ApexButton _uninstallButton = null!;
    private bool _exiting;
    private bool _skipSaveOnClose;

    private bool _dragging;
    private Point _dragOffset;
    private bool _codecProbeStarted;
    private bool _lowDiskNotified;
    /// <summary>True while the UI is being built from the config (suppresses saves).</summary>
    private bool _loadingUi;
    /// <summary>True once the user picked a capture target in this session.</summary>
    private bool _userPickedTarget;
    /// <summary>Capability summary shown next to the status ("NVENC · 音频 2 路").</summary>
    private string _envSummary = "";

    /// <summary>Automated test mode: never show modal dialogs.</summary>
    public static bool SuppressDialogs { get; set; }

    private void Warn(string message)
    {
        if (SuppressDialogs) Logger.Warn(message);
        else MessageBox.Show(this, message, "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    public MainForm()
    {
        _config = AppConfig.Load();
        _loadingUi = true;
        BuildUi();
        LoadTargets();
        _loadingUi = false;
        InitHotkey();
        InitTray();
        // Any change is written straight to config.json: a settings window that
        // only saves when you press record is not a settings window.
        _windowCombo.SelectedIndexChanged += (_, _) => { _userPickedTarget = true; UpdateSizeHint(); PersistSettings(); };
        _fpsCombo.SelectedIndexChanged += (_, _) => PersistSettings();
        _bitrateCombo.SelectedIndexChanged += (_, _) => PersistSettings();
        _codecCombo.SelectedIndexChanged += (_, _) => PersistSettings();
        _cursorCheck.CheckedChanged += (_, _) => PersistSettings();
        _gameAudioCheck.CheckedChanged += (_, _) => PersistSettings();
        _micCheck.CheckedChanged += (_, _) => PersistSettings();
        _splitAudioCheck.CheckedChanged += (_, _) => PersistSettings();
        _replaySecondsCombo.SelectedIndexChanged += (_, _) => PersistSettings();
        _outputBox.Leave += (_, _) => PersistSettings();
        _uiTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _uiTimer.Tick += (_, _) => UpdateStatus();
        _uiTimer.Start();
    }

    // ---- UI ---------------------------------------------------------------

    private static ApexCaption SectionCaption(string text, int x, int y) => new(text) { Location = new Point(x, y) };

    private void BuildUi()
    {
        Text = "Yomi 录屏";
        Font = ApexTheme.Font(9f);
        FormBorderStyle = FormBorderStyle.None;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(620, 672);
        AutoScaleMode = AutoScaleMode.None;
        BackColor = ApexTheme.Bg;
        DoubleBuffered = true;

        MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Y > 72) return;
            _dragging = true;
            _dragOffset = new Point(Cursor.Position.X - Left, Cursor.Position.Y - Top);
        };
        MouseMove += (_, _) =>
        {
            if (_dragging) Location = new Point(Cursor.Position.X - _dragOffset.X, Cursor.Position.Y - _dragOffset.Y);
        };
        MouseUp += (_, _) => _dragging = false;

        Controls.Add(ChromeButton("✕", ClientSize.Width - 42, () => { _exiting = true; Close(); }));
        Controls.Add(ChromeButton("–", ClientSize.Width - 74, () => WindowState = FormWindowState.Minimized));

        const int left = 26;
        const int contentWidth = 568;
        var y = 94;

        // ---- CAPTURE -------------------------------------------------------
        Controls.Add(SectionCaption("采集  CAPTURE", left, y));
        y += 24;
        _windowCombo = new ApexDropdown
        {
            Location = new Point(left, y),
            Width = 476,
            DisplayMember = "Display",
        };
        Controls.Add(_windowCombo);
        var refresh = new ApexButton { Text = "刷新", Location = new Point(left + 484, y), Size = new Size(84, 30) };
        refresh.Click += (_, _) => LoadTargets();
        Controls.Add(refresh);
        y += 52;

        Controls.Add(SectionCaption("帧率  FPS", left, y));
        Controls.Add(SectionCaption("码率  BITRATE", left + 124, y));
        Controls.Add(SectionCaption("编码格式  CODEC", left + 262, y));
        _fpsCombo = new ApexDropdown { Location = new Point(left, y + 20), Width = 100 };
        _fpsCombo.SetItems(new[] { "30 FPS", "60 FPS", "72 FPS", "80 FPS", "120 FPS", "144 FPS" }, $"{_config.Fps} FPS");
        if (_fpsCombo.SelectedIndex < 0) _fpsCombo.SelectedIndex = 1;
        _fpsCombo.SelectedIndexChanged += (_, _) => UpdateSizeHint();
        Controls.Add(_fpsCombo);

        _bitrateCombo = new ApexDropdown { Location = new Point(left + 124, y + 20), Width = 120 };
        _bitrateCombo.SetItems(new[] { "10 Mbps", "20 Mbps", "25 Mbps", "30 Mbps", "40 Mbps", "60 Mbps", "80 Mbps" }, $"{_config.BitrateMbps} Mbps");
        if (_bitrateCombo.SelectedIndex < 0) _bitrateCombo.SelectedIndex = 2;
        _bitrateCombo.SelectedIndexChanged += (_, _) => UpdateSizeHint();
        Controls.Add(_bitrateCombo);

        _sizeHint = new Label
        {
            Location = new Point(left + 124, y + 54),
            AutoSize = true,
            ForeColor = ApexTheme.Muted,
            BackColor = ApexTheme.Bg,
            Font = ApexTheme.Font(8f),
        };
        Controls.Add(_sizeHint);
        UpdateSizeHint();

        _codecCombo = new ApexDropdown { Location = new Point(left + 262, y + 20), Width = 160 };
        _codecCombo.SetItems(new[] { "自动 (推荐)", "H.264" }, CodecLabel(_config.Codec));
        if (_codecCombo.SelectedIndex < 0) _codecCombo.SelectedIndex = 0;
        // Probing the encoders costs real GPU work, so it runs only when the
        // codec list is first opened - never at startup, never during a game.
        _codecCombo.PopupOpening += (_, _) =>
        {
            if (_codecProbeStarted || CodecProbe.Cached is not null) return;
            _codecProbeStarted = true;
            CodecProbe.RunInBackground(ApplyCodecSupport);
        };
        Controls.Add(_codecCombo);
        y += 92;

        // ---- AUDIO ---------------------------------------------------------
        Controls.Add(SectionCaption("音频  AUDIO", left, y));
        y += 24;
        _gameAudioCheck = new ApexCheckBox
        {
            Text = "游戏声音",
            Location = new Point(left, y),
            Width = 92,
            Checked = _config.CaptureGameAudio,
        };
        _micCheck = new ApexCheckBox
        {
            Text = "麦克风",
            Location = new Point(left + 108, y),
            Width = 80,
            Checked = _config.CaptureMic,
        };
        _cursorCheck = new ApexCheckBox
        {
            Text = "鼠标指针",
            Location = new Point(left + 216, y),
            Width = 100,
            Checked = _config.CaptureCursor,
        };
        Controls.Add(_gameAudioCheck);
        Controls.Add(_micCheck);
        Controls.Add(_cursorCheck);
        // Sits on the same row, right of "鼠标指针": the row still has 252 px free.
        _splitAudioCheck = new ApexCheckBox
        {
            Text = "音频分轨(游戏/麦克风分开) ",
            Location = new Point(left + 330, y),
            Width = 238,
            Checked = _config.SeparateAudioTracks,
        };
        Controls.Add(_splitAudioCheck);
        y += 50;

        // ---- REPLAY --------------------------------------------------------
        Controls.Add(SectionCaption("回放缓冲  REPLAY", left, y));
        y += 24;
        _replayCheck = new ApexCheckBox
        {
            Text = "开启回放缓冲",
            Location = new Point(left, y),
            Width = 130,
        };
        _replayCheck.CheckedChanged += (_, _) => ToggleReplayBuffer();
        Controls.Add(_replayCheck);
        _replaySecondsCombo = new ApexDropdown
        {
            Location = new Point(left + 136, y - 1),
            Width = 100,
        };
        _replaySecondsCombo.SetItems(new[] { "15 秒", "30 秒", "60 秒", "120 秒" }, $"{_config.ReplaySeconds} 秒");
        if (_replaySecondsCombo.SelectedIndex < 0)
        {
            _config.ReplaySeconds = 30;
            _replaySecondsCombo.SelectedIndex = 1;
        }
        Controls.Add(_replaySecondsCombo);
        _saveReplayButton = new ApexButton
        {
            Text = $"保存回放  {_config.ReplayHotkey}",
            Location = new Point(left + 380, y - 3),
            Size = new Size(188, 28),
            Enabled = false,
        };
        _saveReplayButton.Click += (_, _) => _recorder?.SaveReplay();
        Controls.Add(_saveReplayButton);
        y += 44;

        // ---- HOTKEYS -------------------------------------------------------
        Controls.Add(SectionCaption("快捷键  HOTKEYS  (点击后按下新的组合键)", left, y));
        y += 24;
        _recordHotkeyBox = new HotkeyBox
        {
            Prefix = "录制  ",
            Location = new Point(left, y),
            Width = 270,
            DefaultBinding = new HotkeyBinding(0, 0x78), // F9
            Binding = HotkeyBinding.Parse(_config.Hotkey, new HotkeyBinding(0, 0x78)),
        };
        _replayHotkeyBox = new HotkeyBox
        {
            Prefix = "回放  ",
            Location = new Point(left + 284, y),
            Width = 284,
            DefaultBinding = new HotkeyBinding(0, 0x77), // F8
            Binding = HotkeyBinding.Parse(_config.ReplayHotkey, new HotkeyBinding(0, 0x77)),
        };
        _recordHotkeyBox.BindingChanged += (_, _) => ApplyHotkeys();
        _replayHotkeyBox.BindingChanged += (_, _) => ApplyHotkeys();
        Controls.Add(_recordHotkeyBox);
        Controls.Add(_replayHotkeyBox);
        y += 46;

        // ---- OUTPUT --------------------------------------------------------
        Controls.Add(SectionCaption("保存目录  OUTPUT", left, y));
        y += 24;
        var outputHost = new Panel
        {
            Location = new Point(left, y),
            Size = new Size(476, 26),
            BackColor = ApexTheme.Border,
            Padding = new Padding(1),
        };
        _outputBox = new TextBox
        {
            Text = _config.OutputDirectory,
            BorderStyle = BorderStyle.None,
            Dock = DockStyle.Fill,
            BackColor = ApexTheme.Panel,
            ForeColor = ApexTheme.Text,
            Font = ApexTheme.Font(9.5f),
        };
        outputHost.Controls.Add(_outputBox);
        Controls.Add(outputHost);
        var browse = new ApexButton { Text = "浏览", Location = new Point(left + 484, y - 2), Size = new Size(84, 30) };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = _outputBox.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK) _outputBox.Text = dialog.SelectedPath;
        };
        Controls.Add(browse);
        y += 60;

        // ---- RECORD --------------------------------------------------------
        _recordButton = new ApexButton
        {
            Text = "●    开始录制    F9",
            Accent = true,
            Location = new Point(left, y),
            Size = new Size(contentWidth, 50),
            Font = ApexTheme.Font(12f, FontStyle.Bold),
        };
        _recordButton.Click += (_, _) => ToggleRecording();
        _recordButton.Text = WithKey("●   开始录制", _recordHotkeyBox.Binding);
        Controls.Add(_recordButton);
        _saveReplayButton.Text = WithKey("保存回放", _replayHotkeyBox.Binding);

        _statusLabel = new Label
        {
            Location = new Point(left, y + 62),
            Size = new Size(contentWidth, 20),
            Text = "就绪",
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = ApexTheme.Muted,
            BackColor = ApexTheme.Bg,
            Font = ApexTheme.Font(9f, FontStyle.Bold),
        };
        Controls.Add(_statusLabel);

        // Bottom-right: one-button uninstall. Installed builds hand over to
        // uninst.exe (which shows the option to delete user data); the portable
        // build explains the folder to remove and can clean user data first.
        _uninstallButton = new ApexButton
        {
            Text = "卸载",
            Location = new Point(ClientSize.Width - 26 - 84, ClientSize.Height - 30),
            Size = new Size(84, 24),
        };
        _uninstallButton.Click += (_, _) => StartUninstall();
        Controls.Add(_uninstallButton);
    }

    private Label ChromeButton(string glyph, int x, Action onClick)
    {
        var label = new Label
        {
            Text = glyph,
            AutoSize = false,
            Size = new Size(28, 28),
            Location = new Point(x, 14),
            ForeColor = ApexTheme.Muted,
            BackColor = ApexTheme.HeaderBg,
            Font = ApexTheme.Font(10f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Cursor = Cursors.Hand,
        };
        label.MouseEnter += (_, _) => label.ForeColor = ApexTheme.Red;
        label.MouseLeave += (_, _) => label.ForeColor = ApexTheme.Muted;
        label.Click += (_, _) => onClick();
        return label;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width <= 0 || Height <= 0) return;
        using var path = ApexTheme.Rounded(new Rectangle(0, 0, Width, Height), 10);
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using (var border = new Pen(ApexTheme.Border))
            g.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);

        using (var band = new SolidBrush(ApexTheme.HeaderBg))
            g.FillRectangle(band, 1, 1, ClientSize.Width - 2, 71);
        var slash = new[]
        {
            new Point(1, 1), new Point(64, 1), new Point(34, 71), new Point(1, 71),
        };
        using (var red = new SolidBrush(ApexTheme.Red))
            g.FillPolygon(red, slash);
        using (var line = new Pen(ApexTheme.Red, 2f))
            g.DrawLine(line, 0, 72, ClientSize.Width, 72);

        using var titleFont = ApexTheme.Font(21f, FontStyle.Bold);
        using var subFont = ApexTheme.Font(7.5f, FontStyle.Bold);
        using var titleBrush = new SolidBrush(ApexTheme.Text);
        using var subBrush = new SolidBrush(ApexTheme.Muted);
        g.DrawString("YOMI", titleFont, titleBrush, 82, 8);
        g.DrawString("低延迟录屏  ·  GPU ZERO-COPY", subFont, subBrush, 84, 42);

        using var footFont = ApexTheme.Font(8f);
        using var footBrush = new SolidBrush(Color.FromArgb(96, 96, 96));
        g.DrawString("不注入  ·  不挂钩子  ·  不读内存  -  Windows.Graphics.Capture", footFont, footBrush, 26, ClientSize.Height - 24);
    }

    private void LoadTargets()
    {
        _targets = Win32.EnumerateCaptureTargets()
            .OrderBy(t => t.Kind == CaptureTargetKind.Monitor ? 0
                : t.Title.Contains("Apex", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(t => t.Kind)
            .ToList();

        var previous = _windowCombo.SelectedItem as CaptureTarget;
        _windowCombo.SetItems(_targets, previous);
        if (_windowCombo.SelectedIndex >= 0) { UpdateSizeHint(); return; }

        // Restore the remembered target: exact display string first (this also
        // covers monitor targets), then window title, then the game, then monitor 1.
        var index = -1;
        if (!string.IsNullOrEmpty(_config.TargetDisplay))
            index = _targets.FindIndex(t => t.Display.StartsWith(_config.TargetDisplay, StringComparison.Ordinal));
        if (index < 0)
            index = _targets.FindIndex(t => t.Kind == CaptureTargetKind.Window &&
                                             t.Title.Contains(_config.WindowTitle, StringComparison.OrdinalIgnoreCase));
        if (index < 0) index = _targets.FindIndex(t => t.Title.Contains("Apex", StringComparison.OrdinalIgnoreCase));
        if (index < 0) index = _targets.FindIndex(t => t.Kind == CaptureTargetKind.Monitor);
        if (index >= 0) _windowCombo.SelectedIndex = index;
        UpdateSizeHint();
    }

    private void InitHotkey()
    {
        _hotkey = new HotkeyWindow();
        _hotkey.HotkeyPressed += () => BeginInvoke(ToggleRecording);
        _hotkey.SaveReplayPressed += () => BeginInvoke(() =>
        {
            if (_replayCheck.Checked) _recorder?.SaveReplay();
        });
        if (!_hotkey.Register(_recordHotkeyBox.Binding, _replayHotkeyBox.Binding))
            Warn("快捷键注册失败(可能被其他程序占用),可在界面下方修改。");
    }

    private static string WithKey(string text, HotkeyBinding binding) =>
        binding.IsEmpty ? text : $"{text}    {binding.Text}";

    private void ApplyHotkeys()
    {
        _config.Hotkey = _recordHotkeyBox.Binding.Text;
        _config.ReplayHotkey = _replayHotkeyBox.Binding.Text;
        _config.Save();
        _saveReplayButton.Text = WithKey("保存回放", _replayHotkeyBox.Binding);
        _recordButton.Text = _recorder is null
            ? WithKey("●   开始录制", _recordHotkeyBox.Binding)
            : WithKey("■   停止录制", _recordHotkeyBox.Binding);
        if (_hotkey is not null && !_hotkey.Register(_recordHotkeyBox.Binding, _replayHotkeyBox.Binding))
            Warn("快捷键注册失败,可能被其他程序占用,请换一个组合。");
        UpdateStatus();
    }

    private void InitTray()
    {
        _tray = new NotifyIcon
        {
            // Reuse the exe's own icon so the tray matches the shortcut/taskbar.
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application,
            Text = "Yomi 录屏",
            Visible = true,
        };
        var menu = new ContextMenuStrip();
        menu.Items.Add("显示主窗口", null, (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); });
        menu.Items.Add("开始/停止录制", null, (_, _) => ToggleRecording());
        menu.Items.Add("打开录像文件夹", null, (_, _) => OpenOutputFolder());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add($"检查更新 (当前 v{UpdateChecker.CurrentVersion})", null, async (_, _) => await CheckForUpdatesAsync());
        menu.Items.Add("退出", null, (_, _) => { _exiting = true; Close(); });
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); };
    }

    // ---- recording --------------------------------------------------------

    private static int LeadingInt(ApexDropdown combo, int fallback)
    {
        var text = combo.SelectedItem?.ToString() ?? "";
        var digits = new string(text.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var value) ? value : fallback;
    }

    private void UpdateSizeHint()
    {
        if (_sizeHint is null) return;
        var mbps = LeadingInt(_bitrateCombo, 20);
        var mbPerMinute = mbps * 60 / 8.0;   // Mbit/s * 60 s / 8 bit = MB per minute
        var gbPerHour = mbps * 3600 / 8.0 / 1000.0;
        var hint = $"约 {mbPerMinute:F0} MB/分钟 · {gbPerHour:F1} GB/小时";
        if (_windowCombo?.SelectedItem is CaptureTarget target && target.Width > 0 && target.Height > 0)
        {
            var fps = LeadingInt(_fpsCombo, 60);
            // ~0.12 bits per pixel per frame keeps fast motion (FPS games) crisp;
            // snap up to the next preset so the hint always maps to a real choice.
            var recommended = target.Width * (long)target.Height * fps * 0.12 / 1_000_000.0;
            foreach (var tier in new[] { 10, 20, 25, 30, 40, 60, 80 })
            {
                if (recommended <= tier) { recommended = tier; break; }
            }
            if (recommended > 80) recommended = 80;
            hint += $" · 建议 {(int)recommended} Mbps";
        }
        _sizeHint.Text = hint;
    }

    private string GetCodecKey()
    {
        var text = _codecCombo.SelectedItem?.ToString() ?? "";
        if (text.StartsWith("HEVC", StringComparison.OrdinalIgnoreCase)) return "hevc";
        if (text.StartsWith("AV1", StringComparison.OrdinalIgnoreCase)) return "av1";
        if (text.StartsWith("H.264", StringComparison.OrdinalIgnoreCase)) return "h264";
        return "auto";
    }

    private static string CodecLabel(string key) => key switch
    {
        "hevc" => "HEVC (H.265)",
        "av1" => "AV1",
        "h264" => "H.264",
        _ => "自动 (推荐)",
    };

    /// <summary>Fills the codec list with what this machine can actually encode, mux and play.</summary>
    private void ApplyCodecSupport(CodecSupport support)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                var current = GetCodecKey();
                var items = new List<string> { "自动 (推荐)", "H.264" };
                foreach (var codec in new[] { NvencCodec.Hevc, NvencCodec.Av1 })
                {
                    if (!support.Encodable.Contains(codec) || !support.Muxable.Contains(codec)) continue;
                    var suffix = support.Decodable.Contains(codec) ? "" : "  (无解码器)";
                    items.Add(codec.DisplayName() + suffix);
                }
                _codecCombo.SetItems(items, CodecLabel(current));
                if (_codecCombo.SelectedIndex < 0) _codecCombo.SelectedIndex = 0;
            });
        }
        catch (InvalidOperationException)
        {
            // Form is closing.
        }
    }

    private void ToggleRecording()
    {
        // While the replay buffer runs, F9 must not tear it down by accident.
        if (_recorder is { IsReplayBuffering: true }) return;
        if (_recorder is null) StartRecording();
        else StopRecording();
    }

    private void SaveSettingsFromUi()
    {
        if (_windowCombo.SelectedItem is CaptureTarget selected && (_userPickedTarget || string.IsNullOrEmpty(_config.TargetDisplay)))
        {
            _config.WindowTitle = selected.Title;
            _config.TargetDisplay = selected.Display;
        }
        _config.Fps = LeadingInt(_fpsCombo, 60);
        _config.BitrateMbps = LeadingInt(_bitrateCombo, 20);
        _config.CaptureCursor = _cursorCheck.Checked;
        _config.CaptureGameAudio = _gameAudioCheck.Checked;
        _config.CaptureMic = _micCheck.Checked;
        _config.SeparateAudioTracks = _splitAudioCheck.Checked;
        _config.ReplaySeconds = Math.Clamp(LeadingInt(_replaySecondsCombo, 30), 5, 300);
        _config.Codec = GetCodecKey();
        var directory = _outputBox.Text.Trim();
        _config.OutputDirectory = directory.Length > 0 ? directory : new AppConfig().OutputDirectory;
    }

    /// <summary>
    /// Reads the UI back into the config and writes it right away, so changing a
    /// setting and closing the window (without recording) still keeps it.
    /// </summary>
    private void PersistSettings()
    {
        if (_loadingUi) return;
        SaveSettingsFromUi();
        _config.Save();
    }

    /// <summary>
    /// A window that opted out of screen capture (WDA_EXCLUDEFROMCAPTURE) makes
    /// every capture API return black frames. Refuse to start instead of
    /// silently writing a black video.
    /// </summary>
    private bool EnsureCaptureAllowed(CaptureTarget target)
    {
        if (target.Kind != CaptureTargetKind.Window || !Win32.IsCaptureProtected(target.Handle)) return true;
        Logger.Warn($"Capture refused: window 0x{target.Handle:X} is excluded from screen capture");
        MessageBox.Show(this,
            "这个窗口现在不允许被截屏(系统会把它的画面从所有录屏接口中排除),这时开始录制只会得到黑屏。\n\n" +
            "• 把游戏切成「无边框窗口」,刷新列表后重试\n" +
            "• 或者重启游戏,在它切入保护状态之前就开始录制\n\n" +
            "这是游戏/反作弊一侧的限制,任何外部录屏软件都一样;注入式绕过我们刻意不做。",
            "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    private void StartRecording()
    {
        if (_windowCombo.SelectedItem is not CaptureTarget target)
        {
            MessageBox.Show(this, "请先选择要录制的游戏窗口或显示器。", "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (target.Kind == CaptureTargetKind.Window && target.IsMinimized)
        {
            MessageBox.Show(this, "该窗口已最小化。请先切回游戏窗口再开始录制。", "Yomi",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!EnsureCaptureAllowed(target)) return;

        PersistSettings();
        _lowDiskNotified = false;

        // Never start a recording that can run the drive out of space.
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(_config.OutputDirectory));
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.AvailableFreeSpace < 2L * 1024 * 1024 * 1024)
                {
                    MessageBox.Show(this,
                        $"磁盘剩余空间不足 2 GB({drive.Name})。请清理空间或更换保存目录。",
                        "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Disk space check failed: {ex.Message}");
        }

        try
        {
            _d3d ??= D3DContext.Create();
            var recorder = new Recorder(_d3d);
            recorder.Stopped += file => OnRecorderStopped(recorder, file);
            if (!recorder.Start(target, _config))
            {
                recorder.Dispose();
                MessageBox.Show(this,
                    "启动录制失败,详情见日志:\n" + Path.Combine(Logger.LogDirectory, "app.log"),
                    "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            _recorder = recorder;
        }
        catch (Exception ex)
        {
            Logger.Error("Start recording failed", ex);
            MessageBox.Show(this, "启动录制失败: " + ex.Message + "\n日志: " + Logger.LogDirectory, "Yomi",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        _recordButton.Text = WithKey("■   停止录制", _recordHotkeyBox.Binding);
        _replayCheck.Enabled = false;
        SetControlsEnabled(false);
        Win32.KeepSystemAwake();
        UpdateStatus();
    }

    /// <summary>True while the replay checkbox is being reset programmatically.</summary>
    private bool _suppressReplayToggle;

    private void ToggleReplayBuffer()
    {
        if (_suppressReplayToggle) return;
        if (_replayCheck.Checked)
        {
            if (_recorder is not null)
            {
                // Something is already running; revert the checkbox without
                // running the "stop" branch through the event handler.
                _suppressReplayToggle = true;
                _replayCheck.Checked = false;
                _suppressReplayToggle = false;
                return;
            }
            if (_windowCombo.SelectedItem is not CaptureTarget target)
            {
                _replayCheck.Checked = false;
                MessageBox.Show(this, "请先选择要录制的游戏窗口或显示器。", "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            PersistSettings();
            if (!EnsureCaptureAllowed(target))
            {
                _replayCheck.Checked = false;
                return;
            }
            try
            {
                _d3d ??= D3DContext.Create();
                var recorder = new Recorder(_d3d);
                recorder.Stopped += file => OnRecorderStopped(recorder, file);
                recorder.ReplaySaved += OnReplaySaved;
                recorder.ReplayStopped += OnReplayStopped;
                if (!recorder.StartReplay(target, _config))
                {
                    recorder.Dispose();
                    _replayCheck.Checked = false;
                    MessageBox.Show(this, "启动回放缓冲失败(需要可用的硬件编码器),详情见日志。", "Yomi",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                _recorder = recorder;
                _saveReplayButton.Enabled = true;
                _recordButton.Enabled = false;
                SetControlsEnabled(false);
                _replayCheck.Enabled = true;
                Win32.KeepSystemAwake();
            }
            catch (Exception ex)
            {
                Logger.Error("Start replay failed", ex);
                _replayCheck.Checked = false;
                MessageBox.Show(this, "启动回放缓冲失败: " + ex.Message, "Yomi",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        else
        {
            var recorder = _recorder;
            _recorder = null;
            try { recorder?.Stop(); }
            catch (Exception ex) { Logger.Error("Stop replay failed", ex); }
            recorder?.Dispose();
            _saveReplayButton.Enabled = false;
            _recordButton.Enabled = true;
            SetControlsEnabled(true);
            Win32.AllowSystemSleep();
            ReleaseIdleDevice();
        }
        UpdateStatus();
    }

    private void OnReplaySaved(string? file)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed || _tray is null) return;
                if (file is not null)
                    _tray.ShowBalloonTip(2000, "Yomi", "回放已保存:\n" + file, ToolTipIcon.Info);
                else
                    _tray.ShowBalloonTip(2000, "Yomi", "回放保存失败,详情见日志。", ToolTipIcon.Warning);
            });
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnReplayStopped()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                if (_recorder is not null)
                {
                    _recorder.Dispose();
                    _recorder = null;
                }
                _replayCheck.Checked = false;
                _saveReplayButton.Enabled = false;
                _recordButton.Enabled = true;
                SetControlsEnabled(true);
                Win32.AllowSystemSleep();
                ReleaseIdleDevice();
                UpdateStatus();
            });
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void StopRecording()
    {
        var recorder = _recorder;
        _recorder = null;
        try { recorder?.Stop(); }
        catch (Exception ex) { Logger.Error("Stop recording failed", ex); }
        recorder?.Dispose();
        OnRecordingEnded();
    }

    private void OnRecorderStopped(Recorder source, string? file)
    {
        if (IsDisposed || !IsHandleCreated) return;
        var summary = source.LastSummary;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                if (_recorder is not null)
                {
                    _recorder.Dispose();
                    _recorder = null;
                }
                OnRecordingEnded();
                if (file is not null && _tray is not null)
                {
                    var detail = summary is null ? "" : $" ({summary})";
                    _tray.ShowBalloonTip(2500, "Yomi", $"录像已保存{detail}\n{file}", ToolTipIcon.Info);
                }
            });
        }
        catch (InvalidOperationException)
        {
            // Form is closing; nothing to update.
        }
    }

    private void OnRecordingEnded()
    {
        _recordButton.Text = WithKey("●   开始录制", _recordHotkeyBox.Binding);
        _recordButton.Enabled = true;
        _replayCheck.Enabled = true;
        if (_recorder is null)
        {
            _replayCheck.Checked = false;
            _saveReplayButton.Enabled = false;
        }
        SetControlsEnabled(true);
        Win32.AllowSystemSleep();
        ReleaseIdleDevice();
        UpdateStatus();
    }

    /// <summary>
    /// Drops the D3D device once nothing is being recorded. Holding an idle
    /// device keeps the discrete GPU powered (and warm) on laptops, which costs
    /// the game frames and battery. Recreating it takes ~50 ms, at start only.
    /// </summary>
    private void ReleaseIdleDevice()
    {
        if (_recorder is not null) return;
        _d3d?.Dispose();
        _d3d = null;
    }

    private void SetControlsEnabled(bool enabled)
    {
        _windowCombo.Enabled = enabled;
        _fpsCombo.Enabled = enabled;
        _bitrateCombo.Enabled = enabled;
        _codecCombo.Enabled = enabled;
        _cursorCheck.Enabled = enabled;
        _gameAudioCheck.Enabled = enabled;
        _micCheck.Enabled = enabled;
        _splitAudioCheck.Enabled = enabled;
        _replaySecondsCombo.Enabled = enabled;
        _outputBox.Enabled = enabled;
        _uninstallButton.Enabled = enabled;
    }

    /// <summary>
    /// Bottom-right uninstall button. Installed builds start uninst.exe (same
    /// dialog as Settings → Apps, including the opt-in cleanup of user data).
    /// The portable build cannot be "uninstalled" from the registry, so it
    /// explains which folder to delete and offers to clean selected user data.
    /// </summary>
    private void StartUninstall()
    {
        if (_recorder is not null) return;
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var uninstaller = Path.Combine(baseDir, "uninst.exe");
        if (File.Exists(uninstaller))
        {
            try
            {
                Logger.Info("Starting uninstaller: " + uninstaller);
                Process.Start(new ProcessStartInfo(uninstaller)
                {
                    UseShellExecute = true,
                    WorkingDirectory = baseDir,
                });
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to start uninstaller", ex);
                Warn("无法启动卸载程序: " + ex.Message);
            }
            return;
        }

        if (SuppressDialogs)
        {
            Logger.Info("Uninstall clicked (portable build)");
            return;
        }

        var folder = Directory.GetParent(baseDir)?.FullName ?? baseDir;
        using var dialog = new UninstallDialog(folder);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        // Do not write config.json back after the user asked to remove it.
        _skipSaveOnClose = true;
        _exiting = true;
        Close();

        var cleaned = new List<string>();
        if (dialog.DeleteRecordings)
        {
            var removed = UserData.DeleteRecordings(_config.OutputDirectory);
            cleaned.Add($"录像文件 {removed} 个");
        }
        if (dialog.DeleteUserData && UserData.DeleteSettingsAndLogs())
            cleaned.Add("设置和日志");

        var prefix = cleaned.Count > 0 ? string.Join("、", cleaned) + " 已清除。\n\n" : "";
        MessageBox.Show(
            prefix + "请手动删除软件文件夹完成卸载:\n" + folder,
            "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>
    /// Manual "check for updates": the only network request the app ever makes,
    /// only when the user asks from the tray menu. Nothing is sent but a plain
    /// GET for the latest release info.
    /// </summary>
    private async Task CheckForUpdatesAsync()
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        try
        {
            var info = await UpdateChecker.CheckAsync();
            if (IsDisposed) return;
            if (info is null)
            {
                if (SuppressDialogs) { Logger.Warn("Update check failed"); return; }
                MessageBox.Show(this, "检查更新失败:无法连接 GitHub,请检查网络后重试。", "Yomi",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!info.HasUpdate)
            {
                if (SuppressDialogs) { Logger.Info("Update check: already latest " + info.Current); return; }
                MessageBox.Show(this, $"当前已是最新版本 (v{info.Current})。", "Yomi",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (SuppressDialogs) { Logger.Info($"Update check: newer {info.Latest} available"); return; }
            var answer = MessageBox.Show(this,
                $"发现新版本 {info.Latest}(当前 v{info.Current})。\n\n是否打开发布页面下载?",
                "Yomi", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(info.ReleaseUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn("Update check UI failed: " + ex.Message);
        }
        finally
        {
            _checkingUpdate = false;
        }
    }

    private void UpdateStatus()
    {
        var r = _recorder;
        if (r is { IsReplayBuffering: true })
        {
            _statusLabel.Text = $"● 回放缓冲中 · 最近 {_config.ReplaySeconds} 秒  ({(_replayHotkeyBox.Binding.IsEmpty ? "按钮" : _replayHotkeyBox.Binding.Text)} 保存)";
            _statusLabel.ForeColor = ApexTheme.Red;
            if (_tray is not null) _tray.Text = "Yomi - 回放缓冲中";
        }
        else if (r is { IsRecording: true })
        {
            // Stop safely before the drive runs out mid-recording.
            if (!_lowDiskNotified)
            {
                try
                {
                    var root = Path.GetPathRoot(Path.GetFullPath(_config.OutputDirectory));
                    if (!string.IsNullOrEmpty(root) && new DriveInfo(root).AvailableFreeSpace < 500L * 1024 * 1024)
                    {
                        _lowDiskNotified = true;
                        StopRecording();
                        _tray?.ShowBalloonTip(3000, "Yomi", "磁盘空间不足,录制已停止并保存。", ToolTipIcon.Warning);
                        return;
                    }
                }
                catch { }
            }

            var span = r.Elapsed;
            _statusLabel.Text = $"● 录制中 {span:hh\\:mm\\:ss}   {r.CurrentFps:F0} FPS   丢帧 {r.FramesDropped}";
            _statusLabel.ForeColor = ApexTheme.Red;
            if (_tray is not null) _tray.Text = $"Yomi - 录制中 {span:hh\\:mm\\:ss}";
        }
        else
        {
            _statusLabel.Text = _envSummary.Length > 0 ? $"就绪 · {_envSummary}" : "就绪";
            _statusLabel.ForeColor = ApexTheme.Muted;
            if (_tray is not null) _tray.Text = "Yomi";
        }
    }

    private void OpenOutputFolder()
    {
        try
        {
            Directory.CreateDirectory(_config.OutputDirectory);
            Process.Start("explorer.exe", _config.OutputDirectory);
        }
        catch (Exception ex) { Logger.Error("Open folder failed", ex); }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // Capability audit (encoder / audio devices / output path) on a worker
        // thread: it enumerates MFTs and audio endpoints, which must not block
        // the first paint.
        Task.Run(() =>
        {
            try
            {
                var report = EnvironmentCheck.Audit(_config);
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(() =>
                {
                    if (IsDisposed) return;
                    _envSummary = report.Summary;
                    UpdateStatus();
                });
            }
            catch (Exception ex)
            {
                Logger.Warn("Environment audit failed: " + ex.Message);
            }
        });

        // Resolve the codec list as soon as the window appears: "auto" can only
        // pick HEVC/AV1 (roughly a third smaller at the same quality) once the
        // probe has run, and doing it here means the answer is ready before the
        // first recording instead of after the dropdown is opened.
        if (SuppressDialogs || _codecProbeStarted || CodecProbe.Cached is not null) return;
        _codecProbeStarted = true;
        // Deliberately delayed: the probe spins up a D3D device and an NVENC
        // session, which wakes the discrete GPU. Doing that the instant the
        // window appears means opening the tool heats up the laptop for nothing.
        var probeDelay = new System.Windows.Forms.Timer { Interval = 3000 };
        probeDelay.Tick += (_, _) =>
        {
            probeDelay.Stop();
            probeDelay.Dispose();
            CodecProbe.RunInBackground(ApplyCodecSupport);
        };
        probeDelay.Start();
    }

    // ---- lifetime ---------------------------------------------------------

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && _recorder is not null)
        {
            if (_recorder.IsReplayBuffering)
            {
                // Just stop buffering; there is no file to save.
                _replayCheck.Checked = false;
            }
            else
            {
                var answer = MessageBox.Show(this, "正在录制,确定退出吗?录像会先保存。", "Yomi",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer == DialogResult.No)
                {
                    e.Cancel = true;
                    return;
                }
                StopRecording();
            }
        }

        // Read the UI one last time: settings changed since the last save must
        // survive closing the window. Skipped when the user asked to wipe them.
        if (!_skipSaveOnClose)
        {
            SaveSettingsFromUi();
            _config.Save();
        }
        _uiTimer?.Stop();
        _hotkey?.Dispose();
        _tray?.Dispose();
        _d3d?.Dispose();
        base.OnFormClosing(e);
    }
}

