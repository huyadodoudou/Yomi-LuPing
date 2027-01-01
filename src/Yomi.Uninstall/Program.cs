using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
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
                    args.Length > 3 ? args[3] == "1" : silent);

            var directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(directory))
            {
                if (!silent) MessageBox.Show("找不到安装目录。", "Yomi", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }

            if (!silent)
            {
                var answer = MessageBox.Show(
                    "确定要卸载 Yomi 录屏吗?\n\n" +
                    "将删除: " + directory + " 里由 Yomi 安装的全部文件," +
                    "以及桌面快捷方式、「开始」菜单快捷方式和「应用和功能」里的条目。\n\n" +
                    "录像文件、设置和日志不会被删除。",
                    "卸载 Yomi 录屏", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return 1;
            }

            KillRunningApp(directory);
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
                    Arguments = "--purge \"" + directory + "\" " + Process.GetCurrentProcess().Id + " " + (silent ? "1" : "0"),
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
        private static int Purge(string directory, string parentProcessId, bool silent)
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
                if (!success)
                    MessageBox.Show(
                        "卸载未完全完成,请手动删除这个文件夹:\n\n" + directory,
                        "卸载 Yomi 录屏", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else if (userFilesKept)
                    MessageBox.Show(
                        "Yomi 的文件已卸载。\n\n这个文件夹里还有你自己的文件,已原样保留:\n" + directory + "\n\n" +
                        "录像文件、设置和日志已保留。",
                        "卸载 Yomi 录屏", MessageBoxButtons.OK, MessageBoxIcon.Information);
                else
                    MessageBox.Show(
                        "Yomi 录屏 已卸载。\n\n录像文件、设置和日志已保留。",
                        "卸载 Yomi 录屏", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return success ? 0 : 1;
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
