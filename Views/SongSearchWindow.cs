using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace DesktopDock.Views
{
    /// <summary>
    /// 底带播放器上方的「歌曲搜索」小窗。
    /// HUD 是桌面级窗口、收不到键盘，所以输入放在这个小窗里，边打边过滤下面的播放列表。
    /// </summary>
    public sealed class SongSearchWindow : Window
    {
        private static SongSearchWindow _instance;

        private readonly TextBox _input;
        private readonly TextBlock _placeholder;
        private InfoWindow _owner;

        public static void ShowFor(InfoWindow owner, double anchorRightDip, double anchorTopDip, string initial)
        {
            if (_instance == null) _instance = new SongSearchWindow();

            SongSearchWindow w = _instance;
            w._owner = owner;

            w.Left = Math.Max(8, anchorRightDip - w.Width);
            w.Top = Math.Max(8, anchorTopDip - w.Height - 10);

            w._input.Text = initial ?? "";
            w._placeholder.Visibility = string.IsNullOrEmpty(w._input.Text) ? Visibility.Visible : Visibility.Collapsed;

            w.Show();
            w.Activate();
            w._input.Focus();
            Keyboard.Focus(w._input);
            w._input.SelectAll();
        }

        private SongSearchWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = 380;
            Height = 86;

            var border = new Border
            {
                Background = Solid("#F7F5EF"),
                BorderBrush = Solid("#2E1A1C18"),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 20,
                    ShadowDepth = 4,
                    Direction = 270,
                    Color = Colors.Black,
                    Opacity = 0.18
                }
            };

            var grid = new Grid { Margin = new Thickness(18, 12, 18, 10) };
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var host = new Grid();
            _input = new TextBox
            {
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 17,
                Foreground = Solid("#1A1C18"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CaretBrush = Solid("#1A1C18"),
                Padding = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _input.TextChanged += (s, e) =>
            {
                _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _owner?.SetSongFilter(_input.Text);
            };
            host.Children.Add(_input);

            _placeholder = new TextBlock
            {
                Text = "搜索歌曲名…",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 17,
                Foreground = Solid("#A6A89C"),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            host.Children.Add(_placeholder);
            grid.Children.Add(host);

            var hint = new TextBlock
            {
                Text = "边打边过滤下方面板 · ESC 关闭（搜索词会保留）",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 7.5,
                Foreground = Solid("#A6A89C"),
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(hint, 1);
            grid.Children.Add(hint);

            border.Child = grid;
            Content = border;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Hide();
                    e.Handled = true;
                }
            };
            Deactivated += (s, e) => Hide();
        }

        private static Brush Solid(string hex)
        {
            string s = hex.TrimStart('#');
            byte a = 255;
            if (s.Length == 8)
            {
                a = Convert.ToByte(s.Substring(0, 2), 16);
                s = s.Substring(2);
            }
            var brush = new SolidColorBrush(Color.FromArgb(a,
                Convert.ToByte(s.Substring(0, 2), 16),
                Convert.ToByte(s.Substring(2, 2), 16),
                Convert.ToByte(s.Substring(4, 2), 16)));
            brush.Freeze();
            return brush;
        }
    }
}
