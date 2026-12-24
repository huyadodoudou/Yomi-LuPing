using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace Yomi.Uninstall
{
    /// <summary>
    /// Removes an installation: shortcuts, registry entries and the program
    /// directory. Small on purpose - it does not carry the payload, so it can
    /// sit in the install directory without doubling its size.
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
                return Purge(args[1], args.Length > 2 ? args[2] : null);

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
                    "以及桌面快捷方式和「应用和功能」里的条目。\n\n" +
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
                    Arguments = "--purge \"" + directory + "\" " + Process.GetCurrentProcess().Id,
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

        /// <summary>Runs from %TEMP%: waits for the original uninstaller to exit, then deletes the directory.</summary>
        private static int Purge(string directory, string parentProcessId)
        {
            // Refuse to touch a drive root: a bad install path must never turn
            // "uninstall" into "format the drive".
            var root = Path.GetPathRoot(directory);
            if (string.IsNullOrEmpty(root) ||
                string.Equals(directory.TrimEnd(Path.DirectorySeparatorChar),
                              root.TrimEnd(Path.DirectorySeparatorChar),
                              StringComparison.OrdinalIgnoreCase))
                return 1;

            int pid;
            if (parentProcessId != null && int.TryParse(parentProcessId, out pid))
            {
                try { Process.GetProcessById(pid).WaitForExit(15000); }
                catch { }
            }
            Thread.Sleep(500);

            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    if (!Directory.Exists(directory)) break;
                    Directory.Delete(directory, true);
                    break;
                }
                catch
                {
                    Thread.Sleep(500);
                }
            }

            // Deleting this file is not possible while it runs; ask Windows to
            // do it at the next reboot instead of leaving a stray executable.
            try { MoveFileEx(Assembly.GetExecutingAssembly().Location, null, MoveFileDelayUntilReboot); } catch { }
            return Directory.Exists(directory) ? 1 : 0;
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
                    if (path != null && !path.StartsWith(directory, StringComparison.OrdinalIgnoreCase)) continue;
                    process.Kill();
                    process.WaitForExit(3000);
                }
                catch { }
            }
            Thread.Sleep(400);
        }
    }
}
