using System;
using System.Diagnostics;
using System.IO;
using QuadVitals.Core;

namespace QuadVitals.Agent
{
    /// <summary>
    /// Starts and restarts the elevated sensor host from the unelevated side.
    ///
    /// The logon task is preferred: it hands out the administrative token without a prompt, which is
    /// the whole point of having the task. Only when no task exists does this fall back to the
    /// shell's "runas" verb, and then the caller sees exactly one UAC prompt.
    /// </summary>
    internal static class SensorHostLauncher
    {
        public const string TaskName = "QuadVitals Sensor";
        public const string ExeName = "QuadVitals.SensorHost.exe";

        /// <summary>Asks the running host to exit; true when a host was listening.</summary>
        public static bool RequestQuit()
        {
            return SensorHostControl.RequestQuit();
        }

        /// <summary>Runs the task when it exists, otherwise starts the exe elevated.</summary>
        public static bool Start()
        {
            if (RunTask()) return true;
            return StartElevated();
        }

        public static bool Restart()
        {
            RequestQuit();
            // The host shuts down its pipe and LHM session on the quit event; give it a moment so
            // the new process does not race the old one for the driver.
            System.Threading.Thread.Sleep(1200);
            return Start();
        }

        private static bool RunTask()
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo("schtasks.exe",
                    "/Run /TN \"" + TaskName + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process process = Process.Start(info))
                {
                    if (process == null) return false;
                    process.StandardOutput.ReadToEnd();
                    process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(8000))
                    {
                        try { process.Kill(); } catch (Exception) { }
                        return false;
                    }
                    return process.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool StartElevated()
        {
            try
            {
                string exe = Path.Combine(Path.GetDirectoryName(
                    Process.GetCurrentProcess().MainModule.FileName) ?? ".", ExeName);
                if (!File.Exists(exe)) return false;

                ProcessStartInfo info = new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Path.GetDirectoryName(exe)
                };
                using (Process process = Process.Start(info))
                {
                    return process != null;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
