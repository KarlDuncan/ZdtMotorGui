using System;
using System.Threading;

namespace Zdt.X42S
{
    /// <summary>
    /// 一台 ZDT X42S / Y42 闭环步进电机的高层控制类。
    ///
    /// 所有方法都是同步的（内部等待串口应答）。在 WinForms 中：
    /// 1. 按钮里直接调用使能、停止、回零等短命令没有问题；
    /// 2. 连续显示位置/速度请使用 <see cref="ZdtPoller"/>，不要用定时器在 UI 线程里循环读。
    ///
    /// 注意：位置/速度命令分 Emm 和 X 两种固件格式，创建对象时必须和驱动器菜单
    /// FWType 对应。固件类型选错会得到 E2（参数错误）。
    ///
    /// WinForms 完整用法示例：
    /// <code>
    /// ZdtSerialBus bus;
    /// ZdtMotor motor;
    /// ZdtPoller poller;
    ///
    /// private void Form1_Load(object sender, EventArgs e)
    /// {
    ///     bus = new ZdtSerialBus();
    ///     bus.Open("COM3", 115200);            // 驱动器默认 115200, 8N1
    ///     motor = bus.CreateMotor(1, ZdtFirmware.Emm);
    ///
    ///     poller = new ZdtPoller(motor, 100);  // 100ms 采一次
    ///     poller.Updated += (s, snap) =&gt;
    ///     {
    ///         labelPosition.Text = snap.PositionDegrees.ToString("F2") + " °";
    ///         labelSpeed.Text = snap.SpeedRpm.ToString("F1") + " RPM";
    ///         labelEnabled.Text = snap.MotorStatus.IsEnabled ? "使能" : "失能";
    ///     };
    ///     poller.Start();
    /// }
    ///
    /// private void btnRun_Click(object sender, EventArgs e)
    /// {
    ///     motor.Enable();
    ///     motor.RunVelocity(500, 2000);        // 500RPM，加速度 2000RPM/s
    /// }
    ///
    /// private void btnStop_Click(object sender, EventArgs e)
    /// {
    ///     motor.Stop();
    /// }
    ///
    /// private void Form1_FormClosing(object sender, FormClosingEventArgs e)
    /// {
    ///     if (poller != null) poller.Stop();
    ///     if (bus != null) bus.Close();
    /// }
    /// </code>
    /// </summary>
    public sealed class ZdtMotor : IDisposable
    {
        private readonly IZdtSerialLink _link;
        private byte _address;
        private ZdtFirmware _firmware;
        private int _microstep = 16;
        private double _motorStepAngleDegrees = 1.8;
        private double _xPositionUnitDegrees = 0.1;

        /// <summary>创建电机对象。</summary>
        /// <param name="bus">已经打开的串口总线。</param>
        /// <param name="address">电机地址，出厂默认 1。</param>
        /// <param name="firmware">驱动器当前固件类型（Emm 或 X）。</param>
        public ZdtMotor(ZdtSerialBus bus, byte address, ZdtFirmware firmware)
            : this((IZdtSerialLink)bus, address, firmware)
        {
        }

        /// <summary>用自定义链路创建电机对象（主要用于单元测试或虚拟串口）。</summary>
        public ZdtMotor(IZdtSerialLink link, byte address, ZdtFirmware firmware)
        {
            if (link == null) throw new ArgumentNullException(nameof(link));
            _link = link;
            _address = address;
            _firmware = firmware;
            _link.FrameReceived += OnLinkFrameReceived;
        }

        /// <summary>电机地址。修改地址成功后本属性会自动更新。</summary>
        public byte Address
        {
            get { return _address; }
            set { _address = value; }
        }

        /// <summary>当前使用的固件类型。切换固件后请同步修改本属性。</summary>
        public ZdtFirmware Firmware
        {
            get { return _firmware; }
            set { _firmware = value; }
        }

        /// <summary>驱动器细分，默认 16。Emm 固件位置模式按脉冲数运动时需要使用。</summary>
        public int Microstep
        {
            get { return _microstep; }
            set
            {
                if (value < 1 || value > 256) throw new ArgumentOutOfRangeException(nameof(value), "细分范围 1-256。");
                _microstep = value;
            }
        }

        /// <summary>电机步距角，1.8 或 0.9，单位 °。默认 1.8。</summary>
        public double MotorStepAngleDegrees
        {
            get { return _motorStepAngleDegrees; }
            set
            {
                if (value <= 0 || value > 30) throw new ArgumentOutOfRangeException(nameof(value));
                _motorStepAngleDegrees = value;
            }
        }

        /// <summary>
        /// X 固件位置单位，默认 0.1°。如果驱动器开启了 S_PosTDP（位置角度再缩小 10 倍），
        /// 请改为 0.01。
        /// </summary>
        public double XPositionUnitDegrees
        {
            get { return _xPositionUnitDegrees; }
            set
            {
                if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
                _xPositionUnitDegrees = value;
            }
        }

        /// <summary>当前细分下电机转一圈需要的脉冲数。</summary>
        public double PulsesPerRevolution => 360.0 / MotorStepAngleDegrees * Microstep;

        /// <summary>底层串口链路。</summary>
        public IZdtSerialLink Link => _link;

        /// <summary>收到本电机地址的任意一帧数据。事件在线程池线程触发。</summary>
        public event EventHandler<ZdtFrame> FrameReceived;

        /// <summary>收到驱动器主动返回的动作完成帧（0x9F）。</summary>
        public event EventHandler<ZdtActionCompletedEventArgs> ActionCompleted;

        /// <summary>位置模式到位（0x9F）。</summary>
        public event EventHandler<ZdtActionCompletedEventArgs> PositionReached;

        /// <summary>回零完成（0x9A + 0x9F）。</summary>
        public event EventHandler<ZdtActionCompletedEventArgs> HomingCompleted;

        #region 底层收发

        private void OnLinkFrameReceived(object sender, ZdtFrame frame)
        {
            if (frame == null) return;
            if (_address != ZdtProtocol.BroadcastAddress && frame.Address != _address) return;

            EventHandler<ZdtFrame> frameHandler = FrameReceived;
            if (frameHandler != null) SafeInvoke(frameHandler, frame);

            if (frame.IsCompletion)
            {
                ZdtActionCompletedEventArgs args = new ZdtActionCompletedEventArgs(frame.Code, frame);
                EventHandler<ZdtActionCompletedEventArgs> actionHandler = ActionCompleted;
                if (actionHandler != null) SafeInvoke(actionHandler, args);

                if (args.IsPositionReached)
                {
                    EventHandler<ZdtActionCompletedEventArgs> positionHandler = PositionReached;
                    if (positionHandler != null) SafeInvoke(positionHandler, args);
                }

                if (args.IsHomingCompleted)
                {
                    EventHandler<ZdtActionCompletedEventArgs> homingHandler = HomingCompleted;
                    if (homingHandler != null) SafeInvoke(homingHandler, args);
                }
            }
        }

