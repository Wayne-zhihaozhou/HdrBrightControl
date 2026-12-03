using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace HdrBrightControl
{
    internal sealed class RunningProcessDialog : Form
    {
        // 逻辑尺寸（96 DPI 基准），运行时按所在显示器 DPI 缩放，并受屏幕工作区约束，兼容不同分辨率。
        private const int MinClientWidth = 420;
        private const int MinClientHeight = 300;
        private const int DefaultClientWidth = 760;
        private const int DefaultClientHeight = 600;
        private const int TitleMaxLength = 90;

        private readonly ListBox _list;
        private readonly List<(string Name, string Title, string? Path)> _rows;

        public (string Name, string? Path)? Selected { get; private set; }

        public RunningProcessDialog(IEnumerable<(string Name, string Title, string? Path)> processes, Icon? icon)
        {
            _rows = new List<(string Name, string Title, string? Path)>(processes);

            Text = "添加正在运行的程序";
            StartPosition = FormStartPosition.Manual; // OnLoad 中按最终尺寸居中，避免小屏越界
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = true;
            ShowInTaskbar = false;
            Padding = new Padding(12);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            SuspendLayout();

            _list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            foreach (var row in _rows)
            {
                string title = row.Title.Length > TitleMaxLength
                    ? row.Title[..(TitleMaxLength - 3)] + "..."
                    : row.Title;
                _list.Items.Add($"{row.Name}   —   {title}");
            }

            var ok = new Button { Text = "添加", DialogResult = DialogResult.OK, AutoSize = true, Padding = new Padding(14, 4, 14, 4) };
            var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(14, 4, 14, 4) };
            var bottom = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 10, 0, 0)
            };
            bottom.Controls.Add(cancel);
            bottom.Controls.Add(ok);

            _list.DoubleClick += (_, _) => { if (_list.SelectedIndex >= 0) DialogResult = DialogResult.OK; };

            Controls.Add(_list);
            Controls.Add(bottom);
            ClientSize = new Size(DefaultClientWidth, DefaultClientHeight);
            AcceptButton = ok;
            CancelButton = cancel;
            Icon = icon;
            Theme.ApplyForm(this);
            ResumeLayout(false);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // 初始尺寸跟随屏幕工作区：大屏给足空间，小屏（含高 DPI 缩放）自动收缩，最小尺寸同理。
            Rectangle work = Screen.FromControl(Owner ?? this).WorkingArea;
            Size frame = Size - ClientSize; // 标题栏 + 边框等非客户区
            int maxClientW = Math.Max(0, work.Width - frame.Width);
            int maxClientH = Math.Max(0, work.Height - frame.Height);
            int minW = Math.Min(LogicalToDeviceUnits(MinClientWidth), maxClientW);
            int minH = Math.Min(LogicalToDeviceUnits(MinClientHeight), maxClientH);
            MinimumSize = new Size(minW + frame.Width, minH + frame.Height);

            int width = Math.Clamp(LogicalToDeviceUnits(DefaultClientWidth), minW, Math.Max(minW, maxClientW * 9 / 10));
            int height = Math.Clamp(LogicalToDeviceUnits(DefaultClientHeight), minH, Math.Max(minH, maxClientH * 85 / 100));
            ClientSize = new Size(width, height);

            // 相对父窗口（无父窗口则相对屏幕）居中，并保证完整落在工作区内。
            Rectangle anchor = Owner != null ? Owner.Bounds : work;
            int x = anchor.Left + (anchor.Width - Width) / 2;
            int y = anchor.Top + (anchor.Height - Height) / 2;
            Location = new Point(
                Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - Width)),
                Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - Height)));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.OK && _list.SelectedIndex >= 0)
                Selected = (_rows[_list.SelectedIndex].Name, _rows[_list.SelectedIndex].Path);
            base.OnFormClosing(e);
        }
    }
}
