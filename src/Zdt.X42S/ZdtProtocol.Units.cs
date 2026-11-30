using System;

namespace Zdt.X42S
{
    // ============================================================================
    // 单位换算。两种固件的“角度 / 速度 / 加速度”单位不同，这里集中处理，避免界面
    // 代码里到处写 magic number。
    //
    // Emm 固件：读取角度 0-65535 对应一圈 0-360°；位置模式写入脉冲数。
    // X   固件：读取角度单位 0.1°（开启 S_PosTDP 后为 0.01°）；速度单位 0.1RPM。
    // ============================================================================

    public static partial class ZdtProtocol
    {
        /// <summary>Emm 固件：把读取到的角度原始值换算成度（0-65535 对应一圈）。</summary>
        public static double EmmRawToDegrees(uint raw)
        {
            return raw * 360.0 / 65536.0;
        }

        /// <summary>Emm 固件：把角度（度）换算成读取命令返回的原始值。</summary>
        public static uint DegreesToEmmRaw(double degrees)
        {
            double value = Math.Round(degrees * 65536.0 / 360.0);
            if (value <= 0) return 0;
            if (value >= uint.MaxValue) return uint.MaxValue;
            return (uint)value;
        }

        /// <summary>X 固件：把位置原始值换算成度，unitDegrees 默认 0.1（开启位置 10 倍缩小后传 0.01）。</summary>
        public static double XRawToDegrees(uint raw, double unitDegrees = 0.1)
        {
            return raw * unitDegrees;
        }

        /// <summary>X 固件：把位置角度（度）换算成命令里的原始值。</summary>
        public static uint DegreesToXRaw(double degrees, double unitDegrees = 0.1)
        {
            double value = Math.Round(degrees / unitDegrees);
            if (value <= 0) return 0;
            if (value >= uint.MaxValue) return uint.MaxValue;
            return (uint)value;
        }

        /// <summary>
        /// Emm 固件加速度档位换算成“每秒增加多少 RPM”。
        /// 手册公式：每隔 (256 - acc) * 50us 增加 1RPM，即 20000 / (256 - acc) RPM/s。
        /// acc=0 表示不启用曲线加减速，直接启动。
        /// </summary>
        public static double EmmAccelerationToRpmPerSecond(byte acceleration)
        {
            if (acceleration == 0) return 0;
            return 20000.0 / (256 - acceleration);
        }

        /// <summary>
        /// 把“每秒增加多少 RPM”换算成 Emm 固件加速度档位（1-255）。
        /// 返回 0 表示直接启动；数值越大加速越快。
        /// </summary>
        public static byte RpmPerSecondToEmmAcceleration(double rpmPerSecond)
        {
            if (rpmPerSecond <= 0) return 0;
            double acceleration = 256.0 - (20000.0 / rpmPerSecond);
            if (acceleration <= 1) return 1;
            if (acceleration >= 255) return 255;
            return (byte)Math.Round(acceleration);
        }

        /// <summary>
        /// 角度换算成 Emm 位置模式的脉冲数。
        /// 1.8° 电机、16 细分时：200 * 16 = 3200 脉冲一圈；0.9° 电机、16 细分时为 6400。
        /// </summary>
        /// <param name="degrees">角度绝对值，单位 °。</param>
        /// <param name="stepAngleDegrees">电机步距角，1.8 或 0.9。</param>
        /// <param name="microstep">驱动器细分，默认 16。</param>
        public static uint DegreesToPulses(double degrees, double stepAngleDegrees, int microstep)
        {
            if (stepAngleDegrees <= 0) throw new ArgumentOutOfRangeException(nameof(stepAngleDegrees));
            if (microstep < 1 || microstep > 256) throw new ArgumentOutOfRangeException(nameof(microstep));

            double pulsesPerRevolution = 360.0 / stepAngleDegrees * microstep;
            double value = Math.Round(Math.Abs(degrees) * pulsesPerRevolution / 360.0);
            if (value >= uint.MaxValue) return uint.MaxValue;
            return (uint)value;
        }

        /// <summary>脉冲数换算成角度，单位 °。</summary>
        public static double PulsesToDegrees(uint pulses, double stepAngleDegrees, int microstep)
        {
            if (stepAngleDegrees <= 0) throw new ArgumentOutOfRangeException(nameof(stepAngleDegrees));
            if (microstep < 1 || microstep > 256) throw new ArgumentOutOfRangeException(nameof(microstep));

            double pulsesPerRevolution = 360.0 / stepAngleDegrees * microstep;
            return pulses * 360.0 / pulsesPerRevolution;
        }

        /// <summary>把角度（度）四舍五入成 0.1° 单位的整数。</summary>
        public static uint DegreesToTenthDegree(double degrees)
        {
            double value = Math.Round(Math.Abs(degrees) * 10.0);
            if (value >= uint.MaxValue) return uint.MaxValue;
            return (uint)value;
        }

        /// <summary>把 0.1° 单位的整数换算成度。</summary>
        public static double TenthDegreeToDegrees(uint value)
        {
            return value * 0.1;
        }

        internal static ushort ClampUShort(double value, double min, double max)
        {
            if (value < min) value = min;
            if (value > max) value = max;
            return (ushort)Math.Round(value);
        }

        internal static byte ClampByte(double value, double min, double max)
        {
            if (value < min) value = min;
            if (value > max) value = max;
            return (byte)Math.Round(value);
        }
    }
}
