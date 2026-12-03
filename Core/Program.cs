using System;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Threading;
using System.Threading.Tasks;

namespace HdrBrightControl
{
    internal sealed class TrayAppContext : ApplicationContext
    {
        private const int DisposeHiddenWindowAfterMs = 5000;

        private readonly HdrEngine _engine;
        private readonly TvBrightnessService _tvService;
        private readonly ITrayService _tray;
        private readonly IStartupManager _startup;
        private readonly SingleInstance _instance;
        private ForegroundFiller _filler = null!;
        private readonly Control _dispatcher = new();
        private readonly InputFocusMonitor _inputFocusMonitor;
        private readonly IdleBlackScreenService _idleBlackScreen;

        private CancellationTokenSource? _disposeTimer;

        private MainForm? _form;
        private bool _exiting;

        public ITrayService TrayService => _tray;

        public IStartupManager StartupManager => _startup;

        public TrayAppContext(HdrEngine engine, TvBrightnessService tvService, IStartupManager startup, SingleInstance instance)
        {
            _engine = engine;
            _filler = new ForegroundFiller(
                message => _engine.Log("WINDOW", message),
                () => _engine.NotifyForegroundChanged());

            _tvService = tvService;
            _startup = startup;
            _instance = instance;

            _tray = new TrayService(ShowMain, Exit);

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            _engine.StatusChanged += OnEngineStatusChanged;

            // 先创建 dispatcher 的窗口句柄，避免引擎线程在启动早期调用 BeginInvoke 时句柄尚未创建。
            EnsureDispatcherHandle();

            _inputFocusMonitor = new InputFocusMonitor(
                message => _engine.Log("FOCUS", message),
                () => _engine.Read(config => config.ForceChineseImeOnInput));
            _inputFocusMonitor.InputFocusEntered += OnInputFocusEntered;
            _inputFocusMonitor.Start();

            _idleBlackScreen = new IdleBlackScreenService(
                message => _engine.Log("IDLE", message),
                () => _engine.Read(config => (config.EnableIdleBlackScreen, config.IdleBlackScreenSeconds)));
            _idleBlackScreen.Start();

            _engine.Start();
            if (_startup.RefreshPath())
                _engine.Log("INFO", "\"开机自启动\"指向了旧位置 – 已更新为本程序。");

            ShowMain();
            StartListeningForActivation();
            UpdateTrayStatus();
            _filler.Enable(_engine.Read(config => config.EnableForegroundFullscreen));
        }

        private void StartListeningForActivation()
        {
            _ = _dispatcher.Handle;
            _instance.ListenForActivationRequests(_dispatcher, OnAnotherLaunchRequested);
        }

        private void OnAnotherLaunchRequested()
        {
            _engine.Log("INFO", "检测到再次启动 – 正在将窗口切换到前台。");
            ShowMain();
        }

        private void ShowMain()
        {
            if (_exiting) return;

            if (_form == null || _form.IsDisposed)
            {
                _form = new MainForm(_engine, SetPaused, _startup, _filler.Enable);
                _form.HiddenToTray += OnFormHidden;
                _form.VisibleChanged += OnFormVisibleChanged;
                _form.FormClosed += OnFormClosed;
            }
            _form.ShowFromTray();
        }

        private void SetPaused(bool paused)
        {
            _engine.Paused = paused;
            _engine.Log("PAUSE", paused ? "自动化已暂停 – 不再自动切换 HDR。" : "自动化已重新启用。");
            if (_form is { IsDisposed: false, Visible: true }) _form.RefreshView();
        }

        private void OnInputFocusEntered(object? sender, InputFocusEventArgs e)
        {
            if (_exiting) return;

            try
            {
                EnsureDispatcherHandle();
                _dispatcher.BeginInvoke(new Action(() => HandleInputFocus(e)));
            }
            catch { }
        }

        private void HandleInputFocus(InputFocusEventArgs info)
        {
            if (_exiting) return;
            if (!_engine.Read(config => config.ForceChineseImeOnInput)) return;

            // 前台窗口判断：命中「输入法」页规则且开关为关时不自动切换；未添加规则的程序兜底切换中文。
            if (!_engine.ShouldForceChineseIme(info.ProcessName))
            {
                _engine.Log("IME", $"前台程序 '{info.ProcessName}' 的输入法规则为关 – 跳过自动切换。");
                return;
            }

            _engine.Log("IME", $"开始强制中文输入法 – 进程 '{info.ProcessName}'，窗口 '{info.WindowTitle}'（检测方式 {info.Source}）。");
            var result = ImeSwitcher.ForceChinese(message => _engine.Log("IME", message));
            _engine.Log("IME", $"{(result.Ok ? "强制中文输入法成功" : "强制中文输入法失败")} – {result.Detail}。");
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _engine.InvalidateHdrState();

        private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;

            _engine.Log("INFO", "从睡眠中恢复 – 正在重新检查 HDR 状态。");
            _engine.InvalidateHdrState(resumed: true);
        }

