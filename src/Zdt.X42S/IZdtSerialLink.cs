using System;
using System.Threading;
using System.Threading.Tasks;

namespace Zdt.X42S
{
    /// <summary>
    /// 串口链路抽象。正常使用 <see cref="ZdtSerialBus"/> 即可；
    /// 需要做单元测试或接到“串口服务器 / 虚拟串口”时，可以实现这个接口。
    /// </summary>
    public interface IZdtSerialLink
    {
        /// <summary>链路是否已经打开。</summary>
        bool IsOpen { get; }

        /// <summary>当前校验方式。</summary>
        ZdtChecksumMode ChecksumMode { get; }

        /// <summary>等待应答的超时时间，单位 ms。</summary>
        int TimeoutMs { get; }

        /// <summary>发送控制命令后是否等待驱动器应答。</summary>
        bool WaitForAck { get; }

        /// <summary>
        /// 收到任意一帧时触发（包括被命令等待的应答帧和驱动器主动返回的 0x9F）。
        /// 事件在线程池线程触发，界面代码需要 Invoke / BeginInvoke 回到 UI 线程。
        /// </summary>
        event EventHandler<ZdtFrame> FrameReceived;

        /// <summary>发送一帧命令并等待指定功能码的应答。</summary>
        ZdtFrame SendCommand(byte[] command, byte expectedCode, int? timeoutMs = null);

        /// <summary>异步发送一帧命令并等待指定功能码的应答（不会阻塞界面线程）。</summary>
        Task<ZdtFrame> SendCommandAsync(byte[] command, byte expectedCode, int? timeoutMs = null, CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>只发送不等待应答。</summary>
        void WriteOnly(byte[] command);
    }
}
