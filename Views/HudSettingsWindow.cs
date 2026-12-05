using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopDock.Models;

namespace DesktopDock.Views
{
    /// <summary>
    /// 壁纸组件外观设置：字体、颜色、字号、位置、倾角、时钟样式。
    /// 改完即时生效并自动保存。
    /// </summary>
    public partial class HudSettingsWindow : Window
    {
        private static readonly Brush AccentText = new SolidColorBrush(Color.FromRgb(0xE9, 0xC9, 0x7F));
        private static readonly Brush BodyText = new SolidColorBrush(Color.FromRgb(0xF3, 0xE9, 0xD6));

        private readonly AppSettings _s;

        private readonly ComboBox _font = new ComboBox();
        private readonly CheckBox _custom = new CheckBox { Content = "自定义颜色（关掉 = 跟随壁纸明暗自动配色）" };
        private readonly CheckBox _showCover = new CheckBox { Content = "显示专辑封面" };
        private readonly CheckBox _onlineLyrics = new CheckBox { Content = "联网获取歌词" };
        private readonly CheckBox _showTrans = new CheckBox { Content = "显示歌词译文（双语歌词时）" };
        private readonly TextBox _text = new TextBox();
        private readonly TextBox _sub = new TextBox();
        private readonly TextBox _accent = new TextBox();
        private readonly TextBox _lyricsDir = new TextBox();
        private readonly CheckBox _lyricAuto = new CheckBox { Content = "歌词自动重扫（每 2 分钟）" };
        private readonly Button _lyricReload = new Button { Content = "立即重新扫描歌词", Height = 28, Margin = new Thickness(84, 4, 0, 4) };

        private readonly ComboBox _clockStyle = new ComboBox();
        private readonly CheckBox _clockCustom = new CheckBox { Content = "时间组件用自定义颜色" };
        private readonly ComboBox _fontPerf = new ComboBox();
        private readonly ComboBox _fontMusic = new ComboBox();
        private readonly ComboBox _fontLyric = new ComboBox();
        private readonly ComboBox _fontBeat = new ComboBox();
        private readonly ComboBox _playerStyle = new ComboBox();
        private readonly CheckBox _wPerf = new CheckBox { Content = "性能块" };
        private readonly CheckBox _wMusic = new CheckBox { Content = "播放器" };
        private readonly CheckBox _wLyrics = new CheckBox { Content = "歌词" };
        private readonly CheckBox _wBeat = new CheckBox { Content = "节奏条" };
        private readonly CheckBox _wCpu = new CheckBox { Content = "CPU" };
        private readonly CheckBox _wRam = new CheckBox { Content = "RAM" };
        private readonly CheckBox _wGpu = new CheckBox { Content = "GPU（合计）" };
        private readonly CheckBox _wDisk = new CheckBox { Content = "磁盘（DISK 行）" };
        private readonly CheckBox _wGpu0 = new CheckBox { Content = "GPU0（核显）" };
        private readonly CheckBox _wGpu1 = new CheckBox { Content = "GPU1（独显）" };
        private readonly CheckBox _swapGpu = new CheckBox { Content = "交换 GPU0 / GPU1（显示反了就勾）" };
        private readonly TextBox _clockMain = new TextBox();
        private readonly TextBox _clockSub = new TextBox();

