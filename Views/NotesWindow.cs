using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DesktopDock.Views
{
    /// <summary>纸色便签：多行文本，自动保存到 %APPDATA%\DesktopDock\notes.txt</summary>
    public sealed class NotesWindow : Window
    {
        private static NotesWindow _instance;

        private readonly TextBox _box;
        private readonly TextBlock _status;
        private readonly DispatcherTimer _save;
        private bool _loaded;

        private static string FilePath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopDock");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "notes.txt");
            }
        }

        public static void ShowWindow()
        {
            if (_instance == null) _instance = new NotesWindow();
            _instance.LoadOnce();
            _instance.Show();
            _instance.Activate();
            _instance._box.Focus();
            Keyboard.Focus(_instance._box);
        }

        private NotesWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = 420;
            Height = 460;

            var border = new Border
            {
                Background = Solid("#F7F5EF"),
                BorderBrush = Solid("#2E1A1C18"),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 24,
                    ShadowDepth = 6,
                    Direction = 270,
                    Color = Colors.Black,
                    Opacity = 0.2
                }
            };

            var grid = new Grid { Margin = new Thickness(20, 14, 20, 12) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            grid.Children.Add(new TextBlock
            {
                Text = "便签  NOTES",
                FontFamily = new FontFamily("Noto Serif SC"),
                FontSize = 12,
                Foreground = Solid("#1A1C18"),
                Margin = new Thickness(0, 0, 0, 10)
            });

            _box = new TextBox
            {
                FontFamily = new FontFamily("Noto Serif SC"),
                FontSize = 14,
                Foreground = Solid("#1A1C18"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CaretBrush = Solid("#1A1C18"),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Top
            };
            _box.TextChanged += (s, e) =>
            {
                if (!_loaded) return;
                _status.Text = "保存中…";
                _save.Stop();
                _save.Start();
            };
            _box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
            };
            Grid.SetRow(_box, 1);
            grid.Children.Add(_box);

            _status = new TextBlock
            {
                Text = "自动保存 · ESC 关闭",
                FontFamily = new FontFamily("Inter"),
                FontSize = 7.5,
                Foreground = Solid("#A6A89C"),
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(_status, 2);
            grid.Children.Add(_status);

            border.Child = grid;
            Content = border;

            _save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _save.Tick += (s, e) =>
            {
                _save.Stop();
                SaveNow();
            };

            Deactivated += (s, e) => Hide();
            Closing += (s, e) => SaveNow();
        }

        private void LoadOnce()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(FilePath)) _box.Text = File.ReadAllText(FilePath);
            }
            catch { }
            _status.Text = "自动保存 · ESC 关闭";
        }

        private void SaveNow()
        {
            try
            {
                File.WriteAllText(FilePath, _box.Text ?? "");
                _status.Text = "已保存 · " + DateTime.Now.ToString("HH:mm:ss");
            }
            catch (Exception ex)
            {
                _status.Text = "保存失败: " + ex.Message;
            }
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
