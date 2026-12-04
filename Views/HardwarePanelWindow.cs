using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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
    /// 硬件详情：任务管理器「性能」页的紧凑版。左侧设备栏，右侧大数字 + 折线图 + 明细。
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

        // 每页的大数字与右上角
        private readonly TextBlock[] _bigValues = new TextBlock[ItemTitles.Length];
        private readonly TextBlock[] _bigCaptions = new TextBlock[ItemTitles.Length];
        private readonly TextBlock[] _bigRight = new TextBlock[ItemTitles.Length];

        private MiniChart[] _coreCharts;
        private double[][] _coreBufs;
        private readonly TextBlock _cpuSpeed = new TextBlock();
        private readonly TextBlock _cpuBase = new TextBlock();
        private readonly TextBlock _cpuCores = new TextBlock();
        private readonly TextBlock _cpuUptime = new TextBlock();

        private readonly MiniChart _memChart = new MiniChart();
        private readonly Border _memUsedBar = new Border();
        private readonly Border _memAvailBar = new Border();
        private Grid _memBar;
        private readonly double[] _memBuf = new double[Samples];
        private readonly TextBlock _memUsed = new TextBlock();
        private readonly TextBlock _memAvail = new TextBlock();
        private readonly TextBlock _memCommitted = new TextBlock();
        private readonly TextBlock _memSpeed = new TextBlock();
        private readonly TextBlock _memSlots = new TextBlock();

        private readonly MiniChart _diskActChart = new MiniChart();
        private readonly MiniChart _diskRateChart = new MiniChart();
        private readonly double[] _diskActBuf = new double[Samples];
        private readonly double[] _diskN = new double[Samples];
        private readonly double[] _diskW = new double[Samples];
        private readonly TextBlock _diskTotal = new TextBlock();
        private readonly TextBlock _diskFree = new TextBlock();
        private readonly TextBlock _diskRead = new TextBlock();
        private readonly TextBlock _diskWrite = new TextBlock();
        private readonly TextBlock _diskRateScale = new TextBlock();

        private readonly MiniChart _netChart = new MiniChart();
        private readonly double[] _netD = new double[Samples];
        private readonly double[] _netU = new double[Samples];
        private readonly TextBlock _netAdapter = new TextBlock();
        private readonly TextBlock _netLink = new TextBlock();
        private readonly TextBlock _netIp = new TextBlock();
        private readonly TextBlock _netUp = new TextBlock();
        private readonly TextBlock _netDown = new TextBlock();

        private readonly MiniChart _gpuChart = new MiniChart();
        private readonly double[] _gpuBuf = new double[Samples];
        private readonly Dictionary<string, MiniChart> _engineCharts = new Dictionary<string, MiniChart>();
        private readonly Dictionary<string, double[]> _engineBufs = new Dictionary<string, double[]>();
        private readonly Dictionary<string, TextBlock> _engineValues = new Dictionary<string, TextBlock>();
        private readonly MiniChart _vramChart = new MiniChart();
        private readonly MiniChart _sharedChart = new MiniChart();
        private readonly TextBlock _vramValueText = new TextBlock();
        private readonly TextBlock _sharedValueText = new TextBlock();
        private readonly double[] _vramBuf = new double[Samples];
        private readonly double[] _sharedBuf = new double[Samples];
        private readonly TextBlock _gpuTemp = new TextBlock();
        private readonly TextBlock _gpuClock = new TextBlock();
        private readonly TextBlock _gpuVram = new TextBlock();
        private readonly TextBlock _gpuShared = new TextBlock();
        private readonly TextBlock _gpuDriver = new TextBlock();

        private readonly double _diskTotalGb;
        private readonly double _diskFreeGb;
        private readonly string _netName;
        private readonly long _netSpeed;
        private readonly string _netIpText;

        /// <summary>如果面板开着就收起来（切到收纳盒浏览时用）</summary>
        public static void CloseIfOpen()
        {
            if (_instance != null && _instance.IsVisible) _instance.HideAnimated();
        }

        /// <summary>从顶带指标格打开，并直接切到对应页（0 CPU / 1 内存 / 4 GPU）</summary>
        public static void ShowPage(int index)
        {
            if (_instance == null) _instance = new HardwarePanelWindow();

            if (!_instance.IsVisible)
            {
                _instance.Refresh();
                _instance.Show();
                TopmostFix.Apply(_instance);
                _instance.Activate();
                _instance.AnimateIn();
                _instance._timer.Start();
            }

            _instance.SelectItem(Math.Max(0, Math.Min(ItemTitles.Length - 1, index)));
            _instance.Refresh();
        }
        public static void Toggle()
        {
            if (_instance == null) _instance = new HardwarePanelWindow();

            if (_instance.IsVisible) { _instance.HideAnimated(); return; }

            WmiInfo.EnsureLoaded();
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
            Height = 540;
            Left = Math.Max(20, (SystemParameters.WorkArea.Width - Width) / 2);
            Top = 96;

            (_diskTotalGb, _diskFreeGb, _netName, _netSpeed, _netIpText) = ProbeDevices();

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
            TextElement.SetFontWeight(root, FontWeights.Medium);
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
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 14,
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
                    FontFamily = new FontFamily("HarmonyOS Sans SC"),
                    FontSize = 11,
                    Foreground = Solid("#1A1C18")
                });
                var sub = new TextBlock
                {
                    Text = "--",
                    FontFamily = new FontFamily("HarmonyOS Sans SC"),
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
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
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

        private static bool IsVirtualAdapter(NetworkInterface nic)
        {
            string text = ((nic.Name ?? "") + " " + (nic.Description ?? "")).ToLowerInvariant();
            string[] blocked =
            {
                "vethernet", "virtual", "hyper-v", "hyperv", "loopback", "teredo",
                "bluetooth", "vpn", "tap-", "tun", "tailscale", "zerotier", "wireguard", "openvpn",
                "wintun", "hamachi", "vmware", "virtualbox", "pseudo"
            };

            if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) return true;

            foreach (string b in blocked)
                if (text.Contains(b)) return true;

            // 169.254 / APIPA 也跳过
            try
            {
                var v4 = nic.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (v4 != null && v4.Address.ToString().StartsWith("169.254.")) return true;
            }
            catch { }

            return false;
        }

        private static (double totalGb, double freeGb, string net, long speed, string ip) ProbeDevices()
        {
            double totalGb = 0, freeGb = 0;
            try
            {
                var di = new DriveInfo("C:");
                totalGb = di.TotalSize / 1073741824.0;
                freeGb = di.AvailableFreeSpace / 1073741824.0;
            }
            catch { }

            string net = "—";
            long speed = 0;
            string ip = "";
            try
            {
                NetworkInterface nic = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                !IsVirtualAdapter(n))
                    .Where(n => n.GetIPProperties().GatewayAddresses.Any(g =>
                                g.Address != null && !g.Address.Equals(System.Net.IPAddress.Any)))
                    .OrderByDescending(n => n.Speed)
                    .FirstOrDefault();

                if (nic == null)
                {
                    nic = NetworkInterface.GetAllNetworkInterfaces()
                        .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                    n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                    !IsVirtualAdapter(n))
                        .OrderByDescending(n => n.Speed)
                        .FirstOrDefault();
                }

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

            return (totalGb, freeGb, net, speed, ip);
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

        private static TextBlock ValueText()
        {
            return new TextBlock
            {
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 10.5,
                Foreground = Solid("#1A1C18"),
                Margin = new Thickness(0, 1, 0, 0)
            };
        }

        private static TextBlock SmallCaption(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 7,
                Foreground = Solid("#8A8C80")
            };
        }

        private static void AddPair(WrapPanel host, string label, TextBlock value)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 20, 6) };
            sp.Children.Add(SmallCaption(label));
            sp.Children.Add(value);
            host.Children.Add(sp);
        }

        private static WrapPanel DetailRow()
        {
            return new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 0) };
        }

        private TextBlock BigValue(int index, string caption)
        {
            var value = new TextBlock
            {
                Text = "--",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 26,
                FontWeight = FontWeights.Medium,
                Foreground = Solid("#1A1C18")
            };
            _bigValues[index] = value;

            _bigCaptions[index] = new TextBlock
            {
                Text = caption,
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 7,
                Foreground = Solid("#8A8C80")
            };

            _bigRight[index] = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 8.5,
                Foreground = Solid("#6C6F64"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom
            };

            return value;
        }

        private static Grid CaptionHeader(string caption, TextBlock value)
        {
            var grid = new Grid { Margin = new Thickness(2, 0, 2, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(SmallCaption(caption));
            value.FontFamily = new FontFamily("HarmonyOS Sans SC");
            value.FontSize = 8;
            value.Foreground = Solid("#3D5A46");
            value.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
            return grid;
        }

        private Grid BuildPage(int index)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 页头：大数字 + 说明 + 右上角
            var header = new Grid { Margin = new Thickness(2, 0, 0, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock big = BigValue(index, ItemTitles[index]);
            var bigStack = new StackPanel();
            bigStack.Children.Add(_bigCaptions[index]);
            bigStack.Children.Add(big);
            header.Children.Add(bigStack);

            Grid.SetColumn(_bigRight[index], 1);
            header.Children.Add(_bigRight[index]);
            grid.Children.Add(header);

            var content = new Grid();
            var details = DetailRow();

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
                content.Children.Add(chartGrid);

                AddPair(details, "速度", _cpuSpeed);
                AddPair(details, "基准", _cpuBase);
                AddPair(details, "逻辑处理器", _cpuCores);
                AddPair(details, "运行", _cpuUptime);
            }
            else if (index == 1)
            {
                var stack = new StackPanel();
                _memChart.Height = 300;
                _memChart.Max = 100;
                stack.Children.Add(_memChart);

                var bar = new Border
                {
                    Height = 14,
                    Margin = new Thickness(2, 6, 2, 0),
                    Background = Solid("#EDEAE0"),
                    BorderBrush = Solid("#DAD6C9"),
                    BorderThickness = new Thickness(1)
                };
                var barGrid = new Grid();
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                _memUsedBar.Background = Solid("#9CBBD6");
                _memAvailBar.Background = Solid("#C9D8E4");
                Grid.SetColumn(_memAvailBar, 1);
                barGrid.Children.Add(_memUsedBar);
                barGrid.Children.Add(_memAvailBar);
                _memBar = barGrid;
                bar.Child = barGrid;
                stack.Children.Add(bar);
                content.Children.Add(stack);

                AddPair(details, "使用中", _memUsed);
                AddPair(details, "可用", _memAvail);
                AddPair(details, "已提交", _memCommitted);
                AddPair(details, "速度", _memSpeed);
                AddPair(details, "插槽", _memSlots);
            }
            else if (index == 2)
            {
                var stack = new StackPanel();
                stack.Children.Add(SmallCaption("活动时间"));
                _diskActChart.Height = 190;
                _diskActChart.Max = 100;
                _diskActChart.Margin = new Thickness(2, 2, 2, 0);
                stack.Children.Add(_diskActChart);

                var rateHead = new Grid { Margin = new Thickness(2, 4, 2, 2) };
                rateHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rateHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rateHead.Children.Add(SmallCaption("磁盘传输速率"));
                _diskRateScale.FontFamily = new FontFamily("HarmonyOS Sans SC");
                _diskRateScale.FontSize = 8;
                _diskRateScale.Foreground = Solid("#8A8C80");
                Grid.SetColumn(_diskRateScale, 1);
                rateHead.Children.Add(_diskRateScale);
                stack.Children.Add(rateHead);
                _diskRateChart.Height = 140;
                _diskRateChart.AxisFormat = v => Fmt(v);
                _diskRateChart.Margin = new Thickness(2, 2, 2, 0);
                stack.Children.Add(_diskRateChart);
                content.Children.Add(stack);

                AddPair(details, "容量", _diskTotal);
                AddPair(details, "可用", _diskFree);
                AddPair(details, "读取", _diskRead);
                AddPair(details, "写入", _diskWrite);
            }
            else if (index == 3)
            {
                _netChart.Height = 360;
                _netChart.AxisFormat = v => Fmt(v);
                content.Children.Add(_netChart);

                AddPair(details, "适配器", _netAdapter);
                AddPair(details, "链接", _netLink);
                AddPair(details, "IPv4", _netIp);
                AddPair(details, "下载", _netDown);
                AddPair(details, "上传", _netUp);
            }
            else
            {
                var stack = new StackPanel();
                _gpuChart.Height = 86;
                _gpuChart.Max = 100;
                stack.Children.Add(_gpuChart);

                var engineGrid = new UniformGrid { Columns = 2, Rows = 2, Margin = new Thickness(0, 4, 0, 0) };
                foreach (string eng in EngineNames)
                {
                    var cell = new StackPanel { Margin = new Thickness(1.5) };
                    var engValue = new TextBlock();
                    cell.Children.Add(CaptionHeader(eng, engValue));
                    _engineValues[eng] = engValue;
                    var ec = new MiniChart { Max = 100, Height = 66 };
                    cell.Children.Add(ec);
                    _engineCharts[eng] = ec;
                    _engineBufs[eng] = new double[Samples];
                    engineGrid.Children.Add(cell);
                }
                stack.Children.Add(engineGrid);

                var vramGrid = new UniformGrid { Columns = 2, Rows = 1, Margin = new Thickness(0, 4, 0, 0) };
                var vramCell = new StackPanel { Margin = new Thickness(1.5) };
                vramCell.Children.Add(CaptionHeader("专用显存", _vramValueText));
                _vramChart.Height = 44;
                _vramChart.AxisFormat = v => (v / 1024).ToString("0.0") + "G";
                vramCell.Children.Add(_vramChart);
                vramGrid.Children.Add(vramCell);

                var sharedCell = new StackPanel { Margin = new Thickness(1.5) };
                sharedCell.Children.Add(CaptionHeader("共享显存", _sharedValueText));
                _sharedChart.Height = 44;
                _sharedChart.AxisFormat = v => (v / 1024).ToString("0.0") + "G";
                sharedCell.Children.Add(_sharedChart);
                vramGrid.Children.Add(sharedCell);
                stack.Children.Add(vramGrid);

                content.Children.Add(stack);

                AddPair(details, "温度", _gpuTemp);
                AddPair(details, "频率", _gpuClock);
                AddPair(details, "专用显存", _gpuVram);
                AddPair(details, "共享显存", _gpuShared);
                AddPair(details, "驱动", _gpuDriver);
            }

            if (index == 0)
            {
                Grid.SetRow(content, 1);
                grid.Children.Add(content);

                Grid.SetRow(details, 2);
                grid.Children.Add(details);
            }
            else
            {
                var stack = new StackPanel();
                stack.Children.Add(content);
                stack.Children.Add(details);
                Grid.SetRow(stack, 1);
                grid.Children.Add(stack);
            }

            return grid;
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

            RefreshCpu();
            RefreshMem();
            RefreshDisk();
            RefreshNet();
            RefreshGpu();

            _sideSubs[0].Text = ((int)Math.Round(SystemMonitor.CpuPercent)) + "%  " + Math.Round(SystemMonitor.CpuMhz) + "MHz";
            _sideSubs[1].Text = SystemMonitor.RamUsedGb.ToString("0.0") + "/" + SystemMonitor.RamTotalGb.ToString("0.0")
                                + "G  " + ((int)Math.Round(SystemMonitor.RamPercent)) + "%";
            _sideSubs[2].Text = ((int)Math.Round(SystemMonitor.DiskPercent)) + "%";
            _sideSubs[3].Text = "↓" + Fmt(SystemMonitor.NetDownBps) + " ↑" + Fmt(SystemMonitor.NetUpBps);
            _sideSubs[4].Text = (GpuSensors.Adapters.FirstOrDefault(a => a.Discrete)?.Name is string n ? Trim(n) : "—");
        }

        private void RefreshCpu()
        {
            for (int i = 0; i < _coreCharts.Length && i < SystemMonitor.CpuCores.Length; i++)
            {
                Push(_coreBufs[i], SystemMonitor.CpuCores[i]);
                _coreCharts[i].InvalidateVisual();
            }

            _bigValues[0].Text = ((int)Math.Round(SystemMonitor.CpuPercent)).ToString("00") + "%";
            _bigRight[0].Text = WmiInfo.CpuName;

            _cpuSpeed.Text = Math.Round(SystemMonitor.CpuMhz) + " MHz";
            _cpuBase.Text = SystemMonitor.CpuBaseMhz + " MHz";
            _cpuCores.Text = Environment.ProcessorCount + " 个";
            _cpuUptime.Text = TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"hh\:mm\:ss");
        }

        private void RefreshMem()
        {
            Push(_memBuf, SystemMonitor.RamPercent);
            _memChart.Data = _memBuf;
            _memChart.InvalidateVisual();

            if (_memBar != null)
            {
                double pct = Math.Max(0.1, Math.Min(99.9, SystemMonitor.RamPercent));
                _memBar.ColumnDefinitions[0].Width = new GridLength(pct, GridUnitType.Star);
                _memBar.ColumnDefinitions[1].Width = new GridLength(100 - pct, GridUnitType.Star);
            }

            _bigValues[1].Text = ((int)Math.Round(SystemMonitor.RamPercent)).ToString("00") + "%";
            string type = string.IsNullOrEmpty(WmiInfo.MemoryType) ? "" : " " + WmiInfo.MemoryType;
            double memTotal = WmiInfo.MemoryTotalGb > 0 ? WmiInfo.MemoryTotalGb : SystemMonitor.RamTotalGb;
            _bigRight[1].Text = memTotal.ToString("0.0") + " GB" + type;

            _memUsed.Text = SystemMonitor.RamUsedGb.ToString("0.0") + " GB";
            _memAvail.Text = SystemMonitor.RamAvailGb.ToString("0.0") + " GB";
            _memCommitted.Text = SystemMonitor.RamCommittedGb.ToString("0.0") + " GB";
            _memSpeed.Text = WmiInfo.MemorySpeedMhz > 0 ? WmiInfo.MemorySpeedMhz + " MHz" : "—";
            _memSlots.Text = WmiInfo.SlotsTotal > 0 ? WmiInfo.SlotsUsed + " / " + WmiInfo.SlotsTotal : "—";
        }

        private void RefreshDisk()
        {
            Push(_diskActBuf, SystemMonitor.DiskPercent);
            _diskActChart.Data = _diskActBuf;
            _diskActChart.InvalidateVisual();

            Push(_diskN, SystemMonitor.DiskReadBps);
            Push(_diskW, SystemMonitor.DiskWriteBps);
            _diskRateChart.Data = _diskN;
            _diskRateChart.Data2 = _diskW;
            _diskRateChart.Max = NiceMax(_diskN, _diskW, 1024 * 1024);
            _diskRateChart.InvalidateVisual();
            _diskRateScale.Text = "上限 " + Fmt(_diskRateChart.Max);

            _bigValues[2].Text = ((int)Math.Round(SystemMonitor.DiskPercent)).ToString("00") + "%";
            _bigRight[2].Text = WmiInfo.DiskModel;

            _diskTotal.Text = _diskTotalGb.ToString("0") + " GB";
            _diskFree.Text = _diskFreeGb.ToString("0") + " GB";
            _diskRead.Text = Fmt(SystemMonitor.DiskReadBps);
            _diskWrite.Text = Fmt(SystemMonitor.DiskWriteBps);
        }

        private void RefreshNet()
        {
            Push(_netD, SystemMonitor.NetDownBps);
            Push(_netU, SystemMonitor.NetUpBps);
            _netChart.Data = _netD;
            _netChart.Data2 = _netU;
            _netChart.Max = NiceMax(_netD, _netU, 1024 * 1024);
            _netChart.InvalidateVisual();

            double linkBits = _netSpeed;
            double usedBits = (SystemMonitor.NetDownBps + SystemMonitor.NetUpBps) * 8.0;
            double netPct = linkBits > 0 ? Math.Min(100, usedBits / linkBits * 100) : 0;
            _bigValues[3].Text = netPct.ToString("00") + "%";
            _bigRight[3].Text = _netName;
            _netAdapter.Text = _netName;
            _netLink.Text = _netSpeed > 0 ? (_netSpeed / 1_000_000) + " Mbps" : "—";
            _netIp.Text = _netIpText.Length > 0 ? _netIpText : "—";
            _netUp.Text = Fmt(SystemMonitor.NetUpBps);
            _netDown.Text = Fmt(SystemMonitor.NetDownBps);
        }

        private void RefreshGpu()
        {
            Push(_gpuBuf, SystemMonitor.Gpu0Percent);
            _gpuChart.Data = _gpuBuf;
            _gpuChart.InvalidateVisual();

            foreach (var kv in _engineCharts)
            {
                double ev = SystemMonitor.EnginePercent(SystemMonitor.Gpu0Luid, kv.Key);
                Push(_engineBufs[kv.Key], ev);
                kv.Value.Data = _engineBufs[kv.Key];
                if (_engineValues.TryGetValue(kv.Key, out TextBlock evText)) evText.Text = ((int)Math.Round(ev)) + "%";
                kv.Value.InvalidateVisual();
            }

            double vramTotal = Math.Max(1, SystemMonitor.VramTotalMb);
            Push(_vramBuf, SystemMonitor.VramUsedMb);
            _vramChart.Data = _vramBuf;
            _vramChart.Max = vramTotal;
            _vramChart.InvalidateVisual();

            double physTotal = WmiInfo.MemoryTotalGb > 0 ? WmiInfo.MemoryTotalGb : SystemMonitor.RamTotalGb;
            double sharedTotal = Math.Max(1, physTotal * 1024 / 2);
            Push(_sharedBuf, SystemMonitor.SharedVramUsedMb);
            _sharedChart.Data = _sharedBuf;
            _sharedChart.Max = sharedTotal;
            _sharedChart.InvalidateVisual();
            _vramValueText.Text = (SystemMonitor.VramUsedMb / 1024).ToString("0.0") + "G / " + (vramTotal / 1024).ToString("0.0") + "G";
            _sharedValueText.Text = (SystemMonitor.SharedVramUsedMb / 1024).ToString("0.0") + "G / " + (sharedTotal / 1024).ToString("0.0") + "G";

            GpuSensors.AdapterInfo gpu = GpuSensors.Adapters.FirstOrDefault(a => a.Discrete);
            _bigValues[4].Text = ((int)Math.Round(SystemMonitor.Gpu0Percent)).ToString("00") + "%";
            _bigRight[4].Text = gpu != null ? Trim(gpu.Name)
                : (string.IsNullOrEmpty(WmiInfo.GpuDriver) ? "" : "驱动 " + WmiInfo.GpuDriver);

            _gpuTemp.Text = gpu != null && gpu.TempC > 0 ? Math.Round(gpu.TempC) + " °C" : "—";
            _gpuClock.Text = gpu != null && gpu.CoreMhz > 0 ? Math.Round(gpu.CoreMhz) + " MHz" : "—";
            _gpuVram.Text = (SystemMonitor.VramUsedMb / 1024).ToString("0.0") + " / " + (vramTotal / 1024).ToString("0.0") + " GB";
            _gpuShared.Text = (SystemMonitor.SharedVramUsedMb / 1024).ToString("0.0") + " / " + (sharedTotal / 1024).ToString("0.0") + " GB";
            _gpuDriver.Text = string.IsNullOrEmpty(WmiInfo.GpuDriver) ? "—" : WmiInfo.GpuDriver;
        }

        private static string Trim(string name)
        {
            if (string.IsNullOrEmpty(name)) return "—";
            return name.Length > 30 ? name.Substring(0, 30) + "…" : name;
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
