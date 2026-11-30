using System;
using System.Collections.Generic;

namespace Zdt.X42S
{
    public static partial class ZdtProtocol
    {
        // ========================================================================
        // 串口接收到的字节是连续的，没有帧头帧尾。本解析器根据“功能码 + 固定长度”
        // 或“总线空闲”来判断一帧在哪里结束，再用校验字节确认。
        // ========================================================================

        /// <summary>
        /// 尝试从缓冲区头部解析出一帧。
        /// </summary>
        /// <param name="buffer">接收缓冲区。</param>
        /// <param name="lineIdle">总线是否已经空闲（超过设定时间没有新字节），用于解析长度不固定的命令。</param>
        /// <param name="checksumMode">校验方式。</param>
        /// <param name="frame">解析出的帧。</param>
        /// <param name="consumed">从缓冲区头部消耗的字节数。</param>
        /// <returns>解析成功返回 true。</returns>
        public static bool TryParseFrame(byte[] buffer, bool lineIdle, ZdtChecksumMode checksumMode, out ZdtFrame frame, out int consumed)
        {
            frame = null;
            consumed = 0;

            if (buffer == null || buffer.Length < 3)
            {
                return false;
            }

            byte code = buffer[1];

            // 控制类命令：先按“4 字节状态应答”解析（0x02/0x12/0xE2/0xEE/0x9F）。
            if (IsWriteFunctionCode(code))
            {
                if (TryTakeFrame(buffer, 4, checksumMode, out frame, out consumed))
                {
                    return true;
                }

                // 定时返回命令 0x11 的确认应答可能是 3 字节：地址 + 11 + 校验。
                if (code == 0x11 && TryTakeFrame(buffer, 3, checksumMode, out frame, out consumed))
                {
                    return true;
                }

                if (lineIdle && IsKnownFunctionCode(code) && TryTakeFrame(buffer, buffer.Length, checksumMode, out frame, out consumed))
                {
                    return true;
                }

                return false;
            }

            // 读取类命令：按已知返回长度解析。
            int[] lengths = GetReadResponseLengths(code, buffer, 0);
            for (int i = 0; i < lengths.Length; i++)
            {
                if (TryTakeFrame(buffer, lengths[i], checksumMode, out frame, out consumed))
                {
                    return true;
                }
            }

            // 读命令也可能返回 0xE2/0xEE 错误帧（4 字节）。
            if (IsStatusByte(buffer[2]) && TryTakeFrame(buffer, 4, checksumMode, out frame, out consumed))
            {
                return true;
            }

            // 未知命令或长度不固定的命令：等总线空闲后把当前缓冲区当作一帧。
            // 只接受已知功能码，避免串口噪声恰好以 0x6B 结尾时被误判成一帧。
            if (lineIdle && IsKnownFunctionCode(code) && TryTakeFrame(buffer, buffer.Length, checksumMode, out frame, out consumed))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// 在接收缓冲区里从后往前找一帧与指定地址/功能码匹配的完整应答。
        ///
        /// 用途：部分 USB 转 485 适配器会把主机发送的请求原样回显，缓冲区头部
        /// 就是“请求回显”，真正的应答在后面。按缓冲区头部解析会把回显和应答
        /// 当成一帧（0x42/0x43 的“总字节数”字段会读成回显的校验字节 0x6B），
        /// 所以等待总线安静后，从后往前找最后一帧。
        ///
        /// 返回的 consumed 是“应丢弃到该帧末尾”的字节数，包含回显和噪声。
        /// </summary>
        public static bool TryParseLastResponse(byte[] buffer, ZdtChecksumMode checksumMode, byte address, byte functionCode, out ZdtFrame frame, out int consumed)
        {
            frame = null;
            consumed = 0;
            if (buffer == null || buffer.Length < 3)
            {
                return false;
            }

            // 1) 已知固定长度或长度字节可信时，从后往前找
            for (int start = buffer.Length - 3; start >= 0; start--)
            {
                if (buffer[start + 1] != functionCode) continue;
                if (address != BroadcastAddress && buffer[start] != address) continue;

                if (IsWriteFunctionCode(functionCode))
                {
                    if (TryMakeFrame(buffer, start, 4, checksumMode, out frame))
                    {
                        consumed = start + 4;
                        return true;
                    }
                    if (functionCode == 0x11 && TryMakeFrame(buffer, start, 3, checksumMode, out frame))
                    {
                        consumed = start + 3;
                        return true;
                    }
                    continue;
                }

                int[] lengths = GetReadResponseLengths(functionCode, buffer, start);
                for (int i = 0; i < lengths.Length; i++)
                {
                    int length = lengths[i];
                    if (length < 3 || start + length > buffer.Length) continue;
                    if (TryMakeFrame(buffer, start, length, checksumMode, out frame))
                    {
                        consumed = start + length;
                        return true;
                    }
                }
            }

            // 2) 0x42/0x43 这类变长帧：个别固件的“总字节数”字段并不等于整帧长度。
            //    从最后一个校验字节往前试，按“无回显 / 4 字节回显 / 3 字节回显”
            //    三种情况确定应答起点，避免把回显也算进数据区。
            if (functionCode == 0x42 || functionCode == 0x43)
            {
                byte auxiliary = functionCode == 0x42 ? (byte)0x6C : (byte)0x7A;
                for (int end = buffer.Length - 1; end >= 2; end--)
                {
                    if (checksumMode == ZdtChecksumMode.Fixed6B && buffer[end] != FixedChecksum) continue;

                    bool echo4 = buffer.Length >= 4
                        && buffer[0] == address
                        && buffer[1] == functionCode
                        && buffer[2] == auxiliary
                        && IsChecksumValid(buffer, 0, 4, checksumMode);
                    bool echo3 = !echo4 && buffer.Length >= 5
                        && buffer[0] == address
                        && buffer[1] == functionCode
                        && buffer[2] == auxiliary
                        && buffer[3] == address
                        && buffer[4] == functionCode;

                    int start = echo4 ? 4 : (echo3 ? 3 : 0);
                    int length = end - start + 1;
                    if (length < 10 || length > 200 || start + 1 >= buffer.Length) continue;
                    if (buffer[start] != address || buffer[start + 1] != functionCode) continue;
                    if (!IsChecksumValid(buffer, start, length, checksumMode)) continue;

                    frame = new ZdtFrame(CopyAt(buffer, start, length));
                    consumed = end + 1;
                    return true;
                }
            }

            return false;
        }

        private static bool TryMakeFrame(byte[] buffer, int start, int length, ZdtChecksumMode checksumMode, out ZdtFrame frame)
        {
            frame = null;
            if (length < 3 || start < 0 || start + length > buffer.Length)
            {
                return false;
            }
            if (!IsChecksumValid(buffer, start, length, checksumMode))
            {
                return false;
            }
            frame = new ZdtFrame(CopyAt(buffer, start, length));
            return true;
        }

        private static byte[] CopyAt(byte[] buffer, int start, int length)
        {
            byte[] raw = new byte[length];
            Array.Copy(buffer, start, raw, 0, length);
            return raw;
        }

        private static bool IsKnownFunctionCode(byte code)
        {
            if (IsWriteFunctionCode(code))
            {
                return true;
            }

            switch (code)
            {
                case 0x13:
                case 0x15:
                case 0x16:
                case 0x1A:
                case 0x1F:
                case 0x20:
                case 0x21:
                case 0x22:
                case 0x23:
                case 0x24:
                case 0x26:
                case 0x27:
                case 0x31:
                case 0x32:
                case 0x33:
                case 0x34:
                case 0x35:
                case 0x36:
                case 0x37:
                case 0x38:
                case 0x39:
                case 0x3A:
                case 0x3B:
                case 0x3C:
                case 0x3D:
                case 0x3F:
                case 0x41:
                case 0x42:
                case 0x43:
                case 0x49:
                    return true;
                default:
                    return false;
            }
        }

        private static bool TryTakeFrame(byte[] buffer, int length, ZdtChecksumMode checksumMode, out ZdtFrame frame, out int consumed)
        {
            frame = null;
            consumed = 0;
            if (length < 3 || length > buffer.Length)
            {
                return false;
            }

            if (!IsChecksumValid(buffer, length, checksumMode))
            {
                return false;
            }

            byte[] raw = new byte[length];
            Array.Copy(buffer, 0, raw, 0, length);
            frame = new ZdtFrame(raw);
            consumed = length;
            return true;
        }

        private static bool IsStatusByte(byte value)
        {
            return value == ZdtStatusByte.Ack
                || value == ZdtStatusByte.AlreadyAtOrigin
                || value == ZdtStatusByte.ParameterError
                || value == ZdtStatusByte.FormatError
                || value == ZdtStatusByte.Completed;
        }

        /// <summary>这些功能码的应答只有状态字节，长度固定 4（除了 0x11 的 3 字节应答）。</summary>
        private static bool IsWriteFunctionCode(byte code)
        {
            switch (code)
            {
                case 0x06: // 触发校准
                case 0x08: // 重启
                case 0x0A: // 位置清零
                case 0x0E: // 解除保护
                case 0x0F: // 恢复出厂
                case 0x11: // 定时返回
                case 0x44: // 开环电流
                case 0x45: // 闭环电流
                case 0x46: // 控制模式
                case 0x48: // 修改驱动配置
                case 0x4A: // PID
                case 0x4B: // 刚度/积分限幅
                case 0x4C: // 回零参数
                case 0x4F: // 缩小 10 倍输入
                case 0x50: // 掉电标志
                case 0x5C: // 碰撞回零返回角度
                case 0x68: // 心跳保护
                case 0x84: // 细分
                case 0x93: // 设置回零零点
                case 0x9A: // 触发回零
                case 0x9C: // 中断回零
                case 0xAA: // 多电机命令
                case 0xAE: // 修改地址
                case 0xC5: // X 力矩限速
                case 0xC6: // X 速度限流
                case 0xCB: // X 直通位置限流
                case 0xCD: // X 梯形位置限流
                case 0xD0: // 锁定按键
                case 0xD1: // 位置到达窗口
                case 0xD3: // 过流过温阈值
                case 0xD4: // 运动正方向
                case 0xD5: // 固件类型
                case 0xD6: // 锁定参数等级
                case 0xD7: // 电机类型
                case 0xD9: // DMX512 参数
                case 0xF3: // 使能
                case 0xF5: // X 力矩
                case 0xF6: // 速度模式
                case 0xF7: // 上电自动运行
                case 0xFB: // X 直通位置
                case 0xFC: // 快速位置
                case 0xFD: // 位置模式
                case 0xFE: // 立即停止
                case 0xFF: // 多机同步
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>读取类命令的返回帧总长度（包含地址、功能码、数据和校验）。</summary>
        private static int[] GetReadResponseLengths(byte code, byte[] buffer, int start)
        {
            switch (code)
            {
                case 0x15: // 广播读地址
                case 0x1A: // 选项参数
                case 0x3A: // 电机状态
                case 0x3B: // 回零状态
                case 0x3D: // IO 电平
                    return new[] { 4 };

                case 0x24: // 总线电压
                case 0x26: // 总线电流
                case 0x27: // 相电流
                case 0x31: // 编码器值
                case 0x38: // 电池电压
                case 0x39: // 温度
                case 0x3C: // 回零 + 电机状态
                case 0x3F: // 碰撞回零返回角度
                case 0x41: // 位置到达窗口
                    return new[] { 5 };

                case 0x35: // 实时转速（符号 + 2 字节）
                    return new[] { 6 };

                case 0x1F: // 固件/硬件版本
                case 0x20: // 相电阻/相电感
                case 0x16: // 心跳保护时间
                case 0x23: // 刚度/积分限幅
                    return new[] { 7 };

                case 0x32: // 输入脉冲数
                case 0x33: // 目标位置
                case 0x34: // 实时设定目标位置
                case 0x36: // 实时位置
                case 0x37: // 位置误差
                    return new[] { 8 };

                case 0x13: // 过温/过流阈值（3 个 16 位）
                    return new[] { 9 };

                case 0x21: // PID：Emm 为 3 个 32 位，X 为 4 个 32 位
                    return new[] { 15, 19 };

                case 0x49: // DMX512 参数
                    return new[] { 17 };

                case 0x22: // 回零参数
                    return new[] { 18 };

                case 0x42: // 驱动配置参数：帧长度由第 3 字节（总字节数）给出
                case 0x43: // 系统状态参数：同上
                    if (buffer != null && start >= 0 && start + 3 <= buffer.Length && buffer[start + 2] >= 4)
                    {
                        return new[] { (int)buffer[start + 2] };
                    }
                    return new int[0];

                default:
                    return new int[0];
            }
        }
    }
}
