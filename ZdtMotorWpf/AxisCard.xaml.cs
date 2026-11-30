using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zdt.X42S;

namespace ZdtMotorWpf
{
    /// <summary>单轴卡片：软件位置、软限位、定位/点动/步进、回零、设零。</summary>
    public partial class AxisCard : UserControl
    {
        private IZdtSerialLink _link;
        private ZdtMotor _motor;
        private ZdtPoller _poller;
        private AxisSettings _settings = new AxisSettings();
        private long _softPosNative;
        private readonly object _sync = new object();

        private string _name = "轴";
        private bool _isLinear;
        private string _unit = "°";
        private string _fmt = "F2";

        private bool _connected;
        private bool _syncing;
        private volatile bool _jogging;
        private int _jogDir;
        private Thread _jogThread;
        private bool _online;
        private bool _shuttingDown;

        /// <summary>运行提示，主窗口订阅后写日志。</summary>
        public event Action<string> Log;

        public static readonly DependencyProperty AxisTitleProperty = DependencyProperty.Register(
            "AxisTitle", typeof(string), typeof(AxisCard), new PropertyMetadata("轴", OnAxisTitleChanged));

        public static readonly DependencyProperty LinearAxisProperty = DependencyProperty.Register(
            "LinearAxis", typeof(bool), typeof(AxisCard), new PropertyMetadata(false, OnLinearAxisChanged));

        public string AxisTitle
        {
            get { return (string)GetValue(AxisTitleProperty); }
            set { SetValue(AxisTitleProperty, value); }
        }

        public bool LinearAxis
        {
            get { return (bool)GetValue(LinearAxisProperty); }
            set { SetValue(LinearAxisProperty, value); }
        }

        private static void OnAxisTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            AxisCard card = d as AxisCard;
            if (card != null && card.LblTitle != null) card.LblTitle.Text = Convert.ToString(e.NewValue);
        }

