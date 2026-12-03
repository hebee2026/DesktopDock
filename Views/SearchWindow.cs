using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using DesktopDock.Services;

namespace DesktopDock.Views
{
    /// <summary>
    /// 顶带搜索框拉出来的「整机搜索」面板。
    /// 纸色 + 发丝线，和隔离带同一套排版；结果来自 SystemSearch（开始菜单/桌面 + Windows 搜索索引）。
    /// </summary>
    public sealed class SearchWindow : Window
    {
        private static SearchWindow _instance;

        private readonly TextBox _input;
        private readonly TextBlock _placeholder;
        private readonly TextBlock _status;
        private readonly TextBlock _headerHint;
        private readonly StackPanel _rows;
        private readonly ScrollViewer _scroll;
        private readonly DispatcherTimer _debounce;

        private List<SearchHit> _hits = new List<SearchHit>();
        private readonly List<Border> _rowBorders = new List<Border>();
        private int _sel = -1;
        private string _query = "";

        private static readonly Brush Paper = Solid("#F7F5EF");
        private static readonly Brush Ink = Solid("#1A1C18");
        private static readonly Brush Dim = Solid("#6C6F64");
        private static readonly Brush Faint = Solid("#A6A89C");
        private static readonly Brush Rule = Solid("#2E1A1C18");
        private static readonly Brush Accent = Solid("#3D5A46");
        private static readonly Brush SelBg = Solid("#0F1A1C18");
        private static readonly Brush HoverBg = Solid("#081A1C18");

        private static readonly FontFamily Serif = new FontFamily("HarmonyOS Sans SC");
        private static readonly FontFamily Sans = new FontFamily("HarmonyOS Sans SC");
        private static readonly FontFamily Mono = new FontFamily("HarmonyOS Sans SC");

        private static Brush Solid(string hex)
        {
            string s = hex.TrimStart('#');
            byte a = 255, r, g, b;
            if (s.Length == 8)
            {
                a = Convert.ToByte(s.Substring(0, 2), 16);
                s = s.Substring(2);
            }
            r = Convert.ToByte(s.Substring(0, 2), 16);
            g = Convert.ToByte(s.Substring(2, 2), 16);
            b = Convert.ToByte(s.Substring(4, 2), 16);
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private SearchWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = 640;
            Height = 520;
            FontFamily = Sans;

            var root = new Border
            {
                Background = Paper,
                BorderBrush = Rule,
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 28,
                    ShadowDepth = 6,
                    Direction = 270,
                    Color = Colors.Black,
                    Opacity = 0.22
                }
            };

            var grid = new Grid { Margin = new Thickness(24, 18, 24, 14) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 标题行
            var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new Border
            {
                Width = 5,
                Height = 5,
                Background = Accent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            title.Children.Add(new TextBlock
            {
                Text = Track("SYSTEM SEARCH"),
                FontFamily = Sans,
                FontSize = 8,
                Foreground = Dim,
                VerticalAlignment = VerticalAlignment.Center
            });
            title.Children.Add(new TextBlock
            {
                Text = "整机搜索",
                FontFamily = Serif,
                FontSize = 10,
                Foreground = Faint,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            head.Children.Add(title);

            _headerHint = new TextBlock
            {
                Text = "ESC 关闭",
                FontFamily = Sans,
                FontSize = 7.5,
                Foreground = Faint,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_headerHint, 1);
            head.Children.Add(_headerHint);
            grid.Children.Add(head);

            // 输入行
            var inputHost = new Grid();
            _input = new TextBox
            {
                FontFamily = Serif,
                FontSize = 20,
                Foreground = Ink,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CaretBrush = Ink,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 10),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _input.TextChanged += (s, e) =>
            {
                _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _debounce.Stop();
                _debounce.Start();
            };
            inputHost.Children.Add(_input);

            _placeholder = new TextBlock
            {
                Text = "输入文件名或程序名…",
                FontFamily = Serif,
                FontSize = 20,
                Foreground = Faint,
                Margin = new Thickness(2, 0, 0, 12),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            inputHost.Children.Add(_placeholder);
            Grid.SetRow(inputHost, 1);
            grid.Children.Add(inputHost);

            var line = new Border { Height = 1, Background = Rule };
            Grid.SetRow(line, 2);
            grid.Children.Add(line);

            // 结果
            _rows = new StackPanel();
            _scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 10, 0, 6),
                Content = _rows,
                Focusable = false
            };
            Grid.SetRow(_scroll, 3);
            grid.Children.Add(_scroll);

            // 底部状态
            _status = new TextBlock
            {
                Text = "",
                FontFamily = Sans,
                FontSize = 8,
                Foreground = Faint,
                Margin = new Thickness(0, 4, 0, 0)
            };
            Grid.SetRow(_status, 4);
            grid.Children.Add(_status);

            root.Child = grid;
            Content = root;

            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); RunSearch(_input.Text); };

            PreviewKeyDown += OnKey;
            Deactivated += (s, e) => Hide();
            Loaded += (s, e) =>
            {
                _input.Focus();
                Keyboard.Focus(_input);
            };
        }

