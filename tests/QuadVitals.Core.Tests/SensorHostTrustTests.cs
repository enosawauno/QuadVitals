using System;
using QuadVitals.Core;

namespace QuadVitals.Core.Tests
{
    internal static partial class Program
    {
        /// <summary>
        /// The pipe name is derived from the user's SID, so any process running as that user can
        /// create it first and feed the agent invented frames. Elevation is the one part of the host's
        /// identity a squatter cannot copy, which is why it is checked before anything else and why an
        /// unreadable identity has to fail closed.
        /// </summary>
        private static void SensorHostTrustBehaviour()
        {
            string reason;

            True(SensorHostTrust.IsTrusted(@"C:\Program Files\QuadVitals\QuadVitals.SensorHost.exe", 3, 3, true, out reason) && reason == null,
                "同一会话里的已安装主机被信任");

            True(!SensorHostTrust.IsTrusted(@"C:\Program Files\QuadVitals\QuadVitals.SensorHost.exe", 3, 3, false, out reason) &&
                 reason != null && reason.Contains("提权"),
                "未提权的管道服务端被拒绝");

            True(!SensorHostTrust.IsTrusted(@"C:\Program Files\QuadVitals\QuadVitals.SensorHost.exe", 2, 3, true, out reason) &&
                 reason != null && reason.Contains("会话"),
                "其它会话的主机被拒绝");

            True(!SensorHostTrust.IsTrusted(@"D:\tools\fake.exe", 3, 3, true, out reason) &&
                 reason != null && reason.Contains("不是传感器主机"),
                "提权但镜像名不符的进程被拒绝");

            True(!SensorHostTrust.IsTrusted(null, 3, 3, true, out reason) && reason != null,
                "读不到镜像路径时被拒绝");

            True(!SensorHostTrust.IsTrusted(@"C:\x\QuadVitals.SensorHost.exe", 0, 3, true, out reason),
                "服务端会话未知时被拒绝");

            True(SensorHostTrust.IsTrusted(@"D:\dev\build\out\sensorhost\QuadVitals.SensorHost.exe", 7, 7, true, out reason),
                "开发构建的主机按镜像名放行");

            True(!string.Equals(SensorHostTrust.HostImageName, "QuadVitals.Agent.exe", StringComparison.OrdinalIgnoreCase),
                "期望的镜像名是主机而不是 Agent");
        }
    }
}
