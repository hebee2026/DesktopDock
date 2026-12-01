using System;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DesktopDock.Views
{
    /// <summary>纸色小计算器：输入表达式，实时显示结果，Enter 复制结果。</summary>
    public sealed class CalculatorWindow : Window
    {
        private static CalculatorWindow _instance;

        private readonly TextBox _input;
        private readonly TextBlock _result;
        private readonly TextBlock _hint;

        public static void ShowWindow()
        {
            if (_instance == null) _instance = new CalculatorWindow();
            _instance.Show();
            _instance.Activate();
            _instance._input.Focus();
            Keyboard.Focus(_instance._input);
            _instance._input.SelectAll();
        }

        private CalculatorWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = 360;
            Height = 190;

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

            var head = new TextBlock
            {
                Text = Track("CALCULATOR"),
                FontFamily = new FontFamily("Inter"),
                FontSize = 8,
                Foreground = Solid("#6C6F64"),
                Margin = new Thickness(0, 0, 0, 8)
            };
            grid.Children.Add(head);

            _input = new TextBox
            {
                FontFamily = new FontFamily("Cascadia Mono"),
                FontSize = 20,
                Foreground = Solid("#1A1C18"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CaretBrush = Solid("#1A1C18"),
                Padding = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _input.TextChanged += (s, e) => Evaluate();
            _input.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
                else if (e.Key == Key.Enter)
                {
                    try { Clipboard.SetText(_result.Text); } catch { }
                    _hint.Text = "已复制结果";
                    e.Handled = true;
                }
            };
            Grid.SetRow(_input, 1);
            grid.Children.Add(_input);

            _result = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("Cascadia Mono"),
                FontSize = 26,
                Foreground = Solid("#3D5A46"),
                Margin = new Thickness(0, 6, 0, 0)
            };
            Grid.SetRow(_result, 2);
            grid.Children.Add(_result);

            _hint = new TextBlock
            {
                Text = "回车复制结果 · ESC 关闭",
                FontFamily = new FontFamily("Inter"),
                FontSize = 7.5,
                Foreground = Solid("#A6A89C"),
                Margin = new Thickness(0, 2, 0, 0)
            };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_hint, 3);
            grid.Children.Add(_hint);

            border.Child = grid;
            Content = border;

            Deactivated += (s, e) => Hide();
        }

        private void Evaluate()
        {
            string expr = _input.Text ?? "";
            if (string.IsNullOrWhiteSpace(expr)) { _result.Text = ""; return; }

            try
            {
                double v = Expr.Parse(expr);
                _result.Text = Math.Abs(v - Math.Round(v)) < 1e-9
                    ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture)
                    : v.ToString("0.######", CultureInfo.InvariantCulture);
            }
            catch
            {
                _result.Text = "…";
            }
        }

        private static string Track(string text)
        {
            var sb = new StringBuilder(text.Length * 2);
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

        /// <summary>四则运算 + 括号 + 百分号的最小递归下降解析器</summary>
        private sealed class Expr
        {
            private readonly string _s;
            private int _i;

            private Expr(string s) { _s = s; }

            public static double Parse(string s) => new Expr(s).ParseExpr();

            private void Skip() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }

            private double ParseExpr()
            {
                double v = ParseTerm();
                while (true)
                {
                    Skip();
                    if (_i >= _s.Length) return v;
                    char c = _s[_i];
                    if (c == '+') { _i++; v += ParseTerm(); }
                    else if (c == '-') { _i++; v -= ParseTerm(); }
                    else return v;
                }
            }

            private double ParseTerm()
            {
                double v = ParseFactor();
                while (true)
                {
                    Skip();
                    if (_i >= _s.Length) return v;
                    char c = _s[_i];
                    if (c == '*') { _i++; v *= ParseFactor(); }
                    else if (c == '/')
                    {
                        _i++;
                        double d = ParseFactor();
                        if (Math.Abs(d) < 1e-12) throw new DivideByZeroException();
                        v /= d;
                    }
                    else return v;
                }
            }

            private double ParseFactor()
            {
                Skip();
                if (_i >= _s.Length) throw new FormatException();

                char c = _s[_i];

                if (c == '+') { _i++; return ParseFactor(); }
                if (c == '-') { _i++; return -ParseFactor(); }

                if (c == '(')
                {
                    _i++;
                    double v = ParseExpr();
                    Skip();
                    if (_i < _s.Length && _s[_i] == ')') _i++;
                    else throw new FormatException();
                    return v;
                }

                int start = _i;
                while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
                if (start == _i) throw new FormatException();

                double val = double.Parse(_s.Substring(start, _i - start), CultureInfo.InvariantCulture);

                Skip();
                if (_i < _s.Length && _s[_i] == '%') { _i++; val /= 100.0; }

                return val;
            }
        }
    }
}
