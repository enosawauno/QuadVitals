using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using QuadVitals.Core;

namespace QuadVitals.Agent
{
    /// <summary>
    /// Reads the identity of whatever is serving our sensor pipe and hands it to
    /// <see cref="SensorHostTrust"/>.
    ///
    /// Every fact comes from the kernel, not from the frame: the pipe server PID, that process'
    /// image path, its token elevation and both session ids. A same-user impostor can create the
    /// pipe name and can claim anything inside the bytes it sends, but it cannot obtain the
    /// administrative token, so the elevation read fails or comes back false.
    ///
    /// Anything unreadable is treated as untrusted: a check that cannot run must not pass.
    /// </summary>
    internal static class SensorHostInspector
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const uint TokenQuery = 0x0008;
        private const uint TokenElevationClass = 20;
        private const int ErrorInsufficientBuffer = 122;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags,
            StringBuilder name, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, uint infoClass, out uint info,
            int infoLength, out int returned);

        internal static bool TryCheck(PipeStream pipe, out string reason)
        {
            reason = "无法确认传感器主机身份";
            IntPtr process = IntPtr.Zero;
            IntPtr token = IntPtr.Zero;
            try
            {
                if (pipe == null || !pipe.IsConnected || pipe.SafePipeHandle.IsInvalid) return false;

                uint serverPid;
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out serverPid) || serverPid == 0)
                {
                    return false;
                }

                process = OpenProcess(ProcessQueryLimitedInformation, false, serverPid);
                if (process == IntPtr.Zero)
                {
                    reason = "无法读取传感器主机的进程信息";
                    return false;
                }

                string imagePath;
                if (!TryImagePath(process, out imagePath))
                {
                    reason = "无法读取传感器主机的镜像路径";
                    return false;
                }

                uint serverSession;
                uint callerSession;
                if (!ProcessIdToSessionId(serverPid, out serverSession) ||
                    !ProcessIdToSessionId((uint)Process.GetCurrentProcess().Id, out callerSession))
                {
                    reason = "无法确认传感器主机所在的会话";
                    return false;
                }

                bool elevated = false;
                if (OpenProcessToken(process, TokenQuery, out token))
                {
                    uint value;
                    int returned;
                    if (GetTokenInformation(token, TokenElevationClass, out value, 4, out returned)) elevated = value != 0;
                }

                return SensorHostTrust.IsTrusted(imagePath, (int)serverSession, (int)callerSession, elevated, out reason);
            }
            catch (Exception)
            {
                reason = "无法确认传感器主机身份";
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
                if (process != IntPtr.Zero) CloseHandle(process);
            }
        }

        private static bool TryImagePath(IntPtr process, out string path)
        {
            path = null;
            int size = 1024;
            StringBuilder buffer = new StringBuilder(size);
            if (!QueryFullProcessImageNameW(process, 0, buffer, ref size))
            {
                if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer) return false;
                buffer = new StringBuilder(4096);
                size = 4096;
                if (!QueryFullProcessImageNameW(process, 0, buffer, ref size)) return false;
            }
            path = buffer.ToString();
            return !string.IsNullOrEmpty(path);
        }
    }
}
