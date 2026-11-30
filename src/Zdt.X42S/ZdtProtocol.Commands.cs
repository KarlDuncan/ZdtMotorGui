using System;
using System.Collections.Generic;

namespace Zdt.X42S
{
    // ============================================================================
    // 所有串口命令的组帧函数。参数含义和字节顺序完全按《ZDT_X42S 用户手册 V1.0.4》。
    // 注意：16 位 / 32 位数值都是“高字节在前”（大端），和手册示例一致。
    // ============================================================================

    public static partial class ZdtProtocol
    {
        #region 触发动作命令

        /// <summary>触发编码器校准（0x06 0x45）。电机将正转一圈再反转一圈。</summary>
        public static byte[] Calibrate(byte address, ZdtChecksumMode checksumMode)
        {
            return BuildFrame(address, 0x06, checksumMode, 0x45);
        }

        /// <summary>重启电机（0x08 0x97，X42S/Y42）。</summary>
        public static byte[] Restart(byte address, ZdtChecksumMode checksumMode)
        {
            return BuildFrame(address, 0x08, checksumMode, 0x97);
        }

        /// <summary>将当前位置角度清零（0x0A 0x6D）。</summary>
        public static byte[] ClearPosition(byte address, ZdtChecksumMode checksumMode)
        {
            return BuildFrame(address, 0x0A, checksumMode, 0x6D);
        }

        /// <summary>解除堵转 / 过热 / 过流保护（0x0E 0x52）。</summary>
        public static byte[] ReleaseProtection(byte address, ZdtChecksumMode checksumMode)
        {
            return BuildFrame(address, 0x0E, checksumMode, 0x52);
        }

        /// <summary>恢复出厂设置（0x0F 0x5F）。执行后需要重新上电并校准。</summary>
        public static byte[] FactoryReset(byte address, ZdtChecksumMode checksumMode)
        {
            return BuildFrame(address, 0x0F, checksumMode, 0x5F);
        }

        #endregion

        #region 运动控制命令

        /// <summary>电机使能控制（0xF3 0xAB）。</summary>
        /// <param name="enable">true=使能锁轴，false=失能松轴。</param>
        /// <param name="synchronized">true=先缓存命令，等 0xFF 0x66 同步执行。</param>
        public static byte[] Enable(byte address, ZdtChecksumMode checksumMode, bool enable, bool synchronized)
        {
            return BuildFrame(address, 0xF3, checksumMode,
                0xAB,
                enable ? (byte)0x01 : (byte)0x00,
                synchronized ? (byte)0x01 : (byte)0x00);
        }

        /// <summary>Emm 固件速度模式（0xF6）。</summary>
        /// <param name="rpm">速度，0-3000 RPM。</param>
        /// <param name="acceleration">加速度档位 0-255；0 表示直接启动。</param>
        public static byte[] SpeedEmm(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort rpm, byte acceleration, bool synchronized)
        {
            List<byte> data = new List<byte>(5);
            data.Add((byte)direction);
            WriteUInt16(data, rpm);
            data.Add(acceleration);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0xF6, checksumMode, data.ToArray());
        }

