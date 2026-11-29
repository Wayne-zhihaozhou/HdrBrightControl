using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HdrBrightControl
{
    /// <summary>
    /// 在屏幕上显示无边框、纯黑（RGB 0,0,0）的全屏窗口。
    /// 当电视镜像/扩展显示电脑画面时，每个像素都是 000000，OLED 即呈现完全黑屏，效果等同关机。
    /// 窗口无边框、无标题栏、置顶并位于任务栏之上，避免边缘露出白边。
    /// </summary>
    internal sealed class BlackScreen : IDisposable
    {
        private const int HWND_TOPMOST = -1;
        // SWP_NOACTIVATE：不改变焦点；SWP_NOCOPYBITS：定位时不拷贝背景，避免闪现残留画面。
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOCOPYBITS = 0x00100;

        private readonly Action<string>? _log;
        private bool _shown;
        private bool _disposed;
        private BlackOverlayForm? _form;

        public BlackScreen(Action<string>? log = null) => _log = log;
        public bool IsShown => _shown;

        public void Show()
        {
            if (_disposed || _shown) return;

            var screen = Screen.PrimaryScreen
                ?? throw new InvalidOperationException("未检测到显示器。");

            _form = new BlackOverlayForm();
            try
            {
                // 1) 先显式铺满整块面板：即使后续定位/置顶失败，窗口也已覆盖整个物理屏幕。
                _form.Bounds = screen.Bounds;

                // 2) 显示为置顶窗口（保证一定会出现）。
                _form.Show();
            }
            catch (Exception ex)
            {
                _log?.Invoke($"黑屏创建/显示失败：{ex.Message}");
                try { _form.Dispose(); } catch { }
                _form = null;
                return;
            }

            // 3) 尽力而为把窗口挂到桌面（Progman）之下，使其位于任务栏之上。
            //    查找不抛错；即便失败也不影响已显示的全屏黑画面。
            var desktop = GetDesktopWindow();
            if (desktop != IntPtr.Zero)
            {
                try { SetParent(_form.Handle, desktop); }
                catch (Exception ex) { _log?.Invoke($"黑屏窗口父级设置失败：{ex.Message}"); }
            }

            // 4) 精确铺满并置顶（去掉异步标志，避免定位丢失）。
            try
            {
                PinToMonitor(_form, screen);

                // 5) 强制立即重绘，确保整屏为纯黑、无闪烁与残留。
                _form.Invalidate();
                _form.Update();
            }
            catch (Exception ex)
            {
                _log?.Invoke($"黑屏定位/重绘失败：{ex.Message}");
            }

            _shown = true;
            _log?.Invoke($"黑屏 – 已显示全屏纯黑窗口（每个像素 000000，等同关机）。");
        }

        public void Hide()
        {
            if (_form != null)
            {
                try { _form.Close(); _form.Dispose(); } catch { }
                _form = null;
            }
            _shown = false;
            _log?.Invoke("黑屏 – 已关闭，恢复画面。");
        }

        private static IntPtr GetDesktopWindow()
        {
            // 仅用类名查找（不抛错，找不到返回 Zero）。Progman 为真实桌面窗口；Shell_WndClass 作回退。
            try { var h = FindWindow("Progman", IntPtr.Zero); if (h != IntPtr.Zero) return h; } catch { }
            try { var h = FindWindow("Shell_WndClass", IntPtr.Zero); if (h != IntPtr.Zero) return h; } catch { }
            return IntPtr.Zero;
        }

        private void PinToMonitor(BlackOverlayForm form, Screen screen)
        {
            var bounds = screen.Bounds;
            SetWindowPos(form.Handle, (IntPtr)HWND_TOPMOST, bounds.Left, bounds.Top,
                bounds.Width, bounds.Height, SWP_NOACTIVATE | SWP_NOCOPYBITS);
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
            protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); e.Graphics.FillRectangle(Brushes.Black, ClientRectangle); }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string lpClassName, IntPtr lpWindowName);
        [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr childWindow, IntPtr parentWindow);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    }
}
