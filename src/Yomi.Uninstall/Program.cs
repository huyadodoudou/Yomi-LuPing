using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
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
                    "将删除: " + directory + "\n" +
                    "以及桌面快捷方式、「开始」菜单快捷方式和「应用和功能」里的条目。\n\n" +
                    "录像文件、设置和日志不会被删除。",
                    "卸载 Yomi 录屏", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return 1;
            }

            KillRunningApp(directory);
            Yomi.Setup.InstallInfo.RemoveRegistryEntries();
            TryDelete(Yomi.Setup.InstallInfo.DesktopShortcut);
            TryDelete(Yomi.Setup.InstallInfo.StartMenuShortcut);

            // Hand the directory removal to a copy outside the directory.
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

        /// <summary>Runs from %TEMP%: waits for the original uninstaller to exit, then deletes the install files.</summary>
        private static int Purge(string directory, string parentProcessId, bool silent)
        {
            try { directory = Path.GetFullPath(directory); }
            catch { return 1; }

            // Refuse to touch a drive root: a bad install path must never turn
            // "uninstall" into "format the drive".
            var root = Path.GetPathRoot(directory);
            if (string.IsNullOrEmpty(root) ||
                string.Equals(directory.TrimEnd(Path.DirectorySeparatorChar),
                              root.TrimEnd(Path.DirectorySeparatorChar),
                              StringComparison.OrdinalIgnoreCase))
                return 1;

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

            var success = false;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (!Directory.Exists(directory)) { success = true; break; }
                PurgeFiles(directory);
                if (!Directory.Exists(directory)) { success = true; break; }
                Thread.Sleep(500);
            }

            RemoveSelf();

            if (!silent)
            {
                if (success)
                    MessageBox.Show(
                        "Yomi 录屏 已卸载。\n\n录像文件、设置和日志已保留。",
                        "卸载 Yomi 录屏", MessageBoxButtons.OK, MessageBoxIcon.Information);
                else
                    MessageBox.Show(
                        "卸载未完全完成,请手动删除这个文件夹:\n\n" + directory,
                        "卸载 Yomi 录屏", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return success ? 0 : 1;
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

        /// <summary>
        /// Deletes only the files listed in the installer's manifest, then removes
        /// directories that became empty. Anything the user put into the folder
        /// themselves is left untouched.
        /// </summary>
        private static void PurgeFiles(string directory)
        {
            var manifest = Path.Combine(directory, Yomi.Setup.InstallInfo.ManifestName);
            if (File.Exists(manifest))
            {
                string[] lines;
                try { lines = File.ReadAllLines(manifest); }
                catch { lines = new string[0]; }
                var prefix = directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var allDeleted = true;
                foreach (var raw in lines)
                {
                    var relative = (raw ?? "").Trim();
                    if (relative.Length == 0) continue;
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
                if (!allDeleted) return;
                TryDelete(manifest);
            }
            else
            {
                // Installation from before manifests existed: it is a dedicated
                // install directory (verified by IsYomiInstall), so removing the
                // directory tree is safe.
                try { Directory.Delete(directory, true); return; }
                catch { }
            }

            // Remove now-empty subdirectories (deepest first), then the folder itself.
            try
            {
                var dirs = Directory.GetDirectories(directory, "*", SearchOption.AllDirectories);
                Array.Sort(dirs, (a, b) => b.Length.CompareTo(a.Length));
                foreach (var dir in dirs)
                {
                    try { Directory.Delete(dir, false); } catch { }
                }
                Directory.Delete(directory, false);
            }
            catch { }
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
