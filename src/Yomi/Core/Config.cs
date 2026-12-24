using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yomi.Core;

public sealed class AppConfig
{
    public string WindowTitle { get; set; } = "Apex Legends";

    /// <summary>Exact display string of the last capture target (window or monitor).</summary>
    public string TargetDisplay { get; set; } = "";
    public int Fps { get; set; } = 60;
    public int BitrateMbps { get; set; } = 20;
    public bool CaptureCursor { get; set; } = true;
    public bool CaptureGameAudio { get; set; } = true;
    public bool CaptureMic { get; set; } = true;
    public float GameVolume { get; set; } = 1.0f;
    public float MicVolume { get; set; } = 1.0f;

    /// <summary>
    /// Write game audio and microphone as two separate AAC tracks instead of one
    /// mixed track. Instant replay always mixes (single track).
    /// </summary>
    public bool SeparateAudioTracks { get; set; }
    public string OutputDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Yomi");
    public string Hotkey { get; set; } = "F9";

    /// <summary>Video codec: auto | h264 | hevc | av1. "auto" uses the best codec this machine supports.</summary>
    public string Codec { get; set; } = "auto";

    /// <summary>Instant replay: keep the last N seconds in memory.</summary>
    public int ReplaySeconds { get; set; } = 30;
    public string ReplayHotkey { get; set; } = "F8";

    /// <summary>
    /// Fragment the MP4 while writing (crash-safe) . Editors sometimes dislike
    /// fragmented files; set false to write a regular MP4 (loses crash safety).
    /// </summary>
    public bool FragmentMp4 { get; set; } = true;

    [JsonIgnore]
    public static string ConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yomi", "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), JsonOptions);
                if (cfg is not null)
                {
                    if (string.IsNullOrWhiteSpace(cfg.OutputDirectory)) cfg.OutputDirectory = new AppConfig().OutputDirectory;
                    if (cfg.Fps <= 0 || cfg.Fps > 240) cfg.Fps = 60;
                    if (cfg.BitrateMbps < 2 || cfg.BitrateMbps > 200) cfg.BitrateMbps = 20;
                    return cfg;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to load config, using defaults", ex);
        }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(ConfigPath)!;
            Directory.CreateDirectory(directory);
            // Write next to the target, then swap: a crash or a full disk can no
            // longer leave a truncated config.json behind (which would silently
            // reset every setting on the next start).
            var temp = ConfigPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
            if (File.Exists(ConfigPath)) File.Replace(temp, ConfigPath, null);
            else File.Move(temp, ConfigPath);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to save config", ex);
        }
    }
}

