using System;
using QuadVitals.Core;

namespace QuadVitals.Core.Tests
{
    internal static partial class Program
    {
        /// <summary>
        /// The sensor host channel is the one surface that crosses a privilege boundary, so its wire
        /// format is pinned: a mismatch has to be refused, not guessed, and a request cannot carry
        /// anything but "give me the last frame".
        /// </summary>
        private static void SensorProtocolBehaviour()
        {
            DateTime stamp = new DateTime(2026, 11, 30, 12, 34, 56, DateTimeKind.Utc);
            SensorFrame frame = new SensorFrame
            {
                TimestampUtc = stamp,
                TemperatureC = 63.5f,
                CpuPowerWatts = 142.25f,
                CpuPowerLimitWatts = 253,
                CpuBaseTdpWatts = 125,
                Flags = SensorFrameFlags.TemperatureValid | SensorFrameFlags.Elevated
            };
            frame.Fans.Add(new MetricsSnapshot.FanReading { Kind = 1, Channel = 2, Rpm = 1665, Valid = true });
            frame.Fans.Add(new MetricsSnapshot.FanReading { Kind = 2, Channel = 7, Rpm = 3350, Valid = true });
            frame.Volumes.Add(new MetricsSnapshot.VolumeIo
            {
                Letter = 'C',
                Valid = true,
                ReadBytesPerSec = 1024.5f,
                WriteBytesPerSec = 2048.25f
            });

            byte[] encoded = SensorProtocol.Encode(frame);
            Equal(SensorProtocol.FrameSize, encoded.Length, "帧长度固定");
            Equal(SensorProtocol.Magic, ReadUInt(encoded, 0), "magic 在帧头");
            Equal((ushort)SensorProtocol.Version, (ushort)ReadUInt(encoded, 4), "版本在帧头");

            SensorFrame back;
            True(SensorProtocol.TryDecode(encoded, out back), "同一版本可解码");
            Equal(stamp, back.TimestampUtc, "采样时间往返");
            Equal(63.5f, back.TemperatureC, "温度往返");
            Equal(142.25f, back.CpuPowerWatts, "CPU 功耗往返");
            Equal((ushort)253, back.CpuPowerLimitWatts, "功耗上限往返");
            Equal((ushort)125, back.CpuBaseTdpWatts, "基础功耗往返");
            True(back.Has(SensorFrameFlags.Elevated), "提权位往返");
            True(back.Has(SensorFrameFlags.TemperatureValid), "温度有效位往返");
            Equal(2, back.Fans.Count, "风扇数量往返");
            Equal(1665, back.Fans[0].Rpm, "风扇转速往返");
            Equal(7, back.Fans[1].Channel, "风扇通道往返");
            Equal(1, back.Volumes.Count, "逐盘数量往返");
            Equal((char)0x43, back.Volumes[0].Letter, "盘符往返");
            True(back.Volumes[0].Valid, "逐盘有效位往返");
            Equal(1024.5f, back.Volumes[0].ReadBytesPerSec, "逐盘读往返");
            Equal(2048.25f, back.Volumes[0].WriteBytesPerSec, "逐盘写往返");

            SensorFrame full = new SensorFrame();
            for (int i = 0; i < 20; i++)
            {
                full.Fans.Add(new MetricsSnapshot.FanReading { Kind = 1, Channel = i, Rpm = i, Valid = true });
                full.Volumes.Add(new MetricsSnapshot.VolumeIo { Letter = (char)('C' + i), Valid = true });
            }
            SensorFrame clamped = SensorProtocol.Decode(SensorProtocol.Encode(full));
            Equal(SensorFrame.MaxFans, clamped.Fans.Count, "风扇数量上限");
            Equal(SensorFrame.MaxVolumes, clamped.Volumes.Count, "逐盘数量上限");

            byte[] shortBuffer = new byte[SensorProtocol.FrameSize - 1];
            SensorFrame ignored;
            True(!SensorProtocol.TryDecode(shortBuffer, out ignored), "过短的帧被拒绝");
            True(!SensorProtocol.TryDecode(null, out ignored), "空帧被拒绝");

            byte[] badMagic = SensorProtocol.Encode(frame);
            badMagic[0] = 0;
            True(!SensorProtocol.TryDecode(badMagic, out ignored), "magic 不符被拒绝");

            byte[] badVersion = SensorProtocol.Encode(frame);
            badVersion[4] = 2;
            True(!SensorProtocol.TryDecode(badVersion, out ignored), "版本不符被拒绝");

            byte[] tooMany = SensorProtocol.Encode(frame);
            tooMany[28] = 9;
            True(!SensorProtocol.TryDecode(tooMany, out ignored), "超出数量的帧被拒绝");

            Throws<ArgumentNullException>(() => SensorProtocol.Encode(null), "空对象不能编码");

            True(SensorProtocol.PipeName("S-1-5-21-1").EndsWith(".v1", StringComparison.Ordinal), "管道名带版本");
            True(SensorProtocol.PipeName("S-1-5-21-1").Contains("S-1-5-21-1"), "管道名按用户隔离");

            DateTime now = new DateTime(2026, 11, 30, 12, 35, 0, DateTimeKind.Utc);
            True(Math.Abs(back.Age(now).TotalSeconds - 4.0) < 0.01, "帧年龄按采样时间算");
            True(back.Age(stamp.AddSeconds(-5)) == TimeSpan.Zero, "负年龄归零");
        }

        private static uint ReadUInt(byte[] buffer, int offset)
        {
            return (uint)(buffer[offset] | (buffer[offset + 1] << 8) |
                          (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));
        }
    }
}
