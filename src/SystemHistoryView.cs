using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
namespace CodexUsageMeter
{
    // A shown PC reading that opens the history of its own metric. It either wraps the reading or lies over it,
    // and its hover and focus cue never takes part in layout.
    internal sealed class HistoryTarget : ButtonBase
    {
        private Rect _pressBounds = Rect.Empty;
        internal string Metric { get; private set; }
        // The metric shown when the press began: the busiest device may change before the release.
        internal string Requested { get; private set; }
        internal HistoryTarget(Style style, double radius)
        {
            Style = style; SetValue(Border.CornerRadiusProperty, new CornerRadius(radius)); Show(null);
        }
        // Without a kept metric the reading is not clickable, focusable or highlighted.
        internal void Show(SystemHistoryMetric metric)
        {
            Metric = metric == null ? null : metric.Key;
            IsEnabled = metric != null;
            AutomationProperties.SetName(this, metric == null ? "" : metric.Label + " 이력 열기");
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Requested = Metric;
            PresentationSource source = PresentationSource.FromVisual(this);
            if (source != null) _pressBounds = TransformToAncestor(source.RootVisual).TransformBounds(new Rect(RenderSize));
            base.OnMouseLeftButtonDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            // A device that appears or goes away moves the card under a resting pointer; that is not dragging off it.
            if (IsMouseCaptured && _pressBounds.Contains(e.GetPosition(null))) { IsPressed = true; e.Handled = true; }
            else base.OnMouseMove(e);
        }
        protected override void OnLostMouseCapture(MouseEventArgs e) { _pressBounds = Rect.Empty; base.OnLostMouseCapture(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!e.IsRepeat) Requested = Metric;
            base.OnKeyDown(e);
        }
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        private sealed class Peer : FrameworkElementAutomationPeer, IInvokeProvider
        {
            internal Peer(HistoryTarget owner) : base(owner) { }
            protected override string GetClassNameCore() { return "Button"; }
            protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.Button; }
            protected override bool IsControlElementCore() { return ((HistoryTarget)Owner).Metric != null; }
            protected override bool IsContentElementCore() { return IsControlElementCore(); }
            public override object GetPattern(PatternInterface pattern) { return pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern); }
            public void Invoke()
            {
                if (!IsEnabled()) throw new ElementNotEnabledException();
                var target = (HistoryTarget)Owner;
                target.Dispatcher.BeginInvoke(new Action(delegate { target.Requested = target.Metric; target.OnClick(); }));
            }
        }
    }
    // The detail text of a PC card and which parts of it are readings with a history.
    internal sealed class ReadingText
    {
        internal struct Span { internal int Start, End; internal SystemHistoryMetric Metric; }
        internal string Text = "";
        internal readonly List<Span> Spans = new List<Span>();
        internal ReadingText Add(string text, SystemHistoryMetric metric = null)
        {
            if (metric != null) Spans.Add(new Span { Start = Text.Length, End = Text.Length + text.Length, Metric = metric });
            Text += text; return this;
        }
        internal bool Same(ReadingText other)
        {
            if (Text != other.Text || Spans.Count != other.Spans.Count) return false;
            for (int n = 0; n < Spans.Count; n++)
                if (Spans[n].Start != other.Spans[n].Start || Spans[n].End != other.Spans[n].End || Spans[n].Metric != other.Spans[n].Metric) return false;
            return true;
        }
    }
    // One trimmed text line with a history target over each reading that is actually visible in it.
    internal sealed class ReadingLine : Panel
    {
        private readonly TextBlock _text;
        private readonly Style _style;
        private ReadingText _value = new ReadingText();
        internal ReadingLine(TextBlock text, Style style) { _text = text; _style = style; text.IsHitTestVisible = false; Children.Add(text); }
        internal void Show(ReadingText value)
        {
            // Placing the targets measures the text several times.
            if (value.Same(_value)) return;
            _value = value; _text.Text = value.Text;
            while (Children.Count <= value.Spans.Count) Children.Add(new HistoryTarget(_style, 4) { Padding = new Thickness(-3, -1, -3, -1) });
            InvalidateArrange();
        }
        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (UIElement child in Children) child.Measure(availableSize);
            return _text.DesiredSize;
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            _text.Arrange(new Rect(finalSize));
            double full = TextWidth(_value.Text);
            bool trimmed = full > finalSize.Width + 0.5;
            double visible = trimmed ? finalSize.Width - TextWidth("…") : finalSize.Width;
            for (int i = 1; i < Children.Count; i++)
            {
                var target = (HistoryTarget)Children[i];
                Rect bounds = new Rect(); SystemHistoryMetric metric = null;
                if (i <= _value.Spans.Count)
                {
                    ReadingText.Span span = _value.Spans[i - 1];
                    double left = span.Start == 0 ? 0 : TextWidth(_value.Text.Substring(0, span.Start)), right = Math.Min(finalSize.Width, span.End == _value.Text.Length ? full : TextWidth(_value.Text.Substring(0, span.End)));
                    if (left + 1 < visible) { metric = span.Metric; bounds = new Rect(left, 0, right - left, finalSize.Height); }
                }
                target.Show(metric); target.Arrange(bounds);
            }
            return finalSize;
        }
        private double TextWidth(string text)
        {
            return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(_text.FontFamily, _text.FontStyle, _text.FontWeight, _text.FontStretch),
                _text.FontSize, Brushes.White, null, TextOptions.GetTextFormattingMode(_text), VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;
        }
    }
    internal sealed class SystemHistoryView : HistoryView
    {
        private readonly SystemHistory _store;
        private readonly Func<DateTime> _clock;
        private readonly ComboBox _metric = new ComboBox { DisplayMemberPath = "Label", Margin = new Thickness(0, 6, 0, 6) };
        internal readonly SystemHistoryChart Chart = new SystemHistoryChart();
        private readonly Border _badge = new Border { Background = SystemHistoryChart.Solid(Color.FromRgb(0x25, 0x2A, 0x35)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(8, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        private readonly TextBlock _badgeText = new TextBlock { FontSize = 11.5, Foreground = SystemHistoryChart.Solid(Color.FromRgb(0xF1, 0xF5, 0xF9)), TextTrimming = TextTrimming.CharacterEllipsis };
        private bool _loading;
        // Kept while the history is empty, e.g. right after a long sleep.
        private string _wanted;
        // The live value of the pointed sample; null while the pointer is away from the plot.
        internal string BadgeText { get { return _badge.Visibility == Visibility.Visible ? _badgeText.Text : null; } }
        internal SystemHistoryView(SystemHistory store, Action back) : this(store, back, delegate { return DateTime.UtcNow; }) { }
        internal SystemHistoryView(SystemHistory store, Action back, Func<DateTime> clock)
        {
            _store = store; _clock = clock;
            Foreground = Brushes.White; FontFamily = new FontFamily("Segoe UI"); FontSize = 12; Focusable = true; FocusVisualStyle = null;
            var root = new DockPanel();
            var heading = new DockPanel();
            var button = new Button { Content = "← 현재" };
            button.Click += delegate { back(); };
            DockPanel.SetDock(button, Dock.Right); heading.Children.Add(button);
            var title = new Grid();
            title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            title.Children.Add(new TextBlock { Text = "이력 · 최근 30분", Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(_badge, 1); _badge.Child = _badgeText; title.Children.Add(_badge);
            heading.Children.Add(title);
            DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
            var legend = new TextBlock { Text = "빈 구간은 미측정 · 점은 끊긴 구간의 끝과 단독 관측값", FontSize = 10.5, Foreground = SystemHistoryChart.Solid(Color.FromRgb(0x94, 0xA3, 0xB8)), Margin = new Thickness(0, 4, 0, 0) };
            DockPanel.SetDock(legend, Dock.Bottom); root.Children.Add(legend);
            DockPanel.SetDock(_metric, Dock.Top); root.Children.Add(_metric);
            root.Children.Add(Chart); Content = root;
            _metric.SelectionChanged += delegate { if (!_loading) { Remember(); Render(_store.Read(_clock())); } };
            _metric.DropDownClosed += delegate { Reload(); };
            Chart.HoverChanged += delegate {
                string text = Chart.HoverText;
                _badge.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
                if (text == null) return;
                _badgeText.Text = text; _badge.BorderBrush = SystemHistoryChart.Solid(SystemHistoryChart.MetricColor(_metric.SelectedItem as SystemHistoryMetric));
            };
            // Esc is only delivered to the focused element, so hovering the graph takes focus once.
            Chart.MouseEnter += delegate { if (!IsKeyboardFocusWithin) Focus(); };
            // Opening the history hides the card's own buttons, so the view takes focus to answer Esc right away.
            Loaded += delegate { if (!IsKeyboardFocusWithin) Focus(); };
            KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; back(); } };
            Reload();
        }
        internal string SelectedKey { get { var metric = _metric.SelectedItem as SystemHistoryMetric; return metric == null ? null : metric.Key; } }
        internal void Select(string key)
        {
            _wanted = key; Reload();
            _metric.SelectedItem = Choose(_metric.Items.Cast<SystemHistoryMetric>().ToArray(), key);
        }
        // A metric that is no longer kept gives way to the same kind of device before anything else.
        private static SystemHistoryMetric Choose(SystemHistoryMetric[] metrics, string key)
        {
            string kind = (key ?? "").Split(':')[0];
            return metrics.FirstOrDefault(m => m.Key == key) ?? metrics.FirstOrDefault(m => m.Key.Split(':')[0] == kind) ?? metrics.FirstOrDefault();
        }
        private void Remember() { if (SelectedKey != null) _wanted = SelectedKey; }
        internal override void Reload()
        {
            var samples = _store.Read(_clock());
            if (!_metric.IsDropDownOpen)
            {
                // Neighbours nearly always share their metrics.
                var metrics = samples.Where((s, i) => i == 0 || s.Metrics != samples[i - 1].Metrics).SelectMany(s => s.Metrics.Values).GroupBy(m => m.Key).Select(g => g.Last()).ToArray();
                var current = _metric.Items.Cast<SystemHistoryMetric>().ToArray();
                if (current.Length != metrics.Length || current.Where((m, i) =>
                    m.Key != metrics[i].Key || m.Label != metrics[i].Label || m.Unit != metrics[i].Unit).Any())
                {
                    _loading = true;
                    _metric.ItemsSource = metrics;
                    _metric.SelectedItem = Choose(metrics, _wanted);
                    _loading = false;
                    Remember();
                }
            }
            Render(samples);
        }
        private void Render(List<SystemHistorySample> samples)
        {
            Chart.SetSamples(samples, _metric.SelectedItem as SystemHistoryMetric, _clock());
        }
    }
    internal sealed class SystemHistoryChart : FrameworkElement
    {
        private List<SystemHistorySample> _samples = new List<SystemHistorySample>();
        private SystemHistoryMetric _metric;
        internal DateTime Start { get; private set; }
        internal DateTime End { get; private set; }
        internal double Maximum { get; private set; }
        internal string AxisUnit { get; private set; }
        private double _displayDivisor = 1;
        internal List<List<Point>> Segments { get; private set; }
        // Dots only where a line is cut by a missed observation, and for lone observations.
        internal List<Point> Markers { get; private set; }
        internal Rect Plot { get; private set; }
        internal SystemHistorySample HoverSample { get; private set; }
        internal Point HoverPoint { get; private set; }
        internal string HoverText { get; private set; }
        internal event Action HoverChanged;
        private List<bool> _breakBefore = new List<bool>(), _breakAfter = new List<bool>();
        private double? _hoverX;
        // The size the current geometry was built for.
        private Size _built = Size.Empty;
        private string _announced;
        private static readonly Typeface Face = new Typeface("Segoe UI");
        private static readonly Brush PanelFill = Solid(Color.FromRgb(0x18, 0x1A, 0x20)), PanelBorder = Solid(Color.FromRgb(0x2E, 0x32, 0x3B)), AxisText = Solid(Color.FromRgb(0x94, 0xA3, 0xB8));
        private static readonly Pen GridPen = FrozenPen(Solid(Color.FromRgb(0x2B, 0x30, 0x3B)), 0.7), HighlightPen = FrozenPen(Brushes.White, 1.5);
        private static readonly Pen GuidePen = GuidePenOf();
        internal SystemHistoryChart() { ClipToBounds = true; MinHeight = 90; Segments = new List<List<Point>>(); Markers = new List<Point>(); }
        internal static SolidColorBrush Solid(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
        private static Pen FrozenPen(Brush brush, double thickness) { var pen = new Pen(brush, thickness); pen.Freeze(); return pen; }
        private static Pen GuidePenOf()
        {
            var pen = new Pen(Solid(Color.FromRgb(0x94, 0xA3, 0xB8)), 1) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
            pen.Freeze(); return pen;
        }
        // One semantic color per kind of metric so the same device reads the same in every card.
        internal static Color MetricColor(SystemHistoryMetric metric)
        {
            string key = metric == null ? "cpu" : metric.Key;
            if (key.StartsWith("memory", StringComparison.Ordinal)) return Color.FromRgb(0xFB, 0xBF, 0x24);
            if (key.StartsWith("gpu", StringComparison.Ordinal)) return Color.FromRgb(0xA7, 0x8B, 0xFA);
            if (key.StartsWith("disk", StringComparison.Ordinal)) return Color.FromRgb(0xF4, 0x72, 0xB6);
            if (key.StartsWith("network", StringComparison.Ordinal)) return Color.FromRgb(0x34, 0xD3, 0x99);
            return Color.FromRgb(0x38, 0xBD, 0xF8);
        }
        internal void SetSamples(List<SystemHistorySample> samples, SystemHistoryMetric metric, DateTime now)
        {
            _samples = samples; _metric = metric; End = now; Start = now.AddMinutes(-30);
            InvalidateVisual(); RefreshHover();
        }
        // Snaps to the nearest observed sample; null (pointer left the plot) hides the guide.
        internal void SetHover(double? x)
        {
            _hoverX = x; InvalidateVisual(); RefreshHover();
        }
        private void RefreshHover()
        {
            BuildGeometry(RenderSize);
            if (HoverText == _announced) return;
            _announced = HoverText;
            Action changed = HoverChanged; if (changed != null) changed();
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(e.GetPosition(this).X); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); SetHover(null); }
        internal void BuildGeometry(Size size)
        {
            _built = size;
            Plot = new Rect(52, 22, Math.Max(1, size.Width - 68), Math.Max(1, size.Height - 48));
            var visible = _samples.Where(s => s.Time >= Start && s.Time <= End).ToArray();
            Maximum = _metric != null && _metric.Unit == "%" ? 100 : Math.Max(1,
                visible.Select(s => Value(s)).Where(v => v.HasValue).Select(v => v.Value).DefaultIfEmpty(0).Max());
            AxisUnit = _metric == null ? "" : _metric.Unit;
            _displayDivisor = 1;
            if (AxisUnit == "B/s")
            {
                if (Maximum >= 1073741824) { _displayDivisor = 1073741824; AxisUnit = "GiB/s"; }
                else if (Maximum >= 1048576) { _displayDivisor = 1048576; AxisUnit = "MiB/s"; }
                else if (Maximum >= 1024) { _displayDivisor = 1024; AxisUnit = "KiB/s"; }
            }
            Segments = new List<List<Point>>(); Markers = new List<Point>();
            _breakBefore = new List<bool>(); _breakAfter = new List<bool>();
            HoverSample = null; HoverText = null;
            bool hovering = _hoverX.HasValue && _hoverX.Value >= Plot.Left && _hoverX.Value <= Plot.Right;
            double hovered = 0;
            List<Point> segment = null; DateTime? previous = null; bool gap = false;
            foreach (var s in visible)
            {
                double? value = Value(s);
                if (!value.HasValue) { Cut(segment); segment = null; previous = null; gap = true; continue; }
                // Two seconds represents a missed tick in the one-second collector.
                if (segment != null && s.Time - previous.Value >= TimeSpan.FromSeconds(2)) { Cut(segment); segment = null; gap = true; }
                if (segment == null)
                {
                    segment = new List<Point>(); Segments.Add(segment); _breakBefore.Add(gap); _breakAfter.Add(false); gap = false;
                }
                var point = new Point(Plot.Left + (s.Time - Start).TotalSeconds / 1800 * Plot.Width,
                    Plot.Bottom - Math.Max(0, Math.Min(Maximum, value.Value)) / Maximum * Plot.Height);
                segment.Add(point);
                if (hovering && (HoverSample == null || Math.Abs(point.X - _hoverX.Value) < Math.Abs(HoverPoint.X - _hoverX.Value)))
                { HoverSample = s; HoverPoint = point; hovered = value.Value; }
                previous = s.Time;
            }
            // A line that stops short of "now" is cut as well: the collector missed ticks since.
            if (segment != null && End - previous.Value >= TimeSpan.FromSeconds(2)) Cut(segment);
            for (int i = 0; i < Segments.Count; i++)
            {
                if (Segments[i].Count == 1) Markers.Add(Segments[i][0]);
                else
                {
                    if (_breakBefore[i]) Markers.Add(Segments[i][0]);
                    if (_breakAfter[i]) Markers.Add(Segments[i][Segments[i].Count - 1]);
                }
            }
            if (HoverSample != null)
                HoverText = HoverSample.Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " · " + _metric.Label + " " + Format(hovered, _metric.Unit);
        }
        private void Cut(List<Point> segment)
        {
            if (segment != null) _breakAfter[Segments.Count - 1] = true;
        }
        private static string Format(double value, string unit)
        {
            if (unit == "%") return value.ToString("0.#", CultureInfo.InvariantCulture) + "%";
            if (unit == "B/s")
            {
                string[] units = { "B/s", "KiB/s", "MiB/s", "GiB/s" }; int step = 0;
                while (value >= 1024 && step < 3) { value /= 1024; step++; }
                return value.ToString(step == 0 ? "0" : "0.##", CultureInfo.InvariantCulture) + " " + units[step];
            }
            return value.ToString("0.##", CultureInfo.InvariantCulture) + " " + unit;
        }
        private double? Value(SystemHistorySample sample)
        {
            return _metric == null ? null : sample.Values[_metric.Key];
        }
        private FormattedText Label(string text, Brush brush, double size)
        {
            return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
        private void Text(DrawingContext dc, string text, Point point) { dc.DrawText(Label(text, AxisText, 10.5), point); }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc); if (_built != RenderSize) BuildGeometry(RenderSize);
            // 1px border = the panel in the border color with the panel color inset by one pixel.
            dc.DrawRoundedRectangle(PanelBorder, null, new Rect(RenderSize), 8, 8);
            if (RenderSize.Width > 2 && RenderSize.Height > 2)
                dc.DrawRoundedRectangle(PanelFill, null, new Rect(1, 1, RenderSize.Width - 2, RenderSize.Height - 2), 7, 7);
            for (int i = 0; i <= 3; i++)
            {
                FormattedText label = Label(Start.AddMinutes(i * 10).ToLocalTime().ToString("HH:mm"), AxisText, 10.5);
                double x = Plot.Left + i * Plot.Width / 3 - label.Width / 2;
                dc.DrawText(label, new Point(Math.Max(4, Math.Min(RenderSize.Width - label.Width - 6, x)), Plot.Bottom + 5));
            }
            for (int i = 0; i <= 2; i++)
            {
                double y = Plot.Bottom - Plot.Height * i / 2;
                dc.DrawLine(GridPen, new Point(Plot.Left, y), new Point(Plot.Right, y));
                Text(dc, (Maximum * i / 2 / _displayDivisor).ToString("0.##"), new Point(8, y - 7));
            }
            Text(dc, _metric == null ? "아직 기록이 없습니다." : AxisUnit, new Point(8, 4));
            Color color = MetricColor(_metric);
            Brush solid = Solid(color), area = Solid(Color.FromArgb(46, color.R, color.G, color.B));
            var line = new Pen(solid, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            line.Freeze();
            var stroke = new StreamGeometry(); var fill = new StreamGeometry();
            using (StreamGeometryContext strokeContext = stroke.Open())
            using (StreamGeometryContext fillContext = fill.Open())
                foreach (var segment in Segments.Where(s => s.Count > 1))
                {
                    strokeContext.BeginFigure(segment[0], false, false); strokeContext.PolyLineTo(segment.GetRange(1, segment.Count - 1), true, true);
                    fillContext.BeginFigure(new Point(segment[0].X, Plot.Bottom), true, true);
                    fillContext.PolyLineTo(segment, false, false); fillContext.LineTo(new Point(segment[segment.Count - 1].X, Plot.Bottom), false, false);
                }
            stroke.Freeze(); fill.Freeze();
            dc.DrawGeometry(area, null, fill); dc.DrawGeometry(null, line, stroke);
            foreach (Point marker in Markers) dc.DrawEllipse(solid, null, marker, 2.5, 2.5);
            if (_metric != null && Segments.Count == 0)
                Text(dc, "측정 가능한 기록이 없습니다.", new Point(Plot.Left + 6, Plot.Top + 6));
            if (HoverSample != null)
            {
                dc.DrawLine(GuidePen, new Point(HoverPoint.X, Plot.Top), new Point(HoverPoint.X, Plot.Bottom));
                dc.DrawEllipse(solid, HighlightPen, HoverPoint, 4, 4);
            }
        }
    }
}
