using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;

namespace Zdt.X42S
{
    /// <summary>
    /// 一条串口总线。TTL 接法通常一条线接一个电机；RS485 接法可以一条线接多台电机，
    /// 每台电机地址不同。
    ///
    /// 典型用法：
    /// <code>
    /// var bus = new ZdtSerialBus();
    /// bus.Open("COM3", 115200);
    /// var motor1 = bus.CreateMotor(1, ZdtFirmware.Emm);
    /// motor1.Enable(true);
    /// motor1.RunVelocity(500, 2000);
    /// ...
    /// bus.Close();
    /// </code>
    /// </summary>
    public sealed class ZdtSerialBus : IZdtSerialLink, IDisposable
    {
        private SerialPort _port;
        private Thread _readerThread;
        private volatile bool _running;

        private readonly object _rxLock = new object();
        private readonly object _parseLock = new object();
        private readonly List<byte> _rxBuffer = new List<byte>();
        private DateTime _lastByteTime = DateTime.MinValue;

        private readonly SemaphoreSlim _transactionLock = new SemaphoreSlim(1, 1);
        private readonly object _pendingLock = new object();
        private TaskCompletionSource<ZdtFrame> _pending;
        private byte _pendingCode;
        private byte _pendingAddress;

        private ZdtChecksumMode _checksumMode = ZdtChecksumMode.Fixed6B;
        private int _timeoutMs = 200;
        private int _silenceGapMs = 8;
        private int _interCommandDelayMs = 2;

        /// <summary>创建一条未打开的串口总线。</summary>
        public ZdtSerialBus()
        {
        }

        /// <summary>串口名，例如 COM3。</summary>
        public string PortName { get; private set; }

        /// <summary>波特率。</summary>
        public int BaudRate { get; private set; }

        /// <summary>链路是否已打开。</summary>
        public bool IsOpen => _port != null && _port.IsOpen;

        /// <summary>校验方式，必须和驱动器菜单 Checksum 一致，出厂默认 0x6B。</summary>
        public ZdtChecksumMode ChecksumMode
        {
            get { return _checksumMode; }
            set { _checksumMode = value; }
        }

        /// <summary>等待应答超时时间，单位 ms，默认 200。</summary>
        public int TimeoutMs
        {
            get { return _timeoutMs; }
            set
            {
                if (value < 20 || value > 10000) throw new ArgumentOutOfRangeException(nameof(value), "超时时间建议 20-10000ms。");
                _timeoutMs = value;
            }
        }

        /// <summary>
        /// 判断一帧结束所需的空闲时间，单位 ms，默认 8。
        /// 只有长度不固定的命令才会用到它，普通读取命令按固定长度解析。
        /// </summary>
        public int SilenceGapMs
        {
            get { return _silenceGapMs; }
            set
            {
                if (value < 2 || value > 200) throw new ArgumentOutOfRangeException(nameof(value), "空闲间隔建议 2-200ms。");
                _silenceGapMs = value;
            }
        }

        /// <summary>两条命令之间的间隔，单位 ms，默认 2。RS485 总线建议保留。</summary>
        public int InterCommandDelayMs
        {
            get { return _interCommandDelayMs; }
            set
            {
                if (value < 0 || value > 1000) throw new ArgumentOutOfRangeException(nameof(value));
                _interCommandDelayMs = value;
            }
        }

        /// <summary>
        /// 控制命令是否等待驱动器返回 0x02。
        /// 如果驱动器菜单 Response 设置为 None，请把它设为 false，否则会超时。
        /// </summary>
        public bool WaitForAck { get; set; } = true;

        /// <summary>打开串口前是否拉高 DTR。</summary>
        public bool DtrEnable { get; set; }

        /// <summary>打开串口前是否拉高 RTS（部分 RS485 转换器需要）。</summary>
        public bool RtsEnable { get; set; }

        /// <summary>收到一帧数据时触发。事件在线程池线程触发。</summary>
        public event EventHandler<ZdtFrame> FrameReceived;

        /// <summary>串口读线程发生异常时触发。</summary>
        public event EventHandler<Exception> ErrorOccurred;

