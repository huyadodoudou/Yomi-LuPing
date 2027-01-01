using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Yomi.Uninstall
{
    /// <summary>
    /// Removes an installation: shortcuts, registry entries and the files the
    /// installer put there. Small on purpose - it does not carry the payload, so
    /// it can sit in the install directory without doubling its size.
    ///
    /// The executable cannot delete the directory it is running from, so it
    /// copies itself to %TEMP% and lets that copy do the cleanup while this
    /// process exits.
    /// </summary>
    internal static class Program
    {
        private const int MoveFileDelayUntilReboot = 0x4;

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existing, string target, int flags);

        [STAThread]
        private static int Main(string[] args)
        {
            var silent = Array.Exists(args, a => string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase));
            if (args.Length >= 2 && string.Equals(args[0], "--purge", StringComparison.OrdinalIgnoreCase))
                return Purge(args[1], args.Length > 2 ? args[2] : null,
                    args.Length > 3 ? args[3] == "1" : silent,
                    args.Length > 4 && args[4] == "1",
                    args.Length > 5 && args[5] == "1");

            var directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(directory))
            {
                if (!silent) MessageBox.Show("找不到安装目录。", "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }

            var deleteUserData = Array.Exists(args, a => string.Equals(a, "/DELUSER=1", StringComparison.OrdinalIgnoreCase));
            var deleteRecordings = Array.Exists(args, a => string.Equals(a, "/DELREC=1", StringComparison.OrdinalIgnoreCase));
            if (!silent)
            {
                using (var dialog = new UninstallDialog(directory))
                {
                    if (dialog.ShowDialog() != DialogResult.OK) return 1;
                    deleteUserData = dialog.DeleteUserData;
                    deleteRecordings = dialog.DeleteRecordings;
                }
            }

            KillRunningApp(directory);
            if (deleteUserData || deleteRecordings)
                CleanUserData(deleteUserData, deleteRecordings);
            Yomi.Setup.InstallInfo.RemoveRegistryEntries();
            TryDelete(Yomi.Setup.InstallInfo.DesktopShortcut);
            TryDelete(Yomi.Setup.InstallInfo.StartMenuShortcut);

            // Hand the directory cleanup to a copy outside the directory.
            try
            {
                var temp = Path.Combine(Path.GetTempPath(), "yomi-uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(Assembly.GetExecutingAssembly().Location, temp, true);
                var info = new ProcessStartInfo(temp)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    Arguments = "--purge \"" + directory + "\" " + Process.GetCurrentProcess().Id +
                                " " + (silent ? "1" : "0") +
                                " " + (deleteUserData ? "1" : "0") +
                                " " + (deleteRecordings ? "1" : "0"),
                };
                Process.Start(info);
                return 0;
            }
            catch (Exception ex)
            {
                if (!silent)
                    MessageBox.Show("卸载未完成: " + ex.Message + "\n\n请手动删除目录: " + directory,
                        "卸载 Yomi 录屏", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        /// <summary>Runs from %TEMP%: waits for the original uninstaller to exit, then deletes Yomi's files.</summary>
        private static int Purge(string directory, string parentProcessId, bool silent,
            bool deletedUserData, bool deletedRecordings)
        {
            try { directory = Path.GetFullPath(directory); }
            catch { return 1; }

            // Refuse to touch a drive root: a bad install path must never turn
            // "uninstall" into "format the drive".
            if (IsDriveRoot(directory)) return 1;

            // Also refuse anything that is clearly not our install directory
            // (guards against someone calling `uninst.exe --purge <any folder>`).
            if (!IsYomiInstall(directory)) return 1;

            int pid;
            if (parentProcessId != null && int.TryParse(parentProcessId, out pid))
            {
                try { Process.GetProcessById(pid).WaitForExit(15000); }
                catch { }
            }
            Thread.Sleep(500);

            var manifestPath = Path.Combine(directory, Yomi.Setup.InstallInfo.ManifestName);
            string[] files = null;
            try { if (File.Exists(manifestPath)) files = File.ReadAllLines(manifestPath); }
            catch { }
            if (files == null) files = LoadEmbeddedFileList();
            var legacy = files == null;

            var success = false;
            var userFilesKept = false;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (!Directory.Exists(directory)) { success = true; break; }
                if (legacy)
                {
                    // Installation from before manifests existed: it lived in a
                    // dedicated folder (verified by IsYomiInstall), so removing
                    // the directory tree is safe.
                    try { Directory.Delete(directory, true); } catch { }
                    if (!Directory.Exists(directory)) { success = true; break; }
                }
                else
                {
                    var allGone = PurgeFiles(directory, files, manifestPath);
                    if (allGone)
                    {
                        success = true;
                        // Anything still in the folder was put there by the user.
                        userFilesKept = Directory.Exists(directory);
                        break;
                    }
                }
                Thread.Sleep(500);
            }

            RemoveSelf();

            if (!silent)
            {
                string dataNote;
                if (deletedUserData && deletedRecordings)
                    dataNote = "用户设置、日志和录像文件已按选择删除。";
                else if (deletedUserData)
                    dataNote = "用户设置和日志已删除;录像文件已保留。";
                else if (deletedRecordings)
                    dataNote = "录像文件已删除;用户设置和日志已保留。";
                else
                    dataNote = "录像文件、设置和日志已保留。";

                if (!success)
                    MessageBox.Show(
                        "卸载未完全完成,请手动删除这个文件夹:\n\n" + directory,
                        "卸载 Yomi 录屏", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else if (userFilesKept)
                    MessageBox.Show(
                        "Yomi 的文件已卸载。\n\n这个文件夹里还有你自己的文件,已原样保留:\n" + directory + "\n\n" + dataNote,
                        "卸载 Yomi 录屏", MessageBoxButtons.OK, MessageBoxIcon.Information);
                else
                    MessageBox.Show(
                        "Yomi 录屏 已卸载。\n\n" + dataNote,
                        "卸载 Yomi 录屏", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return success ? 0 : 1;
        }

        private static readonly Regex RecordingPattern = new Regex(
            @"^Yomi_(?:Replay_)?\d{8}_\d{6}(?:_\d{3})?\.mp4$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Opt-in cleanup of the app's own user data (never anything else in those folders).</summary>
        private static void CleanUserData(bool deleteSettings, bool deleteRecordings)
        {
            var settingsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yomi");
            if (deleteRecordings)
            {
                var outputDir = ReadOutputDirectory(settingsDir);
                if (string.IsNullOrEmpty(outputDir))
                    outputDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Yomi");
                DeleteRecordings(outputDir);
            }
            if (deleteSettings)
            {
                try { if (Directory.Exists(settingsDir)) Directory.Delete(settingsDir, true); }
                catch { }
            }
        }

        private static string ReadOutputDirectory(string settingsDir)
        {
            try
            {
                var config = Path.Combine(settingsDir, "config.json");
                if (!File.Exists(config)) return null;
                var text = File.ReadAllText(config);
                var match = Regex.Match(text, "\"outputDirectory\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                return match.Success ? UnescapeJsonString(match.Groups[1].Value) : null;
            }
            catch { return null; }
        }

        private static string UnescapeJsonString(string value)
        {
            var sb = new System.Text.StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (c != '\\' || i + 1 >= value.Length) { sb.Append(c); continue; }
                i++;
                switch (value[i])
                {
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 < value.Length &&
                            ushort.TryParse(value.Substring(i + 1, 4),
                                System.Globalization.NumberStyles.HexNumber,
                                System.Globalization.CultureInfo.InvariantCulture, out var code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                        break;
                    default: sb.Append(value[i]); break;
                }
            }
            return sb.ToString();
        }

        private static void DeleteRecordings(string outputDirectory)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(outputDirectory)) return;
                var full = Path.GetFullPath(outputDirectory);
                if (IsDriveRoot(full) || !Directory.Exists(full)) return;
                foreach (var file in Directory.GetFiles(full, "Yomi_*.mp4", SearchOption.TopDirectoryOnly))
                {
                    if (!RecordingPattern.IsMatch(Path.GetFileName(file))) continue;
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Delete(file);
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
        }

        private static bool IsDriveRoot(string directory)
        {
            var root = Path.GetPathRoot(directory);
            return string.IsNullOrEmpty(root) ||
                   string.Equals(directory.TrimEnd(Path.DirectorySeparatorChar),
                                 root.TrimEnd(Path.DirectorySeparatorChar),
                                 StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsYomiInstall(string directory)
        {
            try
            {
                if (!Directory.Exists(directory)) return false;
                return File.Exists(Path.Combine(directory, Yomi.Setup.InstallInfo.ExeName))
                    || File.Exists(Path.Combine(directory, Yomi.Setup.InstallInfo.UninstallerName))
                    || File.Exists(Path.Combine(directory, Yomi.Setup.InstallInfo.ManifestName));
            }
            catch { return false; }
        }

        private static string[] LoadEmbeddedFileList()
        {
            try
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("installed-files.txt"))
                {
                    if (stream == null) return null;
                    var lines = new List<string>();
                    using (var reader = new StreamReader(stream))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            line = line.Trim();
                            if (line.Length > 0) lines.Add(line);
                        }
                    }
                    return lines.Count > 0 ? lines.ToArray() : null;
                }
            }
            catch { return null; }
        }

        /// <summary>
        /// Deletes only the files Yomi installed (the manifest, or the embedded
        /// fallback list), then removes directories that became empty. Anything
        /// the user put into the folder is left untouched.
        /// </summary>
        private static bool PurgeFiles(string directory, string[] files, string manifestPath)
        {
            var prefix = directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var allDeleted = true;
            foreach (var raw in files)
            {
                var relative = (raw ?? "").Trim();
                if (relative.Length == 0) continue;
                if (string.Equals(relative, Yomi.Setup.InstallInfo.ManifestName, StringComparison.OrdinalIgnoreCase))
                    continue;
                string full;
                try { full = Path.GetFullPath(Path.Combine(directory, relative)); }
                catch { allDeleted = false; continue; }
                if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (File.Exists(full))
                    {
                        File.SetAttributes(full, FileAttributes.Normal);
                        File.Delete(full);
                    }
                    if (File.Exists(full)) allDeleted = false;
                }
                catch { allDeleted = false; }
            }

            var uninstaller = Path.Combine(directory, Yomi.Setup.InstallInfo.UninstallerName);
            try
            {
                if (File.Exists(uninstaller))
                {
                    File.SetAttributes(uninstaller, FileAttributes.Normal);
                    File.Delete(uninstaller);
                }
                if (File.Exists(uninstaller)) allDeleted = false;
            }
            catch { allDeleted = false; }

            // Keep the manifest for the next retry until every listed file is gone.
            if (!allDeleted) return false;
            TryDelete(manifestPath);

            // Prune empty subdirectories (deepest first), then the folder itself
            // if nothing else lives there.
            try
            {
                var dirs = Directory.GetDirectories(directory, "*", SearchOption.AllDirectories);
                Array.Sort(dirs, (a, b) => b.Length.CompareTo(a.Length));
                foreach (var dir in dirs)
                {
                    try
                    {
                        if (Directory.GetFileSystemEntries(dir).Length == 0)
                            Directory.Delete(dir, false);
                    }
                    catch { }
                }
            }
            catch { }
            try
            {
                if (Directory.Exists(directory) && Directory.GetFileSystemEntries(directory).Length == 0)
                    Directory.Delete(directory, false);
            }
            catch { }
            return true;
        }

        /// <summary>The temp copy cannot delete itself while running; let cmd do it a moment later.</summary>
        private static void RemoveSelf()
        {
            var self = Assembly.GetExecutingAssembly().Location;
            try
            {
                var info = new ProcessStartInfo("cmd.exe",
                    "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"" + self + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                Process.Start(info);
                return;
            }
            catch { }
            try { MoveFileEx(self, null, MoveFileDelayUntilReboot); } catch { }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void KillRunningApp(string directory)
        {
            foreach (var process in Process.GetProcessesByName("Yomi"))
            {
                try
                {
                    var path = process.MainModule == null ? null : process.MainModule.FileName;
                    if (!IsPathInside(path, directory)) continue;
                    process.Kill();
                    process.WaitForExit(3000);
                }
                catch { }
            }
            Thread.Sleep(400);
        }

        private static bool IsPathInside(string path, string directory)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                var full = Path.GetFullPath(path);
                var prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }
}