        private void SafeInvoke<T>(EventHandler<T> handler, T args)
        {
            try
            {
                handler(this, args);
            }
            catch
            {
                // 界面事件异常不能影响串口接收线程。
            }
        }

        private byte[] Build(byte functionCode, params byte[] data)
        {
            return ZdtProtocol.BuildFrame(_address, functionCode, _link.ChecksumMode, data);
        }

        private ZdtActionResult Execute(byte[] command, byte expectedCode)
        {
            if (!_link.WaitForAck)
            {
                _link.WriteOnly(command);
                return ZdtActionResult.Sent;
            }

            ZdtFrame frame = _link.SendCommand(command, expectedCode);
            return InterpretAck(frame);
        }

        private ZdtActionResult InterpretAck(ZdtFrame frame)
        {
            if (frame.IsError)
            {
                throw new ZdtDeviceException(frame.Data[0], DescribeError(frame.Data[0]));
            }

            if (frame.IsAlreadyAtOrigin)
            {
                return ZdtActionResult.AlreadyAtOrigin;
            }

            if (frame.IsAck)
            {
                return ZdtActionResult.Accepted;
            }

            if (frame.IsCompletion)
            {
                return ZdtActionResult.Completed;
            }

            // 0x11 定时返回命令可能只回 3 字节：地址 + 11 + 校验。
            if (frame.Code == 0x11 && frame.Data.Length == 0)
            {
                return ZdtActionResult.Accepted;
            }

            throw new ZdtProtocolException("收到数据帧而不是确认帧：" + frame);
        }

        private byte[] ReadData(byte functionCode, params byte[] parameters)
        {
            byte[] command = ZdtProtocol.Read(_address, _link.ChecksumMode, functionCode, parameters ?? new byte[0]);
            ZdtFrame frame = _link.SendCommand(command, functionCode);

            if (frame.IsError)
            {
                throw new ZdtDeviceException(frame.Data[0], DescribeError(frame.Data[0]));
            }

            if (frame.Data.Length == 0)
            {
                throw new ZdtProtocolException("读取命令没有返回数据：" + frame);
            }

            return frame.Data;
        }

        private static void RequireLength(byte[] data, int minimum, byte functionCode)
        {
            if (data.Length < minimum)
            {
                throw new ZdtProtocolException(
                    "功能码 0x" + functionCode.ToString("X2") + " 返回数据长度不足：需要 " + minimum + " 字节，实际 " + data.Length + " 字节。");
            }
        }

        private static string DescribeError(byte errorCode)
        {
            if (errorCode == ZdtStatusByte.ParameterError)
            {
                return "驱动器返回 E2：命令参数错误（数据超范围，或触发了低压/堵转/过流/过温保护）。";
            }
            if (errorCode == ZdtStatusByte.FormatError)
            {
                return "驱动器返回 EE：命令格式错误（功能码/数据长度不对，或固件类型选错）。";
            }
            return "驱动器返回错误码 0x" + errorCode.ToString("X2") + "。";
        }

        /// <summary>
        /// 发送任意自定义命令并返回应答帧，方便使用本库尚未封装的新命令。
        /// 例如：SendRaw(0x36) 读取实时位置。
        /// </summary>
        public ZdtFrame SendRaw(byte functionCode, params byte[] data)
        {
            byte[] command = Build(functionCode, data ?? new byte[0]);
            return _link.SendCommand(command, functionCode);
        }

        #endregion

        #region 触发动作

        /// <summary>触发编码器校准（0x06 0x45）。闭环模式下电机会缓慢正转一圈再反转一圈。</summary>
        public ZdtActionResult Calibrate()
        {
            return Execute(ZdtProtocol.Calibrate(_address, _link.ChecksumMode), 0x06);
        }

        /// <summary>重启电机（0x08 0x97）。</summary>
        public ZdtActionResult Restart()
        {
            return Execute(ZdtProtocol.Restart(_address, _link.ChecksumMode), 0x08);
        }

        /// <summary>将当前位置角度清零（0x0A 0x6D）。</summary>
        public ZdtActionResult ClearPosition()
        {
            return Execute(ZdtProtocol.ClearPosition(_address, _link.ChecksumMode), 0x0A);
        }

        /// <summary>解除堵转 / 过热 / 过流保护（0x0E 0x52）。</summary>
        public ZdtActionResult ReleaseProtection()
        {
            return Execute(ZdtProtocol.ReleaseProtection(_address, _link.ChecksumMode), 0x0E);
        }

        /// <summary>恢复出厂设置（0x0F 0x5F）。之后需要断电重新上电并空载校准。</summary>
        public ZdtActionResult FactoryReset()
        {
            return Execute(ZdtProtocol.FactoryReset(_address, _link.ChecksumMode), 0x0F);
        }

        #endregion

        #region 使能 / 速度 / 停止

        /// <summary>使能电机（锁轴）。</summary>
        public ZdtActionResult Enable(bool synchronized = false)
        {
            return Execute(ZdtProtocol.Enable(_address, _link.ChecksumMode, true, synchronized), 0xF3);
        }

        /// <summary>失能电机（松轴，可以用手拧动）。</summary>
        public ZdtActionResult Disable(bool synchronized = false)
        {
            return Execute(ZdtProtocol.Enable(_address, _link.ChecksumMode, false, synchronized), 0xF3);
        }