        /// <summary>打开串口并启动接收线程。</summary>
        /// <param name="portName">串口名，例如 COM3。</param>
        /// <param name="baudRate">波特率，出厂默认 115200。</param>
        public void Open(string portName, int baudRate = 115200)
        {
            if (IsOpen)
            {
                throw new InvalidOperationException("串口已经打开。");
            }
            if (string.IsNullOrWhiteSpace(portName))
            {
                throw new ArgumentException("串口名不能为空。", nameof(portName));
            }

            _port = new SerialPort(portName.Trim(), baudRate, Parity.None, 8, StopBits.One);
            _port.Handshake = Handshake.None;
            _port.ReadTimeout = 15;
            _port.WriteTimeout = 1000;
            _port.ReadBufferSize = 4096;
            _port.WriteBufferSize = 4096;
            _port.DtrEnable = DtrEnable;
            _port.RtsEnable = RtsEnable;

            try
            {
                _port.Open();
            }
            catch
            {
                try { _port.Dispose(); } catch { }
                _port = null;
                throw;
            }

            PortName = _port.PortName;
            BaudRate = baudRate;

            lock (_rxLock)
            {
                _rxBuffer.Clear();
                _lastByteTime = DateTime.MinValue;
            }

            _running = true;
            _readerThread = new Thread(ReadLoop)
            {
                IsBackground = true,
                Name = "ZdtSerialBusReader"
            };
            _readerThread.Start();
        }

        /// <summary>关闭串口。</summary>
        public void Close()
        {
            _running = false;

            try
            {
                if (_port != null && _port.IsOpen)
                {
                    _port.Close();
                }
            }
            catch
            {
                // 关闭阶段忽略异常，避免 FormClosing 时弹窗。
            }

            Thread reader = _readerThread;
            _readerThread = null;
            if (reader != null && reader.IsAlive && reader != Thread.CurrentThread)
            {
                reader.Join(500);
            }

            if (_port != null)
            {
                try { _port.Dispose(); } catch { }
                _port = null;
            }

            lock (_pendingLock)
            {
                if (_pending != null)
                {
                    _pending.TrySetException(new ZdtException("串口已关闭。"));
                    _pending = null;
                }
            }
        }

        /// <summary>关闭串口并释放资源。</summary>
        public void Dispose()
        {
            Close();
        }

        /// <summary>创建绑定到该总线的电机对象。一个总线上可以有多个不同地址的电机。</summary>
        public ZdtMotor CreateMotor(byte address, ZdtFirmware firmware)
        {
            return new ZdtMotor(this, address, firmware);
        }

        #region 发送 / 接收

        /// <summary>发送一帧命令并等待指定功能码的应答。</summary>
        public ZdtFrame SendCommand(byte[] command, byte expectedCode, int? timeoutMs = null)
        {
            EnsureOpen();
            if (command == null || command.Length < 3)
            {
                throw new ArgumentException("命令帧至少 3 字节。", nameof(command));
            }

            _transactionLock.Wait();
            try
            {
                PrepareForTransaction();

                TaskCompletionSource<ZdtFrame> tcs = new TaskCompletionSource<ZdtFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_pendingLock)
                {
                    _pending = tcs;
                    _pendingCode = expectedCode;
                    _pendingAddress = command[0]; // 0 表示广播，接收到任何地址都算
                }

                try
                {
                    _port.Write(command, 0, command.Length);

                    int timeout = timeoutMs.HasValue ? timeoutMs.Value : TimeoutMs;
                    try
                    {
                        if (!tcs.Task.Wait(timeout))
                        {
                            throw new ZdtTimeoutException(
                                "等待电机应答超时（地址 " + command[0] + "，功能码 0x" + expectedCode.ToString("X2") +
                                "）。发送：" + ZdtProtocol.ToHexString(command));
                        }
                    }
                    catch (AggregateException ex)
                    {
                        // 串口被关闭时 pending 会被设置异常，这里把它还原成普通异常。
                        throw ex.InnerException ?? ex;
                    }

                    return tcs.Task.Result;
                }
                finally
                {
                    lock (_pendingLock)
                    {
                        if (ReferenceEquals(_pending, tcs))
                        {
                            _pending = null;
                        }
                    }
                }
            }
            finally
            {
                _transactionLock.Release();
                DelayAfterCommand();
            }
        }

