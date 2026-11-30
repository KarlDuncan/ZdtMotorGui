using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Zdt.X42S;

namespace ZdtMotorWpf
{
    /// <summary>
    /// 主窗口：串口开关、调试工具、双轴卡片、日志。
    /// 串口帧的拼装与解析全部交给 Zdt.X42S 库，这里只做界面调度。
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly ZdtSerialBus _bus = new ZdtSerialBus();
        private readonly ZdtTraceLink _link;
        private ZdtMotor _debugMotor;

        private DispatcherTimer _statusTimer;
        private readonly SemaphoreSlim _debugGate = new SemaphoreSlim(1, 1);
        private byte[] _driveParams;
        private int _liveFailures;
        private bool _closing;

        public MainWindow()
        {
            InitializeComponent();

            _link = new ZdtTraceLink(_bus);
            _link.Trace += OnTrace;

            ApplyDefaultSelections();
            BtnWriteDrive.IsEnabled = false;
            RefreshPortList();

            // 两轴共用同一条 485 总线
            RotaryCard.Attach(_link, CreateRotarySettings());
            LinearCard.Attach(_link, CreateLinearSettings());
            RotaryCard.Log += AppendLog;
            LinearCard.Log += AppendLog;

            LoadConfig();
            ApplyBusSettings();
            RebuildDebugMotor();

            _statusTimer = new DispatcherTimer(DispatcherPriority.Background);
            _statusTimer.Interval = TimeSpan.FromMilliseconds(500);
            _statusTimer.Tick += StatusTimer_Tick;

            SetConnectedUi(false);

            ChkLiveStatus.Checked += ChkLiveStatus_Changed;
            ChkLiveStatus.Unchecked += ChkLiveStatus_Changed;
            Closing += MainWindow_Closing;

            AppendLog("WPF 版 v1.0.2（Zdt.X42S 库）。打开串口后先点“通信测试”，地址有应答再操作电机。");
        }

        // ==================== 默认值 / 串口 ====================

        /// <summary>XAML 里没写选中项的下拉框统一兜底，避免启动后空白。</summary>
        private void ApplyDefaultSelections()
        {
            SelectDefault(CmbBaud, 4);              // 115200
            SelectDefault(CmbDebugFirmware, 0);     // Emm5.0
            SelectDefault(CmbChecksum, 0);          // 0x6B
            SelectDefault(CmbHomeModeP, 0);
            SelectDefault(CmbHomeDirP, 0);
            SelectDefault(CmbAutoHomeP, 0);
            SelectDefault(CmbSaveHomeP, 0);
            SelectDefault(CmbHomeModeC, 0);
            SelectDefault(CmbHomeSyncC, 0);
            SelectDefault(CmbSaveZero, 0);
            SelectDefault(CmbSyncEn, 0);
            SelectDefault(CmbSpeedDir, 0);
            SelectDefault(CmbSyncSpeed, 0);
            SelectDefault(CmbPosDir, 0);
            SelectDefault(CmbRaF, 0);
            SelectDefault(CmbSyncPos, 0);
            SelectDefault(CmbSyncStop, 0);
            SelectDefault(CmbClogPro, 1);
            SelectDefault(CmbSaveDrive, 0);
            SelectDefault(CmbSavePid, 0);
        }

        private static void SelectDefault(ComboBox combo, int index)
        {
            if (combo == null || combo.Items.Count == 0 || combo.SelectedIndex >= 0) return;
            if (index < 0 || index >= combo.Items.Count) index = 0;
            combo.SelectedIndex = index;
        }

        private void RefreshPortList()
        {
            string old = (CmbPort.Text ?? "").Trim();
            CmbPort.Items.Clear();

            string[] ports = SerialPort.GetPortNames();
            Array.Sort(ports);
            for (int i = 0; i < ports.Length; i++) CmbPort.Items.Add(ports[i]);

            if (old.Length > 0)
            {
                if (!CmbPort.Items.Contains(old)) CmbPort.Items.Add(old);
                CmbPort.Text = old;
            }
            else if (CmbPort.Items.Count > 0)
            {
                CmbPort.SelectedIndex = 0;
            }
        }

        private void BtnRefreshPorts_Click(object sender, RoutedEventArgs e)
        {
            RefreshPortList();
            AppendLog("串口列表已刷新，共 " + CmbPort.Items.Count + " 个");
        }

        private void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            if (_bus.IsOpen)
            {
                ClosePort();
                return;
            }

