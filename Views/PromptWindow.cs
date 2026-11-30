using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DesktopDock.Views
{
    /// <summary>极简输入弹窗（系统没有 WPF 版 InputBox，自己做一个）</summary>
    public static class PromptWindow
    {
        public static string Ask(Window owner, string title, string label, string initial)
        {
            var win = new Window
            {
                Title = title,
                Width = 360,
                Height = 168,
                WindowStyle = WindowStyle.ToolWindow,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = owner,
                Background = new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x1A))
            };

            var panel = new StackPanel { Margin = new Thickness(16) };

            panel.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = Brushes.WhiteSmoke,
                Margin = new Thickness(0, 0, 0, 8),
                FontSize = 12
            });

            var box = new TextBox
            {
                Text = initial ?? "",
                Height = 28,
                FontSize = 13,
                Background = new SolidColorBrush(Color.FromRgb(0x22, 0x25, 0x2B)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 4, 8, 4),
                CaretBrush = Brushes.White
            };
            panel.Children.Add(box);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };

            var cancel = new Button { Content = "取消", Width = 76, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
            var ok = new Button { Content = "确定", Width = 76, Height = 28, IsDefault = true };

            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            panel.Children.Add(buttons);

            win.Content = panel;

            string result = null;
            cancel.Click += (s, e) => win.DialogResult = false;
            ok.Click += (s, e) => { result = box.Text; win.DialogResult = true; };
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { result = box.Text; win.DialogResult = true; } };

            win.Loaded += (s, e) =>
            {
                box.Focus();
                box.SelectAll();
            };

            bool? r = win.ShowDialog();
            return r == true ? result : null;
        }
    }
}