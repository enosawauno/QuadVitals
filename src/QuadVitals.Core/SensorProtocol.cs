using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Principal;

namespace QuadVitals.Core
{
    /// <summary>
    /// The sensor host answers exactly one question: "what do the privileged sensors read right now".
    ///
    /// The process that runs elevated is the one the audit cares about, so the channel is deliberately
    /// narrow: a fixed-size frame of numbers, requested by a fixed verb. There is no "set", "run" or
    /// "open path" on this pipe; the host never acts on a request, it only reports what it sampled.
    ///
    /// The frame carries its own sample time. The dashboard-level freshness rules (12 s for
    /// temperature, fans and power) stay where they were, in the reader, so a stalled host looks
    /// exactly like a stalled sensor did before the split.
    /// </summary>
    public sealed class SensorFrame
    {
        public const int MaxFans = 8;
        public const int MaxVolumes = 8;

        public DateTime TimestampUtc { get; set; }
        public float TemperatureC { get; set; }
        public float CpuPowerWatts { get; set; }
        public ushort CpuPowerLimitWatts { get; set; }
        public ushort CpuBaseTdpWatts { get; set; }
        public SensorFrameFlags Flags { get; set; }
        public IList<MetricsSnapshot.FanReading> Fans { get; set; }
        public IList<MetricsSnapshot.VolumeIo> Volumes { get; set; }

        public SensorFrame()
        {
            Fans = new List<MetricsSnapshot.FanReading>();
            Volumes = new List<MetricsSnapshot.VolumeIo>();
        }

        public bool Has(SensorFrameFlags flag)
        {
            return (Flags & flag) == flag;
        }

        public TimeSpan Age(DateTime nowUtc)
        {
            TimeSpan age = nowUtc - TimestampUtc;
            return age < TimeSpan.Zero ? TimeSpan.Zero : age;
        }
    }

    [Flags]
    public enum SensorFrameFlags : ushort
    {
        None = 0,
        TemperatureValid = 1 << 0,
        FanValid = 1 << 1,
        VolumeValid = 1 << 2,
        PowerLimitValid = 1 << 3,
        /// <summary>The host runs with the administrative token the sensors need.</summary>
        Elevated = 1 << 4,
        /// <summary>PawnIO is missing or older than the required version.</summary>
        PawnIoMissing = 1 << 5
    }

    /// <summary>
    /// Wire format of the sensor frame plus the channel names.
    ///
    /// The layout is fixed and versioned because two processes that ship together still start apart
    /// (an upgrade can leave an old host next to a new agent for a few seconds). Readers reject a
    /// different version instead of guessing.
    /// </summary>
    public static class SensorProtocol
    {
        public const uint Magic = 0x4E535653;   // 'S','V','S','N' little-endian
        public const ushort Version = 1;
        public const int FrameSize = 160;

        private const int FanOffset = 32;
        private const int FanStride = 4;
        private const int VolumeOffset = 64;
        private const int VolumeStride = 12;

        /// <summary>Per-user channel: a different account on the same machine gets its own pipe.</summary>
        public static string PipeName(string userSid)
        {
            return "QuadVitals.Sensor." + userSid + ".v1";
        }

        public static string PipeNameForCurrentUser()
        {
            return PipeName(WindowsIdentity.GetCurrent().User.Value);
        }

        public static byte[] Encode(SensorFrame frame)
        {
            if (frame == null) throw new ArgumentNullException("frame");

            byte[] buffer = new byte[FrameSize];
            WriteUInt32(buffer, 0, Magic);
            WriteUInt16(buffer, 4, Version);
            WriteUInt16(buffer, 6, (ushort)frame.Flags);
            WriteInt64(buffer, 8, frame.TimestampUtc.Ticks);
            WriteSingle(buffer, 16, frame.TemperatureC);
            WriteSingle(buffer, 20, frame.CpuPowerWatts);
            WriteUInt16(buffer, 24, frame.CpuPowerLimitWatts);
            WriteUInt16(buffer, 26, frame.CpuBaseTdpWatts);

            int fanCount = frame.Fans == null ? 0 : Math.Min(frame.Fans.Count, SensorFrame.MaxFans);
            int volumeCount = frame.Volumes == null ? 0 : Math.Min(frame.Volumes.Count, SensorFrame.MaxVolumes);
            buffer[28] = (byte)fanCount;
            buffer[29] = (byte)volumeCount;

            for (int i = 0; i < fanCount; i++)
            {
                int at = FanOffset + i * FanStride;
                MetricsSnapshot.FanReading fan = frame.Fans[i];
                buffer[at] = (byte)Math.Max(0, Math.Min(255, fan.Kind));
                buffer[at + 1] = (byte)Math.Max(0, Math.Min(255, fan.Channel));
                WriteUInt16(buffer, at + 2, (ushort)Math.Max(0, Math.Min(ushort.MaxValue, fan.Rpm)));
            }

            for (int i = 0; i < volumeCount; i++)
            {
                int at = VolumeOffset + i * VolumeStride;
                MetricsSnapshot.VolumeIo volume = frame.Volumes[i];
                WriteUInt16(buffer, at, volume.Letter);
                WriteUInt16(buffer, at + 2, volume.Valid ? (ushort)1 : (ushort)0);
                WriteSingle(buffer, at + 4, volume.ReadBytesPerSec);
                WriteSingle(buffer, at + 8, volume.WriteBytesPerSec);
            }

            return buffer;
        }

