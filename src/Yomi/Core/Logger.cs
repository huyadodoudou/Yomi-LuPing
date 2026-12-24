using System.Text;

namespace Yomi.Core;

/// <summary>
/// Minimal thread-safe file logger. Writes to %LOCALAPPDATA%\Yomi\logs\app.log.
/// No console window is involved (the app is a WinExe), so this is the only diagnostic trail.
/// </summary>
public static class Logger
{
    private static readonly object Gate = new();
    private static string? _path;

    public static string LogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yomi", "logs");

    public static void Init()
    {
        lock (Gate)
        {
            Directory.CreateDirectory(LogDirectory);
            var path = Path.Combine(LogDirectory, "app.log");
            try
            {
                // Keep the log from growing without bound during long-term use.
                if (File.Exists(path) && new FileInfo(path).Length > 5 * 1024 * 1024)
                {
                    var old = Path.Combine(LogDirectory, "app.old.log");
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(path, old);
                }
            }
            catch
            {
                // Rotation is best effort.
            }
            _path = path;
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        lock (Gate)
        {
            try
            {
                if (_path is null) return;
                File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Logging must never take the app down.
            }
        }
    }
}

