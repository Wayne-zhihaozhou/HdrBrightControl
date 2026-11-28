using System;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Threading;
using System.Threading.Tasks;

namespace HdrBrightControl
{
    /// <summary>
    /// Owns the tray icon, the background engine and (only while it is open) the settings window.
    /// There is no MainForm in the application context, so closing the window never ends the process; only "Exit" does.
    /// All status/UI updates are driven by events from the engine and OS instead of a polling timer.
    /// </summary>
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

        // One-shot dispose of the hidden window. Cancelled when the window reappears or Exit() runs.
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

            // The engine pushes status changes to this handler instead of a polling timer.
            _engine.StatusChanged += OnEngineStatusChanged;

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
            // Pause/resume automation without touching the window; the engine event drives any UI refresh.
            _engine.Paused = paused;
            _engine.Log("PAUSE", paused ? "自动化已暂停 – 不再自动切换 HDR。" : "自动化已重新启用。");
            if (_form is { IsDisposed: false, Visible: true }) _form.RefreshView();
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
            // Engine runs on a background thread; marshal back to the UI thread before touching controls.
            _dispatcher.BeginInvoke(UpdateTrayStatus);
        }

        private void UpdateTrayStatus()
        {
            var status = _engine.Status;
            _tray.UpdateState(status.HdrOn, status.Paused);

            // Keep the open settings window in sync without polling. The engine event drives this refresh.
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
            // One-shot dispose: hide for DisposeHiddenWindowAfterMs, then exit if still hidden. A pending dispose is cancelled when the window reappears or Exit() runs.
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
                // Re-show or Exit() cancelled the pending dispose -> window is still around.
                proceed = false;
            }

            if (!proceed || _exiting) return;

            // Only act if this dispose is still current (not superseded by a newer hide).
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
            // Re-showing cancels the pending one-shot dispose so a visible window is not torn down mid-use.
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

            // Cancel a pending one-shot dispose so choosing Exit (or re-hiding) cannot resurrect the process afterwards.
            CancelPendingDispose();

            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _engine.Stop();

            var form = _form;
            if (form is { IsDisposed: false })
            {
                form.AllowExit();
                form.Close();       // raises FormClosed -> OnFormClosed nulls the field + unsubscribes
                form.Dispose();     // local `form` stays valid after the event handler runs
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
