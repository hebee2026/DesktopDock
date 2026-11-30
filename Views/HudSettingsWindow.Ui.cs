using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopDock.Models;
using DesktopDock.Services;

namespace DesktopDock.Views
{
    /// <summary>
    /// 壁纸组件外观设置的外观层：macOS 深色卡片风（圆角窗口、分组卡片、iOS 开关、细滑杆），
    /// 以及「布局预设」——原来的「整体位置与倾角」滑杆已经收进预设里。
    /// </summary>
    public partial class HudSettingsWindow
    {
        private static readonly Brush CardBg = Solid("#2C2C2E");
        private static readonly Brush FieldBg = Solid("#1C1C1E");
        private static readonly Brush FieldBorder = Solid("#3A3A3C");
        private static readonly Brush SplitLine = Solid("#3A3A3C");
        private static readonly Brush TextMain = Solid("#FFFFFF");
        private static readonly Brush TextDim = Solid("#9A9AA0");
        private static readonly Brush AccentBlue = Solid("#0A84FF");

        private readonly ComboBox _preset = new ComboBox();
        private readonly ComboBox _layoutCombo = new ComboBox();
        private readonly Button _applyPreset = new Button();
        private readonly Button _saveLayout = new Button();
        private readonly Button _resetAppearance = new Button();
        private readonly Button _closeWindow = new Button();
        private ScrollViewer _scroller;

        private static readonly string[] PresetNames =
        {
            "默认（左下角）",
            "居中偏下",
            "顶部偏右",
            "轻微倾斜 −6°",
            "我的布局"
        };

        /// <summary>内置预设：只动位置和倾角，不动颜色/字号</summary>
        private static readonly LayoutPreset[] BuiltInPresets =
        {
            new LayoutPreset(),
            new LayoutPreset { OffX = 430, OffY = -60 },
            new LayoutPreset { OffX = 520, OffY = 180 },
            new LayoutPreset { Tilt = -6, TiltPerf = -6, TiltMusic = 0, TiltLyric = 0, TiltBeat = 0 }
        };

        /// <summary>样式加载失败时返回 null，控件退回系统默认外观（不让窗口直接崩）</summary>
        private Style S(string key)
        {
            return Resources.Contains(key) ? Resources[key] as Style : null;
        }

        /// <summary>
        /// 用物理像素把窗口摆到主屏工作区正中：WPF 的 Left/Top 在 150% 缩放下会被当成像素，
        /// 直接算 DIP 会把窗口放到屏幕外（底部的「各组件位置」永远够不着）。
        /// </summary>
        private void PlaceCentered()
        {
            try
            {
                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                ScreenInfo screen = ScreenInfo.Primary;
                if (screen.WorkWidth <= 0) return;

                Native.RECT rect;
                if (!Native.GetWindowRect(hwnd, out rect)) return;

                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                int margin = (int)Math.Round(24 * screen.Scale);
                int maxH = screen.WorkHeight - margin * 2;
                if (h > maxH) h = maxH;
                if (w > screen.WorkWidth - margin * 2) w = screen.WorkWidth - margin * 2;

                int x = screen.WorkLeft + (screen.WorkWidth - w) / 2;
                int y = screen.WorkTop + (screen.WorkHeight - h) / 2;

                Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                SettingsStore.Log("外观窗口定位: " + x + "," + y + " " + w + "x" + h + " (屏 " + screen.WorkWidth + "x" + screen.WorkHeight + " scale " + screen.Scale + ")");
            }
            catch (Exception ex)
            {
                SettingsStore.Log("外观窗口定位失败: " + ex.Message);
            }
        }
        private void BuildUi()
        {
            Resources.MergedDictionaries.Add(BuildStyles());

            var root = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = Solid("#1C1C1E"),
                BorderBrush = Solid("#303032"),
                BorderThickness = new Thickness(1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 30,
                    ShadowDepth = 10,
                    Opacity = 0.55,
                    Color = Colors.Black
                }
            };
            root.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
                try { DragMove(); } catch { }
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
            grid.RowDefinitions.Add(new RowDefinition());

