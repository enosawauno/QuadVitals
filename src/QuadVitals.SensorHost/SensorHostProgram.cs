using System;
using System.Collections.Generic;
using System.Threading;
using QuadVitals.Core;

namespace QuadVitals.Agent
{
    /// <summary>
    /// The elevated half of the product: it owns every sampler that needs an administrative token and
    /// answers one narrow question over a named pipe. No window, no tray, no dashboard - the fewer
    /// things this process does, the fewer things a bug here can reach.
    /// </summary>
    internal static class SensorHostProgram
    {
        private static int Main(string[] args)
        {
            if (Array.IndexOf(args, "--exit") >= 0)
            {
                return SensorHostControl.RequestQuit() ? 0 : 1;
            }

            List<string> warnings;
            Settings settings = Settings.Load(Settings.DefaultPath, out warnings);

            using (Mutex single = new Mutex(false, @"Local\QuadVitals.SensorHost.SingleInstance.v1"))
            {
                bool acquired;
                try { acquired = single.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) return 0;

                string temperatureError;
                TemperatureSource temperature = TemperatureSource.Create(out temperatureError);
                TemperatureLog log = new TemperatureLog();
                log.Report("传感器主机启动：提权=" + (IsElevated() ? "是" : "否") +
                           " LHM=" + (temperature.IsAvailable ? "可用" : (temperature.UnavailableReason ?? "不可用")));
                if (temperatureError != null) log.Report("温度源：" + temperatureError);

                using (EventWaitHandle quit = new EventWaitHandle(false, EventResetMode.AutoReset, SensorHostControl.QuitEventName))
                using (SensorHostLoop loop = new SensorHostLoop(temperature))
                using (SensorHostServer server = new SensorHostServer(() => loop.LatestFrame))
                {
                    UpdateServer updateServer = null;
                    try { updateServer = UpdateServer.Start(); }
                    catch (Exception ex) { log.Report("更新下载通道启动失败: " + ex.GetType().Name); }

                    using (updateServer)
                    {
                        server.Start();
                        loop.Start();

                        // Stay alive until somebody asks for a restart/quit, or the process is ended.
                        while (true)
                        {
                            if (quit.WaitOne(500)) break;
                        }
                    }
                }

                log.Report("传感器主机退出");
                try { single.ReleaseMutex(); } catch (Exception) { }
            }
            return 0;
        }

        internal static bool IsElevated()
        {
            try
            {
                System.Security.Principal.WindowsIdentity identity =
                    System.Security.Principal.WindowsIdentity.GetCurrent();
                return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(
                    System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch (Exception)
            {
                return false;
            }
        }

    }
}
