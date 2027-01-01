using Yomi.Core;
using Yomi.Graphics;
using Yomi.Media;

namespace Yomi;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Logger.Init();
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && args[1] == "--selftest")
        {
            var log = Path.Combine(Path.GetTempPath(), "yomi-selftest.log");
            Environment.Exit(SelfTest.Run(log));
        }
        if (args.Length > 1 && args[1] == "--check-update")
        {
            var log = Path.Combine(Path.GetTempPath(), "yomi-update.log");
            var info = UpdateChecker.CheckAsync().GetAwaiter().GetResult();
            File.WriteAllText(log, info is null
                ? "check failed"
                : $"current={info.Current} latest={info.Latest} hasUpdate={info.HasUpdate} url={info.ReleaseUrl}");
            Environment.Exit(info is null ? 1 : 0);
        }
        // Verification-only entry points are compiled out of Release builds: a
        // shipped recorder should not contain a hidden "screenshot a window to a
        // file" mode, which is exactly the kind of feature heuristic AV engines
        // look for. Debug builds keep them for testing.
#if DEBUG
        if (args.Length > 2 && args[1] == "--screenshot-ui")
        {
            ScreenshotUi(args[2]);
            return;
        }
        if (args.Length > 2 && args[1] == "--inspect")
        {
            var log = Path.Combine(Path.GetTempPath(), "yomi-inspect.log");
            Environment.Exit(MediaInspector.Run(args[2], log));
        }
