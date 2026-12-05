using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DesktopDock.Views
{
    /// <summary>
    /// 壁纸控制面板：自己写一个窗口，内嵌 local_mirror 的 /panel 页面。
    /// 打开前会确保 8099 服务在跑（没跑就用 node 起一个，不开黑窗）。
    /// </summary>
    public sealed class WallpaperPanelWindow : Window
    {
        private static WallpaperPanelWindow _instance;

        private const int Port = 8099;
        private readonly string _mirrorDir;
        private readonly WebView2 _web;
        private readonly TextBlock _status;

        private static readonly Brush Paper = Frozen("#F6F3EA");
        private static readonly Brush Ink = Frozen("#1A1C18");
        private static readonly Brush Dim = Frozen("#6C6F64");
        private static readonly Brush Faint = Frozen("#9A9D92");
        private static readonly Brush Rule = Frozen("#D9D4C6");

        private static Brush Frozen(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        private WallpaperPanelWindow(string mirrorDir)
        {
            _mirrorDir = mirrorDir;

            Title = "壁纸控制 WALLPAPER";
            Width = 760;
            Height = 900;
            MinWidth = 520;
            MinHeight = 560;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Topmost = true;
            Background = Paper;
            ShowInTaskbar = true;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

            var header = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = Rule,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(14, 0, 8, 0)
            };
            header.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed) DragMove();
            };

            var headerGrid = new Grid();
            var title = new TextBlock
            {
                Text = "壁纸控制  WALLPAPER",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = Ink,
                VerticalAlignment = VerticalAlignment.Center
            };
            var close = new Button
            {
                Content = "\uE711",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 10,
                Width = 28,
                Height = 24,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Dim,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            close.Click += (s, e) => Hide();
            headerGrid.Children.Add(title);
            headerGrid.Children.Add(close);
            header.Child = headerGrid;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            _web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xF6, 0xF3, 0xEA) };
            var host = new Border
            {
                BorderBrush = Rule,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = _web
            };
            Grid.SetRow(host, 1);
            root.Children.Add(host);

            _status = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 8.5,
                Foreground = Faint,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 14, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(_status, 2);
            root.Children.Add(_status);

            Content = root;
            Loaded += async (s, e) =>
            {
                PlaceOnScreen();
                await BootAsync();
            };
            Closed += (s, e) => _instance = null;
        }

        public static void Toggle(string mirrorDir)
        {
            if (_instance != null)
            {
                if (_instance.IsVisible) _instance.Hide();
                else _instance.Show();
                return;
            }

            _instance = new WallpaperPanelWindow(mirrorDir);
            _instance.Show();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        private void PlaceOnScreen()
        {
            PresentationSource source = PresentationSource.FromVisual(this);
            double dpi = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            if (dpi <= 0) dpi = 1;

            double screenW = GetSystemMetrics(0) / dpi;
            double screenH = GetSystemMetrics(1) / dpi;

            Width = Math.Min(760, screenW - 80);
            Height = Math.Min(900, screenH - 80);
            Left = Math.Max(0, (screenW - Width) / 2);
            Top = Math.Max(0, (screenH - Height) / 2);
        }
        private async Task BootAsync()
        {
            _status.Text = "检查壁纸服务 127.0.0.1:" + Port + " …";

            if (!PortOpen())
            {
                if (!StartServer())
                {
                    _status.Text = "启动失败：找不到 node 或 serve.mjs（" + _mirrorDir + "）";
                    return;
                }

                for (int i = 0; i < 40 && !PortOpen(); i++) await Task.Delay(200);
            }

            if (!PortOpen())
            {
                _status.Text = "服务未就绪：请检查 " + Port + " 端口";
                return;
            }

            try
            {
                string dataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DesktopDock", "webview2");
                Directory.CreateDirectory(dataDir);

                var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
                await _web.EnsureCoreWebView2Async(env);
                _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
                _web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _web.CoreWebView2.Settings.IsZoomControlEnabled = true;

                // 面板用 all:unset 清掉了按钮行高，中文字在 WebView2 里会被切掉半截；
                // 这里只补行高与列表间距，不改它的逻辑和配色。
                await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                    "window.addEventListener('DOMContentLoaded',function(){" +
                    "var s=document.createElement('style');" +
                    "s.textContent='button,label.file{line-height:1.5 !important;padding-top:7px !important;padding-bottom:7px !important;} .list{gap:5px !important;}';" +
                    "document.head.appendChild(s);});");

                _web.Source = new Uri("http://127.0.0.1:" + Port + "/panel");
                _status.Text = "已连接 · 左边动画 / 右边表情，点一下立刻切换";
            }
            catch (Exception ex)
            {
                _status.Text = "面板加载失败：" + ex.Message;
            }
        }

        private static bool PortOpen()
        {
            try
            {
                using (var client = new TcpClient())
                {
                    Task connect = client.ConnectAsync("127.0.0.1", Port);
                    if (!connect.Wait(400)) return false;
                    return client.Connected;
                }
            }
            catch { return false; }
        }

        private bool StartServer()
        {
            try
            {
                string serve = Path.Combine(_mirrorDir, "serve.mjs");
                if (!File.Exists(serve)) return false;

                var psi = new ProcessStartInfo
                {
                    FileName = "node",
                    Arguments = "\"" + serve + "\" " + Port,
                    WorkingDirectory = _mirrorDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                _status.Text = "启动 node 失败：" + ex.Message;
                return false;
            }
        }
    }
}
