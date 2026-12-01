using System;
using System.IO;

namespace QuadVitals.Core
{
    /// <summary>
    /// Decides whether the process at the far end of the sensor pipe is the elevated host.
    ///
    /// Why it exists: the pipe name carries the user's SID, so any process running as that user can
    /// create the same name first and feed the agent invented frames. Nothing privileged is gained,
    /// but the dashboard and the watchdog would act on numbers that no sensor produced. The real host
    /// runs with the administrative token, and a same-user impostor cannot, so the elevation flag is
    /// the part of the identity a squatter cannot copy.
    ///
    /// The three inputs are read from the kernel by the caller (named pipe server PID, then that
    /// process' image and token), never from the frame. The decision itself is kept free of Win32 so
    /// it can be asserted without a host running.
    /// </summary>
    public static class SensorHostTrust
    {
        /// <summary>Image file name of the elevated host; the directory is not part of the check.</summary>
        public const string HostImageName = "QuadVitals.SensorHost.exe";

        public static bool IsTrusted(string serverImagePath, int serverSessionId, int callerSessionId,
                                     bool serverElevated, out string reason)
        {
            reason = null;

            if (!serverElevated)
            {
                reason = "传感器主机不是提权进程";
                return false;
            }

            if (serverSessionId <= 0 || callerSessionId <= 0 || serverSessionId != callerSessionId)
            {
                reason = "传感器主机属于其它会话";
                return false;
            }

            string name = string.IsNullOrEmpty(serverImagePath) ? null : Path.GetFileName(serverImagePath);
            if (name == null || !string.Equals(name, HostImageName, StringComparison.OrdinalIgnoreCase))
            {
                reason = "连接的进程不是传感器主机";
                return false;
            }

            return true;
        }
    }
}