        /// <summary>
        /// 按当前固件类型运行速度模式。rpm 为负数时自动按 CCW 方向运行。
        /// </summary>
        /// <param name="rpm">目标转速，正数 CW，负数 CCW。</param>
        /// <param name="accelerationRpmPerSecond">加速度，单位 RPM/s；0 表示直接启动。</param>
        /// <param name="synchronized">true=缓存命令，等 TriggerSyncMotion 同步执行。</param>
        public ZdtActionResult RunVelocity(double rpm, double accelerationRpmPerSecond = 1000, bool synchronized = false)
        {
            // 界面速度滑条拖到 0 时直接停车，避免被下面的最小速度限制成 1RPM。
            if (Math.Abs(rpm) < 0.05)
            {
                return Stop(synchronized);
            }

            ZdtDirection direction = rpm >= 0 ? ZdtDirection.Cw : ZdtDirection.Ccw;
            double speed = Math.Abs(rpm);

            if (Firmware == ZdtFirmware.Emm)
            {
                ushort speedRpm = ZdtProtocol.ClampUShort(speed, 1, 3000);
                byte acceleration = ZdtProtocol.RpmPerSecondToEmmAcceleration(accelerationRpmPerSecond);
                return SetSpeedEmm(direction, speedRpm, acceleration, synchronized);
            }

            ushort speedTenthRpm = ZdtProtocol.ClampUShort(speed * 10.0, 1, 30000);
            ushort accelerationX = ZdtProtocol.ClampUShort(accelerationRpmPerSecond, 0, 65535);
            return SetSpeedX(direction, accelerationX, speedTenthRpm, synchronized);
        }

        /// <summary>Emm 固件速度模式，直接指定 RPM 和 0-255 加速度档位。</summary>
        public ZdtActionResult SetSpeedEmm(ZdtDirection direction, ushort rpm, byte acceleration, bool synchronized = false)
        {
            return Execute(ZdtProtocol.SpeedEmm(_address, _link.ChecksumMode, direction, rpm, acceleration, synchronized), 0xF6);
        }

        /// <summary>X 固件速度模式，速度为 0.1RPM 单位，加速度为 RPM/s。</summary>
        public ZdtActionResult SetSpeedX(ZdtDirection direction, ushort accelerationRpmPerSecond, ushort speedTenthRpm, bool synchronized = false)
        {
            return Execute(ZdtProtocol.SpeedX(_address, _link.ChecksumMode, direction, accelerationRpmPerSecond, speedTenthRpm, synchronized), 0xF6);
        }

        /// <summary>X 固件速度模式 + 最大电流限制（0xC6）。</summary>
        public ZdtActionResult SetSpeedXWithCurrent(ZdtDirection direction, ushort accelerationRpmPerSecond, ushort speedTenthRpm, ushort maxCurrentMa, bool synchronized = false)
        {
            return Execute(ZdtProtocol.SpeedXWithCurrent(_address, _link.ChecksumMode, direction, accelerationRpmPerSecond, speedTenthRpm, synchronized, maxCurrentMa), 0xC6);
        }

        /// <summary>X 固件力矩模式（0xF5），电流范围 0-5000mA。</summary>
        public ZdtActionResult RunTorqueX(ZdtDirection direction, ushort currentMa, ushort slopeMaPerSecond = 500, bool synchronized = false)
        {
            return Execute(ZdtProtocol.TorqueX(_address, _link.ChecksumMode, direction, slopeMaPerSecond, currentMa, synchronized), 0xF5);
        }

        /// <summary>X 固件力矩模式 + 最大速度限制（0xC5）。</summary>
        public ZdtActionResult RunTorqueXWithSpeedLimit(ZdtDirection direction, ushort currentMa, ushort maxSpeedTenthRpm, ushort slopeMaPerSecond = 500, bool synchronized = false)
        {
            return Execute(ZdtProtocol.TorqueXWithSpeedLimit(_address, _link.ChecksumMode, direction, slopeMaPerSecond, currentMa, synchronized, maxSpeedTenthRpm), 0xC5);
        }

        /// <summary>立即停止（0xFE 0x98）。</summary>
        public ZdtActionResult Stop(bool synchronized = false)
        {
            return Execute(ZdtProtocol.Stop(_address, _link.ChecksumMode, synchronized), 0xFE);
        }

        /// <summary>触发多机同步运动（0xFF 0x66）。用广播地址发送，让所有缓存了命令的电机同时启动。</summary>
        public ZdtActionResult TriggerSyncMotion()
        {
            return Execute(ZdtProtocol.TriggerSyncMotion(ZdtProtocol.BroadcastAddress, _link.ChecksumMode), 0xFF);
        }

        #endregion

        #region 位置模式

        /// <summary>
        /// 按当前固件类型运动到指定角度。正角度 CW，负角度 CCW。
        /// Emm 固件内部换算为脉冲数；X 固件换算为 0.1°。
        /// </summary>
        /// <param name="degrees">目标角度，单位 °。</param>
        /// <param name="speedRpm">运动速度，单位 RPM。</param>
        /// <param name="accelerationRpmPerSecond">加速度，单位 RPM/s；Emm 固件会自动换算成 0-255 档位。</param>
        /// <param name="motionMode">绝对/相对运动方式。</param>
        /// <param name="synchronized">true=缓存命令，多轴同步时使用。</param>
        /// <param name="maxCurrentMa">X 固件最大电流限制，0 表示不限制（使用 0xFD），大于 0 使用 0xCD。</param>
        public ZdtActionResult MoveToAngle(double degrees, double speedRpm = 500, double accelerationRpmPerSecond = 2000, ZdtMotionMode motionMode = ZdtMotionMode.Absolute, bool synchronized = false, ushort maxCurrentMa = 0)
        {
            ZdtDirection direction = degrees >= 0 ? ZdtDirection.Cw : ZdtDirection.Ccw;
            double angle = Math.Abs(degrees);

            if (Firmware == ZdtFirmware.Emm)
            {
                uint pulses = ZdtProtocol.DegreesToPulses(angle, MotorStepAngleDegrees, Microstep);
                ushort speed = ZdtProtocol.ClampUShort(speedRpm, 1, 3000);
                byte acceleration = ZdtProtocol.RpmPerSecondToEmmAcceleration(accelerationRpmPerSecond);
                return Execute(ZdtProtocol.PositionEmm(_address, _link.ChecksumMode, direction, speed, acceleration, pulses, motionMode, synchronized), 0xFD);
            }

            uint position = ZdtProtocol.DegreesToXRaw(angle, XPositionUnitDegrees);
            ushort speedTenth = ZdtProtocol.ClampUShort(speedRpm * 10.0, 1, 30000);
            ushort accelerationX = ZdtProtocol.ClampUShort(accelerationRpmPerSecond, 0, 65535);

            if (maxCurrentMa > 0)
            {
                return Execute(ZdtProtocol.PositionXTrapezoidWithCurrent(_address, _link.ChecksumMode, direction, accelerationX, accelerationX, speedTenth, position, motionMode, synchronized, maxCurrentMa), 0xCD);
            }
            return Execute(ZdtProtocol.PositionXTrapezoid(_address, _link.ChecksumMode, direction, accelerationX, accelerationX, speedTenth, position, motionMode, synchronized), 0xFD);
        }

