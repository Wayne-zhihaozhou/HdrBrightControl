using System;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace HdrBrightControl
{
    internal sealed class ForegroundFiller : IDisposable
    {
        private const int ForegroundDebounceMs = 10;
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

        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int GW_OWNER = 4;
        private const uint WS_CHILD = 0x40000000;
        private const uint WS_CAPTION = 0x00C00000;
        // 注意：WS_MAXIMIZEBOX = 0x00010000；0x00020000 是 WS_MINIMIZEBOX。
        // 旧值写错导致"只有最小化按钮、没有最大化按钮"的小窗口/对话框也被强制铺满。
        private const uint WS_MAXIMIZEBOX = 0x00010000;
        private const uint WS_EX_DLGMODALFRAME = 0x00000001;
        private const uint WS_EX_TOOLWINDOW = 0x00000080;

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

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, int command);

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

        private readonly Control _host = new();
        private readonly WinEventDelegate _winEventCallback;

        private readonly Action? _onForegroundChanged;

        private CancellationTokenSource? _applyCts;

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

                try
                {
                    _hook = SetWinEventHook(
                        EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventCallback,
                        0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);

                    _resizeHook = SetWinEventHook(
                        EVENT_OBJECT_SIZECHANGED, EVENT_OBJECT_LOCATIONCHANGED, IntPtr.Zero, _winEventCallback,
                        0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"前台窗口铺满屏幕 – 安装监听失败：{ex.Message}，将改为定时检查继续尝试。");
                }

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

            if (eventType == EVENT_SYSTEM_FOREGROUND)
            {
                if (_host.IsHandleCreated && _host.InvokeRequired)
                    _host.BeginInvoke(new Action(ObserveForeground));
                else
                    ObserveForeground();
                _onForegroundChanged?.Invoke();
                return;
            }

            if (eventType == EVENT_OBJECT_SIZECHANGED || eventType == EVENT_OBJECT_LOCATIONCHANGED)
            {
                ScheduleApplyDebounce();
            }
        }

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

            try
            {
                ApplyToForegroundCore();
            }
            catch (Exception ex)
            {
                _log?.Invoke($"铺满前台窗口异常：{ex.Message}");
            }
        }

        private void ApplyToForegroundCore()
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

            if (now - _foregroundChangedAt < ForegroundDebounceMs) return;

            if (MouseButtonDown()) return;

            if (IsShellInfrastructureWindow(foreground)) return;

            // 菜单/提示/通知等临时 UI 类名，即便在前台也不填满。
            if (IsTransientUiClass(foreground)) return;

            // 只调整"真正的程序主窗口"：有标题栏、非子窗口、且具备最大化框；
            // 工具窗（WS_EX_TOOLWINDOW）与模态对话框（WS_EX_DLGMODALFRAME）一律跳过。
            if (!IsFillableMainWindow(foreground)) return;

            // 由 shell 拥有的顶层弹窗（如任务栏右键菜单），或拥有者仍可见的从属弹窗
            // （典型模态对话框），即便在前台也不填满。
            if (IsOwnedPopup(foreground)) return;

            if (IsIconic(foreground) || IsZoomed(foreground))
                ShowWindow(foreground, SW_RESTORE);

            IntPtr monitor = MonitorFromWindow(foreground, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return;

            var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref monitorInfo)) return;

            int targetX = monitorInfo.rcMonitor.Left;
            int targetY = monitorInfo.rcMonitor.Top;
            int targetWidth = monitorInfo.rcMonitor.Width;
            int targetHeight = monitorInfo.rcMonitor.Height - 5;
            if (targetWidth <= 0 || targetHeight <= 0) return;

            if (!GetWindowRect(foreground, out RECT windowRect) ||
                !GetClientRect(foreground, out RECT clientRect))
                return;

            var clientOrigin = new POINT();
            if (!ClientToScreen(foreground, ref clientOrigin)) return;

            if (clientOrigin.X == targetX && clientOrigin.Y == targetY &&
                clientRect.Width == targetWidth && clientRect.Height == targetHeight)
            {
                _failedWindow = IntPtr.Zero;
                return;
            }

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

        private static bool IsTransientUiClass(IntPtr window)
        {
            var className = new StringBuilder(128);
            if (GetClassName(window, className, className.Capacity) <= 0) return false;

            return className.ToString() is
                "#32768" or "ContextMenuPopupWnd" or "tooltips_class32" or
                "SystemToast" or "Windows.UI.Core.CoreWindow";
        }

        private static bool IsFillableMainWindow(IntPtr window)
        {
            var style = (uint)GetWindowLongPtr(window, GWL_STYLE);
            if ((style & WS_CHILD) != 0) return false;
            if ((style & WS_CAPTION) != WS_CAPTION) return false;
            if ((style & WS_MAXIMIZEBOX) == 0) return false;

            var exStyle = (uint)GetWindowLongPtr(window, GWL_EXSTYLE);
            if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_DLGMODALFRAME)) != 0) return false;

            return true;
        }

        private static bool IsOwnedPopup(IntPtr window)
        {
            IntPtr owner = GetWindow(window, GW_OWNER);
            if (owner == IntPtr.Zero) return false;

            // shell 拥有的浮层（任务栏菜单等），或拥有者仍可见的从属窗口（模态对话框）。
            return IsShellInfrastructureWindow(owner) || IsWindowVisible(owner);
        }
    }
}