        private readonly Slider _titleSize = new Slider { Minimum = 8, Maximum = 40, TickFrequency = 1, IsSnapToTickEnabled = true };
        private readonly Slider _artistSize = new Slider { Minimum = 8, Maximum = 40, TickFrequency = 1, IsSnapToTickEnabled = true };
        private readonly Slider _timeSize = new Slider { Minimum = 8, Maximum = 30, TickFrequency = 1, IsSnapToTickEnabled = true };
        private readonly Slider _lyricSize = new Slider { Minimum = 9, Maximum = 40, TickFrequency = 1, IsSnapToTickEnabled = true };
        private readonly Slider _perfSize = new Slider { Minimum = 8, Maximum = 24, TickFrequency = 1, IsSnapToTickEnabled = true };
        private readonly Slider _barWidth = new Slider { Minimum = 30, Maximum = 600, TickFrequency = 2, IsSnapToTickEnabled = true };
        private readonly Slider _lyricWidth = new Slider { Minimum = 0, Maximum = 1200, TickFrequency = 10, IsSnapToTickEnabled = true };
        private readonly Slider _playerWidth = new Slider { Minimum = 160, Maximum = 1200, TickFrequency = 10, IsSnapToTickEnabled = true };
        private readonly Slider _beatBarWidth = new Slider { Minimum = 1, Maximum = 12, TickFrequency = 1, IsSnapToTickEnabled = true };
        private readonly Slider _beatN = new Slider { Minimum = 8, Maximum = 128, TickFrequency = 2, IsSnapToTickEnabled = true };
        private readonly Slider _beatH = new Slider { Minimum = 8, Maximum = 90, TickFrequency = 2, IsSnapToTickEnabled = true };

        private readonly Slider _offX = new Slider { Minimum = -4000, Maximum = 4000, TickFrequency = 10, IsSnapToTickEnabled = true };
        private readonly Slider _offY = new Slider { Minimum = -4000, Maximum = 4000, TickFrequency = 10, IsSnapToTickEnabled = true };
        private readonly Slider _tilt = new Slider { Minimum = -30, Maximum = 30, TickFrequency = 1, IsSnapToTickEnabled = true };

        private readonly Slider _perfX = new Slider { Minimum = -800, Maximum = 800, TickFrequency = 5, IsSnapToTickEnabled = true };
        private readonly Slider _perfY = new Slider { Minimum = -800, Maximum = 800, TickFrequency = 5, IsSnapToTickEnabled = true };
        private readonly Slider _musX = new Slider { Minimum = -800, Maximum = 800, TickFrequency = 5, IsSnapToTickEnabled = true };
        private readonly Slider _musY = new Slider { Minimum = -800, Maximum = 800, TickFrequency = 5, IsSnapToTickEnabled = true };
        private readonly Slider _lyrX = new Slider { Minimum = -800, Maximum = 800, TickFrequency = 5, IsSnapToTickEnabled = true };
        private readonly Slider _lyrY = new Slider { Minimum = -800, Maximum = 800, TickFrequency = 5, IsSnapToTickEnabled = true };
        private readonly Slider _beatX = new Slider { Minimum = -800, Maximum = 800, TickFrequency = 5, IsSnapToTickEnabled = true };
        private readonly Slider _beatY = new Slider { Minimum = -800, Maximum = 800, TickFrequency = 5, IsSnapToTickEnabled = true };

        private readonly Slider _tiltPerf = new Slider { Minimum = -30, Maximum = 30, TickFrequency = 1, IsSnapToTickEnabled = true };
        private readonly Slider _tiltMusic = new Slider { Minimum = -30, Maximum = 30, TickFrequency = 1, IsSnapToTickEnabled = true };
        private readonly Slider _tiltLyric = new Slider { Minimum = -30, Maximum = 30, TickFrequency = 1, IsSnapToTickEnabled = true };
        private readonly Slider _tiltBeat = new Slider { Minimum = -30, Maximum = 30, TickFrequency = 1, IsSnapToTickEnabled = true };

        private readonly TextBlock _hint = new TextBlock { Opacity = 0.55, FontSize = 11, TextWrapping = TextWrapping.Wrap };
        private bool _loading = true;

