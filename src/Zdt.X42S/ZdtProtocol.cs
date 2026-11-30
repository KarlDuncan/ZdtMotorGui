using System;
using System.Collections.Generic;
using System.Text;

namespace Zdt.X42S
{
    // ============================================================================
    // 串口自由协议的核心：组帧、校验、拆帧、单位换算。
    //
    // 主机发送： [地址] [功能码] [命令数据...] [校验]
    // 电机返回： [地址] [功能码] [返回数据...] [校验]
    //
    // 校验默认固定为 0x6B；也可以在驱动器菜单 Checksum 中改成 XOR 或 CRC-8。
    // 本库只实现串口 TTL / RS232 / RS485 的自由协议，不包含 CAN 和 Modbus。
    // ============================================================================

    /// <summary>ZDT 串口自由协议的组帧、校验和解析工具。一般由 <see cref="ZdtMotor"/> 内部调用。</summary>
    public static partial class ZdtProtocol
    {
        /// <summary>固定校验字节（出厂默认）。</summary>
        public const byte FixedChecksum = 0x6B;

        /// <summary>广播地址：所有电机都会执行，但只有地址 1 的电机可能回复。</summary>
        public const byte BroadcastAddress = 0x00;

        /// <summary>按校验方式计算校验字节。传入的数组不包含校验字节。</summary>
        public static byte ComputeChecksum(byte[] frameWithoutChecksum, ZdtChecksumMode mode)
        {
            if (frameWithoutChecksum == null || frameWithoutChecksum.Length == 0)
            {
                return FixedChecksum;
            }

            switch (mode)
            {
                case ZdtChecksumMode.Xor:
                    {
                        byte value = 0;
                        for (int i = 0; i < frameWithoutChecksum.Length; i++)
                        {
                            value ^= frameWithoutChecksum[i];
                        }
                        return value;
                    }

                case ZdtChecksumMode.Crc8:
                    return ComputeCrc8(frameWithoutChecksum, 0, frameWithoutChecksum.Length);

                default:
                    return FixedChecksum;
            }
        }

        /// <summary>用 CRC-8 查表法计算校验值。算法和查找表来自用户手册附录 7.1。</summary>
        public static byte ComputeCrc8(byte[] buffer, int offset, int count)
        {
            if (buffer == null || count <= 0)
            {
                return 0;
            }

            byte crc = buffer[offset];
            for (int i = 1; i < count; i++)
            {
                crc = Crc8Table[crc ^ buffer[offset + i]];
            }
            return crc;
        }

        /// <summary>校验一段完整帧（最后一个字节是校验字节）。</summary>
        public static bool IsChecksumValid(byte[] frame, int length, ZdtChecksumMode mode)
        {
            return IsChecksumValid(frame, 0, length, mode);
        }

        /// <summary>
        /// 校验 buffer 中从 offset 开始、总长 length 的一帧（最后一个字节是校验字节）。
        /// 用于接收缓冲区里混有适配器回显或噪声时，从任意起点检查一帧。
        /// </summary>
        public static bool IsChecksumValid(byte[] buffer, int offset, int length, ZdtChecksumMode mode)
        {
            if (buffer == null || length < 3 || offset < 0 || offset + length > buffer.Length)
            {
                return false;
            }

            int last = offset + length - 1;
            if (mode == ZdtChecksumMode.Fixed6B)
            {
                return buffer[last] == FixedChecksum;
            }

            byte expected;
            if (mode == ZdtChecksumMode.Xor)
            {
                byte value = 0;
                for (int i = offset; i < last; i++)
                {
                    value ^= buffer[i];
                }
                expected = value;
            }
            else
            {
                expected = ComputeCrc8(buffer, offset, length - 1);
            }

            return buffer[last] == expected;
        }

        /// <summary>组一帧命令：[地址][功能码][数据...][校验]。</summary>
        public static byte[] BuildFrame(byte address, byte functionCode, ZdtChecksumMode checksumMode, params byte[] data)
        {
            int dataLength = data == null ? 0 : data.Length;
            byte[] frame = new byte[3 + dataLength];
            frame[0] = address;
            frame[1] = functionCode;
            if (dataLength > 0)
            {
                Array.Copy(data, 0, frame, 2, dataLength);
            }
            frame[frame.Length - 1] = ComputeChecksum(frame, frame.Length - 1, checksumMode);
            return frame;
        }

