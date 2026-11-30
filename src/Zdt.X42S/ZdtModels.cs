using System;

namespace Zdt.X42S
{
    // ============================================================================
    // 本文件放“公共数据类型”：枚举、异常、状态标志、读取结果。
    // 上位机界面可以直接把这些对象绑定到 TextBox / Label / DataGridView。
    // ============================================================================

    #region 枚举

    /// <summary>闭环固件类型。两种固件的部分命令格式不同，使用前必须和驱动器菜单 FWType 对应。</summary>
    public enum ZdtFirmware
    {
        /// <summary>Emm5.0 固件：速度单位 RPM，位置模式使用“脉冲数”，加速度为 0-255 档位。</summary>
        Emm = 0,

        /// <summary>X 固件：速度单位 0.1RPM，位置模式使用“0.1°”，加速度单位 RPM/s，额外支持力矩模式。</summary>
        X = 1
    }

    /// <summary>串口自由协议的校验方式，对应驱动器菜单 Checksum。</summary>
    public enum ZdtChecksumMode
    {
        /// <summary>固定 0x6B（出厂默认，最常用）。</summary>
        Fixed6B = 0,

        /// <summary>XOR 异或校验：除校验字节外所有字节依次异或。</summary>
        Xor = 1,

        /// <summary>CRC-8 查表校验（表见用户手册附录）。</summary>
        Crc8 = 2
    }

    /// <summary>旋转方向。方向是相对驱动器“电机运动正方向”设置而言，默认 0=CW。</summary>
    public enum ZdtDirection
    {
        /// <summary>CW，顺时针。</summary>
        Cw = 0,

        /// <summary>CCW，逆时针。</summary>
        Ccw = 1
    }

    /// <summary>位置模式运动方式，对应命令中的“运动模式”字节。</summary>
    public enum ZdtMotionMode
    {
        /// <summary>相对“上一次输入的目标位置”做增量运动。</summary>
        RelativeToLastTarget = 0,

        /// <summary>相对坐标零点做绝对运动。</summary>
        Absolute = 1,

        /// <summary>相对“当前实时位置”做增量运动。</summary>
        RelativeToCurrent = 2
    }

    /// <summary>触发回零时的回零模式，对应命令 0x9A 的参数。</summary>
    public enum ZdtHomingMode
    {
        /// <summary>单圈就近回零（默认）。</summary>
        Nearest = 0,

        /// <summary>单圈方向回零。</summary>
        Direction = 1,

        /// <summary>多圈无限位碰撞回零。</summary>
        SensorlessCollision = 2,

        /// <summary>多圈有限位开关回零。</summary>
        EndStop = 3,

        /// <summary>回到绝对位置坐标零点。</summary>
        AbsoluteZero = 4,

        /// <summary>回到上次掉电位置（Y42 / 带掉电记录电池时有效）。</summary>
        PowerLossPosition = 5
    }

    /// <summary>开环 / 闭环控制模式。</summary>
    public enum ZdtControlMode
    {
        /// <summary>开环模式（CR_OPEN），最高转速较低，电流固定。</summary>
        OpenLoop = 0,

        /// <summary>FOC 矢量闭环模式（CR_VFOC），出厂默认。</summary>
        ClosedLoop = 1
    }

    /// <summary>固件类型参数，对应命令 0xD5 0x69 的“固件类型”字节。</summary>
    public enum ZdtFirmwareType
    {
        /// <summary>X 固件。</summary>
        X = 0,

        /// <summary>Emm5.0 固件。</summary>
        Emm = 1,

        /// <summary>Emm5.0 狂暴模式。</summary>
        EmmTurbo = 2
    }

    /// <summary>控制命令执行结果。</summary>
    public enum ZdtActionResult
    {
        /// <summary>命令已发送（总线未等待应答模式）。</summary>
        Sent = 0,

        /// <summary>驱动器返回 0x02，表示命令已被接收。</summary>
        Accepted = 1,

        /// <summary>驱动器返回 0x9F，表示动作已经完成。</summary>
        Completed = 2,