        /// <summary>绝对位置运动（相对坐标零点）。</summary>
        public ZdtActionResult MoveAbsoluteAngle(double degrees, double speedRpm = 500, double accelerationRpmPerSecond = 2000, bool synchronized = false)
        {
            return MoveToAngle(degrees, speedRpm, accelerationRpmPerSecond, ZdtMotionMode.Absolute, synchronized);
        }

        /// <summary>相对当前位置运动（增量运动）。</summary>
        public ZdtActionResult MoveRelativeAngle(double deltaDegrees, double speedRpm = 500, double accelerationRpmPerSecond = 2000, bool synchronized = false)
        {
            return MoveToAngle(deltaDegrees, speedRpm, accelerationRpmPerSecond, ZdtMotionMode.RelativeToCurrent, synchronized);
        }

        /// <summary>Emm 固件位置模式，位置参数为脉冲数。</summary>
        public ZdtActionResult MovePositionEmm(ZdtDirection direction, ushort rpm, byte acceleration, uint pulses, ZdtMotionMode motionMode, bool synchronized = false)
        {
            return Execute(ZdtProtocol.PositionEmm(_address, _link.ChecksumMode, direction, rpm, acceleration, pulses, motionMode, synchronized), 0xFD);
        }

        /// <summary>X 固件直通限速位置模式，位置单位 0.1°。</summary>
        public ZdtActionResult MovePositionXDirect(ZdtDirection direction, ushort speedTenthRpm, uint positionTenthDegree, ZdtMotionMode motionMode, bool synchronized = false)
        {
            return Execute(ZdtProtocol.PositionXDirect(_address, _link.ChecksumMode, direction, speedTenthRpm, positionTenthDegree, motionMode, synchronized), 0xFB);
        }

        /// <summary>X 固件梯形曲线位置模式，位置单位 0.1°。</summary>
        public ZdtActionResult MovePositionXTrapezoid(ZdtDirection direction, ushort accelerationRpmPerSecond, ushort decelerationRpmPerSecond, ushort maxSpeedTenthRpm, uint positionTenthDegree, ZdtMotionMode motionMode, bool synchronized = false)
        {
            return Execute(ZdtProtocol.PositionXTrapezoid(_address, _link.ChecksumMode, direction, accelerationRpmPerSecond, decelerationRpmPerSecond, maxSpeedTenthRpm, positionTenthDegree, motionMode, synchronized), 0xFD);
        }

        /// <summary>Emm 快速位置模式：先设置一次参数（0xF1），之后用 QuickMoveEmm 只发脉冲数。</summary>
        public ZdtActionResult QuickPositionEmmSet(ushort rpm, byte acceleration, ZdtMotionMode motionMode, bool synchronized = false)
        {
            return Execute(ZdtProtocol.QuickPositionEmmSet(_address, _link.ChecksumMode, rpm, acceleration, motionMode, synchronized), 0xF1);
        }

        /// <summary>Emm 快速位置模式：发送有符号脉冲数（0xFC）。</summary>
        public ZdtActionResult QuickMoveEmm(int pulses)
        {
            return Execute(ZdtProtocol.QuickPositionEmmMove(_address, _link.ChecksumMode, pulses), 0xFC);
        }

        /// <summary>X 快速梯形位置模式：先设置一次参数（0xF1）。</summary>
        public ZdtActionResult QuickPositionXSet(ushort accelerationRpmPerSecond, ushort decelerationRpmPerSecond, ushort maxSpeedTenthRpm, ZdtMotionMode motionMode, ushort maxCurrentMa = 0, bool synchronized = false)
        {
            return Execute(ZdtProtocol.QuickPositionXSet(_address, _link.ChecksumMode, accelerationRpmPerSecond, decelerationRpmPerSecond, maxSpeedTenthRpm, motionMode, synchronized, maxCurrentMa), 0xF1);
        }

        /// <summary>X 快速梯形位置模式：发送有符号位置角度，单位 0.1°（0xFC）。</summary>
        public ZdtActionResult QuickMoveX(int positionTenthDegree)
        {
            return Execute(ZdtProtocol.QuickPositionXMove(_address, _link.ChecksumMode, positionTenthDegree), 0xFC);
        }

        #endregion

        #region 回零

        /// <summary>把当前位置设置为单圈回零的零点（0x93 0x88）。</summary>
        public ZdtActionResult SetHomingZero(bool store = true)
        {
            return Execute(ZdtProtocol.SetHomingZero(_address, _link.ChecksumMode, store), 0x93);
        }

        /// <summary>
        /// 触发回零（0x9A）。回零完成时驱动器会主动返回 0x9A 0x9F，可在 HomingCompleted 事件里处理。
        /// </summary>
        public ZdtActionResult Home(ZdtHomingMode mode = ZdtHomingMode.Nearest, bool synchronized = false)
        {
            return Execute(ZdtProtocol.Home(_address, _link.ChecksumMode, mode, synchronized), 0x9A);
        }

        /// <summary>强制中断并退出回零（0x9C 0x48）。</summary>
        public ZdtActionResult AbortHoming()
        {
            return Execute(ZdtProtocol.AbortHoming(_address, _link.ChecksumMode), 0x9C);
        }

        /// <summary>修改回零参数（0x4C 0xAE）。</summary>
        public ZdtActionResult SetHomingParameters(ZdtHomingParameters parameters, bool store = true)
        {
            return Execute(ZdtProtocol.SetHomingParameters(_address, _link.ChecksumMode, store, parameters), 0x4C);
        }

        #endregion

        #region 读取系统参数

        /// <summary>读取固件版本和硬件版本（0x1F）。</summary>
        public ZdtVersionInfo ReadVersion()
        {
            byte[] data = ReadData(0x1F);
            RequireLength(data, 4, 0x1F);
            ushort hardware = ZdtProtocol.ReadUInt16(data, 2);
            return new ZdtVersionInfo
            {
                FirmwareVersion = ZdtProtocol.ReadUInt16(data, 0),
                HardwareSeries = (hardware >> 12) & 0x0F,
                HardwareType = (hardware >> 8) & 0x0F,
                HardwareVersion = hardware & 0xFF
            };
        }