            // ── 标题栏 ──
            var header = new Grid { Margin = new Thickness(20, 0, 12, 0) };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = "壁纸组件外观",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMain,
                VerticalAlignment = VerticalAlignment.Center
            };
            header.Children.Add(title);

            _closeWindow.Content = "✕";
            _closeWindow.Width = 26;
            _closeWindow.Height = 26;
            _closeWindow.FontSize = 12;
            _closeWindow.ToolTip = "关闭";
            _closeWindow.Style = S("IconButton");
            _closeWindow.Click += (s, e) => Close();
            Grid.SetColumn(_closeWindow, 1);
            header.Children.Add(_closeWindow);

            grid.Children.Add(header);

            // ── 内容 ──
            var panel = new StackPanel { Margin = new Thickness(18, 2, 18, 18) };

            panel.Children.Add(Head("布局"));

            var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            _preset.Style = S("IosCombo");
            _preset.Width = 210;
            foreach (string name in PresetNames) _preset.Items.Add(name);
            _preset.SelectedIndex = 0;
            presetRow.Children.Add(_preset);

            _applyPreset.Content = "应用";
            _applyPreset.Style = S("PillPrimary");
            _applyPreset.Margin = new Thickness(8, 0, 0, 0);
            _applyPreset.Click += (s, e) => ApplySelectedPreset();
            presetRow.Children.Add(_applyPreset);

            _saveLayout.Content = "存为「我的布局」";
            _saveLayout.Style = S("PillSecondary");
            _saveLayout.Margin = new Thickness(8, 0, 0, 0);
            _saveLayout.Click += (s, e) => SaveCurrentLayout();
            presetRow.Children.Add(_saveLayout);

            _layoutCombo.Style = S("IosCombo");
            _layoutCombo.Height = 30;
            _layoutCombo.Items.Add("经典：全部在左下角");
            _layoutCombo.Items.Add("两条：状态在顶部，播放/歌词在底部");
            _layoutCombo.SelectedIndex = Math.Max(0, Math.Min(1, _s.HudLayout));
            _layoutCombo.SelectionChanged += (s, e) =>
            {
                if (_loading || _layoutCombo.SelectedIndex < 0) return;
                _s.HudLayout = _layoutCombo.SelectedIndex;
            };

            Section(panel, null, LabeledRow("版式", _layoutCombo), presetRow,
                Hint("位置和倾角不再用滑杆调：选一个预设点「应用」，或把现在满意的布局存成「我的布局」。"));

            // ── 字体 ──
            panel.Children.Add(Head("字体"));
            _font.Style = S("IosCombo");
            _font.Height = 30;
            _font.Items.Add("（默认：微软雅黑）");
            try
            {
                using (var ifc = new System.Drawing.Text.InstalledFontCollection())
                {
                    foreach (string name in ifc.Families.Select(f => f.Name).Distinct().OrderBy(n => n))
                        _font.Items.Add(name);
                }
            }
            catch (Exception ex)
            {
                SettingsStore.Log("枚举字体失败: " + ex.Message);
            }

            // 各组件字体下拉要和主字体下拉有同样的选项（索引 0 = 跟随）
            foreach (ComboBox cb in new[] { _fontPerf, _fontMusic, _fontLyric, _fontBeat })
            {
                cb.Style = S("IosCombo");
                cb.Height = 28;
                foreach (object option in _font.Items) cb.Items.Add(option);
                cb.SelectedIndex = 0;
            }

            var fontRow = LabeledRow("界面字体", _font);
            _font.HorizontalAlignment = HorizontalAlignment.Stretch;

            var perFontRows = new UIElement[]
            {
                ComboRow("性能块", _fontPerf),
                ComboRow("播放器", _fontMusic),
                ComboRow("歌词", _fontLyric),
                ComboRow("节奏条", _fontBeat)
            };
            Section(panel, null, fontRow);
            Section(panel, "各组件字体（留空跟随界面字体）", perFontRows);

            // ── 颜色 ──
            panel.Children.Add(Head("颜色"));
            _text.Style = S("IosTextBox");
            _sub.Style = S("IosTextBox");
            _accent.Style = S("IosTextBox");
            _clockMain.Style = S("IosTextBox");
            _clockSub.Style = S("IosTextBox");
            _lyricsDir.Style = S("IosTextBox");

