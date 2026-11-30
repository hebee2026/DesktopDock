using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopDock.Models;
using DesktopDock.Services;

namespace DesktopDock.Views
{
    /// <summary>
    /// 上下隔离带模式（HudLayout = 1）：底带切成四栏
    /// 播放器 / 播放列表 / 歌词（+频谱） / 时间·日期·天气。
    /// 白底深字，和壁纸解耦。
    /// </summary>
    public partial class InfoWindow
    {
        private static readonly Brush BandInk = Solid2("#1C1C1E");
        private static readonly Brush BandDim = Solid2("#6E6E73");
        private static readonly Brush BandFaint = Solid2("#D8D8DD");
        private static readonly Brush BandAccent = Solid2("#34C759");

        private TextBlock _bandTime;
        private TextBlock _bandDate;
        private TextBlock _bandWeather;
        private StackPanel _bandList;
        private bool _bandBuilt;
        private bool _bandScanDone;
        private int _bandListIndex = -2;
        private DateTime _bandWeatherAt = DateTime.MinValue;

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

        /// <summary>只在第一次进入隔离带模式时创建四栏里的新控件</summary>
        private void EnsureBandWidgets()
        {
            if (_bandBuilt) return;
            _bandBuilt = true;

            var listTitle = new TextBlock
            {
                Text = "播放列表",
                FontSize = 11,
                Foreground = BandDim,
                Margin = new Thickness(0, 0, 0, 8),
                FontFamily = new FontFamily("Microsoft YaHei UI")
            };

            _bandList = new StackPanel();
            CellList.Children.Add(listTitle);
            CellList.Children.Add(_bandList);

            _bandTime = new TextBlock
            {
                Text = "--:--",
                FontSize = 44,
                FontWeight = FontWeights.Light,
                Foreground = BandInk,
                FontFamily = new FontFamily("Segoe UI"),
                HorizontalAlignment = HorizontalAlignment.Right
            };

            _bandDate = new TextBlock
            {
                Text = "",
                FontSize = 13,
                Foreground = BandDim,
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                FontFamily = new FontFamily("Microsoft YaHei UI")
            };

            _bandWeather = new TextBlock
            {
                Text = "",
                FontSize = 12,
                Foreground = BandDim,
                Margin = new Thickness(0, 10, 0, 0),
                TextAlignment = TextAlignment.Right,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 190,
                FontFamily = new FontFamily("Microsoft YaHei UI")
            };

            CellClock.Children.Add(_bandTime);
            CellClock.Children.Add(_bandDate);
            CellClock.Children.Add(_bandWeather);
        }

        /// <summary>把播放器/歌词/节奏条搬进四栏，或搬回左下角</summary>
        private void SwitchBandWidgets(bool band, double s)
        {
            if (band)
            {
                EnsureBandWidgets();

                MoveInto(MusicBlock, CellPlayer);
                MoveInto(LyricBlock, CellLyric);
                MoveInto(BeatBlock, CellLyric);

                _bandTime.FontSize = 44 * s;
                _bandDate.FontSize = 13 * s;
                _bandWeather.FontSize = 12 * s;

                MusicBlock.Margin = new Thickness(0);
                LyricBlock.Margin = new Thickness(0, 0, 0, 10 * s);
                LyricBlock.Width = double.NaN;
                LyricBlock.MaxWidth = 760 * s;
                BeatBlock.Margin = new Thickness(0, 4 * s, 0, 0);

                BandGrid.Height = BottomBandBg.Height;
                BandGrid.Visibility = Visibility.Visible;

                RefreshBandPlaylist();
                UpdateBandClock();
                if (_s.ShowWeather) RefreshBandWeatherAsync();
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

        /// <summary>每秒刷新：时间、日期、以及（必要时）播放列表高亮</summary>
        private void UpdateBandClock()
        {
            if (_s.HudLayout != 1 || !_bandBuilt) return;

            DateTime now = DateTime.Now;
            _bandTime.Text = now.ToString("HH:mm", CultureInfo.InvariantCulture);
            _bandDate.Text = now.ToString("M月d日", CultureInfo.GetCultureInfo("zh-CN")) + "   "
                             + now.ToString("dddd", CultureInfo.GetCultureInfo("zh-CN"));

            if (_local.Index != _bandListIndex) RefreshBandPlaylist();
        }

        /// <summary>当前曲目附近最多六行，点一行就播</summary>
        private void RefreshBandPlaylist()
        {
            if (_s.HudLayout != 1 || !_bandBuilt || _bandList == null) return;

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
                _bandList.Children.Add(new TextBlock
                {
                    Text = "（没有扫描到音乐）",
                    FontSize = 11,
                    Foreground = BandDim,
                    FontFamily = new FontFamily("Microsoft YaHei UI")
                });
                return;
            }

            int from = Math.Max(0, _local.Index - 1);
            int count = Math.Min(6, tracks.Count - from);

            for (int i = from; i < from + count; i++)
            {
                int index = i;
                bool current = i == _local.Index;

                var text = new TextBlock
                {
                    Text = Path.GetFileNameWithoutExtension(tracks[i]),
                    FontSize = 11.5,
                    Foreground = current ? BandInk : BandDim,
                    FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 196,
                    FontFamily = new FontFamily("Microsoft YaHei UI")
                };

                var row = new Border
                {
                    Padding = new Thickness(8, 4, 8, 4),
                    CornerRadius = new CornerRadius(6),
                    Background = current ? Solid2("#E8F7EC") : Brushes.Transparent,
                    Child = text,
                    Cursor = Cursors.Hand
                };

                row.MouseLeftButtonUp += (s, e) => { try { _local.Play(index); } catch { } };
                _bandList.Children.Add(row);
            }
        }

        /// <summary>天气十五分钟拉一次；断网就用缓存</summary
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
                                    + "\n体感 " + Math.Round(info.Feels) + "°  湿度 " + info.Humidity + "%";
            }
            catch
            {
                _bandWeather.Text = "";
            }
        }

