using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace Yomi.Setup
{
    /// <summary>
    /// Layout and registry information shared by the installer and the
    /// uninstaller. Both executables are tiny, dependency-free .NET Framework
    /// programs: every Windows 10 2004+/11 machine already has 4.8, so the
    /// setup does not have to carry a runtime of its own.
    /// </summary>
    internal static class InstallInfo
    {
        public const string AppName = "Yomi 录屏";
        public const string ExeName = "Yomi.exe";
        public const string UninstallerName = "uninst.exe";
        public const string ShortcutName = "Yomi 录屏.lnk";
        public const string HelpFileName = "使用说明.txt";
        public const string LicenseFileName = "LICENSE";

        /// <summary>Relative paths written by the installer; the uninstaller removes exactly these files.</summary>
        public const string ManifestName = ".yomi-manifest.txt";
        public const string ProjectUrl = "https://github.com/huyadodoudou/Yomi-LuPing";

        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Yomi";
        public const string AppKey = @"Software\Yomi";

        public static string Version
        {
            get
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version;
                return version == null
                    ? "0.0.0"
                    : string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}",
                        version.Major, version.Minor, Math.Max(0, version.Build));
            }
        }

        public static string DefaultDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "Yomi");
            }
        }

        public static string ShortcutDirectory
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
        }

        public static string DesktopShortcut
        {
            get { return Path.Combine(ShortcutDirectory, ShortcutName); }
        }

        public static string StartMenuShortcut
        {
            get
            {
                var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                return Path.Combine(programs, ShortcutName);
            }
        }

        /// <summary>Directory the app is installed to, according to the registry (or null).</summary>
        public static string InstalledDirectory
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    {
                        if (key == null) return null;
                        var dir = key.GetValue("InstallLocation") as string;
                        return string.IsNullOrEmpty(dir) || !Directory.Exists(dir) ? null : dir;
                    }
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>Creates a .lnk through the shell's COM object; no installer runtime needed.</summary>
        public static void CreateShortcut(string linkPath, string target, string workDir)
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) throw new InvalidOperationException("WScript.Shell 不可用,无法创建快捷方式。");
            var shell = Activator.CreateInstance(shellType);

            var directory = Path.GetDirectoryName(linkPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                new object[] { linkPath });
            var linkType = link.GetType();
            linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
            linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { workDir });
            linkType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link,
                new object[] { target + ",0" });
            linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { AppName });
            linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }

        public static void WriteUninstallEntry(string installDirectory, long sizeBytes)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                if (key == null) return;
                var exe = Path.Combine(installDirectory, ExeName);
                var uninstaller = Path.Combine(installDirectory, UninstallerName);
                key.SetValue("DisplayName", AppName + " " + Version);
                key.SetValue("DisplayVersion", Version);
                key.SetValue("Publisher", "Yomi");
                key.SetValue("DisplayIcon", exe + ",0");
                key.SetValue("InstallLocation", installDirectory);
                key.SetValue("UninstallString", "\"" + uninstaller + "\"");
                key.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /S");
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
                key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, sizeBytes / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("URLInfoAbout", ProjectUrl);
            }
            using (var key = Registry.CurrentUser.CreateSubKey(AppKey))
            {
                if (key == null) return;
                key.SetValue("InstallDir", installDirectory);
                key.SetValue("Version", Version);
            }
        }

        public static void RemoveRegistryEntries()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(AppKey, false); } catch { }
        }
    }
}