        /// <summary>在锚点（顶带搜索框）下方展开，右对齐</summary>
        public static void ShowAt(double anchorRightDip, double anchorBottomDip)
        {
            if (_instance == null) _instance = new SearchWindow();

            SearchWindow w = _instance;
            double left = anchorRightDip - w.Width;
            double top = anchorBottomDip + 12;

            double maxLeft = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - w.Width - 12;
            double maxTop = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - w.Height - 12;
            w.Left = Math.Max(SystemParameters.VirtualScreenLeft + 12, Math.Min(left, maxLeft));
            w.Top = Math.Max(SystemParameters.VirtualScreenTop + 12, Math.Min(top, maxTop));

            w._input.Text = "";
            w._hits.Clear();
            w._sel = -1;
            w.Render("输入名字，搜索整机（开始菜单 / 桌面 / Windows 索引）");
            w.Show();
            w.Activate();
            w._input.Focus();
            Keyboard.Focus(w._input);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    Hide();
                    e.Handled = true;
                    break;

                case Key.Enter:
                    if (_hits.Count > 0)
                    {
                        int index = _sel >= 0 ? _sel : 0;
                        if (index < _hits.Count) Open(_hits[index]);
                    }
                    e.Handled = true;
                    break;

                case Key.Down:
                    Move(1);
                    e.Handled = true;
                    break;

                case Key.Up:
                    Move(-1);
                    e.Handled = true;
                    break;
            }
        }

        private void Move(int delta)
        {
            if (_hits.Count == 0) return;
            _sel = Math.Max(0, Math.Min(_hits.Count - 1, (_sel < 0 ? 0 : _sel) + delta));
            ApplySelection();
            if (_sel >= 0 && _sel < _rowBorders.Count)
                _rowBorders[_sel].BringIntoView();
        }

        private async void RunSearch(string text)
        {
            string q = (text ?? "").Trim();
            _query = q;

            if (q.Length == 0)
            {
                _hits.Clear();
                _sel = -1;
                Render("输入名字，搜索整机（开始菜单 / 桌面 / Windows 索引）");
                return;
            }

            _status.Text = "搜索中…";

            List<SearchHit> hits;
            try { hits = await System.Threading.Tasks.Task.Run(() => SystemSearch.Query(q, 40)); }
            catch (Exception ex) { SettingsStore.Log("搜索异常: " + ex.Message); hits = new List<SearchHit>(); }

            if (!string.Equals(_query, q, StringComparison.Ordinal)) return;

            _hits = hits ?? new List<SearchHit>();
            _sel = _hits.Count > 0 ? 0 : -1;
            Render(_hits.Count == 0 ? "没有找到结果" : _hits.Count + " 个结果" + (q.Length > 0 ? " · " + q : ""));
            ApplySelection();
        }

        private void Render(string status)
        {
            _rows.Children.Clear();
            _rowBorders.Clear();

            for (int i = 0; i < _hits.Count; i++)
            {
                SearchHit hit = _hits[i];
                int index = i;

                var name = new TextBlock
                {
                    Text = hit.Name,
                    FontFamily = Serif,
                    FontSize = 12.5,
                    Foreground = Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };

                var path = new TextBlock
                {
                    Text = hit.Dir,
                    FontFamily = Mono,
                    FontSize = 8,
                    Foreground = Faint,
                    Margin = new Thickness(0, 3, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };

                var stack = new StackPanel();
                stack.Children.Add(name);
                stack.Children.Add(path);

                var row = new Border
                {
                    Padding = new Thickness(10, 7, 10, 7),
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    Child = stack,
                    Cursor = Cursors.Hand
                };

                row.MouseEnter += (s, e) =>
                {
                    if (index == _sel) return;
                    row.Background = HoverBg;
                };
                row.MouseLeave += (s, e) =>
                {
                    if (index == _sel) return;
                    row.Background = Brushes.Transparent;
                };
                row.MouseLeftButtonUp += (s, e) => { Open(hit); e.Handled = true; };

                _rows.Children.Add(row);
                _rowBorders.Add(row);
            }

            _status.Text = status;
        }

        private void ApplySelection()
        {
            for (int i = 0; i < _rowBorders.Count; i++)
            {
                bool selected = i == _sel;
                _rowBorders[i].Background = selected ? SelBg : Brushes.Transparent;
                _rowBorders[i].BorderBrush = selected ? Accent : Brushes.Transparent;
            }
        }

        private void Open(SearchHit hit)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(hit.Path)
                {
                    UseShellExecute = true
                });
                SettingsStore.Log("整机搜索打开: " + hit.Path);
            }
            catch (Exception ex)
            {
                SettingsStore.Log("打开搜索结果失败: " + ex.Message);
            }
            Hide();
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
    }
}