            Section(panel, null,
                SwitchRow("自定义颜色（关掉 = 跟随壁纸明暗自动配色）", _custom),
                SwitchRow("显示专辑封面", _showCover),
                SwitchRow("显示歌词译文（双语歌词时）", _showTrans),
                ColorRow("主文字", _text),
                ColorRow("次文字", _sub),
                ColorRow("强调色", _accent),
                Hint("格式 #RRGGBB，例如 #F2FEFF"));

            // ── 歌词 ──
            panel.Children.Add(Head("歌词"));
            _lyricAuto.Margin = new Thickness(0);
            _lyricReload.Style = S("PillSecondary");
            _lyricReload.Margin = new Thickness(0, 6, 0, 6);
            _lyricReload.HorizontalAlignment = HorizontalAlignment.Left;

            Section(panel, null,
                FolderRow("歌词目录", _lyricsDir),
                SwitchRow("歌词自动重扫（每 2 分钟）", _lyricAuto),
                _lyricReload,
                Hint("外部播放器（QQ音乐等）按「歌名 - 歌手.lrc」在这里找歌词"));

            // ── 样式 ──
            panel.Children.Add(Head("样式"));
            _clockStyle.Style = S("IosCombo");
            _clockStyle.Height = 30;
            _clockStyle.Items.Add("横排（默认）");
            _clockStyle.Items.Add("竖排（时分上下）");
            _clockStyle.Items.Add("极简（只显示时间）");
            _clockStyle.Items.Add("大字（时间放大）");
            _clockStyle.Items.Add("卡片式（带底板）");
            _clockStyle.Items.Add("居中（日期也居中）");
            _clockStyle.Items.Add("大日期（日期为主）");

            _playerStyle.Style = S("IosCombo");
            _playerStyle.Height = 30;
            _playerStyle.Items.Add("经典（小封面）");
            _playerStyle.Items.Add("极简（无封面）");
            _playerStyle.Items.Add("大封面");

            Section(panel, null,
                LabeledRow("时钟样式", _clockStyle),
                LabeledRow("播放器样式", _playerStyle));

            // ── 时间组件配色 ──
            panel.Children.Add(Head("时间组件配色"));
            _clockCustom.Margin = new Thickness(0);
            Section(panel, null,
                SwitchRow("时间组件用自定义颜色", _clockCustom),
                ColorRow("时间主色", _clockMain),
                ColorRow("日期/秒", _clockSub));

            // ── 组件开关 ──
            panel.Children.Add(Head("组件开关"));
            Section(panel, null,
                SwitchRow("性能块", _wPerf),
                SwitchRow("播放器", _wMusic),
                SwitchRow("歌词", _wLyrics),
                SwitchRow("节奏条", _wBeat),
                SwitchRow("CPU", _wCpu),
                SwitchRow("RAM", _wRam),
                SwitchRow("GPU（合计）", _wGpu),
                SwitchRow("磁盘（DISK 行）", _wDisk),
                SwitchRow("GPU0（核显）", _wGpu0),
                SwitchRow("GPU1（独显）", _wGpu1),
                SwitchRow("交换 GPU0 / GPU1（显示反了就开）", _swapGpu));

            // ── 字号 ──
            panel.Children.Add(Head("字号"));
            Section(panel, null,
                SliderRow("曲名", _titleSize),
                SliderRow("歌手", _artistSize),
                SliderRow("进度 / 状态", _timeSize),
                SliderRow("歌词", _lyricSize),
                SliderRow("性能条", _perfSize));

            // ── 尺寸 ──
            panel.Children.Add(Head("尺寸"));
            Section(panel, null,
                SliderRow("性能条长度", _barWidth),
                SliderRow("歌词块宽度（0 = 自适应）", _lyricWidth),
                SliderRow("播放器宽度", _playerWidth));

            // ── 节奏条 ──
            panel.Children.Add(Head("节奏条"));
            Section(panel, null,
                SliderRow("柱子数量", _beatN),
                SliderRow("节奏条高度", _beatH),
                SliderRow("柱子粗细", _beatBarWidth));