        /// <summary>触发回零时已经在零点，驱动器返回 0x12，电机不动。</summary>
        AlreadyAtOrigin = 3
    }

    #endregion

    #region 应答状态字节

    /// <summary>驱动器应答中的状态字节定义。</summary>
    public static class ZdtStatusByte
    {
        /// <summary>接收命令正确。</summary>
        public const byte Ack = 0x02;

        /// <summary>触发回零时当前已经在零点，电机不动。</summary>
        public const byte AlreadyAtOrigin = 0x12;

        /// <summary>命令参数错误（数据越界、低压、堵转、过流过温等）。</summary>
        public const byte ParameterError = 0xE2;

        /// <summary>命令格式错误。</summary>
        public const byte FormatError = 0xEE;

        /// <summary>动作执行完成（电机主动返回，例如到位、回零完成、夹爪夹紧）。</summary>
        public const byte Completed = 0x9F;
    }

    #endregion

    #region 异常

    /// <summary>本库所有异常的基类。</summary>
    public class ZdtException : Exception
    {
        /// <summary>创建异常。</summary>
        public ZdtException(string message) : base(message) { }

        /// <summary>创建异常。</summary>
        public ZdtException(string message, Exception innerException) : base(message, innerException) { }
    }

    /// <summary>等待驱动器应答超时。常见原因：串口号/波特率不对、地址不对、驱动器“控制命令应答”设为 None。</summary>
    public sealed class ZdtTimeoutException : ZdtException
    {
        /// <summary>创建异常。</summary>
        public ZdtTimeoutException(string message) : base(message) { }
    }

    /// <summary>驱动器返回错误码（0xE2 或 0xEE）。</summary>
    public sealed class ZdtDeviceException : ZdtException
    {
        /// <summary>驱动器返回的错误状态字节，通常是 0xE2 或 0xEE。</summary>
        public byte DeviceCode { get; }

        /// <summary>创建异常。</summary>
        public ZdtDeviceException(byte deviceCode, string message) : base(message)
        {
            DeviceCode = deviceCode;
        }
    }

    /// <summary>收到的数据不符合协议（长度不对、校验失败、读命令却收到确认帧等）。</summary>
    public sealed class ZdtProtocolException : ZdtException
    {
        /// <summary>创建异常。</summary>
        public ZdtProtocolException(string message) : base(message) { }
    }

    #endregion

    #region 状态 / 参数对象

    /// <summary>电机状态标志（读取命令 0x3A），每一位的含义见用户手册 5.5.15。</summary>
    public sealed class ZdtMotorStatus
    {
        /// <summary>原始状态字节。</summary>
        public byte Raw { get; }

        /// <summary>用原始字节创建状态对象。</summary>
        public ZdtMotorStatus(byte raw)
        {
            Raw = raw;
        }

        /// <summary>bit0：电机是否已使能（锁轴）。</summary>
        public bool IsEnabled => (Raw & 0x01) != 0;

        /// <summary>bit1：是否已到达输入的目标位置。</summary>
        public bool PositionReached => (Raw & 0x02) != 0;

        /// <summary>bit2：是否检测到堵转（还未触发保护）。</summary>
        public bool StallDetected => (Raw & 0x04) != 0;

        /// <summary>bit3：是否已触发堵转保护。</summary>
        public bool StallProtection => (Raw & 0x08) != 0;

        /// <summary>bit4：左限位开关是否触发高电平。</summary>
        public bool LeftLimitActive => (Raw & 0x10) != 0;

        /// <summary>bit5：右限位开关是否触发高电平。</summary>
        public bool RightLimitActive => (Raw & 0x20) != 0;

