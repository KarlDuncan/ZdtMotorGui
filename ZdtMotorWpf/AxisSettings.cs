using System;
using Zdt.X42S;

namespace ZdtMotorWpf
{
    /// <summary>一根轴的参数（WPF 版，按 Zdt.X42S 库的固件/细分模型）。</summary>
    public sealed class AxisSettings
    {
        public string Name = "轴";
        public bool IsLinear;
        public byte Address = 1;
        public ZdtFirmware Firmware = ZdtFirmware.Emm;
        public int Microstep = 16;
        public double StepAngleDegrees = 1.8;
        public double UnitsPerRev = 360.0;
        public bool Invert;
        public bool UseLimits = true;
        public double Min = -3600.0;
        public double Max = 3600.0;
        public int SpeedRpm = 60;
        public int EmmAcceleration = 150;
        public int AccelerationRpmPerSecond = 2000;
        public byte HomingMode = 0;

        public string Unit { get { return IsLinear ? "mm" : "°"; } }

        public double PulsesPerRev
        {
            get { return 360.0 / StepAngleDegrees * Microstep; }
        }

        public AxisSettings Clone()
        {
            return new AxisSettings
            {
                Name = Name,
                IsLinear = IsLinear,
                Address = Address,
                Firmware = Firmware,
                Microstep = Microstep,
                StepAngleDegrees = StepAngleDegrees,
                UnitsPerRev = UnitsPerRev,
                Invert = Invert,
                UseLimits = UseLimits,
                Min = Min,
                Max = Max,
                SpeedRpm = SpeedRpm,
                EmmAcceleration = EmmAcceleration,
                AccelerationRpmPerSecond = AccelerationRpmPerSecond,
                HomingMode = HomingMode
            };
        }
    }
}