        public HudSettingsWindow(AppSettings settings)
        {
            _s = settings;

            Title = "壁纸组件外观";
            Width = 480;
            Height = Math.Min(820, SystemParameters.WorkArea.Height - 80);
            SizeToContent = SizeToContent.Manual;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = true;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            Foreground = BodyText;
            FontFamily = new FontFamily("Microsoft YaHei UI");

            BuildUi();
            LoadFromSettings();

            // 第一次打开时把「当前这套布局」直接存成「我的布局」，之后怎么改都能一键还原
            if (_s.MyLayout == null) SaveCurrentLayout(true);

            // 加载设置时会选中字体下拉，可能把滚动条带偏；等布局稳定后再居中并拉回顶部
            Loaded += (s, e) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    PlaceCentered();
                    _scroller?.ScrollToTop();
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };

            _loading = false;
            WireEvents();
        }

        // ───────────────────────── UI ─────────────────────────


        /// <summary>按钮：悬停放大 / 按下回缩，120ms 缓动</summary>
        private static void AnimateButton(Button b)
        {
            var scale = new ScaleTransform(1, 1);
            b.RenderTransform = scale;
            b.RenderTransformOrigin = new Point(0.5, 0.5);

            Action<double, int> to = (target, ms) =>
            {
                var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(ms))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            };

