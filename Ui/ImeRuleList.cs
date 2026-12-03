using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HdrBrightControl
{
    public sealed class ImeRuleItem
    {
        public string Key { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public string? ExePath { get; init; }
        public bool Enabled { get; set; }
    }

    /// <summary>
    /// 输入法规则列表：与 GameList 相同的行高、选中/悬停高亮和平滑滚动，
    /// 右侧绘制开关（开 = 自动切换中文输入法，关 = 不自动切换）。
    /// </summary>
    public sealed class ImeRuleList : Control
    {
        private const int RowTextPadding = 22;
        private const int RowGapPx = 4;
        private const int ScrollbarWidthPx = 10;
        private const int ScrollbarMinThumbPx = 36;
        private const int ToggleWidthPx = 44;
        private const int ToggleHeightPx = 22;
        private const int ToggleRightMarginPx = 12;
        private const int HitInflationPx = 4;

        private List<ImeRuleItem> _items = new();
        private float _offset;
        private float _target;
        private int _hover = -1;
        private int _selected = -1;
        private int _pressed = -1;
        private bool _pressedOnToggle;
        private int _toggleHoverIndex = -1;

        private bool _thumbHover;
        private bool _draggingThumb;
        private int _dragStartY;
        private float _dragStartOffset;

        private readonly FrameLoop _animation;
        private readonly System.Diagnostics.Stopwatch _frameClock = new();

        private readonly Dictionary<string, Bitmap?> _icons = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _iconsLoading = new(StringComparer.OrdinalIgnoreCase);

        public event EventHandler<ImeRuleItem>? ToggleChanged;

        public ImeRuleList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            _animation = new FrameLoop(this, AnimateScroll);
        }

        public ImeRuleItem? SelectedItem => _selected >= 0 && _selected < _items.Count ? _items[_selected] : null;

        public void SetItems(IList<ImeRuleItem> items, string? selectedKey)
        {
            _items = new List<ImeRuleItem>(items);
            _selected = selectedKey == null ? -1 : _items.FindIndex(item => item.Key == selectedKey);
            _hover = -1;
            _toggleHoverIndex = -1;
            _target = Math.Clamp(_target, 0, MaxOffset);
            _offset = Math.Clamp(_offset, 0, MaxOffset);
            Invalidate();
        }

        private int RowHeight => Font.Height + Theme.Small.Height + RowTextPadding;
        private int Gap => LogicalToDeviceUnits(RowGapPx);
        private float ContentHeight => _items.Count * RowHeight + Gap * 2;
        private float MaxOffset => Math.Max(0f, ContentHeight - ClientSize.Height);
        private bool ScrollbarVisible => MaxOffset > 0.5f;
        private int ScrollbarWidth => LogicalToDeviceUnits(ScrollbarWidthPx);

        private Rectangle RowRect(int index)
        {
            int right = ClientSize.Width - (ScrollbarVisible ? ScrollbarWidth + LogicalToDeviceUnits(2) : 0);
            int y = (int)Math.Round(Gap + index * RowHeight - _offset);
            return new Rectangle(Gap, y, Math.Max(0, right - Gap * 2), RowHeight);
        }

        private int IndexAt(Point location)
        {
            if (ScrollbarVisible && location.X >= ClientSize.Width - ScrollbarWidth - LogicalToDeviceUnits(2)) return -1;

            float y = location.Y + _offset - Gap;
            if (y < 0) return -1;

            int index = (int)(y / RowHeight);
            return index >= 0 && index < _items.Count ? index : -1;
        }

        private RectangleF ToggleRect(Rectangle row)
        {
            float width = LogicalToDeviceUnits(ToggleWidthPx);
            float height = LogicalToDeviceUnits(ToggleHeightPx);
            float left = row.Right - Gap - LogicalToDeviceUnits(ToggleRightMarginPx) - width;
            return new RectangleF(Math.Max(Gap * 2, left), row.Y + (row.Height - height) / 2f, width, height);
        }

        private bool IsOnToggle(Point location, int index)
        {
            if (index < 0) return false;
            RectangleF hit = ToggleRect(RowRect(index));
            hit.Inflate(LogicalToDeviceUnits(HitInflationPx), LogicalToDeviceUnits(HitInflationPx));
            return hit.Contains(location);
        }

        private void ToggleItem(int index)
        {
            if (index < 0 || index >= _items.Count) return;

            var item = _items[index];
            item.Enabled = !item.Enabled;
            Invalidate();
            ToggleChanged?.Invoke(this, item);
        }

        private void ScrollTo(float target, bool animate = true)
        {
            _target = Math.Clamp(target, 0, MaxOffset);
            if (!animate)
            {
                _offset = _target;
                _animation.Stop();
                UpdateHoverFromCursor();
                Invalidate();
                return;
            }

            if (_animation.IsRunning) return;

            _frameClock.Restart();
            _animation.Start();
        }

        private void AnimateScroll()
        {
            float dt = Math.Clamp((float)_frameClock.Elapsed.TotalSeconds, ScrollTuning.MinFrameSeconds, ScrollTuning.MaxFrameSeconds);
            _frameClock.Restart();

            float k = 1f - (float)Math.Exp(-dt * ScrollTuning.GlideRate);
            _offset += (_target - _offset) * k;
            if (Math.Abs(_target - _offset) < ScrollTuning.Tolerance)
            {
                _offset = _target;
                _animation.Stop();
            }

            UpdateHoverFromCursor();
            Invalidate();
            Update();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int lines = SystemInformation.MouseWheelScrollLines;
            float perNotch = lines < 0 ? ClientSize.Height * ScrollTuning.FullPageFactor : Math.Max(RowHeight * ScrollTuning.WheelRowFactor, lines * Font.Height * ScrollTuning.WheelLineFactor);
            ScrollTo(_target - e.Delta / 120f * perNotch);
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            base.OnMouseWheel(e);
        }

        private void EnsureVisible(int index)
        {
            if (index < 0) return;

            float top = Gap + index * RowHeight;
            if (top < _target) ScrollTo(top - Gap);
            else if (top + RowHeight > _target + ClientSize.Height) ScrollTo(top + RowHeight - ClientSize.Height + Gap);
        }

        private RectangleF ThumbRect()
        {
            float track = ClientSize.Height - LogicalToDeviceUnits(8);
            float thumbHeight = Math.Max(LogicalToDeviceUnits(ScrollbarMinThumbPx),
                                         track * ClientSize.Height / Math.Max(1f, ContentHeight));
            float y = LogicalToDeviceUnits(4) + (MaxOffset <= 0 ? 0 : (track - thumbHeight) * (_offset / MaxOffset));
            float width = _thumbHover || _draggingThumb ? ScrollbarWidth - LogicalToDeviceUnits(2) : ScrollbarWidth * 0.5f;
            return new RectangleF(ClientSize.Width - LogicalToDeviceUnits(3) - width, y, width, thumbHeight);
        }

        private bool OnScrollbar(Point location) =>
            ScrollbarVisible && location.X >= ClientSize.Width - ScrollbarWidth - LogicalToDeviceUnits(4);

        private void UpdateHoverFromCursor()
        {
            Point position = PointToClient(Cursor.Position);
            bool inside = ClientRectangle.Contains(position) && !_draggingThumb;
            int hovered = inside ? IndexAt(position) : -1;
            int toggleHoverIndex = inside && hovered >= 0 && IsOnToggle(position, hovered) ? hovered : -1;
            int rowHover = toggleHoverIndex >= 0 ? -1 : hovered;
            if (rowHover != _hover || toggleHoverIndex != _toggleHoverIndex)
            {
                _hover = rowHover;
                _toggleHoverIndex = toggleHoverIndex;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_draggingThumb)
            {
                float track = ClientSize.Height - LogicalToDeviceUnits(8) - ThumbRect().Height;
                float perPixel = track <= 0 ? 0 : MaxOffset / track;
                ScrollTo(_dragStartOffset + (e.Y - _dragStartY) * perPixel, animate: false);
                base.OnMouseMove(e);
                return;
            }

            bool thumbHover = OnScrollbar(e.Location);
            int hovered = IndexAt(e.Location);
            int toggleHoverIndex = hovered >= 0 && IsOnToggle(e.Location, hovered) ? hovered : -1;
            int rowHover = toggleHoverIndex >= 0 ? -1 : hovered;

            if (rowHover != _hover || thumbHover != _thumbHover || toggleHoverIndex != _toggleHoverIndex)
            {
                _hover = rowHover;
                _thumbHover = thumbHover;
                _toggleHoverIndex = toggleHoverIndex;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (!_draggingThumb)
            {
                _hover = -1;
                _thumbHover = false;
                _toggleHoverIndex = -1;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button != MouseButtons.Left)
            {
                base.OnMouseDown(e);
                return;
            }

            if (OnScrollbar(e.Location))
            {
                RectangleF thumb = ThumbRect();
                if (e.Y >= thumb.Top && e.Y <= thumb.Bottom)
                {
                    _draggingThumb = true;
                    _dragStartY = e.Y;
                    _dragStartOffset = _offset;
                    Capture = true;
                }
                else
                {
                    ScrollTo(_target + (e.Y < thumb.Top ? -1 : 1) * ClientSize.Height * 0.9f);
                }
                Invalidate();
            }
            else
            {
                _pressed = IndexAt(e.Location);
                _pressedOnToggle = _pressed >= 0 && IsOnToggle(e.Location, _pressed);
                if (_pressed >= 0) _selected = _pressed;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_draggingThumb)
            {
                _draggingThumb = false;
                Capture = false;
                Invalidate();
            }
            else if (e.Button == MouseButtons.Left && _pressedOnToggle &&
                     _pressed >= 0 && IsOnToggle(e.Location, _pressed))
            {
                ToggleItem(_pressed);
            }

            _pressed = -1;
            base.OnMouseUp(e);
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Space ||
            base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space && _selected >= 0 && _selected < _items.Count)
            {
                ToggleItem(_selected);
                e.Handled = true;
                base.OnKeyDown(e);
                return;
            }

            int visibleRows = Math.Max(1, ClientSize.Height / RowHeight - 1);
            int next = e.KeyCode switch
            {
                Keys.Up => Math.Max(0, _selected - 1),
                Keys.Down => Math.Min(_items.Count - 1, _selected + 1),
                Keys.PageUp => Math.Max(0, _selected - visibleRows),
                Keys.PageDown => Math.Min(_items.Count - 1, _selected + visibleRows),
                Keys.Home => 0,
                Keys.End => _items.Count - 1,
                _ => int.MinValue
            };

            if (next != int.MinValue && _items.Count > 0)
            {
                _selected = next;
                EnsureVisible(next);
                Invalidate();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _target = Math.Clamp(_target, 0, MaxOffset);
            _offset = Math.Clamp(_offset, 0, MaxOffset);
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var graphics = e.Graphics;
            graphics.Clear(BackColor);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            if (_items.Count == 0)
            {
                TextRenderer.DrawText(graphics, "暂无规则。未添加的程序默认自动切换中文输入法；请使用「添加程序」或「添加正在运行」。", Font, ClientRectangle,
                    Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            int first = Math.Max(0, (int)((_offset - Gap) / RowHeight));
            int last = Math.Min(_items.Count - 1, (int)((_offset + ClientSize.Height) / RowHeight) + 1);

            for (int i = first; i <= last; i++)
                DrawRow(graphics, i, RowRect(i));

            if (!ScrollbarVisible) return;

            RectangleF thumb = ThumbRect();
            Color color = _draggingThumb ? Theme.Text : _thumbHover ? Theme.Muted : Theme.Border;
            using var thumbPath = Theme.RoundRect(thumb, thumb.Width / 2f);
            using var thumbBrush = new SolidBrush(Color.FromArgb(_thumbHover || _draggingThumb ? 220 : 170, color));
            graphics.FillPath(thumbBrush, thumbPath);
        }

        private void DrawRow(Graphics graphics, int index, Rectangle row)
        {
            var item = _items[index];
            bool selected = index == _selected;
            bool hover = index == _hover;

            if (selected || hover)
            {
                using var path = Theme.RoundRect(new RectangleF(row.X, row.Y + 1, row.Width, row.Height - 2), row.Height * 0.16f);
                using var brush = new SolidBrush(selected ? Theme.ButtonBack : Theme.SurfaceHover);
                graphics.FillPath(brush, path);

                if (selected && Focused && ShowFocusCues)
                {
                    using var pen = new Pen(Color.FromArgb(90, Theme.Text));
                    graphics.DrawPath(pen, path);
                }
            }

            float iconSize = row.Height * 0.6f;
            var iconRect = new RectangleF(row.X + row.Height * 0.25f, row.Y + (row.Height - iconSize) / 2f, iconSize, iconSize);
            var icon = GetIcon(item.ExePath);
            if (icon != null)
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(icon, iconRect);
            }
            else
            {
                DrawLetterIcon(graphics, iconRect, item.Name);
            }

            RectangleF toggle = ToggleRect(row);
            int textX = (int)(iconRect.Right + row.Height * 0.25f);
            int textWidth = Math.Max(0, (int)toggle.Left - textX - LogicalToDeviceUnits(12));
            int nameHeight = Font.Height;
            int subHeight = Theme.Small.Height;
            int top = row.Y + (row.Height - nameHeight - subHeight) / 2;
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                                         TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

            TextRenderer.DrawText(graphics, item.Name, Font, new Rectangle(textX, top, textWidth, nameHeight), Theme.Text, flags);
            TextRenderer.DrawText(graphics, item.Subtitle, Theme.Small, new Rectangle(textX, top + nameHeight, textWidth, subHeight),
                Theme.Muted, flags);

            ToggleSwitch.DrawSwitch(graphics, toggle, item.Enabled ? 1f : 0f, _toggleHoverIndex == index, true);
        }

        private Bitmap? GetIcon(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_icons.TryGetValue(path, out var cached)) return cached;
            if (!IsHandleCreated || !_iconsLoading.Add(path)) return null;

            string file = path;
            System.Threading.Tasks.Task.Run(() =>
            {
                Bitmap? bitmap = null;
                try
                {
                    if (System.IO.File.Exists(file))
                    {
                        using var icon = Icon.ExtractAssociatedIcon(file);
                        if (icon != null) bitmap = icon.ToBitmap();
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"图标加载失败: {ex.Message}"); }

                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed) { bitmap?.Dispose(); return; }
                        if (!_iconsLoading.Contains(file))
                        {
                            bitmap?.Dispose();
                            return;
                        }
                        _icons[file] = bitmap;
                        _iconsLoading.Remove(file);
                        Invalidate();
                    }));
                }
                catch
                {
                    bitmap?.Dispose();
                }
            });
            return null;
        }

        private static readonly Color[] LetterColors =
        {
            Color.FromArgb(124, 72, 214), Color.FromArgb(215, 96, 132), Color.FromArgb(230, 140, 60),
            Color.FromArgb(60, 150, 210), Color.FromArgb(70, 170, 120), Color.FromArgb(150, 110, 200)
        };

        private static void DrawLetterIcon(Graphics graphics, RectangleF rect, string name)
        {
            int hash = 0;
            foreach (char c in name) hash = hash * 31 + c;

            Color color = LetterColors[(hash & 0x7fffffff) % LetterColors.Length];
            using (var path = Theme.RoundRect(rect, rect.Height * 0.24f))
            using (var brush = new SolidBrush(color))
                graphics.FillPath(brush, path);

            string letter = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
            TextRenderer.DrawText(graphics, letter, Theme.Semibold, Rectangle.Round(rect), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _animation.Dispose();
                foreach (var bitmap in _icons.Values) bitmap?.Dispose();
                _icons.Clear();
            }
            base.Dispose(disposing);
        }
    }
}