        private static byte ComputeChecksum(byte[] frame, int lengthWithoutChecksum, ZdtChecksumMode mode)
        {
            if (mode == ZdtChecksumMode.Fixed6B)
            {
                return FixedChecksum;
            }

            byte[] temp = new byte[lengthWithoutChecksum];
            Array.Copy(frame, 0, temp, 0, lengthWithoutChecksum);
            return ComputeChecksum(temp, mode);
        }

        /// <summary>把字节数组转成 "01 F6 01 05 DC 6B" 这种十六进制字符串，方便日志显示。</summary>
        public static string ToHexString(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(data.Length * 3);
            for (int i = 0; i < data.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(' ');
                }
                builder.Append(data[i].ToString("X2"));
            }
            return builder.ToString();
        }

        /// <summary>把十六进制字符串（可带空格）转成字节数组，例如 "01 F6 01 05 DC 6B"。</summary>
        public static byte[] ParseHexString(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return new byte[0];
            }

            string[] parts = text.Split(new[] { ' ', '\t', '\r', '\n', '-', ':', ',' }, StringSplitOptions.RemoveEmptyEntries);
            List<byte> result = new List<byte>(parts.Length);
            foreach (string part in parts)
            {
                string value = part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? part.Substring(2) : part;
                result.Add(Convert.ToByte(value, 16));
            }
            return result.ToArray();
        }

        internal static void WriteUInt16(List<byte> list, ushort value)
        {
            list.Add((byte)(value >> 8));
            list.Add((byte)(value & 0xFF));
        }

        internal static void WriteUInt32(List<byte> list, uint value)
        {
            list.Add((byte)((value >> 24) & 0xFF));
            list.Add((byte)((value >> 16) & 0xFF));
            list.Add((byte)((value >> 8) & 0xFF));
            list.Add((byte)(value & 0xFF));
        }

        internal static ushort ReadUInt16(byte[] data, int offset)
        {
            return (ushort)((data[offset] << 8) | data[offset + 1]);
        }

        internal static uint ReadUInt32(byte[] data, int offset)
        {
            return ((uint)data[offset] << 24)
                 | ((uint)data[offset + 1] << 16)
                 | ((uint)data[offset + 2] << 8)
                 | data[offset + 3];
        }

        internal static ushort ClampToUInt16(double value)
        {
            if (value <= 0) return 0;
            if (value >= ushort.MaxValue) return ushort.MaxValue;
            return (ushort)Math.Round(value);
        }

        #region CRC-8 查找表

        private static readonly byte[] Crc8Table =
        {
            0x00, 0x5E, 0xBC, 0xE2, 0x61, 0x3F, 0xDD, 0x83,
            0xC2, 0x9C, 0x7E, 0x20, 0xA3, 0xFD, 0x1F, 0x41,
            0x9D, 0xC3, 0x21, 0x7F, 0xFC, 0xA2, 0x40, 0x1E,
            0x5F, 0x01, 0xE3, 0xBD, 0x3E, 0x60, 0x82, 0xDC,
            0x23, 0x7D, 0x9F, 0xC1, 0x42, 0x1C, 0xFE, 0xA0,
            0xE1, 0xBF, 0x5D, 0x03, 0x80, 0xDE, 0x3C, 0x62,
            0xBE, 0xE0, 0x02, 0x5C, 0xDF, 0x81, 0x63, 0x3D,
            0x7C, 0x22, 0xC0, 0x9E, 0x1D, 0x43, 0xA1, 0xFF,
            0x46, 0x18, 0xFA, 0xA4, 0x27, 0x79, 0x9B, 0xC5,
            0x84, 0xDA, 0x38, 0x66, 0xE5, 0xBB, 0x59, 0x07,
            0xDB, 0x85, 0x67, 0x39, 0xBA, 0xE4, 0x06, 0x58,
            0x19, 0x47, 0xA5, 0xFB, 0x78, 0x26, 0xC4, 0x9A,
            0x65, 0x3B, 0xD9, 0x87, 0x04, 0x5A, 0xB8, 0xE6,
            0xA7, 0xF9, 0x1B, 0x45, 0xC6, 0x98, 0x7A, 0x24,
            0xF8, 0xA6, 0x44, 0x1A, 0x99, 0xC7, 0x25, 0x7B,
            0x3A, 0x64, 0x86, 0xD8, 0x5B, 0x05, 0xE7, 0xB9,
            0x8C, 0xD2, 0x30, 0x6E, 0xED, 0xB3, 0x51, 0x0F,
            0x4E, 0x10, 0xF2, 0xAC, 0x2F, 0x71, 0x93, 0xCD,
            0x11, 0x4F, 0xAD, 0xF3, 0x70, 0x2E, 0xCC, 0x92,
            0xD3, 0x8D, 0x6F, 0x31, 0xB2, 0xEC, 0x0E, 0x50,
            0xAF, 0xF1, 0x13, 0x4D, 0xCE, 0x90, 0x72, 0x2C,
            0x6D, 0x33, 0xD1, 0x8F, 0x0C, 0x52, 0xB0, 0xEE,
            0x32, 0x6C, 0x8E, 0xD0, 0x53, 0x0D, 0xEF, 0xB1,
            0xF0, 0xAE, 0x4C, 0x12, 0x91, 0xCF, 0x2D, 0x73,
            0xCA, 0x94, 0x76, 0x28, 0xAB, 0xF5, 0x17, 0x49,
            0x08, 0x56, 0xB4, 0xEA, 0x69, 0x37, 0xD5, 0x8B,
            0x57, 0x09, 0xEB, 0xB5, 0x36, 0x68, 0x8A, 0xD4,
            0x95, 0xCB, 0x29, 0x77, 0xF4, 0xAA, 0x48, 0x16,
            0xE9, 0xB7, 0x55, 0x0B, 0x88, 0xD6, 0x34, 0x6A,
            0x2B, 0x75, 0x97, 0xC9, 0x4A, 0x14, 0xF6, 0xA8,
            0x74, 0x2A, 0xC8, 0x96, 0x15, 0x4B, 0xA9, 0xF7,
            0xB6, 0xE8, 0x0A, 0x54, 0xD7, 0x89, 0x6B, 0x35
        };

        #endregion
    }

    /// <summary>一帧完整的串口数据（已去掉校验字节）。</summary>
    public sealed class ZdtFrame
    {
        /// <summary>电机地址。</summary>
        public byte Address { get; private set; }

        /// <summary>功能码。</summary>
        public byte Code { get; private set; }

        /// <summary>数据区（不含地址、功能码和校验字节）。</summary>
        public byte[] Data { get; private set; }

        /// <summary>校验字节。</summary>
        public byte Checksum { get; private set; }

        /// <summary>完整原始字节，包含地址、功能码、数据和校验。</summary>
        public byte[] Raw { get; private set; }

        /// <summary>用完整原始帧创建对象（至少 3 字节）。</summary>
        public ZdtFrame(byte[] raw)
        {
            if (raw == null || raw.Length < 3)
            {
                throw new ArgumentException("一帧数据至少需要 3 个字节。", nameof(raw));
            }

            Raw = new byte[raw.Length];
            Array.Copy(raw, Raw, raw.Length);
            Address = Raw[0];
            Code = Raw[1];
            Checksum = Raw[Raw.Length - 1];
            Data = new byte[Raw.Length - 3];
            Array.Copy(Raw, 2, Data, 0, Data.Length);
        }

        /// <summary>是否为“接收命令正确”应答（数据区只有 0x02）。</summary>
        public bool IsAck => Data.Length == 1 && Data[0] == ZdtStatusByte.Ack;

        /// <summary>是否为“动作执行完成”主动返回（数据区只有 0x9F）。</summary>
        public bool IsCompletion => Data.Length == 1 && Data[0] == ZdtStatusByte.Completed;

        /// <summary>是否为参数错误或格式错误。</summary>
        public bool IsError => Data.Length == 1 && (Data[0] == ZdtStatusByte.ParameterError || Data[0] == ZdtStatusByte.FormatError);

        /// <summary>是否为回零时“已经在零点”应答（0x12）。</summary>
        public bool IsAlreadyAtOrigin => Data.Length == 1 && Data[0] == ZdtStatusByte.AlreadyAtOrigin;

        /// <summary>返回十六进制字符串，方便日志查看。</summary>
        public override string ToString()
        {
            return ZdtProtocol.ToHexString(Raw);
        }
    }
}