        /// <summary>X 固件速度模式（0xF6）。</summary>
        /// <param name="accelerationRpmPerSecond">加速度，0-65535 RPM/s。</param>
        /// <param name="speedTenthRpm">速度，单位 0.1RPM，例如 2000.0RPM 传 20000。</param>
        public static byte[] SpeedX(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort accelerationRpmPerSecond, ushort speedTenthRpm, bool synchronized)
        {
            List<byte> data = new List<byte>(6);
            data.Add((byte)direction);
            WriteUInt16(data, accelerationRpmPerSecond);
            WriteUInt16(data, speedTenthRpm);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0xF6, checksumMode, data.ToArray());
        }

        /// <summary>X 固件速度模式 + 最大电流限制（0xC6）。</summary>
        public static byte[] SpeedXWithCurrent(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort accelerationRpmPerSecond, ushort speedTenthRpm, bool synchronized, ushort maxCurrentMa)
        {
            List<byte> data = new List<byte>(8);
            data.Add((byte)direction);
            WriteUInt16(data, accelerationRpmPerSecond);
            WriteUInt16(data, speedTenthRpm);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, maxCurrentMa);
            return BuildFrame(address, 0xC6, checksumMode, data.ToArray());
        }

        /// <summary>X 固件力矩模式（0xF5）。</summary>
        /// <param name="slopeMaPerSecond">电流斜率，单位 mA/s。</param>
        /// <param name="currentMa">力矩电流，0-5000 mA。</param>
        public static byte[] TorqueX(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort slopeMaPerSecond, ushort currentMa, bool synchronized)
        {
            List<byte> data = new List<byte>(6);
            data.Add((byte)direction);
            WriteUInt16(data, slopeMaPerSecond);
            WriteUInt16(data, currentMa);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0xF5, checksumMode, data.ToArray());
        }

        /// <summary>X 固件力矩模式 + 最大速度限制（0xC5）。</summary>
        public static byte[] TorqueXWithSpeedLimit(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort slopeMaPerSecond, ushort currentMa, bool synchronized, ushort maxSpeedTenthRpm)
        {
            List<byte> data = new List<byte>(8);
            data.Add((byte)direction);
            WriteUInt16(data, slopeMaPerSecond);
            WriteUInt16(data, currentMa);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, maxSpeedTenthRpm);
            return BuildFrame(address, 0xC5, checksumMode, data.ToArray());
        }

        /// <summary>Emm 固件位置模式（0xFD），位置参数是脉冲数。</summary>
        public static byte[] PositionEmm(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort rpm, byte acceleration, uint pulses, ZdtMotionMode motionMode, bool synchronized)
        {
            List<byte> data = new List<byte>(10);
            data.Add((byte)direction);
            WriteUInt16(data, rpm);
            data.Add(acceleration);
            WriteUInt32(data, pulses);
            data.Add((byte)motionMode);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0xFD, checksumMode, data.ToArray());
        }

        /// <summary>X 固件直通限速位置模式（0xFB），位置单位 0.1°。</summary>
        public static byte[] PositionXDirect(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort speedTenthRpm, uint positionTenthDegree, ZdtMotionMode motionMode, bool synchronized)
        {
            List<byte> data = new List<byte>(9);
            data.Add((byte)direction);
            WriteUInt16(data, speedTenthRpm);
            WriteUInt32(data, positionTenthDegree);
            data.Add((byte)motionMode);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0xFB, checksumMode, data.ToArray());
        }

        /// <summary>X 固件直通限速位置模式 + 最大电流限制（0xCB）。</summary>
        public static byte[] PositionXDirectWithCurrent(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort speedTenthRpm, uint positionTenthDegree, ZdtMotionMode motionMode, bool synchronized, ushort maxCurrentMa)
        {
            List<byte> data = new List<byte>(11);
            data.Add((byte)direction);
            WriteUInt16(data, speedTenthRpm);
            WriteUInt32(data, positionTenthDegree);
            data.Add((byte)motionMode);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, maxCurrentMa);
            return BuildFrame(address, 0xCB, checksumMode, data.ToArray());
        }

        /// <summary>X 固件梯形曲线加减速位置模式（0xFD）。</summary>
        public static byte[] PositionXTrapezoid(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort accelerationRpmPerSecond, ushort decelerationRpmPerSecond, ushort maxSpeedTenthRpm, uint positionTenthDegree, ZdtMotionMode motionMode, bool synchronized)
        {
            List<byte> data = new List<byte>(13);
            data.Add((byte)direction);
            WriteUInt16(data, accelerationRpmPerSecond);
            WriteUInt16(data, decelerationRpmPerSecond);
            WriteUInt16(data, maxSpeedTenthRpm);
            WriteUInt32(data, positionTenthDegree);
            data.Add((byte)motionMode);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0xFD, checksumMode, data.ToArray());
        }

        /// <summary>X 固件梯形曲线加减速位置模式 + 最大电流限制（0xCD）。</summary>
        public static byte[] PositionXTrapezoidWithCurrent(byte address, ZdtChecksumMode checksumMode, ZdtDirection direction, ushort accelerationRpmPerSecond, ushort decelerationRpmPerSecond, ushort maxSpeedTenthRpm, uint positionTenthDegree, ZdtMotionMode motionMode, bool synchronized, ushort maxCurrentMa)
        {
            List<byte> data = new List<byte>(15);
            data.Add((byte)direction);
            WriteUInt16(data, accelerationRpmPerSecond);
            WriteUInt16(data, decelerationRpmPerSecond);
            WriteUInt16(data, maxSpeedTenthRpm);
            WriteUInt32(data, positionTenthDegree);
            data.Add((byte)motionMode);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, maxCurrentMa);
            return BuildFrame(address, 0xCD, checksumMode, data.ToArray());
        }

        /// <summary>Emm 快速位置模式：先设置一次速度和加速度（0xF1）。</summary>
        public static byte[] QuickPositionEmmSet(byte address, ZdtChecksumMode checksumMode, ushort rpm, byte acceleration, ZdtMotionMode motionMode, bool synchronized)
        {
            List<byte> data = new List<byte>(5);
            WriteUInt16(data, rpm);
            data.Add(acceleration);
            data.Add((byte)motionMode);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0xF1, checksumMode, data.ToArray());
        }

        /// <summary>Emm 快速位置模式：发送有符号脉冲数（0xFC）。</summary>
        public static byte[] QuickPositionEmmMove(byte address, ZdtChecksumMode checksumMode, int pulses)
        {
            List<byte> data = new List<byte>(4);
            WriteUInt32(data, (uint)pulses);
            return BuildFrame(address, 0xFC, checksumMode, data.ToArray());
        }

        /// <summary>X 快速梯形位置模式：先设置一次运动参数（0xF1）。</summary>
        public static byte[] QuickPositionXSet(byte address, ZdtChecksumMode checksumMode, ushort accelerationRpmPerSecond, ushort decelerationRpmPerSecond, ushort maxSpeedTenthRpm, ZdtMotionMode motionMode, bool synchronized, ushort maxCurrentMa)
        {
            List<byte> data = new List<byte>(10);
            WriteUInt16(data, accelerationRpmPerSecond);
            WriteUInt16(data, decelerationRpmPerSecond);
            WriteUInt16(data, maxSpeedTenthRpm);
            data.Add((byte)motionMode);
            data.Add(synchronized ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, maxCurrentMa);
            return BuildFrame(address, 0xF1, checksumMode, data.ToArray());
        }

        /// <summary>X 快速梯形位置模式：发送有符号位置角度，单位 0.1°（0xFC）。</summary>
        public static byte[] QuickPositionXMove(byte address, ZdtChecksumMode checksumMode, int positionTenthDegree)
        {
            List<byte> data = new List<byte>(4);
            WriteUInt32(data, (uint)positionTenthDegree);
            return BuildFrame(address, 0xFC, checksumMode, data.ToArray());
        }

        /// <summary>立即停止（0xFE 0x98）。</summary>
        public static byte[] Stop(byte address, ZdtChecksumMode checksumMode, bool synchronized)
        {
            return BuildFrame(address, 0xFE, checksumMode, 0x98, synchronized ? (byte)0x01 : (byte)0x00);
        }

        /// <summary>触发多机同步运动（0xFF 0x66）。通常用广播地址 0x00 发送。</summary>
        public static byte[] TriggerSyncMotion(byte address, ZdtChecksumMode checksumMode)
        {
            return BuildFrame(address, 0xFF, checksumMode, 0x66);
        }

        #endregion

        #region 原点回零命令

        /// <summary>设置单圈回零的零点位置（0x93 0x88）。</summary>
        public static byte[] SetHomingZero(byte address, ZdtChecksumMode checksumMode, bool store)
        {
            return BuildFrame(address, 0x93, checksumMode, 0x88, store ? (byte)0x01 : (byte)0x00);
        }

        /// <summary>触发回零（0x9A）。</summary>
        public static byte[] Home(byte address, ZdtChecksumMode checksumMode, ZdtHomingMode mode, bool synchronized)
        {
            return BuildFrame(address, 0x9A, checksumMode, (byte)mode, synchronized ? (byte)0x01 : (byte)0x00);
        }

        /// <summary>强制中断并退出回零（0x9C 0x48）。</summary>
        public static byte[] AbortHoming(byte address, ZdtChecksumMode checksumMode)
        {
            return BuildFrame(address, 0x9C, checksumMode, 0x48);
        }

        /// <summary>修改回零参数（0x4C 0xAE）。</summary>
        public static byte[] SetHomingParameters(byte address, ZdtChecksumMode checksumMode, bool store, ZdtHomingParameters parameters)
        {
            if (parameters == null) throw new ArgumentNullException(nameof(parameters));

            List<byte> data = new List<byte>(17);
            data.Add(0xAE);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            data.Add((byte)parameters.Mode);
            data.Add((byte)parameters.Direction);
            WriteUInt16(data, parameters.SpeedRpm);
            WriteUInt32(data, parameters.TimeoutMs);
            WriteUInt16(data, parameters.CollisionSpeedRpm);
            WriteUInt16(data, parameters.CollisionCurrentMa);
            WriteUInt16(data, parameters.CollisionTimeMs);
            data.Add(parameters.PowerOnAutoHome ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0x4C, checksumMode, data.ToArray());
        }

        #endregion

        #region 读取命令

        /// <summary>通用读取命令组帧：[地址][功能码][附加参数...][校验]。</summary>
        public static byte[] Read(byte address, ZdtChecksumMode checksumMode, byte functionCode, params byte[] parameters)
        {
            return BuildFrame(address, functionCode, checksumMode, parameters);
        }

        /// <summary>定时返回信息命令（0x11 0x18）：让电机每隔 intervalMs 自动返回一次指定信息。</summary>
        /// <param name="informationCode">要定时返回的读取命令功能码，例如 0x36=实时位置，0x3A=状态。</param>
        /// <param name="intervalMs">间隔毫秒，0 表示停止返回。</param>
        public static byte[] TimedReport(byte address, ZdtChecksumMode checksumMode, byte informationCode, ushort intervalMs)
        {
            List<byte> data = new List<byte>(4);
            data.Add(0x18);
            data.Add(informationCode);
            WriteUInt16(data, intervalMs);
            return BuildFrame(address, 0x11, checksumMode, data.ToArray());
        }

        /// <summary>广播读取电机地址（0x00 0x15）。总线上只能接一个电机时使用。</summary>
        public static byte[] ReadBroadcastAddress(ZdtChecksumMode checksumMode)
        {
            return BuildFrame(BroadcastAddress, 0x15, checksumMode);
        }

        #endregion

        #region 修改驱动参数命令

        /// <summary>修改电机 ID / 地址（0xAE 0x4B）。</summary>
        public static byte[] SetAddress(byte address, ZdtChecksumMode checksumMode, bool store, byte newAddress)
        {
            return BuildFrame(address, 0xAE, checksumMode, 0x4B, store ? (byte)0x01 : (byte)0x00, newAddress);
        }

        /// <summary>修改细分（0x84 0x8A）。细分 1-255，256 用 0 表示。</summary>
        public static byte[] SetMicrostep(byte address, ZdtChecksumMode checksumMode, bool store, int microstep)
        {
            if (microstep < 1 || microstep > 256) throw new ArgumentOutOfRangeException(nameof(microstep), "细分范围 1-256。");
            byte value = microstep == 256 ? (byte)0x00 : (byte)microstep;
            return BuildFrame(address, 0x84, checksumMode, 0x8A, store ? (byte)0x01 : (byte)0x00, value);
        }

        /// <summary>修改掉电标志（0x50）：写 0 后可用来判断是否发生过掉电。</summary>
        public static byte[] SetPowerLossFlag(byte address, ZdtChecksumMode checksumMode, bool powerLost)
        {
            return BuildFrame(address, 0x50, checksumMode, powerLost ? (byte)0x01 : (byte)0x00);
        }

        /// <summary>修改电机类型（0xD7 0x35）：25=0.9°，50=1.8°。</summary>
        public static byte[] SetMotorType(byte address, ZdtChecksumMode checksumMode, bool store, bool is09DegreeMotor)
        {
            return BuildFrame(address, 0xD7, checksumMode, 0x35, store ? (byte)0x01 : (byte)0x00, is09DegreeMotor ? (byte)25 : (byte)50);
        }

        /// <summary>修改固件类型（0xD5 0x69）：0=X，1=Emm，2=Emm 狂暴模式。</summary>
        public static byte[] SetFirmwareType(byte address, ZdtChecksumMode checksumMode, bool store, ZdtFirmwareType firmwareType)
        {
            return BuildFrame(address, 0xD5, checksumMode, 0x69, store ? (byte)0x01 : (byte)0x00, (byte)firmwareType);
        }

        /// <summary>修改开环 / 闭环控制模式（0x46 0xA6）。</summary>
        public static byte[] SetControlMode(byte address, ZdtChecksumMode checksumMode, bool store, ZdtControlMode controlMode)
        {
            return BuildFrame(address, 0x46, checksumMode, 0xA6, store ? (byte)0x01 : (byte)0x00, (byte)controlMode);
        }

        /// <summary>修改电机运动正方向（0xD4 0x60）。</summary>
        public static byte[] SetMotorDirection(byte address, ZdtChecksumMode checksumMode, bool store, ZdtDirection positiveDirection)
        {
            return BuildFrame(address, 0xD4, checksumMode, 0x60, store ? (byte)0x01 : (byte)0x00, (byte)positiveDirection);
        }

        /// <summary>锁定 / 解锁按键（0xD0 0xB3）。</summary>
        public static byte[] SetKeyLock(byte address, ZdtChecksumMode checksumMode, bool store, bool locked)
        {
            return BuildFrame(address, 0xD0, checksumMode, 0xB3, store ? (byte)0x01 : (byte)0x00, locked ? (byte)0x01 : (byte)0x00);
        }

        /// <summary>修改命令速度值是否缩小 10 倍输入（Emm 固件，0x4F 0x71）。</summary>
        public static byte[] SetSpeedInputScale10x(byte address, ZdtChecksumMode checksumMode, bool store, bool enabled)
        {
            return BuildFrame(address, 0x4F, checksumMode, 0x71, store ? (byte)0x01 : (byte)0x00, enabled ? (byte)0x01 : (byte)0x00);
        }

        /// <summary>修改命令位置角度是否继续缩小 10 倍输入（X 固件，0x4F 0x71）。</summary>
        public static byte[] SetPositionInputScale10x(byte address, ZdtChecksumMode checksumMode, bool store, bool enabled)
        {
            return BuildFrame(address, 0x4F, checksumMode, 0x71, store ? (byte)0x01 : (byte)0x00, enabled ? (byte)0x01 : (byte)0x00);
        }

        /// <summary>修改开环模式工作电流（0x44 0x33），单位 mA。</summary>
        public static byte[] SetOpenLoopCurrent(byte address, ZdtChecksumMode checksumMode, bool store, ushort currentMa)
        {
            List<byte> data = new List<byte>(4);
            data.Add(0x33);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, currentMa);
            return BuildFrame(address, 0x44, checksumMode, data.ToArray());
        }

        /// <summary>修改闭环模式最大电流（0x45 0x66），单位 mA。</summary>
        public static byte[] SetClosedLoopCurrent(byte address, ZdtChecksumMode checksumMode, bool store, ushort currentMa)
        {
            List<byte> data = new List<byte>(4);
            data.Add(0x66);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, currentMa);
            return BuildFrame(address, 0x45, checksumMode, data.ToArray());
        }

        /// <summary>修改 Emm 固件 PID 参数（0x4A 0xC3）。</summary>
        public static byte[] SetPidEmm(byte address, ZdtChecksumMode checksumMode, bool store, uint kp, uint ki, uint kd)
        {
            List<byte> data = new List<byte>(14);
            data.Add(0xC3);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            WriteUInt32(data, kp);
            WriteUInt32(data, ki);
            WriteUInt32(data, kd);
            return BuildFrame(address, 0x4A, checksumMode, data.ToArray());
        }

        /// <summary>修改 X 固件 PID 参数（0x4A 0xC3）。</summary>
        public static byte[] SetPidX(byte address, ZdtChecksumMode checksumMode, bool store, uint trapezoidPositionKp, uint directPositionKp, uint speedKp, uint speedKi)
        {
            List<byte> data = new List<byte>(18);
            data.Add(0xC3);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            WriteUInt32(data, trapezoidPositionKp);
            WriteUInt32(data, directPositionKp);
            WriteUInt32(data, speedKp);
            WriteUInt32(data, speedKi);
            return BuildFrame(address, 0x4A, checksumMode, data.ToArray());
        }

        /// <summary>修改位置到达窗口（0xD1 0x07），单位 0.1°，默认 8（0.8°）。</summary>
        public static byte[] SetPositionWindow(byte address, ZdtChecksumMode checksumMode, bool store, ushort windowTenthDegree)
        {
            List<byte> data = new List<byte>(4);
            data.Add(0x07);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, windowTenthDegree);
            return BuildFrame(address, 0xD1, checksumMode, data.ToArray());
        }

        /// <summary>修改过热 / 过流保护检测阈值（0xD3 0x56）。</summary>
        public static byte[] SetProtectionThresholds(byte address, ZdtChecksumMode checksumMode, bool store, ushort temperatureC, ushort currentMa, ushort timeMs)
        {
            List<byte> data = new List<byte>(9);
            data.Add(0x56);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, temperatureC);
            WriteUInt16(data, currentMa);
            WriteUInt16(data, timeMs);
            return BuildFrame(address, 0xD3, checksumMode, data.ToArray());
        }

        /// <summary>修改心跳保护时间（0x68 0x38），单位 ms。0 表示关闭。</summary>
        public static byte[] SetHeartbeat(byte address, ZdtChecksumMode checksumMode, bool store, uint timeoutMs)
        {
            List<byte> data = new List<byte>(6);
            data.Add(0x38);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            WriteUInt32(data, timeoutMs);
            return BuildFrame(address, 0x68, checksumMode, data.ToArray());
        }

        /// <summary>修改积分限幅（Emm）/ 刚性系数（X）（0x4B 0x57）。</summary>
        public static byte[] SetStiffness(byte address, ZdtChecksumMode checksumMode, bool store, uint value)
        {
            List<byte> data = new List<byte>(6);
            data.Add(0x57);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            WriteUInt32(data, value);
            return BuildFrame(address, 0x4B, checksumMode, data.ToArray());
        }

        /// <summary>修改碰撞回零返回角度（0x5C 0xAC），单位 0.1°。</summary>
        public static byte[] SetCollisionReturnAngle(byte address, ZdtChecksumMode checksumMode, bool store, ushort angleTenthDegree)
        {
            List<byte> data = new List<byte>(4);
            data.Add(0xAC);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            WriteUInt16(data, angleTenthDegree);
            return BuildFrame(address, 0x5C, checksumMode, data.ToArray());
        }

        /// <summary>修改锁定参数等级（0xD6 0x4B）：0=解锁，1=限制通讯参数，2/3=限制全部参数。</summary>
        public static byte[] SetLockLevel(byte address, ZdtChecksumMode checksumMode, bool store, byte level)
        {
            return BuildFrame(address, 0xD6, checksumMode, 0x4B, store ? (byte)0x01 : (byte)0x00, level);
        }

        /// <summary>存储一组上电自动运行参数（Emm 固件，0xF7 0x1C）。</summary>
        public static byte[] SetPowerOnSpeedEmm(byte address, ZdtChecksumMode checksumMode, bool store, ZdtDirection direction, ushort rpm, byte acceleration, bool enableEnPinControl)
        {
            List<byte> data = new List<byte>(7);
            data.Add(0x1C);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            data.Add((byte)direction);
            WriteUInt16(data, rpm);
            data.Add(acceleration);
            data.Add(enableEnPinControl ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0xF7, checksumMode, data.ToArray());
        }

        /// <summary>存储一组上电自动运行参数（X 固件，0xF7 0x1C）。</summary>
        public static byte[] SetPowerOnSpeedX(byte address, ZdtChecksumMode checksumMode, bool store, ZdtDirection direction, ushort accelerationRpmPerSecond, ushort speedTenthRpm, bool enableEnPinControl)
        {
            List<byte> data = new List<byte>(8);
            data.Add(0x1C);
            data.Add(store ? (byte)0x01 : (byte)0x00);
            data.Add((byte)direction);
            WriteUInt16(data, accelerationRpmPerSecond);
            WriteUInt16(data, speedTenthRpm);
            data.Add(enableEnPinControl ? (byte)0x01 : (byte)0x00);
            return BuildFrame(address, 0xF7, checksumMode, data.ToArray());
        }

        #endregion

        #region 多电机命令

        /// <summary>
        /// 组装多电机命令（0xAA）。一次性把多条命令发给总线上不同地址的电机。
        /// 帧格式：[00][AA][总长度 2 字节][命令1][命令2]...[校验]。
        /// 注意：Modbus 模式不支持该命令；本库只实现串口自由协议。
        /// </summary>
        public static byte[] MultiMotor(ZdtChecksumMode checksumMode, params byte[][] commands)
        {
            if (commands == null || commands.Length == 0)
            {
                throw new ArgumentException("至少需要一条子命令。", nameof(commands));
            }

            int contentLength = 0;
            for (int i = 0; i < commands.Length; i++)
            {
                if (commands[i] == null || commands[i].Length == 0)
                {
                    throw new ArgumentException("子命令不能为空。", nameof(commands));
                }
                contentLength += commands[i].Length;
            }

            int totalLength = 5 + contentLength;
            if (totalLength > ushort.MaxValue)
            {
                throw new ArgumentException("多电机命令太长。", nameof(commands));
            }

            List<byte> data = new List<byte>(2 + contentLength);
            WriteUInt16(data, (ushort)totalLength);
            for (int i = 0; i < commands.Length; i++)
            {
                data.AddRange(commands[i]);
            }
            return BuildFrame(BroadcastAddress, 0xAA, checksumMode, data.ToArray());
        }

        #endregion
    }
}
