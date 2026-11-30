using System;
using System.IO;

namespace QuadVitals.Setup
{
    internal sealed partial class InstallerCore
    {
        private const string CleanupRunOnceName = "QuadVitalsCleanup";

        /// <summary>
        /// Silent uninstall leaves the install folder itself behind: the installed uninstaller waits
        /// for its %TEMP% copy, so it still holds its own exe while the copy cleans up. The copy cannot
        /// schedule the non-empty folder for reboot, so the folder survives until someone removes it.
        /// A RunOnce entry removes it at the next sign-in, but only when no agent exe is present: a
        /// reinstall before that sign-in keeps its files.
        /// </summary>
        private void ScheduleEmptyInstallDirCleanup(string installDir)
        {
            try
            {
                if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir)) return;
                string trimmed = installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string agent = Path.Combine(trimmed, "QuadVitals.Agent.exe");
                string command = "cmd.exe /c if not exist \"" + agent + "\" rmdir /s /q \"" + trimmed + "\"";
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                           @"Software\Microsoft\Windows\CurrentVersion\RunOnce"))
                {
                    if (key == null) return;
                    key.SetValue(CleanupRunOnceName, command, Microsoft.Win32.RegistryValueKind.String);
                }
                Log("已安排下次登录清理空安装目录：" + trimmed);
            }
            catch (Exception ex)
            {
                // A leftover empty folder is cosmetic; never fail an uninstall over it.
                Log("安排空目录清理失败：" + ex.GetType().Name);
            }
        }
    }
}
