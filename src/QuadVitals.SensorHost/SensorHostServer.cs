using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using QuadVitals.Core;

namespace QuadVitals.Agent
{
    /// <summary>
    /// Serves the sensor frame over <c>\\.\pipe\QuadVitals.Sensor.&lt;SID&gt;.v1</c>.
    ///
    /// The DACL is the boundary: the current user (the agent and the dashboard), SYSTEM and
    /// Administrators. Requests are a single byte - read a frame, or ping - and the host never
    /// performs an action on behalf of the caller. That is deliberate: an elevated process that
    /// accepts commands is an elevation primitive, a process that only reports numbers is not.
    /// </summary>
    internal sealed class SensorHostServer : IDisposable
    {
        private readonly Func<SensorFrame> _latest;
        private readonly string _pipeName;
        private Thread _thread;
        private volatile bool _stop;

        public SensorHostServer(Func<SensorFrame> latest)
        {
            _latest = latest;
            _pipeName = SensorProtocol.PipeNameForCurrentUser();
        }

        public string PipeName { get { return _pipeName; } }

        public void Start()
        {
            if (_thread != null) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "sensor-host-pipe" };
            _thread.Start();
        }

        private void Run()
        {
            while (!_stop)
            {
                try
                {
                    using (NamedPipeServerStream server = SecurePipe.CreateServer(_pipeName))
                    {
                        server.WaitForConnection();
                        Serve(server);
                    }
                }
                catch (Exception)
                {
                    // A broken connection is normal (the agent restarts, the dashboard closes);
                    // rebuild the pipe and keep serving.
                    Thread.Sleep(200);
                }
            }
        }

        private void Serve(NamedPipeServerStream server)
        {
            byte[] frame = new byte[SensorProtocol.FrameSize];
            while (!_stop && server.IsConnected)
            {
                int verb = server.ReadByte();
                if (verb < 0) return;

                if (verb == 1)
                {
                    SensorFrame snapshot = _latest == null ? null : _latest();
                    if (snapshot == null) return;
                    byte[] encoded = SensorProtocol.Encode(snapshot);
                    server.Write(encoded, 0, encoded.Length);
                    server.Flush();
                }
                else if (verb == 2)
                {
                    server.WriteByte(1);
                    server.Flush();
                }
                else
                {
                    return;
                }
            }
        }

        public void Dispose()
        {
            _stop = true;
            Thread thread = _thread;
            if (thread != null && !thread.Join(1000)) { }
        }
    }
}
