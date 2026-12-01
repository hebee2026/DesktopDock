using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using DesktopDock.Services;

namespace DesktopDock.Views
{
    /// <summary>
    /// 点顶带品牌方块滑下来的「硬件详情」：任务管理器那种 60 秒折线图。
    /// CPU 每个逻辑处理器一格；内存 / 磁盘 / 网络 / GPU 各一张大图。
    /// 1Hz 刷新，不做 60fps 动画。
    /// </summary>
    public sealed class HardwarePanelWindow : Window
    {
        private const int Samples = 60;

        private static HardwarePanelWindow _instance;

        private readonly TranslateTransform _slide = new TranslateTransform();
        private readonly DispatcherTimer _timer;

        private readonly Button[] _tabs = new Button[5];
        private readonly Grid[] _panels = new Grid[5];
        private readonly ContentControl _contentHost = new ContentControl();
        private int _active;

        private MiniChart[] _coreCharts;
        private double[][] _coreBufs;

        private readonly MiniChart _memChart = new MiniChart();
        private readonly MiniChart _diskChart = new MiniChart();
        private readonly MiniChart _netChart = new MiniChart();
        private readonly MiniChart _gpuChart = new MiniChart();

        private readonly double[] _memBuf = new double[Samples];
        private readonly double[] _diskR = new double[Samples];
        private readonly double[] _diskW = new double[Samples];
        private readonly double[] _netD = new double[Samples];
        private readonly double[] _netU = new double[Samples];
        private readonly double[] _gpuBuf = new double[Samples];

        private readonly TextBlock _cpuNow = new TextBlock();
        private readonly TextBlock _cpuInfo = new TextBlock();
        private readonly TextBlock _memInfo = new TextBlock();
        private readonly TextBlock _diskInfo = new TextBlock();
        private readonly TextBlock _netInfo = new TextBlock();
        private readonly TextBlock _gpuInfo = new TextBlock();

        public static void Toggle()
        {
            if (_instance == null) _instance = new HardwarePanelWindow();

            if (_instance.IsVisible) { _instance.HideAnimated(); return; }

            _instance.Refresh();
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
            Width = 860;
            Height = 640;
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

            var outer = new Grid { Margin = new Thickness(20, 12, 20, 12) };
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 标题 + 关闭
            var head = new Grid { Margin = new Thickness(0, 0, 0, 8), Background = Brushes.Transparent };
            head.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Left) { try { DragMove(); } catch { } }
            };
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
            outer.Children.Add(head);

