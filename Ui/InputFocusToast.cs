using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HdrBrightControl
{
    /// <summary>
    /// 输入框焦点验证弹窗：检测到键盘焦点进入输入框时显示一次。
    /// 窗口不抢占焦点（WS_EX_NOACTIVATE + ShowWithoutActivation），不打断用户输入；
    /// 焦点持续停留在输入框期间不会重复弹出，数秒后自动隐藏。
    /// </summary>
    public sealed class InputFocusToast : Form
    {
        private const int AutoHideMs = 4000;
        private const int ToastWidth = 380;
        private const int ToastHeight = 132;
        private const int EdgeMargin = 16;
        private const int Pad = 16;
        private const int MaxTitleChars = 44;

        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private readonly Label _title = new()
        {
            Text = "输入框中文输入法已就绪",
            Font = Theme.Semibold,
            ForeColor = Theme.Accent,
            AutoSize = false
        };

        private readonly Label _detail = new()
        {
            Font = Theme.Small,
            ForeColor = Theme.Text,
            AutoSize = false
        };

        private readonly Label _hint = new()
        {
            Text = "焦点停留期间不会重复弹出 · 稍后自动隐藏",
            Font = Theme.Small,
            ForeColor = Theme.Muted,
            AutoSize = false
        };

        private readonly System.Windows.Forms.Timer _hideTimer = new() { Interval = AutoHideMs };

        public InputFocusToast()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Text = "输入框焦点检测";

            _title.SetBounds(Pad, 12, ToastWidth - Pad * 2, 22);
            _detail.SetBounds(Pad, 38, ToastWidth - Pad * 2, 40);
            _hint.SetBounds(Pad, ToastHeight - 34, ToastWidth - Pad * 2 - 84, 20);

            var close = new Button
            {
                Text = "关闭",
                Size = new Size(72, 26),
                Location = new Point(ToastWidth - Pad - 72, ToastHeight - 12 - 26),
                TabStop = false
            };
            Theme.StyleButton(close);
            close.Click += (_, _) => Hide();

            Controls.Add(_title);
            Controls.Add(_detail);
            Controls.Add(_hint);
            Controls.Add(close);

            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(ToastWidth, ToastHeight);

            Theme.ApplyForm(this);

            _hideTimer.Tick += (_, _) => Hide();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        /// <summary>显示（或刷新）一次提示；重复调用只更新内容并重置自动隐藏计时。</summary>
        public void Notify(InputFocusEventArgs info, ImeSwitcher.Result ime)
        {
            _title.Text = ime.Ok ? "输入框中文输入法已就绪" : "中文输入法切换失败";
            _title.ForeColor = ime.Ok ? Theme.Accent : Color.FromArgb(255, 176, 96);

            string process = string.IsNullOrEmpty(info.ProcessName) ? "未知" : info.ProcessName;
            string title = string.IsNullOrEmpty(info.WindowTitle) ? "（无标题）" : Shorten(info.WindowTitle);
            _detail.Text = $"进程：{process} · {ime.Detail}\n窗口：{title}";

            PositionAtCorner();
            if (!Visible) Show();
            _hideTimer.Stop();
            _hideTimer.Start();
        }

        private void PositionAtCorner()
        {
            IntPtr foreground = GetForegroundWindow();
            Screen screen = foreground != IntPtr.Zero ? Screen.FromHandle(foreground) : Screen.PrimaryScreen!;
            Rectangle area = screen.WorkingArea;
            Location = new Point(area.Right - Width - EdgeMargin, area.Bottom - Height - EdgeMargin);
        }

        private static string Shorten(string text) =>
            text.Length <= MaxTitleChars ? text : text[..MaxTitleChars] + "…";

        protected override void Dispose(bool disposing)
        {
            if (disposing) _hideTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
