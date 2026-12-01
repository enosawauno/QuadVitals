using System;
using System.Collections.Generic;
using System.Threading;
using QuadVitals.Core;

namespace QuadVitals.Agent
{
    /// <summary>
    /// Builds one <see cref="SensorFrame"/> per second from the samplers that need the administrative
    /// token. The 5 s LHM rhythm and the 12 s freshness window are unchanged: they now age the frame
    /// the same way they used to age the in-process cache.
    /// </summary>
    internal sealed class SensorHostLoop : IDisposable
    {
        private static readonly TimeSpan FreshWindow = TimeSpan.FromSeconds(12);

        private readonly TemperatureWorker _temperature;
        private readonly TemperatureSource _source;
        private readonly CpuPowerLimitSource _cpuLimit = new CpuPowerLimitSource();
        private readonly VolumeIoSampler _volumes = new VolumeIoSampler();
        private readonly object _gate = new object();
        private readonly bool _elevated;

        private Thread _thread;
        private volatile bool _stop;
        private SensorFrame _latest;

        public SensorHostLoop(TemperatureSource source)
        {
            _source = source;
            _temperature = new TemperatureWorker(source, TemperatureWorker.DefaultIntervalMs);
            _elevated = SensorHostProgram.IsElevated();
            _latest = new SensorFrame
            {
                TimestampUtc = DateTime.UtcNow,
                Flags = _source != null && _source.PawnIoMissing
                    ? SensorFrameFlags.PawnIoMissing
                    : SensorFrameFlags.None
            };
        }

        public SensorFrame LatestFrame
        {
            get { lock (_gate) { return _latest; } }
        }

        public void Start()
        {
            if (_thread != null) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "sensor-host-loop" };
            _thread.Start();
        }

        private void Run()
        {
            while (!_stop)
            {
                try
                {
                    SensorFrame frame = Build(DateTime.UtcNow);
                    lock (_gate) { _latest = frame; }
                }
                catch (Exception)
                {
                    // A frame that failed to build leaves the previous one in place; the reader's
                    // freshness window turns that into "--" instead of a wrong number.
                }
                Thread.Sleep(1000);
            }
        }

        private SensorFrame Build(DateTime nowUtc)
        {
            SensorFrame frame = new SensorFrame { TimestampUtc = nowUtc };

            double celsius;
            string reason;
            if (_temperature.TryGet(nowUtc, FreshWindow, out celsius, out reason))
            {
                frame.TemperatureC = (float)Math.Round(celsius, 1);
                frame.Flags |= SensorFrameFlags.TemperatureValid;
            }

            double watts;
            if (_temperature.TryGetPower(nowUtc, FreshWindow, out watts))
            {
                frame.CpuPowerWatts = (float)Math.Round(watts, 1);
            }

            MetricsSnapshot.FanReading[] fans;
            if (_temperature.TryGetFans(nowUtc, FreshWindow, out fans) && fans != null)
            {
                foreach (MetricsSnapshot.FanReading fan in fans) frame.Fans.Add(fan);
                frame.Flags |= SensorFrameFlags.FanValid;
            }

            // The MSR read is cheap and already cached per process; asking again keeps the value
            // present after a session was reopened by the worker.
            double limit = _cpuLimit.Read(nowUtc);
            if (limit > 0)
            {
                frame.CpuPowerLimitWatts = (ushort)Math.Round(limit);
                frame.Flags |= SensorFrameFlags.PowerLimitValid;
            }
            double baseTdp = _cpuLimit.BaseTdpWatts;
            if (baseTdp > 0) frame.CpuBaseTdpWatts = (ushort)Math.Round(baseTdp);

            MetricsSnapshot.VolumeIo[] volumes = _volumes.Sample(nowUtc);
            if (volumes != null && volumes.Length > 0)
            {
                foreach (MetricsSnapshot.VolumeIo volume in volumes) frame.Volumes.Add(volume);
                frame.Flags |= SensorFrameFlags.VolumeValid;
            }

            if (_elevated) frame.Flags |= SensorFrameFlags.Elevated;
            if (_source != null && _source.PawnIoMissing) frame.Flags |= SensorFrameFlags.PawnIoMissing;

            return frame;
        }

        public void Dispose()
        {
            _stop = true;
            Thread thread = _thread;
            if (thread != null && !thread.Join(2000)) { }
            _temperature.Dispose();
            _volumes.Dispose();
        }
    }
}
