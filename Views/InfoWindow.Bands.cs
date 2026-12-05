using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopDock.Models;
using DesktopDock.Services;

namespace DesktopDock.Views
{
    /// <summary>
    /// 上下隔离带（HudLayout = 1）—— Atelier 版。
    ///
    /// 设计语言：纸色底 / 发丝线 / 宋体大字 + 拉宽字距的拉丁小标 + 等宽数字。
    /// 顶带：品牌 | CPU RAM GPU DISK | GPU0 GPU1 + 日期时间
    /// 底带：NOW PLAYING | PLAYLIST | LYRICS | 时间·日期·天气
    /// 所有数值仍然是每秒刷新，布局随 InfoHudScale 一起缩放。
    /// </summary>
    public partial class InfoWindow
    {
        // ── 配色 ──
        private static readonly Brush PaperBrush = Solid2("#F2F0E9");
        private static readonly Brush InkBrush = Solid2("#1A1C18");
        private static readonly Brush DimBrush = Solid2("#6C6F64");
        private static readonly Brush FaintBrush = Solid2("#A6A89C");
        private static readonly Brush AccentBrush = Solid2("#3D5A46");
        private static readonly Brush TrackBrush = Solid2("#D9D6CA");
        private static readonly Brush RuleBrush = SolidA(0x33, 0x1A, 0x1C, 0x18);

        // ── 字体（固定排版系统，不跟随手写体设置；隔离带才有）──
        private static readonly FontFamily SerifFont = new FontFamily("HarmonyOS Sans SC");
        private static readonly FontFamily SerifLightFont = new FontFamily("Noto Serif SC Light");
        private static readonly FontFamily SansFont = new FontFamily("HarmonyOS Sans SC");
        private static readonly FontFamily NumFont = new FontFamily("HarmonyOS Sans SC");
        private static readonly FontFamily MonoFont = new FontFamily("HarmonyOS Sans SC");

        private sealed class BandStat
        {
            public string Id;
            public TextBlock Value;
            public TextBlock Unit;
            public TextBlock Sub;
            public Border Fill;
            public Border Track;
            public Func<double> Read;
            public double Max;
            public double LastTarget;
        }

        private readonly List<BandStat> _bandStats = new List<BandStat>();
        private TextBlock _gpu0Value;
        private TextBlock _gpu1Value;


        private TextBlock _bandTime;
        private TextBlock _bandSeconds;
        private TextBlock _bandDate;
        private StackPanel _clockBlock;
        private TextBlock _bandWeather;
        private TextBlock _bandLyricHint;
        private StackPanel _bandList;

        // 歌曲搜索 / 刷新
        private string _bandFilter = "";
        private Button _songSearchBtn;
        private Button _coverBtn;
        private Button _wallpaperBtn;
        private bool _coverMode;
        private Button _songRefreshBtn;

        // 播放列表滚动条
        private Border _listTrack;
        private Border _listThumb;
        private bool _thumbDrag;
        private double _thumbDragY;
        private int _thumbDragAnchor;

        // 文件中转站（隔离带里的常驻版）
        private readonly List<string> _transitFiles = new List<string>();
        private Border _transitDrop;
        private TextBlock _transitMode;
        private bool _transitMoveMode;
        private StackPanel _transitList;
        private TextBlock _transitHint;
        private StackPanel _transitHintBox;
        private TextBlock _transitCount;
        private TextBlock _transitClear;
        private bool _bandBuilt;
        private bool _bandScanDone;
        private int _bandListIndex = -2;
        private int _bandListAnchor = -1;   // 滚轮翻页后的起始行；-1 = 跟随当前曲目
        private const int BandListRows = 6;
        private DateTime _bandWeatherAt = DateTime.MinValue;
        private double _bandChromeScale = -1;
        private string _bandStatSig = "";
        private TimeSpan _bandPosition;
        private TimeSpan _bandDuration;

        private static Brush Solid2(string hex)
        {
            string s = hex.TrimStart('#');
            var brush = new SolidColorBrush(Color.FromRgb(
                Convert.ToByte(s.Substring(0, 2), 16),
                Convert.ToByte(s.Substring(2, 2), 16),
                Convert.ToByte(s.Substring(4, 2), 16)));
            brush.Freeze();
            return brush;
        }

        private static Brush SolidA(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        /// <summary>拉丁小标拉字距：字符之间插入 hair space（中文不动）</summary>
        private static string TrackText(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new System.Text.StringBuilder(text.Length * 2);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                sb.Append(c);
                if (c != ' ' && c != '\u200A' && i < text.Length - 1)
                    sb.Append('\u200A');
            }
            return sb.ToString();
        }

        /// <summary>只在第一次进入隔离带模式时创建新控件</summary>
        private void EnsureBandWidgets()
        {
            if (_bandBuilt) return;
            _bandBuilt = true;

            // 底部：播放器 / 歌词两个栏目标题（播放列表标题在刷新时重建）
            // 播放器上方：歌曲搜索 + 刷新
            double s0 = _uiScale > 0 ? _uiScale : 1;
            var searchRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 0, 10 * s0)
            };

