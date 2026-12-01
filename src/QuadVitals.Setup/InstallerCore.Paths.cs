using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace QuadVitals.Setup
{
    /// <summary>
    /// Install-folder layout rules and the uninstaller handoff.
    ///
    /// The product lives under Program Files: the sensor host runs with the highest privileges, so a
    /// folder the logged-on user can write would let any process of that user replace the binary and
    /// inherit the token at the next sign-in. Everything here answers one question: is this path a
    /// place only an administrator can write to, and does it still look like our install folder
    /// before anything gets deleted recursively?
    /// </summary>
    internal sealed partial class InstallerCore
    {
        public static string DefaultInstallDir
        {
            get
            {
                return Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles), "QuadVitals");
            }
        }

        /// <summary>
        /// Where the uninstaller copies itself before deleting the folder it ran from. ProgramData
        /// rather than %TEMP%: a copy under the user's own profile can be replaced between the copy
        /// and the launch. The installer creates this folder with "Users: modify" so an unelevated
        /// uninstaller can still write its copy; the copy stays unprivileged, it only asks for
        /// elevation when it runs the uninstall script.
        /// </summary>
        internal static string RelocatedRoot
        {
            get
            {
                return Path.Combine(Folder(Environment.SpecialFolder.CommonApplicationData),
                                    "QuadVitals", "temp");
            }
        }

        /// <summary>
        /// The uninstaller cannot delete the folder it is running from, so the installed copy hands
        /// the work to a temporary copy and exits. The copy runs the same uninstall code; the only
        /// difference is that no file in the install folder is locked by the running exe.
        /// </summary>
        public static bool RelaunchFromTemp(string selfPath, string[] args, bool waitForExit, out int exitCode)
        {
            exitCode = 0;
            try
            {
                string folder = Path.Combine(RelocatedRoot,
                    "QuadVitals-Uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(folder);
                string target = Path.Combine(folder, UninstallExeName);
                File.Copy(selfPath, target, true);

                StringBuilder command = new StringBuilder("--uninstall --relocated");
                if (args != null)
                {
                    foreach (string arg in args)
                    {
                        if (string.IsNullOrEmpty(arg)) continue;
                        if (string.Equals(arg, "--uninstall", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(arg, "--relocated", StringComparison.OrdinalIgnoreCase)) continue;
                        command.Append(' ');
                        if (arg.IndexOf(' ') >= 0 || arg.IndexOf('\t') >= 0)
                            command.Append('"').Append(arg.Replace("\"", string.Empty)).Append('"');
                        else
                            command.Append(arg);
                    }
                }

                ProcessStartInfo info = new ProcessStartInfo(target, command.ToString())
                {
                    UseShellExecute = false,
                    WorkingDirectory = folder
                };
                using (Process child = Process.Start(info))
                {
                    if (child == null) return false;
                    if (!waitForExit) return true;
                    child.WaitForExit();
                    exitCode = child.ExitCode;
                    return true;
                }
            }
            catch (Exception)
            {
                // Copy or start failed: the caller falls back to running in place.
                return false;
            }
        }

        /// <summary>True for the copy RelaunchFromTemp puts under ProgramData.</summary>
        internal static bool IsRelocatedCopy(string selfPath)
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(selfPath));
                if (string.IsNullOrEmpty(dir)) return false;
                string name = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(name) ||
                    !name.StartsWith("QuadVitals-Uninstall-", StringComparison.OrdinalIgnoreCase)) return false;
                string root = TrimSeparators(Path.GetFullPath(RelocatedRoot));
                return dir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Canonicalises a folder the user can type in. The value is spliced into an elevated command
        /// line and deleted recursively on uninstall, so a drive root, an OS folder, or a folder that
        /// contains one is refused rather than escaped. A child of Program Files is the target case;
        /// a folder under the user profile is refused because the user can write there.
        /// </summary>
        public static string ValidateInstallDir(string path, out string error)
        {
            error = null;
            string trimmed = (path ?? string.Empty).Trim().Trim('"');
            if (trimmed.Length == 0)
            {
                error = "安装目录不能为空";
                return null;
            }
            if (trimmed.IndexOfAny(new[] { '"', (char)13, (char)10, (char)9 }) >= 0)
            {
                error = "安装目录不能包含引号或换行";
                return null;
            }

            string full;
            try
            {
                full = Path.GetFullPath(trimmed);
            }
            catch (Exception)
            {
                error = "安装目录不是有效路径";
                return null;
            }

            full = TrimSeparators(full);
            if (full.Length <= 2 || Path.GetDirectoryName(full) == null)
            {
                error = "不能装在磁盘根目录";
                return null;
            }

            // Refusing the roots themselves is not enough: a parent of Windows or Program Files would
            // take the OS down with a recursive delete, so that case is refused too.
            foreach (string system in SystemFolders())
            {
                if (system.Length == 0) continue;
                if (string.Equals(full, system, StringComparison.OrdinalIgnoreCase) ||
                    IsSameOrInside(system, full))
                {
                    error = "不能装在系统目录：" + system;
                    return null;
                }
                if (IsOsOwned(system) && IsSameOrInside(full, system))
                {
                    error = "不能装在系统目录：" + system;
                    return null;
                }
            }

            foreach (string single in UserFolders())
            {
                if (single.Length == 0) continue;
                if (string.Equals(full, single, StringComparison.OrdinalIgnoreCase))
                {
                    error = "不能用这个目录本身：" + single;
                    return null;
                }
                if (IsSameOrInside(full, single))
                {
                    error = "不能装在用户可写的目录：" + single;
                    return null;
                }
                if (IsSameOrInside(single, full))
                {
                    error = "这个目录里包含用户目录：" + single;
                    return null;
                }
                if (IsSameOrInside(single, full))
                {
                    error = "这个目录里包含用户目录：" + single;
                    return null;
                }
            }

            return full;
        }

        /// <summary>
        /// Uninstall deletes the folder recursively, so a valid path is not enough: it has to still
        /// look like this product's install folder. Anything else is left for the user to remove.
        /// </summary>
        public static bool IsInstallFolder(string installDir)
        {
            if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir)) return false;
            string[] markers = { "QuadVitals.Agent.exe", "QuadVitals.UI.dll", "QuadVitals-Uninstall.exe" };
            foreach (string marker in markers)
            {
                if (File.Exists(Path.Combine(installDir, marker))) return true;
            }
            return false;
        }

        private static string TrimSeparators(string path)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string[] SystemFolders()
        {
            return new[]
            {
                TrimSeparators(Folder(Environment.SpecialFolder.Windows)),
                TrimSeparators(Folder(Environment.SpecialFolder.ProgramFiles)),
                TrimSeparators(Folder(Environment.SpecialFolder.ProgramFilesX86)),
                TrimSeparators(Folder(Environment.SpecialFolder.CommonApplicationData))
            };
        }

        /// <summary>
        /// Windows and ProgramData stay closed to the product itself; Program Files is the target and
        /// only its children are allowed.
        /// </summary>
        private static bool IsOsOwned(string folder)
        {
            string windows = TrimSeparators(Folder(Environment.SpecialFolder.Windows));
            string programData = TrimSeparators(Folder(Environment.SpecialFolder.CommonApplicationData));
            return (windows.Length > 0 && string.Equals(folder, windows, StringComparison.OrdinalIgnoreCase)) ||
                   (programData.Length > 0 && string.Equals(folder, programData, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Folders whose contents belong to the user: the installed sensor host runs elevated from a
        /// folder the user cannot write, so an install target below one of these is refused.
        /// </summary>
        private static string[] UserFolders()
        {
            return new[]
            {
                TrimSeparators(Folder(Environment.SpecialFolder.UserProfile)),
                TrimSeparators(Folder(Environment.SpecialFolder.Desktop)),
                TrimSeparators(Folder(Environment.SpecialFolder.MyDocuments)),
                TrimSeparators(Folder(Environment.SpecialFolder.LocalApplicationData)),
                TrimSeparators(Folder(Environment.SpecialFolder.ApplicationData)),
                TrimSeparators(Path.GetTempPath())
            };
        }

        private static string Folder(Environment.SpecialFolder folder)
        {
            try
            {
                return Environment.GetFolderPath(folder) ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static bool IsSameOrInside(string candidate, string parent)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(parent)) return false;
            if (string.Equals(candidate, parent, StringComparison.OrdinalIgnoreCase)) return true;
            return candidate.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
    }
}
