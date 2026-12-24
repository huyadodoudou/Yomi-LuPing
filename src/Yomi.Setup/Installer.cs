using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;

namespace Yomi.Setup
{
    /// <summary>
    /// The actual work: unpack the payload, install the uninstaller, register the
    /// app and create shortcuts. Kept free of UI so the interactive window and a
    /// silent (/S) install run exactly the same code.
    /// </summary>
    internal static class Installer
    {
        public sealed class Result
        {
            public string Directory;
            public int Files;
            public long Bytes;
        }

        public static Result Install(string directory, bool desktopShortcut, bool startApp,
            Action<string, int> progress)
        {
            void Report(string message, int percent)
            {
                if (progress != null) progress(message, percent);
            }

            directory = Path.GetFullPath(directory);
            // Never install onto a drive root: an uninstall would then try to
            // delete the whole drive.
            var driveRoot = Path.GetPathRoot(directory);
            if (!string.IsNullOrEmpty(driveRoot) &&
                string.Equals(directory.TrimEnd(Path.DirectorySeparatorChar),
                              driveRoot.TrimEnd(Path.DirectorySeparatorChar),
                              StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("不能直接安装到磁盘根目录,请选择或新建一个子文件夹。");

            Report("正在准备安装目录...", 2);
            System.IO.Directory.CreateDirectory(directory);
            CloseRunningApp(directory);

            var result = new Result { Directory = directory };
            using (var payload = OpenPayload())
            {
                if (payload == null) throw new InvalidOperationException("安装包损坏:找不到内置文件。");

                var entries = new List<ZipArchiveEntry>();
                foreach (var entry in payload.Entries)
                    if (!string.IsNullOrEmpty(entry.Name)) entries.Add(entry);

                var index = 0;
                foreach (var entry in entries)
                {
                    var target = Path.Combine(directory,
                        entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    var parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) System.IO.Directory.CreateDirectory(parent);
                    entry.ExtractToFile(target, true);
                    result.Bytes += entry.Length;
                    result.Files++;
                    index++;
                    if (index % 8 == 0 || index == entries.Count)
                        Report("正在解压文件... " + index + "/" + entries.Count,
                            5 + (int)(85.0 * index / entries.Count));
                }
            }

            var exe = Path.Combine(directory, InstallInfo.ExeName);
            if (!File.Exists(exe)) throw new InvalidOperationException("安装包里缺少 " + InstallInfo.ExeName + "。");

            Report("正在注册卸载信息...", 92);
            ExtractUninstaller(Path.Combine(directory, InstallInfo.UninstallerName));
            InstallInfo.WriteUninstallEntry(directory, result.Bytes);

            Report("正在创建快捷方式...", 96);
            InstallInfo.CreateShortcut(InstallInfo.StartMenuShortcut, exe, directory);
            if (desktopShortcut) InstallInfo.CreateShortcut(InstallInfo.DesktopShortcut, exe, directory);
            else TryDelete(InstallInfo.DesktopShortcut);

            Report("安装完成。", 100);
            if (startApp) StartApp(exe, directory);
            return result;
        }

        private static ZipArchive OpenPayload()
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
            return stream == null ? null : new ZipArchive(stream, ZipArchiveMode.Read);
        }

        private static void ExtractUninstaller(string path)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("uninst.exe"))
            {
                if (stream == null) throw new InvalidOperationException("安装包损坏:找不到卸载程序。");
                using (var file = File.Create(path)) stream.CopyTo(file);
            }
        }

        private static void CloseRunningApp(string directory)
        {
            var stopped = false;
            foreach (var process in Process.GetProcessesByName("Yomi"))
            {
                try
                {
                    var path = process.MainModule == null ? null : process.MainModule.FileName;
                    if (path != null && !path.StartsWith(directory, StringComparison.OrdinalIgnoreCase)) continue;
                    process.Kill();
                    process.WaitForExit(3000);
                    stopped = true;
                }
                catch { }
            }
            // Capture/encoder DLLs stay locked for a moment after the process exits.
            if (stopped) Thread.Sleep(500);
        }

        private static void StartApp(string exe, string directory)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = directory,
                    UseShellExecute = true,
                });
            }
            catch { }
        }

        public static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