        public static SensorFrame Decode(byte[] buffer)
        {
            SensorFrame frame;
            if (!TryDecode(buffer, out frame)) throw new InvalidDataException("sensor frame is not readable");
            return frame;
        }

        public static bool TryDecode(byte[] buffer, out SensorFrame frame)
        {
            frame = null;
            if (buffer == null || buffer.Length < FrameSize) return false;
            if (ReadUInt32(buffer, 0) != Magic) return false;
            if (ReadUInt16(buffer, 4) != Version) return false;

            int fanCount = buffer[28];
            int volumeCount = buffer[29];
            if (fanCount > SensorFrame.MaxFans || volumeCount > SensorFrame.MaxVolumes) return false;

            SensorFrame decoded = new SensorFrame
            {
                Flags = (SensorFrameFlags)ReadUInt16(buffer, 6),
                TimestampUtc = new DateTime(ReadInt64(buffer, 8), DateTimeKind.Utc),
                TemperatureC = ReadSingle(buffer, 16),
                CpuPowerWatts = ReadSingle(buffer, 20),
                CpuPowerLimitWatts = ReadUInt16(buffer, 24),
                CpuBaseTdpWatts = ReadUInt16(buffer, 26)
            };

            for (int i = 0; i < fanCount; i++)
            {
                int at = FanOffset + i * FanStride;
                decoded.Fans.Add(new MetricsSnapshot.FanReading
                {
                    Kind = buffer[at],
                    Channel = buffer[at + 1],
                    Rpm = ReadUInt16(buffer, at + 2),
                    Valid = true
                });
            }

            for (int i = 0; i < volumeCount; i++)
            {
                int at = VolumeOffset + i * VolumeStride;
                ushort flags = ReadUInt16(buffer, at + 2);
                decoded.Volumes.Add(new MetricsSnapshot.VolumeIo
                {
                    Letter = (char)ReadUInt16(buffer, at),
                    Valid = (flags & 1) != 0,
                    ReadBytesPerSec = ReadSingle(buffer, at + 4),
                    WriteBytesPerSec = ReadSingle(buffer, at + 8)
                });
            }

            frame = decoded;
            return true;
        }

        private static void WriteUInt16(byte[] buffer, int offset, ushort value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)(value >> 8);
        }

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void WriteInt64(byte[] buffer, int offset, long value)
        {
            for (int i = 0; i < 8; i++)
            {
                buffer[offset + i] = (byte)((value >> (8 * i)) & 0xFF);
            }
        }

        private static void WriteSingle(byte[] buffer, int offset, float value)
        {
            byte[] bytes = BitConverter.GetBytes(value);
            Array.Copy(bytes, 0, buffer, offset, 4);
        }

        private static ushort ReadUInt16(byte[] buffer, int offset)
        {
            return (ushort)(buffer[offset] | (buffer[offset + 1] << 8));
        }

        private static uint ReadUInt32(byte[] buffer, int offset)
        {
            return (uint)(buffer[offset] | (buffer[offset + 1] << 8) |
                          (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));
        }

        private static long ReadInt64(byte[] buffer, int offset)
        {
            long value = 0;
            for (int i = 0; i < 8; i++)
            {
                value |= (long)buffer[offset + i] << (8 * i);
            }
            return value;
        }

        private static float ReadSingle(byte[] buffer, int offset)
        {
            byte[] bytes = new byte[4];
            Array.Copy(buffer, offset, bytes, 0, 4);
            return BitConverter.ToSingle(bytes, 0);
        }
    }
}
