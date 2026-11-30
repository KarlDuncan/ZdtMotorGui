using System;
using System.Threading;
using System.Threading.Tasks;
using Zdt.X42S;

namespace ZdtMotorWpf
{
    /// <summary>
    /// 串口链路装饰器：在不修改 Zdt.X42S 库的前提下，把每一帧收发转成
    /// "TX 01 3A 6B" / "RX 01 3A 01 6B" 文本，供主窗口日志显示。
    ///
    /// 发送帧在 SendCommand / WriteOnly 里记录；接收帧统一由总线的
    /// FrameReceived 事件记录（包括 0x02 应答、0x9F 完成帧和主动上报）。
    /// </summary>
    public sealed class ZdtTraceLink : IZdtSerialLink, IDisposable
    {
        private readonly IZdtSerialLink _inner;

        /// <summary>每帧收发文本。在线程池线程触发，界面需要 Invoke 回来。</summary>
        public event Action<string> Trace;

        public ZdtTraceLink(IZdtSerialLink inner)
        {
            if (inner == null) throw new ArgumentNullException("inner");
            _inner = inner;
            _inner.FrameReceived += OnInnerFrameReceived;
        }

        public bool IsOpen { get { return _inner.IsOpen; } }
        public ZdtChecksumMode ChecksumMode { get { return _inner.ChecksumMode; } }
        public int TimeoutMs { get { return _inner.TimeoutMs; } }
        public bool WaitForAck { get { return _inner.WaitForAck; } }

        public event EventHandler<ZdtFrame> FrameReceived
        {
            add { _inner.FrameReceived += value; }
            remove { _inner.FrameReceived -= value; }
        }

        public ZdtFrame SendCommand(byte[] command, byte expectedCode, int? timeoutMs = null)
        {
            Raise("TX " + ZdtProtocol.ToHexString(command));
            return _inner.SendCommand(command, expectedCode, timeoutMs);
        }

        public async Task<ZdtFrame> SendCommandAsync(byte[] command, byte expectedCode, int? timeoutMs = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            Raise("TX " + ZdtProtocol.ToHexString(command));
            return await _inner.SendCommandAsync(command, expectedCode, timeoutMs, cancellationToken).ConfigureAwait(false);
        }

        public void WriteOnly(byte[] command)
        {
            Raise("TX " + ZdtProtocol.ToHexString(command));
            _inner.WriteOnly(command);
        }

        private void OnInnerFrameReceived(object sender, ZdtFrame frame)
        {
            if (frame == null || frame.Raw == null) return;
            Raise("RX " + ZdtProtocol.ToHexString(frame.Raw));
        }

        private void Raise(string text)
        {
            Action<string> handler = Trace;
            if (handler == null) return;
            try { handler(text); } catch { }
        }

        public void Dispose()
        {
            _inner.FrameReceived -= OnInnerFrameReceived;
        }
    }
}