            // ── 各组件位置 ──
            panel.Children.Add(Head("各组件位置"));
            Section(panel, null,
                SliderRow("性能 左右", _perfX),
                SliderRow("性能 上下", _perfY),
                SliderRow("播放器 左右", _musX),
                SliderRow("播放器 上下", _musY),
                SliderRow("歌词 左右", _lyrX),
                SliderRow("歌词 上下", _lyrY),
                SliderRow("节奏条 左右", _beatX),
                SliderRow("节奏条 上下", _beatY));

            // ── 各组件旋转 ──
            panel.Children.Add(Head("各组件旋转"));
            Section(panel, null,
                SliderRow("性能", _tiltPerf),
                SliderRow("播放器", _tiltMusic),
                SliderRow("歌词", _tiltLyric),
                SliderRow("节奏条", _tiltBeat));

            // ── 底部 ──
            _hint.Text = "改完即时生效并自动保存。想回到跟随壁纸明暗，把「自定义颜色」关掉即可。";
            _hint.Margin = new Thickness(4, 16, 4, 10);
            _hint.FontSize = 11;
            _hint.Foreground = TextDim;
            panel.Children.Add(_hint);

            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            _resetAppearance.Content = "恢复默认外观";
            _resetAppearance.Style = S("PillSecondary");
            _resetAppearance.Margin = new Thickness(0, 0, 8, 0);
            _resetAppearance.Click += (s, e) => ResetToDefaults();
            footer.Children.Add(_resetAppearance);

            var close = new Button
            {
                Content = "完成",
                Width = 88,
                Style = S("PillPrimary")
            };
            close.Click += (s, e) => Close();
            footer.Children.Add(close);
            panel.Children.Add(footer);