            _songSearchBtn = new Button
            {
                Style = TryFindResource("BandTextButton") as Style,
                Content = "搜索歌曲",
                Width = 190 * s0,
                Height = 24 * s0,
                FontSize = 8.5 * s0,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10 * s0, 0, 0, 0)
            };
            _songSearchBtn.Click += (a, b) => OpenSongSearch();

            _songRefreshBtn = new Button
            {
                Style = TryFindResource("BandTextButton") as Style,
                Content = "刷新",
                Width = 50 * s0,
                Height = 24 * s0,
                FontSize = 8.5 * s0,
                Margin = new Thickness(6 * s0, 0, 0, 0)
            };
            _songRefreshBtn.Click += (a, b) => RefreshSongList();

            searchRow.Children.Add(_songSearchBtn);
            searchRow.Children.Add(_songRefreshBtn);

            _wallpaperBtn = new Button
            {
                Style = TryFindResource("BandTextButton") as Style,
                Content = "壁纸",
                Width = 44 * s0,
                Height = 24 * s0,
                FontSize = 8.5 * s0,
                Margin = new Thickness(6 * s0, 0, 0, 0),
                ToolTip = "壁纸动画控制"
            };
            _wallpaperBtn.Click += (a, b) => OpenWallpaperPanel();
            searchRow.Children.Add(_wallpaperBtn);

            CellPlayer.Children.Clear();
            CellPlayer.Children.Add(searchRow);
            CellPlayer.Children.Add(SectionHeader("NOW PLAYING", "正在播放", 1));

            CellLyric.Children.Clear();
            CellLyric.Children.Add(SectionHeader("LYRICS", "歌词", 1));

            _bandLyricHint = new TextBlock
            {
                Text = "暂无歌词 · NO LYRICS",
                FontFamily = SansFont,
                FontSize = 8,
                Foreground = FaintBrush,
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = Visibility.Collapsed
            };
            CellLyric.Children.Add(_bandLyricHint);

            CellList.Children.Clear();

            var host = new Grid();
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });

            _bandList = new StackPanel();
            host.Children.Add(_bandList);

            var bar = new Grid { Margin = new Thickness(0, 2, 2, 2) };
            _listTrack = new Border
            {
                Width = 3,
                Background = SolidA(0x1F, 0x1A, 0x1C, 0x18),
                HorizontalAlignment = HorizontalAlignment.Right,
                CornerRadius = new CornerRadius(1.5)
            };
            _listThumb = new Border
            {
                Width = 4,
                Height = 36,
                Background = SolidA(0x80, 0x6C, 0x6F, 0x64),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(2),
                Cursor = Cursors.SizeNS
            };
            bar.Children.Add(_listTrack);
            bar.Children.Add(_listThumb);
            Grid.SetColumn(bar, 1);
            host.Children.Add(bar);
            CellList.Children.Add(host);

            _listThumb.MouseLeftButtonDown += (a, b) =>
            {
                _thumbDrag = true;
                _thumbDragY = b.GetPosition(bar).Y;
                _thumbDragAnchor = _bandListAnchor >= 0 ? _bandListAnchor : Math.Max(0, _local.Index - 1);
                _listThumb.CaptureMouse();
                b.Handled = true;
            };
            _listThumb.MouseMove += (a, b) =>
            {
                if (!_thumbDrag) return;
                List<string> tracks = _local.Tracks;
                if (tracks == null || tracks.Count == 0) return;

                double trackH = Math.Max(1, bar.ActualHeight);
                double thumbH = Math.Max(24, _listThumb.ActualHeight);
                double maxTop = Math.Max(1, trackH - thumbH);
                int maxStart = Math.Max(1, tracks.Count - BandListRows);

                double deltaY = b.GetPosition(bar).Y - _thumbDragY;
                int next = (int)Math.Round(_thumbDragAnchor + deltaY / maxTop * maxStart);
                next = Math.Max(0, Math.Min(maxStart, next));
                if (next != _bandListAnchor) { _bandListAnchor = next; RefreshBandPlaylist(); }
                b.Handled = true;
            };
            _listThumb.MouseLeftButtonUp += (a, b) =>
            {
                _thumbDrag = false;
                _listThumb.ReleaseMouseCapture();
                b.Handled = true;
            };
            bar.MouseLeftButtonDown += (a, b) =>
            {
                if (b.OriginalSource == _listThumb) return;
                Point hit = b.GetPosition(bar);
                double thumbTop = _listThumb.Margin.Top;
                if (hit.Y < thumbTop) ScrollBandList(-BandListRows);
                else ScrollBandList(BandListRows);
                b.Handled = true;
            };

            CellList.PreviewMouseWheel += BandList_Wheel;
            InstallWheelHook();
            Closed += (a, b) =>
            {
                if (_wheelHook != IntPtr.Zero) { UnhookWindowsHookEx(_wheelHook); _wheelHook = IntPtr.Zero; }
            };

            BuildTransitPanel(_uiScale > 0 ? _uiScale : 1);

            _bandTime = new TextBlock
            {
                Text = "--:--",
                FontFamily = NumFont,
                FontSize = 58,
                Foreground = InkBrush,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            _bandSeconds = new TextBlock
            {
                Text = ":--",
                FontFamily = NumFont,
                FontSize = 24,
                Foreground = DimBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(2, 0, 0, 9),
                HorizontalAlignment = HorizontalAlignment.Right
            };

            _bandDate = new TextBlock
            {
                Text = "",
                FontFamily = SansFont,
                FontSize = 8,
                Foreground = DimBrush,
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };

            var rule = new Border
            {
                Height = 1,
                Width = 132,
                Background = RuleBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 16, 0, 12)
            };

            _bandWeather = new TextBlock
            {
                Text = "",
                FontFamily = SansFont,
                FontSize = 9.5,
                Foreground = DimBrush,
                Margin = new Thickness(0),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 210,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var clockRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            clockRow.Children.Add(_bandTime);
            clockRow.Children.Add(_bandSeconds);

            _clockBlock = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            _clockBlock.Children.Add(clockRow);
            _clockBlock.Children.Add(_bandDate);
            _clockBlock.Children.Add(rule);
            _clockBlock.Children.Add(_bandWeather);

            CellClock.Children.Add(_clockBlock);
        }

        /// <summary>栏目标题：小方块 + 拉宽的拉丁小标 + 中文副题</summary>
        private FrameworkElement SectionHeader(string en, string zh, double s)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 14 * s)
            };

            row.Children.Add(new Border
            {
                Width = 5 * s,
                Height = 5 * s,
                Background = AccentBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8 * s, 0)
            });

            row.Children.Add(new TextBlock
            {
                Text = TrackText(en),
                FontFamily = SansFont,
                FontSize = 7.5 * s,
                Foreground = DimBrush,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (!string.IsNullOrEmpty(zh))
            {
                row.Children.Add(new TextBlock
                {
                    Text = zh,
                    FontFamily = SerifFont,
                    FontSize = 9 * s,
                    Foreground = FaintBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12 * s, 0, 0, 0)
                });
            }

            return row;
        }

        // ───────────────────── 文件中转站（隔离带常驻版）─────────────────────

        private void BuildTransitPanel(double s)
        {
            CellTransit.Children.Clear();

            var head = new Grid { Margin = new Thickness(0, 0, 0, 10 * s) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            head.Children.Add(SectionHeader("FILE TRANSIT", "文件中转站", s));

            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _transitCount = new TextBlock
            {
                Text = "0",
                FontFamily = MonoFont,
                FontSize = 8 * s,
                Foreground = FaintBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            _transitClear = new TextBlock
            {
                Text = "清空",
                FontFamily = SerifFont,
                FontSize = 8.5 * s,
                Foreground = FaintBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Margin = new Thickness(14 * s, 0, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _transitClear.MouseLeftButtonUp += (a, b) => { _transitFiles.Clear(); RefreshTransit(); };

            // 拖出模式：移动 / 复制
            _transitMode = new TextBlock
            {
                Text = _transitMoveMode ? "移动" : "复制",
                FontFamily = SerifFont,
                FontSize = 8.5 * s,
                Foreground = InkBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 12 * s, 0),
                Padding = new Thickness(6 * s, 2 * s, 6 * s, 2 * s),
                ToolTip = "拖出时的处理方式：复制 / 移动"
            };
            _transitMode.MouseLeftButtonUp += (a, b) =>
            {
                _transitMoveMode = !_transitMoveMode;
                if (_transitMode != null) _transitMode.Text = _transitMoveMode ? "移动" : "复制";
            };

            right.Children.Add(_transitMode);
            right.Children.Add(_transitCount);
            right.Children.Add(_transitClear);
            Grid.SetColumn(right, 1);
            head.Children.Add(right);
            CellTransit.Children.Add(head);

            _transitDrop = new Border
            {
                Background = SolidA(0x0A, 0x1A, 0x1C, 0x18),
                MinHeight = 92 * s,
                Padding = new Thickness(12 * s, 9 * s, 12 * s, 9 * s),
                AllowDrop = true
            };
            _transitDrop.DragEnter += TransitDrop_DragOver;
            _transitDrop.DragOver += TransitDrop_DragOver;
            _transitDrop.DragLeave += (a, b) => { if (_transitDrop != null) _transitDrop.Background = SolidA(0x0A, 0x1A, 0x1C, 0x18); };
            _transitDrop.Drop += TransitDrop_Drop;

            var grid = new Grid();
            grid.Children.Add(new System.Windows.Shapes.Rectangle
            {
                Stroke = RuleBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection(new double[] { 3, 3 }),
                RadiusX = 2,
                RadiusY = 2,
                Fill = Brushes.Transparent,
                IsHitTestVisible = false
            });

            var hintStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _transitHintBox = hintStack;
            _transitHint = new TextBlock
            {
                Text = "拖文件到这里暂存",
                FontFamily = SerifFont,
                FontSize = 9.5 * s,
                Foreground = DimBrush,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            hintStack.Children.Add(_transitHint);
            hintStack.Children.Add(new TextBlock
            {
                Text = TrackText("DROP TO STAGE"),
                FontFamily = SansFont,
                FontSize = 6.8 * s,
                Foreground = FaintBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 7 * s, 0, 0)
            });
            grid.Children.Add(hintStack);

            _transitList = new StackPanel();
            grid.Children.Add(_transitList);
            _transitDrop.Child = grid;
            CellTransit.Children.Add(_transitDrop);

            RefreshTransit();
        }

        private void TransitDrop_DragOver(object sender, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            if (_transitDrop != null)
                _transitDrop.Background = ok ? SolidA(0x14, 0x3D, 0x5A, 0x46) : SolidA(0x0A, 0x1A, 0x1C, 0x18);
            e.Handled = true;
        }

        private void TransitDrop_Drop(object sender, DragEventArgs e)
        {
            if (_transitDrop != null) _transitDrop.Background = SolidA(0x0A, 0x1A, 0x1C, 0x18);
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;

            foreach (string f in files)
                if (!string.IsNullOrWhiteSpace(f) && !_transitFiles.Contains(f))
                    _transitFiles.Add(f);

            while (_transitFiles.Count > 6) _transitFiles.RemoveAt(0);
            RefreshTransit();
            SettingsStore.Log("隔离带中转站 +" + files.Length + " 项，共 " + _transitFiles.Count);
            e.Handled = true;
        }

        private void RefreshTransit()
        {
            if (_transitList == null) return;
            double s = _uiScale > 0 ? _uiScale : 1;

            _transitList.Children.Clear();
            bool any = _transitFiles.Count > 0;
            if (_transitHintBox != null) _transitHintBox.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            if (_transitClear != null) _transitClear.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (_transitCount != null)
                _transitCount.Text = _transitFiles.Count.ToString("00", CultureInfo.InvariantCulture);
            if (!any) return;

            foreach (string path in _transitFiles)
            {
                string full = path;
                var row = new Grid { Height = 22 * s, Background = Brushes.Transparent };
                row.Children.Add(new TextBlock
                {
                    Text = Path.GetFileName(full),
                    FontFamily = SerifFont,
                    FontSize = 9 * s,
                    Foreground = DimBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = full
                });
                row.Cursor = Cursors.Hand;

                System.Windows.Point down = new System.Windows.Point(0, 0);
                bool armed = false;
                row.PreviewMouseLeftButtonDown += (a, b) => { down = b.GetPosition(row); armed = true; };
                row.MouseMove += (a, b) =>
                {
                    if (!armed || b.LeftButton != MouseButtonState.Pressed) return;
                    var p = b.GetPosition(row);
                    if (Math.Abs(p.X - down.X) + Math.Abs(p.Y - down.Y) < 6) return;
                    armed = false;
                    try
                    {
                        var data = new DataObject(DataFormats.FileDrop, new[] { full });

                        // Preferred DropEffect：让资源管理器默认按当前模式处理（1=复制，2=移动）
                        data.SetData("Preferred DropEffect",
                            new MemoryStream(BitConverter.GetBytes(_transitMoveMode ? 2 : 1)));

                        DragDropEffects result = DragDrop.DoDragDrop(row, data,
                            _transitMoveMode ? DragDropEffects.Move : DragDropEffects.Copy);

                        if (_transitMoveMode && result == DragDropEffects.Move)
                        {
                            _transitFiles.Remove(full);
                            RefreshTransit();
                        }
                    }
                    catch { }
                };
                row.MouseLeftButtonUp += (a, b) =>
                {
                    if (!armed) return;
                    armed = false;
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true }); } catch { }
                };

                _transitList.Children.Add(row);
            }
        }

        private void CalcButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            CalculatorWindow.ShowWindow();
        }

        /// <summary>点品牌方块：滑出硬件详情面板</summary>
        private void BrandMark_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            HardwarePanelWindow.Toggle();
        }

        private void NotesButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            NotesWindow.ShowWindow();
        }

        /// <summary>顶带搜索框：拉出整机搜索面板（不再呼出收纳盒）</summary>
        private void SearchField_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var origin = SearchField.PointToScreen(new Point(0, 0));
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                double right = origin.X / dpi.DpiScaleX + SearchField.ActualWidth;
                double bottom = origin.Y / dpi.DpiScaleY + SearchField.ActualHeight + 8;
                SearchWindow.ShowAt(right, bottom);
            }
            catch (Exception ex) { SettingsStore.Log("HUD 搜索入口失败: " + ex.Message); }
        }

        /// <summary>把播放器/歌词/节奏条搬进四栏，或搬回左下角</summary>
        private void SwitchBandWidgets(bool band, double s)        {
            if (band)
            {
                EnsureBandWidgets();

                MoveInto(MusicBlock, CellPlayer);
                MoveInto(LyricBlock, CellLyric);
                MoveInto(BeatBlock, CellLyric);

                MusicBlock.Margin = new Thickness(0);
                LyricBlock.Margin = new Thickness(0, 0, 0, 8 * s);
                LyricBlock.Width = double.NaN;
                LyricBlock.MaxWidth = 780 * s;
                BeatBlock.Margin = new Thickness(0, 2 * s, 0, 0);

                BandGrid.Height = BottomBandBg.Height;

                RefreshBandPlaylist();                UpdateBandClock();
                if (_s.ShowWeather) RefreshBandWeatherAsync();

                ApplyAtelierTypography(s);
            }
            else
            {
                MoveInto(MusicBlock, Stack);
                MoveInto(LyricBlock, Stack);
                MoveInto(BeatBlock, Stack);

                // Stack 里的顺序：性能块（可选）→ 播放器 → 歌词 → 节奏条
                var ordered = new List<UIElement>();
                if (PerfBlock.Parent == Stack) ordered.Add(PerfBlock);
                ordered.Add(MusicBlock);
                ordered.Add(LyricBlock);
                ordered.Add(BeatBlock);
                Stack.Children.Clear();
                foreach (UIElement child in ordered) Stack.Children.Add(child);

                BandGrid.Visibility = Visibility.Collapsed;
            }
        }

        private static void MoveInto(FrameworkElement element, Panel target)
        {
            if (ReferenceEquals(element.Parent, target)) return;
            (element.Parent as Panel)?.Children.Remove(element);
            target.Children.Add(element);
        }

        // ───────────────────── 顶带：指标格 ─────────────────────

        /// <summary>顶带左右两侧（GPU 读数 + 指标格），缩放变化时重建</summary>
        private void BuildBandChrome(double s)
        {
            string sig = (_s.HudShowCpu ? "1" : "0") + (_s.HudShowRam ? "1" : "0")
                         + (_s.HudShowGpu ? "1" : "0") + (_s.HudShowDisk ? "1" : "0");
            if (Math.Abs(_bandChromeScale - s) < 0.001 && sig == _bandStatSig && TopStats.Children.Count > 0) return;
            _bandChromeScale = s;
            _bandStatSig = sig;

            // 右侧 GPU0 / GPU1 / NET：同一个两列 Grid，数值列右对齐，保证右边缘齐平
            GpuMeta.Children.Clear();

            var metaGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Right };
            metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66 * s) });
            for (int i = 0; i < 2; i++) metaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock MetaLabel(string text, int row, double topMargin)
            {
                var tb = new TextBlock
                {
                    Text = TrackText(text),
                    FontFamily = SansFont,
                    FontSize = 7.2 * s,
                    Foreground = FaintBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, topMargin, 6 * s, 4 * s)
                };
                Grid.SetRow(tb, row);
                metaGrid.Children.Add(tb);
                return tb;
            }

            TextBlock MetaValue(int row, double topMargin)
            {
                var tb = new TextBlock
                {
                    Text = "--",
                    FontFamily = MonoFont,
                    FontSize = 9.5 * s,
                    Foreground = InkBrush,
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, topMargin, 0, 4 * s)
                };
                Grid.SetColumn(tb, 1);
                Grid.SetRow(tb, row);
                metaGrid.Children.Add(tb);
                return tb;
            }

            MetaLabel("GPU0", 0, 0);
            _gpu0Value = MetaValue(0, 0);
            MetaLabel("GPU1", 1, 0);
            _gpu1Value = MetaValue(1, 0);

            GpuMeta.Children.Add(metaGrid);

            // 中间四格
            TopStats.Children.Clear();
            _bandStats.Clear();

            bool first = true;
            AddBandStat(ref first, "CPU", () => SystemMonitor.CpuPercent, 100, s, _s.HudShowCpu);
            AddBandStat(ref first, "RAM", () => SystemMonitor.RamPercent, 100, s, _s.HudShowRam);
            AddBandStat(ref first, "GPU", () => SystemMonitor.GpuPercent, 200, s, _s.HudShowGpu);
            AddBandStat(ref first, "VRAM", () => SystemMonitor.VramPercent, 100, s, true);
            AddBandStat(ref first, "DISK", () => SystemMonitor.DiskPercent, 100, s, _s.HudShowDisk);

            UpdateBandStats();
            UpdateBandMeta();
        }

        private TextBlock AddMetaRow(string label, double s)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 0, 4 * s)
            };

            row.Children.Add(new TextBlock
            {
                Text = TrackText(label),
                FontFamily = SansFont,
                FontSize = 7.2 * s,
                Foreground = FaintBrush,
                Width = 40 * s,
                VerticalAlignment = VerticalAlignment.Center
            });

            var value = new TextBlock
            {
                Text = "--",
                FontFamily = MonoFont,
                FontSize = 9.5 * s,
                Foreground = InkBrush,
                Width = 42 * s,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            row.Children.Add(value);
            GpuMeta.Children.Add(row);
            return value;
        }

        private void AddBandStat(ref bool first, string label, Func<double> read, double max, double s, bool visible)
        {
            if (!visible) return;

            if (!first)
            {
                TopStats.Children.Add(new Border
                {
                    Width = 1,
                    Height = 30 * s,
                    Background = RuleBrush,
                    Margin = new Thickness(0, 0, 30 * s, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            first = false;

            var cell = new StackPanel
            {
                Width = 124 * s,
                Margin = new Thickness(0, 0, 16 * s, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            cell.Children.Add(new TextBlock
            {
                Text = TrackText(label),
                FontFamily = SansFont,
                FontSize = 7.2 * s,
                Foreground = DimBrush,
                Margin = new Thickness(1, 1 * s, 0, 0)
            });

            var valueRow = new StackPanel { Orientation = Orientation.Horizontal };

            var valueLine = new StackPanel { Orientation = Orientation.Horizontal };
            var value = new TextBlock
            {
                Text = "00",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontWeight = FontWeights.Medium,
                FontSize = 21 * s,
                Foreground = InkBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, -2 * s, 0, 0)
            };
            Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);

            var unit = new TextBlock
            {
                Text = "%",
                FontFamily = SansFont,
                FontSize = 8 * s,
                Foreground = FaintBrush,
                Margin = new Thickness(3 * s, 0, 0, 5 * s),
                VerticalAlignment = VerticalAlignment.Bottom
            };

            valueLine.Children.Add(value);
            valueLine.Children.Add(unit);
            valueRow.Children.Add(valueLine);

            var sub = new TextBlock
            {
                Text = "",
                FontFamily = SansFont,
                FontSize = 7.0 * s,
                Foreground = FaintBrush,
                Width = 70 * s,
                TextAlignment = TextAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(12 * s, 0, 0, 3 * s)
            };
            valueRow.Children.Add(sub);

            cell.Children.Add(valueRow);

            double width = 124 * s;
            var track = new Border
            {
                Width = width,
                Height = 3 * s,
                Background = TrackBrush,
                Margin = new Thickness(1, 5 * s, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left
            };

            var fill = new Border
            {
                Width = 0,
                Background = AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            track.Child = fill;
            cell.Children.Add(track);

            if (label == "DISK")
            {
                cell.Cursor = Cursors.Hand;
                cell.ToolTip = "磁盘卡片";
                cell.MouseLeftButtonUp += (a, b) =>
                {
                    b.Handled = true;
                    HardwarePanelWindow.ShowPage(2);
                };
            }
            else
            {
                cell.Cursor = Cursors.Hand;
                cell.ToolTip = "硬件详情";
                cell.MouseLeftButtonUp += (a, b) =>
                {
                    b.Handled = true;
                    HardwarePanelWindow.ShowPage(label == "RAM" ? 1 : (label == "CPU" ? 0 : 4));
                };
            }

            TopStats.Children.Add(cell);

            _bandStats.Add(new BandStat
            {
                Id = label,
                Value = value,
                Unit = unit,
                Sub = sub,
                Fill = fill,
                Track = track,
                Read = read,
                Max = max
            });
        }

        private static string FmtNet(double bytesPerSec)
        {
            double v = Math.Max(0, bytesPerSec);
            if (v >= 1048576) return (v / 1048576).ToString("0.0", CultureInfo.InvariantCulture) + " M/s";
            if (v >= 1024) return (v / 1024).ToString("0", CultureInfo.InvariantCulture) + " K/s";
            return v.ToString("0", CultureInfo.InvariantCulture) + " B/s";
        }

        private static string FmtRate(double bytesPerSec)
        {
            double v = Math.Max(0, bytesPerSec);
            if (v >= 1073741824) return (v / 1073741824).ToString("0.0", CultureInfo.InvariantCulture) + "G";
            if (v >= 1048576) return (v / 1048576).ToString("0.0", CultureInfo.InvariantCulture) + "M";
            if (v >= 1024) return (v / 1024).ToString("0", CultureInfo.InvariantCulture) + "K";
            return "0";
        }

        private void UpdateBandStats()
        {
            foreach (BandStat stat in _bandStats)
            {
                double v = Math.Max(0, Math.Min(stat.Max, stat.Read()));

                string text;
                string unit;
                string sub;
                switch (stat.Id)
                {
                    case "CPU":
                        text = ((int)Math.Round(v)).ToString("00", CultureInfo.InvariantCulture);
                        unit = "%";
                        sub = SystemMonitor.CpuMhz > 0
                            ? Math.Round(SystemMonitor.CpuMhz).ToString("0", CultureInfo.InvariantCulture) + "MHz"
                            : "— MHz";
                        break;

                    case "RAM":
                        text = ((int)Math.Round(v)).ToString("00", CultureInfo.InvariantCulture);
                        unit = "%";
                        sub = SystemMonitor.RamUsedGb.ToString("0.0", CultureInfo.InvariantCulture) + "G / "
                              + SystemMonitor.RamTotalGb.ToString("0.0", CultureInfo.InvariantCulture) + "G";
                        break;

                    case "GPU":
                        text = ((int)Math.Round(v)).ToString("00", CultureInfo.InvariantCulture);
                        unit = "%";
                        sub = (GpuSensors.TempC > 0
                                  ? Math.Round(GpuSensors.TempC).ToString("0", CultureInfo.InvariantCulture) + "°"
                                  : "—°")
                              + (GpuSensors.CoreMhz > 0
                                  ? " · " + Math.Round(GpuSensors.CoreMhz).ToString("0", CultureInfo.InvariantCulture) + "MHz"
                                  : "");
                        break;

                    case "VRAM":
                        text = ((int)Math.Round(v)).ToString("00", CultureInfo.InvariantCulture);
                        unit = "%";
                        sub = (SystemMonitor.VramUsedMb / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + "G / "
                              + (SystemMonitor.VramTotalMb / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + "G";
                        break;

                    case "DISK":
                    default:
                        text = ((int)Math.Round(v)).ToString("00", CultureInfo.InvariantCulture);
                        unit = "%";
                        sub = "↓ " + FmtRate(SystemMonitor.DiskReadBps) + "  ↑ " + FmtRate(SystemMonitor.DiskWriteBps);
                        break;
                }

                if (stat.Value.Text != text) stat.Value.Text = text;
                if (stat.Unit.Text != unit) stat.Unit.Text = unit;
                if (stat.Sub.Text != sub) stat.Sub.Text = sub;

                double width = stat.Track.Width > 0 ? stat.Track.Width : 92;
                double target = Math.Max(0, width * v / Math.Max(1, stat.Max));

                // 数值变了才起动画：动画本身还是 60fps，每秒都重启动画会让分层窗口持续重绘
                if (Math.Abs(target - stat.LastTarget) > 1)
                {
                    stat.LastTarget = target;
                    stat.Fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(
                        target, TimeSpan.FromMilliseconds(420))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.HoldEnd
                    });
                }
            }
        }

        private void UpdateBandMeta()
        {
            if (_gpu0Value != null)
                _gpu0Value.Text = ((int)Math.Round(SystemMonitor.Gpu0Percent)).ToString("00", CultureInfo.InvariantCulture) + "%";
            if (_gpu1Value != null)
                _gpu1Value.Text = ((int)Math.Round(SystemMonitor.Gpu1Percent)).ToString("00", CultureInfo.InvariantCulture) + "%";

            if (TopNetDown != null)
                TopNetDown.Text = FmtNet(SystemMonitor.NetDownBps);
            if (TopNetUp != null)
                TopNetUp.Text = FmtNet(SystemMonitor.NetUpBps);
        }

        // ───────────────────── 底带：刷新 ─────────────────────

        /// <summary>每秒刷新：时间、日期、播放进度发丝线、播放列表高亮</summary>
        private void UpdateBandClock()
        {
            if (_s.HudLayout != 1 || !_bandBuilt) return;

            DateTime now = DateTime.Now;
            string time = now.ToString("HH:mm", CultureInfo.InvariantCulture);
            _bandTime.Text = time;
            _bandSeconds.Text = ":" + now.ToString("ss", CultureInfo.InvariantCulture);


            string date = now.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture);
            _bandDate.Text = date + "  " + now.ToString("dddd", CultureInfo.GetCultureInfo("zh-CN"));

            if (_bandLyricHint != null)
            {
                // 本地没有 lrc：统一显示暂无歌词（不再武断说成纯音乐）
                string hint = TrackText("NO LYRICS") + "  暂无歌词";
                if (_bandLyricHint.Text != hint) _bandLyricHint.Text = hint;

                _bandLyricHint.Visibility = string.IsNullOrWhiteSpace(LyricCur.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (_local.Index != _bandListIndex)
            {
                _bandListAnchor = -1;
                RefreshBandPlaylist();
            }
        }

        /// <summary>当前可视 6 行：支持搜索过滤，行首仍显示原曲目序号，点一行就播</summary>
        private void RefreshBandPlaylist()
        {
            if (_s.HudLayout != 1 || !_bandBuilt || _bandList == null) return;

            double s = _uiScale > 0 ? _uiScale : 1;

            _bandList.Children.Clear();
            _bandListIndex = _local.Index;

            List<string> tracks = _local.Tracks;
            if ((tracks == null || tracks.Count == 0) && !_bandScanDone)
            {
                // 播放列表平时要打开列表窗口才会扫盘；隔离带模式直接挂一栏，
                // 这里补扫一次（一次文件枚举，几十毫秒）
                _bandScanDone = true;
                try
                {
                    string folder = string.IsNullOrWhiteSpace(_s.MusicFolder)
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "music")
                        : _s.MusicFolder;

                    _local.LoadFolder(folder);
                    tracks = _local.Tracks;
                }
                catch (Exception ex)
                {
                    SettingsStore.Log("隔离带扫描音乐失败: " + ex.Message);
                }
            }

            if (tracks == null || tracks.Count == 0)
            {
                _bandList.Children.Add(BuildBandListHeader(s, "PLAYLIST", ""));
                _bandList.Children.Add(new TextBlock
                {
                    Text = "没有扫描到音乐",
                    FontFamily = SerifFont,
                    FontSize = 10 * s,
                    Foreground = FaintBrush
                });
                return;
            }

            List<int> visible = BandFilteredIndices(tracks);
            if (visible.Count == 0)
            {
                _bandList.Children.Add(BuildBandListHeader(s, "PLAYLIST", "0 / " + tracks.Count));
                _bandList.Children.Add(new TextBlock
                {
                    Text = "没有匹配的歌曲",
                    FontFamily = SerifFont,
                    FontSize = 10 * s,
                    Foreground = FaintBrush
                });
                return;
            }

            int currentPos = visible.IndexOf(_local.Index);
            int from = _bandListAnchor >= 0
                ? Math.Min(_bandListAnchor, Math.Max(0, visible.Count - BandListRows))
                : Math.Max(0, currentPos - 1);
            from = Math.Max(0, Math.Min(from, Math.Max(0, visible.Count - BandListRows)));
            int count2 = Math.Min(BandListRows, visible.Count - from);

            string right = string.IsNullOrEmpty(_bandFilter)
                ? (from + 1).ToString("00", CultureInfo.InvariantCulture) + "–" +
                  (from + count2).ToString("00", CultureInfo.InvariantCulture) + " / " + tracks.Count
                : visible.Count + " 首匹配";

            _bandList.Children.Add(BuildBandListHeader(s, "PLAYLIST", right));

            for (int j = from; j < from + count2; j++)
            {
                int trackIndex = visible[j];
                bool current = _usingLocal && trackIndex == _local.Index;

                var row = new Grid { Height = 31 * s };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26 * s) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var number = new TextBlock
                {
                    Text = (trackIndex + 1).ToString("00", CultureInfo.InvariantCulture),
                    FontFamily = MonoFont,
                    FontSize = 8.5 * s,
                    Foreground = current ? AccentBrush : FaintBrush,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var name = new TextBlock
                {
                    Text = Path.GetFileNameWithoutExtension(tracks[trackIndex]),
                    FontFamily = SerifFont,
                    FontSize = 11.2 * s,
                    Foreground = current ? InkBrush : DimBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(name, 1);

                row.Children.Add(number);
                row.Children.Add(name);

                var hit = new Border
                {
                    Background = Brushes.Transparent,
                    BorderBrush = current ? AccentBrush : Brushes.Transparent,
                    BorderThickness = new Thickness(current ? 2 * s : 0, 0, 0, 0),
                    Padding = new Thickness(current ? 8 * s : 0, 0, 0, 0),
                    Cursor = Cursors.Hand,
                    Child = row
                };

                int playIndex = trackIndex;
                hit.MouseLeftButtonUp += (s2, e2) => { try { _local.Play(playIndex); } catch { } };
                _bandList.Children.Add(hit);
            }

            UpdateListScrollbar(visible.Count, from, count2);
        }

        /// <summary>按搜索词过滤后的原曲目下标</summary>
        private List<int> BandFilteredIndices(List<string> tracks)
        {
            var indices = new List<int>();
            if (tracks == null) return indices;

            if (string.IsNullOrWhiteSpace(_bandFilter))
            {
                for (int i = 0; i < tracks.Count; i++) indices.Add(i);
                return indices;
            }

            for (int i = 0; i < tracks.Count; i++)
            {
                if (Path.GetFileNameWithoutExtension(tracks[i])
                        .IndexOf(_bandFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                    indices.Add(i);
            }
            return indices;
        }

        /// <summary>搜索小窗里打字：实时过滤下面的播放列表</summary>
        internal void SetSongFilter(string text)
        {
            _bandFilter = (text ?? "").Trim();
            _bandListAnchor = 0;
            if (_songSearchBtn != null)
                _songSearchBtn.Content = _bandFilter.Length > 0 ? "搜索：" + _bandFilter : "搜索歌曲";
            RefreshBandPlaylist();
        }

        private void OpenSongSearch()
        {
            try
            {
                var origin = _songSearchBtn.PointToScreen(new Point(0, 0));
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                SongSearchWindow.ShowFor(this,
                    origin.X / dpi.DpiScaleX + _songSearchBtn.ActualWidth,
                    origin.Y / dpi.DpiScaleY,
                    _bandFilter);
            }
            catch (Exception ex) { SettingsStore.Log("歌曲搜索失败: " + ex.Message); }
        }

        /// <summary>刷新：清搜索、重扫音乐目录</summary>
        private void RefreshSongList()
        {
            try
            {
                _bandFilter = "";
                _bandListAnchor = -1;
                _bandScanDone = false;
                if (_songSearchBtn != null) _songSearchBtn.Content = "搜索歌曲";

                string folder = string.IsNullOrWhiteSpace(_s.MusicFolder)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "music")
                    : _s.MusicFolder;
                _local.LoadFolder(folder);
            }
            catch (Exception ex) { SettingsStore.Log("刷新播放列表失败: " + ex.Message); }

            RefreshBandPlaylist();
        }

        /// <summary>滚动条滑块：位置/长度跟着可视区间走</summary>
        private void UpdateListScrollbar(int total, int from, int visible)
        {
            if (_listThumb == null) return;

            double trackH = _listTrack != null && _listTrack.ActualHeight > 1 ? _listTrack.ActualHeight : 0;
            if (trackH <= 1) trackH = Math.Max(60, 31 * BandListRows);

            double ratio = Math.Min(1.0, (double)visible / Math.Max(1, total));
            double thumbH = Math.Max(24, trackH * ratio);
            _listThumb.Height = thumbH;

            double maxTop = Math.Max(0, trackH - thumbH);
            double progress = total > visible ? (double)from / (total - visible) : 0;
            _listThumb.Margin = new Thickness(0, progress * maxTop, 0, 0);
        }

        /// <summary>播放列表栏目标题（右列显示可视区间）</summary>
        private FrameworkElement BuildBandListHeader(double s, string en, string right)
        {
            var head = new Grid { Margin = new Thickness(0, 0, 0, 12 * s) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var title = SectionHeader(en, "", s);
            title.Margin = new Thickness(0);
            left.Children.Add(title);

            if (en == "PLAYLIST")
            {
                var mode = new TextBlock
                {
                    Text = PlayModeLabel(),
                    FontFamily = SerifFont,
                    FontSize = 8.5 * s,
                    Foreground = AccentBrush,
                    Margin = new Thickness(10 * s, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    ToolTip = "点一下切换：顺序 / 单曲 / 随机"
                };
                mode.MouseLeftButtonUp += (a, b) =>
                {
                    CyclePlayMode();
                    RefreshBandPlaylist();
                    b.Handled = true;
                };
                left.Children.Add(mode);
            }

            head.Children.Add(left);

            if (en == "PLAYLIST" && !string.IsNullOrEmpty(right))
            {
                var rightBox = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };

                rightBox.Children.Add(new TextBlock
                {
                    Text = right,
                    FontFamily = MonoFont,
                    FontSize = 7.5 * s,
                    Foreground = FaintBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });

                foreach (string glyph in new[] { "↑", "↓" })
                {
                    int step = glyph == "↑" ? -1 : 1;
                    var arrow = new TextBlock
                    {
                        Text = glyph,
                        FontFamily = SansFont,
                        FontSize = 10 * s,
                        Foreground = FaintBrush,
                        Cursor = Cursors.Hand,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(9 * s, 0, 0, 0)
                    };
                    arrow.MouseLeftButtonUp += (a, b) => { ScrollBandList(step); b.Handled = true; };
                    rightBox.Children.Add(arrow);
                }

                Grid.SetColumn(rightBox, 1);
                head.Children.Add(rightBox);
            }

            return head;
        }

        private string PlayModeLabel()
        {
            switch (_local.Mode)
            {
                case LocalPlayer.PlayMode.RepeatOne: return "单曲";
                case LocalPlayer.PlayMode.Shuffle: return "随机";
                default: return "顺序";
            }
        }

        private void CyclePlayMode()
        {
            LocalPlayer.PlayMode next = _local.CycleMode();
            _s.PlayerMode = (int)next;
            UpdateModeGlyph();
        }

        /// <summary>播放列表滚轮：一次一行，翻到哪就从哪开始渲染</summary>
        private void BandList_Wheel(object sender, MouseWheelEventArgs e)
        {
            if (ScrollBandList(e.Delta > 0 ? -1 : 1)) e.Handled = true;
        }

        /// <summary>翻一行；返回是否真的动了</summary>
        private bool ScrollBandList(int step)
        {
            if (_s.HudLayout != 1) return false;

            List<string> tracks = _local.Tracks;
            if (tracks == null || tracks.Count == 0) return false;

            List<int> visibleIdx = BandFilteredIndices(tracks);
            if (visibleIdx.Count == 0) return false;

            int rows = Math.Min(BandListRows, visibleIdx.Count);
            int currentPos = visibleIdx.IndexOf(_local.Index);
            int start = _bandListAnchor >= 0 ? _bandListAnchor : Math.Max(0, currentPos - 1);
            int max = Math.Max(0, visibleIdx.Count - rows);
            int next = Math.Max(0, Math.Min(max, start + step));
            if (next == start) return false;

            _bandListAnchor = next;
            RefreshBandPlaylist();
            return true;
        }

        // ── 桌面级窗口拿不到焦点，滚轮消息会被前台窗口吃掉：挂一个低级鼠标钩子，
        //    只在指针位于播放列表上方时截获滚轮。 ──
        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEWHEEL = 0x020A;

        [StructLayout(LayoutKind.Sequential)]
        private struct HookPoint { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MsllHookStruct
        {
            public HookPoint pt;
            public int mouseData;
            public int flags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string moduleName);

        private IntPtr _wheelHook = IntPtr.Zero;
        private LowLevelMouseProc _wheelProc;

        private void InstallWheelHook()
        {
            if (_wheelHook != IntPtr.Zero) return;
            try
            {
                _wheelProc = WheelHookCallback;
                _wheelHook = SetWindowsHookEx(WH_MOUSE_LL, _wheelProc, GetModuleHandle(null), 0);
                SettingsStore.Log("隔离带滚轮钩子: " + (_wheelHook != IntPtr.Zero ? "已安装" : "安装失败"));
            }
            catch (Exception ex) { SettingsStore.Log("滚轮钩子安装失败: " + ex.Message); }
        }

        private IntPtr WheelHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && wParam == (IntPtr)WM_MOUSEWHEEL && _s.HudLayout == 1)
                {
                    var info = (MsllHookStruct)Marshal.PtrToStructure(lParam, typeof(MsllHookStruct));
                    if (IsOverPlaylist(info.pt.X, info.pt.Y))
                    {
                        int delta = (short)((info.mouseData >> 16) & 0xFFFF);
                        if (ScrollBandList(delta > 0 ? -1 : 1))
                            return (IntPtr)1;   // 吞掉这次滚轮
                    }
                }
            }
            catch { }

            return CallNextHookEx(_wheelHook, nCode, wParam, lParam);
        }

        private bool IsOverPlaylist(int screenX, int screenY)
        {
            try
            {
                if (CellList == null || CellList.ActualWidth <= 0) return false;
                var origin = CellList.PointToScreen(new Point(0, 0));
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                double w = CellList.ActualWidth * dpi.DpiScaleX;
                double h = CellList.ActualHeight * dpi.DpiScaleY;
                return screenX >= origin.X && screenX <= origin.X + w
                       && screenY >= origin.Y && screenY <= origin.Y + h;
            }
            catch { return false; }
        }

        /// <summary>天气十五分钟拉一次；断网就用缓存</summary>
        private async void RefreshBandWeatherAsync()
        {
            if ((DateTime.Now - _bandWeatherAt).TotalMinutes < 15) return;
            _bandWeatherAt = DateTime.Now;

            try
            {
                WeatherInfo info = await new WeatherService().FetchAsync(_s);
                if (info == null) return;

                if (!string.IsNullOrEmpty(info.Error) && string.IsNullOrEmpty(info.City))
                {
                    _bandWeather.Text = "离线";
                    return;
                }

                var desc = WeatherCodes.Describe(info.Code, info.IsDay);
                _bandWeather.Text = info.City + "  " + desc.Text + "  " + Math.Round(info.Temp) + "°"
                                    + "\n体感 " + Math.Round(info.Feels) + "° / 湿度 " + info.Humidity + "%";
            }
            catch
            {
                _bandWeather.Text = "";
            }
        }

        // ───────────────────── 排版 ─────────────────────

        /// <summary>隔离带的整体排版：字体/字号/线宽，全部按 s 缩放</summary>
        private void ApplyAtelierTypography(double s)
        {
            if (_s.HudLayout != 1) return;

            // 顶带
            BrandTitle.Text = "终端";
            BrandTitle.FontSize = 15 * s;
            BrandSub.Text = TrackText("TERMINAL");
            BrandSub.FontSize = 7.2 * s;
            BrandTag.Visibility = Visibility.Collapsed;
            BrandMark.Width = BrandMark.Height = 26 * s;
            BrandTagText.FontSize = 8 * s;
            BrandTag.Padding = new Thickness(5 * s, 2 * s, 5 * s, 2 * s);
            BrandTag.Margin = new Thickness(10 * s, 0, 0, 0);
            if (TopNetTitle != null) TopNetTitle.FontSize = 8 * s;
            if (TopNetDownArrow != null) TopNetDownArrow.FontSize = 9 * s;
            if (TopNetUpArrow != null) TopNetUpArrow.FontSize = 9 * s;
            if (TopNetDownLabel != null) TopNetDownLabel.FontSize = 8 * s;
            if (TopNetUpLabel != null) TopNetUpLabel.FontSize = 8 * s;
            if (TopNetDown != null) TopNetDown.FontSize = 10 * s;
            if (TopNetUp != null) TopNetUp.FontSize = 10 * s;
            TopStats.Margin = new Thickness(48 * s, 0, 0, 0);
            SearchField.Width = 212 * s;
            SearchField.Height = 32 * s;
            SearchHintBand.FontSize = 9.5 * s;

            if (CalcBtn != null)
            {
                CalcBtn.Width = 56 * s;
                CalcBtn.Height = 30 * s;
                CalcBtn.FontSize = 9 * s;
                CalcBtn.Margin = new Thickness(0, 0, 8 * s, 0);
            }

            if (NotesBtn != null)
            {
                NotesBtn.Width = 46 * s;
                NotesBtn.Height = 30 * s;
                NotesBtn.FontSize = 9 * s;
                NotesBtn.Margin = new Thickness(0, 0, 8 * s, 0);
            }

            BuildBandChrome(s);

            CellTransit.Width = 300 * s;

            // 播放器列与播放列表列都顶到同一条基线：搜索框上沿对齐「随机」那一行
            CellPlayer.VerticalAlignment = VerticalAlignment.Top;
            CellPlayer.Margin = new Thickness(56 * s, 44 * s, 36 * s, 0);
            CellList.VerticalAlignment = VerticalAlignment.Top;
            CellList.Margin = new Thickness(26 * s, 44 * s, 26 * s, 0);

            // 播放列
            TitleText.FontFamily = SerifFont;
            TitleText.FontSize = 20 * s;
            TitleText.FontWeight = FontWeights.Normal;
            TitleText.Foreground = InkBrush;

            ArtistText.FontFamily = SansFont;
            ArtistText.FontSize = 10 * s;
            ArtistText.Foreground = DimBrush;

            TimeText.FontFamily = MonoFont;
            TimeText.FontSize = 8.5 * s;
            TimeText.Foreground = FaintBrush;

            StateText.FontFamily = SansFont;
            StateText.FontSize = 7.5 * s;
            StateText.Foreground = FaintBrush;

            // 隔离带里不要经典版那套倾角/位移，否则播放器会被推到底边
            MusicBlock.RenderTransform = null;
            MusicBlock.RenderTransformOrigin = new Point(0.5, 0.5);
            MusicBlock.MinHeight = 0;
            MusicBlock.Margin = new Thickness(0, 2 * s, 0, 0);
            MusicText.Margin = new Thickness(_s.HudShowCover ? 16 * s : 0, 0, 0, 0);

            var lyricGroup = new TransformGroup();
            lyricGroup.Children.Add(LyricShift);
            LyricBlock.RenderTransform = lyricGroup;
            LyricBlock.RenderTransformOrigin = new Point(0.5, 0.5);
            LyricBlock.MinHeight = 88 * s;
            LyricBlock.Width = double.NaN;          // 交给列宽自适应，别再被经典版的固定宽度锁死
            LyricBlock.MaxWidth = 680 * s;
            foreach (TextBlock lyr in new[] { LyricPrev, LyricCur, LyricTrans, LyricNext })
                lyr.MaxWidth = 680 * s;
            BeatBlock.RenderTransform = null;
            BeatBlock.Margin = new Thickness(0, 4 * s, 0, 0);
            BeatBlock.Height = Math.Max(8, _s.HudBeatHeight) * s;

            if (_transitDrop != null)
            {
                _transitDrop.MinHeight = 128 * s;
                _transitDrop.Padding = new Thickness(12 * s, 9 * s, 12 * s, 9 * s);
                _transitHint.FontSize = 9.5 * s;
                _transitClear.FontSize = 8.5 * s;
                RefreshTransit();
            }

            ProgressTrack.Height = Math.Max(1.5, 1.5 * s);
            ProgressTrack.Background = TrackBrush;
            ProgressFill.Background = InkBrush;

            CoverBox.CornerRadius = new CornerRadius(0);
            CoverBox.BorderBrush = RuleBrush;
            CoverBox.BorderThickness = new Thickness(1);
            CoverGlyph.Foreground = FaintBrush;

            foreach (Button button in new[] { PrevButton, PlayButton, NextButton, ModeButton, ListButton })
            {
                var flat = TryFindResource("HudButtonFlat") as Style;
                if (flat != null) button.Style = flat;
                button.Width = 26 * s;
                button.Height = 26 * s;
                button.FontSize = 11 * s;
                button.Foreground = InkBrush;
                button.Background = Brushes.Transparent;
                button.Opacity = 1;
            }

            // 播放列表常驻，列表按钮在隔离带里没必要
            ListButton.Visibility = Visibility.Collapsed;

            if (_songSearchBtn != null)
            {
                _songSearchBtn.Width = 190 * s;
                _songSearchBtn.Height = 24 * s;
                _songSearchBtn.FontSize = 8.5 * s;
            }

            if (_songRefreshBtn != null)
            {
                _songRefreshBtn.Width = 50 * s;
                _songRefreshBtn.Height = 24 * s;
                _songRefreshBtn.FontSize = 8.5 * s;
                _songRefreshBtn.Margin = new Thickness(6 * s, 0, 0, 0);
            }

            // 隔离带里的音量：换成深色细线 + 墨点（原来的白色滑杆在纸色底上看不见）
            var volStyle = TryFindResource("HudVolumeBand") as Style;
            if (volStyle != null) VolumeSlider.Style = volStyle;
            VolumeSlider.Visibility = Visibility.Visible;
            VolumeSlider.Width = 58 * s;
            VolumeSlider.Height = 16 * s;
            VolumeSlider.Margin = new Thickness(6 * s, 0, 2 * s, 0);

            // 歌词
            LyricCur.FontFamily = SerifLightFont;
            LyricCur.FontSize = 22 * s;
            LyricCur.Foreground = InkBrush;
            LyricCur.Margin = new Thickness(0, 10 * s, 0, 0);
            LyricPrev.FontSize = 9.5 * s;
            LyricNext.FontSize = 9.5 * s;
            LyricNext.Margin = new Thickness(0, 12 * s, 0, 0);
            LyricTrans.FontSize = 10 * s;
            LyricTrans.Margin = new Thickness(0, 5 * s, 0, 0);
            LyricPrev.Foreground = FaintBrush;
            LyricNext.Foreground = FaintBrush;
            LyricTrans.Foreground = DimBrush;

            if (_bandLyricHint != null)
            {
                _bandLyricHint.FontSize = 8 * s;
                _bandLyricHint.Text = TrackText("NO LYRICS") + "  暂无歌词";
            }

            // 时钟
            // 时钟列：左侧留一条空隙，分隔线不会被时间“带着跑”
            CellClock.Margin = new Thickness(44 * s, 0, 52 * s, 0);

            _bandTime.FontFamily = new FontFamily("HarmonyOS Sans SC");
            _bandTime.FontWeight = FontWeights.Medium;
            _bandTime.FontSize = 52 * s;
            _bandTime.Foreground = InkBrush;
            _bandSeconds.FontFamily = new FontFamily("HarmonyOS Sans SC");
            _bandSeconds.FontWeight = FontWeights.Medium;
            _bandSeconds.FontSize = 24 * s;
            _bandSeconds.Foreground = DimBrush;
            _bandSeconds.Margin = new Thickness(3 * s, 0, 0, 8 * s);
            _bandDate.FontFamily = SansFont;
            _bandDate.FontSize = 8.5 * s;
            _bandDate.Foreground = DimBrush;
            _bandWeather.FontFamily = SansFont;
            _bandWeather.FontSize = 10 * s;
            _bandWeather.Foreground = DimBrush;

            // 节奏条：细线、低对比
            foreach (var bar in _beatBars)
            {
                bar.Width = Math.Max(1, 2 * s);
                bar.CornerRadius = new CornerRadius(0);
                bar.Background = AccentBrush;
                bar.Opacity = 0.45;
            }

            RefreshBandPlaylist();
            ApplyCoverLayout(s);
        }

        /// <summary>打开壁纸控制面板（local_mirror /panel）</summary>
        private void OpenWallpaperPanel()
        {
            string dir = _s.WallpaperMirrorDir;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                string fallback = @"C:\Users\HEF\Desktop\下载\ai02\01_在用\warfarin_extract\local_mirror";
                dir = Directory.Exists(fallback) ? fallback : null;
            }
            if (dir == null) return;
            WallpaperPanelWindow.Toggle(dir);
        }
        /// <summary>切换「封面模式」：封面移到歌名上方，播放器整体下沉</summary>
        private void ToggleCoverMode()
        {
            _coverMode = !_coverMode;
            _s.HudCoverMode = _coverMode;
            if (_coverBtn != null)
            {
                _coverBtn.Content = _coverMode ? "封面开" : "封面";
                _coverBtn.Foreground = _coverMode ? InkBrush : FaintBrush;
            }
            ApplyCoverLayout(_uiScale > 0 ? _uiScale : 1);
        }

        private void ApplyCoverLayout(double s)
        {
            if (MusicBlock == null || CoverBox == null || MusicText == null) return;

            if (_coverMode)
            {
                MusicBlock.ColumnDefinitions.Clear();
                MusicBlock.RowDefinitions.Clear();
                MusicBlock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                MusicBlock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                CoverBox.Visibility = Visibility.Visible;
                CoverBox.Width = 96 * s;
                CoverBox.Height = 96 * s;
                CoverBox.HorizontalAlignment = HorizontalAlignment.Left;
                CoverBox.VerticalAlignment = VerticalAlignment.Top;
                CoverBox.Margin = new Thickness(0, 0, 0, 10 * s);
                Grid.SetColumn(CoverBox, 0);
                Grid.SetRow(CoverBox, 0);

                Grid.SetColumn(MusicText, 0);
                Grid.SetRow(MusicText, 1);
                MusicText.Margin = new Thickness(0);
                MusicText.Width = double.NaN;
                MusicText.VerticalAlignment = VerticalAlignment.Top;

                MusicBlock.Margin = new Thickness(0, 16 * s, 0, 0);
            }
            else
            {
                MusicBlock.RowDefinitions.Clear();
                MusicBlock.ColumnDefinitions.Clear();
                MusicBlock.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                MusicBlock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                CoverBox.Width = 54 * s;
                CoverBox.Height = 54 * s;
                CoverBox.HorizontalAlignment = HorizontalAlignment.Left;
                CoverBox.VerticalAlignment = VerticalAlignment.Center;
                CoverBox.Margin = new Thickness(0);
                Grid.SetColumn(CoverBox, 0);
                Grid.SetRow(CoverBox, 0);

                Grid.SetColumn(MusicText, 1);
                Grid.SetRow(MusicText, 0);
                MusicText.Margin = new Thickness(_s.HudShowCover ? 16 * s : 0, 0, 0, 0);
                MusicText.Width = double.NaN;
                MusicText.VerticalAlignment = VerticalAlignment.Center;

                MusicBlock.Margin = new Thickness(0, 2 * s, 0, 0);
            }
        }

        /// <summary>隔离带配色：整条带的纸色 + 发丝线（壁纸明暗无关）</summary>
        private void ApplyBandPalette()
        {
            TopBandBg.Background = (Brush)FindResource("BandPaperGradient");
            BottomBandBg.Background = (Brush)FindResource("BandPaperGradient");
            SetAllText(TopBand, InkBrush, DimBrush);
        }

        private static void SetAllText(DependencyObject root, Brush main, Brush dim)
        {
            foreach (TextBlock block in FindTextBlocks(root))
            {
                if (block.FontSize >= 14) block.Foreground = main;
                else block.Foreground = dim;
            }
        }

        /// <summary>保留旧接口：老的三行性能控件在隔离带里已经不用了</summary>
        private void ApplyBandPerfTypography(double s)
        {
            if (_s.HudLayout != 1) return;
        }
    }
}
