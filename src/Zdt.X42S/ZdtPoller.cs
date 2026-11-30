using System;
using System.Threading;
using System.Threading.Tasks;

namespace Zdt.X42S
{
    /// <summary>
    /// 后台轮询器：按固定间隔读取“回零状态 + 电机状态 + 实时位置 + 实时转速”，
    /// 通过 Updated 事件把 <see cref="ZdtMotorSnapshot"/> 交给界面。
    ///
    /// 这样 WinForms 界面不需要在 UI 线程里循环读串口，拖动窗口也不会卡。
    /// 如果在 UI 线程创建本对象，事件会自动 Post 回 UI 线程；否则在后台线程触发。
    /// </summary>
    public sealed class ZdtPoller : IDisposable
    {
        private readonly ZdtMotor _motor;
        private readonly int _intervalMs;
        private readonly SynchronizationContext _synchronizationContext;
        private CancellationTokenSource _cts;
        private Task _task;
        private bool _useSeparateStatusReads;

        /// <summary>创建轮询器。</summary>
        /// <param name="motor">要轮询的电机。</param>
        /// <param name="intervalMs">轮询间隔，单位 ms，建议 50-500。</param>
        public ZdtPoller(ZdtMotor motor, int intervalMs = 100)
        {
            if (motor == null) throw new ArgumentNullException(nameof(motor));
            if (intervalMs < 10 || intervalMs > 10000) throw new ArgumentOutOfRangeException(nameof(intervalMs), "轮询间隔建议 10-10000ms。");

            _motor = motor;
            _intervalMs = intervalMs;
            _synchronizationContext = SynchronizationContext.Current;
        }

        /// <summary>是否正在轮询。</summary>
        public bool IsRunning
        {
            get { return _cts != null; }
        }

        /// <summary>每次采样完成时触发。</summary>
        public event EventHandler<ZdtMotorSnapshot> Updated;

        /// <summary>轮询过程中发生异常时触发。轮询不会自动停止，可以在这里记录日志。</summary>
        public event EventHandler<Exception> Error;

        /// <summary>开始轮询。重复调用不会创建多个线程。</summary>
        public void Start()
        {
            if (_cts != null) return;

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _task = Task.Run(() => LoopAsync(token));
        }

        /// <summary>停止轮询。建议在窗体关闭前调用。</summary>
        public void Stop()
        {
            CancellationTokenSource cts = _cts;
            _cts = null;
            if (cts == null) return;

            try { cts.Cancel(); } catch { }

            Task task = _task;
            _task = null;
            if (task != null && Task.CurrentId != task.Id)
            {
                // 如果是在轮询线程自己的事件里调用 Stop()，不能等待自己，否则会死锁。
                try { task.Wait(1500); } catch { }
            }

            cts.Dispose();
        }

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    ZdtHomingStatus homingStatus;
                    ZdtMotorStatus motorStatus;
                    if (!_useSeparateStatusReads)
                    {
                        try
                        {
                            _motor.ReadBothStatus(out homingStatus, out motorStatus);
                        }
                        catch (ZdtException)
                        {
                            // 部分固件没有 0x3C（一次读回零+电机状态），退回 0x3B + 0x3A
                            _useSeparateStatusReads = true;
                            homingStatus = _motor.ReadHomingStatus();
                            motorStatus = _motor.ReadMotorStatus();
                        }
                    }
                    else
                    {
                        homingStatus = _motor.ReadHomingStatus();
                        motorStatus = _motor.ReadMotorStatus();
                    }

                    double position = _motor.ReadPositionDegrees();
                    double speed = _motor.ReadSpeedRpm();

                    ZdtMotorSnapshot snapshot = new ZdtMotorSnapshot
                    {
                        Timestamp = DateTime.Now,
                        PositionDegrees = position,
                        SpeedRpm = speed,
                        HomingStatus = homingStatus,
                        MotorStatus = motorStatus
                    };

                    RaiseUpdated(snapshot);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                }

                try
                {
                    await Task.Delay(_intervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        }

        private void RaiseUpdated(ZdtMotorSnapshot snapshot)
        {
            EventHandler<ZdtMotorSnapshot> handler = Updated;
            if (handler == null) return;

            if (_synchronizationContext != null)
            {
                _synchronizationContext.Post(delegate
                {
                    try { handler(this, snapshot); } catch { }
                }, null);
            }
            else
            {
                try { handler(this, snapshot); } catch { }
            }
        }

        private void RaiseError(Exception exception)
        {
            EventHandler<Exception> handler = Error;
            if (handler == null) return;

            if (_synchronizationContext != null)
            {
                _synchronizationContext.Post(delegate
                {
                    try { handler(this, exception); } catch { }
                }, null);
            }
            else
            {
                try { handler(this, exception); } catch { }
            }
        }

        /// <summary>停止轮询并释放资源。</summary>
        public void Dispose()
        {
            Stop();
        }
    }
}