            var scroll = new ScrollViewer
            {
                Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 8, 0),
                Focusable = false
            };
            _scroller = scroll;
            Grid.SetRow(scroll, 1);
            grid.Children.Add(scroll);

            root.Child = grid;
            Content = root;
        }

        // ───────────────────── 预设 ─────────────────────

        private void ApplySelectedPreset()
        {
            int index = _preset.SelectedIndex;
            if (index < 0) return;

            LayoutPreset preset = index < BuiltInPresets.Length ? BuiltInPresets[index] : _s.MyLayout;
            if (preset == null)
            {
                _hint.Text = "还没有保存「我的布局」——调好之后点「存为「我的布局」」。";
                return;
            }

            _loading = true;
            _s.HudOffsetX = preset.OffX;
            _s.HudOffsetY = preset.OffY;
            _s.HudTilt = preset.Tilt;
            _s.HudPerfOffsetX = preset.PerfX;
            _s.HudPerfOffsetY = preset.PerfY;
            _s.HudMusicOffsetX = preset.MusicX;
            _s.HudMusicOffsetY = preset.MusicY;
            _s.HudLyricOffsetX = preset.LyricX;
            _s.HudLyricOffsetY = preset.LyricY;
            _s.HudBeatOffsetX = preset.BeatX;
            _s.HudBeatOffsetY = preset.BeatY;
            _s.HudTiltPerf = preset.TiltPerf;
            _s.HudTiltMusic = preset.TiltMusic;
            _s.HudTiltLyric = preset.TiltLyric;
            _s.HudTiltBeat = preset.TiltBeat;

            LoadFromSettings();
            _loading = false;

            _hint.Text = "已应用布局：" + (_preset.SelectedItem as string ?? "");
        }

        private void SaveCurrentLayout(bool silent = false)
        {
            _s.MyLayout = new LayoutPreset
            {
                OffX = _s.HudOffsetX,
                OffY = _s.HudOffsetY,
                Tilt = _s.HudTilt,
                PerfX = _s.HudPerfOffsetX,
                PerfY = _s.HudPerfOffsetY,
                MusicX = _s.HudMusicOffsetX,
                MusicY = _s.HudMusicOffsetY,
                LyricX = _s.HudLyricOffsetX,
                LyricY = _s.HudLyricOffsetY,
                BeatX = _s.HudBeatOffsetX,
                BeatY = _s.HudBeatOffsetY,
                TiltPerf = _s.HudTiltPerf,
                TiltMusic = _s.HudTiltMusic,
                TiltLyric = _s.HudTiltLyric,
                TiltBeat = _s.HudTiltBeat
            };

            if (silent) return;

            _preset.SelectedIndex = PresetNames.Length - 1;
            _hint.Text = "已把当前布局存成「我的布局」。";
        }

        // ───────────────────── 小部件 ─────────────────────

        private TextBlock Head(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = TextDim,
                Margin = new Thickness(4, 18, 0, 7)
            };
        }

        private static TextBlock Hint(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = TextDim,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 4, 2, 6)
            };
        }

        /// <summary>一张卡片：可选标题 + 若干行（行间自动加分隔线）</summary>
        private void Section(StackPanel host, string caption, params UIElement[] rows)
        {
            if (!string.IsNullOrEmpty(caption)) host.Children.Add(Head(caption));

            var inner = new StackPanel();
            for (int i = 0; i < rows.Length; i++)
            {
                if (i > 0) inner.Children.Add(new Border { Height = 1, Background = SplitLine, Margin = new Thickness(2, 0, 2, 0) });
                inner.Children.Add(rows[i]);
            }

            host.Children.Add(new Border
            {
                Background = CardBg,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 6, 12, 6),
                Child = inner
            });
        }

        private FrameworkElement SwitchRow(string label, CheckBox box)
        {
            box.Content = "";
            box.Style = S("IosSwitch");

            var grid = new Grid { Margin = new Thickness(2, 5, 2, 5) };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = TextMain,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            });

            Grid.SetColumn(box, 1);
            grid.Children.Add(box);
            return grid;
        }

        private FrameworkElement SliderRow(string label, Slider slider)
        {
            slider.Style = S("IosSlider");
            slider.Margin = new Thickness(0);

            var grid = new Grid { Margin = new Thickness(2, 3, 2, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });

            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = TextMain,
                Opacity = 0.92,
                VerticalAlignment = VerticalAlignment.Center
            });

            var value = new TextBlock
            {
                Text = Math.Round(slider.Value).ToString(),
                FontSize = 12,
                Foreground = TextDim,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Consolas")
            };
            slider.ValueChanged += (s, e) => value.Text = Math.Round(slider.Value).ToString();

            Grid.SetColumn(slider, 1);
            Grid.SetColumn(value, 2);
            grid.Children.Add(slider);
            grid.Children.Add(value);
            return grid;
        }

        private FrameworkElement LabeledRow(string label, Control control)
        {
            var grid = new Grid { Margin = new Thickness(2, 5, 2, 5) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());

            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = TextMain,
                Opacity = 0.92,
                VerticalAlignment = VerticalAlignment.Center
            });

            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
            return grid;
        }

        private FrameworkElement ComboRow(string label, ComboBox combo)
        {
            combo.Style = S("IosCombo");
            combo.Height = 28;
            return LabeledRow(label, combo);
        }

        private FrameworkElement ColorRow(string label, TextBox box)
        {
            var grid = new Grid { Margin = new Thickness(2, 4, 2, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = TextMain,
                Opacity = 0.92,
                VerticalAlignment = VerticalAlignment.Center
            });

            Grid.SetColumn(box, 1);
            grid.Children.Add(box);

            var swatch = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(7),
                Margin = new Thickness(8, 0, 0, 0),
                BorderThickness = new Thickness(1),
                BorderBrush = Solid("#4A4A4C"),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "点这里打开调色盘",
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(swatch, 2);
            grid.Children.Add(swatch);

            Action syncSwatch = () => swatch.Background = new SolidColorBrush(ParseColor(box.Text, Colors.White));
            box.TextChanged += (s, e) => syncSwatch();
            syncSwatch();

            swatch.MouseLeftButtonDown += (s, e) =>
            {
                using (var dlg = new System.Windows.Forms.ColorDialog())
                {
                    dlg.FullOpen = true;
                    dlg.AnyColor = true;
                    Color cur = ParseColor(box.Text, Colors.White);
                    dlg.Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B);
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        var c = dlg.Color;
                        box.Text = string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
                    }
                }
            };

            return grid;
        }

        private FrameworkElement FolderRow(string label, TextBox box)
        {
            var grid = new Grid { Margin = new Thickness(2, 4, 2, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = TextMain,
                Opacity = 0.92,
                VerticalAlignment = VerticalAlignment.Center
            });

            Grid.SetColumn(box, 1);
            grid.Children.Add(box);

            var pick = new Button
            {
                Content = "…",
                Width = 26,
                Height = 26,
                Style = S("PillSecondary"),
                Margin = new Thickness(8, 0, 0, 0),
                ToolTip = "选择文件夹"
            };
            Grid.SetColumn(pick, 2);
            grid.Children.Add(pick);

            pick.Click += (s, e) =>
            {
                using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
                {
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                        box.Text = dlg.SelectedPath;
                }
            };

            return grid;
        }

        private static Color ParseColor(string hex, Color fallback)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    string s = hex.Trim().TrimStart('#');
                    if (s.Length == 6)
                        return Color.FromRgb(
                            Convert.ToByte(s.Substring(0, 2), 16),
                            Convert.ToByte(s.Substring(2, 2), 16),
                            Convert.ToByte(s.Substring(4, 2), 16));
                }
            }
            catch { }
            return fallback;
        }

        private static Brush Solid(string hex) => new SolidColorBrush(ParseColor(hex, Colors.White));

        // ───────────────────── 样式表 ─────────────────────

        private ResourceDictionary BuildStyles()
        {
            const string xaml = @"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <Style x:Key='IosSwitch' TargetType='CheckBox'>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <Grid Background='Transparent'>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <ContentPresenter Grid.Column='0' VerticalAlignment='Center' Margin='0,0,10,0'/>
            <Border x:Name='Track' Grid.Column='1' Width='40' Height='24' CornerRadius='12'
                    Background='#39393D' VerticalAlignment='Center'>
              <Ellipse x:Name='Thumb' Width='20' Height='20' Fill='#FFFFFF'
                       HorizontalAlignment='Left' Margin='2,0,0,0'/>
            </Border>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Track' Property='Background' Value='#0A84FF'/>
              <Setter TargetName='Thumb' Property='HorizontalAlignment' Value='Right'/>
              <Setter TargetName='Thumb' Property='Margin' Value='0,0,2,0'/>
            </Trigger>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Track' Property='Opacity' Value='0.88'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='IosThumb' TargetType='Thumb'>
    <Setter Property='Width' Value='16'/>
    <Setter Property='Height' Value='16'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Thumb'>
          <Ellipse Width='16' Height='16' Fill='#FFFFFF'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='IosRepeatLeft' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RepeatButton'>
          <Border Height='4' CornerRadius='2' Background='#0A84FF' VerticalAlignment='Center'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='IosRepeatRight' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RepeatButton'>
          <Border Height='4' CornerRadius='2' Background='#3A3A3C' VerticalAlignment='Center'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='IosSlider' TargetType='Slider'>
    <Setter Property='Height' Value='26'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Slider'>
          <Grid VerticalAlignment='Center'>
            <Track x:Name='PART_Track'>
              <Track.DecreaseRepeatButton>
                <RepeatButton Style='{StaticResource IosRepeatLeft}' Command='Slider.DecreaseLarge'/>
              </Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton>
                <RepeatButton Style='{StaticResource IosRepeatRight}' Command='Slider.IncreaseLarge'/>
              </Track.IncreaseRepeatButton>
              <Track.Thumb>
                <Thumb Style='{StaticResource IosThumb}'/>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='IosTextBox' TargetType='TextBox'>
    <Setter Property='Foreground' Value='#FFFFFF'/>
    <Setter Property='CaretBrush' Value='#0A84FF'/>
    <Setter Property='SelectionBrush' Value='#0A84FF'/>
    <Setter Property='Background' Value='#141416'/>
    <Setter Property='BorderBrush' Value='#3A3A3C'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Height' Value='28'/>
    <Setter Property='Padding' Value='8,0'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='7'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsFocused' Value='True'>
              <Setter TargetName='Bd' Property='BorderBrush' Value='#0A84FF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='IosCombo' TargetType='ComboBox'>
    <Setter Property='Foreground' Value='#FFFFFF'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Height' Value='30'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton x:Name='Toggle' Focusable='False' ClickMode='Press'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
              <ToggleButton.Template>
                <ControlTemplate TargetType='ToggleButton'>
                  <Border Background='#141416' BorderBrush='#3A3A3C' BorderThickness='1' CornerRadius='8' Padding='9,0'>
                    <Grid>
                      <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='*'/>
                        <ColumnDefinition Width='Auto'/>
                      </Grid.ColumnDefinitions>
                      <ContentPresenter Grid.Column='0' VerticalAlignment='Center'
                                        Content='{Binding SelectionBoxItem, RelativeSource={RelativeSource AncestorType=ComboBox}}'
                                        ContentTemplate='{Binding SelectionBoxItemTemplate, RelativeSource={RelativeSource AncestorType=ComboBox}}'/>
                      <Path Grid.Column='1' Data='M0,0 L4,4 L8,0' Stroke='#9A9AA0' StrokeThickness='1.4'
                            VerticalAlignment='Center' Margin='8,2,0,0'/>
                    </Grid>
                  </Border>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' StaysOpen='False'
                   Placement='Bottom' VerticalOffset='4' AllowsTransparency='True' PopupAnimation='Fade'
                   MinWidth='{Binding PlacementTarget.ActualWidth, RelativeSource={RelativeSource AncestorType=Popup}}'>
              <Border Background='#2C2C2E' CornerRadius='10' Padding='4' BorderBrush='#3A3A3C' BorderThickness='1'>
                <ScrollViewer MaxHeight='320'>
                  <ItemsPresenter/>
                </ScrollViewer>
              </Border>
            </Popup>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Setter Property='ItemContainerStyle'>
      <Setter.Value>
        <Style TargetType='ComboBoxItem'>
          <Setter Property='Foreground' Value='#FFFFFF'/>
          <Setter Property='FontSize' Value='12'/>
          <Setter Property='Padding' Value='8,6'/>
          <Setter Property='Template'>
            <Setter.Value>
              <ControlTemplate TargetType='ComboBoxItem'>
                <Border x:Name='Bd' Background='Transparent' CornerRadius='6' Padding='{TemplateBinding Padding}'>
                  <ContentPresenter/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsHighlighted' Value='True'>
                    <Setter TargetName='Bd' Property='Background' Value='#3A3A3C'/>
                  </Trigger>
                  <Trigger Property='IsSelected' Value='True'>
                    <Setter TargetName='Bd' Property='Background' Value='#0A84FF'/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='8'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Grid Background='Transparent'>
            <Track x:Name='PART_Track' IsDirectionReversed='True'>
              <Track.DecreaseRepeatButton>
                <RepeatButton Opacity='0' Focusable='False'/>
              </Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton>
                <RepeatButton Opacity='0' Focusable='False'/>
              </Track.IncreaseRepeatButton>
              <Track.Thumb>
                <Thumb>
                  <Thumb.Template>
                    <ControlTemplate TargetType='Thumb'>
                      <Border CornerRadius='4' Background='#5A5A5E' Margin='1'/>
                    </ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='PillPrimary' TargetType='Button'>
    <Setter Property='Foreground' Value='#FFFFFF'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Height' Value='30'/>
    <Setter Property='Padding' Value='16,0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Bd' Background='#0A84FF' CornerRadius='8' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='#2B93FF'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='#0A6FD8'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='PillSecondary' TargetType='Button'>
    <Setter Property='Foreground' Value='#FFFFFF'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Height' Value='30'/>
    <Setter Property='Padding' Value='14,0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Bd' Background='#3A3A3C' CornerRadius='8' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='#48484A'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='#2C2C2E'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='IconButton' TargetType='Button'>
    <Setter Property='Foreground' Value='#9A9AA0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='13'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='#3A3A3C'/>
              <Setter Property='Foreground' Value='#FFFFFF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

</ResourceDictionary>";

            try
            {
                return (ResourceDictionary)XamlReader.Parse(xaml);
            }
            catch (Exception ex)
            {
                SettingsStore.Log("设置窗口样式加载失败: " + ex.Message);
                return new ResourceDictionary();
            }
        }
    }
}