        /// <summary>bit7：是否发生过掉电（上电后默认为 1）。</summary>
        public bool PowerLost => (Raw & 0x80) != 0;

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return "0x" + Raw.ToString("X2");
        }
    }

    /// <summary>回零状态标志（读取命令 0x3B），每一位的含义见用户手册 5.4.4。</summary>
    public sealed class ZdtHomingStatus
    {
        /// <summary>原始状态字节。</summary>
        public byte Raw { get; }

        /// <summary>用原始字节创建状态对象。</summary>
        public ZdtHomingStatus(byte raw)
        {
            Raw = raw;
        }

        /// <summary>bit0：编码器是否正常。</summary>
        public bool EncoderReady => (Raw & 0x01) != 0;

        /// <summary>bit1：编码器校准表是否就绪（是否已校准）。</summary>
        public bool CalibrationReady => (Raw & 0x02) != 0;

        /// <summary>bit2：是否正在回零。</summary>
        public bool HomingInProgress => (Raw & 0x04) != 0;

        /// <summary>bit3：回零是否失败。</summary>
        public bool HomingFailed => (Raw & 0x08) != 0;

        /// <summary>bit4：是否触发过热保护。</summary>
        public bool OverTemperature => (Raw & 0x10) != 0;

        /// <summary>bit5：是否触发过流保护。</summary>
        public bool OverCurrent => (Raw & 0x20) != 0;

        /// <summary>是否回零成功：既不在回零中，也没有回零失败。</summary>
        public bool HomingSucceeded => !HomingInProgress && !HomingFailed;

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return "0x" + Raw.ToString("X2");
        }
    }

    /// <summary>引脚 IO 电平状态（读取命令 0x3D）。</summary>
    public sealed class ZdtIoStatus
    {
        /// <summary>原始状态字节。</summary>
        public byte Raw { get; }

        /// <summary>用原始字节创建状态对象。</summary>
        public ZdtIoStatus(byte raw)
        {
            Raw = raw;
        }

        /// <summary>En 引脚是否为高电平。</summary>
        public bool EnPinHigh => (Raw & 0x01) != 0;

        /// <summary>Stp 引脚是否为高电平。</summary>
        public bool StepPinHigh => (Raw & 0x04) != 0;

        /// <summary>Dir 引脚是否为高电平。</summary>
        public bool DirPinHigh => (Raw & 0x10) != 0;

        /// <summary>Dir 引脚是否为输出模式。</summary>
        public bool DirIsOutput => (Raw & 0x20) != 0;

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return "0x" + Raw.ToString("X2");
        }
    }

    /// <summary>选项参数状态（读取命令 0x1A），见用户手册 5.6.4。</summary>
    public sealed class ZdtOptions
    {
        /// <summary>原始状态字节。</summary>
        public byte Raw { get; }

        /// <summary>用原始字节创建状态对象。</summary>
        public ZdtOptions(byte raw)
        {
            Raw = raw;
        }

        /// <summary>bit0：true 表示 0.9° 电机，false 表示 1.8° 电机。</summary>
        public bool Is09DegreeMotor => (Raw & 0x01) != 0;

        /// <summary>bit1：true 表示 Emm 固件，false 表示 X 固件。</summary>
        public bool IsEmmFirmware => (Raw & 0x02) != 0;

        /// <summary>bit2：true 表示闭环模式，false 表示开环模式。</summary>
        public bool IsClosedLoop => (Raw & 0x04) != 0;

        /// <summary>bit4：true 表示电机正方向为 CCW，false 为 CW。</summary>
        public bool DirectionIsCcw => (Raw & 0x10) != 0;

        /// <summary>bit5：按键是否被锁定。</summary>
        public bool KeyLocked => (Raw & 0x20) != 0;

        /// <summary>bit7：命令值是否开启“缩小 10 倍输入”。</summary>
        public bool Scale10xEnabled => (Raw & 0x80) != 0;

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return "0x" + Raw.ToString("X2");
        }
    }

    /// <summary>固件 / 硬件版本信息（读取命令 0x1F）。</summary>
    public sealed class ZdtVersionInfo
    {
        /// <summary>固件版本号，例如 200 表示 V2.0.0。</summary>
        public int FirmwareVersion { get; set; }

        /// <summary>硬件板卡系列：0=X 系列，1=Y 系列。</summary>
        public int HardwareSeries { get; set; }

        /// <summary>硬件板卡类型：0/1/2/3/4/5/6 分别对应 20/28/35/42/57/86。</summary>
        public int HardwareType { get; set; }

        /// <summary>硬件版本号，例如 14 表示 V2.0。</summary>
        public int HardwareVersion { get; set; }

        /// <summary>格式化后的固件版本，例如 V2.0.0。</summary>
        public string FirmwareText => "V" + (FirmwareVersion / 100) + "." + (FirmwareVersion / 10 % 10) + "." + (FirmwareVersion % 10);

        /// <summary>格式化后的硬件版本，例如 X42S HV2.0。</summary>
        public string HardwareText
        {
            get
            {
                string series = HardwareSeries == 0 ? "X" : "Y";
                string[] types = { "20", "28", "35", "42", "57", "86", "?" };
                int index = HardwareType >= 0 && HardwareType < types.Length ? HardwareType : types.Length - 1;
                return series + types[index] + "S HV" + (HardwareVersion / 10) + "." + (HardwareVersion % 10);
            }
        }

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return FirmwareText + " / " + HardwareText;
        }
    }

    /// <summary>相电阻和相电感（读取命令 0x20）。</summary>
    public sealed class ZdtPhaseParameters
    {
        /// <summary>相电阻，单位 mΩ。</summary>
        public int ResistanceMilliohm { get; set; }

        /// <summary>相电感，单位 uH。</summary>
        public int InductanceMicrohenry { get; set; }

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return ResistanceMilliohm + " mΩ, " + InductanceMicrohenry + " uH";
        }
    }

    /// <summary>Emm 固件 PID 参数（读取命令 0x21）。</summary>
    public sealed class ZdtPidEmm
    {
        /// <summary>比例系数 Kp。</summary>
        public uint Kp { get; set; }

        /// <summary>积分系数 Ki。</summary>
        public uint Ki { get; set; }

        /// <summary>微分系数 Kd。</summary>
        public uint Kd { get; set; }

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return "Kp=" + Kp + ", Ki=" + Ki + ", Kd=" + Kd;
        }
    }

    /// <summary>X 固件 PID 参数（读取命令 0x21）。</summary>
    public sealed class ZdtPidX
    {
        /// <summary>梯形曲线位置环 Kp。</summary>
        public uint TrapezoidPositionKp { get; set; }

        /// <summary>直通限速位置环 Kp。</summary>
        public uint DirectPositionKp { get; set; }

        /// <summary>速度环 Kp。</summary>
        public uint SpeedKp { get; set; }

        /// <summary>速度环 Ki。</summary>
        public uint SpeedKi { get; set; }

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return "PosKp=" + TrapezoidPositionKp + ", DirKp=" + DirectPositionKp + ", SpdKp=" + SpeedKp + ", SpdKi=" + SpeedKi;
        }
    }

    /// <summary>回零参数（读取命令 0x22 / 修改命令 0x4C 0xAE）。</summary>
    public sealed class ZdtHomingParameters
    {
        /// <summary>回零模式。</summary>
        public ZdtHomingMode Mode { get; set; }

        /// <summary>回零方向。</summary>
        public ZdtDirection Direction { get; set; }

        /// <summary>回零速度，单位 RPM，默认 30。</summary>
        public ushort SpeedRpm { get; set; }

        /// <summary>回零超时时间，单位 ms，默认 10000。</summary>
        public uint TimeoutMs { get; set; }

        /// <summary>碰撞回零检测转速，单位 RPM，默认 300。</summary>
        public ushort CollisionSpeedRpm { get; set; }

        /// <summary>碰撞回零检测电流，单位 mA，默认 800。</summary>
        public ushort CollisionCurrentMa { get; set; }

        /// <summary>碰撞回零检测时间，单位 ms，默认 60。</summary>
        public ushort CollisionTimeMs { get; set; }

        /// <summary>是否使能上电自动触发回零。</summary>
        public bool PowerOnAutoHome { get; set; }

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return "Mode=" + Mode + ", Dir=" + Direction + ", Speed=" + SpeedRpm + "RPM, Timeout=" + TimeoutMs + "ms";
        }
    }

    /// <summary>过热 / 过流保护检测阈值（读取命令 0x13 / 修改命令 0xD3 0x56）。</summary>
    public sealed class ZdtProtectionThresholds
    {
        /// <summary>过热保护检测阈值，单位 ℃，默认 100。</summary>
        public ushort TemperatureC { get; set; }

        /// <summary>过流保护检测阈值，单位 mA，默认 6600。</summary>
        public ushort CurrentMa { get; set; }

        /// <summary>过热 / 过流持续时间阈值，单位 ms，默认 1000。</summary>
        public ushort TimeMs { get; set; }
    }

    /// <summary>一次读取全部状态参数的结果（读取命令 0x43 0x7A），两种固件会自动按类型解析。</summary>
    public sealed class ZdtSystemState
    {
        /// <summary>总线电压，单位 mV。</summary>
        public int BusVoltageMv { get; set; }

        /// <summary>总线电流，单位 mA（X 固件有效）。</summary>
        public int BusCurrentMa { get; set; }

        /// <summary>电机相电流，单位 mA。</summary>
        public int PhaseCurrentMa { get; set; }

        /// <summary>磁编码器原始值（0-65535 对应 0-360°）。</summary>
        public int EncoderRaw { get; set; }

        /// <summary>线性化校准后的编码器值（0-65535 对应 0-360°）。</summary>
        public int EncoderLinear { get; set; }

        /// <summary>电机目标位置，单位 °。</summary>
        public double TargetPositionDegrees { get; set; }

        /// <summary>电机实时转速，单位 RPM。</summary>
        public double SpeedRpm { get; set; }

        /// <summary>电机实时位置，单位 °。</summary>
        public double PositionDegrees { get; set; }

        /// <summary>电机位置误差，单位 °。</summary>
        public double PositionErrorDegrees { get; set; }

        /// <summary>驱动温度，单位 ℃。</summary>
        public int TemperatureC { get; set; }

        /// <summary>回零状态标志。</summary>
        public ZdtHomingStatus HomingStatus { get; set; }

        /// <summary>电机状态标志。</summary>
        public ZdtMotorStatus MotorStatus { get; set; }
    }

    /// <summary>后台轮询得到的一帧实时数据，适合直接显示在 WinForms 界面上。</summary>
    public sealed class ZdtMotorSnapshot
    {
        /// <summary>采样时间。</summary>
        public DateTime Timestamp { get; set; }

        /// <summary>实时位置，单位 °。</summary>
        public double PositionDegrees { get; set; }

        /// <summary>实时转速，单位 RPM。</summary>
        public double SpeedRpm { get; set; }

        /// <summary>电机状态。</summary>
        public ZdtMotorStatus MotorStatus { get; set; }

        /// <summary>回零状态。</summary>
        public ZdtHomingStatus HomingStatus { get; set; }

        /// <summary>返回便于调试查看的字符串。</summary>
        public override string ToString()
        {
            return PositionDegrees.ToString("F2") + "°, " + SpeedRpm.ToString("F1") + "RPM";
        }
    }

    /// <summary>动作完成事件（驱动器主动返回 0x9F）的参数。</summary>
    public sealed class ZdtActionCompletedEventArgs : EventArgs
    {
        /// <summary>完成动作对应的功能码，例如 0xFD=位置模式到位，0x9A=回零完成。</summary>
        public byte FunctionCode { get; }

        /// <summary>原始应答帧。</summary>
        public ZdtFrame Frame { get; }

        /// <summary>是否为回零完成。</summary>
        public bool IsHomingCompleted => FunctionCode == 0x9A;

        /// <summary>是否为位置模式到位。</summary>
        public bool IsPositionReached => FunctionCode == 0xFD || FunctionCode == 0xFB || FunctionCode == 0xCB || FunctionCode == 0xCD || FunctionCode == 0xF5;

        /// <summary>创建事件参数。</summary>
        public ZdtActionCompletedEventArgs(byte functionCode, ZdtFrame frame)
        {
            FunctionCode = functionCode;
            Frame = frame;
        }
    }

    #endregion
}
