using System.Runtime.InteropServices;
using Yomi.Graphics;
using Yomi.Media;
using NAudio.CoreAudioApi;

namespace Yomi.Core;

/// <summary>
/// Capability audit run at startup, so a missing piece of the puzzle is reported
/// in plain language instead of failing in the middle of somebody's match.
/// Nothing here touches another process: it asks Windows about the OS build,
/// the capture stack, the encoders this driver exposes and the audio endpoints.
/// </summary>
public static class EnvironmentCheck
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private const int SmRemoteSession = 0x1000;

    /// <summary>
    /// Returns a message when this machine simply cannot run the recorder.
    /// Called before the window exists: a dialog at that point is readable, and
    /// a recorder that starts and then fails is not.
    /// </summary>
    public static string? BlockingProblem()
    {
        var version = Environment.OSVersion.Version;
        if (version.Build < 19041)
        {
            return $"当前系统是 Windows {version.Major}.{version.Minor} (内部版本 {version.Build}),\n" +
                   "Yomi 需要 Windows 10 2004(内部版本 19041)或更高版本。\n\n" +
                   "低版本缺少 Windows.Graphics.Capture 的窗口采集能力,继续启动只会在录制时失败。";
        }

        // A remote session has no compositor surface to capture.
        if (GetSystemMetrics(SmRemoteSession) != 0)
        {
            return "当前是远程桌面会话。远程桌面下 Windows 的窗口采集不可用,\n" +
                   "Yomi 只能在本机登录的桌面上录制。请在本机会话中启动。";
        }

        if (!WgcCapture.IsSupported())
        {
            return "系统的 Windows.Graphics.Capture 不可用(缺少图形采集组件或被策略禁用),\n" +
                   "Yomi 无法采集任何画面。请升级系统或检查组策略。";
        }

        return null;
    }

    /// <summary>Result of the non-blocking audit, shown in the status line.</summary>
    public sealed class Report
    {
        /// <summary>Short summary for the status line, e.g. "NVENC · 音频 2 路".</summary>
        public string Summary { get; set; } = "";
        /// <summary>Human-readable problems; empty when everything looks usable.</summary>
        public List<string> Warnings { get; } = new();
        public bool HardwareEncoderAvailable { get; set; }
    }

    /// <summary>
    /// Non-blocking checks. Enumerating encoders and audio endpoints costs a few
    /// hundred milliseconds, so this runs on a worker thread after the window is
    /// visible, never on the UI thread and never on the capture thread.
    /// </summary>
    public static Report Audit(AppConfig config)
    {
        var report = new Report();

        try
        {
            var nvenc = NvencEncoder.IsHardwarePresent;
            var hardware = MfWriter.GetH264Encoders(hardwareOnly: true);
            var all = MfWriter.GetH264Encoders(hardwareOnly: false);

            if (nvenc)
            {
                report.Summary = "NVENC";
                report.HardwareEncoderAvailable = true;
            }
            else if (hardware.Count > 0)
            {
                report.Summary = ShortName(hardware[0]);
                report.HardwareEncoderAvailable = true;
            }
            else if (all.Count > 0)
            {
                report.Summary = "软件编码";
                report.Warnings.Add("没有找到可用的硬件编码器,录制会退回 CPU 编码:CPU 占用高,游戏容易掉帧。");
            }
            else
            {
                // No encoder at all: the Media Foundation H.264 encoder is a
                // Windows component, so this means the codec stack is broken.
                report.Summary = "无可用编码器";
                report.Warnings.Add("系统的 H.264 编码器不可用(媒体组件缺失或被精简版系统移除),点击录制会失败。" +
                                    "请安装完整的 Windows 媒体功能包。");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Encoder audit failed: {ex.Message}");
        }

        var renderCount = 0;
        var captureCount = 0;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            renderCount = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Count;
            captureCount = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Count;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Audio endpoint audit failed: {ex.Message}");
        }

        if (config.CaptureGameAudio && renderCount == 0)
            report.Warnings.Add("系统里没有正在工作的播放设备,游戏声音录不到(录像会是静音)。");
        if (config.CaptureMic && captureCount == 0)
            report.Warnings.Add("系统里没有正在工作的麦克风,麦克风轨会是静音;不需要请在界面上取消勾选。");

        report.Summary += $" · 音频 {renderCount} 路";

        // The MP4 writer takes a URL, and '#'/'%'/'?' end the path there.
        if (config.OutputDirectory.IndexOfAny(new[] { '#', '%', '?' }) >= 0)
            report.Warnings.Add("保存目录的路径里带有 # % ? 之一,MP4 写入会失败。请换一个不含这些字符的目录。");
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(config.OutputDirectory));
            if (!string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Network)
                report.Warnings.Add("保存目录在网络驱动器上:码率高时网络抖动会拖慢写入,可能丢帧。建议录到本地磁盘。");
        }
        catch { }

        foreach (var warning in report.Warnings) Logger.Warn("Environment: " + warning);
        return report;
    }

    private static string ShortName(string encoderName)
    {
        var name = encoderName.Replace(" MFT", "", StringComparison.OrdinalIgnoreCase).Trim();
        return name.Length > 26 ? name[..26] : name;
    }
}
