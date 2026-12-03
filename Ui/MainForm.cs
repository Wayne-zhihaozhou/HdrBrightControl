using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace HdrBrightControl
{
    public sealed partial class MainForm : Form
    {
        private const int CardWidth = 680;
        private const int MaxContentWidth = 900;
        private const int PageEdge = 20;
        private const int TabBarHeight = 56;
        private const int WindowWidth = 720;
        private const int WindowHeight = 660;
        private const int WindowMinWidth = 660;
        private const int WindowMinHeight = 560;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MINIMIZE = 0xF020;
        private const int SC_MINIMIZE_MASK = 0xFFF0;

        private readonly HdrEngine _engine;
        private readonly Action<bool> _setPaused;
        private readonly IStartupManager _startup;
        private readonly Action<bool> _setForegroundFill;
        private readonly Icon _windowIcon = AppIcons.Create(IconStyle.Vivid, 48);
        private readonly ToolTip _toolTip = new();

        private readonly SegmentedTabs _tabs = new()
        {
            Size = new Size(330, 40),
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            Margin = new Padding(0, 16, 0, 0)
        };
        private readonly Panel _content = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        private readonly List<Control> _pages = new();
        private TableLayoutPanel? _root;

        private readonly TextBox _searchHdr = new() { BorderStyle = BorderStyle.None, PlaceholderText = "搜索列表…" };
        private readonly TextBox _searchSdr = new() { BorderStyle = BorderStyle.None, PlaceholderText = "搜索列表…" };
        private readonly TextBox _searchIme = new() { BorderStyle = BorderStyle.None, PlaceholderText = "搜索列表…" };
        private readonly GameList _gamesHdr = new() { Dock = DockStyle.Fill };
        private readonly GameList _gamesSdr = new() { Dock = DockStyle.Fill };
        private readonly ImeRuleList _imeRules = new() { Dock = DockStyle.Fill };

        private readonly ToggleSwitch _swAutostart = new();
        private readonly ToggleSwitch _swHdrControl = new();
        private readonly ToggleSwitch _swBrightnessControl = new();
        private readonly ToggleSwitch _swForegroundFill = new();
        private readonly ToggleSwitch _swForceChineseIme = new();
        private readonly ToggleSwitch _swIdleBlackScreen = new();
        private readonly NumberStepper _idleBlackScreenSeconds = new() { Minimum = 10, Maximum = 3600, Step = 10 };
        private readonly NumberStepper _desktopBrightness = new() { Minimum = (int)BrightnessRange.Min, Maximum = (int)BrightnessRange.Max, Step = (int)BrightnessRange.Step };
        private Label _tvStatusLabel = null!;
        private int _testPageIndex = -1;

        private bool _loadingSettings;
        private bool _reallyExit;

        public event EventHandler? HiddenToTray;

public MainForm(HdrEngine engine, Action<bool> setPaused, IStartupManager startup, Action<bool> setForegroundFill)
        {
            _engine = engine;
            _setPaused = setPaused;
            _startup = startup;
            _setForegroundFill = setForegroundFill;

            SuspendLayout();

            Text = "HDR亮控";
            Icon = _windowIcon;
            Font = Theme.Body;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(PageEdge) };
            _root = root;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, TabBarHeight));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _tabs.AddTab("HDR");
            _tabs.AddTab("SDR");
            _tabs.AddTab("输入法");
            _tabs.AddTab("测试");
            _tabs.AddTab("设置");
            root.Controls.Add(_tabs, 0, 0);

            AddPage(BuildGamesPage(ProgramListKind.Hdr));
            AddPage(BuildGamesPage(ProgramListKind.Sdr));
            AddPage(BuildImePage());
            _testPageIndex = _pages.Count;
            AddPage(BuildTestPage());
            AddPage(BuildSettingsPage());
            root.Controls.Add(_content, 0, 1);

            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(WindowWidth, WindowHeight);
            MinimumSize = new Size(WindowMinWidth, WindowMinHeight);
            Controls.Add(root);

            ResumeLayout(false);
            PerformLayout();

            UpdateContentWidth();
            ShowPage(0);
            WireEvents();
            LoadSettings();
            RebuildAllGames();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.StyleWindow(Handle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _toolTip.Dispose();
                _windowIcon.Dispose();
            }
            base.Dispose(disposing);
        }

        private void AddPage(Control page)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            _pages.Add(page);
            _content.Controls.Add(page);
        }

        private void ShowPage(int index)
        {
            for (int i = 0; i < _pages.Count; i++)
                _pages[i].Visible = i == index;
        }

        private void OnPageSelected(int index)
        {
            ShowPage(index);
        }

        private void UpdateContentWidth()
        {
            if (_root == null) return;

            int edge = LogicalToDeviceUnits(PageEdge);
            int side = Math.Max(edge, (ClientSize.Width - LogicalToDeviceUnits(MaxContentWidth)) / 2);
            var padding = new Padding(side, edge, side, edge);
            if (_root.Padding != padding) _root.Padding = padding;
        }

        private void WireEvents()
        {
            _tabs.SelectedIndexChanged += (_, _) => OnPageSelected(_tabs.SelectedIndex);

            _searchHdr.TextChanged += (_, _) => RebuildGames(ProgramListKind.Hdr);
            _searchSdr.TextChanged += (_, _) => RebuildGames(ProgramListKind.Sdr);
            _searchIme.TextChanged += (_, _) => RebuildImeRules();

            _imeRules.ToggleChanged += (_, item) =>
            {
                if (_loadingSettings) return;
                _engine.SetImeRule(item.Name, item.Enabled);
            };

            _gamesHdr.BrightnessToggled += (_, item) => OnGameBrightnessChanged(item, ProgramListKind.Hdr);
            _gamesSdr.BrightnessToggled += (_, item) => OnGameBrightnessChanged(item, ProgramListKind.Sdr);

            _gamesHdr.ItemActivated += (_, item) => OnGameItemActivated(item);
            _gamesSdr.ItemActivated += (_, item) => OnGameItemActivated(item);

            _swAutostart.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                if (_startup.SetAutostart(_swAutostart.Checked)) return;

                MessageBox.Show(this, "无法更新 Windows 启动项。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                ApplySwitch(_swAutostart, _startup.IsAutostartEnabled());
            };

            _swHdrControl.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                _setPaused(!_swHdrControl.Checked);
            };

            _desktopBrightness.ValueChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                OnDesktopBrightnessChanged();
            };

            _swBrightnessControl.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                OnBrightnessControlChanged(_swBrightnessControl.Checked);
            };

            _swForegroundFill.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;

                bool enabled = _swForegroundFill.Checked;
                _engine.Update(config => config with { EnableForegroundFullscreen = enabled });
                _setForegroundFill(enabled);
            };

            _swForceChineseIme.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                bool enabled = _swForceChineseIme.Checked;
                _engine.Update(config => config with { ForceChineseImeOnInput = enabled });
                _engine.Log("IME", enabled ? "用户开启了「输入框自动中文输入法」。" : "用户关闭了「输入框自动中文输入法」。");
            };

            _swIdleBlackScreen.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                bool enabled = _swIdleBlackScreen.Checked;
                _engine.Update(config => config with { EnableIdleBlackScreen = enabled });
                _engine.Log("IDLE", enabled ? "用户开启了「鼠标闲置黑屏」。" : "用户关闭了「鼠标闲置黑屏」。");
            };

            _idleBlackScreenSeconds.ValueChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                int seconds = _idleBlackScreenSeconds.Value;
                _engine.Update(config => config with { IdleBlackScreenSeconds = seconds });
                _engine.Log("IDLE", $"用户将黑屏等待时间设为 {seconds} 秒。");
            };

            Resize += (_, _) =>
            {
                if (WindowState == FormWindowState.Minimized)
                    BeginInvoke(new Action(HideToTray));
                else
                    UpdateContentWidth();
            };

            FormClosing += (_, e) =>
            {
                if (_reallyExit || e.CloseReason != CloseReason.UserClosing) return;
                e.Cancel = true;
                HideToTray();
            };
        }

        private void ApplySwitch(ToggleSwitch toggle, bool value)
        {
            _loadingSettings = true;
            try { toggle.Checked = value; }
            finally { _loadingSettings = false; }
        }

        public void ShowFromTray()
        {
            if (!Visible)
            {
                LoadSettings();
                RebuildAllGames();
                Show();
            }

            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;

            WindowActivation.BringToForeground(Handle);
            RefreshView();
        }

        public void HideToTray()
        {
            if (IsDisposed) return;

            Hide();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            HiddenToTray?.Invoke(this, EventArgs.Empty);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_SYSCOMMAND && ((int)m.WParam.ToInt64() & SC_MINIMIZE_MASK) == SC_MINIMIZE)
            {
                HideToTray();
                return;
            }
            base.WndProc(ref m);
        }

        public void AllowExit() => _reallyExit = true;

        public void RefreshView()
        {
            var status = _engine.Status;

            UpdateWindowTitle(status);

            if (_swHdrControl.Checked != !status.Paused) ApplySwitch(_swHdrControl, !status.Paused);
        }

        private void UpdateWindowTitle(EngineStatus status)
        {
            string hdrState = status.Paused
                ? (status.HdrOn ? "HDR 开·暂停" : "自动化暂停")
                : status.HdrOn ? "HDR 开" : "HDR 关";

            Text = $"HDR 亮控 · {hdrState}";
        }

        private void LoadSettings()
        {
            _loadingSettings = true;
            try
            {
                _swHdrControl.Checked = !_engine.Paused;
                _swAutostart.Checked = _startup.IsAutostartEnabled();
                _swBrightnessControl.Checked = IsBrightnessControlEnabled();
                ApplySwitch(_swForegroundFill, _engine.Read(config => config.EnableForegroundFullscreen));
                ApplySwitch(_swForceChineseIme, _engine.Read(config => config.ForceChineseImeOnInput));
                ApplySwitch(_swIdleBlackScreen, _engine.Read(config => config.EnableIdleBlackScreen));
                _idleBlackScreenSeconds.Value = _engine.Read(config => config.IdleBlackScreenSeconds);
                _desktopBrightness.Value = _engine.Read(config => config.DesktopBrightness);
                RebuildImeRules();
            }
            finally { _loadingSettings = false; }
        }
    }
}
