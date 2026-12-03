using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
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
            bool desired = enabled && IdleMilliseconds() >= timeoutMs;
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

            _log("检测到输入活动 – 已恢复显示。");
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