        /// <summary>异步发送一帧命令并等待应答；等待期间不会阻塞界面线程。</summary>
        public async Task<ZdtFrame> SendCommandAsync(byte[] command, byte expectedCode, int? timeoutMs = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            EnsureOpen();
            if (command == null || command.Length < 3)
            {
                throw new ArgumentException("命令帧至少 3 字节。", nameof(command));
            }

            await _transactionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                PrepareForTransaction();

                TaskCompletionSource<ZdtFrame> tcs = new TaskCompletionSource<ZdtFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_pendingLock)
                {
                    _pending = tcs;
                    _pendingCode = expectedCode;
                    _pendingAddress = command[0];
                }

                try
                {
                    _port.Write(command, 0, command.Length);

                    int timeout = timeoutMs.HasValue ? timeoutMs.Value : TimeoutMs;
                    Task delay = Task.Delay(timeout, cancellationToken);
                    Task completed = await Task.WhenAny(tcs.Task, delay).ConfigureAwait(false);
                    if (completed != tcs.Task)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new ZdtTimeoutException(
                            "等待电机应答超时（地址 " + command[0] + "，功能码 0x" + expectedCode.ToString("X2") +
                            "）。发送：" + ZdtProtocol.ToHexString(command));
                    }

                    return await tcs.Task.ConfigureAwait(false);
                }
                finally
                {
                    lock (_pendingLock)
                    {
                        if (ReferenceEquals(_pending, tcs))
                        {
                            _pending = null;
                        }
                    }
                }
            }
            finally
            {
                _transactionLock.Release();
                DelayAfterCommand();
            }
        }

        /// <summary>只发送，不等待应答。</summary>
        public void WriteOnly(byte[] command)
        {
            EnsureOpen();
            if (command == null || command.Length < 3)
            {
                throw new ArgumentException("命令帧至少 3 字节。", nameof(command));
            }

            _transactionLock.Wait();
            try
            {
                PrepareForTransaction();
                _port.Write(command, 0, command.Length);
            }
            finally
            {
                _transactionLock.Release();
                DelayAfterCommand();
            }
        }

        /// <summary>
        /// 发送多电机命令（0xAA）。默认不等待应答，因为手册规定只有地址 1 的电机会回复，
        /// 总线上没有地址 1 时等待会超时。
        /// </summary>
        public void SendMultiMotorCommand(params byte[][] commands)
        {
            byte[] frame = ZdtProtocol.MultiMotor(ChecksumMode, commands);
            WriteOnly(frame);
        }

        private void EnsureOpen()
        {
            if (!IsOpen)
            {
                throw new InvalidOperationException("串口未打开，请先调用 Open()。");
            }
        }

        private void DelayAfterCommand()
        {
            if (_interCommandDelayMs > 0)
            {
                Thread.Sleep(_interCommandDelayMs);
            }
        }

        private void PrepareForTransaction()
        {
            // 先把已经收完的帧处理掉（例如上一次动作的 0x9F 完成帧），避免被新命令误当成应答。
            ProcessBuffer();

            // 再清掉残留的请求回显、半帧和总线噪声。
            // 旧版驱动在每条命令前 DiscardInBuffer；对会回显的 USB 转 485 适配器必须这样做，
            // 否则上一条命令的回显会被当成下一条命令的应答。
            lock (_rxLock)
            {
                _rxBuffer.Clear();
                _lastByteTime = DateTime.MinValue;
            }
        }

        private void ReadLoop()
        {
            while (_running)
            {
                try
                {
                    int value = _port.ReadByte();
                    if (value >= 0)
                    {
                        lock (_rxLock)
                        {
                            _rxBuffer.Add((byte)value);
                            _lastByteTime = DateTime.UtcNow;
                        }
                        ProcessBuffer();
                    }
                }
                catch (TimeoutException)
                {
                    // 15ms 没有新字节，检查一下是否有“长度不固定”的帧已经收完。
                    ProcessBuffer();
                }
                catch (InvalidOperationException)
                {
                    break; // 串口被关闭
                }
                catch (Exception ex)
                {
                    if (_running)
                    {
                        RaiseError(ex);
                    }
                    break;
                }
            }
        }

        private void ProcessBuffer()
        {
            // 读线程和 SendCommand 都会调用本方法，必须串行解析，避免同一帧被处理两次。
            lock (_parseLock)
            {
                while (true)
                {
                    byte[] buffer;
                    DateTime lastByteTime;
                    lock (_rxLock)
                    {
                        if (_rxBuffer.Count == 0)
                        {
                            return;
                        }
                        buffer = _rxBuffer.ToArray();
                        lastByteTime = _lastByteTime;
                    }

                    double idleMs = lastByteTime == DateTime.MinValue
                        ? double.MaxValue
                        : (DateTime.UtcNow - lastByteTime).TotalMilliseconds;
                    bool lineIdle = idleMs >= SilenceGapMs;

                    bool hasPending;
                    byte pendingAddress;
                    byte pendingCode;
                    lock (_pendingLock)
                    {
                        hasPending = _pending != null;
                        pendingAddress = _pendingAddress;
                        pendingCode = _pendingCode;
                    }

                    ZdtFrame frame;
                    int consumed;

                    if (hasPending)
                    {
                        // 有命令在等应答：等总线安静后，从缓冲区后部找真正的应答。
                        // USB 转 485 适配器可能把请求原样回显，按头部解析会把回显
                        // 和应答连成一帧（0x42/0x43 尤其明显），从后往前找可以跳过它。
                        if (lineIdle && ZdtProtocol.TryParseLastResponse(buffer, ChecksumMode, pendingAddress, pendingCode, out frame, out consumed))
                        {
                            lock (_rxLock)
                            {
                                _rxBuffer.RemoveRange(0, consumed);
                            }
                            Dispatch(frame);
                            continue;
                        }

                        // 长时间只有回显/半帧，丢掉 1 个字节重新找帧头。
                        if (idleMs > 200)
                        {
                            lock (_rxLock)
                            {
                                if (_rxBuffer.Count > 0)
                                {
                                    _rxBuffer.RemoveAt(0);
                                }
                            }
                            continue;
                        }

                        return;
                    }

                    // 没有等待中的命令：按原有逻辑解析主动上报 / 0x9F 完成帧。
                    if (ZdtProtocol.TryParseFrame(buffer, lineIdle, ChecksumMode, out frame, out consumed))
                    {
                        lock (_rxLock)
                        {
                            _rxBuffer.RemoveRange(0, consumed);
                        }
                        Dispatch(frame);
                        continue;
                    }

                    // 长时间对不上任何帧，丢掉 1 个字节重新找帧头，避免缓冲区越积越多。
                    if (idleMs > 200)
                    {
                        lock (_rxLock)
                        {
                            if (_rxBuffer.Count > 0)
                            {
                                _rxBuffer.RemoveAt(0);
                            }
                        }
                        continue;
                    }

                    return;
                }
            }
        }

        private void Dispatch(ZdtFrame frame)
        {
            TaskCompletionSource<ZdtFrame> pending = null;
            lock (_pendingLock)
            {
                if (_pending != null
                    && frame.Code == _pendingCode
                    && (_pendingAddress == ZdtProtocol.BroadcastAddress || frame.Address == _pendingAddress))
                {
                    pending = _pending;
                    _pending = null;
                }
            }

            if (pending != null)
            {
                pending.TrySetResult(frame);
            }

            EventHandler<ZdtFrame> handler = FrameReceived;
            if (handler != null)
            {
                // 放到线程池触发，避免界面事件里再调用同步读命令时卡住接收线程。
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { handler(this, frame); }
                    catch { }
                });
            }
        }

        private void RaiseError(Exception exception)
        {
            EventHandler<Exception> handler = ErrorOccurred;
            if (handler != null)
            {
                try { handler(this, exception); }
                catch { }
            }
        }

        #endregion
    }
}