        /// <summary>白底带的配色：深字 + 绿色强调，不再跟壁纸明暗走</summary>
        private void ApplyBandPalette()
        {
            foreach (TextBlock block in new[] { TitleText, CpuValue, RamValue, GpuValue })
                block.Foreground = BandInk;

            foreach (TextBlock block in new[] { CpuLabel, RamLabel, GpuLabel, TimeText, StateText, ArtistText })
                block.Foreground = BandDim;

            foreach (Button button in new[] { PrevButton, PlayButton, NextButton })
                button.Foreground = BandAccent;

            foreach (Border track in new[] { CpuTrack, RamTrack, GpuTrack, ProgressTrack })
                track.Background = BandFaint;

            foreach (Border fill in new[] { CpuFill, RamFill, GpuFill })
                fill.Background = BandAccent;

            ProgressFill.Background = BandInk;
            foreach (var bar in _beatBars) bar.Background = BandAccent;

            LyricCur.Foreground = BandInk;
            LyricPrev.Foreground = BandDim;
            LyricNext.Foreground = BandDim;
            LyricTrans.Foreground = BandDim;

            CoverGlyph.Foreground = BandDim;

            ApplyExtraPerfPalette(BandInk, BandDim, BandFaint, BandAccent);
            NormalizePerfText(BandDim, BandInk, _s.HudPerfFontSize * _uiScale);

            // 白底上不需要壁纸那种外发光
            Stack.Effect = null;
        }

        /// <summary>
        /// 顶栏专用排版：指标行统一成小号、等宽、两级亮度。
        /// 这一步放在 ApplySettings 末尾，才能盖掉通用字号设置。
        /// </summary>
        private void ApplyBandPerfTypography(double s)
        {
            if (_s.HudLayout != 1) return;

            var numeral = new FontFamily("Segoe UI");

            foreach (TextBlock label in new[] { CpuLabel, RamLabel, GpuLabel })
            {
                label.FontSize = 9.5 * s;
                label.FontFamily = numeral;
                label.Width = 40 * s;
                label.Opacity = 0.55;
            }

            foreach (TextBlock value in new[] { CpuValue, RamValue, GpuValue })
            {
                value.FontSize = 11.5 * s;
                value.FontFamily = numeral;
                value.FontWeight = FontWeights.SemiBold;
                value.Width = 42 * s;
            }

            foreach (Border track in new[] { CpuTrack, RamTrack, GpuTrack })
            {
                track.Width = 92 * s;
                track.Height = 3 * s;
                track.CornerRadius = new CornerRadius(1.5 * s);
            }

            foreach (PerfRow r in _extraRows)
            {
                r.Label.FontSize = 9.5 * s;
                r.Label.FontFamily = numeral;
                r.Label.Opacity = 0.55;
                r.Label.Width = 40 * s;

                r.Value.FontSize = 11.5 * s;
                r.Value.FontFamily = numeral;
                r.Value.FontWeight = FontWeights.SemiBold;
                r.Value.Width = 42 * s;

                r.Track.Width = 92 * s;
                r.Track.Height = 3 * s;
                r.Track.CornerRadius = new CornerRadius(1.5 * s);
            }
        }    }
}
