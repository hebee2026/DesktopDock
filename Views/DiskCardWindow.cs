using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace DesktopDock.Views
{
    /// <summary>磁盘卡片：列出所有已就绪的盘，黄色容量条 + 可用/总量，点一行打开该盘。</summary>
    public sealed class DiskCardWindow : Window
    {
        private static DiskCardWindow _instance;

        public static void Toggle()
        {
            if (_instance == null) _instance = new DiskCardWindow();

            if (_instance.IsVisible) { _instance.Hide(); return; }

            _instance.Build();
            _instance.Show();
            TopmostFix.Apply(_instance);
            _instance.Activate();
        }

        private readonly StackPanel _list = new StackPanel();
        private readonly TextBlock _summary = new TextBlock();

        private DiskCardWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = 520;
            Height = 420;
            Left = Math.Max(20, (SystemParameters.WorkArea.Width - Width) / 2);
            Top = 120;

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
                }
            };

            var root = new Grid { Margin = new Thickness(18, 12, 18, 12) };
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

            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(new TextBlock
            {
                Text = "磁盘",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 12,
                Foreground = Solid("#1A1C18"),
                VerticalAlignment = VerticalAlignment.Center
            });
            title.Children.Add(new TextBlock
            {
                Text = Track("DRIVES"),
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 7.5,
                Foreground = Solid("#8A8C80"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            head.Children.Add(title);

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
            close.Click += (s, e) => Hide();
            Grid.SetColumn(close, 1);
            head.Children.Add(close);
            root.Children.Add(head);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _list
            };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            _summary.FontFamily = new FontFamily("HarmonyOS Sans SC");
            _summary.FontSize = 8;
            _summary.Foreground = Solid("#8A8C80");
            _summary.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(_summary, 2);
            root.Children.Add(_summary);

            border.Child = root;
            Content = border;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
            };
        }

        private void Build()
        {
            _list.Children.Clear();

            int count = 0;
            long total = 0, free = 0;

            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    if (d.TotalSize <= 0) continue;

                    count++;
                    total += d.TotalSize;
                    free += d.AvailableFreeSpace;
                    _list.Children.Add(BuildRow(d));
                }
                catch { }
            }

            _summary.Text = count + " 个盘 · 可用 " + Fmt(free) + " / 共 " + Fmt(total);
        }

        private FrameworkElement BuildRow(DriveInfo d)
        {
            double used = d.TotalSize > 0 ? (d.TotalSize - d.AvailableFreeSpace) / (double)d.TotalSize : 0;
            string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "本地磁盘" : d.VolumeLabel;

            var row = new Grid { Margin = new Thickness(2, 0, 2, 0), Height = 62, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var driveText = new TextBlock
            {
                Text = d.Name.TrimEnd('\\'),
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 13,
                Foreground = Solid("#1A1C18"),
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(driveText);

            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            body.Children.Add(new TextBlock
            {
                Text = label,
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 10,
                Foreground = Solid("#1A1C18")
            });

            var track = new Border
            {
                Height = 6,
                Background = Solid("#E9E5D8"),
                Margin = new Thickness(0, 6, 0, 5),
                CornerRadius = new CornerRadius(1)
            };
            var fill = new Border
            {
                Width = 0,
                Background = Solid("#E8C79B"),
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(1)
            };
            track.Child = fill;
            body.Children.Add(track);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);

            var sizes = new TextBlock
            {
                Text = "可用 " + Fmt(d.AvailableFreeSpace) + "  /  共 " + Fmt(d.TotalSize),
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 8.5,
                Foreground = Solid("#6C6F64"),
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right,
                Margin = new Thickness(0, 0, 2, 0)
            };
            Grid.SetColumn(sizes, 2);
            row.Children.Add(sizes);

            row.Loaded += (s, e) =>
            {
                double w = track.ActualWidth;
                fill.Width = Math.Max(2, Math.Min(1, used) * w);
            };
            row.SizeChanged += (s, e) =>
            {
                double w = track.ActualWidth;
                fill.Width = Math.Max(2, Math.Min(1, used) * w);
            };

            row.MouseLeftButtonUp += (s, e) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(d.Name) { UseShellExecute = true });
                }
                catch { }
            };

            return row;
        }

        private static string Fmt(long bytes)
        {
            double b = Math.Max(0, bytes);
            if (b >= 1099511627776) return (b / 1099511627776).ToString("0.0", CultureInfo.InvariantCulture) + " TB";
            if (b >= 1073741824) return (b / 1073741824).ToString("0", CultureInfo.InvariantCulture) + " GB";
            return (b / 1048576).ToString("0", CultureInfo.InvariantCulture) + " MB";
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