        /// <summary>读取相电阻和相电感（0x20）。</summary>
        public ZdtPhaseParameters ReadPhaseParameters()
        {
            byte[] data = ReadData(0x20);
            RequireLength(data, 4, 0x20);
            return new ZdtPhaseParameters
            {
                ResistanceMilliohm = ZdtProtocol.ReadUInt16(data, 0),
                InductanceMicrohenry = ZdtProtocol.ReadUInt16(data, 2)
            };
        }

        /// <summary>读取总线电压（0x24），单位 mV。</summary>
        public int ReadBusVoltageMv()
        {
            byte[] data = ReadData(0x24);
            RequireLength(data, 2, 0x24);
            return ZdtProtocol.ReadUInt16(data, 0);
        }

        /// <summary>读取总线电流（0x26，X42S/Y42），单位 mA。</summary>
        public int ReadBusCurrentMa()
        {
            byte[] data = ReadData(0x26);
            RequireLength(data, 2, 0x26);
            return ZdtProtocol.ReadUInt16(data, 0);
        }

        /// <summary>读取电机相电流（0x27），单位 mA。</summary>
        public int ReadPhaseCurrentMa()
        {
            byte[] data = ReadData(0x27);
            RequireLength(data, 2, 0x27);
            return ZdtProtocol.ReadUInt16(data, 0);
        }

        /// <summary>读取线性化校准后的编码器值（0x31），0-65535 对应 0-360°。</summary>
        public int ReadEncoderValue()
        {
            byte[] data = ReadData(0x31);
            RequireLength(data, 2, 0x31);
            return ZdtProtocol.ReadUInt16(data, 0);
        }

        /// <summary>读取输入脉冲数（0x32），带符号。</summary>
        public long ReadInputPulses()
        {
            byte[] data = ReadData(0x32);
            RequireLength(data, 5, 0x32);
            uint value = ZdtProtocol.ReadUInt32(data, 1);
            return data[0] == 0x01 ? -(long)value : value;
        }

        /// <summary>读取电机目标位置（0x33），单位 °。</summary>
        public double ReadTargetPositionDegrees()
        {
            return RawPositionToDegrees(ReadSignedPositionRaw(0x33));
        }

        /// <summary>读取电机实时设定的目标位置（0x34），单位 °。</summary>
        public double ReadRealtimeTargetPositionDegrees()
        {
            return RawPositionToDegrees(ReadSignedPositionRaw(0x34));
        }

        /// <summary>读取电机实时转速（0x35），单位 RPM。</summary>
        public double ReadSpeedRpm()
        {
            byte[] data = ReadData(0x35);
            RequireLength(data, 3, 0x35);
            ushort raw = ZdtProtocol.ReadUInt16(data, 1);
            double speed = Firmware == ZdtFirmware.Emm ? raw : raw * 0.1;
            return data[0] == 0x01 ? -speed : speed;
        }

        /// <summary>读取电机实时位置（0x36），单位 °。</summary>
        public double ReadPositionDegrees()
        {
            return RawPositionToDegrees(ReadSignedPositionRaw(0x36));
        }

        /// <summary>读取电机位置误差（0x37），单位 °。</summary>
        public double ReadPositionErrorDegrees()
        {
            long raw = ReadSignedPositionRaw(0x37);
            double value = Firmware == ZdtFirmware.Emm
                ? ZdtProtocol.EmmRawToDegrees((uint)Math.Abs(raw))
                : Math.Abs(raw) * 0.01;
            return raw < 0 ? -value : value;
        }

        /// <summary>读取驱动温度（0x39），单位 ℃。</summary>
        public int ReadTemperatureC()
        {
            byte[] data = ReadData(0x39);
            RequireLength(data, 2, 0x39);
            // 手册示例 00 22 = 34℃，所以 0 表示正温度，1 表示负温度。
            return data[0] == 0x01 ? -data[1] : data[1];
        }

        /// <summary>读取电机状态标志（0x3A）。</summary>
        public ZdtMotorStatus ReadMotorStatus()
        {
            byte[] data = ReadData(0x3A);
            RequireLength(data, 1, 0x3A);
            return new ZdtMotorStatus(data[0]);
        }

        /// <summary>读取回零状态标志（0x3B）。</summary>
        public ZdtHomingStatus ReadHomingStatus()
        {
            byte[] data = ReadData(0x3B);
            RequireLength(data, 1, 0x3B);
            return new ZdtHomingStatus(data[0]);
        }

        /// <summary>一次读取回零状态 + 电机状态（0x3C）。</summary>
        public void ReadBothStatus(out ZdtHomingStatus homingStatus, out ZdtMotorStatus motorStatus)
        {
            byte[] data = ReadData(0x3C);
            RequireLength(data, 2, 0x3C);
            homingStatus = new ZdtHomingStatus(data[0]);
            motorStatus = new ZdtMotorStatus(data[1]);
        }

        /// <summary>读取引脚 IO 电平状态（0x3D）。</summary>
        public ZdtIoStatus ReadIoStatus()
        {
            byte[] data = ReadData(0x3D);
            RequireLength(data, 1, 0x3D);
            return new ZdtIoStatus(data[0]);
        }

        /// <summary>读取选项参数状态（0x1A）。</summary>
        public ZdtOptions ReadOptions()
        {
            byte[] data = ReadData(0x1A);
            RequireLength(data, 1, 0x1A);
            return new ZdtOptions(data[0]);
        }

        /// <summary>读取回零参数（0x22）。</summary>
        public ZdtHomingParameters ReadHomingParameters()
        {
            byte[] data = ReadData(0x22);
            RequireLength(data, 15, 0x22);
            return new ZdtHomingParameters
            {
                Mode = (ZdtHomingMode)data[0],
                Direction = (ZdtDirection)data[1],
                SpeedRpm = ZdtProtocol.ReadUInt16(data, 2),
                TimeoutMs = ZdtProtocol.ReadUInt32(data, 4),
                CollisionSpeedRpm = ZdtProtocol.ReadUInt16(data, 8),
                CollisionCurrentMa = ZdtProtocol.ReadUInt16(data, 10),
                CollisionTimeMs = ZdtProtocol.ReadUInt16(data, 12),
                PowerOnAutoHome = data[14] == 0x01
            };
        }