            string port = (CmbPort.Text ?? "").Trim();
            if (port.Length == 0)
            {
                MessageBox.Show(this, "没有可用串口。请插上 USB 转 485 后点“刷新”。", "串口",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int baud;
            if (!int.TryParse((CmbBaud.Text ?? "").Trim(), out baud)) baud = 115200;

            ApplyBusSettings();
            try
            {
                _bus.Open(port, baud);
            }
            catch (Exception ex)
            {
                AppendLog("打开串口失败：" + ex.Message);
                MessageBox.Show(this, "打开串口失败：\r\n" + ex.Message, "串口",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            RebuildDebugMotor();
            SetConnectedUi(true);
            AppendLog("串口已打开：" + port + " @ " + baud);
            AppendLog("提示：先点“通信测试”，确认地址和接线正常后再使能或点动。");
            if (ChkLiveStatus.IsChecked == true && Tabs.SelectedIndex == 0) StatusTimer_Tick(this, EventArgs.Empty);
        }

        /// <summary>关串口前先停两轴，避免电机保持最后一次运动指令。</summary>
        private void ClosePort()
        {
            _statusTimer.Stop();
            try { RotaryCard.StopForClose(); } catch { }
            try { LinearCard.StopForClose(); } catch { }
            try { _bus.Close(); } catch { }
            _driveParams = null;
            BtnWriteDrive.IsEnabled = false;
            TxtDriveRaw.Text = "";
            SetConnectedUi(false);
            AppendLog("串口已关闭");
        }

        private void SetConnectedUi(bool open)
        {
            BtnOpen.Content = open ? "关闭串口" : "打开串口";
            CmbPort.IsEnabled = !open;
            CmbBaud.IsEnabled = !open;
            BtnRefreshPorts.IsEnabled = !open;
            BtnStopAll.IsEnabled = open;
            DebugContent.IsEnabled = open;

            RotaryCard.SetConnected(open);
            LinearCard.SetConnected(open);

            EllConn.Fill = (Brush)FindResource(open ? "GoodBrush" : "MutedBrush");
            TxtConnStatus.Foreground = (Brush)FindResource(open ? "GoodBrush" : "MutedBrush");
            TxtConnStatus.Text = open ? "已连接 " + _bus.PortName + " @ " + _bus.BaudRate : "未连接";

            if (!open)
            {
                TxtDebugStatus.Text = "请先打开串口";
                _statusTimer.Stop();
            }
            UpdateLiveTimer();
        }

        private void ApplyBusSettings()
        {
            _bus.ChecksumMode = SelectedChecksum;
            _bus.WaitForAck = ChkWaitAck.IsChecked == true;
            _bus.TimeoutMs = 250;
            _bus.SilenceGapMs = 8;
            _bus.InterCommandDelayMs = 2;
        }

        private void RebuildDebugMotor()
        {
            if (_debugMotor != null)
            {
                try { _debugMotor.Dispose(); } catch { }
            }
            _debugMotor = new ZdtMotor(_link, GetDebugAddress(), GetDebugFirmware());
        }

        /// <summary>把界面上的地址/固件同步到调试电机对象，所有调试命令前调用。</summary>
        private void ApplyDebugMotorSettings()
        {
            if (_debugMotor == null) RebuildDebugMotor();
            _debugMotor.Address = GetDebugAddress();
            _debugMotor.Firmware = GetDebugFirmware();
            _debugMotor.XPositionUnitDegrees = 0.1;
            _debugMotor.MotorStepAngleDegrees = 1.8;
            _debugMotor.Microstep = 16;
        }

        private byte GetDebugAddress()
        {
            int value;
            if (!int.TryParse((TxtAddress.Text ?? "").Trim(), out value)) value = 1;
            return (byte)ClampInt(value, 1, 255);
        }

        private ZdtFirmware GetDebugFirmware()
        {
            return CmbDebugFirmware.SelectedIndex == 1 ? ZdtFirmware.X : ZdtFirmware.Emm;
        }

        private ZdtChecksumMode SelectedChecksum
        {
            get
            {
                if (CmbChecksum.SelectedIndex == 1) return ZdtChecksumMode.Xor;
                if (CmbChecksum.SelectedIndex == 2) return ZdtChecksumMode.Crc8;
                return ZdtChecksumMode.Fixed6B;
            }
        }

        private bool EnsureOpen()
        {
            if (_bus.IsOpen)
            {
                ApplyBusSettings();
                return true;
            }
            MessageBox.Show(this, "请先打开串口。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        // ==================== 全局停止 ====================

        private async void BtnStopAll_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            BtnStopAll.IsEnabled = false;
            try
            {
                await Task.Run(delegate
                {
                    try { RotaryCard.AbortHome(); } catch { }
                    try { LinearCard.AbortHome(); } catch { }
                    try { RotaryCard.Stop(); } catch { }
                    try { LinearCard.Stop(); } catch { }
                    try { if (_debugMotor != null) _debugMotor.Stop(); } catch { }
                });
                AppendLog("全部停止");
            }
            catch (Exception ex)
            {
                AppendLog("全部停止失败：" + ex.Message);
            }
            finally
            {
                BtnStopAll.IsEnabled = _bus.IsOpen;
            }
        }

        // ==================== 页签 / 实时状态 ====================

        private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, Tabs)) return;
            UpdateLiveTimer();
            if (Tabs.SelectedIndex == 0 && ChkLiveStatus.IsChecked == true && _bus.IsOpen)
            {
                StatusTimer_Tick(this, EventArgs.Empty);
            }
        }

        private void UpdateLiveTimer()
        {
            bool run = !_closing && _bus.IsOpen && ChkLiveStatus.IsChecked == true && Tabs.SelectedIndex == 0;
            if (run)
            {
                if (!_statusTimer.IsEnabled) _statusTimer.Start();
            }
            else
            {
                _statusTimer.Stop();
            }
        }

        private void ChkLiveStatus_Changed(object sender, RoutedEventArgs e)
        {
            if (ChkLiveStatus.IsChecked == true)
            {
                _liveFailures = 0;
                AppendLog("实时刷新：开（500 ms）");
                UpdateLiveTimer();
                if (_bus.IsOpen && Tabs.SelectedIndex == 0) StatusTimer_Tick(this, EventArgs.Empty);
            }
            else
            {
                _statusTimer.Stop();
                AppendLog("实时刷新：关");
            }
        }

        private async void StatusTimer_Tick(object sender, EventArgs e)
        {
            if (_closing || !_bus.IsOpen) return;
            await ReadSystemStatusAsync(false);
        }

        private async void BtnReadStatus_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            await ReadSystemStatusAsync(true);
        }

        /// <summary>读取 0x43 系统状态；实时模式连续 3 次失败自动暂停。</summary>
        private async Task ReadSystemStatusAsync(bool manual)
        {
            if (_closing) return;
            if (!_debugGate.Wait(0))
            {
                if (manual) AppendLog("系统状态：上一条命令还在执行，请稍后再试");
                return;
            }

            try
            {
                ApplyDebugMotorSettings();
                ZdtSystemState state = await Task.Run(delegate { return _debugMotor.ReadSystemState(); });
                ApplySystemState(state);
                _liveFailures = 0;
                string layout = GetDebugFirmware() == ZdtFirmware.X ? "X 布局" : "Emm 布局";
                TxtDebugStatus.Text = (manual ? "系统状态读取完成" : "实时")
                    + "  " + DateTime.Now.ToString("HH:mm:ss") + " · " + layout;
            }
            catch (Exception ex)
            {
                _liveFailures++;
                TxtDebugStatus.Text = "系统状态读取失败（" + _liveFailures + "）：" + ex.Message;
                if (manual) AppendLog("读取系统状态失败：" + ex.Message);
                if (_liveFailures >= 3 && ChkLiveStatus.IsChecked == true)
                {
                    ChkLiveStatus.IsChecked = false;
                    TxtDebugStatus.Text = "实时刷新已暂停：无应答，请检查地址 / 串口";
                    AppendLog("实时刷新已暂停：连续 3 次无应答");
                }
            }
            finally
            {
                _debugGate.Release();
            }
        }

