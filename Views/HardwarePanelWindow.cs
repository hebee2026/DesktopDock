using System;
using System.Collections.Generic;
using System.Linq;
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
    /// 硬件详情：任务管理器「性能」页的样子——左侧设备栏，右侧 60 秒折线图。
    /// CPU 24 格；内存/磁盘/以太网各一张；GPU 0/1 带 3D/Copy/Compute/Video 分引擎；NPU 只列信息。
    /// 1Hz 刷新，不做 60fps 动画。
    /// </summary>
    public sealed class HardwarePanelWindow : Window
    {
        private const int Samples = 60;

        private static HardwarePanelWindow _instance;

        private readonly TranslateTransform _slide = new TranslateTransform();
        private readonly DispatcherTimer _timer;

        private static readonly string[] ItemTitles = { "CPU", "内存", "磁盘", "以太网", "NPU", "GPU 0", "GPU 1" };
        private static readonly string[] EngineNames = { "3D", "Copy", "Compute", "Video" };

        private readonly Button[] _sideButtons = new Button[ItemTitles.Length];
        private readonly TextBlock[] _sideSubs = new TextBlock[ItemTitles.Length];
        private readonly Grid[] _pages = new Grid[ItemTitles.Length];
        private readonly ContentControl _host = new ContentControl();
        private int _active;

        // CPU
        private MiniChart[] _coreCharts;
        private double[][] _coreBufs;
        private readonly TextBlock _cpuNow = new TextBlock();
        private readonly TextBlock _cpuInfo = new TextBlock();

        // 内存 / 磁盘 / 以太网
        private readonly MiniChart _memChart = new MiniChart();
        private readonly MiniChart _diskChart = new MiniChart();
        private readonly MiniChart _netChart = new MiniChart();
        private readonly double[] _memBuf = new double[Samples];
        private readonly double[] _diskN = new double[Samples];
        private readonly double[] _diskW = new double[Samples];
        private readonly double[] _netD = new double[Samples];
        private readonly double[] _netU = new double[Samples];
        private readonly TextBlock _memInfo = new TextBlock();
        private readonly TextBlock _diskInfo = new TextBlock();
        private readonly TextBlock _netInfo = new TextBlock();

        // GPU 0 / GPU 1
        private sealed class GpuPage
        {
            public string Luid;
            public MiniChart Adapter;
            public double[] AdapterBuf;
            public Dictionary<string, MiniChart> EngineCharts = new Dictionary<string, MiniChart>();
            public Dictionary<string, double[]> EngineBufs = new Dictionary<string, double[]>();
            public TextBlock Info;
        }

        private readonly GpuPage[] _gpuPages = new GpuPage[2];

        private readonly TextBlock _npuInfo = new TextBlock();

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
            Width = 900;
            Height = 620;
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

            var root = new Grid { Margin = new Thickness(18, 12, 18, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 标题
            var head = new Grid { Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent };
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
            root.Children.Add(head);

            // 左侧设备栏 + 右侧内容
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(216) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var side = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
            for (int i = 0; i < ItemTitles.Length; i++)
            {
                int index = i;
                var btn = new Button
                {
                    Height = 54,
                    Margin = new Thickness(0, 0, 0, 2),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0)
                };
                btn.Template = SideItemTemplate();

                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) };
                stack.Children.Add(new TextBlock
                {
                    Text = ItemTitles[i],
                    FontFamily = new FontFamily("Noto Serif SC"),
                    FontSize = 11,
                    Foreground = Solid("#1A1C18")
                });
                var sub = new TextBlock
                {
                    Text = "--",
                    FontFamily = new FontFamily("Cascadia Mono"),
                    FontSize = 8,
                    Foreground = Solid("#8A8C80"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                stack.Children.Add(sub);
                _sideSubs[i] = sub;
                btn.Content = stack;

                btn.Click += (s, e) => SelectItem(index);
                _sideButtons[i] = btn;
                side.Children.Add(btn);
            }
            body.Children.Add(side);

            for (int i = 0; i < ItemTitles.Length; i++) _pages[i] = BuildPage(i);
            _host.Content = _pages[0];
            Grid.SetColumn(_host, 1);
            body.Children.Add(_host);

            Grid.SetRow(body, 1);
            root.Children.Add(body);

            var hint = new TextBlock
            {
                Text = "1 秒刷新 · 60 秒窗口 · 点品牌方块 / ESC / × 关闭",
                FontFamily = new FontFamily("Inter"),
                FontSize = 7.5,
                Foreground = Solid("#A6A89C"),
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(hint, 2);
            root.Children.Add(hint);

            border.Child = root;
            Content = border;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => Refresh();

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { HideAnimated(); e.Handled = true; }
            };

            SelectItem(0);
        }

        private static ControlTemplate SideItemTemplate()
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border), "bd");
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            border.SetValue(Border.PaddingProperty, new Thickness(0));

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            template.VisualTree = border;
            return template;
        }

        private Grid BuildPage(int index)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock info = index switch
            {
                0 => _cpuInfo,
                1 => _memInfo,
                2 => _diskInfo,
                3 => _netInfo,
                4 => _npuInfo,
                _ => new TextBlock()
            };
            info.FontFamily = new FontFamily("Cascadia Mono");
            info.FontSize = 9.5;
            info.Foreground = Solid("#6C6F64");
            info.TextWrapping = TextWrapping.Wrap;
            info.Margin = new Thickness(2, 10, 0, 0);
            info.Text = "";

            if (index == 0)
            {
                int count = Environment.ProcessorCount;
                int cols = 6;
                int rows = (count + cols - 1) / cols;

                var chartGrid = new UniformGrid { Columns = cols, Rows = rows };
                _coreCharts = new MiniChart[count];
                _coreBufs = new double[count][];
                for (int i = 0; i < count; i++)
                {
                    _coreBufs[i] = new double[Samples];
                    var chart = new MiniChart { Margin = new Thickness(2), Data = _coreBufs[i] };
                    _coreCharts[i] = chart;
                    chartGrid.Children.Add(chart);
                }
                grid.Children.Add(chartGrid);

                var summary = new StackPanel { Orientation = Orientation.Horizontal };
                summary.Children.Add(StatBlock("利用率", _cpuNow));
                summary.Children.Add(StatBlock("", info));
                Grid.SetRow(summary, 1);
                grid.Children.Add(summary);
            }
            else if (index >= 1 && index <= 3)
            {
                MiniChart chart = index == 1 ? _memChart : index == 2 ? _diskChart : _netChart;
                chart.Margin = new Thickness(2);
                if (index != 1) chart.Line2Brush = Solid("#B08A5A");
                chart.Max = 100;
                grid.Children.Add(chart);

                Grid.SetRow(info, 1);
                grid.Children.Add(info);
            }
            else if (index == 4)
            {
                var panel = new StackPanel { Margin = new Thickness(4, 10, 0, 0) };
                panel.Children.Add(new TextBlock
                {
                    Text = "NPU",
                    FontFamily = new FontFamily("Noto Serif SC"),
                    FontSize = 15,
                    Foreground = Solid("#1A1C18"),
                    Margin = new Thickness(0, 0, 0, 10)
                });
                panel.Children.Add(new TextBlock
                {
                    Text = "Windows 没有把 NPU 利用率暴露成 PDH 计数器；任务管理器读的是 Intel 驱动的私有接口。"
                           + "这里不画曲线，也不填假数据。",
                    FontFamily = new FontFamily("Inter"),
                    FontSize = 10,
                    Foreground = Solid("#6C6F64"),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 520
                });
                grid.Children.Add(panel);
            }
            else
            {
                // GPU 页：总占用 + 四个引擎
                var outer = new Grid();
                outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(120) });
                outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

                var top = new StackPanel();
                top.Children.Add(new TextBlock
                {
                    Text = "总占用",
                    FontFamily = new FontFamily("Inter"),
                    FontSize = 8,
                    Foreground = Solid("#8A8C80"),
                    Margin = new Thickness(2, 0, 0, 2)
                });
                var adapterChart = new MiniChart { Margin = new Thickness(2), Max = 100, Height = 88, Data = new double[Samples] };
                top.Children.Add(adapterChart);
                outer.Children.Add(top);

                var engineGrid = new UniformGrid { Columns = 2, Rows = 2, Margin = new Thickness(0, 6, 0, 0) };
                var page = new GpuPage
                {
                    Luid = "",
                    Adapter = adapterChart,
                    AdapterBuf = new double[Samples],
                    Info = info
                };

                foreach (string eng in EngineNames)
                {
                    var cell = new StackPanel { Margin = new Thickness(2) };
                    cell.Children.Add(new TextBlock
                    {
                        Text = eng,
                        FontFamily = new FontFamily("Inter"),
                        FontSize = 8,
                        Foreground = Solid("#8A8C80"),
                        Margin = new Thickness(2, 0, 0, 2)
                    });
                    var ec = new MiniChart { Max = 100, Height = 96, Data = new double[Samples] };
                    cell.Children.Add(ec);
                    page.EngineCharts[eng] = ec;
                    page.EngineBufs[eng] = new double[Samples];
                    engineGrid.Children.Add(cell);
                }

                Grid.SetRow(engineGrid, 1);
                outer.Children.Add(engineGrid);
                grid.Children.Add(outer);

                Grid.SetRow(info, 1);
                grid.Children.Add(info);

                _gpuPages[index - 5] = page;
            }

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

        private void SelectItem(int index)
        {
            _active = index;
            for (int i = 0; i < _sideButtons.Length; i++)
            {
                bool active = i == index;
                _sideButtons[i].Background = active ? Solid("#103D5A46") : Brushes.Transparent;
                _sideSubs[i].Foreground = active ? Solid("#3D5A46") : Solid("#8A8C80");
            }

            if (_pages[index] != null) _host.Content = _pages[index];
        }

        private void Refresh()
        {
            if (!IsVisible) return;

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
                            + SystemMonitor.CpuBaseMhz + "MHz  ·  " + Environment.ProcessorCount
                            + " 逻辑处理器  ·  运行 "
                            + TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"hh\:mm\:ss");

            Push(_memBuf, SystemMonitor.RamPercent);
            _memChart.Data = _memBuf;
            _memChart.InvalidateVisual();
            _memInfo.Text = SystemMonitor.RamUsedGb.ToString("0.0") + " / " + SystemMonitor.RamTotalGb.ToString("0.0")
                            + " GB    " + ((int)Math.Round(SystemMonitor.RamPercent)) + "%";

            Push(_diskN, SystemMonitor.DiskReadBps);
            Push(_diskW, SystemMonitor.DiskWriteBps);
            _diskChart.Data = _diskN;
            _diskChart.Data2 = _diskW;
            _diskChart.Max = NiceMax(_diskN, _diskW, 1024 * 1024);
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

            for (int i = 0; i < 2; i++)
            {
                GpuPage page = _gpuPages[i];
                if (page == null) continue;

                page.Luid = i == 0 ? SystemMonitor.Gpu0Luid : SystemMonitor.Gpu1Luid;
                double pct = i == 0 ? SystemMonitor.Gpu0Percent : SystemMonitor.Gpu1Percent;
                Push(page.AdapterBuf, pct);
                page.Adapter.Data = page.AdapterBuf;
                page.Adapter.InvalidateVisual();

                foreach (var kv in page.EngineCharts)
                {
                    Push(page.EngineBufs[kv.Key], SystemMonitor.EnginePercent(page.Luid, kv.Key));
                    kv.Value.InvalidateVisual();
                }

                GpuSensors.AdapterInfo adapter = GpuSensors.Adapters
                    .FirstOrDefault(a => (i == 0) == a.Discrete);

                page.Info.Text = (adapter?.Name ?? "GPU " + i) + "   利用率 " + ((int)Math.Round(pct)) + "%"
                                 + "   温度 " + (adapter != null && adapter.TempC > 0 ? Math.Round(adapter.TempC) + "°" : "—")
                                 + "   频率 " + (adapter != null && adapter.CoreMhz > 0
                                     ? Math.Round(adapter.CoreMhz) + "MHz"
                                     : "—");
            }

            // 侧栏副行
            _sideSubs[0].Text = ((int)Math.Round(SystemMonitor.CpuPercent)) + "%  "
                                + Math.Round(SystemMonitor.CpuMhz) + "MHz";
            _sideSubs[1].Text = SystemMonitor.RamUsedGb.ToString("0.0") + "/"
                                + SystemMonitor.RamTotalGb.ToString("0.0") + "G  "
                                + ((int)Math.Round(SystemMonitor.RamPercent)) + "%";
            _sideSubs[2].Text = ((int)Math.Round(SystemMonitor.DiskPercent)) + "%";
            _sideSubs[3].Text = "↓" + Fmt(SystemMonitor.NetDownBps) + " ↑" + Fmt(SystemMonitor.NetUpBps);
            _sideSubs[4].Text = "无公开计数器";

            GpuSensors.AdapterInfo dis = GpuSensors.Adapters.FirstOrDefault(a => a.Discrete);
            GpuSensors.AdapterInfo ig = GpuSensors.Adapters.FirstOrDefault(a => !a.Discrete);
            _sideSubs[5].Text = dis != null ? Trim(dis.Name) : "—";
            _sideSubs[6].Text = ig != null ? Trim(ig.Name) : "—";
        }

        private static string Trim(string name)
        {
            if (string.IsNullOrEmpty(name)) return "—";
            return name.Length > 26 ? name.Substring(0, 26) + "…" : name;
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
