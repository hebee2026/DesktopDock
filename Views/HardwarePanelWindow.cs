using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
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
    /// 硬件详情：任务管理器「性能」页的紧凑版。左侧设备栏，右侧折线图 + 明细。
    /// 只列本机真实存在且能读到数据的设备：CPU / 内存 / 磁盘 / 以太网 / GPU。
    /// </summary>
    public sealed class HardwarePanelWindow : Window
    {
        private const int Samples = 60;

        private static HardwarePanelWindow _instance;

        private readonly TranslateTransform _slide = new TranslateTransform();
        private readonly DispatcherTimer _timer;

        private static readonly string[] ItemTitles = { "CPU", "内存", "磁盘", "以太网", "GPU" };
        private static readonly string[] EngineNames = { "3D", "Copy", "Compute", "Video" };

        private readonly Button[] _sideButtons = new Button[ItemTitles.Length];
        private readonly TextBlock[] _sideSubs = new TextBlock[ItemTitles.Length];
        private readonly Grid[] _pages = new Grid[ItemTitles.Length];
        private readonly ContentControl _host = new ContentControl();
        private int _active;

        private MiniChart[] _coreCharts;
        private double[][] _coreBufs;
        private readonly TextBlock _cpuNow = new TextBlock();
        private readonly TextBlock _cpuInfo = new TextBlock();

        private readonly MiniChart _memChart = new MiniChart();
        private readonly Border _memUsedBar = new Border();
        private readonly Border _memAvailBar = new Border();
        private Grid _memBar;
        private readonly double[] _memBuf = new double[Samples];
        private readonly TextBlock _memInfo = new TextBlock();

        private readonly MiniChart _diskActChart = new MiniChart();
        private readonly MiniChart _diskRateChart = new MiniChart();
        private readonly double[] _diskActBuf = new double[Samples];
        private readonly double[] _diskN = new double[Samples];
        private readonly double[] _diskW = new double[Samples];
        private readonly TextBlock _diskInfo = new TextBlock();

        private readonly MiniChart _netChart = new MiniChart();
        private readonly double[] _netD = new double[Samples];
        private readonly double[] _netU = new double[Samples];
        private readonly TextBlock _netInfo = new TextBlock();

        private readonly MiniChart _gpuChart = new MiniChart();
        private readonly double[] _gpuBuf = new double[Samples];
        private readonly Dictionary<string, MiniChart> _engineCharts = new Dictionary<string, MiniChart>();
        private readonly Dictionary<string, double[]> _engineBufs = new Dictionary<string, double[]>();
        private readonly TextBlock _gpuInfo = new TextBlock();

        private readonly string _diskLabel;
        private readonly string _netName;
        private readonly long _netSpeed;
        private readonly string _netIp;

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
            Width = 780;
            Height = 440;
            Left = Math.Max(20, (SystemParameters.WorkArea.Width - Width) / 2);
            Top = 96;

            (_diskLabel, _netName, _netSpeed, _netIp) = ProbeDevices();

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

            var root = new Grid { Margin = new Thickness(16, 10, 16, 10) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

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
                FontSize = 11.5,
                Foreground = Solid("#1A1C18"),
                VerticalAlignment = VerticalAlignment.Center
            });
            var close = new Button
            {
                Content = "×",
                Width = 22,
                Height = 22,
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

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var side = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            for (int i = 0; i < ItemTitles.Length; i++)
            {
                int index = i;
                var btn = new Button
                {
                    Height = 50,
                    Margin = new Thickness(0, 0, 0, 2),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0)
                };
                btn.Template = SideItemTemplate();

                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 6, 0) };
                stack.Children.Add(new TextBlock
                {
                    Text = ItemTitles[i],
                    FontFamily = new FontFamily("Noto Serif SC"),
                    FontSize = 10.5,
                    Foreground = Solid("#1A1C18")
                });
                var sub = new TextBlock
                {
                    Text = "--",
                    FontFamily = new FontFamily("Cascadia Mono"),
                    FontSize = 7.5,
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
                FontSize = 7,
                Foreground = Solid("#A6A89C"),
                Margin = new Thickness(0, 6, 0, 0)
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

        private static (string disk, string net, long speed, string ip) ProbeDevices()
        {
            string disk = "C:";
            try
            {
                var di = new DriveInfo("C:");
                disk = "C:  " + (di.TotalSize / 1073741824.0).ToString("0") + " GB  可用 "
                       + (di.AvailableFreeSpace / 1073741824.0).ToString("0") + " GB";
            }
            catch { }

            string net = "—";
            long speed = 0;
            string ip = "";
            try
            {
                NetworkInterface nic = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .OrderByDescending(n => n.Speed)
                    .FirstOrDefault();

                if (nic != null)
                {
                    net = nic.Name;
                    speed = nic.Speed;
                    UnicastIPAddressInformation v4 = nic.GetIPProperties().UnicastAddresses
                        .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                    if (v4 != null) ip = v4.Address.ToString();
                }
            }
            catch { }

            return (disk, net, speed, ip);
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

        private static TextBlock InfoBlock()
        {
            return new TextBlock
            {
                FontFamily = new FontFamily("Cascadia Mono"),
                FontSize = 9,
                Foreground = Solid("#6C6F64"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 8, 0, 0),
                LineHeight = 16
            };
        }

        private Grid BuildPage(int index)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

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
                    var chart = new MiniChart { Margin = new Thickness(1.5), Data = _coreBufs[i] };
                    _coreCharts[i] = chart;
                    chartGrid.Children.Add(chart);
                }
                grid.Children.Add(chartGrid);

                _cpuNow.FontFamily = new FontFamily("Cascadia Mono");
                _cpuNow.FontSize = 14;
                _cpuNow.Foreground = Solid("#1A1C18");
                _cpuInfo.Text = "";

                var detail = new Grid();
                detail.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                detail.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                detail.Children.Add(new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "利用率",
                            FontFamily = new FontFamily("Inter"),
                            FontSize = 7,
                            Foreground = Solid("#8A8C80")
                        },
                        _cpuNow
                    },
                    Margin = new Thickness(2, 8, 18, 0)
                });

                _cpuInfo.FontFamily = new FontFamily("Cascadia Mono");
                _cpuInfo.FontSize = 9;
                _cpuInfo.Foreground = Solid("#6C6F64");
                _cpuInfo.Margin = new Thickness(0, 8, 0, 0);
                _cpuInfo.LineHeight = 15;
                Grid.SetColumn(_cpuInfo, 1);
                detail.Children.Add(_cpuInfo);

                Grid.SetRow(detail, 1);
                grid.Children.Add(detail);
            }
            else if (index == 1)
            {
                var stack = new StackPanel();
                _memChart.Margin = new Thickness(2);
                _memChart.Max = 100;
                _memChart.Height = 140;
                stack.Children.Add(_memChart);

                var bar = new Border
                {
                    Height = 16,
                    Margin = new Thickness(2, 8, 2, 0),
                    Background = Solid("#EDEAE0"),
                    BorderBrush = Solid("#DAD6C9"),
                    BorderThickness = new Thickness(1)
                };
                var barGrid = new Grid();
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                _memUsedBar.Background = Solid("#9CBBD6");
                _memUsedBar.HorizontalAlignment = HorizontalAlignment.Stretch;
                _memAvailBar.Background = Solid("#C9D8E4");
                _memAvailBar.HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetColumn(_memAvailBar, 1);
                barGrid.Children.Add(_memUsedBar);
                barGrid.Children.Add(_memAvailBar);
                _memBar = barGrid;
                bar.Child = barGrid;
                stack.Children.Add(bar);

                _memInfo.Text = "";
                stack.Children.Add(_memInfo);
                grid.Children.Add(stack);
            }
            else if (index == 2)
            {
                var stack = new StackPanel();
                stack.Children.Add(Caption("活动时间"));
                _diskActChart.Margin = new Thickness(2, 2, 2, 0);
                _diskActChart.Max = 100;
                _diskActChart.Height = 100;
                stack.Children.Add(_diskActChart);

                stack.Children.Add(Caption("磁盘传输速率"));
                _diskRateChart.Margin = new Thickness(2, 2, 2, 0);
                _diskRateChart.Height = 80;
                _diskRateChart.Line2Brush = Solid("#B08A5A");
                stack.Children.Add(_diskRateChart);

                _diskInfo.Text = "";
                stack.Children.Add(_diskInfo);
                grid.Children.Add(stack);
            }
            else if (index == 3)
            {
                var stack = new StackPanel();
                _netChart.Margin = new Thickness(2);
                _netChart.Height = 180;
                _netChart.Line2Brush = Solid("#B08A5A");
                stack.Children.Add(_netChart);

                _netInfo.Text = "";
                stack.Children.Add(_netInfo);
                grid.Children.Add(stack);
            }
            else
            {
                var stack = new StackPanel();
                stack.Children.Add(Caption("总占用"));
                _gpuChart.Margin = new Thickness(2, 2, 2, 0);
                _gpuChart.Max = 100;
                _gpuChart.Height = 70;
                stack.Children.Add(_gpuChart);

                var engineGrid = new UniformGrid { Columns = 2, Rows = 2, Margin = new Thickness(0, 6, 0, 0) };
                foreach (string eng in EngineNames)
                {
                    var cell = new StackPanel { Margin = new Thickness(1.5) };
                    cell.Children.Add(Caption(eng));
                    var ec = new MiniChart { Max = 100, Height = 58 };
                    cell.Children.Add(ec);
                    _engineCharts[eng] = ec;
                    _engineBufs[eng] = new double[Samples];
                    engineGrid.Children.Add(cell);
                }
                stack.Children.Add(engineGrid);

                _gpuInfo.Text = "";
                stack.Children.Add(_gpuInfo);
                grid.Children.Add(stack);
            }

            return grid;
        }

        private static TextBlock Caption(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Inter"),
                FontSize = 7.5,
                Foreground = Solid("#8A8C80"),
                Margin = new Thickness(2, 0, 0, 2)
            };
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

            _cpuNow.Text = ((int)Math.Round(SystemMonitor.CpuPercent)).ToString("00") + "%";
            _cpuInfo.Text = "速度 " + Math.Round(SystemMonitor.CpuMhz) + "MHz    基准 " + SystemMonitor.CpuBaseMhz
                            + "MHz\n逻辑处理器 " + Environment.ProcessorCount + "    运行 "
                            + TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"hh\:mm\:ss");

            Push(_memBuf, SystemMonitor.RamPercent);
            _memChart.Data = _memBuf;
            _memChart.InvalidateVisual();
            _memUsedBar.Width = double.NaN;
            if (_memBar != null && _memBar.ColumnDefinitions.Count == 2)
            {
                double pct = Math.Max(0.1, Math.Min(99.9, SystemMonitor.RamPercent));
                _memBar.ColumnDefinitions[0].Width = new GridLength(pct, GridUnitType.Star);
                _memBar.ColumnDefinitions[1].Width = new GridLength(100 - pct, GridUnitType.Star);
            }
            _memInfo.Text = "使用中 " + SystemMonitor.RamUsedGb.ToString("0.0") + " GB    可用 "
                            + SystemMonitor.RamAvailGb.ToString("0.0") + " GB\n已提交 "
                            + SystemMonitor.RamCommittedGb.ToString("0.0") + " GB    使用率 "
                            + ((int)Math.Round(SystemMonitor.RamPercent)) + "%";

            Push(_diskActBuf, SystemMonitor.DiskPercent);
            _diskActChart.Data = _diskActBuf;
            _diskActChart.InvalidateVisual();

            Push(_diskN, SystemMonitor.DiskReadBps);
            Push(_diskW, SystemMonitor.DiskWriteBps);
            _diskRateChart.Data = _diskN;
            _diskRateChart.Data2 = _diskW;
            _diskRateChart.Max = NiceMax(_diskN, _diskW, 1024 * 1024);
            _diskRateChart.InvalidateVisual();

            _diskInfo.Text = _diskLabel + "\n读取 " + Fmt(SystemMonitor.DiskReadBps) + "    写入 "
                             + Fmt(SystemMonitor.DiskWriteBps) + "    活动 "
                             + ((int)Math.Round(SystemMonitor.DiskPercent)) + "%";

            Push(_netD, SystemMonitor.NetDownBps);
            Push(_netU, SystemMonitor.NetUpBps);
            _netChart.Data = _netD;
            _netChart.Data2 = _netU;
            _netChart.Max = NiceMax(_netD, _netU, 1024 * 1024);
            _netChart.InvalidateVisual();
            _netInfo.Text = _netName + (_netSpeed > 0 ? "    " + (_netSpeed / 1_000_000) + " Mbps" : "")
                             + (_netIp.Length > 0 ? "    " + _netIp : "")
                             + "\n下载 " + Fmt(SystemMonitor.NetDownBps) + "    上传 " + Fmt(SystemMonitor.NetUpBps);

            Push(_gpuBuf, SystemMonitor.Gpu0Percent);
            _gpuChart.Data = _gpuBuf;
            _gpuChart.InvalidateVisual();

            foreach (var kv in _engineCharts)
            {
                Push(_engineBufs[kv.Key], SystemMonitor.EnginePercent(SystemMonitor.Gpu0Luid, kv.Key));
                kv.Value.Data = _engineBufs[kv.Key];
                kv.Value.InvalidateVisual();
            }

            GpuSensors.AdapterInfo gpu = GpuSensors.Adapters.FirstOrDefault(a => a.Discrete);
            _gpuInfo.Text = (gpu?.Name ?? "GPU") + "    利用率 " + ((int)Math.Round(SystemMonitor.Gpu0Percent)) + "%"
                            + "    温度 " + (gpu != null && gpu.TempC > 0 ? Math.Round(gpu.TempC) + "°" : "—")
                            + "    频率 " + (gpu != null && gpu.CoreMhz > 0 ? Math.Round(gpu.CoreMhz) + "MHz" : "—")
                            + "\n专用显存 " + (SystemMonitor.VramUsedMb / 1024).ToString("0.0") + " / "
                            + (SystemMonitor.VramTotalMb / 1024).ToString("0.0") + " GB";

            _sideSubs[0].Text = ((int)Math.Round(SystemMonitor.CpuPercent)) + "%  " + Math.Round(SystemMonitor.CpuMhz) + "MHz";
            _sideSubs[1].Text = SystemMonitor.RamUsedGb.ToString("0.0") + "/" + SystemMonitor.RamTotalGb.ToString("0.0")
                                + "G  " + ((int)Math.Round(SystemMonitor.RamPercent)) + "%";
            _sideSubs[2].Text = ((int)Math.Round(SystemMonitor.DiskPercent)) + "%";
            _sideSubs[3].Text = "↓" + Fmt(SystemMonitor.NetDownBps) + " ↑" + Fmt(SystemMonitor.NetUpBps);
            _sideSubs[4].Text = (gpu != null ? Trim(gpu.Name) : "—");
        }

        private static string Trim(string name)
        {
            if (string.IsNullOrEmpty(name)) return "—";
            return name.Length > 24 ? name.Substring(0, 24) + "…" : name;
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