        /// <summary>读取 Emm 固件 PID 参数（0x21）。</summary>
        public ZdtPidEmm ReadPidEmm()
        {
            byte[] data = ReadData(0x21);
            RequireLength(data, 12, 0x21);
            return new ZdtPidEmm
            {
                Kp = ZdtProtocol.ReadUInt32(data, 0),
                Ki = ZdtProtocol.ReadUInt32(data, 4),
                Kd = ZdtProtocol.ReadUInt32(data, 8)
            };
        }

        /// <summary>读取 X 固件 PID 参数（0x21）。</summary>
        public ZdtPidX ReadPidX()
        {
            byte[] data = ReadData(0x21);
            RequireLength(data, 16, 0x21);
            return new ZdtPidX
            {
                TrapezoidPositionKp = ZdtProtocol.ReadUInt32(data, 0),
                DirectPositionKp = ZdtProtocol.ReadUInt32(data, 4),
                SpeedKp = ZdtProtocol.ReadUInt32(data, 8),
                SpeedKi = ZdtProtocol.ReadUInt32(data, 12)
            };
        }

        /// <summary>读取位置到达窗口（0x41），单位 0.1°。</summary>
        public ushort ReadPositionWindowTenthDegree()
        {
            byte[] data = ReadData(0x41);
            RequireLength(data, 2, 0x41);
            return ZdtProtocol.ReadUInt16(data, 0);
        }

        /// <summary>读取位置到达窗口（0x41），单位 °。</summary>
        public double ReadPositionWindowDegrees()
        {
            return ReadPositionWindowTenthDegree() * 0.1;
        }

        /// <summary>读取驱动配置参数原始数据（0x42 0x6C），两种固件长度和字段不同，可自行按手册解析。</summary>
        public byte[] ReadDriverConfigRaw()
        {
            return ReadData(0x42, 0x6C);
        }

        /// <summary>读取过热 / 过流保护检测阈值（0x13）。</summary>
        public ZdtProtectionThresholds ReadProtectionThresholds()
        {
            byte[] data = ReadData(0x13);
            RequireLength(data, 6, 0x13);
            return new ZdtProtectionThresholds
            {
                TemperatureC = ZdtProtocol.ReadUInt16(data, 0),
                CurrentMa = ZdtProtocol.ReadUInt16(data, 2),
                TimeMs = ZdtProtocol.ReadUInt16(data, 4)
            };
        }

        /// <summary>读取心跳保护时间（0x16），单位 ms。0 表示关闭。</summary>
        public uint ReadHeartbeatMs()
        {
            byte[] data = ReadData(0x16);
            RequireLength(data, 4, 0x16);
            return ZdtProtocol.ReadUInt32(data, 0);
        }

        /// <summary>读取积分限幅（Emm）/ 刚性系数（X）（0x23）。</summary>
        public uint ReadStiffness()
        {
            byte[] data = ReadData(0x23);
            RequireLength(data, 4, 0x23);
            return ZdtProtocol.ReadUInt32(data, 0);
        }

        /// <summary>读取碰撞回零返回角度（0x3F），单位 0.1°。</summary>
        public ushort ReadCollisionReturnAngleTenthDegree()
        {
            byte[] data = ReadData(0x3F);
            RequireLength(data, 2, 0x3F);
            return ZdtProtocol.ReadUInt16(data, 0);
        }

        /// <summary>读取碰撞回零返回角度（0x3F），单位 °。</summary>
        public double ReadCollisionReturnAngleDegrees()
        {
            return ReadCollisionReturnAngleTenthDegree() * 0.1;
        }

        /// <summary>读取电池电压（0x38，Y42 带掉电记录电池时有效），单位 mV。</summary>
        public int ReadBatteryVoltageMv()
        {
            byte[] data = ReadData(0x38);
            RequireLength(data, 2, 0x38);
            return ZdtProtocol.ReadUInt16(data, 0);
        }

        /// <summary>
        /// 广播读取电机地址（0x00 0x15）。总线上请只接一个电机，否则会收到多台电机的回复。
        /// </summary>
        public byte ReadBroadcastAddress()
        {
            byte[] command = ZdtProtocol.ReadBroadcastAddress(_link.ChecksumMode);
            ZdtFrame frame = _link.SendCommand(command, 0x15);
            if (frame.IsError)
            {
                throw new ZdtDeviceException(frame.Data[0], DescribeError(frame.Data[0]));
            }
            RequireLength(frame.Data, 1, 0x15);
            return frame.Data[0];
        }

        /// <summary>
        /// 一次读取系统状态参数（0x43 0x7A），自动按当前固件（Emm/X）解析。
        /// 适合做“参数总览”界面。
        /// </summary>
        public ZdtSystemState ReadSystemState()
        {
            byte[] data = ReadData(0x43, 0x7A);

            // 数据区第 1、2 字节分别是“总字节数”和“参数个数”。
            // X 固件总长 37，Emm 固件总长 31，因此可以直接按数据长度判断布局。
            bool isXLayout = data.Length >= 34;
            if (isXLayout)
            {
                RequireLength(data, 34, 0x43);
                return new ZdtSystemState
                {
                    BusVoltageMv = ZdtProtocol.ReadUInt16(data, 2),
                    BusCurrentMa = ZdtProtocol.ReadUInt16(data, 4),
                    PhaseCurrentMa = ZdtProtocol.ReadUInt16(data, 6),
                    EncoderRaw = ZdtProtocol.ReadUInt16(data, 8),
                    EncoderLinear = ZdtProtocol.ReadUInt16(data, 10),
                    TargetPositionDegrees = SignedValue(data[12], ZdtProtocol.ReadUInt32(data, 13)) * XPositionUnitDegrees,
                    SpeedRpm = SignedValue(data[17], ZdtProtocol.ReadUInt16(data, 18)) * 0.1,
                    PositionDegrees = SignedValue(data[20], ZdtProtocol.ReadUInt32(data, 21)) * XPositionUnitDegrees,
                    PositionErrorDegrees = SignedValue(data[25], ZdtProtocol.ReadUInt32(data, 26)) * 0.01,
                    TemperatureC = (int)SignedValue(data[30], data[31]),
                    HomingStatus = new ZdtHomingStatus(data[32]),
                    MotorStatus = new ZdtMotorStatus(data[33])
                };
            }

            RequireLength(data, 28, 0x43);
            double target = SignedValue(data[8], ZdtProtocol.ReadUInt32(data, 9));
            double speed = SignedValue(data[13], ZdtProtocol.ReadUInt16(data, 14));
            double position = SignedValue(data[16], ZdtProtocol.ReadUInt32(data, 17));
            double error = SignedValue(data[21], ZdtProtocol.ReadUInt32(data, 22));

            return new ZdtSystemState
            {
                BusVoltageMv = ZdtProtocol.ReadUInt16(data, 2),
                BusCurrentMa = 0,
                PhaseCurrentMa = ZdtProtocol.ReadUInt16(data, 4),
                EncoderRaw = 0,
                EncoderLinear = ZdtProtocol.ReadUInt16(data, 6),
                TargetPositionDegrees = ZdtProtocol.EmmRawToDegrees((uint)Math.Abs(target)) * Math.Sign(target),
                SpeedRpm = speed,
                PositionDegrees = ZdtProtocol.EmmRawToDegrees((uint)Math.Abs(position)) * Math.Sign(position),
                PositionErrorDegrees = ZdtProtocol.EmmRawToDegrees((uint)Math.Abs(error)) * Math.Sign(error),
                TemperatureC = 0,
                HomingStatus = new ZdtHomingStatus(data[26]),
                MotorStatus = new ZdtMotorStatus(data[27])
            };
        }

