using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Threading;
using QuadVitals.Core;

namespace QuadVitals.Agent
{
    /// <summary>
    /// Reads the sensor frame from the elevated host and keeps the most recent one.
    ///
    /// This is the only way the unelevated agent learns anything that needs an administrative token.
    /// When the host is missing the client says so with a reason; every caller already knows how to
    /// show "--", which is what keeps a stopped host from taking the rest of the metrics with it.
    /// </summary>
    internal sealed class SensorClient : IDisposable
    {
        private readonly string _pipeName = SensorProtocol.PipeNameForCurrentUser();
        private readonly object _gate = new object();
        private readonly Thread _thread;
        private volatile bool _stop;
        private SensorFrame _latest;
        private DateTime _lastFrameUtc = DateTime.MinValue;
        private string _reason = "传感器主机未运行";

        public SensorClient()
        {
            _thread = new Thread(Poll) { IsBackground = true, Name = "sensor-client" };
        }

        public bool PawnIoMissing
        {
            get { lock (_gate) { return _latest != null && _latest.Has(SensorFrameFlags.PawnIoMissing); } }
        }

        public bool IsAvailable
        {
            get { lock (_gate) { return _latest != null; } }
        }

        public string UnavailableReason
        {
            get { lock (_gate) { return _reason; } }
        }

        public void Start()
        {
            _thread.Start();
        }

        /// <summary>True when the host reported that it holds the administrative token.</summary>
        public bool HostElevated
        {
            get { lock (_gate) { return _latest != null && _latest.Has(SensorFrameFlags.Elevated); } }
        }

        public bool TryGet(DateTime nowUtc, TimeSpan maxAge, out double celsius, out string reason)
        {
            celsius = double.NaN;
            reason = null;
            SensorFrame frame = Fresh(nowUtc, maxAge, out reason);
            if (frame == null || !frame.Has(SensorFrameFlags.TemperatureValid)) return false;
            celsius = frame.TemperatureC;
            return true;
        }

        public bool TryGetPower(DateTime nowUtc, TimeSpan maxAge, out double watts)
        {
            watts = double.NaN;
            SensorFrame frame = Fresh(nowUtc, maxAge, out _);
            if (frame == null || !frame.Has(SensorFrameFlags.TemperatureValid)) return false;
            if (frame.CpuPowerWatts <= 0) return false;
            watts = frame.CpuPowerWatts;
            return true;
        }

        public bool TryGetFans(DateTime nowUtc, TimeSpan maxAge, out MetricsSnapshot.FanReading[] fans)
        {
            fans = null;
            SensorFrame frame = Fresh(nowUtc, maxAge, out _);
            if (frame == null || !frame.Has(SensorFrameFlags.FanValid)) return false;
            fans = new MetricsSnapshot.FanReading[frame.Fans.Count];
            for (int i = 0; i < fans.Length; i++) fans[i] = frame.Fans[i].Clone();
            return true;
        }

        public bool TryGetVolumes(DateTime nowUtc, TimeSpan maxAge, out MetricsSnapshot.VolumeIo[] volumes)
        {
            volumes = null;
            SensorFrame frame = Fresh(nowUtc, maxAge, out _);
            if (frame == null || !frame.Has(SensorFrameFlags.VolumeValid)) return false;
            volumes = new MetricsSnapshot.VolumeIo[frame.Volumes.Count];
            for (int i = 0; i < volumes.Length; i++) volumes[i] = frame.Volumes[i].Clone();
            return true;
        }

        /// <summary>Firmware power limit in watts, 0 when the host did not report one.</summary>
        public ushort CpuPowerLimitWatts
        {
            get
            {
                lock (_gate)
                {
                    return _latest == null || !_latest.Has(SensorFrameFlags.PowerLimitValid)
                        ? (ushort)0
                        : _latest.CpuPowerLimitWatts;
                }
            }
        }

        public ushort CpuBaseTdpWatts
        {
            get { lock (_gate) { return _latest == null ? (ushort)0 : _latest.CpuBaseTdpWatts; } }
        }

        private SensorFrame Fresh(DateTime nowUtc, TimeSpan maxAge, out string reason)
        {
            reason = null;
            lock (_gate)
            {
                if (_latest == null)
                {
                    reason = _reason;
                    return null;
                }
                TimeSpan age = _latest.Age(nowUtc);
                if (age > maxAge)
                {
                    reason = "传感器主机没有上报新数据";
                    return null;
                }
                return _latest;
            }
        }

        private void Poll()
        {
            while (!_stop)
            {
                try
                {
                    using (NamedPipeClientStream pipe = new NamedPipeClientStream(
                        ".", _pipeName, PipeDirection.InOut, PipeOptions.None))
                    {
                        pipe.Connect(500);
                        pipe.ReadMode = PipeTransmissionMode.Byte;

                        // The pipe name is guessable, so confirm who is on the other end before
                        // publishing anything it says: a same-user process can create this name,
                        // but it cannot be the elevated host.
                        string identity;
                        if (!SensorHostInspector.TryCheck(pipe, out identity))
                        {
                            lock (_gate) { _latest = null; _reason = identity; }
                            continue;
                        }

                        pipe.WriteByte(1);
                        pipe.Flush();

                        byte[] buffer = new byte[SensorProtocol.FrameSize];
                        int read = 0;
                        while (read < buffer.Length)
                        {
                            int chunk = pipe.Read(buffer, read, buffer.Length - read);
                            if (chunk <= 0) break;
                            read += chunk;
                        }

                        SensorFrame frame;
                        if (read == buffer.Length && SensorProtocol.TryDecode(buffer, out frame))
                        {
                            lock (_gate)
                            {
                                _latest = frame;
                                _lastFrameUtc = DateTime.UtcNow;
                                _reason = null;
                            }
                        }
                        else
                        {
                            lock (_gate) { _reason = "传感器主机返回了不可读的帧"; }
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (_gate) { _reason = "传感器主机未运行"; }
                    if (ex is TimeoutException) { }
                }

                // One request per second keeps the pipe trivial; the host samples LHM on its own 5 s
                // rhythm, so polling faster would only copy the same numbers.
                Stopwatch tick = Stopwatch.StartNew();
                while (!_stop && tick.ElapsedMilliseconds < 1000) Thread.Sleep(100);
            }
        }

        public void Dispose()
        {
            _stop = true;
            Thread thread = _thread;
            if (thread != null && thread.IsAlive && !thread.Join(1500)) { }
        }
    }
}
