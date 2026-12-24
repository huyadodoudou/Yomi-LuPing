using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Yomi.Setup
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var silent = false;
            string directory = null;
            var desktop = true;
            var run = true;
            foreach (var raw in args)
            {
                if (raw == null) continue;
                var argument = raw.Trim();
                if (argument.Equals("/S", StringComparison.OrdinalIgnoreCase)) silent = true;
                else if (argument.StartsWith("/D=", StringComparison.OrdinalIgnoreCase))
                    directory = argument.Substring(3).Trim('"');
                else if (argument.StartsWith("/DESKTOP=", StringComparison.OrdinalIgnoreCase))
                    desktop = argument.Substring(9) != "0";
                else if (argument.StartsWith("/RUN=", StringComparison.OrdinalIgnoreCase))
                    run = argument.Substring(5) != "0";
            }

            if (silent)
            {
                // Unattended install (used by tests and by anyone scripting it).
                try
                {
                    Installer.Install(directory ?? InstallInfo.DefaultDirectory, desktop, false, null);
                    return 0;
                }
                catch (Exception ex)
                {
                    WriteLog(ex);
                    return 1;
                }
            }

            Application.Run(new SetupForm(false, directory, desktop, run));
            return 0;
        }

        private static void WriteLog(Exception ex)
        {
            try
            {
                var path = Path.Combine(Path.GetTempPath(), "yomi-setup-error.log");
                File.WriteAllText(path, DateTime.Now + Environment.NewLine + ex);
            }
            catch { }
        }
    }
}
