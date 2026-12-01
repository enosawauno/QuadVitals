using System;
using System.IO;

namespace QuadVitals.Core.Tests
{
    internal static partial class Program
    {
        /// <summary>
        /// The dashboard recovers a dead agent on its own; the flag is what keeps a deliberate quit
        /// from looking like a crash. It has to live under the same overridable root as the settings
        /// file, otherwise a test run would leave the user's real profile flagged.
        /// </summary>
        private static void AgentExitFlagBehaviour()
        {
            string root = Path.Combine(Path.GetTempPath(), "qv-exit-flag-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string previous = Environment.GetEnvironmentVariable("QUADVITALS_APPDATA");
            try
            {
                Environment.SetEnvironmentVariable("QUADVITALS_APPDATA", root);
                AgentExitFlag.Clear();
                True(!AgentExitFlag.IsSet(), "默认没有手动退出标记");

                DateTime stamp = new DateTime(2026, 12, 1, 13, 30, 0, DateTimeKind.Utc);
                AgentExitFlag.Mark(stamp);
                True(AgentExitFlag.IsSet(), "标记写入后可读出");
                True(File.Exists(Path.Combine(root, "QuadVitals", "agent-exited")), "标记落在 QuadVitals 数据目录");

                DateTime read;
                True(AgentExitFlag.TryRead(out read) && Math.Abs((read - stamp).TotalSeconds) < 1, "标记保留退出时间");

                AgentExitFlag.Clear();
                True(!AgentExitFlag.IsSet(), "清除后恢复为未标记");

                AgentExitFlag.Clear();
                True(!AgentExitFlag.IsSet(), "重复清除不抛异常");
            }
            finally
            {
                Environment.SetEnvironmentVariable("QUADVITALS_APPDATA", previous);
                try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (Exception) { }
            }
        }
    }
}
