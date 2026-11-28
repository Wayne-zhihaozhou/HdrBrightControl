using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace HdrBrightControl
{
    public static class WindowDetector
    {
        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        private const string UwpFrameHost = "applicationframehost";

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder strText, int maxCount);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWnd, EnumChildProc callback, IntPtr lParam);

        [ThreadStatic]
        private static StringBuilder? _titleBuffer;

        private static readonly object PidLock = new();
        private static IntPtr _cachedHwnd;
        private static uint _cachedPid;
        private static string _cachedName = string.Empty;

        public static (string ProcessName, string WindowTitle, bool IsFullscreen, int ProcessId) GetActiveWindowInfo()
        {
            try
            {
                return GetActiveWindowInfoCore();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"获取前台窗口信息失败：{ex.Message}");
                return (string.Empty, string.Empty, false, 0);
            }
        }

        private static (string ProcessName, string WindowTitle, bool IsFullscreen, int ProcessId) GetActiveWindowInfoCore()
        {
            IntPtr hWnd = GetForegroundWindow();
            if (hWnd == IntPtr.Zero) return (string.Empty, string.Empty, false, 0);

            var title = _titleBuffer ??= new StringBuilder(512);
            title.Clear();
            GetWindowText(hWnd, title, title.Capacity);

            GetWindowThreadProcessId(hWnd, out uint pid);
            string processName = GetProcessNameCached(hWnd, pid);
            bool isFullscreen = !IsShellProcess(processName) && IsWindowFullscreen(hWnd);

            return (processName, title.ToString(), isFullscreen, (int)pid);
        }

        private static bool IsShellProcess(string processName) => ProcessNames.IsShell(processName);

        private static string GetProcessNameCached(IntPtr hWnd, uint pid)
        {
            if (pid == 0) return string.Empty;

            lock (PidLock)
            {
                if (hWnd == _cachedHwnd && pid == _cachedPid && _cachedName.Length > 0)
                    return _cachedName;
            }

            string name = ResolveProcessName(pid);
            if (name == UwpFrameHost) name = ResolveStoreAppName(hWnd, name);

            if (name.Length > 0)
            {
                lock (PidLock)
                {
                    _cachedHwnd = hWnd;
                    _cachedPid = pid;
                    _cachedName = name;
                }
            }
            return name;
        }

        private static string ResolveStoreAppName(IntPtr hostWindow, string fallback)
        {
            string? found = null;

            try
            {
                EnumChildWindows(hostWindow, (child, _) =>
                {
                    GetWindowThreadProcessId(child, out uint pid);
                    string name = ResolveProcessName(pid);
                    if (name.Length == 0 || name == UwpFrameHost) return true;

                    found = name;
                    return false;
                }, IntPtr.Zero);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"UWP 子窗口枚举失败: {ex.Message}"); }

            return found ?? fallback;
        }

        private static string ResolveProcessName(uint pid)
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                return process.ProcessName.ToLowerInvariant();
            }
            catch
            {
                return string.Empty;
            }
        }

        public static bool IsWindowFullscreen(IntPtr hWnd)
        {
            if (!GetWindowRect(hWnd, out RECT window)) return false;

            IntPtr hMonitor = MonitorFromWindow(hWnd, MONITOR_DEFAULTTONEAREST);
            var monitor = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hMonitor, ref monitor)) return false;

            int windowWidth = window.Right - window.Left;
            int windowHeight = window.Bottom - window.Top;
            int monitorWidth = monitor.rcMonitor.Right - monitor.rcMonitor.Left;
            int monitorHeight = monitor.rcMonitor.Bottom - monitor.rcMonitor.Top;
            return windowWidth >= monitorWidth && windowHeight >= monitorHeight;
        }
    }
}