            // 标签页
            var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            string[] names = { "CPU", "内存", "磁盘", "网络", "GPU" };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var b = new Button
                {
                    Content = names[i],
                    Height = 26,
                    MinWidth = 64,
                    Margin = new Thickness(0, 0, 8, 0),
                    FontFamily = new FontFamily("Noto Serif SC"),
                    FontSize = 10.5,
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = Solid("#8A8C80")
                };
                b.Click += (s, e) => SelectTab(index);
                b.Template = FlatTabTemplate();
                _tabs[i] = b;
                tabRow.Children.Add(b);
            }
            Grid.SetRow(tabRow, 1);
            outer.Children.Add(tabRow);

            // 内容区：只挂当前页，避免多页叠在一起
            for (int i = 0; i < 5; i++) _panels[i] = BuildPanel(i);
            _contentHost.Content = _panels[0];
            Grid.SetRow(_contentHost, 2);
            outer.Children.Add(_contentHost);

            var hint = new TextBlock
            {
                Text = "1 秒刷新 · 60 秒窗口 · 点品牌方块 / ESC / × 关闭",
                FontFamily = new FontFamily("Inter"),
                FontSize = 7.5,
                Foreground = Solid("#A6A89C"),
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(hint, 3);
            outer.Children.Add(hint);

            border.Child = outer;
            Content = border;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => Refresh();

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { HideAnimated(); e.Handled = true; }
            };

            SelectTab(0);
        }

        private static ControlTemplate FlatTabTemplate()
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border), "bd");
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            border.SetValue(Border.BorderThicknessProperty, new Thickness(0));

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);

            border.AppendChild(presenter);
            template.VisualTree = border;
            return template;
        }

        private Grid BuildPanel(int index)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var info = new TextBlock
            {
                FontFamily = new FontFamily("Cascadia Mono"),
                FontSize = 9.5,
                Foreground = Solid("#6C6F64"),
                Margin = new Thickness(0, 10, 0, 0)
            };

            if (index == 0)
            {
                // CPU：6 列小图
                int count = Environment.ProcessorCount;
                int cols = 6;
                int rows = (count + cols - 1) / cols;

                var chartGrid = new UniformGrid { Columns = cols, Rows = rows };
                _coreCharts = new MiniChart[count];
                _coreBufs = new double[count][];
                for (int i = 0; i < count; i++)
                {
                    var chart = new MiniChart
                    {
                        Margin = new Thickness(2),
                        Data = new double[Samples]
                    };
                    _coreBufs[i] = new double[Samples];
                    chart.Data = _coreBufs[i];
                    _coreCharts[i] = chart;
                    chartGrid.Children.Add(chart);
                }
                grid.Children.Add(chartGrid);

                var summary = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 10, 0, 0) };
                summary.Children.Add(StatBlock("利用率", _cpuNow));
                summary.Children.Add(StatBlock("", _cpuInfo));
                Grid.SetRow(summary, 1);
                grid.Children.Add(summary);
            }
            else
            {
                MiniChart chart = index == 1 ? _memChart : index == 2 ? _diskChart : index == 3 ? _netChart : _gpuChart;
                chart.Margin = new Thickness(2);
                chart.Max = index == 1 ? 100 : index == 4 ? 100 : 1;
                if (index == 2) chart.Line2Brush = Solid("#B08A5A");
                if (index == 3) chart.Line2Brush = Solid("#B08A5A");
                grid.Children.Add(chart);

                TextBlock infoRef = index == 1 ? _memInfo : index == 2 ? _diskInfo : index == 3 ? _netInfo : _gpuInfo;
                info.Margin = new Thickness(4, 10, 0, 0);
                grid.Children.Add(info);
                Grid.SetRow(info, 1);
            }

            if (index == 1) _memInfo.Text = "";
            if (index == 2) _diskInfo.Text = "";
            if (index == 3) _netInfo.Text = "";
            if (index == 4) _gpuInfo.Text = "";

            return grid;
        }

        private static FrameworkElement StatBlock(string label, TextBlock value)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 26, 0) };
            if (!string.IsNullOrEmpty(label))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = label,
                    FontFamily = new FontFamily("Inter"),
                    FontSize = 7.5,
                    Foreground = Solid("#8A8C80")
                });
            }
            value.FontFamily = new FontFamily("Cascadia Mono");
            value.FontSize = 13;
            value.Foreground = Solid("#1A1C18");
            sp.Children.Add(value);
            return sp;
        }

        private void SelectTab(int index)
        {
            _active = index;
            for (int i = 0; i < _tabs.Length; i++)
            {
                bool active = i == index;
                _tabs[i].Foreground = active ? Solid("#3D5A46") : Solid("#8A8C80");
                _tabs[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }

            if (_panels[index] != null) _contentHost.Content = _panels[index];
        }

        private void Refresh()
        {
            if (!IsVisible) return;

            // CPU 每核
            if (_coreCharts != null)
            {
                for (int i = 0; i < _coreCharts.Length && i < SystemMonitor.CpuCores.Length; i++)
                {
                    Push(_coreBufs[i], SystemMonitor.CpuCores[i]);
                    _coreCharts[i].InvalidateVisual();
                }
            }

            _cpuNow.Text = ((int)Math.Round(SystemMonitor.CpuPercent)).ToString("00") + "%  ";
            _cpuInfo.Text = Math.Round(SystemMonitor.CpuMhz).ToString("0") + "MHz  ·  基准 "
                            + SystemMonitor.CpuBaseMhz + "MHz  ·  "
                            + Environment.ProcessorCount + " 逻辑处理器  ·  运行 "
                            + TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"hh\:mm\:ss");

            Push(_memBuf, SystemMonitor.RamPercent);
            _memChart.Data = _memBuf;
            _memChart.InvalidateVisual();
            _memInfo.Text = SystemMonitor.RamUsedGb.ToString("0.0") + " / " + SystemMonitor.RamTotalGb.ToString("0.0")
                            + " GB    " + ((int)Math.Round(SystemMonitor.RamPercent)) + "%";

            Push(_diskR, SystemMonitor.DiskReadBps);
            Push(_diskW, SystemMonitor.DiskWriteBps);
            _diskChart.Data = _diskR;
            _diskChart.Data2 = _diskW;
            _diskChart.Max = NiceMax(_diskR, _diskW, 1024 * 1024);
            _diskChart.InvalidateVisual();
            _diskInfo.Text = "↓ 读 " + Fmt(SystemMonitor.DiskReadBps) + "   ↑ 写 " + Fmt(SystemMonitor.DiskWriteBps)
                             + "   活动 " + ((int)Math.Round(SystemMonitor.DiskPercent)) + "%";

            Push(_netD, SystemMonitor.NetDownBps);
            Push(_netU, SystemMonitor.NetUpBps);
            _netChart.Data = _netD;
            _netChart.Data2 = _netU;
            _netChart.Max = NiceMax(_netD, _netU, 1024 * 1024);
            _netChart.InvalidateVisual();
            _netInfo.Text = "下载 " + Fmt(SystemMonitor.NetDownBps) + "   上传 " + Fmt(SystemMonitor.NetUpBps);

            Push(_gpuBuf, SystemMonitor.Gpu0Percent);
            _gpuChart.Data = _gpuBuf;
            _gpuChart.Max = 100;
            _gpuChart.InvalidateVisual();
            _gpuInfo.Text = "GPU0 " + ((int)Math.Round(SystemMonitor.Gpu0Percent)) + "%   GPU1 "
                            + ((int)Math.Round(SystemMonitor.Gpu1Percent)) + "%   温度 "
                            + (GpuSensors.TempC > 0 ? Math.Round(GpuSensors.TempC) + "°" : "—")
                            + "   频率 " + (GpuSensors.CoreMhz > 0 ? (GpuSensors.CoreMhz / 1000).ToString("0.0") + "GHz" : "—");
        }

        private static void Push(double[] buf, double v)
        {
            Array.Copy(buf, 1, buf, 0, buf.Length - 1);
            buf[buf.Length - 1] = Math.Max(0, v);
        }

        private static double NiceMax(double[] a, double[] b, double floor)
        {
            double max = floor;
            for (int i = 0; i < a.Length; i++) if (a[i] > max) max = a[i];
            for (int i = 0; i < b.Length; i++) if (b[i] > max) max = b[i];
            return max * 1.15;
        }

        private static string Fmt(double bps)
        {
            double v = Math.Max(0, bps);
            if (v >= 1048576) return (v / 1048576).ToString("0.0") + " M/s";
            if (v >= 1024) return (v / 1024).ToString("0") + " K/s";
            return v.ToString("0") + " B/s";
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
