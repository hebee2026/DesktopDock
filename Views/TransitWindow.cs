using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DesktopDock.Services;

namespace DesktopDock.Views
{
    /// <summary>
    /// 临时中转站：拖文件时自动呼出，把文件丢进来先放着，
    /// 之后可以再从这里拖到别处。窗口不会自动消失，必须手动关。
    /// </summary>
    public sealed class TransitWindow : Window
    {
        private static TransitWindow _instance;

        private readonly ObservableCollection<string> _items = new ObservableCollection<string>();
        private readonly ListBox _list;
        private readonly TextBlock _hint;
        private Point _dragStart;
        private string _dragPath;

        public static void ShowTransit()
        {
            if (_instance == null || !_instance.IsLoaded)
            {
                _instance = new TransitWindow();
                _instance.Show();
            }
            else
            {
                _instance.Activate();
            }
        }

        public static void BringUp() => ShowTransit();

        public TransitWindow()
        {
            Title = "临时中转站";
            Width = 320;
            Height = 360;
            WindowStyle = WindowStyle.ToolWindow;
            Topmost = true;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x1D));
            Foreground = Brushes.WhiteSmoke;
            AllowsTransparency = false;
            AllowDrop = true;

            var root = new DockPanel { Margin = new Thickness(10) };

            // 顶部说明
            var header = new StackPanel { Margin = new Thickness(2, 0, 2, 8) };
            header.Children.Add(new TextBlock
            {
                Text = "临时中转站",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xC7, 0x9B))
            });
            _hint = new TextBlock
            {
                Text = "把文件拖进来暂存，再从这里拖出去。关窗才会清空。",
                FontSize = 11,
                Opacity = 0.55,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            header.Children.Add(_hint);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // 底部按钮
            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0)
            };
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            // 列表
            _list = new ListBox
            {
                Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x21, 0x27)),
                BorderThickness = new Thickness(0),
                Foreground = Brushes.WhiteSmoke,
                ItemsSource = _items
            };
            root.Children.Add(_list);

            // 列表项支持再拖出去
            _list.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _dragStart = e.GetPosition(_list);
                _dragPath = null;
                var src = e.OriginalSource as DependencyObject;
                while (src != null && !(src is ListBoxItem)) src = VisualTreeHelper.GetParent(src);
                if (src is ListBoxItem item && item.DataContext is string path) _dragPath = path;
            };
            _list.PreviewMouseMove += (s, e) =>
            {
                if (_dragPath == null || e.LeftButton != MouseButtonState.Pressed) return;
                Point p = e.GetPosition(_list);
                if (Math.Abs(p.X - _dragStart.X) < 8 && Math.Abs(p.Y - _dragStart.Y) < 8) return;

                try
                {
                    var data = new DataObject(DataFormats.FileDrop, new[] { _dragPath });
                    DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move);
                }
                catch { }
                _dragPath = null;
            };
            _list.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Delete && _list.SelectedItem is string path) _items.Remove(path);
            };

            var clear = MakeButton("清空");
            clear.Click += (s, e) => _items.Clear();
            footer.Children.Add(clear);

            var close = MakeButton("关闭");
            close.Click += (s, e) => Close();
            footer.Children.Add(close);

            Content = root;

            DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += OnDrop;

            // 出现在右下角，别挡住屏幕中央正在用的程序
            Loaded += (s, e) => PlaceBottomRight();
        }

        /// <summary>
        /// 贴着「鼠标所在那块屏」的工作区右下角，留 24 DIP 边距。
        /// 用 SetWindowPos 按物理像素定位，多屏不同缩放也不会跑偏。
        /// </summary>
        private void PlaceBottomRight()
        {
            try
            {
                var cursor = new Native.POINT();
                Native.GetCursorPos(out cursor);
                ScreenInfo screen = ScreenInfo.FromPoint(cursor.X, cursor.Y);
                if (screen.WorkWidth <= 0 || screen.WorkHeight <= 0) screen = ScreenInfo.Primary;

                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                Native.RECT rect;
                if (!Native.GetWindowRect(hwnd, out rect)) return;

                int width = rect.Right - rect.Left;
                int height = rect.Bottom - rect.Top;
                int margin = (int)Math.Round(24 * screen.Scale);

                int x = screen.WorkRight - width - margin;
                int y = screen.WorkBottom - height - margin;

                if (x < screen.WorkLeft + margin) x = screen.WorkLeft + margin;
                if (y < screen.WorkTop + margin) y = screen.WorkTop + margin;

                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
            catch (Exception ex)
            {
                SettingsStore.Log("中转站定位失败: " + ex.Message);
            }
        }

        private static Button MakeButton(string text)
        {
            return new Button
            {
                Content = text,
                Width = 62,
                Height = 26,
                Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2E, 0x36)),
                Foreground = Brushes.WhiteSmoke,
                BorderThickness = new Thickness(0)
            };
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

            var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (paths == null) return;

            foreach (string p in paths)
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                if (!_items.Contains(p)) _items.Add(p);
            }

            _hint.Text = "已暂存 " + _items.Count + " 项（关窗清空）";
        }

        protected override void OnClosed(EventArgs e)
        {
            _items.Clear();
            _instance = null;
            base.OnClosed(e);
        }
    }
}
