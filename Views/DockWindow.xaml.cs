using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopDock.Models;
using DesktopDock.Services;

namespace DesktopDock.Views
{
    public partial class DockWindow : Window
    {
        private static readonly CultureInfo Zh = new CultureInfo("zh-CN");
        private static readonly FontFamily SymbolFont = new FontFamily("Segoe UI Symbol");
        private static readonly Brush MutedBrush = Solid(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        private static readonly Brush SoftBrush = Solid(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
        private static readonly Brush AccentBrush = Solid(Color.FromRgb(0xE8, 0xC7, 0x9B));

        private readonly AppSettings _s;
        private readonly WeatherService _weather = new WeatherService();
        private readonly ShortcutScanner _scanner = new ShortcutScanner();
        private readonly List<ShortcutTile> _tiles = new List<ShortcutTile>();
        private readonly List<ShortcutTile> _folderTiles = new List<ShortcutTile>();
        private readonly List<Button> _lodButtons = new List<Button>();
        private readonly List<Button> _widgetLodButtons = new List<Button>();
        private readonly Dictionary<string, Brush> _brushCache = new Dictionary<string, Brush>();
        private readonly DispatcherTimer _clockTimer;

        private List<ShortcutItem> _items = new List<ShortcutItem>();
        private DispatcherTimer _glassTimer;
        private DispatcherTimer _hideTimer;
        private IntPtr _hwnd;
        private bool _open;
        private bool _pinned;
        private bool _suppress;
        private bool _hasForecast;
        private bool _weatherBusy;
        private bool _glassReady;

        // 从面板里把文件拖出去（拖到资源管理器 / 其他程序）
        private ShortcutTile _dragOutTile;
        private Point _dragOutStart;
        private bool _dragOutArmed;

        /// <summary>正在从资源管理器拖文件进来（此时不要自动收回）</summary>
        public bool FileDragActive { get; private set; }
        private DateTime _lastWeatherFetch = DateTime.MinValue;
        private WeatherInfo _weatherInfo;
        private ScreenInfo _mon = ScreenInfo.Primary;
        /// <summary>壁纸控制面板：找不到配置就走已知的 local_mirror 目录</summary>
        private string ResolveMirrorDir()
        {
            if (!string.IsNullOrWhiteSpace(_s.WallpaperMirrorDir) && Directory.Exists(_s.WallpaperMirrorDir))
                return _s.WallpaperMirrorDir;

            string fallback = @"C:\Users\HEF\Desktop\下载\ai02\01_在用\warfarin_extract\local_mirror";
            return Directory.Exists(fallback) ? fallback : "";
        }

        private void OpenWallpaperPanel()
        {
            string dir = ResolveMirrorDir();
            if (string.IsNullOrEmpty(dir))
            {
                StatusText.Text = "未找到壁纸目录：请在设置里填写 local_mirror 路径";
                return;
            }
            WallpaperPanelWindow.Toggle(dir);
        }

        private void WallpaperBtn_Click(object sender, RoutedEventArgs e) => OpenWallpaperPanel();
        /// <summary>底栏：系统盘剩余容量</summary>
        private void UpdateDiskFree()
        {
            try
            {
                string root = Path.GetPathRoot(Environment.SystemDirectory);
                var d = new DriveInfo(root);
                if (!d.IsReady) return;
                DiskFreeText.Text = d.Name.TrimEnd('\\') + "  "
                    + (d.AvailableFreeSpace / 1073741824.0).ToString("0") + " GB 可用";

                double usedRatio = d.TotalSize > 0
                    ? (d.TotalSize - d.AvailableFreeSpace) / (double)d.TotalSize : 0;
                double barWidth = DiskBarTrack.ActualWidth > 0 ? DiskBarTrack.ActualWidth : 54;
                DiskBarFill.Width = Math.Max(2, Math.Min(1, usedRatio) * barWidth);
            }
            catch { }
        }
        /// <summary>每个分类标题 → 它下面包含的磁贴（搜索过滤时用来隐藏空分类）</summary>
        private readonly Dictionary<Border, List<ShortcutTile>> _sections =
            new Dictionary<Border, List<ShortcutTile>>();

        private readonly Dictionary<Border, TextBlock> _headerText = new Dictionary<Border, TextBlock>();
        private readonly HashSet<Border> _expanded = new HashSet<Border>();


        private const int PreviewPerGroup = 4;

        private string _folderPath;
        private string _folderRoot;

        public DockWindow(AppSettings settings)
        {
            InitializeComponent();
            _s = settings;
            UpdateDiskFree();
            DiskModeLink.MouseLeftButtonUp += (s, e) => HardwarePanelWindow.ShowPage(2);
            DiskBrowseLink.MouseLeftButtonUp += (s, e) => ShowDrives();
            DiskBarTrack.SizeChanged += (s, e) => UpdateDiskFree();

            // 允许把文件从资源管理器拖进来（默认复制，按住 Shift 是移动）
            AllowDrop = true;


            ShortcutPanel.PreviewMouseLeftButtonDown += OnTileDragOutDown;
            ShortcutPanel.PreviewMouseMove += OnTileDragOutMove;
            ShortcutPanel.PreviewMouseLeftButtonUp += (s, e) => { _dragOutArmed = false; _dragOutTile = null; };

            // 文件夹视图里的条目同样可以拖出去
            FolderPanel.PreviewMouseLeftButtonDown += OnTileDragOutDown;
            FolderPanel.PreviewMouseMove += OnTileDragOutMove;
            FolderPanel.PreviewMouseLeftButtonUp += (s, e) => { _dragOutArmed = false; _dragOutTile = null; };

            DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) FileDragActive = true;
            };
            DragOver += OnPanelDragOver;
            DragLeave += OnPanelDragLeave;
            Drop += OnPanelDrop;
            _s.PropertyChanged += OnSettingChanged;

            _clockTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _clockTimer.Tick += (s, e) => UpdateClock();
            _clockTimer.Start();

            _scanner.Changed += () => Dispatcher.BeginInvoke(new Action(RefreshShortcuts));

            ApplySettings(true);

            PreviewKeyDown += OnPreviewKeyDown;

            // 面板空白处也有右键菜单（磁贴有自己的，会优先拦下来）
            Shell.ContextMenu = BuildPanelMenu();
        }

        private bool _settingsBuilt;

        /// <summary>设置面板较重（要枚举系统字体），首次打开时才构建</summary>
        public void OpenSettings()
        {
            EnsureSettingsPanel();
            SettingsLayer.Visibility = Visibility.Visible;
        }

        private void EnsureSettingsPanel()
        {
            if (_settingsBuilt) return;
            _settingsBuilt = true;
            BuildSettingsPanel();
            TextElement.SetFontFamily(SettingsLayer, ResolveFont(_s.FontFamilyName));
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != Native.WM_DESKTOPDOCK_SHOW) return IntPtr.Zero;

            handled = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Native.GetCursorPos(out Native.POINT pt))
                    _mon = ScreenInfo.FromPoint(pt.X, pt.Y);

