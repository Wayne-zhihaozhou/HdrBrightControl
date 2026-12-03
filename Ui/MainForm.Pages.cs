using System;
using System.Drawing;
using System.Windows.Forms;

namespace HdrBrightControl
{
    public sealed partial class MainForm
    {
        private const int SectionHeaderFirstHeight = 34;
        private const int SectionHeaderHeight = 46;
        private const int SectionDescriptionHeight = 30;
        private const int SettingRowHeight = 68;
        private const int ActionRowHeight = 52;
        private const int SearchRowHeight = 46;
        private const int HintRowHeight = 30;
        private const int RowHorizontalMargin = 18;
        private const int RowTitleTop = 10;
        private const int RowTitleHeight = 22;
        private const int RowDescriptionTop = 32;
        private const int RowDescriptionHeight = 20;
        private const int ButtonSpacing = 8;

        private Control BuildGamesPage(ProgramListKind kind)
        {
            var page = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Margin = new Padding(0) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, HintRowHeight));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, SearchRowHeight));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, ActionRowHeight));

            var list = kind == ProgramListKind.Sdr ? _gamesSdr : _gamesHdr;
            var search = kind == ProgramListKind.Sdr ? _searchSdr : _searchHdr;

            page.Controls.Add(BuildGamesHint(kind), 0, 0);
            page.Controls.Add(BuildSearchCard(search), 0, 1);

            var listCard = new RoundedPanel
            {
                Radius = 12,
                BackColor = Theme.Surface,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Padding = new Padding(6)
            };
            listCard.Controls.Add(list);
            _toolTip.SetToolTip(list, "双击条目可启动该程序");
            page.Controls.Add(listCard, 0, 2);
            page.Controls.Add(BuildGamesActions(kind), 0, 3);

            return page;
        }

        private static Control BuildGamesHint(ProgramListKind kind)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, Margin = new Padding(0) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.Controls.Add(new Label
            {
                Text = kind == ProgramListKind.Sdr
                    ? "开启应用后，其运行期间将强制保持 SDR　·　双击条目可启动程序"
                    : "开启应用后，其运行期间将使用 HDR　·　双击条目可启动程序",
                Font = Theme.Small,
                ForeColor = Theme.Muted,
                AutoSize = false,
                AutoEllipsis = true,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(2, 0, 0, 0)
            }, 0, 0);
            return row;
        }

        private static Control BuildSearchCard(TextBox search)
        {
            var card = new RoundedPanel
            {
                Radius = 8,
                BackColor = Theme.Input,
                BorderColor = Theme.Border,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 0, 10),
                Size = new Size(CardWidth, 34)
            };

            var icon = new Label
            {
                Text = Theme.GlyphSearch,
                Font = Theme.IconFont,
                ForeColor = Theme.Muted,
                BackColor = Theme.Input,
                TextAlign = ContentAlignment.MiddleCenter,
                AutoSize = false
            };

            search.BackColor = Theme.Input;
            search.ForeColor = Theme.Text;
            search.Font = Theme.Body;

            card.Controls.Add(icon);
            card.Controls.Add(search);
            card.Layout += (_, _) => LayoutSearchCard(card, icon, search);
            return card;
        }

        private static void LayoutSearchCard(RoundedPanel card, Label icon, TextBox search)
        {
            int S(int value) => card.LogicalToDeviceUnits(value);

            int height = card.ClientSize.Height;
            icon.SetBounds(S(8), S(1), S(26), Math.Max(0, height - S(2)));

            int textLeft = S(40);
            search.SetBounds(textLeft, Math.Max(0, (height - search.Height) / 2),
                             Math.Max(0, card.ClientSize.Width - textLeft - S(12)), search.Height);
        }

        private Control BuildGamesActions(ProgramListKind kind)
        {
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };

            var addExe = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加程序", AutoSize = true };
            var addRunning = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加正在运行", AutoSize = true };
            var remove = new ModernButton { Glyph = Theme.GlyphDelete, Text = "移除", AutoSize = true };

            _toolTip.SetToolTip(addExe, "选择游戏的 .exe 文件");
            _toolTip.SetToolTip(addRunning, "从正在运行的程序中选择");
            _toolTip.SetToolTip(remove, "移除选中的游戏或程序");

            addExe.Click += (_, _) => OnAddExe(kind);
            addRunning.Click += (_, _) => OnAddRunning(kind);
            remove.Click += (_, _) => OnRemoveGame(kind);

            foreach (var button in new Control[] { addExe, addRunning, remove })
            {
                button.Margin = new Padding(0, 0, ButtonSpacing, 0);
                buttons.Controls.Add(button);
            }
            return buttons;
        }

        private Control BuildImePage()
        {
            var page = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Margin = new Padding(0) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, HintRowHeight));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, ActionRowHeight));

            var hint = new Label
            {
                UseMnemonic = false,
                Text = "开 = 焦点进入输入框时自动切换中文输入法　·　关 = 不自动切换　·　未添加的程序默认自动切换",
                Font = Theme.Small,
                ForeColor = Theme.Muted,
                AutoSize = false,
                AutoEllipsis = true,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(2, 0, 0, 0)
            };

            _imeRulesHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };

            page.Controls.Add(hint, 0, 0);
            page.Controls.Add(_imeRulesHost, 0, 1);
            page.Controls.Add(BuildImeActions(), 0, 2);
            return page;
        }

        private void RebuildImeRules()
        {
            if (_imeRulesHost == null) return;

            while (_imeRulesHost.Controls.Count > 0)
            {
                var old = _imeRulesHost.Controls[0];
                _imeRulesHost.Controls.RemoveAt(0);
                old.Dispose();
            }

            var table = CreateScrollPage();
            var rules = _engine.GetImeRules();

            if (_selectedImeRule != null &&
                !rules.Exists(rule => string.Equals(rule.Name, _selectedImeRule, StringComparison.OrdinalIgnoreCase)))
                _selectedImeRule = null;

            if (rules.Count == 0)
            {
                table.AddRow(new Label
                {
                    UseMnemonic = false,
                    Text = "暂无规则。未添加的程序默认自动切换中文输入法；使用下方按钮添加需要单独控制的程序。",
                    Font = Theme.Small,
                    ForeColor = Theme.Muted,
                    AutoSize = false,
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Margin = new Padding(2, 0, 0, 0)
                }, SettingRowHeight);
            }

            foreach (var (name, enabled) in rules)
            {
                var toggle = new ToggleSwitch { Checked = enabled };

                string procName = name;
                toggle.CheckedChanged += (_, _) =>
                {
                    if (_loadingSettings) return;
                    _engine.SetImeRule(procName, toggle.Checked);
                };

                var row = SettingRow(name, $"{name}.exe　·　按前台窗口进程匹配", toggle);
                row.Tag = procName;
                row.Cursor = Cursors.Hand;
                row.BackColor = string.Equals(procName, _selectedImeRule, StringComparison.OrdinalIgnoreCase)
                    ? Theme.ButtonBack
                    : Theme.Surface;
                _toolTip.SetToolTip(row, "点击选中该规则，再用底部「移除」按钮删除");

                void SelectRow(object? sender, EventArgs e) => SelectImeRule(procName);
                row.Click += SelectRow;
                foreach (Control child in row.Controls)
                {
                    if (child is not Label) continue;
                    child.Cursor = Cursors.Hand;
                    child.Click += SelectRow;
                }

                table.AddRow(row, SettingRowHeight);
            }

            table.AddFillerRow();
            table.Dock = DockStyle.Fill;
            _imeRulesHost.Controls.Add(table);
        }

        private void SelectImeRule(string procName)
        {
            _selectedImeRule = procName;
            if (_imeRulesHost == null || _imeRulesHost.Controls.Count == 0) return;

            foreach (Control control in _imeRulesHost.Controls[0].Controls)
            {
                if (control is not RoundedPanel row || row.Tag is not string key) continue;
                row.BackColor = string.Equals(key, procName, StringComparison.OrdinalIgnoreCase)
                    ? Theme.ButtonBack
                    : Theme.Surface;
            }
        }

        private Control BuildImeActions()
        {
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };

            var addExe = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加程序", AutoSize = true };
            var addRunning = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加正在运行", AutoSize = true };
            var remove = new ModernButton { Glyph = Theme.GlyphDelete, Text = "移除", AutoSize = true };

            _toolTip.SetToolTip(addExe, "选择程序的 .exe 文件，添加输入法规则");
            _toolTip.SetToolTip(addRunning, "从正在运行的程序中选择，添加输入法规则");
            _toolTip.SetToolTip(remove, "移除选中的规则（恢复默认自动切换中文）");

            addExe.Click += (_, _) => OnAddImeExe();
            addRunning.Click += (_, _) => OnAddImeRunning();
            remove.Click += (_, _) => OnRemoveImeRule();

            foreach (var button in new Control[] { addExe, addRunning, remove })
            {
                button.Margin = new Padding(0, 0, ButtonSpacing, 0);
                buttons.Controls.Add(button);
            }
            return buttons;
        }

        private Control BuildSettingsPage()
        {
            var page = CreateScrollPage();

            AddSection(page, "常规", "启动、HDR 控制和桌面亮度。", first: true);
            page.AddRow(SettingRow("开机自启动", "登录时隐藏启动到托盘。", _swAutostart), SettingRowHeight);
            page.AddRow(SettingRow("启用 HDR 控制", "关闭后不再自动切换 HDR。", _swHdrControl), SettingRowHeight);
            page.AddRow(SettingRow("启用亮度控制", "关闭后不再调整电视亮度。", _swBrightnessControl), SettingRowHeight);
            page.AddRow(SettingRow("前台窗口铺满屏幕", "开启后，当前前台窗口会被设为窗口式全屏（尺寸等于显示器分辨率），应用运行期间持续生效。", _swForegroundFill), SettingRowHeight);
            page.AddRow(SettingRow("输入框自动中文输入法", "焦点进入输入框时自动切换到中文输入法（微软拼音）；可在「输入法」页按程序单独设置开关。", _swForceChineseIme), SettingRowHeight);
            page.AddRow(SettingRow("鼠标闲置黑屏", "鼠标超过设定时间无操作时，所有显示器覆盖纯黑（#000000）并隐藏指针；移动鼠标立即恢复。", _swIdleBlackScreen), SettingRowHeight);
            page.AddRow(SettingRow("黑屏等待时间（秒）", "鼠标无操作多久后进入黑屏，范围 10–3600 秒，默认 60 秒。", _idleBlackScreenSeconds), SettingRowHeight);
            page.AddRow(SettingRow("桌面亮度", "应用不在 HDR / SDR 列表中时使用的电视亮度。", _desktopBrightness), SettingRowHeight);

            AddSection(page, "高级", "设置文件、日志和重置。");
            page.AddRow(BuildAdvancedActions(), ActionRowHeight);
            page.AddFillerRow();
            return page;
        }

        private Control BuildAdvancedActions()
        {
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };

            var openConfig = new ModernButton { Glyph = Theme.GlyphDocument, Text = "打开 config.json", AutoSize = true, Margin = new Padding(0, 0, ButtonSpacing, 0) };
            var reload = new ModernButton { Glyph = Theme.GlyphRefresh, Text = "重新加载 config.json", AutoSize = true, Margin = new Padding(0, 0, ButtonSpacing, 0) };
            var openLog = new ModernButton { Glyph = Theme.GlyphFolder, Text = "打开日志文件", AutoSize = true, Margin = new Padding(0, 0, ButtonSpacing, 0) };
            var reset = new ModernButton { Text = "恢复默认设置", AutoSize = true, Margin = new Padding(0) };

            openConfig.Click += (_, _) => OpenInNotepad(HdrEngine.ConfigPath);
            openLog.Click += (_, _) => OpenInNotepad(HdrEngine.LogPath);
            reload.Click += (_, _) => ReloadConfig();
            reset.Click += (_, _) => OnResetSettings();

            actions.Controls.Add(openConfig);
            actions.Controls.Add(reload);
            actions.Controls.Add(openLog);
            actions.Controls.Add(reset);
            return actions;
        }

        private Control BuildTestPage()
        {
            var page = CreateScrollPage();
            AddSection(page, "测试", "测试电视连接和设置亮度。");
            var actions = BuildTestActions();
            int actionHeight = actions.GetPreferredSize(new Size(CardWidth, 0)).Height;
            page.AddRow(actions, actionHeight);
            page.AddFillerRow();
            return page;
        }

        private Control BuildTestActions()
        {
            _tvStatusLabel = new Label
            {
                UseMnemonic = false,
                Text = "就绪",
                Font = Theme.Small,
                ForeColor = Theme.Muted,
                Dock = DockStyle.Left,
                AutoSize = true
            };

            var testButton = new ModernButton { Text = "测试连接", AutoSize = true, Margin = new Padding(ButtonSpacing) };
            var pairButton = new ModernButton { Text = "重新配对", AutoSize = true, Margin = new Padding(ButtonSpacing) };
            var brightnessLow = new ModernButton { Text = "亮度 0", AutoSize = true, Margin = new Padding(ButtonSpacing) };
            var brightnessHigh = new ModernButton { Text = "亮度 100", AutoSize = true, Margin = new Padding(ButtonSpacing) };
            var hdrOn = new ModernButton { Text = "HDR 开", AutoSize = true, Margin = new Padding(ButtonSpacing) };
            var hdrOff = new ModernButton { Text = "HDR 关", AutoSize = true, Margin = new Padding(ButtonSpacing) };

            _toolTip.SetToolTip(testButton, "验证电视是否可达");
            _toolTip.SetToolTip(pairButton, "启动 TV CLI 配对流程");
            _toolTip.SetToolTip(brightnessLow, "将电视亮度设为 0");
            _toolTip.SetToolTip(brightnessHigh, "将电视亮度设为 100");
            _toolTip.SetToolTip(hdrOn, "强制开启电视 HDR");
            _toolTip.SetToolTip(hdrOff, "强制关闭电视 HDR");

            testButton.Click += async (_, _) => await ShowTvResultAsync("测试中...", TvCli.TestConnectionAsync);
            pairButton.Click += async (_, _) => await ShowTvResultAsync("配对中...", TvCli.PairAsync);
            brightnessLow.Click += async (_, _) => await ShowTvResultAsync("设置中...", () => SetTestBrightnessAsync(0));
            brightnessHigh.Click += async (_, _) => await ShowTvResultAsync("设置中...", () => SetTestBrightnessAsync(100));
            hdrOn.Click += async (_, _) => await ShowHdrResultAsync("开启中...", true);
            hdrOff.Click += async (_, _) => await ShowHdrResultAsync("关闭中...", false);

            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                FlowDirection = FlowDirection.TopDown,
                Margin = new Padding(0, 4, 0, 0),
                Padding = new Padding(0)
            };

            panel.Controls.Add(testButton);
            panel.Controls.Add(pairButton);
            panel.Controls.Add(brightnessLow);
            panel.Controls.Add(brightnessHigh);
            panel.Controls.Add(hdrOn);
            panel.Controls.Add(hdrOff);
            panel.Controls.Add(_tvStatusLabel);
            return panel;
        }
        private static SmoothScrollTable CreateScrollPage()
        {
            var page = new SmoothScrollTable
            {
                ColumnCount = 1,
                Margin = new Padding(0),
                AutoScroll = true,
                Padding = new Padding(0, 0, SystemInformation.VerticalScrollBarWidth, 0)
            };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Theme.UseDarkScrollbars(page);
            return page;
        }

        private static void AddSection(SmoothScrollTable page, string title, string description, bool first = false)
        {
            page.AddRow(SectionHeader(title), first ? SectionHeaderFirstHeight : SectionHeaderHeight);
            page.AddRow(SectionDescription(description), SectionDescriptionHeight);
        }

        private static Label SectionHeader(string text) => new()
        {
            UseMnemonic = false,
            Text = text,
            Font = Theme.Section,
            ForeColor = Theme.Text,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            Margin = new Padding(2, 0, 0, 2),
            AutoSize = false
        };

        private static Label SectionDescription(string text) => new()
        {
            UseMnemonic = false,
            Text = text,
            Font = Theme.Small,
            ForeColor = Theme.Muted,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.TopLeft,
            Margin = new Padding(2, 0, 0, 6),
            AutoSize = false
        };

        private static RoundedPanel SettingRow(string title, string description, Control control)
        {
            const int width = CardWidth - 8;
            const int height = 60;

            var row = new RoundedPanel
            {
                Radius = 10,
                BackColor = Theme.Surface,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 8),
                Size = new Size(width, height)
            };

            var titleLabel = new Label
            {
                UseMnemonic = false,
                Text = title,
                Font = Theme.Semibold,
                ForeColor = Theme.Text,
                AutoSize = false,
                AutoEllipsis = true
            };
            int initialTextWidth = width - RowHorizontalMargin - control.Width - 34;
            titleLabel.SetBounds(RowHorizontalMargin, RowTitleTop, initialTextWidth, RowTitleHeight);

            var descriptionLabel = new Label
            {
                UseMnemonic = false,
                Text = description,
                Font = Theme.Small,
                ForeColor = Theme.Muted,
                AutoSize = false,
                AutoEllipsis = true
            };
            descriptionLabel.SetBounds(RowHorizontalMargin, RowDescriptionTop, initialTextWidth, RowDescriptionHeight);

            control.Location = new Point(width - RowHorizontalMargin - control.Width, (height - control.Height) / 2);

            row.Controls.Add(control);
            row.Controls.Add(titleLabel);
            row.Controls.Add(descriptionLabel);

            row.Layout += (_, _) => LayoutSettingRow(row, control, titleLabel, descriptionLabel);
            return row;
        }

        private static void LayoutSettingRow(RoundedPanel row, Control control, Label titleLabel, Label descriptionLabel)
        {
            int S(int value) => row.LogicalToDeviceUnits(value);

            int rowWidth = row.ClientSize.Width;
            int rowHeight = row.ClientSize.Height;
            control.Location = new Point(rowWidth - S(RowHorizontalMargin) - control.Width, (rowHeight - control.Height) / 2);

            int textWidth = Math.Max(0, control.Left - S(16) - S(RowHorizontalMargin));
            int titleHeight = titleLabel.PreferredHeight;
            int descriptionHeight = descriptionLabel.PreferredHeight;
            int top = Math.Max(0, (rowHeight - titleHeight - descriptionHeight) / 2);

            titleLabel.SetBounds(S(RowHorizontalMargin), top, textWidth, titleHeight);
            descriptionLabel.SetBounds(S(RowHorizontalMargin), top + titleHeight, textWidth, descriptionHeight);
        }
    }
}
