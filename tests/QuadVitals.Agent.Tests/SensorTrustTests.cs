using System;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;

namespace QuadVitals.Agent
{
    /// <summary>
    /// The sensor pipe name is derived from the user's SID, so any process running as that user can
    /// create it first. These assertions start exactly such a server in this process and require the
    /// inspector to refuse it, using the shared counter of the callers' runner.
    /// </summary>
    internal static class SensorTrustTests
    {
        internal static void Run(Action<bool, string> check)
        {
            string reason;

            check(!QuadVitals.Core.SensorHostTrust.IsTrusted(null, 4, 4, true, out reason) && reason != null,
                "an unreadable server identity is refused");

            string pipeName = "QuadVitals.Sensor.test." + Guid.NewGuid().ToString("N");
            using (NamedPipeServerStream server = new NamedPipeServerStream(
                pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None))
            {
                Thread waiter = new Thread(delegate()
                {
                    try { server.WaitForConnection(); }
                    catch (Exception) { }
                });
                waiter.IsBackground = true;
                waiter.Start();

                using (NamedPipeClientStream client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
                {
                    client.Connect(2000);
                    bool trusted = SensorHostInspector.TryCheck(client, out reason);

                    check(!trusted, "a same-user pipe server is not accepted as the sensor host");
                    check(reason != null && reason.Length > 0, "the refusal carries a reason the dashboard can show");

                    bool elevatedSuite = new WindowsPrincipal(WindowsIdentity.GetCurrent())
                        .IsInRole(WindowsBuiltInRole.Administrator);
                    if (elevatedSuite)
                    {
                        // Elevated test runs pass the token check, so the image name is what refuses them.
                        check(reason.Contains("不是传感器主机"), "an elevated impostor is refused by image name");
                    }
                    else
                    {
                        check(reason.Contains("提权"), "a non-elevated impostor is refused by the missing elevation");
                    }
                }
            }

            using (NamedPipeClientStream idle = new NamedPipeClientStream(".", "QuadVitals.Sensor.nonexistent.v1", PipeDirection.InOut))
            {
                check(!SensorHostInspector.TryCheck(idle, out reason), "an unconnected pipe is refused");
            }
        }
    }
}