            b.MouseEnter += (s, e) => to(1.035, 120);
            b.MouseLeave += (s, e) => to(1.0, 120);
            b.PreviewMouseLeftButtonDown += (s, e) => to(0.96, 80);
            b.PreviewMouseLeftButtonUp += (s, e) => to(1.035, 120);
        }

        // ───────────────────────── 数据 ─────────────────────────

        private void LoadFromSettings()
        {
            _font.SelectedItem = string.IsNullOrWhiteSpace(_s.HudFontFamilyName)
                ? "（默认：微软雅黑）" : _s.HudFontFamilyName;
            if (_font.SelectedIndex < 0) _font.SelectedIndex = 0;

            SelectFont(_fontPerf, _s.HudFontPerf);
            SelectFont(_fontMusic, _s.HudFontMusic);
            SelectFont(_fontLyric, _s.HudFontLyric);
            SelectFont(_fontBeat, _s.HudFontBeat);

            _custom.IsChecked = _s.HudCustomColors;
            _showCover.IsChecked = _s.HudShowCover;
            _onlineLyrics.IsChecked = _s.HudOnlineLyrics;
            _showTrans.IsChecked = _s.HudShowTranslation;
            _text.Text = _s.HudTextColor;
            _sub.Text = _s.HudSubColor;
            _accent.Text = _s.HudAccentColor;
            _lyricsDir.Text = _s.LyricsFolder;
            _lyricAuto.IsChecked = _s.HudLyricAutoRefresh;

            _clockStyle.SelectedIndex = _s.WidgetStyle;
            _playerStyle.SelectedIndex = _s.HudPlayerStyle;
            if (_clockStyle.SelectedIndex < 0) _clockStyle.SelectedIndex = 0;
            _clockCustom.IsChecked = _s.WidgetCustomColors;
            _wPerf.IsChecked = _s.InfoHudShowPerf;
            _wMusic.IsChecked = _s.InfoHudShowMusic;
            _wLyrics.IsChecked = _s.HudShowLyrics;
            _wBeat.IsChecked = _s.HudShowBeat;
            _wCpu.IsChecked = _s.HudShowCpu;
            _wRam.IsChecked = _s.HudShowRam;
            _wGpu.IsChecked = _s.HudShowGpu;
            _wDisk.IsChecked = _s.HudShowDisk;
            _swapGpu.IsChecked = _s.SwapGpu;
            _wGpu0.IsChecked = _s.HudShowGpu0;
            _wGpu1.IsChecked = _s.HudShowGpu1;
            _clockMain.Text = _s.WidgetTextColor;
            _clockSub.Text = _s.WidgetSubColor;

            _titleSize.Value = _s.HudTitleFontSize;
            _artistSize.Value = _s.HudArtistFontSize;
            _timeSize.Value = _s.HudTimeFontSize;
            _lyricSize.Value = _s.HudLyricFontSize;
            _perfSize.Value = _s.HudPerfFontSize;
            _barWidth.Value = _s.HudPerfBarWidth;
            _lyricWidth.Value = _s.HudLyricWidth;
            _playerWidth.Value = _s.HudPlayerWidth;
            _beatN.Value = _s.HudBeatBars;
            _beatH.Value = _s.HudBeatHeight;
            _beatBarWidth.Value = _s.HudBeatBarWidth;

            _offX.Value = _s.HudOffsetX;
            _offY.Value = _s.HudOffsetY;
            _tilt.Value = _s.HudTilt;
            _perfX.Value = _s.HudPerfOffsetX;
            _perfY.Value = _s.HudPerfOffsetY;
            _musX.Value = _s.HudMusicOffsetX;
            _musY.Value = _s.HudMusicOffsetY;
            _lyrX.Value = _s.HudLyricOffsetX;
            _lyrY.Value = _s.HudLyricOffsetY;
            _beatX.Value = _s.HudBeatOffsetX;
            _beatY.Value = _s.HudBeatOffsetY;
            _tiltPerf.Value = _s.HudTiltPerf;
            _tiltMusic.Value = _s.HudTiltMusic;
            _tiltLyric.Value = _s.HudTiltLyric;
            _tiltBeat.Value = _s.HudTiltBeat;
        }

        private static void SelectFont(ComboBox cb, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) { cb.SelectedIndex = 0; return; }
            int i = cb.Items.IndexOf(name);
            cb.SelectedIndex = i >= 0 ? i : 0;
        }

        private void WireEvents()
        {
            _font.SelectionChanged += (s, e) =>
            {
                if (_loading) return;
                _s.HudFontFamilyName = _font.SelectedIndex <= 0 ? "" : (_font.SelectedItem as string ?? "");
            };

            _fontPerf.SelectionChanged += (s, e) => { if (!_loading) _s.HudFontPerf = PickFont(_fontPerf); };
            _fontMusic.SelectionChanged += (s, e) => { if (!_loading) _s.HudFontMusic = PickFont(_fontMusic); };
            _fontLyric.SelectionChanged += (s, e) => { if (!_loading) _s.HudFontLyric = PickFont(_fontLyric); };
            _fontBeat.SelectionChanged += (s, e) => { if (!_loading) _s.HudFontBeat = PickFont(_fontBeat); };

            _custom.Click += (s, e) => { if (!_loading) _s.HudCustomColors = _custom.IsChecked == true; };
            _showCover.Click += (s, e) => { if (!_loading) _s.HudShowCover = _showCover.IsChecked == true; };
            _onlineLyrics.Click += (s, e) => { if (!_loading) _s.HudOnlineLyrics = _onlineLyrics.IsChecked == true; };
            _showTrans.Click += (s, e) => { if (!_loading) _s.HudShowTranslation = _showTrans.IsChecked == true; };

            _text.TextChanged += (s, e) => { if (!_loading) { AutoCustom(); _s.HudTextColor = _text.Text; } };
            _sub.TextChanged += (s, e) => { if (!_loading) { AutoCustom(); _s.HudSubColor = _sub.Text; } };
            _accent.TextChanged += (s, e) => { if (!_loading) { AutoCustom(); _s.HudAccentColor = _accent.Text; } };
            _lyricsDir.TextChanged += (s, e) => { if (!_loading) _s.LyricsFolder = _lyricsDir.Text; };
            _lyricAuto.Click += (s, e) => { if (!_loading) _s.HudLyricAutoRefresh = _lyricAuto.IsChecked == true; };
            _lyricReload.Click += (s, e) => { try { InfoWindow.ReloadLyricsExternal?.Invoke(); } catch { } };

            _clockStyle.SelectionChanged += (s, e) =>
            {
                if (!_loading && _clockStyle.SelectedIndex >= 0) _s.WidgetStyle = _clockStyle.SelectedIndex;
            };
            _clockCustom.Click += (s, e) => { if (!_loading) _s.WidgetCustomColors = _clockCustom.IsChecked == true; };
            _playerStyle.SelectionChanged += (s, e) => { if (!_loading && _playerStyle.SelectedIndex >= 0) _s.HudPlayerStyle = _playerStyle.SelectedIndex; };
            _wPerf.Click += (s, e) => { if (!_loading) _s.InfoHudShowPerf = _wPerf.IsChecked == true; };
            _wMusic.Click += (s, e) => { if (!_loading) _s.InfoHudShowMusic = _wMusic.IsChecked == true; };
            _wLyrics.Click += (s, e) => { if (!_loading) _s.HudShowLyrics = _wLyrics.IsChecked == true; };
            _wBeat.Click += (s, e) => { if (!_loading) _s.HudShowBeat = _wBeat.IsChecked == true; };
            _wDisk.Click += (s, e) => { if (!_loading) _s.HudShowDisk = _wDisk.IsChecked == true; };
            _swapGpu.Click += (s, e) => { if (!_loading) _s.SwapGpu = _swapGpu.IsChecked == true; };
            _wCpu.Click += (s, e) => { if (!_loading) _s.HudShowCpu = _wCpu.IsChecked == true; };
            _wRam.Click += (s, e) => { if (!_loading) _s.HudShowRam = _wRam.IsChecked == true; };
            _wGpu.Click += (s, e) => { if (!_loading) _s.HudShowGpu = _wGpu.IsChecked == true; };
            _wGpu0.Click += (s, e) => { if (!_loading) _s.HudShowGpu0 = _wGpu0.IsChecked == true; };
            _wGpu1.Click += (s, e) => { if (!_loading) _s.HudShowGpu1 = _wGpu1.IsChecked == true; };
            _clockMain.TextChanged += (s, e) => { if (!_loading) _s.WidgetTextColor = _clockMain.Text; };
            _clockSub.TextChanged += (s, e) => { if (!_loading) _s.WidgetSubColor = _clockSub.Text; };

            _titleSize.ValueChanged += (s, e) => { if (!_loading) _s.HudTitleFontSize = _titleSize.Value; };
            _artistSize.ValueChanged += (s, e) => { if (!_loading) _s.HudArtistFontSize = _artistSize.Value; };
            _timeSize.ValueChanged += (s, e) => { if (!_loading) _s.HudTimeFontSize = _timeSize.Value; };
            _lyricSize.ValueChanged += (s, e) => { if (!_loading) _s.HudLyricFontSize = _lyricSize.Value; };
            _perfSize.ValueChanged += (s, e) => { if (!_loading) _s.HudPerfFontSize = _perfSize.Value; };
            _barWidth.ValueChanged += (s, e) => { if (!_loading) _s.HudPerfBarWidth = _barWidth.Value; };
            _lyricWidth.ValueChanged += (s, e) => { if (!_loading) _s.HudLyricWidth = _lyricWidth.Value; };
            _playerWidth.ValueChanged += (s, e) => { if (!_loading) _s.HudPlayerWidth = _playerWidth.Value; };
            _beatN.ValueChanged += (s, e) => { if (!_loading) _s.HudBeatBars = _beatN.Value; };
            _beatH.ValueChanged += (s, e) => { if (!_loading) _s.HudBeatHeight = _beatH.Value; };
            _beatBarWidth.ValueChanged += (s, e) => { if (!_loading) _s.HudBeatBarWidth = _beatBarWidth.Value; };

            _offX.ValueChanged += (s, e) => { if (!_loading) _s.HudOffsetX = Math.Round(_offX.Value); };
            _offY.ValueChanged += (s, e) => { if (!_loading) _s.HudOffsetY = Math.Round(_offY.Value); };
            _tilt.ValueChanged += (s, e) => { if (!_loading) _s.HudTilt = _tilt.Value; };
            _perfX.ValueChanged += (s, e) => { if (!_loading) _s.HudPerfOffsetX = _perfX.Value; };
            _perfY.ValueChanged += (s, e) => { if (!_loading) _s.HudPerfOffsetY = _perfY.Value; };
            _musX.ValueChanged += (s, e) => { if (!_loading) _s.HudMusicOffsetX = _musX.Value; };
            _musY.ValueChanged += (s, e) => { if (!_loading) _s.HudMusicOffsetY = _musY.Value; };
            _lyrX.ValueChanged += (s, e) => { if (!_loading) _s.HudLyricOffsetX = _lyrX.Value; };
            _lyrY.ValueChanged += (s, e) => { if (!_loading) _s.HudLyricOffsetY = _lyrY.Value; };
            _beatX.ValueChanged += (s, e) => { if (!_loading) _s.HudBeatOffsetX = _beatX.Value; };
            _beatY.ValueChanged += (s, e) => { if (!_loading) _s.HudBeatOffsetY = _beatY.Value; };
            _tiltPerf.ValueChanged += (s, e) => { if (!_loading) _s.HudTiltPerf = _tiltPerf.Value; };
            _tiltMusic.ValueChanged += (s, e) => { if (!_loading) _s.HudTiltMusic = _tiltMusic.Value; };
            _tiltLyric.ValueChanged += (s, e) => { if (!_loading) _s.HudTiltLyric = _tiltLyric.Value; };
            _tiltBeat.ValueChanged += (s, e) => { if (!_loading) _s.HudTiltBeat = _tiltBeat.Value; };
        }

        /// <summary>索引 0 = 跟随全局，返回空字符串</summary>
        private static string PickFont(ComboBox cb)
            => cb.SelectedIndex <= 0 ? "" : (cb.SelectedItem as string ?? "");

        private void AutoCustom()
        {
            if (_s.HudCustomColors) return;
            _s.HudCustomColors = true;
            _custom.IsChecked = true;
        }

        private void ResetToDefaults()
        {
            _loading = true;

            _s.HudCustomColors = false;
            _s.HudTextColor = "#F2FEFF";
            _s.HudSubColor = "#BFFCFF";
            _s.HudAccentColor = "#9CF4FF";
            _s.HudFontFamilyName = "";
            _s.HudShowCover = true;
            _s.HudShowTranslation = true;
            _s.HudTitleFontSize = 14;
            _s.HudArtistFontSize = 11;
            _s.HudTimeFontSize = 10;
            _s.HudLyricFontSize = 15;
            _s.HudPerfFontSize = 11;
            _s.HudPerfBarWidth = 96;
            _s.HudLyricWidth = 0;
            _s.HudPlayerWidth = 340;
            _s.HudBeatBars = 32;
            _s.HudBeatHeight = 26;
            _s.HudBeatBarWidth = 4;
            _s.HudOffsetX = 0;
            _s.HudOffsetY = 0;
            _s.HudTilt = 0;
            _s.HudPerfOffsetX = 0; _s.HudPerfOffsetY = 0;
            _s.HudMusicOffsetX = 0; _s.HudMusicOffsetY = 0;
            _s.HudLyricOffsetX = 0; _s.HudLyricOffsetY = 0;
            _s.HudBeatOffsetX = 0; _s.HudBeatOffsetY = 0;
            _s.HudTiltPerf = 0; _s.HudTiltMusic = 0; _s.HudTiltLyric = 0; _s.HudTiltBeat = 0;
            _s.WidgetCustomColors = false;
            _s.WidgetTextColor = "#FFFFFF";
            _s.WidgetSubColor = "#FFFFFF";
            _s.WidgetStyle = 0;

            LoadFromSettings();
            _loading = false;
            _hint.Text = "已恢复默认。";
        }
    }
}