        private long ReadSignedPositionRaw(byte functionCode)
        {
            byte[] data = ReadData(functionCode);
            RequireLength(data, 5, functionCode);
            uint value = ZdtProtocol.ReadUInt32(data, 1);
            return data[0] == 0x01 ? -(long)value : value;
        }

        private double RawPositionToDegrees(long raw)
        {
            if (Firmware == ZdtFirmware.Emm)
            {
                return ZdtProtocol.EmmRawToDegrees((uint)Math.Abs(raw)) * Math.Sign(raw);
            }
            return raw * XPositionUnitDegrees;
        }

        private static double SignedValue(byte sign, uint magnitude)
        {
            return sign == 0x01 ? -magnitude : magnitude;
        }

        #endregion

        #region 修改驱动参数

        /// <summary>修改电机地址（0xAE 0x4B）。成功后本对象的 Address 会自动更新。</summary>
        public ZdtActionResult SetAddress(byte newAddress, bool store = true)
        {
            if (newAddress == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(newAddress), "电机地址不能设为广播地址 0。");
            }

            ZdtActionResult result = Execute(ZdtProtocol.SetAddress(_address, _link.ChecksumMode, store, newAddress), 0xAE);
            if (result == ZdtActionResult.Accepted || result == ZdtActionResult.Sent)
            {
                _address = newAddress;
            }
            return result;
        }

        /// <summary>修改细分（0x84 0x8A）。修改后本对象的 Microstep 会自动更新。</summary>
        public ZdtActionResult SetMicrostep(int microstep, bool store = true)
        {
            ZdtActionResult result = Execute(ZdtProtocol.SetMicrostep(_address, _link.ChecksumMode, store, microstep), 0x84);
            if (result == ZdtActionResult.Accepted || result == ZdtActionResult.Sent)
            {
                Microstep = microstep;
            }
            return result;
        }

        /// <summary>修改电机类型（0xD7 0x35）。修改后需要重新空载校准。</summary>
        public ZdtActionResult SetMotorType(bool is09DegreeMotor, bool store = true)
        {
            ZdtActionResult result = Execute(ZdtProtocol.SetMotorType(_address, _link.ChecksumMode, store, is09DegreeMotor), 0xD7);
            if (result == ZdtActionResult.Accepted || result == ZdtActionResult.Sent)
            {
                MotorStepAngleDegrees = is09DegreeMotor ? 0.9 : 1.8;
            }
            return result;
        }

        /// <summary>修改固件类型（0xD5 0x69）。修改后本对象的 Firmware 会自动更新。</summary>
        public ZdtActionResult SetFirmwareType(ZdtFirmwareType firmwareType, bool store = true)
        {
            ZdtActionResult result = Execute(ZdtProtocol.SetFirmwareType(_address, _link.ChecksumMode, store, firmwareType), 0xD5);
            if (result == ZdtActionResult.Accepted || result == ZdtActionResult.Sent)
            {
                Firmware = firmwareType == ZdtFirmwareType.X ? ZdtFirmware.X : ZdtFirmware.Emm;
            }
            return result;
        }

        /// <summary>修改开环 / 闭环控制模式（0x46 0xA6）。</summary>
        public ZdtActionResult SetControlMode(ZdtControlMode controlMode, bool store = true)
        {
            return Execute(ZdtProtocol.SetControlMode(_address, _link.ChecksumMode, store, controlMode), 0x46);
        }

        /// <summary>修改电机运动正方向（0xD4 0x60）。</summary>
        public ZdtActionResult SetMotorDirection(ZdtDirection positiveDirection, bool store = true)
        {
            return Execute(ZdtProtocol.SetMotorDirection(_address, _link.ChecksumMode, store, positiveDirection), 0xD4);
        }

        /// <summary>锁定 / 解锁按键（0xD0 0xB3）。</summary>
        public ZdtActionResult SetKeyLock(bool locked, bool store = true)
        {
            return Execute(ZdtProtocol.SetKeyLock(_address, _link.ChecksumMode, store, locked), 0xD0);
        }

        /// <summary>Emm 固件：速度值是否缩小 10 倍输入（0x4F 0x71）。</summary>
        public ZdtActionResult SetSpeedInputScale10x(bool enabled, bool store = true)
        {
            return Execute(ZdtProtocol.SetSpeedInputScale10x(_address, _link.ChecksumMode, store, enabled), 0x4F);
        }

        /// <summary>X 固件：位置角度是否再缩小 10 倍输入（0x4F 0x71）。</summary>
        public ZdtActionResult SetPositionInputScale10x(bool enabled, bool store = true)
        {
            return Execute(ZdtProtocol.SetPositionInputScale10x(_address, _link.ChecksumMode, store, enabled), 0x4F);
        }

        /// <summary>修改开环模式工作电流（0x44 0x33），单位 mA。</summary>
        public ZdtActionResult SetOpenLoopCurrent(ushort currentMa, bool store = true)
        {
            return Execute(ZdtProtocol.SetOpenLoopCurrent(_address, _link.ChecksumMode, store, currentMa), 0x44);
        }

        /// <summary>修改闭环模式最大电流（0x45 0x66），单位 mA。</summary>
        public ZdtActionResult SetClosedLoopCurrent(ushort currentMa, bool store = true)
        {
            return Execute(ZdtProtocol.SetClosedLoopCurrent(_address, _link.ChecksumMode, store, currentMa), 0x45);
        }