        private void ApplySystemState(ZdtSystemState state)
        {
            TxtBusVolt.Text = (state.BusVoltageMv / 1000.0).ToString("F2");
            TxtPhaseCur.Text = state.PhaseCurrentMa.ToString();
            TxtEncoder.Text = state.EncoderLinear.ToString();
            TxtTargetPos.Text = state.TargetPositionDegrees.ToString("F2");
            TxtSpeed.Text = state.SpeedRpm.ToString(GetDebugFirmware() == ZdtFirmware.X ? "F1" : "F0");
            TxtRealPos.Text = state.PositionDegrees.ToString("F2");
            TxtPosErr.Text = state.PositionErrorDegrees.ToString("F3");

            ZdtHomingStatus homing = state.HomingStatus;
            ZdtMotorStatus motor = state.MotorStatus;
            TxtHoming.Text = homing != null && homing.HomingInProgress ? "是" : "否";
            TxtHomeFail.Text = homing != null && homing.HomingFailed ? "是" : "否";
            TxtEnabled.Text = motor != null && motor.IsEnabled ? "是" : "否";
            TxtInPlace.Text = motor != null && motor.PositionReached ? "是" : "否";
            TxtStall.Text = motor != null && (motor.StallDetected || motor.StallProtection) ? "是" : "否";
            TxtStallProt.Text = motor != null && motor.StallProtection ? "是" : "否";

            if (GetDebugFirmware() == ZdtFirmware.X)
            {
                TxtTempInfo.Text = "温度 " + state.TemperatureC + " ℃ · 母线电流 " + state.BusCurrentMa + " mA";
            }
            else
            {
                TxtTempInfo.Text = "温度 -- ℃ · 母线电流 -- mA（Emm 布局不含这两项）";
            }
        }

        // ==================== 回零 ====================

        private async void BtnReadHomeP_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            if (!_debugGate.Wait(0)) { AppendLog("读取回零参数：上一条命令还在执行"); return; }

