using System;
using System.IO;

namespace QuadVitals.Setup
{
    internal sealed partial class InstallerCore
    {
        private const string CleanupRunOnceName = "QuadVitalsCleanup";
        private const string TempCleanupRunOnceName = "QuadVitalsTempCleanup";

        /// <summary>
        /// Silent uninstall leaves the install folder itself behind: the installed uninstaller waits
        /// for its %TEMP% copy, so it still holds its own exe while the copy cleans up. The copy cannot
        /// schedule the non-empty folder for reboot, so the folder survives until someone removes it.
        /// A RunOnce entry removes it at the next sign-in, but only when no agent exe is present: a
        /// reinstall before that sign-in keeps its files.
        /// </summary>
        /// <summary>
        /// The RunOnce command that removes the folder at the next sign-in, or null when there is no
        /// folder to name. The guard is the point: a reinstall before that sign-in puts the agent back
        /// in the folder, and the command then refuses to delete a live install.
        /// </summary>
        internal static string BuildEmptyInstallDirCleanupCommand(string installDir)
        {
            if (string.IsNullOrEmpty(installDir)) return null;
            string trimmed = installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0) return null;
            string agent = Path.Combine(trimmed, "QuadVitals.Agent.exe");
            return "cmd.exe /c if not exist \"" + agent + "\" rmdir /s /q \"" + trimmed + "\"";
        }

        /// <summary>
        /// Removes the uninstaller's own ProgramData copy tree at the next sign-in.
        ///
        /// The copy cannot delete the folder it runs from, and the script's reboot scheduling was
        /// measured to leave nothing in PendingFileRenameOperations, so the leftover survived every
        /// uninstall. This runs unelevated as the user: the temp folder is granted Modify at install
        /// time and the root shell is granted delete, so no elevation is needed. The same guard as the
        /// install-folder cleanup applies - a reinstall before that sign-in keeps its files.
        /// </summary>
        internal static string BuildRelocatedCleanupCommand(string installDir)
        {
            return BuildRelocatedCleanupCommand(installDir, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "QuadVitals"));
        }

        /// <summary>Same command against an arbitrary root, so the test can run it on throwaway folders.</summary>
        internal static string BuildRelocatedCleanupCommand(string installDir, string root)
        {
            if (string.IsNullOrEmpty(installDir) || string.IsNullOrEmpty(root)) return null;
            string trimmed = installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0) return null;
            string agent = Path.Combine(trimmed, "QuadVitals.Agent.exe");
            string temp = Path.Combine(root, "temp");
            return "cmd.exe /c if not exist \"" + agent + "\" ( rmdir /s /q \"" + temp +
                   "\" & rmdir \"" + root + "\" 2>nul )";
        }

        private void ScheduleRelocatedCleanup(string installDir)
        {
            try
            {
                string command = BuildRelocatedCleanupCommand(installDir);
                if (command == null) return;
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                           @"Software\Microsoft\Windows\CurrentVersion\RunOnce"))
                {
                    if (key == null) return;
                    key.SetValue(TempCleanupRunOnceName, command, Microsoft.Win32.RegistryValueKind.String);
                }
                Log("已安排下次登录清理卸载器副本目录");
            }
            catch (Exception ex)
            {
                // A leftover copy folder costs disk space, never correctness.
                Log("安排副本目录清理失败：" + ex.GetType().Name);
            }
        }

        private void ScheduleEmptyInstallDirCleanup(string installDir)
        {
            try
            {
                if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir)) return;
                string command = BuildEmptyInstallDirCleanupCommand(installDir);
                if (command == null) return;
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                           @"Software\Microsoft\Windows\CurrentVersion\RunOnce"))
                {
                    if (key == null) return;
                    key.SetValue(CleanupRunOnceName, command, Microsoft.Win32.RegistryValueKind.String);
                }
                Log("已安排下次登录清理空安装目录：" + installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
            catch (Exception ex)
            {
                // A leftover empty folder is cosmetic; never fail an uninstall over it.
                Log("安排空目录清理失败：" + ex.GetType().Name);
            }
        }
    }
}
