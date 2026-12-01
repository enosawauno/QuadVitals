using System;
using System.Threading;

namespace QuadVitals.Core
{
    /// <summary>
    /// Session-local controls for the elevated sensor host. The name lives here so the host and the
    /// unelevated agent cannot drift apart; the only payload is "stop", never a command.
    /// </summary>
    public static class SensorHostControl
    {
        public const string QuitEventName = @"Local\QuadVitals.SensorHost.Quit.v1";

        public static bool RequestQuit()
        {
            try
            {
                using (EventWaitHandle handle = EventWaitHandle.OpenExisting(QuitEventName))
                {
                    return handle.Set();
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
