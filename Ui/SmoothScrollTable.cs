using System;
using System.Drawing;
using System.Windows.Forms;

namespace HdrBrightControl
{
    public sealed class SmoothScrollTable : TableLayoutPanel
    {
        private readonly FrameLoop _animation;
        private readonly System.Diagnostics.Stopwatch _frameClock = new();
        private float _current;
        private float _target;

        public SmoothScrollTable()
        {
            DoubleBuffered = true;
            _animation = new FrameLoop(this, Animate);
            Scroll += (_, _) =>
            {
                if (!_animation.IsRunning) _current = _target = -AutoScrollPosition.Y;
            };
        }

        public void AddRow(Control control, int height)
        {
            RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            RowCount = RowStyles.Count;
            Controls.Add(control, 0, RowCount - 1);
        }

        public void AddFillerRow()
        {
            RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            RowCount = RowStyles.Count;
            Controls.Add(new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty }, 0, RowCount - 1);
        }

        private float MaxScroll => Math.Max(0, DisplayRectangle.Height - ClientSize.Height);

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!VerticalScroll.Visible)
            {
                base.OnMouseWheel(e);
                return;
            }

            if (!_animation.IsRunning) _current = _target = -AutoScrollPosition.Y;

            int lines = SystemInformation.MouseWheelScrollLines;
            float perNotch = lines < 0
                ? ClientSize.Height * ScrollTuning.FullPageFactor
                : Math.Max(ScrollTuning.MinWheelStep, lines * Font.Height * 2.2f);
            _target = Math.Clamp(_target - e.Delta / 120f * perNotch, 0, MaxScroll);
            if (e is HandledMouseEventArgs handled) handled.Handled = true;

            if (_animation.IsRunning) return;

            _frameClock.Restart();
            _animation.Start();
        }

        private void Animate()
        {
            float dt = Math.Clamp((float)_frameClock.Elapsed.TotalSeconds, ScrollTuning.MinFrameSeconds, ScrollTuning.MaxFrameSeconds);
            _frameClock.Restart();

            float k = 1f - (float)Math.Exp(-dt * ScrollTuning.GlideRate);
            _current += (_target - _current) * k;
            if (Math.Abs(_target - _current) < ScrollTuning.Tolerance)
            {
                _current = _target;
                _animation.Stop();
            }

            AutoScrollPosition = new Point(0, (int)Math.Round(_current));
            Update();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _animation.Dispose();
            base.Dispose(disposing);
        }
    }
}

