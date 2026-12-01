using System;
using System.Windows;
using System.Windows.Media;

namespace DesktopDock.Views
{
    /// <summary>
    /// 任务管理器风格的小折线图：最多两条序列、60 个采样点、带网格。
    /// 只做 1Hz 重绘，不跑动画。
    /// </summary>
    public sealed class MiniChart : FrameworkElement
    {
        public double Max = 100;
        public double[] Data = new double[60];
        public double[] Data2;

        public Brush LineBrush = Frozen("#3D5A46");
        public Brush Line2Brush = Frozen("#B08A5A");
        public Brush FillBrush = Frozen("#203D5A46");
        public Brush BackgroundBrush = Frozen("#FBFAF5");
        public Brush GridBrush = Frozen("#E9E6DC");
        public Brush BorderBrush = Frozen("#DAD6C9");

        /// <summary>右上角的量程标注（如 1.2 M/s），为空则不画</summary>
        public Func<double, string> AxisFormat;

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 1 || h <= 1) return;

            dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, w, h));

            var gridPen = new Pen(GridBrush, 1);
            gridPen.Freeze();
            for (int i = 1; i < 4; i++)
            {
                double y = h * i / 4.0;
                dc.DrawLine(gridPen, new Point(0, y), new Point(w, y));
            }
            for (int i = 1; i < 6; i++)
            {
                double x = w * i / 6.0;
                dc.DrawLine(gridPen, new Point(x, 0), new Point(x, h));
            }

            DrawSeries(dc, Data, LineBrush, FillBrush, w, h, Max);
            if (Data2 != null) DrawSeries(dc, Data2, Line2Brush, null, w, h, Max);

            var borderPen = new Pen(BorderBrush, 1);
            borderPen.Freeze();
            dc.DrawRectangle(null, borderPen, new Rect(0.5, 0.5, w - 1, h - 1));

            if (AxisFormat != null && Max > 0)
            {
                var brush = Frozen("#8A8C80");
                var typeface = new Typeface("Cascadia Mono");

                var maxText = new FormattedText(AxisFormat(Max), System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, 8, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(maxText, new Point(Math.Max(2, w - maxText.Width - 4), 2));

                var zeroText = new FormattedText("0", System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, 8, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(zeroText, new Point(Math.Max(2, w - zeroText.Width - 4), Math.Max(2, h - zeroText.Height - 2)));

                // 量程参考线：任务管理器那种横贯图表的刻度线
                var refPen = new Pen(Frozen("#C9C5B6"), 1) { DashStyle = DashStyles.Dash };
                refPen.Freeze();
                double lineY = Math.Min(h - 2, maxText.Height + 4);
                dc.DrawLine(refPen, new Point(0, lineY), new Point(w, lineY));
            }
        }

        private static void DrawSeries(DrawingContext dc, double[] data, Brush lineBrush, Brush fillBrush,
            double w, double h, double max)
        {
            if (data == null || data.Length < 2 || max <= 0) return;

            int n = data.Length;
            double step = w / (n - 1);
            double top = h - 1;

            var geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(0, top), fillBrush != null, fillBrush != null);

                for (int i = 0; i < n; i++)
                {
                    double v = Math.Max(0, Math.Min(max, data[i]));
                    double y = top - (v / max) * (h - 2);
                    ctx.LineTo(new Point(i * step, y), true, false);
                }

                if (fillBrush != null)
                {
                    ctx.LineTo(new Point(w, top), true, false);
                    ctx.LineTo(new Point(0, top), true, false);
                }
            }
            geo.Freeze();

            dc.DrawGeometry(fillBrush, null, geo);

            var linePen = new Pen(lineBrush, 1.4);
            linePen.Freeze();

            var line = new StreamGeometry();
            using (StreamGeometryContext ctx = line.Open())
            {
                bool started = false;
                for (int i = 0; i < n; i++)
                {
                    double v = Math.Max(0, Math.Min(max, data[i]));
                    double y = top - (v / max) * (h - 2);
                    var p = new Point(i * step, y);
                    if (!started) { ctx.BeginFigure(p, false, false); started = true; }
                    else ctx.LineTo(p, true, false);
                }
            }
            line.Freeze();
            dc.DrawGeometry(null, linePen, line);
        }

        private static Brush Frozen(string hex)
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