                OpenDock(_mon);
                if (App.Current is App app) app.SyncEdgeTab();
            }));

            return IntPtr.Zero;
        }

        public bool IsOpen => _open;

        public bool Pinned => _pinned;

        /// <summary>窗口当前物理像素矩形（触发/收起判定用）</summary>
        public Rect CurrentRectPx { get; private set; }

        public void InitializeWindow()
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_hwnd);
            Native.DisableWindowFrame(_hwnd);

            // 接住「第二个实例发来的唤出请求」
            HwndSource source = HwndSource.FromHwnd(_hwnd);
            if (source != null) source.AddHook(WndProcHook);

            _mon = ScreenInfo.Primary;
            ApplyGeometry(_mon);
            PlaceWindow(_mon);
            SlideX.X = -Width - 60;
            Native.ShowWindow(_hwnd, Native.SW_HIDE);

            _scanner.StartWatching();
            RefreshShortcuts();

            var cached = WeatherService.LoadCache();
            if (cached != null) ApplyWeather(cached);

            UpdateClock();
            _ = RefreshWeatherAsync(false);
        }

        // ───────────────────────── 展开 / 收起 ─────────────────────────

        public void OpenDock(ScreenInfo mon)
        {
            if (_open) return;
            _open = true;
            _mon = mon;
            ApplyGeometry(mon);
            PlaceWindow(mon);
            HideFolder();
            SettingsStore.Log(string.Format(
                "OPEN mon={0} scale={1:0.##} work={2},{3} {4}x{5} win={6:0.#}x{7:0.#} glass={8}",
                mon.Device, mon.Scale, mon.WorkLeft, mon.WorkTop, mon.WorkWidth, mon.WorkHeight,
                Width, Height, _s.GlassEffect));

            // 先把面板摆到屏幕外（此时内容在窗口外、完全透明，不遮挡桌面），
            // 抓一张背后桌面的毛玻璃底图，再开始滑入。
            SlideX.BeginAnimation(TranslateTransform.XProperty, null);
            SlideX.X = -Width - 60;
            CaptureGlass(mon);
            ShowWindowSafe();

            SlideTo(0, 220, EasingMode.EaseOut);
            _clockTimer.Start();
            UpdateClock();
            _ = RefreshWeatherAsync(false);
        }

        /// <summary>从 HUD 顶带的搜索框进来：展开收纳盒并聚焦搜索</summary>
        public void OpenSearch()
        {
            try
            {
                if (!_open) OpenDock(ScreenInfo.Primary);

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        SearchBox.Focus();
                        Keyboard.Focus(SearchBox);
                    }
                    catch (Exception ex) { SettingsStore.Log("聚焦搜索失败: " + ex.Message); }
                }), DispatcherPriority.Input);
            }
            catch (Exception ex) { SettingsStore.Log("打开搜索失败: " + ex.Message); }
        }

        public void CloseDock()
        {
            if (!_open) return;
            _open = false;
            SettingsStore.Log("CLOSE");
            SlideTo(-Width - 60, 170, EasingMode.EaseIn, () => HideAfterAnimation(70));
            _clockTimer.Stop();
        }

        public void ToggleDock(ScreenInfo mon)
        {
            if (_open) CloseDock();
            else OpenDock(mon);
        }

        public void SetPinned(bool pinned)
        {
            _pinned = pinned;
            RefreshPinVisual();
        }

        /// <summary>
        /// 纯 GPU 合成的滑入/滑出：只改 TranslateTransform，不移动窗口、不触发布局。
        /// WPF 动画跟合成时钟同步，刷新率多高就渲染多少帧。
        /// 注意：不要在动画中途抽掉内容/折叠面板，最后一帧来不及提交会留残影；
        /// 收完由 <see cref="HideAfterAnimation"/> 直接把窗口隐藏，彻底离开合成层。
        /// </summary>
        private void SlideTo(double target, int durationMs, EasingMode easing, Action completed = null)
        {
            double from = SlideX.X;
            SlideX.BeginAnimation(TranslateTransform.XProperty, null);
            SlideX.X = target;

            var animation = new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new CubicEase { EasingMode = easing },
                FillBehavior = FillBehavior.Stop
            };

            if (completed != null) animation.Completed += (s, e) => completed();

            SlideX.BeginAnimation(TranslateTransform.XProperty, animation);
        }

        /// <summary>动画播完再隐藏窗口：多留一点时间确保最后一帧已提交给合成器</summary>
        private void HideAfterAnimation(int delayMs = 60)
        {
            if (_hideTimer == null)
            {
                _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMs) };
                _hideTimer.Tick += (s, e) =>
                {
                    _hideTimer.Stop();
                    if (_open) return;                 // 这期间又被呼出，就别藏了
                    if (_hwnd != IntPtr.Zero) Native.ShowWindow(_hwnd, Native.SW_HIDE);
                };
            }
            else
            {
                _hideTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
            }

            _hideTimer.Stop();
            _hideTimer.Start();
        }

        private void ShowWindowSafe()
        {
            if (_hideTimer != null) _hideTimer.Stop();
            if (_hwnd != IntPtr.Zero) Native.ShowWindow(_hwnd, Native.SW_SHOWNOACTIVATE);
        }

        // ───────────────────────── 拖放 ─────────────────────────

        /// <summary>拖文件经过面板时给一点视觉提示（只改透明度，不动布局，不会抖）</summary>
        private void ShellBorderHint(bool on)
        {
            try
            {
                Shell.Opacity = on ? 0.94 : 1.0;
            }
            catch { }
        }

        private void OnPanelDragOver(object sender, DragEventArgs e)
        {
            bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            ShellBorderHint(true);

        }

        private void OnPanelDragLeave(object sender, DragEventArgs e)
        {
            ShellBorderHint(false);
            FileDragActive = false;
        }

        private void OnPanelDrop(object sender, DragEventArgs e)
        {
            ShellBorderHint(false);
            FileDragActive = false;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

            string[] paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (paths == null || paths.Length == 0) return;

            // 默认复制；按住 Shift 改成移动（和资源管理器一致）
            bool move = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;
            ImportToDesktop(paths, move);
        }

        /// <summary>把文件复制/移动到桌面（拖入和右键粘贴都走这里）</summary>
        private void ImportToDesktop(string[] paths, bool move)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            int done = 0, failed = 0;
            foreach (string src in paths)
            {
                try
                {
                    string name = Path.GetFileName(src.TrimEnd(Path.DirectorySeparatorChar));
                    string dst = Path.Combine(desktop, name);

                    if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                        continue;   // 本来就在桌面

                    dst = MakeUnique(dst);

                    if (Directory.Exists(src))
                    {
                        CopyDirectory(src, dst);
                        if (move) Directory.Delete(src, true);
                    }
                    else
                    {
                        if (move) File.Move(src, dst);
                        else File.Copy(src, dst, false);
                    }
                    done++;
                }
                catch (Exception ex)
                {
                    failed++;
                    SettingsStore.Log("拖入失败 " + src + " : " + ex.Message);
                }
            }

            SettingsStore.Log("拖入完成 成功=" + done + " 失败=" + failed);
            StatusText.Text = failed == 0 ? "已放入桌面 " + done + " 项" : "完成 " + done + " 项，失败 " + failed + " 项";

            // 直接重扫一次：只靠文件监听器的去抖要等好几百毫秒，
            // 而且某些情况下（自己的进程写入）监听器不一定立刻回调
            if (done > 0) RefreshShortcuts();
        }

        /// <summary>重名时自动加 (2)(3)…</summary>
        private static string MakeUnique(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;

            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; i < 1000; i++)
            {
                string candidate = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
            return path;
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            foreach (string sub in Directory.GetDirectories(source))
                CopyDirectory(sub, Path.Combine(target, Path.GetFileName(sub)));
        }

        /// <summary>窗口固定在屏幕左边缘，永不逐帧移动</summary>
        private void PlaceWindow(ScreenInfo mon)
        {
            if (_hwnd == IntPtr.Zero) return;

            double sc = mon.Scale <= 0 ? 1.0 : mon.Scale;
            int w = (int)Math.Round(Width * sc);
            int h = (int)Math.Round(Height * sc);
            int x = mon.WorkLeft;
            int y = mon.WorkTop + Math.Max(0, (mon.WorkHeight - h) / 2);

            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE);
            CurrentRectPx = new Rect(x, y, w, h);
        }

        private void ApplyGeometry(ScreenInfo mon)
        {
            Width = _s.PanelWidth;
            double available = mon.WorkHeight / (mon.Scale <= 0 ? 1.0 : mon.Scale) - 24;
            Height = Math.Max(460, Math.Min(880, available));
        }

        // ───────────────────────── 设置变化 ─────────────────────────

        private void OnSettingChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_suppress) return;
            bool rebuild = e.PropertyName == nameof(AppSettings.ShortcutIconSize)
                           || e.PropertyName == nameof(AppSettings.ShortcutNameFontSize)
                           || e.PropertyName == nameof(AppSettings.PanelWidth)
                           || e.PropertyName == nameof(AppSettings.FontFamilyName);

            ApplySettings(rebuild);

            if (e.PropertyName == nameof(AppSettings.WeatherCity) || e.PropertyName == nameof(AppSettings.UseCelsius))
                _ = RefreshWeatherAsync(true);

            if (e.PropertyName == nameof(AppSettings.ShowEdgeTab) || e.PropertyName == nameof(AppSettings.OnlyOnDesktop))
                if (App.Current is App edgeApp) edgeApp.SyncEdgeTab();

            if (e.PropertyName == nameof(AppSettings.GlassEffect) || e.PropertyName == nameof(AppSettings.TransparentEffect))
            {
                if (_open && !_s.TransparentEffect) CaptureGlass(_mon);
                else
                {
                    _glassReady = false;
                    ApplyBackground();
                }
            }
        }

        private void ApplySettings(bool rebuild)
        {
            FontFamily ff = ResolveFont(_s.FontFamilyName);
            TextElement.SetFontFamily(ContentRoot, ff);
            TextElement.SetFontFamily(SettingsLayer, ff);

            bool sizeChanged = Math.Abs(Width - _s.PanelWidth) > 0.5;
            if (sizeChanged) Width = _s.PanelWidth;
            ApplyBackground();

            double cf = _s.ClockFontSize;
            ClockText.FontSize = cf;
            SecondsText.FontSize = Math.Max(9, cf * 0.44);
            PeriodText.FontSize = Math.Max(9, cf * 0.3);
            DateText.FontSize = Math.Max(10, cf * 0.37);
            CityText.FontSize = Math.Max(9, cf * 0.32);

            double wf = _s.WeatherFontSize;
            WeatherGlyph.FontSize = wf * 1.9;
            TempText.FontSize = wf * 1.5;
            CondText.FontSize = Math.Max(9, wf * 0.92);
            MetaText.FontSize = Math.Max(8, wf * 0.78);

            WeatherBox.Visibility = _s.ShowWeather ? Visibility.Visible : Visibility.Collapsed;

            ApplyLod();
            UpdateClock();
            if (_weatherInfo != null) ApplyWeather(_weatherInfo);
            if (_settingsBuilt) RefreshLodVisual();
            if (rebuild && FolderLayer.Visibility == Visibility.Visible && !string.IsNullOrEmpty(_folderPath))
                ShowFolder(_folderPath);

            if (rebuild) RebuildTiles();

            RefreshPinVisual();

            if (_open && _hwnd != IntPtr.Zero)
            {
                PlaceWindow(_mon);
                if (sizeChanged) ScheduleGlassRefresh();
            }

            LogUiState();
        }

        // ───────────────────────── 毛玻璃 ─────────────────────────

        /// <summary>抓取面板背后的桌面并做成毛玻璃底图（只在展开时做一次）</summary>
        private void CaptureGlass(ScreenInfo mon)
        {
            if (!_s.GlassEffect || _s.TransparentEffect)
            {
                _glassReady = false;
                ApplyBackground();
                return;
            }

            try
            {
                Rect rect = CurrentRectPx;
                double sc = mon.Scale <= 0 ? 1.0 : mon.Scale;
                int inset = 0;   // 必须从最左边缘开始抓，否则左侧会留一条没模糊的缝
                int width = (int)rect.Width - inset;
                int height = (int)rect.Height;

                BitmapSource shot = GlassCapture.Capture((int)rect.X + inset, (int)rect.Y, width, height);
                BitmapSource glass = shot == null ? null : GlassCapture.Blur(shot, 0.055, 2);

                if (glass == null)
                {
                    _glassReady = false;
                    ApplyBackground();
                    return;
                }

                var brush = new ImageBrush(glass)
                {
                    Stretch = Stretch.Fill,
                    AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top
                };
                brush.Freeze();

                Shell.Background = brush;
                _glassReady = true;
                ApplyBackground();
            }
            catch (Exception ex)
            {
                SettingsStore.Log("毛玻璃处理失败: " + ex.Message);
                _glassReady = false;
                ApplyBackground();
            }
        }

        private void ScheduleGlassRefresh()
        {
            if (_glassTimer == null)
            {
                _glassTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                _glassTimer.Tick += (s, e) =>
                {
                    _glassTimer.Stop();
                    if (_open) CaptureGlass(_mon);
                };
            }

            _glassTimer.Stop();
            _glassTimer.Start();
        }

        /// <summary>毛玻璃底图 + 暗色蒙层；没底图时退回渐变背景</summary>
        private void ApplyBackground()
        {
            if (_s.TransparentEffect)
            {
                // 真透明：不画底、不截屏，桌面和窗口实时透出来，只用蒙层压暗
                Shell.Background = Brushes.Transparent;
                TintLayer.Background = MakeTintBrush(_s.PanelOpacity);
                return;
            }

            if (_s.GlassEffect && _glassReady)
            {
                TintLayer.Background = MakeTintBrush(_s.PanelOpacity);
                return;
            }

            Shell.Background = MakePanelBrush(_s.PanelOpacity);
            TintLayer.Background = Brushes.Transparent;
        }

        private Brush MakeTintBrush(double opacity)
        {
            byte alpha = (byte)Math.Round(Math.Max(0.0, Math.Min(1.0, opacity)) * 255);
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0.45, 1)
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 0x15, 0x19, 0x21), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha * 0.9), 0x0B, 0x0E, 0x14), 1));
            brush.Freeze();
            return brush;
        }

        /// <summary>诊断日志：确认 DPI / 尺寸 / 画刷 alpha 是否符合预期</summary>
        private void LogUiState()
        {
            try
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                string brush = Shell.Background is ImageBrush
                    ? "glass-image"
                    : (Shell.Background is LinearGradientBrush lg ? lg.GradientStops[0].Color.ToString() : "null");
                SettingsStore.Log(string.Format(
                    "UI w={0:0.#} h={1:0.#} dpi={2:0.##} op={3:0.00} glass={4}/{5} brush={6} viewport={7:0.#} cols={8} tile={9:0.#}",
                    Width, Height, dpi.DpiScaleX, _s.PanelOpacity, _s.GlassEffect, _glassReady, brush,
                    ShortcutPanel.ActualWidth, _columns,
                    _tiles.Count > 0 ? _tiles[0].Width : 0));
            }
            catch
            {
                // 诊断失败忽略
            }
        }

        private void ApplyLod()
        {
            bool standard = _s.Lod >= 2;
            bool detailed = _s.Lod >= 3;

            SecondsText.Visibility = standard && _s.ShowSeconds ? Visibility.Visible : Visibility.Collapsed;
            MetaText.Visibility = standard ? Visibility.Visible : Visibility.Collapsed;
            CityText.Visibility = standard ? Visibility.Visible : Visibility.Collapsed;
            ForecastCard.Visibility = detailed && _s.ShowWeather && _hasForecast
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private static FontFamily ResolveFont(string name)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(name)) return new FontFamily(name);
            }
            catch
            {
                // 落回默认
            }

            return new FontFamily("Microsoft YaHei UI");
        }

        private Brush MakePanelBrush(double opacity)
        {
            byte alpha = (byte)Math.Round(Math.Max(0.0, Math.Min(1.0, opacity)) * 255);
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0.45, 1)
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 0x1B, 0x20, 0x2A), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 0x0E, 0x11, 0x17), 1));
            brush.Freeze();
            return brush;
        }

        private static Brush Solid(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private Brush BrushOf(string hex)
        {
            if (_brushCache.TryGetValue(hex, out var cached)) return cached;
            Brush brush;
            try
            {
                brush = (Brush)new BrushConverter().ConvertFromString(hex);
                if (brush.CanFreeze) brush.Freeze();
            }
            catch
            {
                brush = MutedBrush;
            }

            _brushCache[hex] = brush;
            return brush;
        }

        private void RefreshPinVisual()
        {
            PinBtn.Foreground = _pinned ? AccentBrush : Solid(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
            PinBtn.ToolTip = _pinned ? "已固定：不会随鼠标离开收起" : "固定（不随鼠标离开收起）";
        }

        // ───────────────────────── 时钟 ─────────────────────────

        private void UpdateClock()
        {
            DateTime now = DateTime.Now;
            ClockText.Text = now.ToString(_s.Use24Hour ? "HH:mm" : "hh:mm", CultureInfo.InvariantCulture);
            SecondsText.Text = _s.ShowSeconds && _s.Lod >= 2
                ? ":" + now.ToString("ss", CultureInfo.InvariantCulture)
                : string.Empty;
            PeriodText.Text = _s.Use24Hour ? string.Empty : (now.Hour < 12 ? "上午" : "下午");
            DateText.Text = now.ToString("M月d日 dddd", Zh);
        }

        // ───────────────────────── 天气 ─────────────────────────

        private async Task RefreshWeatherAsync(bool force)
        {
            if (_weatherBusy || !_s.ShowWeather) return;
            if (!force && _weatherInfo != null && (DateTime.Now - _lastWeatherFetch) < TimeSpan.FromMinutes(10)) return;

            _weatherBusy = true;
            try
            {
                CondText.Text = "更新中…";
                WeatherInfo info = await _weather.FetchAsync(_s).ConfigureAwait(true);
                _lastWeatherFetch = DateTime.Now;
                ApplyWeather(info);
            }
            catch (Exception ex)
            {
                SettingsStore.Log("天气刷新异常: " + ex.Message);
                CondText.Text = "更新失败";
            }
            finally
            {
                _weatherBusy = false;
            }
        }

        private void ApplyWeather(WeatherInfo w)
        {
            if (w == null) return;
            _weatherInfo = w;

            if (w.City == "--" || (w.Daily.Count == 0 && !string.IsNullOrEmpty(w.Error) && w.Temp == 0))
            {
                WeatherGlyph.Text = "◌";
                WeatherGlyph.Foreground = MutedBrush;
                TempText.Text = "--°";
                CondText.Text = "天气不可用";
                MetaText.Text = string.Empty;
                CityText.Text = _s.WeatherCity;
                ForecastCard.Visibility = Visibility.Collapsed;
                WeatherBox.ToolTip = w.Error;
                return;
            }

            var (text, glyph, color) = WeatherCodes.Describe(w.Code, w.IsDay);
            WeatherGlyph.Text = glyph;
            WeatherGlyph.Foreground = BrushOf(color);
            TempText.Text = w.Temp.ToString("0") + "°";
            CondText.Text = text;
            MetaText.Text = string.Format("体感 {0:0}° · 湿度 {1}%\n风 {2:0} km/h", w.Feels, w.Humidity, w.Wind);

            string region = string.IsNullOrWhiteSpace(w.Region) || w.Region == w.City ? w.City : w.City + " · " + w.Region;
            CityText.Text = region;
            WeatherBox.ToolTip = region + "  " + w.UpdatedAt.ToString("HH:mm") + " 更新"
                                 + (string.IsNullOrEmpty(w.Error) ? "" : "（" + w.Error + "）");

            BuildForecast(w);
            ApplyLod();
        }

        private void BuildForecast(WeatherInfo w)
        {
            ForecastStrip.Children.Clear();
            _hasForecast = false;
            if (w?.Daily == null) return;

            foreach (DailyWeather d in w.Daily.Take(5))
            {
                var (_, glyph, color) = WeatherCodes.Describe(d.Code, true);

                var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                column.Children.Add(new TextBlock
                {
                    Text = d.Label,
                    FontSize = Math.Max(8, _s.WeatherFontSize * 0.7),
                    Foreground = MutedBrush,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                column.Children.Add(new TextBlock
                {
                    Text = glyph,
                    FontFamily = SymbolFont,
                    FontSize = Math.Max(12, _s.WeatherFontSize * 1.15),
                    Foreground = BrushOf(color),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 3)
                });
                column.Children.Add(new TextBlock
                {
                    Text = d.Max.ToString("0") + "° / " + d.Min.ToString("0") + "°",
                    FontSize = Math.Max(8, _s.WeatherFontSize * 0.7),
                    Foreground = SoftBrush,
                    HorizontalAlignment = HorizontalAlignment.Center
                });

                ForecastStrip.Children.Add(column);
                _hasForecast = true;
            }
        }

        // ───────────────────────── 快捷方式 ─────────────────────────

        public void RefreshShortcuts()
        {
            try
            {
                _items = _scanner.Scan();
            }
            catch (Exception ex)
            {
                SettingsStore.Log("扫描桌面失败: " + ex.Message);
                _items = new List<ShortcutItem>();
            }

            RebuildTiles();
        }

        private void RebuildTiles()
        {
            ShortcutPanel.Children.Clear();
            _tiles.Clear();

            FontFamily ff = ResolveFont(_s.FontFamilyName);
            double tileWidth = ComputeTileWidth(ShortcutPanel);

            foreach (var group in GroupByKind(_items))
            {
                if (group.Value.Count == 0) continue;

                Border header = MakeSectionHeader(group.Key, group.Value.Count);
                ShortcutPanel.Children.Add(header);

                var sectionTiles = new List<ShortcutTile>();
                foreach (ShortcutItem item in group.Value)
                {
                    var tile = new ShortcutTile(item, tileWidth, _s.ShortcutIconSize, _s.ShortcutNameFontSize, ff);
                    ShortcutItem captured = item;
                    tile.Activated += (s, e) => Launch(captured);
                    AttachTileMenu(tile);
                    item.Tile = tile;
                    _tiles.Add(tile);
                    sectionTiles.Add(tile);
                    ShortcutPanel.Children.Add(tile);
                }

                _sections[header] = sectionTiles;
            }

            ApplyFilter();
            UpdateStatus();
            LoadIconsAsync();

            // 等一次布局拿到 WrapPanel 的真实宽度后再校准列宽
            Dispatcher.BeginInvoke(new Action(() =>
            {
                LayoutTiles();
                LogTileBounds();
            }), DispatcherPriority.Loaded);
        }

        private static readonly string[] DocExt =
            { ".txt", ".md", ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".csv", ".rtf", ".json", ".xml", ".log" };
        private static readonly string[] ImgExt =
            { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico", ".psd" };
        private static readonly string[] MediaExt =
            { ".mp3", ".flac", ".wav", ".ogg", ".opus", ".m4a", ".aac", ".wma", ".mp4", ".mkv", ".avi", ".mov", ".webm" };
        private static readonly string[] AppExt =
            { ".lnk", ".url", ".appref-ms", ".exe", ".bat", ".cmd", ".ps1", ".msc", ".msi" };

        /// <summary>按「文件夹 / 程序 / 文档 / 图片 / 媒体 / 其他」分组，保持原顺序</summary>
        private static List<KeyValuePair<string, List<ShortcutItem>>> GroupByKind(List<ShortcutItem> items)
        {
            var order = new[] { "文件夹", "程序", "文档", "图片", "媒体", "其他" };
            var map = new Dictionary<string, List<ShortcutItem>>();
            foreach (string k in order) map[k] = new List<ShortcutItem>();

            foreach (ShortcutItem it in items)
            {
                string ext = (Path.GetExtension(it.Path) ?? "").ToLowerInvariant();
                string key;
                if (it.IsFolder) key = "文件夹";
                else if (AppExt.Contains(ext)) key = "程序";
                else if (DocExt.Contains(ext)) key = "文档";
                else if (ImgExt.Contains(ext)) key = "图片";
                else if (MediaExt.Contains(ext)) key = "媒体";
                else if (ext == ".blend" || ext == ".fbx" || ext == ".obj") key = "其他";
                else key = "其他";

                map[key].Add(it);
            }

            var result = new List<KeyValuePair<string, List<ShortcutItem>>>();
            foreach (string k in order)
                if (map[k].Count > 0) result.Add(new KeyValuePair<string, List<ShortcutItem>>(k, map[k]));
            return result;
        }

        /// <summary>分类标题条：整行宽度（WrapPanel 里靠宽度强制换行）</summary>
        private Border MakeSectionHeader(string title, int count)
        {
            var text = new TextBlock
            {
                Text = title + "  ·  " + count,
                FontSize = Math.Max(10, _s.ShortcutNameFontSize * 0.85),
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };

            var chevron = new TextBlock
            {
                Text = "\uE76C",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 9,
                Opacity = 0.5,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 10, 0)
            };

            var grid = new Grid();
            grid.Children.Add(text);
            grid.Children.Add(chevron);

            var border = new Border
            {
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
                Child = grid,
                Margin = new Thickness(0, 8, 0, 2),
                Width = Math.Max(120, ShortcutPanel.ActualWidth - 6),
                Cursor = System.Windows.Input.Cursors.Hand,
                Uid = title
            };
            border.Tag = chevron;
            TextElement.SetFontFamily(border, ResolveFont(_s.FontFamilyName));
            border.MouseLeftButtonUp += (s, e) => ToggleSection(border);

            _headerText[border] = text;
            return border;
        }

        /// <summary>点标题：展开这一组，并把其它组收起（iOS 资源库的交互）</summary>
        private void ToggleSection(Border header)
        {
            if (_expanded.Contains(header)) _expanded.Remove(header);
            else
            {
                _expanded.Clear();
                _expanded.Add(header);
            }
            ApplyTileVisibility();
        }

        /// <summary>按「搜索关键字 + 是否展开」统一算可见性，并更新标题文案</summary>
        private void ApplyTileVisibility()
        {
            string query = (SearchBox.Text ?? string.Empty).Trim();

            foreach (var sec in _sections)
            {
                bool expanded = _expanded.Contains(sec.Key);
                bool anyVisible = false;

                for (int i = 0; i < sec.Value.Count; i++)
                {
                    ShortcutTile tile = sec.Value[i];
                    bool match = query.Length == 0
                                 || tile.Item.DisplayName.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0
                                 || tile.Item.Path.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

                    bool show = match && (expanded || query.Length > 0 || i < PreviewPerGroup);
                    tile.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    if (show) anyVisible = true;
                }

                sec.Key.Visibility = anyVisible ? Visibility.Visible : Visibility.Collapsed;

                int total = sec.Value.Count;
                if (_headerText.TryGetValue(sec.Key, out TextBlock label))
                {
                    string suffix = expanded
                        ? "  点标题收起"
                        : (total > PreviewPerGroup && query.Length == 0 ? "  点标题展开" : "");
                    label.Text = (sec.Key.Uid ?? "") + "  ·  " + total + suffix;
                }

                if (sec.Key.Tag is TextBlock chevron)
                    chevron.Text = expanded ? "\uE70E" : "\uE76C";
            }
        }

        /// <summary>把前几块磁贴的 DIP 坐标写进日志，便于自动化点击与排查</summary>
        private void LogTileBounds()
        {
            if (_tiles.Count == 0) return;

            var sb = new System.Text.StringBuilder();
            foreach (ShortcutTile tile in _tiles.Take(8))
            {
                try
                {
                    Point p = tile.TransformToAncestor(ShortcutPanel).Transform(new Point(0, 0));
                    sb.Append(string.Format("{0}@({1:0},{2:0} {3:0}x{4:0}) ",
                        tile.Item.DisplayName, p.X, p.Y, tile.ActualWidth, tile.ActualHeight));
                }
                catch
                {
                    // 未连接视觉树时忽略
                }
            }

            SettingsStore.Log("TILES " + sb);
        }

        /// <summary>
        /// 按 WrapPanel 的<b>实际</b>可用宽度算磁贴宽度（含滚动条、边距都要扣掉），
        /// 并预留 1px 余量，避免四舍五入后每行少排一个。
        /// </summary>
        private double ComputeTileWidth(FrameworkElement host)
        {
            double avail = host != null ? host.ActualWidth : 0;
            if (avail <= 0) avail = Math.Max(200, Width - 21);

            _columns = avail >= 480 ? 5 : 4;
            double tileWidth = Math.Floor(avail / _columns) - 4;
            return Math.Max(56, tileWidth - 1);
        }

        private int _columns = 4;

        /// <summary>窗口宽度或可视区变化后，仅调整磁贴宽度，不重建控件</summary>
        private void LayoutTiles()
        {
            // 分类标题跟着面板宽度走（WrapPanel 靠"整行宽度"强制换行）
            double headW = Math.Max(120, ShortcutPanel.ActualWidth - 6);
            foreach (var key in _sections.Keys) key.Width = headW;

            if (_tiles.Count > 0)
            {
                double width = ComputeTileWidth(ShortcutPanel);
                foreach (ShortcutTile tile in _tiles) tile.Width = width;
            }

            if (_folderTiles.Count > 0)
            {
                double width = ComputeTileWidth(FolderPanel);
                foreach (ShortcutTile tile in _folderTiles) tile.Width = width;
            }
        }

        private void ShortcutScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            LayoutTiles();
        }

        private void FolderScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            LayoutTiles();
        }

        // ───────────────────────── 内置文件夹浏览 ─────────────────────────

        /// <summary>
        /// 系统外壳打不开目录时（部分环境会直接「拒绝访问」），
        /// 就用面板自己把目录内容列出来，保证点文件夹一定有反应。
        /// </summary>
        private void ShowFolder(string path, bool asRoot = false)
        {
            try
            {
                var dir = new DirectoryInfo(path);
                if (!dir.Exists) return;

                _folderPath = dir.FullName;
                if (asRoot || string.IsNullOrEmpty(_folderRoot)) _folderRoot = dir.FullName;

                FolderTitle.Text = string.IsNullOrEmpty(dir.Name) ? dir.FullName : dir.Name;
                FolderPathText.Text = dir.FullName;

                FolderPanel.Children.Clear();
                _folderTiles.Clear();

                var entries = new List<FileSystemInfo>();
                foreach (FileSystemInfo info in dir.EnumerateFileSystemInfos())
                {
                    try
                    {
                        if (info.Attributes.HasFlag(FileAttributes.Hidden)) continue;
                        if (info.Attributes.HasFlag(FileAttributes.System)) continue;
                        entries.Add(info);
                    }
                    catch
                    {
                        // 个别条目读不到就跳过
                    }
                }

                entries.Sort((a, b) =>
                {
                    bool aDir = a is DirectoryInfo;
                    bool bDir = b is DirectoryInfo;
                    if (aDir != bDir) return aDir ? -1 : 1;
                    return string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
                });

                FontFamily font = ResolveFont(_s.FontFamilyName);
                double tileWidth = ComputeTileWidth(FolderPanel);
                int iconSize = (int)Math.Max(32, _s.ShortcutIconSize);

                foreach (FileSystemInfo info in entries.Take(400))
                {
                    var item = new ShortcutItem
                    {
                        DisplayName = info.Name,
                        Path = info.FullName,
                        IsFolder = info is DirectoryInfo
                    };

                    var tile = new ShortcutTile(item, tileWidth, _s.ShortcutIconSize, _s.ShortcutNameFontSize, font);
                    ShortcutItem captured = item;
                    ShortcutTile capturedTile = tile;

                    tile.Activated += (s, e) =>
                    {
                        if (captured.IsFolder) ShowFolder(captured.Path);
                        else if (OpenPath(captured.Path) && !_pinned) CloseDock();
                    };

                    item.Tile = tile;
                    AttachTileMenu(tile);   // 文件夹视图里的条目也给同一套右键菜单
                    _folderTiles.Add(tile);
                    FolderPanel.Children.Add(tile);

                    IconLoader.GetAsync(item.Path, iconSize, bitmap =>
                    {
                        item.Icon = bitmap;
                        capturedTile.SetIcon(bitmap);
                    });
                }

                FolderEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                FolderStatus.Text = entries.Count + " 项";
                SetBrowseMode(true);
                FolderScroll.ScrollToTop();

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    double width = ComputeTileWidth(FolderPanel);
                    foreach (ShortcutTile tile in _folderTiles) tile.Width = width;
                }), DispatcherPriority.Loaded);
            }
            catch (Exception ex)
            {
                SettingsStore.Log("打开文件夹视图失败: " + ex.Message);
            }
        }

        private void HideFolder()
        {
            FolderPanel.Children.Clear();
            _folderTiles.Clear();
            _folderPath = null;
            _folderRoot = null;
            SetBrowseMode(false);
        }

        /// <summary>硬盘模式：把右栏切换成磁盘列表，点盘符用内置浏览打开</summary>
        private void ShowDrives()
        {
            HardwarePanelWindow.CloseIfOpen();
            try
            {
                _folderPath = null;
                _folderRoot = null;

                FolderTitle.Text = "此电脑";
                FolderPathText.Text = "磁盘";
                FolderPanel.Children.Clear();
                _folderTiles.Clear();

                FontFamily font = ResolveFont(_s.FontFamilyName);
                double tileWidth = ComputeTileWidth(FolderPanel);
                int iconSize = (int)Math.Max(32, _s.ShortcutIconSize);

                var drives = new List<DriveInfo>();
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady) continue;
                        if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                        drives.Add(d);
                    }
                    catch { }
                }

                foreach (DriveInfo d in drives)
                {
                    string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "本地磁盘" : d.VolumeLabel;
                    var item = new ShortcutItem
                    {
                        DisplayName = d.Name.TrimEnd('\\') + "  " + label,
                        Path = d.RootDirectory.FullName,
                        IsFolder = true
                    };

                    var tile = new ShortcutTile(item, tileWidth, _s.ShortcutIconSize, _s.ShortcutNameFontSize, font);
                    string root = item.Path;
                    tile.Activated += (s, e) => ShowFolder(root);
                    item.Tile = tile;
                    AttachTileMenu(tile);
                    _folderTiles.Add(tile);
                    FolderPanel.Children.Add(tile);

                    IconLoader.GetAsync(root, iconSize, bitmap =>
                    {
                        item.Icon = bitmap;
                        tile.SetIcon(bitmap);
                    });
                }

                FolderEmpty.Visibility = drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                FolderStatus.Text = drives.Count + " 个磁盘";
                SetBrowseMode(true);
                FolderScroll.ScrollToTop();
            }
            catch (Exception ex)
            {
                SettingsStore.Log("硬盘模式失败: " + ex.Message);
            }
        }

        /// <summary>文件夹浏览时把主列表整块收起来，避免两层内容叠在一起</summary>
        private void SetBrowseMode(bool browsing)
        {
            FolderLayer.Visibility = browsing ? Visibility.Visible : Visibility.Collapsed;
            SearchRow.Visibility = browsing ? Visibility.Collapsed : Visibility.Visible;
            ShortcutArea.Visibility = browsing ? Visibility.Collapsed : Visibility.Visible;
            MainFooter.Visibility = browsing ? Visibility.Collapsed : Visibility.Visible;
        }

        private void FolderBack_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_folderPath))
            {
                HideFolder();
                return;
            }

            if (!string.Equals(_folderPath, _folderRoot, StringComparison.OrdinalIgnoreCase))
            {
                DirectoryInfo parent = Directory.GetParent(_folderPath);
                if (parent != null)
                {
                    ShowFolder(parent.FullName);
                    return;
                }
            }

            HideFolder();
        }

        private void FolderExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_folderPath)) return;

            try
            {
                Process.Start(new ProcessStartInfo(_folderPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                SettingsStore.Log("资源管理器打开目录失败: " + ex.Message);
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _folderPath + "\"")
                    {
                        UseShellExecute = false
                    });
                }
                catch
                {
                    // 两种都失败就只能留在内置视图里
                }
            }
        }

        private void LoadIconsAsync()
        {
            int size = (int)Math.Max(32, _s.ShortcutIconSize);

            foreach (ShortcutItem item in _items.Where(i => i.Icon == null).ToList())
            {
                ShortcutItem captured = item;
                IconLoader.GetAsync(captured.Path, size, bitmap =>
                {
                    captured.Icon = bitmap;
                    if (captured.Tile is ShortcutTile tile) tile.SetIcon(bitmap);
                });
            }
        }

        private void ApplyFilter()
        {
            string query = (SearchBox.Text ?? string.Empty).Trim();
            bool anyVisible = false;

            ApplyTileVisibility();
            anyVisible = _tiles.Any(t => t.Visibility == Visibility.Visible);

            SearchHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (_tiles.Count == 0)
            {
                EmptyHint.Text = "桌面还没有可收纳的项目\r\n把快捷方式放到桌面，这里会自动出现";
                EmptyHint.Visibility = Visibility.Visible;
            }
            else if (!anyVisible)
            {
                EmptyHint.Text = "没有匹配「" + query + "」的项目";
                EmptyHint.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyHint.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateStatus()
        {
            StatusText.Text = _items.Count == 0
                ? "未发现桌面项目"
                : string.Format("共 {0} 项 · {1} 个文件夹", _items.Count, _items.Count(i => i.IsFolder));
        }

        // ───────────────────────── 拖出到外部 ─────────────────────────

        private void OnTileDragOutDown(object sender, MouseButtonEventArgs e)
        {
            _dragOutTile = FindTile(e.OriginalSource as DependencyObject);
            _dragOutStart = e.GetPosition(ShortcutPanel);
            _dragOutArmed = _dragOutTile != null;
        }

        private void OnTileDragOutMove(object sender, MouseEventArgs e)
        {
            if (!_dragOutArmed || _dragOutTile == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _dragOutArmed = false; return; }

            Point p = e.GetPosition(ShortcutPanel);
            if (Math.Abs(p.X - _dragOutStart.X) < 8 && Math.Abs(p.Y - _dragOutStart.Y) < 8) return;

            _dragOutArmed = false;
            try
            {
                // 中转站已并入 HUD 底带的常驻「文件中转站」，拖动时不再弹浮动窗口
                var data = new DataObject(DataFormats.FileDrop, new[] { _dragOutTile.Item.Path });
                DragDrop.DoDragDrop(_dragOutTile, data, DragDropEffects.Copy | DragDropEffects.Move);
                SettingsStore.Log("拖出: " + _dragOutTile.Item.Path);
            }
            catch (Exception ex)
            {
                SettingsStore.Log("拖出失败: " + ex.Message);
            }
            finally
            {
                _dragOutTile = null;
            }
        }

        private ShortcutTile FindTile(DependencyObject source)
        {
            while (source != null && !(source is ShortcutTile))
                source = VisualTreeHelper.GetParent(source);
            return source as ShortcutTile;
        }

        // ───────────────────────── 底栏按钮 ─────────────────────────

        private void TransitBtn_Click(object sender, RoutedEventArgs e)
        {
            // 中转站已并入 HUD 底带，浮动窗口不再提供
            SettingsStore.Log("中转站按钮：已改为 HUD 底带常驻面板");
        }

        private void RecycleBtn_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); }
            catch (Exception ex) { SettingsStore.Log("打开回收站失败: " + ex.Message); }
        }

        private void CollapseBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseDock();
        }

        // ───────────────────────── 图标右键菜单 ─────────────────────────

        /// <summary>
        /// 磁贴右键菜单：和桌面右键对齐（复制 / 剪切 / 复制路径 / 属性 / 以管理员身份运行），
        /// 再保留原有的打开、定位、重命名、删除到回收站。
        /// </summary>
        private void AttachTileMenu(ShortcutTile tile)
        {
            var menu = new ContextMenu();
            ShortcutItem item = tile.Item;

            MenuItem Make(string header, Action action)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (s, e) => { try { action(); } catch (Exception ex) { SettingsStore.Log("菜单操作失败: " + ex.Message); } };
                return mi;
            }

            MenuItem open = Make("打开", () => Launch(item));
            open.FontWeight = FontWeights.SemiBold;
            menu.Items.Add(open);

            menu.Items.Add(Make("以管理员身份运行", () => LaunchAsAdmin(item)));

            var always = new MenuItem
            {
                Header = "始终以管理员身份运行",
                IsCheckable = true,
                IsChecked = IsAlwaysElevated(item.Path)
            };
            always.Click += (s, e) =>
            {
                try { SetAlwaysElevated(item.Path, always.IsChecked); }
                catch (Exception ex) { SettingsStore.Log("保存提权设置失败: " + ex.Message); }
            };
            menu.Items.Add(always);

            menu.Items.Add(Make("打开所在位置", () => OpenInExplorer(item.Path)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Make("复制", () => CopyToClipboard(item, false)));
            menu.Items.Add(Make("剪切", () => CopyToClipboard(item, true)));
            menu.Items.Add(Make("复制路径", () => CopyPath(item)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Make("重命名…", () => RenameItem(item)));
            menu.Items.Add(Make("属性", () => ShowProperties(item)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Make("删除到回收站", () => DeleteToRecycle(item)));

            DarkMenu.Apply(menu);
            tile.ContextMenu = menu;
        }

        // ───────────────────────── 面板右键菜单（空白处，像桌面那样） ─────────────────────────

        /// <summary>面板空白处的右键菜单：刷新 / 粘贴 / 新建文件夹 / 桌面图标 / 设置 / 退出</summary>
        private ContextMenu BuildPanelMenu()
        {
            var menu = new ContextMenu();

            MenuItem Make(string header, Action action)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (s, e) => { try { action(); } catch (Exception ex) { SettingsStore.Log("面板菜单失败: " + ex.Message); } };
                return mi;
            }

            menu.Items.Add(Make("刷新", () =>
            {
                RefreshShortcuts();
                StatusText.Text = "已重新扫描 · " + DateTime.Now.ToString("HH:mm:ss");
            }));

            menu.Items.Add(Make("粘贴到桌面", PasteFromClipboard));
            menu.Items.Add(Make("新建文件夹", NewFolderOnDesktop));
            menu.Items.Add(new Separator());
            menu.Items.Add(Make("打开桌面文件夹", OpenDesktopFolder));
            menu.Items.Add(Make("硬盘模式", ShowDrives));
            menu.Items.Add(Make("壁纸面板", OpenWallpaperPanel));

            var hideIcons = new MenuItem { Header = "隐藏桌面图标", IsCheckable = true, IsChecked = _s.HideDesktopIcons };
            hideIcons.Click += (s, e) =>
            {
                _s.HideDesktopIcons = hideIcons.IsChecked;
                if (!DesktopIcons.SetVisible(!hideIcons.IsChecked))
                    StatusText.Text = "切换桌面图标失败（找不到桌面列表视图）";
            };
            menu.Items.Add(hideIcons);

            menu.Items.Add(new Separator());
            menu.Items.Add(Make("设置…", OpenSettings));
            menu.Items.Add(Make("退出", () => (Application.Current as App)?.RequestQuit()));

            menu.Opened += (s, e) => hideIcons.IsChecked = _s.HideDesktopIcons;

            DarkMenu.Apply(menu);
            return menu;
        }

        /// <summary>右键「粘贴到桌面」：读剪贴板里的文件列表，按 Preferred DropEffect 决定复制还是移动</summary>
        private void PasteFromClipboard()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList())
                {
                    StatusText.Text = "剪贴板里没有文件";
                    return;
                }

                var list = Clipboard.GetFileDropList();
                var paths = new string[list.Count];
                list.CopyTo(paths, 0);

                ImportToDesktop(paths, ClipboardIsCut());
            }
            catch (Exception ex)
            {
                StatusText.Text = "粘贴失败：" + ex.Message;
                SettingsStore.Log("粘贴失败: " + ex.Message);
            }
        }

        /// <summary>资源管理器「剪切」会写 Preferred DropEffect=2，粘贴时要按移动处理</summary>
        private static bool ClipboardIsCut()
        {
            try
            {
                IDataObject data = Clipboard.GetDataObject();
                if (data == null || !data.GetDataPresent("Preferred DropEffect")) return false;

                if (!(data.GetData("Preferred DropEffect") is MemoryStream stream)) return false;

                byte[] buffer = stream.ToArray();
                return buffer.Length >= 4 && BitConverter.ToInt32(buffer, 0) == 2;
            }
            catch
            {
                return false;
            }
        }

        private void NewFolderOnDesktop()
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string target = MakeUnique(Path.Combine(desktop, "新建文件夹"));
                Directory.CreateDirectory(target);
                RefreshShortcuts();
                StatusText.Text = "已新建：" + Path.GetFileName(target);
            }
            catch (Exception ex)
            {
                StatusText.Text = "新建失败：" + ex.Message;
                SettingsStore.Log("新建文件夹失败: " + ex.Message);
            }
        }

        private void OpenDesktopFolder()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                SettingsStore.Log("打开桌面失败: " + ex.Message);
            }
        }

        private void LaunchAsAdmin(ShortcutItem item)
        {
            string message;
            bool ok = ShellOps.RunAsAdmin(item.Path, out message);
            if (!ok && !string.IsNullOrEmpty(message)) StatusText.Text = message;
        }

        private static bool IsAlwaysElevated(string path)
        {
            AppSettings s = App.Settings;
            if (s == null || s.ElevatedPaths == null || string.IsNullOrEmpty(path)) return false;
            return s.ElevatedPaths.Exists(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        }

        private static void SetAlwaysElevated(string path, bool on)
        {
            AppSettings s = App.Settings;
            if (s == null || string.IsNullOrEmpty(path)) return;

            List<string> list = s.ElevatedPaths;
            if (on)
            {
                if (!list.Exists(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase))) list.Add(path);
            }
            else
            {
                list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            }

            // 换一个新列表实例再赋值：否则 Set() 认为引用没变，不会触发保存
            s.ElevatedPaths = new List<string>(list);   // 触发 PropertyChanged → 0.5 秒后合并写盘
            SettingsStore.Log((on ? "始终提权: " : "取消提权: ") + path);
        }

        private void CopyToClipboard(ShortcutItem item, bool cut)
        {
            if (ShellOps.PutFilesOnClipboard(new[] { item.Path }, cut))
                StatusText.Text = cut ? "已剪切：" + item.DisplayName : "已复制：" + item.DisplayName;
            else
                StatusText.Text = "复制失败";
        }

        private void CopyPath(ShortcutItem item)
        {
            try
            {
                Clipboard.SetText(item.Path);
                StatusText.Text = "已复制路径";
            }
            catch (Exception ex)
            {
                SettingsStore.Log("复制路径失败: " + ex.Message);
            }
        }

        private void ShowProperties(ShortcutItem item)
        {
            if (!ShellOps.ShowProperties(item.Path)) StatusText.Text = "打不开属性对话框";
        }

        private void OpenInExplorer(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
                else
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { SettingsStore.Log("打开所在位置失败: " + ex.Message); }
        }

        private void RenameItem(ShortcutItem item)
        {
            string current = Path.GetFileName(item.Path);
            string input = PromptWindow.Ask(this, "重命名", "新名称（含扩展名）：", current);
            if (string.IsNullOrWhiteSpace(input) || input == current) return;

            try
            {
                string dir = Path.GetDirectoryName(item.Path);
                string target = Path.Combine(dir, input);
                if (File.Exists(target) || Directory.Exists(target))
                {
                    StatusText.Text = "已存在同名项目";
                    return;
                }

                if (Directory.Exists(item.Path)) Directory.Move(item.Path, target);
                else File.Move(item.Path, target);

                SettingsStore.Log("重命名: " + current + " → " + input);
                RefreshShortcuts();
            }
            catch (Exception ex)
            {
                StatusText.Text = "重命名失败：" + ex.Message;
                SettingsStore.Log("重命名失败: " + ex.Message);
            }
        }

        /// <summary>删除到回收站（用 SHFileOperation，不直接删掉）</summary>
        private void DeleteToRecycle(ShortcutItem item)
        {
            // 走系统外壳删除 → 进回收站，可以撤销
            bool ok = Native.DeleteToRecycleBin(item.Path);

            // 双保险：外壳说成功但文件还在，也当失败处理（绝不硬删）
            if (File.Exists(item.Path) || Directory.Exists(item.Path)) ok = false;

            if (!ok)
            {
                StatusText.Text = "删除失败（文件可能被占用）";
                return;
            }

            SettingsStore.Log("已删除到回收站: " + item.Path);
            RefreshShortcuts();
        }

        private void Launch(ShortcutItem item)
        {
            SettingsStore.Log("LAUNCH " + item.Path);

            if (item.IsFolder)
            {
                // 点文件夹直接在面板里展开它的内容（二级菜单），不再弹资源管理器。
                // 要开资源管理器，展开后右上角有「打开文件夹」按钮。
                try
                {
                    ShowFolder(item.Path);
                    SettingsStore.Log("展开文件夹: " + item.Path);
                }
                catch (Exception ex)
                {
                    SettingsStore.Log("展开文件夹失败，退回外壳: " + ex.Message);
                    TryOpenFolderExternal(item.Path);
                }
                return;
            }

            if (!OpenPath(item.Path))
            {
                StatusText.Text = "无法打开：" + item.DisplayName;
                return;
            }

            if (!_pinned) CloseDock();
        }

        /// <summary>
        /// 先试系统外壳；起进程没抛异常不代表真的出窗口，
        /// 800ms 后确认一次，没窗口就直接切到内置文件夹视图。
        /// 低完整性下外壳一定失败、explorer.exe 还会崩出错误框，所以直接走内置视图。
        /// </summary>
        private void TryOpenFolderExternal(string path)
        {
            string integrity = App.Integrity;

            if (integrity == "Low")
            {
                SettingsStore.Log("低权限(Low IL)：跳过系统外壳，直接用内置文件夹视图");
                ShowFolder(path, true);
                return;
            }

            bool started = false;

            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                started = true;
            }
            catch (Exception ex)
            {
                SettingsStore.Log("shell 打开目录失败: " + ex.Message);
            }

            // explorer.exe 不能在高完整性下运行（会 0xc0000142 崩溃），所以只在普通权限时兜底
            if (!started && integrity != "High")
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"")
                    {
                        UseShellExecute = false,
                        WorkingDirectory = path
                    });
                    started = true;
                }
                catch (Exception ex)
                {
                    SettingsStore.Log("explorer 打开目录失败: " + ex.Message);
                }
            }

            if (!started)
            {
                ShowFolder(path, true);
                return;
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();

                if (ExplorerWindowExists(path))
                {
                    if (!_pinned) CloseDock();
                    return;
                }

                SettingsStore.Log("资源管理器没出窗口，切换为内置文件夹视图: " + path);
                ShowFolder(path, true);
            };
            timer.Start();
        }

        /// <summary>枚举顶层窗口，看看有没有为该文件夹打开的资源管理器窗口</summary>
        private static bool ExplorerWindowExists(string folderPath)
        {
            string name;
            try
            {
                name = System.IO.Path.GetFileName(folderPath.TrimEnd('\\'));
            }
            catch
            {
                return false;
            }

            if (string.IsNullOrEmpty(name)) return false;

            bool found = false;
            try
            {
                Native.EnumWindows((h, l) =>
                {
                    if (!Native.IsWindowVisible(h)) return true;

                    var classBuffer = new System.Text.StringBuilder(64);
                    if (Native.GetClassName(h, classBuffer, classBuffer.Capacity) <= 0) return true;

                    string className = classBuffer.ToString();
                    if (className != "CabinetWClass" && className != "ExploreWClass") return true;

                    var titleBuffer = new System.Text.StringBuilder(512);
                    Native.GetWindowText(h, titleBuffer, titleBuffer.Capacity);
                    if (titleBuffer.ToString().IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0) return true;

                    found = true;
                    return false;
                }, IntPtr.Zero);
            }
            catch
            {
                // 枚举失败就当没找到
            }

            return found;
        }

        /// <summary>这个目标要不要提权：用户勾过「始终以管理员身份运行」，或它自己声明需要管理员</summary>
        private static bool ShouldElevate(string path)
        {
            AppSettings s = App.Settings;
            if (s == null) return false;
            if (IsAlwaysElevated(path)) return true;
            return s.AutoElevate && ShellOps.DeclaresAdmin(path);
        }

        /// <summary>打开任意文件（快捷方式、exe、文档都走这条）</summary>
        private static bool OpenPath(string path)
        {
            // 需要管理员的程序先弹 UAC：普通权限硬启会「打得开但用不了」（CPU-Z 这类）
            if (ShouldElevate(path))
            {
                string elevateMessage;
                if (ShellOps.RunAsAdmin(path, out elevateMessage)) return true;

                SettingsStore.Log("提权启动未完成 " + path + "：" + elevateMessage);
                if (!string.IsNullOrEmpty(elevateMessage) && elevateMessage.Contains("取消")) return false;
            }

            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return true;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740)
            {
                // ERROR_ELEVATION_REQUIRED：系统明确说必须提权，弹 UAC 重试
                string message;
                return ShellOps.RunAsAdmin(path, out message);
            }
            catch (Exception ex)
            {
                SettingsStore.Log("启动失败 " + path + ": " + ex.Message);
            }

            // 有些文件类型外壳关联不起来（或低权限下被拦），交给资源管理器代开
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
                return true;
            }
            catch (Exception ex2)
            {
                SettingsStore.Log("启动失败(explorer) " + path + ": " + ex2.Message);
                return false;
            }
        }

        // ───────────────────────── 事件 ─────────────────────────

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (SettingsLayer.Visibility == Visibility.Visible) SettingsLayer.Visibility = Visibility.Collapsed;
            else CloseDock();
            e.Handled = true;
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilter();
        }

        private void RefreshBtn_Click(object sender, RoutedEventArgs e)
        {
            RefreshShortcuts();
            StatusText.Text = "已重新扫描 · " + DateTime.Now.ToString("HH:mm:ss");
        }

        private void OpenDesktopBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                SettingsStore.Log("打开桌面失败: " + ex.Message);
            }
        }

        private void SettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (SettingsLayer.Visibility == Visibility.Visible) SettingsLayer.Visibility = Visibility.Collapsed;
            else OpenSettings();
        }

        private void CloseSettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            SettingsLayer.Visibility = Visibility.Collapsed;
        }

        private void PinBtn_Click(object sender, RoutedEventArgs e)
        {
            _pinned = !_pinned;
            RefreshPinVisual();
        }

        private void QuitBtn_Click(object sender, RoutedEventArgs e)
        {
            (App.Current as App)?.RequestQuit();
        }

        // ───────────────────────── 权限 / 自启修复 ─────────────────────────

        /// <summary>安装到本机（%LOCALAPPDATA%）并重启——低权限最彻底的修复方式</summary>
        private void InstallToLocal_Click(object sender, RoutedEventArgs e)
        {
            (App.Current as App)?.RepairPermissionAndRestart();
        }

        /// <summary>清掉 Low 完整性标签后原地重启</summary>
        private void FixIntegrityLabel_Click(object sender, RoutedEventArgs e)
        {
            if (InstallLocation.ClearLowLabel(AppContext.BaseDirectory) &&
                InstallLocation.ClearLowLabel(Environment.ProcessPath))
            {
                MessageBox.Show(
                    "已清除本程序目录的 Low 完整性标签。\n重启后权限会恢复正常；如果下次启动又是低权限，"
                    + "说明有其他工具在反复写入这个目录的 ACL，建议点『安装到本机』换个位置。",
                    "桌面收纳盒", MessageBoxButton.OK, MessageBoxImage.Information);
                (App.Current as App)?.RepairPermissionAndRestart(restartOnly: true);
            }
            else
            {
                MessageBox.Show("清除标签失败：没有权限修改该目录。请改用『安装到本机』。",
                    "桌面收纳盒", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>修复自启：清掉旧计划任务 / 重复通道，只保留一条</summary>
        private void RepairAutoStart_Click(object sender, RoutedEventArgs e)
        {
            var app = App.Current as App;
            if (app == null) return;

            if (app.RepairAutoStart(out string message))
            {
                _s.StartWithWindows = true;
                _s.AutoStartPreferred = "run";
                MessageBox.Show(
                    "自启已修复：现在只保留「HKCU Run」一条通道，登录时以普通权限启动。\n"
                    + "旧的管理员计划任务已清理（如果还有残留，重启资源管理器或重新登录后生效）。",
                    "桌面收纳盒", MessageBoxButton.OK, MessageBoxImage.Information);
                RebuildSettingsPanel();
            }
            else
            {
                MessageBox.Show("修复失败：" + message, "桌面收纳盒", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>改用计划任务（最高权限，登录后静默启动，不弹 UAC）</summary>
        private void UseScheduledTask_Click(object sender, RoutedEventArgs e)
        {
            var app = App.Current as App;
            if (app == null) return;

            if (app.UseScheduledTask(out string message))
            {
                _s.StartWithWindows = true;
                _s.AutoStartPreferred = "task";
                MessageBox.Show("已改用计划任务自启：登录后会以最高可用权限静默启动。",
                    "桌面收纳盒", MessageBoxButton.OK, MessageBoxImage.Information);
                RebuildSettingsPanel();
            }
            else
            {
                MessageBox.Show("切换失败：" + message, "桌面收纳盒", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
        {
            (App.Current as App)?.OpenDataFolder();
        }

        private void StartWidgetMove_Click(object sender, RoutedEventArgs e)
        {
            (App.Current as App)?.StartWidgetMove();
        }

        private static string CurrentMusicFolder(AppSettings settings)
        {
            return string.IsNullOrWhiteSpace(settings.MusicFolder)
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)
                : settings.MusicFolder;
        }

        private FrameworkElement MusicFolderRow()
        {
            var path = new TextBlock
            {
                Text = CurrentMusicFolder(_s),
                FontSize = 10.5,
                Foreground = MutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 6)
            };

            var button = new Button
            {
                Content = "选择音乐文件夹…",
                Style = (Style)FindResource("GhostButton"),
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            button.Click += (s, e) =>
            {
                try
                {
                    using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
                    {
                        dialog.Description = "选择存放音乐的文件夹（mp3 / wav / m4a 等）";
                        dialog.SelectedPath = CurrentMusicFolder(_s);
                        dialog.ShowNewFolderButton = false;

                        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                        {
                            _s.MusicFolder = dialog.SelectedPath;
                            path.Text = dialog.SelectedPath;
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("选择文件夹失败：" + ex.Message, "桌面收纳盒");
                }
            };

            var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 6) };
            stack.Children.Add(new TextBlock
            {
                Text = "音乐文件夹（播放列表）",
                FontSize = 12.5,
                Foreground = SoftBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            stack.Children.Add(path);
            stack.Children.Add(button);
            return stack;
        }

        private void ResetWidgetPos_Click(object sender, RoutedEventArgs e)
        {
            var defaults = new AppSettings();
            _s.WidgetMarginRight = defaults.WidgetMarginRight;
            _s.WidgetMarginTop = defaults.WidgetMarginTop;
            RebuildSettingsPanel();
        }

        /// <summary>重建设置面板（改完自启方式后刷新显示）</summary>
        private void RebuildSettingsPanel()
        {
            _settingsBuilt = false;
            EnsureSettingsPanel();
        }

        private void ResetSettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            var defaults = new AppSettings();
            _suppress = true;
            try
            {
                _s.FontFamilyName = defaults.FontFamilyName;
                _s.ClockFontSize = defaults.ClockFontSize;
                _s.WeatherFontSize = defaults.WeatherFontSize;
                _s.ShortcutNameFontSize = defaults.ShortcutNameFontSize;
                _s.ShortcutIconSize = defaults.ShortcutIconSize;
                _s.PanelWidth = defaults.PanelWidth;
                _s.PanelOpacity = defaults.PanelOpacity;
                _s.GlassEffect = defaults.GlassEffect;
                _s.TransparentEffect = defaults.TransparentEffect;
                _s.Lod = defaults.Lod;
                _s.ShowSeconds = defaults.ShowSeconds;
                _s.Use24Hour = defaults.Use24Hour;
                _s.ShowWeather = defaults.ShowWeather;
                _s.WeatherCity = defaults.WeatherCity;
                _s.UseCelsius = defaults.UseCelsius;
                _s.EdgeTriggerWidth = defaults.EdgeTriggerWidth;
                _s.AutoHideDelayMs = defaults.AutoHideDelayMs;
                _s.ShowEdgeTab = defaults.ShowEdgeTab;
                _s.WidgetEnabled = defaults.WidgetEnabled;
                _s.WidgetLod = defaults.WidgetLod;
                _s.WidgetFontFamilyName = defaults.WidgetFontFamilyName;
                _s.WidgetFontSize = defaults.WidgetFontSize;
                _s.WidgetMarginRight = defaults.WidgetMarginRight;
                _s.WidgetMarginTop = defaults.WidgetMarginTop;
                _s.InfoHudEnabled = defaults.InfoHudEnabled;
                _s.InfoHudShowPerf = defaults.InfoHudShowPerf;
                _s.InfoHudShowMusic = defaults.InfoHudShowMusic;
                _s.InfoHudFontSize = defaults.InfoHudFontSize;
                _s.InfoHudScale = defaults.InfoHudScale;
                _s.MusicFolder = defaults.MusicFolder;
                _s.HideDesktopIcons = false;
                _s.StartWithWindows = false;
            }
            finally
            {
                _suppress = false;
            }

            DesktopIcons.RestoreIfHidden();
            AutoStart.Disable(out _);
            if (App.Current is App app) app.SyncEdgeTab();

            _settingsBuilt = true;
            BuildSettingsPanel();
            ApplySettings(true);
            _ = RefreshWeatherAsync(true);
        }

        // ───────────────────────── 设置面板（代码构建，便于逐项即时生效）─────────────────────────

        private TextBlock SectionLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Solid(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 16, 0, 8)
            };
        }

        private FrameworkElement SliderRow(string label, double min, double max, double value,
            string suffix, Action<double> onChanged, string format = "0.#")
        {
            var valueText = new TextBlock
            {
                Text = value.ToString(format, CultureInfo.InvariantCulture) + suffix,
                FontSize = 11.5,
                Foreground = MutedBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            var header = new Grid();
            header.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = SoftBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            header.Children.Add(valueText);

            var slider = new Slider
            {
                Minimum = min,
                Maximum = max,
                Value = value,
                Focusable = false,
                Margin = new Thickness(0, 2, 0, 0)
            };
            slider.ValueChanged += (s, e) =>
            {
                valueText.Text = e.NewValue.ToString(format, CultureInfo.InvariantCulture) + suffix;
                onChanged(e.NewValue);
            };

            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            stack.Children.Add(header);
            stack.Children.Add(slider);
            return stack;
        }

        private FrameworkElement CheckRow(string label, bool value, Action<bool> onChanged)
        {
            var box = new CheckBox
            {
                Content = label,
                IsChecked = value,
                FontSize = 12.5,
                Foreground = SoftBrush,
                Margin = new Thickness(0, 5, 0, 5),
                VerticalContentAlignment = VerticalAlignment.Center,
                Focusable = false
            };
            box.Checked += (s, e) => onChanged(true);
            box.Unchecked += (s, e) => onChanged(false);
            return box;
        }

        private FrameworkElement FontPickRow()
        {
            return FontPickRow("字体", _s.FontFamilyName, v => _s.FontFamilyName = v);
        }

        /// <summary>字体下拉：主界面和壁纸组件各用一份</summary>
        private FrameworkElement FontPickRow(string title, string current, Action<string> apply)
        {
            var combo = new ComboBox
            {
                Style = (Style)FindResource("DarkCombo"),
                Height = 32,
                FontSize = 12.5,
                MaxDropDownHeight = 320,
                Margin = new Thickness(0, 0, 0, 12)
            };

            ComboBoxItem selected = null;
            foreach (FontFamily family in Fonts.SystemFontFamilies.OrderBy(f => f.Source, StringComparer.CurrentCulture))
            {
                var item = new ComboBoxItem
                {
                    Content = family.Source,
                    FontFamily = family,
                    FontSize = 13,
                    Padding = new Thickness(6, 3, 6, 3)
                };
                combo.Items.Add(item);
                if (string.Equals(family.Source, current, StringComparison.OrdinalIgnoreCase))
                    selected = item;
            }

            if (selected != null) combo.SelectedItem = selected;

            combo.SelectionChanged += (s, e) =>
            {
                if (_suppress) return;
                if (combo.SelectedItem is ComboBoxItem item && item.Content is string name)
                    apply(name);
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                Foreground = SoftBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            stack.Children.Add(combo);
            return stack;
        }

        private FrameworkElement LodRow()
        {
            return LodRow("信息层级（LOD）", _s.Lod, _lodButtons, v => _s.Lod = v, RefreshLodVisual);
        }

        private FrameworkElement WidgetLodRow()
        {
            return LodRow("显示层级（时间 / +日期 / +星期）", _s.WidgetLod, _widgetLodButtons,
                v => _s.WidgetLod = v, RefreshWidgetLodVisual);
        }

        private FrameworkElement LodRow(string title, int current, List<Button> buttons,
            Action<int> apply, Action refresh)
        {
            var grid = new UniformGrid { Columns = 3 };
            buttons.Clear();

            string[] labels = { "简洁", "标准", "丰富" };
            for (int i = 1; i <= 3; i++)
            {
                int lod = i;
                var button = new Button
                {
                    Content = labels[i - 1],
                    Style = (Style)FindResource("GhostButton"),
                    Height = 32,
                    Margin = new Thickness(i == 1 ? 0 : 6, 0, 0, 0)
                };
                button.Click += (s, e) =>
                {
                    apply(lod);
                    refresh();
                };
                buttons.Add(button);
                grid.Children.Add(button);
            }

            refresh();

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                Foreground = SoftBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            stack.Children.Add(grid);
            return stack;
        }

        private void RefreshLodVisual()
        {
            ApplyLodVisual(_lodButtons, _s.Lod);
        }

        private void RefreshWidgetLodVisual()
        {
            ApplyLodVisual(_widgetLodButtons, _s.WidgetLod);
        }

        private static void ApplyLodVisual(List<Button> buttons, int activeLod)
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                bool active = (i + 1) == activeLod;
                buttons[i].Background = active ? AccentBrush : Solid(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
                buttons[i].Foreground = active ? Solid(Color.FromRgb(0x1A, 0x1D, 0x24)) : SoftBrush;
                buttons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private FrameworkElement CityRow()
        {
            var textBox = new TextBox
            {
                Text = _s.WeatherCity,
                Height = 32,
                FontSize = 12.5,
                Foreground = SoftBrush,
                CaretBrush = SoftBrush,
                Background = Solid(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
                BorderBrush = Solid(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };

            var apply = new Button
            {
                Content = "应用",
                Style = (Style)FindResource("GhostButton"),
                Height = 32,
                Margin = new Thickness(8, 0, 0, 0),
                Width = 58
            };

            Action commit = () =>
            {
                string value = (textBox.Text ?? string.Empty).Trim();
                if (value.Length > 0) _s.WeatherCity = value;
                _ = RefreshWeatherAsync(true);
            };

            apply.Click += (s, e) => commit();
            textBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    commit();
                    e.Handled = true;
                }
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(textBox, 0);
            Grid.SetColumn(apply, 1);
            row.Children.Add(textBox);
            row.Children.Add(apply);

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "城市（支持中文/英文，如 杭州、Tokyo）",
                FontSize = 12.5,
                Foreground = SoftBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            stack.Children.Add(row);
            stack.Children.Add(new TextBlock
            {
                Text = "数据来源 Open-Meteo，无需 API Key",
                FontSize = 10.5,
                Foreground = Solid(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 6, 0, 0)
            });
            return stack;
        }

        /// <summary>设置页顶部：权限状态 + 修复按钮</summary>
        private FrameworkElement PermissionSection()
        {
            bool low = App.IsLowIntegrity;
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };

            var border = new Border
            {
                Background = new SolidColorBrush(low
                    ? Color.FromArgb(0x33, 0xFF, 0x8A, 0x5C)
                    : Color.FromArgb(0x1F, 0x7A, 0xD0, 0x9A)),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 0, 0, 8)
            };

            string title = low ? "⚠ 当前是低权限模式（Low IL）" : "✓ 权限正常 · " + App.Integrity;
            string body = low
                ? "托盘、开机自启、隐藏桌面图标、用资源管理器打开文件夹都会被系统拒绝。\n"
                  + "真正的原因通常不是杀毒软件，而是程序所在目录被打了 Low 完整性标签"
                  + "（从下载目录、沙箱/解压工具目录直接运行最常见）。换到本机目录即可根治。"
                : "程序位置：" + (InstallLocation.IsRunningInstalled ? InstallLocation.Root : AppContext.BaseDirectory);

            border.Child = new TextBlock
            {
                Text = title + "\n" + body,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 17,
                Foreground = new SolidColorBrush(low
                    ? Color.FromArgb(0xF0, 0xFF, 0xD9, 0x9A)
                    : Color.FromArgb(0xD9, 0xC9, 0xF0, 0xDD))
            };

            stack.Children.Add(border);

            if (low || !InstallLocation.IsRunningInstalled)
            {
                stack.Children.Add(SmallButton(
                    low ? "安装到本机并重启（推荐）" : "安装到本机（%LOCALAPPDATA%）",
                    InstallToLocal_Click));
            }

            if (low)
                stack.Children.Add(SmallButton("只清除 Low 标签并重启", FixIntegrityLabel_Click));

            stack.Children.Add(SmallButton("打开数据 / 日志目录", OpenDataFolder_Click));

            return stack;
        }

        private Button SmallButton(string text, RoutedEventHandler handler)
        {
            var button = new Button
            {
                Content = text,
                Style = (Style)FindResource("GhostButton"),
                Height = 30,
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 6)
            };

            button.Click += handler;
            return button;
        }

        private FrameworkElement Note(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Solid(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 1, 0, 1)
            };
        }

        private FrameworkElement ButtonRow(string leftText, RoutedEventHandler left,
            string rightText, RoutedEventHandler right)
        {
            var grid = new Grid { Margin = new Thickness(0, 8, 0, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var leftButton = new Button
            {
                Content = leftText,
                Style = (Style)FindResource("GhostButton"),
                Height = 30,
                FontSize = 11,
                Margin = new Thickness(0, 0, 4, 0)
            };
            leftButton.Click += left;

            var rightButton = new Button
            {
                Content = rightText,
                Style = (Style)FindResource("GhostButton"),
                Height = 30,
                FontSize = 11,
                Margin = new Thickness(4, 0, 0, 0)
            };
            rightButton.Click += right;

            Grid.SetColumn(leftButton, 0);
            Grid.SetColumn(rightButton, 1);
            grid.Children.Add(leftButton);
            grid.Children.Add(rightButton);
            return grid;
        }

        private void BuildSettingsPanel()
        {
            bool previous = _suppress;
            _suppress = true;

            try
            {
                var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };

                // 权限状态：一眼看清哪些功能被系统限制，以及一键修复
                panel.Children.Add(PermissionSection());

                panel.Children.Add(SectionLabel("外观"));
                panel.Children.Add(FontPickRow());
                panel.Children.Add(SliderRow("时钟字号", 18, 64, _s.ClockFontSize, " pt", v => _s.ClockFontSize = v));
                panel.Children.Add(SliderRow("天气字号", 10, 26, _s.WeatherFontSize, " pt", v => _s.WeatherFontSize = v));
                panel.Children.Add(SliderRow("快捷方式名称字号", 9, 18, _s.ShortcutNameFontSize, " pt", v => _s.ShortcutNameFontSize = v));
                panel.Children.Add(SliderRow("快捷方式图标尺寸", 28, 64, _s.ShortcutIconSize, " px", v => _s.ShortcutIconSize = v));
                panel.Children.Add(LodRow());

                panel.Children.Add(SectionLabel("布局与行为"));
                panel.Children.Add(SliderRow("面板宽度", 340, 560, _s.PanelWidth, " px", v => _s.PanelWidth = Math.Round(v)));
                panel.Children.Add(SliderRow("蒙层浓度", 0.0, 1.0, _s.PanelOpacity, "", v => _s.PanelOpacity = v, "0.00"));
                panel.Children.Add(CheckRow("毛玻璃背景（实时模糊桌面）", _s.GlassEffect, v => _s.GlassEffect = v));
                panel.Children.Add(CheckRow("透明效果（不截屏，桌面实时透出）", _s.TransparentEffect, v => _s.TransparentEffect = v));
                panel.Children.Add(Note("透明效果开启后忽略毛玻璃：面板不再截取桌面，背后真实的窗口、动态壁纸直接透出来，只用「蒙层浓度」压暗。"));
                panel.Children.Add(SliderRow("左边缘触发宽度", 1, 16, _s.EdgeTriggerWidth, " px", v => _s.EdgeTriggerWidth = (int)Math.Round(v)));
                panel.Children.Add(SliderRow("自动收起延迟", 200, 3000, _s.AutoHideDelayMs, " ms", v => _s.AutoHideDelayMs = (int)(Math.Round(v / 50.0) * 50)));
                panel.Children.Add(CheckRow("显示秒", _s.ShowSeconds, v => _s.ShowSeconds = v));
                panel.Children.Add(CheckRow("24 小时制", _s.Use24Hour, v => _s.Use24Hour = v));
                panel.Children.Add(CheckRow("显示天气", _s.ShowWeather, v => _s.ShowWeather = v));
                panel.Children.Add(CheckRow("仅在桌面生效（前台是其它软件时不弹出）", _s.OnlyOnDesktop, v => _s.OnlyOnDesktop = v));
                panel.Children.Add(CheckRow("显示左边缘提示条", _s.ShowEdgeTab, v => _s.ShowEdgeTab = v));

                panel.Children.Add(SectionLabel("桌面收纳"));
                panel.Children.Add(CheckRow("隐藏桌面图标（让桌面只剩这个收纳盒）", _s.HideDesktopIcons, v =>
                {
                    _s.HideDesktopIcons = v;
                    if (!DesktopIcons.SetVisible(!v))
                        SettingsStore.Log("隐藏桌面图标失败：找不到桌面列表视图");
                }));
                panel.Children.Add(SectionLabel("开机自启"));
                panel.Children.Add(CheckRow("开机自动启动", _s.StartWithWindows, v =>
                {
                    _s.StartWithWindows = v;

                    if (v)
                    {
                        AutoStartMode mode = string.Equals(_s.AutoStartPreferred, "task", StringComparison.OrdinalIgnoreCase)
                            ? AutoStartMode.Task
                            : AutoStartMode.RunKey;

                        if (!AutoStart.Enable(mode, out string enableMessage))
                        {
                            MessageBox.Show("开启自启失败：\n" + enableMessage, "桌面收纳盒",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                            _s.StartWithWindows = false;
                            RebuildSettingsPanel();
                        }

                        return;
                    }

                    // 关不掉（计划任务需要管理员授权被取消）就把开关恢复，别显示成"已关闭"
                    if (!AutoStart.Disable(out string disableMessage))
                    {
                        MessageBox.Show(disableMessage + "\n\n可以点下面的『修复自启』用管理员权限清理。",
                            "桌面收纳盒", MessageBoxButton.OK, MessageBoxImage.Warning);
                        _s.StartWithWindows = true;
                        RebuildSettingsPanel();
                    }
                }));

                panel.Children.Add(Note("当前通道：" + AutoStart.Describe()));
                panel.Children.Add(Note("指向：" + AutoStart.TargetExe));

                panel.Children.Add(ButtonRow(
                    "修复自启（清理重复通道）", RepairAutoStart_Click,
                    "改用计划任务（最高权限）", UseScheduledTask_Click));

                panel.Children.Add(SectionLabel("壁纸时间（右上角）"));
                panel.Children.Add(CheckRow("显示壁纸时间", _s.WidgetEnabled, v => _s.WidgetEnabled = v));
                panel.Children.Add(FontPickRow(
                    "时间字体",
                    string.IsNullOrWhiteSpace(_s.WidgetFontFamilyName) ? _s.FontFamilyName : _s.WidgetFontFamilyName,
                    v => _s.WidgetFontFamilyName = v));
                panel.Children.Add(SliderRow("时间字号", 18, 140, _s.WidgetFontSize, " pt", v => _s.WidgetFontSize = v));
                panel.Children.Add(WidgetLodRow());
                panel.Children.Add(SliderRow("距右边", 0, 2400, _s.WidgetMarginRight, " px", v => _s.WidgetMarginRight = Math.Round(v)));
                panel.Children.Add(SliderRow("距顶部", 0, 1400, _s.WidgetMarginTop, " px", v => _s.WidgetMarginTop = Math.Round(v)));
                panel.Children.Add(ButtonRow("拖动定位（鼠标直接拖）", StartWidgetMove_Click, "回到右上角", ResetWidgetPos_Click));
                panel.Children.Add(Note("无底板、直接压在壁纸上，只在桌面显示（被窗口挡住、点击穿透）。字号拉大后日期/星期等比放大。"));

                panel.Children.Add(SectionLabel("壁纸信息（左下角）"));
                panel.Children.Add(CheckRow("显示左下角信息条", _s.InfoHudEnabled, v => _s.InfoHudEnabled = v));
                panel.Children.Add(CheckRow("CPU / RAM / GPU", _s.InfoHudShowPerf, v => _s.InfoHudShowPerf = v));
                panel.Children.Add(CheckRow("正在播放的音乐", _s.InfoHudShowMusic, v => _s.InfoHudShowMusic = v));
                panel.Children.Add(SliderRow("整体大小", 60, 220, _s.InfoHudScale * 100, " %",
                    v => _s.InfoHudScale = Math.Round(v) / 100.0, "0"));
                panel.Children.Add(MusicFolderRow());
                panel.Children.Add(Note("音乐：左下角优先显示本地列表里点开的歌；没有本地曲目时显示系统「正在播放」（浏览器、Spotify、网易云等）。进度条可以直接拖，点 ♪ 右边的列表按钮打开播放列表。"));

                panel.Children.Add(SectionLabel("天气"));

                panel.Children.Add(CityRow());
                panel.Children.Add(new Border { Height = 10 });
                panel.Children.Add(CheckRow("摄氏（取消则显示华氏）", _s.UseCelsius, v =>
                {
                    _s.UseCelsius = v;
                    _ = RefreshWeatherAsync(true);
                }));

                panel.Children.Add(new Border { Height = 14 });

                var quitButton = new Button
                {
                    Content = "退出程序",
                    Style = (Style)FindResource("GhostButton"),
                    Height = 30,
                    Margin = new Thickness(0, 6, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Width = 96
                };
                quitButton.Click += (s, e) => (App.Current as App)?.RequestQuit();
                panel.Children.Add(quitButton);

                SettingsScroll.Content = panel;
            }
            finally
            {
                _suppress = previous;
            }
        }
    }
}