        /// <summary>Emm 固件：修改 PID 参数（0x4A 0xC3）。</summary>
        public ZdtActionResult SetPidEmm(uint kp, uint ki, uint kd, bool store = true)
        {
            return Execute(ZdtProtocol.SetPidEmm(_address, _link.ChecksumMode, store, kp, ki, kd), 0x4A);
        }

        /// <summary>X 固件：修改 PID 参数（0x4A 0xC3）。</summary>
        public ZdtActionResult SetPidX(uint trapezoidPositionKp, uint directPositionKp, uint speedKp, uint speedKi, bool store = true)
        {
            return Execute(ZdtProtocol.SetPidX(_address, _link.ChecksumMode, store, trapezoidPositionKp, directPositionKp, speedKp, speedKi), 0x4A);
        }

        /// <summary>修改位置到达窗口（0xD1 0x07），单位 0.1°。</summary>
        public ZdtActionResult SetPositionWindow(ushort windowTenthDegree, bool store = true)
        {
            return Execute(ZdtProtocol.SetPositionWindow(_address, _link.ChecksumMode, store, windowTenthDegree), 0xD1);
        }

        /// <summary>修改位置到达窗口（0xD1 0x07），单位 °（内部按 0.1° 发送）。</summary>
        public ZdtActionResult SetPositionWindowDegrees(double windowDegrees, bool store = true)
        {
            ushort value = ZdtProtocol.ClampUShort(Math.Abs(windowDegrees) * 10.0, 0, ushort.MaxValue);
            return SetPositionWindow(value, store);
        }

        /// <summary>修改掉电标志（0x50）。写 false 后，下一次掉电会把它恢复成 true。</summary>
        public ZdtActionResult SetPowerLossFlag(bool powerLost)
        {
            return Execute(ZdtProtocol.SetPowerLossFlag(_address, _link.ChecksumMode, powerLost), 0x50);
        }

        /// <summary>修改过热 / 过流保护阈值（0xD3 0x56）。</summary>
        public ZdtActionResult SetProtectionThresholds(ushort temperatureC, ushort currentMa, ushort timeMs, bool store = true)
        {
            return Execute(ZdtProtocol.SetProtectionThresholds(_address, _link.ChecksumMode, store, temperatureC, currentMa, timeMs), 0xD3);
        }

        /// <summary>修改心跳保护时间（0x68 0x38），单位 ms。0 表示关闭。</summary>
        public ZdtActionResult SetHeartbeat(uint timeoutMs, bool store = true)
        {
            return Execute(ZdtProtocol.SetHeartbeat(_address, _link.ChecksumMode, store, timeoutMs), 0x68);
        }

        /// <summary>修改积分限幅（Emm）/ 刚性系数（X）（0x4B 0x57）。</summary>
        public ZdtActionResult SetStiffness(uint value, bool store = true)
        {
            return Execute(ZdtProtocol.SetStiffness(_address, _link.ChecksumMode, store, value), 0x4B);
        }

        /// <summary>修改碰撞回零返回角度（0x5C 0xAC），单位 0.1°。0 表示按电流检测返回。</summary>
        public ZdtActionResult SetCollisionReturnAngle(ushort angleTenthDegree, bool store = true)
        {
            return Execute(ZdtProtocol.SetCollisionReturnAngle(_address, _link.ChecksumMode, store, angleTenthDegree), 0x5C);
        }

        /// <summary>修改碰撞回零返回角度（0x5C 0xAC），单位 °（内部按 0.1° 发送）。</summary>
        public ZdtActionResult SetCollisionReturnAngleDegrees(double angleDegrees, bool store = true)
        {
            ushort value = ZdtProtocol.ClampUShort(Math.Abs(angleDegrees) * 10.0, 0, ushort.MaxValue);
            return SetCollisionReturnAngle(value, store);
        }

        /// <summary>修改锁定参数等级（0xD6 0x4B）。</summary>
        public ZdtActionResult SetLockLevel(byte level, bool store = true)
        {
            if (level > 3) throw new ArgumentOutOfRangeException(nameof(level), "等级范围 0-3。");
            return Execute(ZdtProtocol.SetLockLevel(_address, _link.ChecksumMode, store, level), 0xD6);
        }

        /// <summary>Emm 固件：存储一组上电自动运行参数（0xF7 0x1C）。</summary>
        public ZdtActionResult SetPowerOnSpeedEmm(ZdtDirection direction, ushort rpm, byte acceleration, bool enableEnPinControl, bool store = true)
        {
            return Execute(ZdtProtocol.SetPowerOnSpeedEmm(_address, _link.ChecksumMode, store, direction, rpm, acceleration, enableEnPinControl), 0xF7);
        }

        /// <summary>X 固件：存储一组上电自动运行参数（0xF7 0x1C）。</summary>
        public ZdtActionResult SetPowerOnSpeedX(ZdtDirection direction, ushort accelerationRpmPerSecond, ushort speedTenthRpm, bool enableEnPinControl, bool store = true)
        {
            return Execute(ZdtProtocol.SetPowerOnSpeedX(_address, _link.ChecksumMode, store, direction, accelerationRpmPerSecond, speedTenthRpm, enableEnPinControl), 0xF7);
        }

        #endregion

        #region 定时返回

        /// <summary>
        /// 让电机按固定间隔主动返回指定参数（0x11 0x18），适合做实时曲线而不必轮询。
        /// 返回的数据会通过 FrameReceived 事件收到，格式和对应的读取命令一致。
        /// </summary>
        /// <param name="informationCode">要返回的功能码，例如 0x36=实时位置，0x35=转速，0x3A=状态。</param>
        /// <param name="intervalMs">间隔毫秒，0 表示停止。</param>
        public ZdtActionResult SetTimedReport(byte informationCode, ushort intervalMs)
        {
            return Execute(ZdtProtocol.TimedReport(_address, _link.ChecksumMode, informationCode, intervalMs), 0x11);
        }

        /// <summary>停止定时返回。</summary>
        public ZdtActionResult StopTimedReport(byte informationCode)
        {
            return SetTimedReport(informationCode, 0);
        }

        #endregion

        /// <summary>取消订阅串口事件。</summary>
        public void Dispose()
        {
            _link.FrameReceived -= OnLinkFrameReceived;
        }
    }
}
