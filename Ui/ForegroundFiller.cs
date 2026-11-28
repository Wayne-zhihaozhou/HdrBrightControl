using System;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace HdrBrightControl
{
    /// <summary>
    /// Keeps the current foreground window in a windowed, screen-filling state: the window's client area is aligned to
    /// the top-left of its monitor and sized to the monitor's physical resolution. It is not exclusive fullscreen, so
    /// the taskbar remains visible. Foreground changes are observed through SetWinEventHook, as are external resizes, so
    /// everything here is event-driven - there is no polling timer. This app's own windows are skipped, so the settings
    /// UI stays normal-sized.
    /// </summary>
    internal sealed class ForegroundFiller : IDisposable
    {
        private const int ForegroundDebounceMs = 150;
        private const int RetryDelayMs = 600;

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_OBJECT_SIZECHANGED = 0x800A;
        private const uint EVENT_OBJECT_LOCATIONCHANGED = 0x800B;

        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        private const int SW_RESTORE = 9;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_ASYNCWINDOWPOS = 0x4000;

        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        private const int VK_MBUTTON = 0x04;

        private delegate void WinEventDelegate(
            IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint eventThread, uint eventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsZoomed(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out RECT rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr window, out RECT rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(IntPtr window, ref POINT point);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder className, int maxCount);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(
            uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback,
            uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;

            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint flags;
        }

        private readonly int _ownProcessId = Environment.ProcessId;
        private readonly Action<string>? _log;

        /// <summary>Hidden control used as a stable UI-thread marshal target for win-event callbacks.</summary>
        private readonly Control _host = new();
        private readonly WinEventDelegate _winEventCallback;

        /// <summary>Called on the UI thread whenever the foreground window changes, so the caller can wake its engine without polling.</summary>
        private readonly Action? _onForegroundChanged;

        // Event-driven debounce (not polling). ObserveForeground()/OnWinEvent() restart this on every rapid change so it
        // fires ApplyToForeground() exactly once, ~150ms after the final window settles - a one-shot delay per change.
        private CancellationTokenSource? _applyCts;

        // Event-driven resize safety net (not polling). Besides the foreground-switch hook, SetWinEventHook listens for
        // external location/size changes of the foreground window and re-applies geometry on demand: ApplyToForeground()
        // early-returns when the client already fills the monitor or during our own animated move, so it stays cheap.
        private IntPtr _resizeHook;

        private IntPtr _hook;
        private bool _enabled;
        private bool _disposed;

        private IntPtr _lastForeground;
        private long _foregroundChangedAt;
        private long _nextAttemptAt;
        private IntPtr _failedWindow;
        private int _failedError;

        public ForegroundFiller(Action<string>? log = null, Action? onForegroundChanged = null)
        {
            _log = log;
            _onForegroundChanged = onForegroundChanged;
            _winEventCallback = OnWinEvent;

            _ = _host.Handle;
        }

        /// <summary>Starts or stops managing the foreground window.</summary>
        public void Enable(bool enabled)
        {
            if (_disposed) return;

            if (enabled)
            {
                if (_enabled) return;
                _enabled = true;
                _lastForeground = IntPtr.Zero;
                _foregroundChangedAt = 0;
                _nextAttemptAt = 0;
                _failedWindow = IntPtr.Zero;

                _hook = SetWinEventHook(
                    EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventCallback,
                    0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);

                // Also listen for external resizes/moves of the foreground window, not just foreground switches.
                _resizeHook = SetWinEventHook(
                    EVENT_OBJECT_SIZECHANGED, EVENT_OBJECT_LOCATIONCHANGED, IntPtr.Zero, _winEventCallback,
                    0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);

                _log?.Invoke(_hook == IntPtr.Zero
                    ? "前台窗口铺满屏幕 – 已开启，但无法安装前台切换监听；会通过定时检查继续尝试。"
                    : "前台窗口铺满屏幕 – 已开启，切换前台窗口时会自动铺满其所在显示器。");

                ObserveForeground();
                return;
            }

            if (!_enabled) return;
            _enabled = false;
            _applyCts?.Cancel();

            if (_hook != IntPtr.Zero)
            {
                UnhookWinEvent(_hook);
                _hook = IntPtr.Zero;
            }

            if (_resizeHook != IntPtr.Zero)
            {
                UnhookWinEvent(_resizeHook);
                _resizeHook = IntPtr.Zero;
            }

            _failedWindow = IntPtr.Zero;
            _log?.Invoke("前台窗口铺满屏幕 – 已关闭。");
        }

        public void Dispose()
        {
            if (_disposed) return;
            Enable(false);
            _disposed = true;
            _applyCts?.Cancel();
            _applyCts = null;
            _host.Dispose();
        }

        private void OnWinEvent(
            IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint eventThread, uint eventTime)
        {
            if (!_enabled) return;

            // Out-of-context win-event callbacks arrive on the thread that installed the hook (the UI thread). The
            // BeginInvoke branch only guards against a callback arriving while Enable is called from another thread.
            if (eventType == EVENT_SYSTEM_FOREGROUND)
            {
                if (_host.IsHandleCreated && _host.InvokeRequired)
                    _host.BeginInvoke(new Action(ObserveForeground));
                else
                    ObserveForeground();
                // Wake the engine immediately so it re-evaluates HDR/brightness on the new foreground instead of polling.
                _onForegroundChanged?.Invoke();
                return;
            }

            // External location/size change of the foreground window: coalesce rapid events into one apply after settle.
            if (eventType == EVENT_OBJECT_SIZECHANGED || eventType == EVENT_OBJECT_LOCATIONCHANGED)
            {
                ScheduleApplyDebounce();
            }
        }

        /// <summary>Cancels any pending debounce and schedules a single ApplyToForeground ~150ms after the last event.</summary>
        private void ScheduleApplyDebounce()
        {
            _applyCts?.Cancel();
            var cts = new CancellationTokenSource();
            _applyCts = cts;

            Task.Delay(ForegroundDebounceMs, cts.Token)
                .ContinueWith(
                    _ =>
                    {
                        if (cts.IsCancellationRequested || !_enabled || _disposed) return;
                        if (_host.IsHandleCreated && _host.InvokeRequired)
                            _host.Invoke(new Action(ApplyToForeground));
                        else
                            ApplyToForeground();
                    },
                    CancellationToken.None);
        }

        private void ObserveForeground()
        {
            if (!_enabled || _disposed) return;

            IntPtr foreground = GetForegroundWindow();
            long now = Environment.TickCount64;

            if (foreground != _lastForeground)
            {
                _lastForeground = foreground;
                _foregroundChangedAt = now;
            }

            if (now - _foregroundChangedAt < ForegroundDebounceMs)
            {
                ScheduleApplyDebounce();
                return;
            }

            ApplyToForeground();
        }

        private void ApplyToForeground()
        {
            _applyCts?.Cancel();
            if (!_enabled || _disposed) return;

            long now = Environment.TickCount64;
            if (now < _nextAttemptAt) return;

            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero || IsOurs(foreground) || !IsWindowVisible(foreground)) return;

            if (foreground != _lastForeground)
            {
                _lastForeground = foreground;
                _foregroundChangedAt = now;
                return;
            }

            // Rapid foreground swaps: wait until the final window has been in front for the debounce interval.
            if (now - _foregroundChangedAt < ForegroundDebounceMs) return;

            // Do not fight the user while they drag/resize a window. The watchdog checks again after the button is
            // released; the window still belongs to this feature, so it is then brought back to the target size.
            if (MouseButtonDown()) return;

            // Desktop / taskbar / Start-menu host windows are not application windows; resizing them is harmful.
            if (IsShellInfrastructureWindow(foreground)) return;

            // A minimized window must be restored before it can have a usable client area. A maximized window is also
            // restored: "windowed" means a normal window whose client area can be set to the monitor size.
            if (IsIconic(foreground) || IsZoomed(foreground))
                ShowWindow(foreground, SW_RESTORE);

            IntPtr monitor = MonitorFromWindow(foreground, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return;

            var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref monitorInfo)) return;

            int targetX = monitorInfo.rcMonitor.Left;
            int targetY = monitorInfo.rcMonitor.Top;
            int targetWidth = monitorInfo.rcMonitor.Width;
            int targetHeight = monitorInfo.rcMonitor.Height;
            if (targetWidth <= 0 || targetHeight <= 0) return;

            if (!GetWindowRect(foreground, out RECT windowRect) ||
                !GetClientRect(foreground, out RECT clientRect))
                return;

            var clientOrigin = new POINT();
            if (!ClientToScreen(foreground, ref clientOrigin)) return;

            // Skip the operation when the client area already exactly fills the monitor. This is the common case after
            // the first adjustment and keeps the watchdog cheap.
            if (clientOrigin.X == targetX && clientOrigin.Y == targetY &&
                clientRect.Width == targetWidth && clientRect.Height == targetHeight)
            {
                _failedWindow = IntPtr.Zero;
                return;
            }

            // The client area, not the outer frame, is what covers the screen. WindowRect includes the title bar and
            // borders, so enlarge the outer window by exactly that non-client size and move it so ClientToScreen lands
            // on the monitor origin. For borderless windows the non-client size is zero and this is simply (0,0,W,H).
            int nonClientWidth = Math.Max(0, windowRect.Width - clientRect.Width);
            int nonClientHeight = Math.Max(0, windowRect.Height - clientRect.Height);
            int outerX = targetX - (clientOrigin.X - windowRect.Left);
            int outerY = targetY - (clientOrigin.Y - windowRect.Top);
            int outerWidth = targetWidth + nonClientWidth;
            int outerHeight = targetHeight + nonClientHeight;

            bool ok = SetWindowPos(foreground, IntPtr.Zero, outerX, outerY, outerWidth, outerHeight,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);

            if (ok)
            {
                _failedWindow = IntPtr.Zero;
                _log?.Invoke($"已将前台窗口铺满其显示器 - 客户区 {targetWidth}x{targetHeight} @ ({targetX},{targetY})（原 {clientRect.Width}x{clientRect.Height} @ ({clientOrigin.X},{clientOrigin.Y})，窗口 {windowRect.Width}x{windowRect.Height}）。");
                _nextAttemptAt = now + RetryDelayMs;
                return;
            }

            int error = Marshal.GetLastWin32Error();
            // A game or an elevated window may refuse the request. Log it once per window instead of once per tick.
            if (_failedWindow != foreground || _failedError != error)
            {
                _failedWindow = foreground;
                _failedError = error;
                _log?.Invoke($"无法调整前台窗口尺寸（错误 {error}）。");
            }
            _nextAttemptAt = now + RetryDelayMs;
        }

        private static bool MouseButtonDown() =>
            (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 ||
            (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0 ||
            (GetAsyncKeyState(VK_MBUTTON) & 0x8000) != 0;

        private bool IsOurs(IntPtr window)
        {
            GetWindowThreadProcessId(window, out uint processId);
            return processId == _ownProcessId;
        }

        private static bool IsShellInfrastructureWindow(IntPtr window)
        {
            var className = new StringBuilder(128);
            if (GetClassName(window, className, className.Capacity) <= 0) return false;

            return className.ToString() is
                "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
                "TrayNotifyWnd" or "TaskListThumbnailWnd" or "XamlExplorerHostIslandWindow" or
                "MultitaskingViewFrame";
        }
    }
}
