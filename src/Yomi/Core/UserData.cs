using System.Text.RegularExpressions;

namespace Yomi.Core;

/// <summary>
/// Helpers for removing the app's own user data (settings, logs, recordings)
/// when the user explicitly asks for it during uninstall.
/// </summary>
public static class UserData
{
    // Files the recorder itself creates: Yomi_yyyyMMdd_HHmmss.mp4 and
    // Yomi_Replay_yyyyMMdd_HHmmss_fff.mp4. Anything else in the folder is left alone.
    private static readonly Regex RecordingPattern = new(
        @"^Yomi_(?:Replay_)?\d{8}_\d{6}(?:_\d{3})?\.mp4$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yomi");

    /// <summary>Deletes only Yomi-generated recordings in the given output folder; returns how many were removed.</summary>
    public static int DeleteRecordings(string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory)) return 0;
        var removed = 0;
        try
        {
            var full = Path.GetFullPath(outputDirectory);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) ||
                string.Equals(full.TrimEnd(Path.DirectorySeparatorChar),
                              root.TrimEnd(Path.DirectorySeparatorChar),
                              StringComparison.OrdinalIgnoreCase))
                return 0;
            if (!Directory.Exists(full)) return 0;
            foreach (var file in Directory.GetFiles(full, "Yomi_*.mp4", SearchOption.TopDirectoryOnly))
            {
                if (!RecordingPattern.IsMatch(Path.GetFileName(file))) continue;
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    removed++;
                }
                catch { }
            }
            try
            {
                if (Directory.Exists(full) && Directory.GetFileSystemEntries(full).Length == 0)
                    Directory.Delete(full, false);
            }
            catch { }
        }
        catch { }
        return removed;
    }

    public static bool DeleteSettingsAndLogs()
    {
        try
        {
            var directory = SettingsDirectory;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            return true;
        }
        catch { return false; }
    }
}
