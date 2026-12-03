using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace DesktopDock.Views
{
    /// <summary>
    /// 纸色小计算器：键盘打数字，按钮只有运算符；右侧「历史」栏保留最近 10 次结果，点一条回填。
    /// 窗口可拖动。
    /// </summary>
    public sealed class CalculatorWindow : Window
    {
        private static CalculatorWindow _instance;

        private readonly TextBox _input;
        private readonly TextBlock _result;
        private readonly TextBlock _hint;
        private readonly StackPanel _historyList;
        private readonly Border _historyPanel;
        private readonly Button _historyToggle;
        private readonly List<string> _history = new List<string>();
        private bool _historyOpen;

        private static readonly Regex Allowed = new Regex(@"^[0-9.+\-*/()%]+$");
        private static readonly Regex AllowedChar = new Regex(@"[0-9.+\-*/()%]");

        public static void ShowWindow()
        {
            if (_instance == null) _instance = new CalculatorWindow();
            _instance.Show();
            TopmostFix.Apply(_instance);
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
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = 420;
            Height = 340;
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
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 标题行（可拖动）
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
                Text = Track("CALCULATOR"),
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 8,
                Foreground = Solid("#6C6F64"),
                VerticalAlignment = VerticalAlignment.Center
            });

            _historyToggle = new Button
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
            _historyToggle.Click += (s, e) => ToggleHistory();
            Grid.SetColumn(_historyToggle, 1);
            head.Children.Add(_historyToggle);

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

            // 输入
            _input = new TextBox
            {
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 22,
                Foreground = Solid("#1A1C18"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CaretBrush = Solid("#1A1C18"),
                Padding = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            };
            _input.TextChanged += (s, e) => Evaluate();
            _input.PreviewTextInput += (s, e) =>
            {
                if (!Allowed.IsMatch(e.Text)) e.Handled = true;
            };
            _input.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
                else if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            };
            // 粘贴也过滤
            DataObject.AddPastingHandler(_input, (s, e) =>
            {
                string text = e.DataObject.GetData(typeof(string)) as string ?? "";
                if (!Allowed.IsMatch(text)) e.CancelCommand();
            });
            Grid.SetRow(_input, 1);
            main.Children.Add(_input);

            // 结果
            _result = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 28,
                Foreground = Solid("#3D5A46"),
                Margin = new Thickness(0, 0, 0, 10)
            };
            Grid.SetRow(_result, 2);
            main.Children.Add(_result);

            // 运算符键盘（不含数字）
            var keys = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
            for (int i = 0; i < 4; i++) keys.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 3; i++) keys.RowDefinitions.Add(new RowDefinition());

            string[,] labels =
            {
                { "+", "−", "×", "÷" },
                { "(", ")", "%", "⌫" },
                { ".", "C", "=", "" }
            };

            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    string label = labels[r, c];
                    if (string.IsNullOrEmpty(label)) continue;

                    var b = new Button
                    {
                        Content = label,
                        Margin = new Thickness(3),
                        Height = 34,
                        FontSize = 13,
                        FontFamily = new FontFamily("HarmonyOS Sans SC"),
                        Cursor = Cursors.Hand,
                        Focusable = false,
                        Background = Brushes.Transparent,
                        BorderBrush = Solid("#2E1A1C18"),
                        BorderThickness = new Thickness(1),
                        Foreground = label == "=" ? Solid("#3D5A46") : Solid("#1A1C18")
                    };
                    b.Click += (s, e) => Press(label);
                    Grid.SetRow(b, r);
                    Grid.SetColumn(b, c);
                    keys.Children.Add(b);
                }
            }

            main.Children.Add(keys);
            Grid.SetRow(keys, 3);

            _hint = new TextBlock
            {
                Text = "键盘打数字 · 回车 = 计算 · ESC 关闭",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 7.5,
                Foreground = Solid("#A6A89C"),
                Margin = new Thickness(0, 8, 0, 0)
            };
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_hint, 4);
            main.Children.Add(_hint);

            outer.Children.Add(main);

            // 历史栏
            var hist = new StackPanel { Margin = new Thickness(0, 12, 14, 12), Width = 150 };
            hist.Children.Add(new TextBlock
            {
                Text = "最近 10 次",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 8,
                Foreground = Solid("#6C6F64"),
                Margin = new Thickness(0, 0, 0, 8)
            });

            _historyList = new StackPanel();
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _historyList,
                MaxHeight = 250
            };
            hist.Children.Add(scroll);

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
        }

        private void ToggleHistory()
        {
            _historyOpen = !_historyOpen;
            _historyPanel.Visibility = _historyOpen ? Visibility.Visible : Visibility.Collapsed;
            Width = _historyOpen ? 430 : 300;
        }

        private void Press(string label)
        {
            switch (label)
            {
                case "C":
                    _input.Text = "";
                    break;
                case "⌫":
                    if (_input.Text.Length > 0)
                        _input.Text = _input.Text.Substring(0, _input.Text.Length - 1);
                    _input.CaretIndex = _input.Text.Length;
                    break;
                case "=":
                    Commit();
                    break;
                case "×":
                    Insert("*");
                    break;
                case "÷":
                    Insert("/");
                    break;
                case "−":
                    Insert("-");
                    break;
                default:
                    Insert(label);
                    break;
            }
        }

        private void Insert(string text)
        {
            int caret = _input.CaretIndex;
            string cur = _input.Text ?? "";
            _input.Text = cur.Insert(Math.Min(caret, cur.Length), text);
            _input.CaretIndex = Math.Min(caret + text.Length, _input.Text.Length);
            _input.Focus();
        }

        private void Commit()
        {
            string expr = _input.Text ?? "";
            if (string.IsNullOrWhiteSpace(expr)) return;

            string value = EvaluateText(expr, out bool ok);
            if (!ok) return;

            _result.Text = value;
            string entry = expr + "  =  " + value;
            _history.Insert(0, entry);
            while (_history.Count > 10) _history.RemoveAt(_history.Count - 1);
            RebuildHistory();
        }

        private void Evaluate()
        {
            string expr = _input.Text ?? "";
            if (string.IsNullOrWhiteSpace(expr)) { _result.Text = ""; return; }

            _result.Text = EvaluateText(expr, out bool ok) is string s && ok ? s : "…";
        }

        private static string EvaluateText(string expr, out bool ok)
        {
            ok = false;
            try
            {
                double v = Expr.Parse(expr);
                ok = true;
                return Math.Abs(v - Math.Round(v)) < 1e-9
                    ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture)
                    : v.ToString("0.######", CultureInfo.InvariantCulture);
            }
            catch
            {
                return "";
            }
        }

        private void RebuildHistory()
        {
            _historyList.Children.Clear();
            foreach (string entry in _history)
            {
                string text = entry;
                var tb = new TextBlock
                {
                    Text = text,
                    FontFamily = new FontFamily("HarmonyOS Sans SC"),
                    FontSize = 9,
                    Foreground = Solid("#6C6F64"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 0, 8),
                    Cursor = Cursors.Hand,
                    ToolTip = text
                };
                tb.MouseLeftButtonUp += (s, e) =>
                {
                    int eq = text.IndexOf("  =  ", StringComparison.Ordinal);
                    _input.Text = eq > 0 ? text.Substring(0, eq) : text;
                    _input.CaretIndex = _input.Text.Length;
                    _input.Focus();
                };
                _historyList.Children.Add(tb);
            }

            if (_history.Count == 0)
            {
                _historyList.Children.Add(new TextBlock
                {
                    Text = "（还没有记录）",
                    FontFamily = new FontFamily("HarmonyOS Sans SC"),
                    FontSize = 8,
                    Foreground = Solid("#A6A89C")
                });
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