        private static void OnLinearAxisChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            AxisCard card = d as AxisCard;
            if (card != null) card.ApplyLinearUi(e.NewValue is bool && (bool)e.NewValue);
        }

        public AxisCard()
        {
            InitializeComponent();
            SetConnected(false);
        }

        /// <summary>运行时由主窗口调用：接上共享串口链路并套用参数。</summary>
        public void Attach(IZdtSerialLink link, AxisSettings settings)
        {
            if (link == null) throw new ArgumentNullException("link");
            if (settings == null) throw new ArgumentNullException("settings");

            _link = link;
            _settings = settings.Clone();
            _softPosNative = 0;

            _motor = new ZdtMotor(link, _settings.Address, _settings.Firmware);
            BindMotorSettings();

            ApplyIdentity(settings);
            LoadSettings(settings);
            SetConnected(false);
        }

        private void ApplyIdentity(AxisSettings settings)
        {
            _name = settings.Name;
            _isLinear = settings.IsLinear;
            _unit = settings.Unit;
            _fmt = _isLinear ? "F3" : "F2";

            AxisTitle = settings.Name;
            LinearAxis = settings.IsLinear;

            LblTitle.Text = settings.Name + "（地址 " + settings.Address + "）";
            LblUnitsCaption.Text = _isLinear ? "每圈行程" : "每圈角度";
            LblUnitUnits.Text = _unit;
            LblUnitTarget.Text = _unit;
            LblUnitStep.Text = _unit;
            LblUnitLimit.Text = _unit;
            LblPosition.Text = (_isLinear ? "0.000 " : "0.00 ") + _unit;

            if (string.IsNullOrEmpty(TxtTarget.Text)) TxtTarget.Text = "0";
            if (string.IsNullOrEmpty(TxtStep.Text)) TxtStep.Text = _isLinear ? "0.1" : "1";
        }

        private void ApplyLinearUi(bool isLinear)
        {
            _isLinear = isLinear;
            _unit = isLinear ? "mm" : "°";
            _fmt = isLinear ? "F3" : "F2";
            if (LblUnitsCaption == null) return;
            LblUnitsCaption.Text = isLinear ? "每圈行程" : "每圈角度";
            LblUnitUnits.Text = _unit;
            LblUnitTarget.Text = _unit;
            LblUnitStep.Text = _unit;
            LblUnitLimit.Text = _unit;
            LblPosition.Text = (isLinear ? "0.000 " : "0.00 ") + _unit;
        }

        public AxisSettings CollectSettings()
        {
            AxisSettings s = new AxisSettings();
            s.Name = _name;
            s.IsLinear = _isLinear;
            s.Address = (byte)Clamp(GetInt(TxtAddress, 1), 1, 255);
            s.Firmware = SelectedFirmware;
            s.Microstep = Clamp(GetInt(TxtMicrostep, 16), 1, 256);
            s.StepAngleDegrees = SelectedStepAngle;
            s.UnitsPerRev = Math.Max(GetD(TxtUnits, 360), 0.001);
            s.Invert = ChkInvert.IsChecked == true;
            s.UseLimits = ChkUseLimits.IsChecked == true;
            s.Min = GetD(TxtMin, -3600);
            s.Max = GetD(TxtMax, 3600);
            s.SpeedRpm = Clamp(GetInt(TxtSpeed, 60), 1, 3000);
            s.HomingMode = (byte)Math.Max(0, Clamp(CmbHomeMode.SelectedIndex, 0, 5));

            AxisSettings old = _settings;
            s.EmmAcceleration = old != null ? old.EmmAcceleration : 150;
            s.AccelerationRpmPerSecond = old != null ? old.AccelerationRpmPerSecond : 2000;
            int acc = Clamp(GetInt(TxtAcc, 150), 0, 65535);
            if (s.Firmware == ZdtFirmware.Emm) s.EmmAcceleration = Clamp(acc, 0, 255);
            else s.AccelerationRpmPerSecond = acc;
            return s;
        }

        public void LoadSettings(AxisSettings settings)
        {
            if (settings == null) return;
            _settings = settings.Clone();

            _syncing = true;
            try
            {
                TxtAddress.Text = settings.Address.ToString();
                CmbFirmware.SelectedIndex = settings.Firmware == ZdtFirmware.X ? 1 : 0;
                TxtMicrostep.Text = settings.Microstep.ToString();
                CmbStepAngle.SelectedIndex = Math.Abs(settings.StepAngleDegrees - 0.9) < 0.01 ? 1 : 0;
                TxtUnits.Text = settings.UnitsPerRev.ToString("0.###", CultureInfo.InvariantCulture);
                TxtSpeed.Text = settings.SpeedRpm.ToString();
                ChkInvert.IsChecked = settings.Invert;
                ChkUseLimits.IsChecked = settings.UseLimits;
                TxtMin.Text = settings.Min.ToString("0.###", CultureInfo.InvariantCulture);
                TxtMax.Text = settings.Max.ToString("0.###", CultureInfo.InvariantCulture);
                CmbHomeMode.SelectedIndex = Clamp(settings.HomingMode, 0, 5);
                ApplyFirmwareUi();
            }
            finally
            {
                _syncing = false;
            }

            _settings = CollectSettings();
            BindMotorSettings();
            UpdateDerivedLabels();
            LblTitle.Text = _name + "（地址 " + (int)Clamp(GetInt(TxtAddress, 1), 1, 255) + "）";
        }

        private ZdtFirmware SelectedFirmware
        {
            get { return CmbFirmware.SelectedIndex == 1 ? ZdtFirmware.X : ZdtFirmware.Emm; }
        }

        private double SelectedStepAngle
        {
            get { return CmbStepAngle.SelectedIndex == 1 ? 0.9 : 1.8; }
        }

        private void ApplyFirmwareUi()
        {
            bool emm = SelectedFirmware == ZdtFirmware.Emm;
            LblAcc.Text = emm ? "加速度档位" : "加速(RPM/s)";
            int target = emm ? (int)Clamp(_settings.EmmAcceleration, 0, 255)
                             : Clamp(_settings.AccelerationRpmPerSecond, 0, 65535);
            bool old = _syncing;
            _syncing = true;
            TxtAcc.Text = target.ToString();
            _syncing = old;
        }

        private void UpdateDerivedLabels()
        {
            double ppr = 360.0 / SelectedStepAngle * GetInt(TxtMicrostep, 16);
            LblParamTitle.Text = string.Format("参数与换算（{0:F0} 脉冲/圈 · {1}）",
                ppr, SelectedFirmware == ZdtFirmware.Emm ? "Emm" : "X");
        }

        private void BindMotorSettings()
        {
            if (_motor == null || _settings == null) return;
            _motor.Address = _settings.Address;
            _motor.Firmware = _settings.Firmware;
            _motor.Microstep = Clamp(_settings.Microstep, 1, 256);
            _motor.MotorStepAngleDegrees = _settings.StepAngleDegrees <= 0 ? 1.8 : _settings.StepAngleDegrees;
            _motor.XPositionUnitDegrees = 0.1;
        }

        public void SetConnected(bool connected)
        {
            _connected = connected;
            ChkEnable.IsEnabled = connected;
            BtnMove.IsEnabled = connected;
            BtnStop.IsEnabled = connected;
            BtnJogNeg.IsEnabled = connected;
            BtnJogPos.IsEnabled = connected;
            BtnStepNeg.IsEnabled = connected;
            BtnStepPos.IsEnabled = connected;
            BtnHome.IsEnabled = connected;
            BtnHomeAbort.IsEnabled = connected;
            BtnSetZero.IsEnabled = connected;
            BtnClearPos.IsEnabled = connected;
            BtnResetStall.IsEnabled = connected;

            if (connected)
            {
                _online = false;
                StartPoller();
                LblStatus.Text = "等待应答…";
                LblStatus.Foreground = BrushFrom("WarnBrush", Color.FromRgb(178, 106, 0));
            }
            else
            {
                StopPoller();
                _jogging = false;
                _syncing = true;
                ChkEnable.IsChecked = false;
                _syncing = false;
                _online = false;
                LblStatus.Text = "未连接";
                LblStatus.Foreground = BrushFrom("MutedBrush", Color.FromRgb(107, 122, 140));
                LblActual.Text = "实际：--";
            }
        }

        private void StartPoller()
        {
            if (_motor == null) return;
            if (_poller == null)
            {
                _poller = new ZdtPoller(_motor, 300);
                _poller.Updated += Poller_Updated;
                _poller.Error += Poller_Error;
            }
            _poller.Start();
        }

        private void StopPoller()
        {
            if (_poller != null) _poller.Stop();
        }

        private void Poller_Updated(object sender, ZdtMotorSnapshot snapshot)
        {
            if (_shuttingDown || !_connected) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<object, ZdtMotorSnapshot>(Poller_Updated), sender, snapshot);
                return;
            }
            ApplySnapshot(snapshot);
        }

        private void Poller_Error(object sender, Exception exception)
        {
            if (_shuttingDown || !_connected) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<object, Exception>(Poller_Error), sender, exception);
                return;
            }
            bool wasOnline = _online;
            _online = false;
            LblStatus.Text = "离线（" + TinyMessage(exception) + "）";
            LblStatus.Foreground = BrushFrom("BadBrush", Color.FromRgb(192, 57, 43));
            LblActual.Text = "实际：--";
            if (wasOnline) Raise("轮询失败：" + exception.Message);
        }

        private void ApplySnapshot(ZdtMotorSnapshot snapshot)
        {
            _online = true;
            UpdatePositionLabel();

            ZdtMotorStatus m = snapshot.MotorStatus;
            ZdtHomingStatus h = snapshot.HomingStatus;

            string text = "在线";
            text += m.IsEnabled ? " · 已使能" : " · 未使能";
            text += m.PositionReached ? " · 到位" : " · 运动中";
            if (m.StallDetected) text += " · 堵转";
            if (m.StallProtection) text += " · 堵转保护";
            if (m.PowerLost) text += " · 掉电";
            if (m.LeftLimitActive) text += " · 左限位";
            if (m.RightLimitActive) text += " · 右限位";
            if (h.HomingInProgress) text += " · 回零中";
            if (h.HomingFailed) text += " · 回零失败";
            if (h.OverTemperature) text += " · 过温";
            if (h.OverCurrent) text += " · 过流";

            LblStatus.Text = text;
            bool fault = m.StallProtection || h.HomingFailed || h.OverTemperature || h.OverCurrent;
            LblStatus.Foreground = fault
                ? BrushFrom("BadBrush", Color.FromRgb(192, 57, 43))
                : (m.IsEnabled ? BrushFrom("GoodBrush", Color.FromRgb(30, 142, 62))
                               : BrushFrom("WarnBrush", Color.FromRgb(178, 106, 0)));

            double deg = snapshot.PositionDegrees;
            if (_isLinear)
            {
                double mm = deg / 360.0 * _settings.UnitsPerRev;
                LblActual.Text = string.Format("实际 {0:F3} mm（{1:F1}°）· 转速 {2:F0} RPM", mm, deg, snapshot.SpeedRpm);
            }
            else
            {
                LblActual.Text = string.Format("实际 {0:F2}° · 转速 {1:F0} RPM", deg, snapshot.SpeedRpm);
            }

            if (!_syncing && ChkEnable.IsChecked != m.IsEnabled)
            {
                _syncing = true;
                ChkEnable.IsChecked = m.IsEnabled;
                _syncing = false;
            }
        }

        private void UpdatePositionLabel()
        {
            double units;
            lock (_sync) units = NativeToUnits(_softPosNative);
            LblPosition.Text = units.ToString(_fmt) + " " + _unit;
        }

        // ==================== 原生单位换算 ====================

        private double NativePerRev
        {
            get
            {
                return _settings.Firmware == ZdtFirmware.Emm
                    ? 360.0 / _settings.StepAngleDegrees * _settings.Microstep
                    : 3600.0;
            }
        }

        private long UnitsToNative(double units)
        {
            return (long)Math.Round(units * NativePerRev / _settings.UnitsPerRev);
        }

        private double NativeToUnits(long native)
        {
            return native * _settings.UnitsPerRev / NativePerRev;
        }

        private void SendNativeMove(long delta, bool sync)
        {
            if (delta == 0) return;
            long abs = Math.Abs(delta);
            if (abs > uint.MaxValue) throw new InvalidOperationException("单次位移超出驱动器可接收范围。");

            ZdtDirection dir = delta > 0 ? ZdtDirection.Cw : ZdtDirection.Ccw;
            uint magnitude = (uint)abs;
            int rpm = Clamp(_settings.SpeedRpm, 1, 3000);

            if (_settings.Firmware == ZdtFirmware.Emm)
            {
                byte acc = (byte)Clamp(_settings.EmmAcceleration, 0, 255);
                _motor.MovePositionEmm(dir, (ushort)rpm, acc, magnitude, ZdtMotionMode.RelativeToLastTarget, sync);
            }
            else
            {
                ushort acc = (ushort)Clamp(_settings.AccelerationRpmPerSecond, 0, 65535);
                ushort speedTenth = (ushort)Clamp(rpm * 10, 1, 30000);
                _motor.MovePositionXTrapezoid(dir, acc, acc, speedTenth, magnitude, ZdtMotionMode.RelativeToLastTarget, sync);
            }
        }

        private void CheckLimits(long targetNative)
        {
            AxisSettings s = _settings;
            if (s == null || !s.UseLimits) return;
            double value = NativeToUnits(targetNative);
            double lo = Math.Min(s.Min, s.Max);
            double hi = Math.Max(s.Min, s.Max);
            if (value < lo - 1e-9 || value > hi + 1e-9)
            {
                throw new InvalidOperationException(string.Format(
                    "目标 {0:F3} {1} 超出软限位 [{2:F3}, {3:F3}]", value, s.Unit, lo, hi));
            }
        }

        // ==================== 动作 ====================

        private void Enable(bool enable)
        {
            _motor.Address = _settings.Address;
            if (enable) _motor.Enable();
            else _motor.Disable();
            Raise(enable ? "电机已使能" : "电机已失能");
        }

        private void MoveTo(double target, bool absolute)
        {
            StopMotion();
            lock (_sync)
            {
                long targetNative = UnitsToNative(target);
                long delta = absolute ? targetNative - _softPosNative : targetNative;
                if (delta == 0)
                {
                    Raise("目标位置未变化");
                    return;
                }
                long newPos = _softPosNative + delta;
                CheckLimits(newPos);
                SendNativeMove(_settings.Invert ? -delta : delta, false);
                _softPosNative = newPos;
            }
            Raise(string.Format("{0}定位 {1} {2}", absolute ? "绝对" : "相对",
                target.ToString(_isLinear ? "F3" : "F2"), _unit));
        }

        private void StartJog(int direction)
        {
            if (direction == 0 || _jogging) return;
            _jogDir = direction;
            _jogging = true;

            Thread t = new Thread(JogLoop);
            t.IsBackground = true;
            t.Name = "ZdtWpfJog";
            _jogThread = t;
            t.Start();
        }

        private void StopJog()
        {
            _jogging = false;
            Thread t = _jogThread;
            if (t != null && t.IsAlive && t != Thread.CurrentThread) t.Join(300);
        }

        private void StopNow()
        {
            StopJog();
            _motor.Stop();
            Raise("已停止");
        }

        private void JogLoop()
        {
            double stepUnits;
            lock (_sync)
            {
                AxisSettings s = _settings;
                double unitsPerSecond = s.SpeedRpm / 60.0 * s.UnitsPerRev;
                if (unitsPerSecond <= 0) unitsPerSecond = s.UnitsPerRev;
                stepUnits = unitsPerSecond * 0.06;
                double minStep = s.IsLinear ? 0.02 : 0.1;
                if (stepUnits < minStep) stepUnits = minStep;
            }

            while (_jogging)
            {
                lock (_sync)
                {
                    if (!_jogging) break;
                    long stepNative = UnitsToNative(stepUnits);
                    if (stepNative < 1) stepNative = 1;
                    long nextNative = _softPosNative + _jogDir * stepNative;
                    try { CheckLimits(nextNative); }
                    catch (Exception)
                    {
                        _jogging = false;
                        Raise("已到软限位，点动停止");
                        break;
                    }
                    try
                    {
                        long delta = _jogDir * stepNative;
                        SendNativeMove(_settings.Invert ? -delta : delta, false);
                    }
                    catch (Exception ex)
                    {
                        _jogging = false;
                        Raise("点动失败：" + ex.Message);
                        break;
                    }
                    _softPosNative = nextNative;
                }
                Thread.Sleep(60);
            }
        }

        private void StopMotion()
        {
            StopJog();
            try { if (_connected) _motor.Stop(); } catch { }
            Thread.Sleep(30);
        }

        private string HomeCore(int timeoutMs)
        {
            StopMotion();
            byte mode;
            lock (_sync) mode = _settings.HomingMode;
            Thread.Sleep(50);

            ZdtActionResult result = _motor.Home((ZdtHomingMode)mode, false);
            if (result == ZdtActionResult.AlreadyAtOrigin)
            {
                ApplyHomed();
                return "已经在零点，电机未动作";
            }
            if (result == ZdtActionResult.Completed)
            {
                ApplyHomed();
                return "回零完成";
            }

            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            bool sawRunning = false;
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                ZdtHomingStatus hs;
                try { hs = _motor.ReadHomingStatus(); }
                catch (ZdtException) { Thread.Sleep(200); continue; }

                if (hs.HomingFailed) return "回零失败（驱动器状态 bit3=1）";
                if (hs.OverTemperature) return "回零失败：驱动过热保护";
                if (hs.OverCurrent) return "回零失败：过流保护";
                if (hs.HomingInProgress) sawRunning = true;

                if (!hs.HomingInProgress && (sawRunning || sw.ElapsedMilliseconds > 1500))
                {
                    try { _motor.ClearPosition(); } catch { }
                    ApplyHomed();
                    return "回零完成";
                }
                Thread.Sleep(200);
            }
            return "回零超时（" + (timeoutMs / 1000) + " 秒）";
        }

        private void ApplyHomed()
        {
            lock (_sync) _softPosNative = 0;
        }

        private void SetZero()
        {
            StopMotion();
            Thread.Sleep(30);
            _motor.ClearPosition();
            _motor.SetHomingZero(true);
            lock (_sync) _softPosNative = 0;
            Raise("已把当前位置设为单圈零点（掉电保存）");
        }

        private void ClearPosition()
        {
            StopMotion();
            Thread.Sleep(20);
            _motor.ClearPosition();
            lock (_sync) _softPosNative = 0;
            Raise("当前位置已清零");
        }

        private void ReleaseProtection()
        {
            _motor.ReleaseProtection();
            Raise("已发送解除堵转/过流保护");
        }

        // ==================== 主窗口调用 ====================

        public string HomeNow() { return HomeCore(60000); }
        public void Stop() { StopNow(); }

        public void AbortHome()
        {
            if (_motor == null || !_connected) return;
            _motor.AbortHoming();
            Raise("已发送中止回零");
        }

        public void StopForClose()
        {
            _jogging = false;
            Thread t = _jogThread;
            if (t != null && t.IsAlive && t != Thread.CurrentThread) t.Join(300);
            try { if (_connected && _motor != null) _motor.Stop(); } catch { }
        }

        public void Shutdown()
        {
            _shuttingDown = true;
            StopJog();
            if (_poller != null)
            {
                try { _poller.Stop(); } catch { }
                _poller.Dispose();
                _poller = null;
            }
            if (_motor != null)
            {
                _motor.Dispose();
                _motor = null;
            }
        }

        // ==================== 界面事件 ====================

        private void SettingsChanged(object sender, TextChangedEventArgs e) { SettingsChanged(); }
        private void SettingsChanged(object sender, RoutedEventArgs e) { SettingsChanged(); }
        private void SettingsChanged(object sender, SelectionChangedEventArgs e) { SettingsChanged(); }

        private void SettingsChanged()
        {
            if (_syncing) return;
            try
            {
                AxisSettings s = CollectSettings();
                lock (_sync)
                {
                    bool reset = s.Microstep != _settings.Microstep
                        || Math.Abs(s.StepAngleDegrees - _settings.StepAngleDegrees) > 1e-9
                        || Math.Abs(s.UnitsPerRev - _settings.UnitsPerRev) > 1e-9
                        || s.Firmware != _settings.Firmware;
                    _settings = s;
                    if (reset) _softPosNative = 0;
                }
                BindMotorSettings();
                UpdateDerivedLabels();
                LblTitle.Text = _name + "（地址 " + (int)Clamp(GetInt(TxtAddress, 1), 1, 255) + "）";
            }
            catch (Exception ex)
            {
                Raise("参数错误：" + ex.Message);
            }
        }

        private void FirmwareChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing) return;
            ApplyFirmwareUi();
            SettingsChanged();
        }

        private async void ChkEnable_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;
            bool want = ChkEnable.IsChecked == true;
            if (!_connected)
            {
                _syncing = true;
                ChkEnable.IsChecked = !want;
                _syncing = false;
                Raise("请先打开串口");
                return;
            }
            await RunAsync(want ? "使能" : "失能", delegate { Enable(want); });
        }

        private async void BtnMove_Click(object sender, RoutedEventArgs e)
        {
            double target = GetD(TxtTarget, 0);
            bool absolute = RdoAbs.IsChecked == true;
            await RunAsync("定位", delegate { MoveTo(target, absolute); });
            UpdatePositionLabel();
        }

        private async void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync("停止", StopNow);
        }

        private void BtnJogNeg_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!_connected) { Raise("请先打开串口"); return; }
            StartJog(-1);
        }

        private void BtnJogNeg_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e) { StopJog(); }
        private void BtnJogNeg_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) { StopJog(); }

        private void BtnJogPos_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!_connected) { Raise("请先打开串口"); return; }
            StartJog(1);
        }

        private void BtnJogPos_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e) { StopJog(); }
        private void BtnJogPos_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) { StopJog(); }

        private async void BtnStepNeg_Click(object sender, RoutedEventArgs e)
        {
            double step = GetD(TxtStep, 1);
            await RunAsync("步进", delegate { MoveTo(-step, false); });
            UpdatePositionLabel();
        }

        private async void BtnStepPos_Click(object sender, RoutedEventArgs e)
        {
            double step = GetD(TxtStep, 1);
            await RunAsync("步进", delegate { MoveTo(step, false); });
            UpdatePositionLabel();
        }

        private async void BtnHome_Click(object sender, RoutedEventArgs e)
        {
            if (!_connected) { Raise("请先打开串口"); return; }
            MessageBoxResult r = MessageBox.Show(Window.GetWindow(this),
                "将按“" + ((ComboBoxItem)CmbHomeMode.SelectedItem).Content + "”执行回零，轴会自行运动。\r\n确认现场安全后继续？",
                "回零确认", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (r != MessageBoxResult.OK) return;

            BtnHome.IsEnabled = false;
            try
            {
                string result = await Task.Run(delegate { return HomeCore(60000); });
                Raise("回零结果：" + result);
                UpdatePositionLabel();
                bool ok = result.Contains("完成") || result.Contains("零点");
                MessageBox.Show(Window.GetWindow(this), result, "回零", MessageBoxButton.OK,
                    ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Raise("回零失败：" + ex.Message);
            }
            finally
            {
                BtnHome.IsEnabled = _connected;
            }
        }

        private async void BtnHomeAbort_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync("中止回零", AbortHome);
        }

        private async void BtnSetZero_Click(object sender, RoutedEventArgs e)
        {
            if (!_connected) { Raise("请先打开串口"); return; }
            MessageBoxResult r = MessageBox.Show(Window.GetWindow(this),
                "把当前位置设为单圈零点，并写入驱动器掉电保存？",
                "设零确认", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
            await RunAsync("设零", SetZero);
            UpdatePositionLabel();
        }

        private async void BtnClearPos_Click(object sender, RoutedEventArgs e)
        {
            if (!_connected) { Raise("请先打开串口"); return; }
            MessageBoxResult r = MessageBox.Show(Window.GetWindow(this),
                "把当前位置清零？此操作不改变驱动器保存的单圈零点。",
                "位置清零", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
            await RunAsync("位置清零", ClearPosition);
            UpdatePositionLabel();
        }

        private async void BtnResetStall_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync("解除堵转", ReleaseProtection);
        }

        private async Task RunAsync(string title, Action action)
        {
            if (!_connected)
            {
                Raise("请先打开串口");
                return;
            }
            try
            {
                await Task.Run(action);
            }
            catch (Exception ex)
            {
                Raise(title + "失败：" + ex.Message);
            }
        }

        private void Raise(string text)
        {
            Action<string> handler = Log;
            if (handler != null) handler(text);
        }

        private Brush BrushFrom(string key, Color fallback)
        {
            try
            {
                object resource = TryFindResource(key);
                if (resource is Brush) return (Brush)resource;
            }
            catch { }
            return new SolidColorBrush(fallback);
        }

        private static string TinyMessage(Exception ex)
        {
            if (ex is ZdtTimeoutException) return "无应答";
            if (ex is ZdtDeviceException) return "驱动器拒绝";
            string text = ex.Message;
            return text.Length > 40 ? text.Substring(0, 40) + "…" : text;
        }

        private static int GetInt(TextBox box, int def)
        {
            int value;
            return box != null && int.TryParse((box.Text ?? "").Trim(), out value) ? value : def;
        }

        private static double GetD(TextBox box, double def)
        {
            double value;
            string text = box == null ? "" : (box.Text ?? "").Trim();
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.TryParse(text, out value) ? value : def;
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