            BtnReadHomeP.IsEnabled = false;
            try
            {
                ApplyDebugMotorSettings();
                ZdtHomingParameters parameters = await Task.Run(delegate { return _debugMotor.ReadHomingParameters(); });
                ApplyHomeParameters(parameters);
                AppendLog("回零参数读取成功：模式 " + parameters.Mode + "，速度 " + parameters.SpeedRpm + " RPM");
                TxtDebugStatus.Text = "回零参数读取成功";
            }
            catch (Exception ex)
            {
                AppendLog("读取回零参数失败：" + ex.Message);
                TxtDebugStatus.Text = "读取回零参数失败：" + ex.Message;
            }
            finally
            {
                BtnReadHomeP.IsEnabled = true;
                _debugGate.Release();
            }
        }

        private void ApplyHomeParameters(ZdtHomingParameters parameters)
        {
            CmbHomeModeP.SelectedIndex = ClampInt((int)parameters.Mode, 0, CmbHomeModeP.Items.Count - 1);
            CmbHomeDirP.SelectedIndex = parameters.Direction == ZdtDirection.Ccw ? 1 : 0;
            TxtHomeSpeedP.Text = parameters.SpeedRpm.ToString();
            TxtHomeTimeoutP.Text = parameters.TimeoutMs.ToString();
            TxtSlVel.Text = parameters.CollisionSpeedRpm.ToString();
            TxtSlMa.Text = parameters.CollisionCurrentMa.ToString();
            TxtSlMs.Text = parameters.CollisionTimeMs.ToString();
            CmbAutoHomeP.SelectedIndex = parameters.PowerOnAutoHome ? 1 : 0;
        }

        private async void BtnWriteHomeP_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            if (!_debugGate.Wait(0)) { AppendLog("写入回零参数：上一条命令还在执行"); return; }

            try
            {
                ZdtHomingParameters parameters = new ZdtHomingParameters
                {
                    Mode = (ZdtHomingMode)ClampInt(CmbHomeModeP.SelectedIndex, 0, 5),
                    Direction = CmbHomeDirP.SelectedIndex == 1 ? ZdtDirection.Ccw : ZdtDirection.Cw,
                    SpeedRpm = (ushort)ClampInt(GetInt(TxtHomeSpeedP, 30), 0, 65535),
                    TimeoutMs = (uint)ClampInt(GetInt(TxtHomeTimeoutP, 10000), 0, int.MaxValue),
                    CollisionSpeedRpm = (ushort)ClampInt(GetInt(TxtSlVel, 300), 0, 65535),
                    CollisionCurrentMa = (ushort)ClampInt(GetInt(TxtSlMa, 800), 0, 65535),
                    CollisionTimeMs = (ushort)ClampInt(GetInt(TxtSlMs, 60), 0, 65535),
                    PowerOnAutoHome = CmbAutoHomeP.SelectedIndex == 1
                };
                bool save = CmbSaveHomeP.SelectedIndex == 1;

                ApplyDebugMotorSettings();
                await Task.Run(delegate { _debugMotor.SetHomingParameters(parameters, save); });
                AppendLog("回零参数已写入" + (save ? "（掉电保存）" : "（仅本次生效）"));
                TxtDebugStatus.Text = "回零参数写入成功";
            }
            catch (Exception ex)
            {
                AppendLog("写入回零参数失败：" + ex.Message);
                TxtDebugStatus.Text = "写入回零参数失败：" + ex.Message;
            }
            finally
            {
                _debugGate.Release();
            }
        }

        private void BtnTriggerHome_Click(object sender, RoutedEventArgs e)
        {
            byte mode = (byte)ClampInt(CmbHomeModeC.SelectedIndex, 0, 5);
            bool sync = CmbHomeSyncC.SelectedIndex == 1;
            RunDebugCommand("触发回零", delegate { _debugMotor.Home((ZdtHomingMode)mode, sync); });
        }

        private void BtnSetHomeZero_Click(object sender, RoutedEventArgs e)
        {
            bool save = CmbSaveZero.SelectedIndex == 1;
            RunDebugCommand("设置单圈零点", delegate { _debugMotor.SetHomingZero(save); });
        }

        private void BtnAbortHome_Click(object sender, RoutedEventArgs e)
        {
            RunDebugCommand("中断回零", delegate { _debugMotor.AbortHoming(); });
        }

        // ==================== 运动控制 ====================

        private void BtnEnable_Click(object sender, RoutedEventArgs e)
        {
            bool sync = CmbSyncEn.SelectedIndex == 1;
            RunDebugCommand("使能驱动板", delegate { _debugMotor.Enable(sync); });
        }

        private void BtnDisable_Click(object sender, RoutedEventArgs e)
        {
            bool sync = CmbSyncEn.SelectedIndex == 1;
            RunDebugCommand("关闭驱动板", delegate { _debugMotor.Disable(sync); });
        }

        private void BtnSendSpeed_Click(object sender, RoutedEventArgs e)
        {
            int rpm = GetInt(TxtSpeedVal, 100);
            int acceleration = GetInt(TxtAccVal, 150);
            bool sync = CmbSyncSpeed.SelectedIndex == 1;
            ZdtDirection direction = CmbSpeedDir.SelectedIndex == 1 ? ZdtDirection.Ccw : ZdtDirection.Cw;

            RunDebugCommand("速度指令", delegate
            {
                if (_debugMotor.Firmware == ZdtFirmware.Emm)
                {
                    _debugMotor.SetSpeedEmm(direction, (ushort)ClampInt(rpm, 1, 3000),
                        (byte)ClampInt(acceleration, 0, 255), sync);
                }
                else
                {
                    _debugMotor.SetSpeedX(direction, (ushort)ClampInt(acceleration, 0, 65535),
                        (ushort)ClampInt(rpm * 10, 1, 30000), sync);
                }
            });
        }

        private void BtnSendPos_Click(object sender, RoutedEventArgs e)
        {
            long rawValue = GetLong(TxtPulses, 0);
            if (rawValue <= 0 || rawValue > uint.MaxValue)
            {
                AppendLog("位置指令：脉冲/角度值必须是 1 ~ " + uint.MaxValue);
                return;
            }

            int speedRpm = ClampInt(GetInt(TxtPosSpeed, 100), 1, 3000);
            int acceleration = GetInt(TxtPosAcc, 150);
            bool sync = CmbSyncPos.SelectedIndex == 1;
            ZdtDirection direction = CmbPosDir.SelectedIndex == 1 ? ZdtDirection.Ccw : ZdtDirection.Cw;
            ZdtMotionMode mode = (ZdtMotionMode)ClampInt(CmbRaF.SelectedIndex, 0, 2);
            uint target = (uint)rawValue;

            RunDebugCommand("位置指令", delegate
            {
                if (_debugMotor.Firmware == ZdtFirmware.Emm)
                {
                    _debugMotor.MovePositionEmm(direction, (ushort)speedRpm,
                        (byte)ClampInt(acceleration, 0, 255), target, mode, sync);
                }
                else
                {
                    ushort accelerator = (ushort)ClampInt(acceleration, 0, 65535);
                    _debugMotor.MovePositionXTrapezoid(direction, accelerator, accelerator,
                        (ushort)ClampInt(speedRpm * 10, 1, 30000), target, mode, sync);
                }
            });
        }

        private void BtnClearPos_Click(object sender, RoutedEventArgs e)
        {
            RunDebugCommand("位置清零", delegate { _debugMotor.ClearPosition(); });
        }

        private void BtnStopNow_Click(object sender, RoutedEventArgs e)
        {
            bool sync = CmbSyncStop.SelectedIndex == 1;
            RunDebugCommand("立即停止", delegate { _debugMotor.Stop(sync); });
        }

        private void BtnSyncMove_Click(object sender, RoutedEventArgs e)
        {
            RunDebugCommand("触发多机同步", delegate { _debugMotor.TriggerSyncMotion(); });
        }

        private void BtnResetStall_Click(object sender, RoutedEventArgs e)
        {
            RunDebugCommand("解除堵转保护", delegate { _debugMotor.ReleaseProtection(); });
        }

        /// <summary>调试命令统一入口：串口检查、互斥、后台执行、日志。</summary>
        private async void RunDebugCommand(string title, Action action)
        {
            if (!EnsureOpen()) return;
            if (!_debugGate.Wait(0))
            {
                AppendLog(title + "：上一条命令还在执行");
                return;
            }

            try
            {
                ApplyDebugMotorSettings();
                await Task.Run(action);
                AppendLog(title + "：已发送");
                TxtDebugStatus.Text = title + "：已发送";
            }
            catch (Exception ex)
            {
                AppendLog(title + " 失败：" + ex.Message);
                TxtDebugStatus.Text = title + " 失败：" + ex.Message;
            }
            finally
            {
                _debugGate.Release();
            }
        }

        // ==================== 驱动参数 ====================

        private async void BtnReadDrive_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            if (!_debugGate.Wait(0)) { AppendLog("读取驱动参数：上一条命令还在执行"); return; }

            BtnReadDrive.IsEnabled = false;
            try
            {
                ApplyDebugMotorSettings();
                byte[] data = await Task.Run(delegate { return _debugMotor.ReadDriverConfigRaw(); });
                TxtDriveRaw.Text = ZdtProtocol.ToHexString(data);

                int count = data.Length >= 2 ? data[1] : 0;
                int paramBytes = data.Length - 2;
                if (count == 24 && paramBytes >= 32)
                {
                    _driveParams = new byte[32];
                    Array.Copy(data, 2, _driveParams, 0, 32);
                    FillDriveFields(_driveParams);
                    BtnWriteDrive.IsEnabled = true;
                    AppendLog("驱动参数读取成功（24 项）");
                    TxtDebugStatus.Text = "驱动参数读取成功（24 项）";
                }
                else
                {
                    _driveParams = null;
                    BtnWriteDrive.IsEnabled = false;
                    AppendLog("驱动参数为 " + count + " 项（" + paramBytes + " 字节），与已知 24 项格式不同，只读显示");
                    TxtDebugStatus.Text = "驱动参数 " + count + " 项，只读显示";
                }
            }
            catch (Exception ex)
            {
                _driveParams = null;
                BtnWriteDrive.IsEnabled = false;
                AppendLog("读取驱动参数失败：" + ex.Message);
                TxtDebugStatus.Text = "读取驱动参数失败：" + ex.Message;
            }
            finally
            {
                BtnReadDrive.IsEnabled = true;
                _debugGate.Release();
            }
        }

        /// <summary>
        /// 32 字节驱动参数的界面偏移（X 系列 V2，手册 0x42 返回顺序）：
        /// 细分=6，开环电流=10，闭环最大电流=12，闭环最大转速=14，
        /// 串口档位=18，CAN 档位=19，校验档位=20，堵转保护=23，
        /// 堵转转速=24，堵转电流=26，堵转时间=28，位置窗口=30。
        /// </summary>
        private void FillDriveFields(byte[] p)
        {
            TxtMStep.Text = p[6].ToString();
            TxtMa.Text = U16(p, 10).ToString();
            TxtMaLimit.Text = U16(p, 12).ToString();
            TxtVmLimit.Text = U16(p, 14).ToString();
            TxtUartBaud.Text = p[18].ToString();
            TxtCanBaud.Text = p[19].ToString();
            TxtChecksumType.Text = p[20].ToString();
            CmbClogPro.SelectedIndex = p[23] != 0 ? 1 : 0;
            TxtClogRpm.Text = U16(p, 24).ToString();
            TxtClogMa.Text = U16(p, 26).ToString();
            TxtClogMs.Text = U16(p, 28).ToString();
            TxtPosWindow.Text = U16(p, 30).ToString();
        }

        private void FillDriveParamsFromUi(byte[] p)
        {
            p[6] = (byte)ClampInt(GetInt(TxtMStep, 16), 0, 255);
            PutU16(p, 10, ClampInt(GetInt(TxtMa, 0), 0, 65535));
            PutU16(p, 12, ClampInt(GetInt(TxtMaLimit, 0), 0, 65535));
            PutU16(p, 14, ClampInt(GetInt(TxtVmLimit, 0), 0, 65535));
            p[18] = (byte)ClampInt(GetInt(TxtUartBaud, 0), 0, 255);
            p[19] = (byte)ClampInt(GetInt(TxtCanBaud, 0), 0, 255);
            p[20] = (byte)ClampInt(GetInt(TxtChecksumType, 0), 0, 255);
            p[23] = (byte)(CmbClogPro.SelectedIndex == 1 ? 1 : 0);
            PutU16(p, 24, ClampInt(GetInt(TxtClogRpm, 0), 0, 65535));
            PutU16(p, 26, ClampInt(GetInt(TxtClogMa, 0), 0, 65535));
            PutU16(p, 28, ClampInt(GetInt(TxtClogMs, 0), 0, 65535));
            PutU16(p, 30, ClampInt(GetInt(TxtPosWindow, 0), 0, 65535));
        }

        private async void BtnWriteDrive_Click(object sender, RoutedEventArgs e)
        {
            if (_driveParams == null)
            {
                MessageBox.Show(this, "请先成功读取一次驱动参数，再修改。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!EnsureOpen()) return;

            bool save = CmbSaveDrive.SelectedIndex == 1;
            MessageBoxResult confirm = MessageBox.Show(this,
                "将写入驱动参数" + (save ? "并掉电保存" : "（只本次生效）") + "，确认？",
                "修改驱动参数", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.OK) return;
            if (!_debugGate.Wait(0)) { AppendLog("写入驱动参数：上一条命令还在执行"); return; }

            try
            {
                byte[] p = (byte[])_driveParams.Clone();
                FillDriveParamsFromUi(p);
                byte[] data = new byte[34];
                data[0] = 0xD1;
                data[1] = (byte)(save ? 1 : 0);
                Array.Copy(p, 0, data, 2, 32);

                ApplyDebugMotorSettings();
                await Task.Run(delegate { SendCommandChecked(0x48, data); });
                AppendLog("驱动参数已写入" + (save ? "（掉电保存）" : "（仅本次生效）"));
                TxtDebugStatus.Text = "驱动参数写入成功";
            }
            catch (Exception ex)
            {
                AppendLog("写入驱动参数失败：" + ex.Message);
                TxtDebugStatus.Text = "写入驱动参数失败：" + ex.Message;
            }
            finally
            {
                _debugGate.Release();
            }
        }

        private async void BtnWriteId_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            byte newId = (byte)ClampInt(GetInt(TxtId, GetDebugAddress()), 1, 255);
            if (newId == GetDebugAddress())
            {
                AppendLog("ID 地址与当前地址相同，无需写入");
                return;
            }

            MessageBoxResult confirm = MessageBox.Show(this,
                "把驱动器地址从 " + GetDebugAddress() + " 改为 " + newId + " 并掉电保存？\r\n" +
                "写入后请同步修改轴卡片地址，并重新打开串口。",
                "修改 ID", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.OK) return;
            if (!_debugGate.Wait(0)) { AppendLog("写入 ID：上一条命令还在执行"); return; }

            try
            {
                ApplyDebugMotorSettings();
                await Task.Run(delegate { _debugMotor.SetAddress(newId, true); });
                TxtAddress.Text = newId.ToString();
                AppendLog("ID 已写入并保存：" + newId + "（请同步修改轴地址，重新打开串口）");
                TxtDebugStatus.Text = "ID 写入成功：" + newId;
            }
            catch (Exception ex)
            {
                AppendLog("写入 ID 失败：" + ex.Message);
                TxtDebugStatus.Text = "写入 ID 失败：" + ex.Message;
            }
            finally
            {
                _debugGate.Release();
            }
        }

        // ==================== PID ====================

        private async void BtnReadPid_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            if (!_debugGate.Wait(0)) { AppendLog("读取 PID：上一条命令还在执行"); return; }

            BtnReadPid.IsEnabled = false;
            try
            {
                ApplyDebugMotorSettings();
                byte[] data = await Task.Run(delegate
                {
                    ZdtFrame frame = _debugMotor.SendRaw(0x21);
                    if (frame.IsError) throw DeviceError(frame);
                    return frame.Data;
                });

                int count = Math.Min(4, data.Length / 4);
                if (count > 0) TxtKp1.Text = U32(data, 0).ToString();
                if (count > 1) TxtKp2.Text = U32(data, 4).ToString();
                if (count > 2) TxtKp3.Text = U32(data, 8).ToString();
                if (count > 3) TxtKi.Text = U32(data, 12).ToString();
                AppendLog("PID 读取成功，共 " + count + " 项");
                TxtDebugStatus.Text = "PID 读取成功，共 " + count + " 项";
            }
            catch (Exception ex)
            {
                AppendLog("读取 PID 失败：" + ex.Message);
                TxtDebugStatus.Text = "读取 PID 失败：" + ex.Message;
            }
            finally
            {
                BtnReadPid.IsEnabled = true;
                _debugGate.Release();
            }
        }

        private async void BtnWritePid_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            bool save = CmbSavePid.SelectedIndex == 1;
            MessageBoxResult confirm = MessageBox.Show(this,
                "将写入 PID 参数" + (save ? "并掉电保存" : "（只本次生效）") + "，确认？",
                "修改 PID", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.OK) return;
            if (!_debugGate.Wait(0)) { AppendLog("写入 PID：上一条命令还在执行"); return; }

            try
            {
                uint kp1 = (uint)ClampLong(GetLong(TxtKp1, 0), 0, uint.MaxValue);
                uint kp2 = (uint)ClampLong(GetLong(TxtKp2, 0), 0, uint.MaxValue);
                uint kp3 = (uint)ClampLong(GetLong(TxtKp3, 0), 0, uint.MaxValue);
                uint ki = (uint)ClampLong(GetLong(TxtKi, 0), 0, uint.MaxValue);

                byte[] data = new byte[18];
                data[0] = 0xC3;
                data[1] = (byte)(save ? 1 : 0);
                PutU32(data, 2, kp1);
                PutU32(data, 6, kp2);
                PutU32(data, 10, kp3);
                PutU32(data, 14, ki);

                ApplyDebugMotorSettings();
                await Task.Run(delegate { SendCommandChecked(0x4A, data); });
                AppendLog("PID 参数已写入" + (save ? "（掉电保存）" : "（仅本次生效）"));
                TxtDebugStatus.Text = "PID 写入成功";
            }
            catch (Exception ex)
            {
                AppendLog("写入 PID 失败：" + ex.Message);
                TxtDebugStatus.Text = "写入 PID 失败：" + ex.Message;
            }
            finally
            {
                _debugGate.Release();
            }
        }

        // ==================== 版本 / 通信 ====================

        private async void BtnReadVersion_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            if (!_debugGate.Wait(0)) { AppendLog("读取版本：上一条命令还在执行"); return; }

            BtnReadVersion.IsEnabled = false;
            try
            {
                ApplyDebugMotorSettings();
                string report = await Task.Run(delegate { return BuildVersionReport(); });
                TxtVersionInfo.Text = report;
                AppendLog("版本 / 选项 / IO 读取完成");
                TxtDebugStatus.Text = "版本 / 选项 / IO 读取完成";
            }
            catch (Exception ex)
            {
                AppendLog("读取版本失败：" + ex.Message);
                TxtDebugStatus.Text = "读取版本失败：" + ex.Message;
            }
            finally
            {
                BtnReadVersion.IsEnabled = true;
                _debugGate.Release();
            }
        }

        /// <summary>0x1F/0x1A/0x3D 在部分固件上不支持，逐项容错显示。</summary>
        private string BuildVersionReport()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("地址 " + _debugMotor.Address + " · 固件选择 "
                + (_debugMotor.Firmware == ZdtFirmware.X ? "X" : "Emm5.0"));

            try
            {
                ZdtVersionInfo version = _debugMotor.ReadVersion();
                sb.AppendLine("版本 0x1F：固件 " + version.FirmwareText + "，硬件 " + version.HardwareText);
            }
            catch (Exception ex)
            {
                sb.AppendLine("版本 0x1F：失败（" + ex.Message + "）");
                try
                {
                    ZdtFrame frame = _debugMotor.SendRaw(0x1F);
                    sb.AppendLine("  原始数据：" + ZdtProtocol.ToHexString(frame.Data));
                }
                catch (Exception rawEx)
                {
                    sb.AppendLine("  原始读取也失败：" + rawEx.Message);
                }
            }

            try
            {
                ZdtOptions options = _debugMotor.ReadOptions();
                sb.AppendLine("选项 0x1A：0x" + options.Raw.ToString("X2")
                    + " · " + (options.IsEmmFirmware ? "Emm" : "X")
                    + " · " + (options.IsClosedLoop ? "闭环" : "开环")
                    + " · " + (options.Is09DegreeMotor ? "0.9° 电机" : "1.8° 电机")
                    + (options.KeyLocked ? " · 按键锁定" : ""));
            }
            catch (Exception ex)
            {
                sb.AppendLine("选项 0x1A：不支持或无应答（" + ex.Message + "）");
            }

            try
            {
                ZdtIoStatus io = _debugMotor.ReadIoStatus();
                sb.AppendLine("IO 0x3D：0x" + io.Raw.ToString("X2")
                    + " · En=" + (io.EnPinHigh ? "高" : "低")
                    + " · Stp=" + (io.StepPinHigh ? "高" : "低")
                    + " · Dir=" + (io.DirPinHigh ? "高" : "低"));
            }
            catch (Exception ex)
            {
                sb.AppendLine("IO 0x3D：不支持或无应答（" + ex.Message + "）");
            }

            return sb.ToString().TrimEnd();
        }

        private async void BtnTestComm_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            if (!_debugGate.Wait(0)) { AppendLog("通信测试：上一条命令还在执行"); return; }

            BtnTestComm.IsEnabled = false;
            try
            {
                ApplyDebugMotorSettings();
                byte address = _debugMotor.Address;
                string report = await Task.Run(delegate
                {
                    try
                    {
                        ZdtMotorStatus motor = _debugMotor.ReadMotorStatus();
                        string text = "地址 " + address + " 应答正常，电机状态 0x" + motor.Raw.ToString("X2");
                        try
                        {
                            ZdtHomingStatus homing = _debugMotor.ReadHomingStatus();
                            text += "，回零状态 0x" + homing.Raw.ToString("X2");
                        }
                        catch { }
                        return text;
                    }
                    catch (Exception ex)
                    {
                        return "地址 " + address + " 无应答：" + ex.Message;
                    }
                });

                AppendLog("通信测试 → " + report);
                TxtDebugStatus.Text = report;
                bool ok = report.Contains("正常");
                MessageBox.Show(this, report, "通信测试", MessageBoxButton.OK,
                    ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            finally
            {
                BtnTestComm.IsEnabled = true;
                _debugGate.Release();
            }
        }

        private async void BtnScan_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureOpen()) return;
            if (!_debugGate.Wait(0)) { AppendLog("扫描地址：上一条命令还在执行"); return; }

            BtnScan.IsEnabled = false;
            _statusTimer.Stop();
            try
            {
                ApplyDebugMotorSettings();
                byte original = _debugMotor.Address;
                List<string> found = await Task.Run(delegate
                {
                    List<string> list = new List<string>();
                    int oldTimeout = _bus.TimeoutMs;
                    _bus.TimeoutMs = 120;
                    try
                    {
                        for (byte address = 1; address <= 16; address++)
                        {
                            _debugMotor.Address = address;
                            try
                            {
                                ZdtMotorStatus status = _debugMotor.ReadMotorStatus();
                                list.Add(address + "（状态 0x" + status.Raw.ToString("X2") + "）");
                            }
                            catch { }
                        }
                    }
                    finally
                    {
                        _debugMotor.Address = original;
                        _bus.TimeoutMs = oldTimeout;
                    }
                    return list;
                });

                if (found.Count == 0)
                {
                    AppendLog("地址扫描 1~16：无应答");
                    MessageBox.Show(this, "1~16 地址都没有应答。\r\n请检查 A/B 线、终端电阻、供电和波特率。",
                        "扫描地址", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    string text = "有应答的地址：\r\n" + string.Join("\r\n", found.ToArray());
                    AppendLog("地址扫描 → " + string.Join("，", found.ToArray()));
                    MessageBox.Show(this, text, "扫描地址", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                AppendLog("扫描地址失败：" + ex.Message);
            }
            finally
            {
                BtnScan.IsEnabled = true;
                _debugGate.Release();
                UpdateLiveTimer();
            }
        }

        /// <summary>发送写命令并按需检查应答；必须在后台线程调用。</summary>
        private void SendCommandChecked(byte functionCode, byte[] data)
        {
            byte[] frame = ZdtProtocol.BuildFrame(_debugMotor.Address, functionCode, _bus.ChecksumMode, data);
            if (!_bus.WaitForAck)
            {
                _link.WriteOnly(frame);
                return;
            }

            ZdtFrame response = _link.SendCommand(frame, functionCode);
            if (response.IsError) throw DeviceError(response);
        }

        private static Exception DeviceError(ZdtFrame frame)
        {
            byte code = frame.Data != null && frame.Data.Length > 0 ? frame.Data[0] : (byte)0;
            return new ZdtDeviceException(code, "驱动器返回错误码 0x" + code.ToString("X2"));
        }

        // ==================== 日志 ====================

        private void OnTrace(string line)
        {
            if (ChkTrace.IsChecked != true) return;
            AppendLog("通信 " + line);
        }

        private void ChkTrace_Changed(object sender, RoutedEventArgs e)
        {
            AppendLog("显示通信帧：" + (ChkTrace.IsChecked == true ? "开" : "关"));
        }

        private void BtnClearLog_Click(object sender, RoutedEventArgs e)
        {
            TxtLog.Clear();
        }

        /// <summary>线程安全日志；后台线程调用时自动切回界面线程。</summary>
        private void AppendLog(string text)
        {
            if (_closing) return;
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action<string>(AppendLog), text); } catch { }
                return;
            }

            try
            {
                if (TxtLog.Text.Length > 200000) TxtLog.Clear();
                TxtLog.AppendText(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text + Environment.NewLine);
                TxtLog.ScrollToEnd();
            }
            catch { }
        }

        // ==================== 配置 ====================

        private string ConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini"); }
        }

        private static AxisSettings CreateRotarySettings()
        {
            AxisSettings s = new AxisSettings();
            s.Name = "旋转轴";
            s.IsLinear = false;
            s.Address = 1;
            s.UnitsPerRev = 360.0;
            s.Min = -3600;
            s.Max = 3600;
            return s;
        }

        private static AxisSettings CreateLinearSettings()
        {
            AxisSettings s = new AxisSettings();
            s.Name = "推动轴";
            s.IsLinear = true;
            s.Address = 2;
            s.UnitsPerRev = 5.0;
            s.Min = -500;
            s.Max = 500;
            return s;
        }

        private void LoadConfig()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return;

                Dictionary<string, string> dict = ReadIni(ConfigPath);
                string value;

                if (dict.TryGetValue("port", out value) && value.Length > 0)
                {
                    if (!CmbPort.Items.Contains(value)) CmbPort.Items.Add(value);
                    CmbPort.Text = value;
                }
                if (dict.TryGetValue("baud", out value) && value.Length > 0) SelectBaud(value);
                if (dict.TryGetValue("debug.address", out value)) TxtAddress.Text = value;
                if (dict.TryGetValue("debug.firmware", out value))
                    CmbDebugFirmware.SelectedIndex = ClampInt(GetInt(dict, "debug.firmware", 0), 0, 1);
                if (dict.TryGetValue("debug.checksum", out value))
                    CmbChecksum.SelectedIndex = ClampInt(GetInt(dict, "debug.checksum", 0), 0, 2);
                if (dict.TryGetValue("debug.waitack", out value))
                    ChkWaitAck.IsChecked = GetInt(dict, "debug.waitack", 1) != 0;

                RotaryCard.LoadSettings(ReadAxisConfig(dict, "rotary", RotaryCard.CollectSettings()));
                LinearCard.LoadSettings(ReadAxisConfig(dict, "linear", LinearCard.CollectSettings()));
            }
            catch (Exception ex)
            {
                AppendLog("读取配置失败：" + ex.Message);
            }
        }

        private void SelectBaud(string text)
        {
            for (int i = 0; i < CmbBaud.Items.Count; i++)
            {
                ComboBoxItem item = CmbBaud.Items[i] as ComboBoxItem;
                if (item != null && Convert.ToString(item.Content) == text)
                {
                    CmbBaud.SelectedIndex = i;
                    return;
                }
            }

            ComboBoxItem added = new ComboBoxItem();
            added.Content = text;
            CmbBaud.Items.Add(added);
            CmbBaud.SelectedIndex = CmbBaud.Items.Count - 1;
        }

        /// <summary>兼容旧版 config.ini：没有 microstep 时用 ppr 反推，没有 accemm/accx 时沿用 acc。</summary>
        private static AxisSettings ReadAxisConfig(Dictionary<string, string> dict, string prefix, AxisSettings def)
        {
            AxisSettings s = def.Clone();
            s.Address = (byte)ClampInt(GetInt(dict, prefix + ".address", def.Address), 1, 255);
            s.Firmware = GetInt(dict, prefix + ".firmware", def.Firmware == ZdtFirmware.X ? 1 : 0) == 1
                ? ZdtFirmware.X : ZdtFirmware.Emm;

            int ppr = GetInt(dict, prefix + ".ppr", 0);
            int fromPpr = ppr > 0 ? (int)Math.Round(ppr / (360.0 / def.StepAngleDegrees)) : def.Microstep;
            s.Microstep = ClampInt(GetInt(dict, prefix + ".microstep", fromPpr), 1, 256);

            int stepDefault = Math.Abs(def.StepAngleDegrees - 0.9) < 0.01 ? 1 : 0;
            s.StepAngleDegrees = GetInt(dict, prefix + ".step", stepDefault) == 1 ? 0.9 : 1.8;
            s.UnitsPerRev = ClampDouble(GetDouble(dict, prefix + ".units", def.UnitsPerRev), 0.001, 100000.0);
            s.Invert = GetInt(dict, prefix + ".invert", def.Invert ? 1 : 0) != 0;
            s.UseLimits = GetInt(dict, prefix + ".limits", def.UseLimits ? 1 : 0) != 0;
            s.Min = GetDouble(dict, prefix + ".min", def.Min);
            s.Max = GetDouble(dict, prefix + ".max", def.Max);
            s.SpeedRpm = ClampInt(GetInt(dict, prefix + ".speed", def.SpeedRpm), 1, 3000);

            int oldAcc = GetInt(dict, prefix + ".acc", -1);
            s.EmmAcceleration = ClampInt(GetInt(dict, prefix + ".accemm", oldAcc >= 0 ? oldAcc : def.EmmAcceleration), 0, 65535);
            s.AccelerationRpmPerSecond = ClampInt(GetInt(dict, prefix + ".accx", oldAcc >= 0 ? oldAcc : def.AccelerationRpmPerSecond), 0, 65535);
            s.HomingMode = (byte)ClampInt(GetInt(dict, prefix + ".home", def.HomingMode), 0, 5);
            return s;
        }

        private void SaveConfig()
        {
            List<string> lines = new List<string>();
            lines.Add("port=" + (CmbPort.Text ?? "").Trim());
            lines.Add("baud=" + (CmbBaud.Text ?? "115200").Trim());
            lines.Add("debug.address=" + GetDebugAddress());
            lines.Add("debug.firmware=" + (GetDebugFirmware() == ZdtFirmware.X ? 1 : 0));
            lines.Add("debug.checksum=" + CmbChecksum.SelectedIndex);
            lines.Add("debug.waitack=" + (ChkWaitAck.IsChecked == true ? 1 : 0));
            AppendAxisConfig(lines, "rotary", RotaryCard.CollectSettings());
            AppendAxisConfig(lines, "linear", LinearCard.CollectSettings());
            File.WriteAllLines(ConfigPath, lines.ToArray());
        }

        private static void AppendAxisConfig(List<string> lines, string prefix, AxisSettings s)
        {
            lines.Add(prefix + ".address=" + s.Address);
            lines.Add(prefix + ".firmware=" + (s.Firmware == ZdtFirmware.X ? 1 : 0));
            lines.Add(prefix + ".microstep=" + s.Microstep);
            lines.Add(prefix + ".step=" + (Math.Abs(s.StepAngleDegrees - 0.9) < 0.01 ? 1 : 0));
            lines.Add(prefix + ".units=" + s.UnitsPerRev.ToString("R", CultureInfo.InvariantCulture));
            lines.Add(prefix + ".invert=" + (s.Invert ? 1 : 0));
            lines.Add(prefix + ".limits=" + (s.UseLimits ? 1 : 0));
            lines.Add(prefix + ".min=" + s.Min.ToString("R", CultureInfo.InvariantCulture));
            lines.Add(prefix + ".max=" + s.Max.ToString("R", CultureInfo.InvariantCulture));
            lines.Add(prefix + ".speed=" + s.SpeedRpm);
            lines.Add(prefix + ".accemm=" + s.EmmAcceleration);
            lines.Add(prefix + ".accx=" + s.AccelerationRpmPerSecond);
            lines.Add(prefix + ".home=" + s.HomingMode);
        }

        private static Dictionary<string, string> ReadIni(string path)
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                int idx = lines[i].IndexOf('=');
                if (idx <= 0) continue;
                dict[lines[i].Substring(0, idx).Trim()] = lines[i].Substring(idx + 1).Trim();
            }
            return dict;
        }

        private static int GetInt(Dictionary<string, string> dict, string key, int def)
        {
            string value;
            int result;
            if (dict.TryGetValue(key, out value)
                && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
                return result;
            return def;
        }

        private static double GetDouble(Dictionary<string, string> dict, string key, double def)
        {
            string value;
            double result;
            if (dict.TryGetValue(key, out value)
                && (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                    || double.TryParse(value, out result)))
                return result;
            return def;
        }

        // ==================== 关闭 ====================

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            _closing = true;
            try { _statusTimer.Stop(); } catch { }

            bool gateFree = false;
            try { gateFree = _debugGate.Wait(1500); } catch { }
            if (gateFree) _debugGate.Release();

            try { RotaryCard.StopForClose(); } catch { }
            try { LinearCard.StopForClose(); } catch { }
            try { SaveConfig(); } catch { }

            try { RotaryCard.Shutdown(); } catch { }
            try { LinearCard.Shutdown(); } catch { }
            try
            {
                if (_debugMotor != null)
                {
                    _debugMotor.Dispose();
                    _debugMotor = null;
                }
            }
            catch { }
            try { _link.Dispose(); } catch { }
            try { _bus.Close(); } catch { }
        }

        // ==================== 工具方法 ====================

        private static int GetInt(TextBox box, int def)
        {
            int value;
            return box != null && int.TryParse((box.Text ?? "").Trim(), out value) ? value : def;
        }

        private static long GetLong(TextBox box, long def)
        {
            long value;
            return box != null && long.TryParse((box.Text ?? "").Trim(), out value) ? value : def;
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static long ClampLong(long value, long min, long max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static double ClampDouble(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static ushort U16(byte[] data, int offset)
        {
            return (ushort)((data[offset] << 8) | data[offset + 1]);
        }

        private static uint U32(byte[] data, int offset)
        {
            return ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16)
                 | ((uint)data[offset + 2] << 8) | data[offset + 3];
        }

        private static void PutU16(byte[] data, int offset, int value)
        {
            data[offset] = (byte)(value >> 8);
            data[offset + 1] = (byte)value;
        }

        private static void PutU32(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)(value >> 24);
            data[offset + 1] = (byte)(value >> 16);
            data[offset + 2] = (byte)(value >> 8);
            data[offset + 3] = (byte)value;
        }
    }
}