#endif

        using var mutex = new Mutex(true, "Yomi.SingleInstance", out var isNew);
        if (!isNew) return;

        Logger.Info("Yomi starting");

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // Refuse to start on a machine that cannot capture at all, with an
        // explanation instead of a failure in the middle of a match.
        var blocking = EnvironmentCheck.BlockingProblem();
        if (blocking is not null)
        {
            Logger.Error("Environment check failed: " + blocking.Replace("\n", " "));
            MessageBox.Show(blocking, "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (Win32.IsElevated())
        {
            Logger.Warn("Running elevated: a recorder must run with normal user rights");
            MessageBox.Show(
                "Yomi 正以管理员权限运行。\n\n" +
                "录屏不需要管理员权限:请用普通权限启动。以管理员身份运行时,采集普通权限的游戏窗口会失败,\n" +
                "反作弊也更容易对提权的未签名程序产生怀疑。",
                "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        try
        {
            MfWriter.Startup();
        }
        catch (Exception ex)
        {
            Logger.Error("Media Foundation startup failed", ex);
            MessageBox.Show("Media Foundation 初始化失败: " + ex.Message, "Yomi",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        try
        {
            Application.Run(new MainForm());
        }
        finally
        {
            try { MfWriter.Shutdown(); } catch { }
            Logger.Info("Yomi exited (process exit)");
        }
    }

#if DEBUG
    /// <summary>
    /// Hidden verification mode: renders the main window to a PNG and records
    /// the window itself for 800 ms to prove the WGC capture chain works.
    /// </summary>
    private static void ScreenshotUi(string path)
    {
        MainForm.SuppressDialogs = true;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        try
        {
            MfWriter.Startup();
            using var form = new MainForm
            {
                ShowInTaskbar = false,
            };
            form.Show();
            Application.DoEvents();
            Thread.Sleep(150);
            Application.DoEvents();

            using (var bmp = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }

            try
            {
                using var d3d = D3DContext.Create();
                var frames = 0;
                var width = 0;
                var height = 0;
                Bitmap? live = null;
                using var capture = new WgcCapture(d3d, CaptureTarget.FromWindow(form.Handle), captureCursor: false);
                capture.FrameArrived += (texture, w, h, _) =>
                {
                    Interlocked.Increment(ref frames);
                    width = w;
                    height = h;
                    if (live is not null) return;
                    // Save the real compositor output (exactly what the user sees).
                    var desc = texture.Description;
                    desc.BindFlags = Vortice.Direct3D11.BindFlags.None;
                    desc.Usage = Vortice.Direct3D11.ResourceUsage.Staging;
                    desc.CPUAccessFlags = Vortice.Direct3D11.CpuAccessFlags.Read;
                    desc.MiscFlags = Vortice.Direct3D11.ResourceOptionFlags.None;
                    using var staging = d3d.Device.CreateTexture2D(desc);
                    d3d.Context.CopyResource(staging, texture);
                    var map = d3d.Context.Map(staging, 0, Vortice.Direct3D11.MapMode.Read);
                    try
                    {
                        using var view = new Bitmap(w, h, map.RowPitch,
                            System.Drawing.Imaging.PixelFormat.Format32bppArgb, map.DataPointer);
                        live = new Bitmap(view);
                    }
                    finally
                    {
                        d3d.Context.Unmap(staging, 0);
                    }
                };
                capture.Start();
                var until = Environment.TickCount64 + 800;
                while (Environment.TickCount64 < until)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                capture.Stop();
                if (live is not null)
                {
                    live.Save(path + ".live.png", System.Drawing.Imaging.ImageFormat.Png);
                    live.Dispose();
                }
                Logger.Info($"UI screenshot saved to {path}; WGC self-capture got {frames} frames ({width}x{height})");
            }
            catch (Exception ex)
            {
                Logger.Error("WGC self-capture test failed", ex);
            }

            // Automation: monitor (fullscreen) capture starts without errors.
            try
            {
                var monitors = Win32.EnumerateMonitors();
                if (monitors.Count > 0)
                {
                    using var d3dM = D3DContext.Create();
                    var framesM = 0;
                    using var capM = new WgcCapture(d3dM, monitors[0], captureCursor: false);
                    capM.FrameArrived += (_, _, _, _) => Interlocked.Increment(ref framesM);
                    capM.Start();
                    var untilM = Environment.TickCount64 + 500;
                    while (Environment.TickCount64 < untilM)
                    {
                        Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    capM.Stop();
                    Logger.Info($"Monitor capture test: {monitors[0].Display} frames={framesM} -> PASS (no exception)");
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Monitor capture test failed", ex);
            }

            // Automation: dropdown popup plumbing (open -> select -> close).
            try
            {
                var dropDown = new Controls.ApexDropdown
                {
                    Location = new Point(300, 470),
                    Width = 140,
                };
                form.Controls.Add(dropDown);
                dropDown.SetItems(new[] { "10 FPS", "20 FPS", "30 FPS" });
                var selected = -1;
                dropDown.SelectedIndexChanged += (_, _) => selected = dropDown.SelectedIndex;
                dropDown.OpenPopup();
                Application.DoEvents();
                var opened = dropDown.HasPopupForTest;
                dropDown.SelectForTest(2);
                Application.DoEvents();
                var closed = !dropDown.HasPopupForTest;
                Logger.Info($"Dropdown test: opened={opened} selected={selected} closed={closed} -> {(opened && selected == 2 && closed ? "PASS" : "FAIL")}");
            }
            catch (Exception ex)
            {
                Logger.Error("Dropdown test failed", ex);
            }

            // Automation: two consecutive recording sessions on the SAME D3D
            // context (regression test: capture must not dispose shared device
            // state, otherwise the second start fails).
            try
            {
                using var d3d2 = D3DContext.Create();
                var config = new AppConfig
                {
                    Fps = 60,
                    BitrateMbps = 20,
                    CaptureCursor = false,
                    CaptureGameAudio = true,
                    CaptureMic = false,
                    // Honour the real setting so the split-audio path can be verified.
                    SeparateAudioTracks = AppConfig.Load().SeparateAudioTracks,
                    OutputDirectory = Path.Combine(Path.GetTempPath(), "yomi-recordtest"),
                };
                Directory.CreateDirectory(config.OutputDirectory);
                for (var session = 1; session <= 2; session++)
                {
                    using var recorder = new Recorder(d3d2);
                    using var done = new ManualResetEventSlim();
                    string? recorded = null;
                    recorder.Stopped += file => { recorded = file; done.Set(); };
                    if (recorder.Start(CaptureTarget.FromWindow(form.Handle), config))
                    {
                        var until = Environment.TickCount64 + 1500;
                        while (Environment.TickCount64 < until)
                        {
                            Application.DoEvents();
                            Thread.Sleep(10);
                        }
                        recorder.Stop();
                        done.Wait(5000);
                        var size = recorded is not null && File.Exists(recorded) ? new FileInfo(recorded).Length : 0;
                        Logger.Info($"Record test #{session}: file={recorded} size={size:N0} -> {(size > 10_000 ? "PASS" : "FAIL")}");
                        if (recorded is not null && File.Exists(recorded))
                        {
                            var report = MediaInspector.Inspect(recorded);
                            var startMatch = System.Text.RegularExpressions.Regex.Match(report,
                                @"A/V offset at start:\s+(-?\d+(?:\.\d+)?)ms");
                            var endMatch = System.Text.RegularExpressions.Regex.Match(report,
                                @"A/V offset at end:\s+(-?\d+(?:\.\d+)?)ms");
                            if (startMatch.Success)
                            {
                                var startMs = double.Parse(startMatch.Groups[1].Value,
                                    System.Globalization.CultureInfo.InvariantCulture);
                                var endMs = endMatch.Success
                                    ? double.Parse(endMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
                                    : double.NaN;
                                // The audio device's pre-roll (~100 ms) is discarded
                                // on purpose, so the audio track may start a little
                                // after the video; what matters for sync is that the
                                // offset does not grow (end offset) and stays small.
                                var syncOk = Math.Abs(startMs) < 200 && Math.Abs(endMs) < 250;
                                Logger.Info($"A/V sync test #{session}: start={startMs:F0}ms end={endMs:F0}ms -> {(syncOk ? "PASS" : "FAIL")}");
                            }
                        }
                    }
                    else
                    {
                        Logger.Error($"Record test #{session}: recorder failed to start");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Record test failed", ex);
            }

            // Automation: instant replay (buffer 5 s, save a clip, verify it).
            try
            {
                using var d3d3 = D3DContext.Create();
                var replayConfig = new AppConfig
                {
                    Fps = 60,
                    BitrateMbps = 20,
                    CaptureCursor = false,
                    CaptureGameAudio = true,
                    CaptureMic = false,
                    ReplaySeconds = 5,
                    OutputDirectory = Path.Combine(Path.GetTempPath(), "yomi-replaytest"),
                };
                Directory.CreateDirectory(replayConfig.OutputDirectory);
                using var replay = new Recorder(d3d3);
                using var savedEvent = new ManualResetEventSlim();
                string? saved = null;
                replay.ReplaySaved += file => { saved = file; savedEvent.Set(); };
                if (replay.StartReplay(CaptureTarget.FromWindow(form.Handle), replayConfig))
                {
                    var until = Environment.TickCount64 + 2000;
                    while (Environment.TickCount64 < until)
                    {
                        Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    replay.SaveReplay();
                    savedEvent.Wait(5000);
                    var size = saved is not null && File.Exists(saved) ? new FileInfo(saved).Length : 0;
                    Logger.Info($"Replay test: file={saved} size={size} -> {(size > 200 ? "PASS" : "FAIL")}");
                }
                else
                {
                    Logger.Error("Replay test: StartReplay failed");
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Replay test failed", ex);
            }

            form.Close();
        }
        catch (Exception ex)
        {
            Logger.Error("Screenshot mode failed", ex);
        }
        finally
        {
            try { MfWriter.Shutdown(); } catch { }
        }
    }
#endif
}