        private void OnEngineStatusChanged(object? sender, EventArgs e)
        {
            EnsureDispatcherHandle();
            _dispatcher.BeginInvoke(UpdateTrayStatus);
        }

        // 确保 dispatcher 句柄已创建后再 BeginInvoke，避免在窗体句柄生成前抛出异常。
        private void EnsureDispatcherHandle()
        {
            if (!_dispatcher.IsHandleCreated) _ = _dispatcher.Handle;
        }

        private void UpdateTrayStatus()
        {
            var status = _engine.Status;
            _tray.UpdateState(status.HdrOn, status.Paused);

            if (_form is { IsDisposed: false, Visible: true }) _form.RefreshView();
        }

        private void CancelPendingDispose()
        {
            if (_disposeTimer == null) return;
            _disposeTimer.Cancel();
            _disposeTimer.Dispose();
            _disposeTimer = null;
        }

        private async void OnFormHidden(object? sender, EventArgs e)
        {
            CancelPendingDispose();

            var token = new CancellationTokenSource();
            _disposeTimer = token;

            bool proceed = true;
            try
            {
                await Task.Delay(DisposeHiddenWindowAfterMs, token.Token);
            }
            catch (OperationCanceledException)
            {
                proceed = false;
            }

            if (!proceed || _exiting) return;

            if (!ReferenceEquals(_disposeTimer, token)) return;

            var form = _form;
            _form = null;
            if (form == null) return;
            form.HiddenToTray -= OnFormHidden;
            form.AllowExit();
            form.Dispose();
        }

        private void OnFormVisibleChanged(object? sender, EventArgs e)
        {
            if (_form is { Visible: true }) CancelPendingDispose();
        }

        private void OnFormClosed(object? sender, EventArgs e)
        {
            var form = _form;
            _form = null;
            if (form == null) return;
            form.HiddenToTray -= OnFormHidden;
        }

        private void Exit()
        {
            if (_exiting) return;
            _exiting = true;

            CancelPendingDispose();

            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _inputFocusMonitor.InputFocusEntered -= OnInputFocusEntered;
            _inputFocusMonitor.Dispose();
            _idleBlackScreen.Dispose();
            _engine.Stop();

            var form = _form;
            if (form is { IsDisposed: false })
            {
                form.AllowExit();
                form.Close();
                form.Dispose();
            }
            _form = null;

            _filler.Dispose();
            _tray.Dispose();
            _dispatcher.Dispose();
            ExitThread();
        }
    }

    internal static class Program
    {
        private const string AppUserModelId = "Wayne-zhihaozhou.HdrBrightControl";
        private const string NotificationIconFileName = "app.ico";
        private const int NotificationIconSize = 64;

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        private static void SetTaskbarIdentity(string id)
        {
            try { SetCurrentProcessExplicitAppUserModelID(id); } catch { }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            SetTaskbarIdentity(AppUserModelId);

            using var instance = SingleInstance.TryStartPrimary();
            if (instance is null) return;

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            var engine = new HdrEngine();
            var keyStore = new DiskTvClientKeyStore(Path.GetDirectoryName(HdrEngine.ConfigPath) ?? AppContext.BaseDirectory);
            var tvService = new TvBrightnessService(engine, keyStore);
            TvCli.Initialize(tvService);
            TvClientKeyStore.Initialize(engine);

            var startupManager = new RegistryStartupManager();

            Application.ThreadException += (_, e) => engine.WriteLine($"ERROR  \u754c\u9762\u5f02\u5e38\uff1a{e.Exception}");
            AppDomain.CurrentDomain.UnhandledException += (_, e) => engine.WriteLine($"FATAL  {e.ExceptionObject}");

            var context = new TrayAppContext(engine, tvService, startupManager, instance);
            startupManager.RefreshPath();

            using (context)
            {
                Application.Run(context);
            }
        }
    }
}

