using System;
using System.Globalization;
using DesktopDock.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DesktopDock.Views
{
    /// <summary>
    /// 点顶带品牌方块从上方滑下来的「硬件详情」面板（任务管理器那种一览）。
    /// 只读 SystemMonitor / GpuSensors 的实时值，1 秒刷一次，不做 60fps 动画。
    /// </summary>
    public sealed class HardwarePanelWindow : Window
    {
        private static HardwarePanelWindow _instance;

        private readonly TranslateTransform _slide = new TranslateTransform();
        private readonly DispatcherTimer _timer;
        private readonly TextBlock _cpuValue, _cpuSub;
        private readonly TextBlock _ramValue, _ramSub;
        private readonly TextBlock _gpuValue, _gpuSub;
        private readonly TextBlock _vramValue, _vramSub;
        private readonly TextBlock _diskValue, _diskSub;
        private readonly TextBlock _netValue, _netSub;

        private readonly Border _cpuFill, _ramFill, _gpuFill, _vramFill, _diskFill;
        private readonly Border _cpuTrack, _ramTrack, _gpuTrack, _vramTrack, _diskTrack;

        public static void Toggle()
        {
            if (_instance == null) _instance = new HardwarePanelWindow();

            if (_instance.IsVisible) { _instance.HideAnimated(); return; }

            _instance.UpdateValues();
            _instance.Show();
            TopmostFix.Apply(_instance);
            _instance.Activate();
            _instance.AnimateIn();
            _instance._timer.Start();
        }

        private HardwarePanelWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = 560;
            Height = 430;
            Left = Math.Max(20, (SystemParameters.WorkArea.Width - Width) / 2);
            Top = 96;

            var border = new Border
            {
                Background = Solid("#F7F5EF"),
                BorderBrush = Solid("#2E1A1C18"),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 26,
                    ShadowDepth = 8,
                    Direction = 270,
                    Color = Colors.Black,
                    Opacity = 0.2
                },
                RenderTransform = _slide
            };

            var grid = new Grid { Margin = new Thickness(22, 14, 22, 16) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 标题 + 关闭
            var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock
            {
                Text = "硬件详情  HARDWARE",
                FontFamily = new FontFamily("Noto Serif SC"),
                FontSize = 12,
                Foreground = Solid("#1A1C18"),
                VerticalAlignment = VerticalAlignment.Center
            });

            var close = new Button
            {
                Content = "×",
                Width = 24,
                Height = 24,
                FontSize = 12,
                Cursor = Cursors.Hand,
                Focusable = false,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Solid("#6C6F64")
            };
            close.Click += (s, e) => HideAnimated();
            Grid.SetColumn(close, 1);
            head.Children.Add(close);
            grid.Children.Add(head);

            // 2×3 指标格
            var body = new Grid();
            for (int c = 0; c < 2; c++) body.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < 3; r++) body.RowDefinitions.Add(new RowDefinition());

            _cpuValue = MakeTile(body, 0, 0, "CPU", out _cpuSub, out _cpuTrack, out _cpuFill);
            _ramValue = MakeTile(body, 0, 1, "内存", out _ramSub, out _ramTrack, out _ramFill);
            _gpuValue = MakeTile(body, 1, 0, "GPU", out _gpuSub, out _gpuTrack, out _gpuFill);
            _vramValue = MakeTile(body, 1, 1, "显存", out _vramSub, out _vramTrack, out _vramFill);
            _diskValue = MakeTile(body, 2, 0, "磁盘", out _diskSub, out _diskTrack, out _diskFill);
            _netValue = MakeTile(body, 2, 1, "网络", out _netSub, out _, out _);

            Grid.SetRow(body, 1);
            grid.Children.Add(body);

            var hint = new TextBlock
            {
                Text = "每秒刷新 · 点品牌方块或按 ESC 关闭",
                FontFamily = new FontFamily("Inter"),
                FontSize = 7.5,
                Foreground = Solid("#A6A89C"),
                Margin = new Thickness(0, 10, 0, 0)
            };
            Grid.SetRow(hint, 2);
            grid.Children.Add(hint);

            border.Child = grid;
            Content = border;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => UpdateValues();

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { HideAnimated(); e.Handled = true; }
            };
        }

        private TextBlock MakeTile(Grid body, int row, int col, string title,
            out TextBlock sub, out Border track, out Border fill)
        {
            var cell = new Border
            {
                BorderBrush = Solid("#1F1A1C18"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(6, 8, 10, 10),
                Margin = new Thickness(col == 0 ? 0 : 8, 0, 0, 0)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = Track(title),
                FontFamily = new FontFamily("Inter"),
                FontSize = 7.5,
                Foreground = Solid("#8A8C80"),
                Margin = new Thickness(0, 0, 0, 2)
            });

            var value = new TextBlock
            {
                Text = "--",
                FontFamily = new FontFamily("Segoe UI Variable Display Light"),
                FontSize = 30,
                Foreground = Solid("#1A1C18")
            };
            stack.Children.Add(value);

            sub = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("Cascadia Mono"),
                FontSize = 8.5,
                Foreground = Solid("#6C6F64"),
                Margin = new Thickness(0, 2, 0, 6)
            };
            stack.Children.Add(sub);

            track = new Border
            {
                Height = 3,
                Background = Solid("#D9D6CA"),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            fill = new Border
            {
                Width = 0,
                Background = Solid("#3D5A46"),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            track.Child = fill;
            stack.Children.Add(track);

            cell.Child = stack;
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            body.Children.Add(cell);
            return value;
        }

        private void UpdateValues()
        {
            _cpuValue.Text = ((int)Math.Round(SystemMonitor.CpuPercent)).ToString("00") + "%";
            _cpuSub.Text = (SystemMonitor.CpuMhz > 0 ? (SystemMonitor.CpuMhz / 1000).ToString("0.0") + "GHz" : "—")
                           + "  ·  温度 —";
            SetBar(_cpuFill, _cpuTrack, SystemMonitor.CpuPercent);

            _ramValue.Text = ((int)Math.Round(SystemMonitor.RamPercent)).ToString("00") + "%";
            _ramSub.Text = SystemMonitor.RamUsedGb.ToString("0.0") + "G / " + SystemMonitor.RamTotalGb.ToString("0.0") + "G";
            SetBar(_ramFill, _ramTrack, SystemMonitor.RamPercent);

            _gpuValue.Text = ((int)Math.Round(SystemMonitor.GpuPercent)).ToString("00") + "%";
            _gpuSub.Text = (GpuSensors.TempC > 0 ? Math.Round(GpuSensors.TempC) + "°" : "—°")
                           + (GpuSensors.CoreMhz > 0 ? "  ·  " + (GpuSensors.CoreMhz / 1000).ToString("0.0") + "GHz" : "");
            SetBar(_gpuFill, _gpuTrack, SystemMonitor.GpuPercent / 2);

            _vramValue.Text = ((int)Math.Round(SystemMonitor.VramPercent)).ToString("00") + "%";
            _vramSub.Text = (SystemMonitor.VramUsedMb / 1024).ToString("0.0") + "G / "
                            + (SystemMonitor.VramTotalMb / 1024).ToString("0.0") + "G";
            SetBar(_vramFill, _vramTrack, SystemMonitor.VramPercent);

            _diskValue.Text = ((int)Math.Round(SystemMonitor.DiskPercent)).ToString("00") + "%";
            _diskSub.Text = "R " + Fmt(SystemMonitor.DiskReadBps) + "  W " + Fmt(SystemMonitor.DiskWriteBps);
            SetBar(_diskFill, _diskTrack, SystemMonitor.DiskPercent);

            _netValue.Text = "↑ " + Fmt(SystemMonitor.NetUpBps);
            _netSub.Text = "↓ " + Fmt(SystemMonitor.NetDownBps) + "  ·  累计未统计";
        }

        private static void SetBar(Border fill, Border track, double percent)
        {
            if (fill == null || track == null) return;
            double w = track.ActualWidth > 0 ? track.ActualWidth : 220;
            fill.Width = Math.Max(0, Math.Min(1, percent / 100.0)) * w;
        }

        private static string Fmt(double bps)
        {
            double v = Math.Max(0, bps);
            if (v >= 1048576) return (v / 1048576).ToString("0.0") + "M/s";
            if (v >= 1024) return (v / 1024).ToString("0") + "K/s";
            return v.ToString("0") + "B/s";
        }

        private void AnimateIn()
        {
            _slide.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(-46, 0, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }

        private void HideAnimated()
        {
            _timer.Stop();
            var anim = new DoubleAnimation(0, -46, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            anim.Completed += (s, e) => Hide();
            _slide.BeginAnimation(TranslateTransform.YProperty, anim);
        }

        private static string Track(string text)
        {
            var sb = new System.Text.StringBuilder(text.Length * 2);
            for (int i = 0; i < text.Length; i++)
            {
                sb.Append(text[i]);
                if (text[i] != ' ' && i < text.Length - 1) sb.Append('\u200A');
            }
            return sb.ToString();
        }

        private static Brush Solid(string hex)
        {
            string s = hex.TrimStart('#');
            byte a = 255;
            if (s.Length == 8) { a = Convert.ToByte(s.Substring(0, 2), 16); s = s.Substring(2); }
            var b = new SolidColorBrush(Color.FromArgb(a,
                Convert.ToByte(s.Substring(0, 2), 16),
                Convert.ToByte(s.Substring(2, 2), 16),
                Convert.ToByte(s.Substring(4, 2), 16)));
            b.Freeze();
            return b;
        }
    }
}
