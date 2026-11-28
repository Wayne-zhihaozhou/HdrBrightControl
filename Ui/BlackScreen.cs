using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HdrBrightControl
{
    /// <summary>
    /// 在电脑屏幕上显示无边框、纯黑（RGB 0,0,0）的全屏窗口。
    /// 当电视镜像/扩展显示电脑画面时，每个像素都是 000000，OLED 即呈现完全黑屏，效果等同关机。
    /// 窗口无边框、无标题栏、置顶并位于任务栏之上，避免边缘露出白边。
    /// </summary>
    internal sealed class BlackScreen : IDisposable
    {
        private const int HWND_TOPMOST = -1;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_ASYNCWINDOWPOS = 0x4000;
        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        private const int OverlapPx = 1;

        private readonly List<BlackOverlayForm> _windows = new();
        private readonly Action<string>? _log;
        private bool _shown;
        private bool _disposed;

        public BlackScreen(Action<string>? log = null) => _log = log;
        public bool IsShown => _shown;

        public void Show()
        {
            if (_disposed || _shown) return;
            _shown = true;
            // 把窗口挂到桌面（Progman）之下，使其位于任务栏之上，避免底部露出任务栏白边。
            IntPtr desktop = FindWindow("Progman", IntPtr.Zero);
            foreach (var screen in Screen.AllScreens)
            {
                BlackOverlayForm form;
                try { form = CreateForMonitor(screen, desktop); }
                catch (Exception ex) { _log?.Invoke($"黑屏窗口创建失败（{screen.DeviceName}）：{ex.Message}"); continue; }
                try
                {
                    form.Show();
                    PinToMonitor(form, screen);
                    _windows.Add(form);
                }
                catch (Exception ex) { _log?.Invoke($"黑屏窗口显示失败（{screen.DeviceName}）：{ex.Message}"); form.Dispose(); }
            }
            if (_windows.Count == 0) { _shown = false; return; }
            _log?.Invoke($"黑屏 – 已显示 {_windows.Count} 个全屏纯黑窗口（每个像素 000000，等同关机）。");
        }

        public void Hide()
        {
            if (!_shown && _windows.Count == 0) return;
            foreach (var form in _windows) { try { form.Close(); form.Dispose(); } catch { } }
            _windows.Clear();
            _shown = false;
            _log?.Invoke("黑屏 – 已关闭，恢复画面。");
        }

        private BlackOverlayForm CreateForMonitor(Screen screen, IntPtr desktop)
        {
            var form = new BlackOverlayForm();
            if (desktop != IntPtr.Zero) { try { SetParent(form.Handle, desktop); } catch { } }
            return form;
        }

        private void PinToMonitor(BlackOverlayForm form, Screen screen)
        {
            IntPtr hMonitor = MonitorFromRect(screen.Bounds, MONITOR_DEFAULTTONEAREST);
            if (hMonitor == IntPtr.Zero) { form.Bounds = screen.Bounds; return; }
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hMonitor, ref info)) { form.Bounds = screen.Bounds; return; }
            // 用物理分辨率精确铺满整块面板，右侧/下侧多留 1 像素消除拼接缝隙。
            SetWindowPos(form.Handle, (IntPtr)HWND_TOPMOST, info.rcMonitor.Left, info.rcMonitor.Top,
                info.rcMonitor.Width + OverlapPx, info.rcMonitor.Height + OverlapPx, SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        }

        public void Dispose() { Hide(); _disposed = true; }

        private sealed class BlackOverlayForm : Form
        {
            public BlackOverlayForm()
            {
                // 无边框、无标题栏、不可拖拽/缩放，彻底消除窗口白边。
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                ShowInTaskbar = false;
                ControlBox = false;
                MaximizeBox = false;
                MinimizeBox = false;
                AllowDrop = false;
                Opacity = 1.0;

                // 双缓冲 + 自绘，保证整屏填充纯黑、无闪烁与残留。
                BackColor = Color.Black;
                ForeColor = Color.Black;
                DoubleBuffered = true;
                SetStyle(ControlStyles.DoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
                UpdateStyles();
                Text = "HdrBrightControl_BlackScreen";
            }
            protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.FillRectangle(Brushes.Black, ClientRectangle);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string lpClassName, IntPtr lpWindowName);
[DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr childWindow, IntPtr parentWindow);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(Rectangle rect, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint flags; }
    }
}