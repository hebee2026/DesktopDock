using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DesktopDock.Views
{
    /// <summary>
    /// 纸色便签：多行文本自动保存；右侧「历史」栏保留最近 10 个版本，点一条恢复。
    /// 窗口可拖动。
    /// </summary>
    public sealed class NotesWindow : Window
    {
        private static NotesWindow _instance;

        private sealed class Version
        {
            public string Time { get; set; } = "";
            public string Text { get; set; } = "";
        }

        private readonly TextBox _box;
        private readonly TextBlock _status;
        private readonly DispatcherTimer _save;
        private readonly StackPanel _historyList;
        private readonly Border _historyPanel;
        private readonly List<Version> _history = new List<Version>();
        private bool _loaded;
        private bool _historyOpen;
        private bool _restoring;

        private static string Dir
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopDock");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string FilePath => Path.Combine(Dir, "notes.txt");
        private static string HistoryPath => Path.Combine(Dir, "notes-history.json");

        public static void ShowWindow()
        {
            if (_instance == null) _instance = new NotesWindow();
            _instance.LoadOnce();
            _instance.Show();
            TopmostFix.Apply(_instance);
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
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = 440;
            Height = 500;
            Left = Math.Max(40, (SystemParameters.WorkArea.Width - Width) / 2);
            Top = Math.Max(40, (SystemParameters.WorkArea.Height - Height) / 2);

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

            var outer = new Grid();
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var main = new Grid { Margin = new Thickness(18, 12, 16, 12) };
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new Grid { Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent };
            head.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Left) { try { DragMove(); } catch { } }
            };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock
            {
                Text = "便签  NOTES",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 12,
                Foreground = Solid("#1A1C18"),
                VerticalAlignment = VerticalAlignment.Center
            });

            var toggle = new Button
            {
                Content = "历史",
                Width = 48,
                Height = 22,
                FontSize = 8,
                Cursor = Cursors.Hand,
                Focusable = false,
                Background = Brushes.Transparent,
                BorderBrush = Solid("#2E1A1C18"),
                BorderThickness = new Thickness(1),
                Foreground = Solid("#6C6F64")
            };
            toggle.Click += (s, e) => ToggleHistory();
            Grid.SetColumn(toggle, 1);
            head.Children.Add(toggle);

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
                Foreground = Solid("#6C6F64"),
                Margin = new Thickness(6, 0, 0, 0)
            };
            close.Click += (s, e) => Hide();
            Grid.SetColumn(close, 2);
            head.Children.Add(close);
            main.Children.Add(head);

            _box = new TextBox
            {
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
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
                if (!_loaded || _restoring) return;
                _status.Text = "保存中…";
                _save.Stop();
                _save.Start();
            };
            _box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
            };
            Grid.SetRow(_box, 1);
            main.Children.Add(_box);

            _status = new TextBlock
            {
                Text = "自动保存 · ESC 关闭",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 7.5,
                Foreground = Solid("#A6A89C"),
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(_status, 2);
            main.Children.Add(_status);

            outer.Children.Add(main);

            var hist = new StackPanel { Margin = new Thickness(0, 12, 14, 12), Width = 170 };
            hist.Children.Add(new TextBlock
            {
                Text = "最近 10 个版本",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 8,
                Foreground = Solid("#6C6F64"),
                Margin = new Thickness(0, 0, 0, 8)
            });

            _historyList = new StackPanel();
            hist.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _historyList,
                MaxHeight = 380
            });

            _historyPanel = new Border
            {
                BorderBrush = Solid("#1F1A1C18"),
                BorderThickness = new Thickness(1, 0, 0, 0),
                Child = hist,
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(_historyPanel, 1);
            outer.Children.Add(_historyPanel);

            border.Child = outer;
            Content = border;

            _save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _save.Tick += (s, e) =>
            {
                _save.Stop();
                SaveNow();
            };
            Closing += (s, e) => SaveNow();
        }

        private void ToggleHistory()
        {
            _historyOpen = !_historyOpen;
            _historyPanel.Visibility = _historyOpen ? Visibility.Visible : Visibility.Collapsed;
            Width = _historyOpen ? 620 : 440;
            RebuildHistory();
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

            try
            {
                if (File.Exists(HistoryPath))
                {
                    var list = JsonSerializer.Deserialize<List<Version>>(File.ReadAllText(HistoryPath));
                    if (list != null)
                    {
                        _history.Clear();
                        _history.AddRange(list);
                        while (_history.Count > 10) _history.RemoveAt(_history.Count - 1);
                    }
                }
            }
            catch { }

            RebuildHistory();
            _status.Text = "自动保存 · ESC 关闭";
        }

        private void SaveNow()
        {
            try
            {
                string text = _box.Text ?? "";
                File.WriteAllText(FilePath, text);

                if (_history.Count == 0 || _history[0].Text != text)
                {
                    _history.Insert(0, new Version
                    {
                        Time = DateTime.Now.ToString("MM-dd HH:mm:ss"),
                        Text = text
                    });
                    while (_history.Count > 10) _history.RemoveAt(_history.Count - 1);
                    File.WriteAllText(HistoryPath, JsonSerializer.Serialize(_history));
                    RebuildHistory();
                }

                _status.Text = "已保存 · " + DateTime.Now.ToString("HH:mm:ss");
            }
            catch (Exception ex)
            {
                _status.Text = "保存失败: " + ex.Message;
            }
        }

        private void RebuildHistory()
        {
            _historyList.Children.Clear();

            if (_history.Count == 0)
            {
                _historyList.Children.Add(new TextBlock
                {
                    Text = "（还没有历史版本）",
                    FontFamily = new FontFamily("HarmonyOS Sans SC"),
                    FontSize = 8,
                    Foreground = Solid("#A6A89C")
                });
                return;
            }

            foreach (Version v in _history)
            {
                Version version = v;
                string preview = (version.Text ?? "").Replace("\r", " ").Replace("\n", " ");
                if (preview.Length > 26) preview = preview.Substring(0, 26) + "…";
                if (preview.Length == 0) preview = "（空）";

                var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 9), Cursor = Cursors.Hand };
                panel.Children.Add(new TextBlock
                {
                    Text = version.Time,
                    FontFamily = new FontFamily("HarmonyOS Sans SC"),
                    FontSize = 7.5,
                    Foreground = Solid("#A6A89C")
                });
                panel.Children.Add(new TextBlock
                {
                    Text = preview,
                    FontFamily = new FontFamily("HarmonyOS Sans SC"),
                    FontSize = 9.5,
                    Foreground = Solid("#6C6F64"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                panel.MouseLeftButtonUp += (s, e) =>
                {
                    _restoring = true;
                    _box.Text = version.Text ?? "";
                    _restoring = false;
                    try { File.WriteAllText(FilePath, _box.Text ?? ""); } catch { }
                    _status.Text = "已载入 " + version.Time + " 版本";
                    _box.Focus();
                };

                _historyList.Children.Add(panel);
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
