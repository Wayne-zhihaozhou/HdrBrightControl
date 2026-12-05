using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace HdrBrightControl
{
    /// <summary>
    /// 鼠标闲置黑屏：超过设定时间没有任何输入时，用纯黑（#000000）置顶窗口覆盖所有显示器并隐藏鼠标指针；
    /// 检测到鼠标活动立即恢复显示。OLED 电视上纯黑像素不发光，等效于真黑屏。
    /// 方案说明：不用 SC_MONITORPOWER（电视会显示"无信号"画面，非纯黑），
    /// 也不用电视亮度 0（只是亮度映射，像素值不一定为 0）；纯黑覆盖窗可严格保证像素为 000000。
    /// 闲置判定使用 GetLastInputInfo：鼠标移动/按键/滚轮均算活动，键盘输入也会阻止黑屏（避免打字时误黑屏）。
    /// 排除场景（看视频等鼠标不动但需要看屏幕的情况）：
    /// 1. 系统存在"显示器保持"电源请求（PowerGetActiveRequests）：播放器/浏览器播视频、演示、游戏等
    ///    会通过 SetThreadExecutionState(ES_DISPLAY_REQUIRED) 或 PowerCreateRequest 声明该请求；
    /// 2. 前台窗口铺满整个显示器（真全屏，容差 2px）：覆盖未声明电源请求的全屏播放/演示软件。
    /// </summary>
    internal sealed class IdleBlackScreenService : IDisposable
    {
        private const int PollIntervalMs = 250;
        private const int KeepTopmostIntervalMs = 1000;
        private const int MinTimeoutSeconds = 10;
        private const int MaxTimeoutSeconds = 3600;

        private const int WM_SETCURSOR = 0x0020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private static readonly IntPtr HWND_TOPMOST = new(-1);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        [DllImport("user32.dll")]
        private static extern IntPtr SetCursor(IntPtr cursor);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr CreateCursor(
            IntPtr instance, int xHotSpot, int yHotSpot, int width, int height, byte[] andMask, byte[] xorMask);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyCursor(IntPtr cursor);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? moduleName);

        // 电源请求：RequestType=0 即 PowerRequestDisplayRequired（显示器保持常亮）。
        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveRequests(int requestType, out IntPtr requestList, out uint count, uint flags);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out RECT rect);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

        private const int DWMWA_CLOAKED = 14;
        private const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        private readonly Action<string> _log;
        private readonly Func<(bool Enabled, int TimeoutSeconds)> _readSettings;
        private readonly Control _host = new();
        private readonly object _gate = new();
        private readonly List<BlackOverlay> _overlays = new();

        private Thread? _thread;
        private volatile bool _running;
        private volatile bool _desiredBlack;
        private bool _disposed;

        private System.Windows.Forms.Timer? _keepTopmost;
        private IntPtr _blankCursor;
        private Cursor? _blankCursorWrapper;
        private bool _shown;
        private bool? _lastEnabled;
        private bool _lastSuppressed;

        public IdleBlackScreenService(Action<string> log, Func<(bool Enabled, int TimeoutSeconds)> readSettings)
        {
            _log = log;
            _readSettings = readSettings;
            // 在 UI 线程上先创建宿主句柄，供后台线程 BeginInvoke 使用。
            _ = _host.Handle;
        }

        public void Start()
        {
            lock (_gate)
            {
                if (_disposed || _thread != null) return;
                _running = true;
                _thread = new Thread(Loop) { IsBackground = true, Name = "IdleBlackScreen" };
                _thread.Start();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _running = false;
            _desiredBlack = false;

            if (_host.IsHandleCreated && _host.InvokeRequired)
            {
                try { _host.Invoke(new Action(Cleanup)); } catch { }
            }
            else
            {
                Cleanup();
            }
            _host.Dispose();
        }

        private void Loop()
        {
            while (_running)
            {
                try
                {
                    PollOnce();
                }
                catch (Exception ex)
                {
                    _log("闲置黑屏检测异常：" + ex.Message);
                }
                Thread.Sleep(PollIntervalMs);
            }
        }

        private void PollOnce()
        {
            var (enabled, timeoutSeconds) = _readSettings();

            if (enabled != _lastEnabled)
            {
                _lastEnabled = enabled;
                _log(enabled ? "开关已开启 – 开始鼠标闲置黑屏检测。" : "开关已关闭 – 暂停鼠标闲置黑屏检测。");
            }

            long timeoutMs = (long)Math.Clamp(timeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds) * 1000;
            bool desired = false;
            if (enabled && IdleMilliseconds() >= timeoutMs)
            {
                // 闲置已超时，但看视频/全屏演示等场景下鼠标不动是正常的，需要排除。
                bool suppressed = ShouldSuppressBlack(out string reason);
                desired = !suppressed;
                if (suppressed && !_lastSuppressed)
                    _log($"闲置已超时，但检测到{reason} – 暂不黑屏。");
                else if (!suppressed && _lastSuppressed)
                    _log("视频/全屏等排除条件已解除 – 恢复闲置黑屏判定。");
                _lastSuppressed = suppressed;
            }
            else
            {
                _lastSuppressed = false;
            }
            if (desired == _desiredBlack) return;

            _desiredBlack = desired;
            try
            {
                _host.BeginInvoke(new Action(ApplyDesiredState));
            }
            catch { }
        }

        private static long IdleMilliseconds()
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref info)) return 0;
            // unchecked 相减可正确处理 TickCount 约 49.7 天的回绕。
            return unchecked((uint)Environment.TickCount - info.dwTime);
        }

        /// <summary>
        /// 判断是否应排除黑屏：有程序声明"显示器保持"电源请求（典型：视频播放、演示、游戏），
        /// 或前台窗口为铺满显示器的真全屏窗口。
        /// </summary>
        private static bool ShouldSuppressBlack(out string reason)
        {
            if (HasDisplayPowerRequest())
            {
                reason = "有程序请求保持显示器常亮（视频播放/演示等）";
                return true;
            }
            if (IsForegroundFullscreen())
            {
                reason = "前台为全屏窗口（视频/演示等）";
                return true;
            }
            reason = string.Empty;
            return false;
        }

        private static bool HasDisplayPowerRequest()
        {
            // 只需要数量，不解析请求内容；缓冲区由系统分配，须 LocalFree。
            uint status = PowerGetActiveRequests(0 /* PowerRequestDisplayRequired */, out IntPtr list, out uint count, 0);
            if (list != IntPtr.Zero) LocalFree(list);
            return status == 0 && count > 0;
        }

        private static bool IsForegroundFullscreen()
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId) return false;

            // 挂起的 UWP 窗口可能被 DWM 隐藏（cloaked），不算全屏。
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return false;

            // 桌面/任务栏等 shell 基础窗口不算全屏应用。
            var className = new StringBuilder(64);
            if (GetClassName(hwnd, className, className.Capacity) > 0)
            {
                string cls = className.ToString();
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                    return false;
            }

            if (!GetWindowRect(hwnd, out RECT rect)) return false;
            IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return false;
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref info)) return false;

            // 窗口矩形覆盖整个显示器（含非客户区），容差 2px。
            // 普通最大化窗口受任务栏工作区限制，底边达不到显示器底边，不会误判。
            const int tolerance = 2;
            return rect.Left <= info.rcMonitor.Left + tolerance &&
                   rect.Top <= info.rcMonitor.Top + tolerance &&
                   rect.Right >= info.rcMonitor.Right - tolerance &&
                   rect.Bottom >= info.rcMonitor.Bottom - tolerance;
        }

        // 以下方法均在 UI 线程执行。
        private void ApplyDesiredState()
        {
            if (_disposed) return;
            if (_desiredBlack) ShowBlack();
            else HideBlack();
        }

        private void ShowBlack()
        {
            if (_shown) return;

            EnsureBlankCursor();
            foreach (var screen in Screen.AllScreens)
            {
                var overlay = new BlackOverlay(screen.Bounds, _blankCursorWrapper!);
                _overlays.Add(overlay);
                overlay.Show();
            }
            _shown = true;

            if (_keepTopmost == null)
            {
                _keepTopmost = new System.Windows.Forms.Timer { Interval = KeepTopmostIntervalMs };
                _keepTopmost.Tick += OnKeepTopmost;
            }
            _keepTopmost.Start();
            SetCursor(_blankCursor);

            _log($"已超过设定时间无输入 – 进入黑屏模式（{_overlays.Count} 个显示器覆盖纯黑 #000000，鼠标已隐藏）。");
        }

        private void HideBlack()
        {
            if (!_shown) return;
            _shown = false;

            _keepTopmost?.Stop();
            foreach (var overlay in _overlays)
            {
                overlay.Close();
                overlay.Dispose();
            }
            _overlays.Clear();

            _log("已恢复显示（检测到输入活动，或进入视频/全屏等排除场景）。");
        }

        private void OnKeepTopmost(object? sender, EventArgs e)
        {
            if (!_shown || _disposed) return;

            var screens = Screen.AllScreens;
            if (screens.Length != _overlays.Count)
            {
                // 显示器数量/布局变化：重建覆盖窗。
                foreach (var overlay in _overlays)
                {
                    overlay.Close();
                    overlay.Dispose();
                }
                _overlays.Clear();
                foreach (var screen in screens)
                {
                    var overlay = new BlackOverlay(screen.Bounds, _blankCursorWrapper!);
                    _overlays.Add(overlay);
                    overlay.Show();
                }
            }

            for (int i = 0; i < _overlays.Count; i++)
            {
                var overlay = _overlays[i];
                if (i < screens.Length && overlay.Bounds != screens[i].Bounds)
                    overlay.Bounds = screens[i].Bounds;

                // 周期性重申置顶，防止其他置顶窗口盖住黑屏；同时重申透明光标。
                SetWindowPos(overlay.Handle, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            SetCursor(_blankCursor);
        }

        private void EnsureBlankCursor()
        {
            if (_blankCursor != IntPtr.Zero) return;

            // 32x32 全透明光标：AND 掩码全 1（保留背景），XOR 掩码全 0（不绘制任何像素）。
            var andMask = new byte[32 * 32 / 8];
            for (int i = 0; i < andMask.Length; i++) andMask[i] = 0xFF;
            var xorMask = new byte[32 * 32 / 8];

            _blankCursor = CreateCursor(GetModuleHandle(null), 0, 0, 32, 32, andMask, xorMask);
            if (_blankCursor != IntPtr.Zero)
            {
                _blankCursorWrapper = new Cursor(_blankCursor);
            }
            else
            {
                _blankCursorWrapper = Cursors.Default;
                _log("创建透明光标失败 – 黑屏期间鼠标指针可能仍然可见。");
            }
        }

        private void Cleanup()
        {
            _keepTopmost?.Stop();
            _keepTopmost?.Dispose();
            _keepTopmost = null;

            foreach (var overlay in _overlays)
            {
                overlay.Close();
                overlay.Dispose();
            }
            _overlays.Clear();
            _shown = false;

            _blankCursorWrapper?.Dispose();
            _blankCursorWrapper = null;
            if (_blankCursor != IntPtr.Zero)
            {
                DestroyCursor(_blankCursor);
                _blankCursor = IntPtr.Zero;
            }
        }

        /// <summary>
        /// 纯黑覆盖窗：无边框、不抢焦点、不进任务栏/Alt-Tab，鼠标在其上时始终显示透明光标。
        /// </summary>
        private sealed class BlackOverlay : Form
        {
            private readonly Cursor _blank;

            public BlackOverlay(Rectangle bounds, Cursor blank)
            {
                _blank = blank;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                AutoScaleMode = AutoScaleMode.None; // Bounds 直接使用物理像素，避免 DPI 缩放偏差。
                Bounds = bounds;
                BackColor = Color.Black;
                ForeColor = Color.Black;
                ShowInTaskbar = false;
                TopMost = true;
                Cursor = blank;
                TabStop = false;
            }

            protected override bool ShowWithoutActivation => true;

            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                    return cp;
                }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_SETCURSOR && _blank.Handle != IntPtr.Zero)
                {
                    SetCursor(_blank.Handle);
                    m.Result = new IntPtr(1);
                    return;
                }
                base.WndProc(ref m);
            }
        }
    }
}
