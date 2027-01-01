using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace CodexUsageMeter
{
    internal sealed class LayoutContentItem
    {
        public string Id { get; set; }
        public string Label { get; set; }
        internal FrameworkElement Element;
        // What of the item changes with its content. The saved box states the size of the item, so none of it may scale the text.
        internal bool Line;                 // one line of text: only its width changes
        internal FrameworkElement Extra;    // a line inside the item that comes and goes
        internal TextBlock Wrapped;         // a text inside the item that can need more lines
        internal bool Fills;                // stretches over the height the rest of the card leaves
    }

    // One line of card text with its wordings from full to short. A line that lost its room is worded shorter, never smaller.
    internal static class CardLine
    {
        private static readonly DependencyProperty WordingsProperty =
            DependencyProperty.RegisterAttached("Wordings", typeof(string[]), typeof(CardLine), new PropertyMetadata(null));

        internal static void Show(TextBlock line, params string[] wordings)
        {
            string[] shown = (string[])line.GetValue(WordingsProperty);
            // Runs every second with the countdown; an unchanged list keeps the wording chosen for the room.
            if (shown != null && shown.SequenceEqual(wordings) && wordings.Contains(line.Text)) return;
            line.SetValue(WordingsProperty, wordings);
            line.Text = wordings[0];
        }

        internal static string[] Wordings(TextBlock line)
        {
            string[] wordings = (string[])line.GetValue(WordingsProperty);
            return wordings != null && wordings.Contains(line.Text) ? wordings : new[] { line.Text };
        }

        internal static Size Measure(TextBlock line, string wording)
        {
            TextBlock probe = new TextBlock { Text = wording, FontFamily = line.FontFamily, FontSize = line.FontSize, FontStyle = line.FontStyle,
                FontWeight = line.FontWeight, FontStretch = line.FontStretch, Padding = line.Padding };
            Typography.SetNumeralAlignment(probe, Typography.GetNumeralAlignment(line));
            TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(line));
            probe.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
            return probe.DesiredSize;
        }
    }

    internal static class CardContentLayout
    {
        internal static void RestoreVisibility(LayoutTile tile)
        {
            foreach (var entry in tile.SuppressedItems) entry.Key.Visibility = entry.Value;
            tile.SuppressedItems.Clear();
        }

        internal static void ApplyVisibility(LayoutTile tile)
        {
            foreach (LayoutContentItem item in tile.ContentItems())
                if (!tile.Settings.ShowsItem(item.Id))
                {
                    tile.SuppressedItems[item.Element] = item.Element.Visibility;
                    item.Element.Visibility = Visibility.Collapsed;
                }
        }

        internal static List<LayoutContentItem> VisibleItems(LayoutTile tile)
        {
            return tile.ContentItems().Where(item => item.Element.IsVisible && item.Element.ActualWidth > 1 && item.Element.ActualHeight > 1).ToList();
        }

        internal static Rect InnerBounds(LayoutTile tile)
        {
            Thickness padding = tile.Card.Padding, border = tile.Card.BorderThickness;
            double x = padding.Left + border.Left, y = padding.Top + border.Top;
            return new Rect(x, y, Math.Max(1, tile.Card.ActualWidth - x - padding.Right - border.Right),
                Math.Max(1, tile.Card.ActualHeight - y - padding.Bottom - border.Bottom));
        }

        internal static LayoutItemSettings Position(LayoutTile tile, LayoutContentItem item) { return Position(tile, item, 1); }

        private static LayoutItemSettings Position(LayoutTile tile, LayoutContentItem item, double grow)
        {
            Rect inner = InnerBounds(tile);
            Rect bounds = item.Element.TransformToAncestor(tile.Card).TransformBounds(new Rect(item.Element.RenderSize));
            bounds.Inflate(bounds.Width * (grow - 1) / 2, bounds.Height * (grow - 1) / 2);
            var position = new LayoutItemSettings { Id = item.Id, X = (bounds.X - inner.X) / inner.Width, Y = (bounds.Y - inner.Y) / inner.Height,
                Width = bounds.Width / inner.Width, Height = bounds.Height / inner.Height };
            position.Normalize(); return position;
        }

        // The box an edit starts from: where the item is seen, at the size it was given. An item that had to shrink because
        // its content found no room would otherwise be saved smaller with every edit.
        internal static LayoutItemSettings EditStart(LayoutTile tile, LayoutContentItem item)
        {
            double shrink;
            return Position(tile, item, tile.ShrunkItems.TryGetValue(item.Id, out shrink) ? 1 / shrink : 1);
        }

        internal static List<LayoutItemSettings> Capture(LayoutTile tile)
        {
            return VisibleItems(tile).Select(item => Position(tile, item)).ToList();
        }

        // The height of the card body whose stretching rows match their saved boxes. Left to the card, those rows change
        // height with the rest of the content (a model limit line, an error, a device that came or went) and their text with them.
        internal static double BodyHeight(LayoutTile tile, double width, double height, double automatic)
        {
            var filling = tile.ContentItems().Where(item => item.Fills && item.Element.Visibility == Visibility.Visible)
                .Select(item => new { item.Element, Saved = tile.Settings.ItemLayouts.FirstOrDefault(value => value.Id == item.Id) })
                .Where(item => item.Saved != null).ToArray();
            if (filling.Length == 0) return automatic;
            UniformGrid grid = filling[0].Element.Parent as UniformGrid;
            int columns = grid == null ? 1 : grid.Columns;
            int rows = grid == null ? 1 : (grid.Children.Cast<UIElement>().Count(child => child.Visibility == Visibility.Visible) + columns - 1) / columns;
            double cellWidth = grid == null ? width : (width - grid.Margin.Left - grid.Margin.Right) / columns;
            double cellHeight = grid == null ? filling[0].Element.DesiredSize.Height : (grid.DesiredSize.Height - grid.Margin.Top - grid.Margin.Bottom) / rows;
            double saved = filling.Min(item => {
                Thickness margin = item.Element.Margin;
                return item.Saved.Height * height * (cellWidth - margin.Left - margin.Right) / (item.Saved.Width * width) + margin.Top + margin.Bottom;
            });
            return tile.Content.DesiredSize.Height + rows * Math.Max(0, saved - cellHeight);
        }

        private const double LineGap = 12, BlockGap = 4, StackGap = 2;

        private sealed class Placement
        {
            internal LayoutContentItem Item;
            internal Matrix Basis, Layout, UndoLayout;
            internal Rect Natural, Target;
            internal bool Saved;
            internal double Scale, Shrink = 1, Left, Top;
            // Lines only: the room between the card edges and the blocks beside the line, and the wording that fits it.
            internal double Low, High, Width;
            internal string[] Wordings;
            internal int Wording;
            internal double Center { get { return Target.X + Target.Width / 2; } }
            internal Rect Bounds { get { return new Rect(Left, Top, Natural.Width * Scale, Natural.Height * Scale); } }
        }

        internal static void Apply(LayoutTile tile)
        {
            if (tile.ContentItems == null || tile.ShowingHistory || tile.Content.ActualWidth <= 0 || tile.Content.ActualHeight <= 0) return;
            bool custom = tile.Settings != null && tile.Settings.ItemLayouts.Count > 0;
            LayoutItemSettings header = custom ? tile.Settings.ItemLayouts.FirstOrDefault(value => value.Id == "header") : null;
            double headerX = header == null ? 0 : header.X * tile.Surface.ActualWidth;
            double headerY = header == null ? 0 : header.Y * tile.Surface.ActualHeight;
            tile.Header.Width = header == null ? tile.Surface.ActualWidth : header.Width * tile.Surface.ActualWidth;
            tile.Header.Height = header == null ? Double.NaN : header.Height * tile.Surface.ActualHeight;
            Canvas.SetLeft(tile.Header, headerX); Canvas.SetTop(tile.Header, headerY);
            tile.ShrunkItems.Clear();
            double bodyTop = tile.Header.Visibility == Visibility.Collapsed ? 0 : headerY + Math.Max(tile.Header.ActualHeight, tile.Header.DesiredSize.Height);
            List<Placement> placements = new List<Placement>();
            foreach (LayoutContentItem item in tile.ContentItems())
            {
                FrameworkElement element = item.Element;
                if (item.Id == "header") { element.RenderTransform = Transform.Identity; continue; }
                LayoutItemSettings saved = custom ? tile.Settings.ItemLayouts.FirstOrDefault(value => value.Id == item.Id) : null;
                if (saved == null && item.Wrapped != null) LimitLines(item.Wrapped, Double.PositiveInfinity);
                if (!custom)
                {
                    if (!element.RenderTransform.Value.IsIdentity) element.RenderTransform = Transform.Identity;
                    if (item.Line) SetWording((TextBlock)element, CardLine.Wordings((TextBlock)element)[0]);
                    continue;
                }
                if (!element.IsVisible || element.ActualWidth <= 1 || element.ActualHeight <= 1) continue;
                GeneralTransform transform = element.TransformToAncestor(tile.Surface);
                Point origin = transform.Transform(new Point()), xAxis = transform.Transform(new Point(1, 0)), yAxis = transform.Transform(new Point(0, 1));
                Matrix basis = new Matrix(xAxis.X - origin.X, xAxis.Y - origin.Y, yAxis.X - origin.X, yAxis.Y - origin.Y, origin.X, origin.Y);
                // WPF applies LayoutTransform before RenderTransform. Remove the render
                // transform in that coordinate space (a single visible ring has a 1.1x layout scale).
                Matrix layout = element.LayoutTransform.Value, undoLayout = layout;
                if (!undoLayout.HasInverse) continue;
                undoLayout.Invert();
                Matrix inverse = layout; inverse.Append(element.RenderTransform.Value); inverse.Append(undoLayout);
                if (!inverse.HasInverse) continue;
                inverse.Invert(); inverse.Append(basis); basis = inverse;
                if (basis.M11 <= 0 || basis.M22 <= 0) continue;
                Rect natural = new Rect(basis.OffsetX, basis.OffsetY, element.ActualWidth * basis.M11, element.ActualHeight * basis.M22);
                Rect target;
                if (saved != null)
                    target = new Rect(saved.X * tile.Surface.ActualWidth, saved.Y * tile.Surface.ActualHeight,
                        saved.Width * tile.Surface.ActualWidth, saved.Height * tile.Surface.ActualHeight);
                else
                {
                    // New or restored items keep the original automatic layout inside the card.
                    double fit = Math.Min(1, Math.Min(tile.Surface.ActualWidth / tile.Content.ActualWidth, Math.Max(1, tile.Surface.ActualHeight - bodyTop) / tile.Content.ActualHeight));
                    target = new Rect((tile.Surface.ActualWidth - tile.Content.ActualWidth * fit) / 2 + natural.X * fit,
                        bodyTop + natural.Y * fit, natural.Width * fit, natural.Height * fit);
                }
                placements.Add(new Placement { Item = item, Basis = basis, Layout = layout, UndoLayout = undoLayout, Natural = natural, Target = target, Saved = saved != null });
            }
            RaiseResets(tile, placements);
            foreach (Placement block in placements.Where(value => !value.Item.Line)) FitBlock(tile, block, placements);
            FitLines(tile, placements);
            foreach (Placement placed in placements)
            {
                if (placed.Shrink < 1) tile.ShrunkItems[placed.Item.Id] = placed.Shrink;
                Matrix next = new Matrix(placed.Scale, 0, 0, placed.Scale, (placed.Left - placed.Natural.X) / placed.Basis.M11, (placed.Top - placed.Natural.Y) / placed.Basis.M22);
                Matrix render = placed.UndoLayout; render.Append(next); render.Append(placed.Layout); next = render;
                Matrix current = placed.Item.Element.RenderTransform.Value;
                if (Math.Abs(next.M11 - current.M11) > 0.00001 || Math.Abs(next.OffsetX - current.OffsetX) > 0.0001 || Math.Abs(next.OffsetY - current.OffsetY) > 0.0001)
                    placed.Item.Element.RenderTransform = new MatrixTransform(next);
            }
        }

        // Beside the subscription the resets are never drawn smaller than it. Editors before 1.11.24 could not enlarge a long
        // line that reached the card edge, so saved boxes state such a smaller size without anyone wanting it.
        private static void RaiseResets(LayoutTile tile, List<Placement> placements)
        {
            Placement resets = placements.FirstOrDefault(value => value.Item.Id == "credits" && value.Item.Line), subscription = placements.FirstOrDefault(value => value.Item.Id == "subscription" && value.Item.Line);
            if (resets == null || subscription == null || resets.Target.Height >= subscription.Target.Height || !SameRow(resets.Target, subscription.Target)) return;
            double height = subscription.Target.Height, top = resets.Target.Y - (height - resets.Target.Height) / 2;
            resets.Target = new Rect(resets.Target.X, Math.Max(0, Math.Min(tile.Surface.ActualHeight - height, top)), resets.Target.Width, height);
        }

        // The smallest height the editor may give an item, in the card's inner bounds.
        internal static double MinimumHeight(LayoutTile tile, LayoutContentItem item)
        {
            LayoutContentItem subscription = item.Id == "credits" && item.Line ? VisibleItems(tile).FirstOrDefault(value => value.Id == "subscription") : null;
            if (subscription == null) return 0.02;
            LayoutItemSettings own = EditStart(tile, item), other = EditStart(tile, subscription);
            return SameRow(new Rect(own.X, own.Y, own.Width, own.Height), new Rect(other.X, other.Y, other.Width, other.Height)) ? Math.Min(own.Height, other.Height) : 0.02;
        }

        // A block keeps its size when its extra lines appear; they use the free room above and below its box.
        private static void FitBlock(LayoutTile tile, Placement block, List<Placement> placements)
        {
            TextBlock wrapped = block.Saved ? block.Item.Wrapped : null;
            double unit = block.Basis.M22, line = wrapped == null ? 0 : CardLine.Measure(wrapped, "0").Height;
            double extra = block.Item.Extra != null ? block.Item.Extra.DesiredSize.Height : wrapped != null ? Math.Max(0, wrapped.ActualHeight - line) : 0;
            Rect target = block.Target;
            block.Scale = Math.Min(target.Width / block.Natural.Width, target.Height / (block.Natural.Height - extra * unit));
            double low = 0, high = tile.Surface.ActualHeight, header = Canvas.GetTop(tile.Header) + ((FlexibleHeaderGrid)tile.Header).NaturalHeight;
            if (tile.Header.Visibility != Visibility.Collapsed && header <= target.Y + 1) low = header;
            foreach (Rect other in placements.Where(value => value != block && (value.Item.Line || (value.Target.X < target.Right - 1 && value.Target.Right > target.X + 1))).Select(value => value.Target))
                if (other.Bottom <= target.Y + 1) low = Math.Max(low, other.Bottom + StackGap);
                else if (other.Y >= target.Bottom - 1) high = Math.Min(high, other.Y - StackGap);
            low = Math.Min(low, target.Y); high = Math.Max(high, target.Bottom);
            if (wrapped != null)
                LimitLines(wrapped, line * Math.Max(1, Math.Floor(((high - low) / (block.Scale * unit) - block.Item.Element.ActualHeight + wrapped.ActualHeight) / line + 0.01)));
            double height = block.Natural.Height * block.Scale;
            if (height > target.Height + 0.01) { block.Shrink = Math.Min(1, (high - low) / height); block.Scale *= block.Shrink; height *= block.Shrink; }
            block.Left = target.X + (target.Width - block.Natural.Width * block.Scale) / 2;
            block.Top = Math.Max(low, Math.Min(high - height, target.Y + (target.Height - height) / 2));
        }

        // Lines beyond the room are cut with an ellipsis and stay readable in the tooltip.
        private static void LimitLines(TextBlock text, double height)
        {
            if (text.MaxHeight != height) text.MaxHeight = height;
            object full = text.ActualHeight >= height - 0.5 ? text.Text : null;
            if (!Object.Equals(text.ToolTip, full)) text.ToolTip = full;
        }

        // The height of a line's box is its text size whatever the text says. A longer text grows out of the box into free
        // room and moves its row neighbour; without room the widest line of the row takes its next shorter wording.
        private static void FitLines(LayoutTile tile, List<Placement> placements)
        {
            List<Rect> blocks = placements.Where(value => !value.Item.Line).Select(value => value.Bounds)
                .Concat(tile.Header.Children.OfType<FrameworkElement>().Where(child => child.IsVisible).Select(child => child.TransformToAncestor(tile.Surface).TransformBounds(new Rect(child.RenderSize)))).ToList();
            List<Placement> lines = placements.Where(value => value.Item.Line).ToList();
            while (lines.Count > 0)
            {
                List<Placement> row = lines.Where(line => SameRow(line.Target, lines[0].Target)).OrderBy(line => line.Center).ToList();
                lines = lines.Except(row).ToList();
                foreach (Placement line in row)
                {
                    line.Scale = line.Target.Height / line.Natural.Height;
                    line.High = tile.Surface.ActualWidth;
                    foreach (Rect block in blocks.Where(block => SameRow(block, line.Target)))
                        if (block.X + block.Width / 2 < line.Center) line.Low = Math.Max(line.Low, block.Right + BlockGap);
                        else line.High = Math.Min(line.High, block.X - BlockGap);
                    line.Low = Math.Min(line.Low, line.Target.X); line.High = Math.Max(line.High, line.Target.Right);
                    line.Wordings = CardLine.Wordings((TextBlock)line.Item.Element);
                    Reword(line, 0);
                }
                while (!FitRow(row))
                {
                    // Lines of equal width differ by rounding noise only. Each pass must then pick the same one, or the wordings swap forever.
                    Placement widest = null;
                    foreach (Placement line in row.Where(line => line.Wording + 1 < line.Wordings.Length))
                        if (widest == null || line.Width > widest.Width - 0.01) widest = line;
                    if (widest != null) { Reword(widest, widest.Wording + 1); continue; }
                    // Even the shortest wordings do not fit at the size this row was given.
                    double shrink = Math.Min(row.Min(line => (line.High - line.Low) / line.Width),
                        (row.Max(line => line.High) - row.Min(line => line.Low) - LineGap * (row.Count - 1)) / row.Sum(line => line.Width));
                    foreach (Placement line in row) { line.Shrink = Math.Max(0.1, Math.Min(1, shrink)); line.Scale *= line.Shrink; line.Width *= line.Shrink; }
                    FitRow(row);
                    break;
                }
                foreach (Placement line in row)
                {
                    line.Left += (line.Width - line.Natural.Width * line.Scale) / 2;
                    line.Top = line.Target.Y + (line.Target.Height - line.Natural.Height * line.Scale) / 2;
                    SetWording((TextBlock)line.Item.Element, line.Wordings[line.Wording]);
                }
            }
        }

        private static void Reword(Placement line, int wording)
        {
            line.Wording = wording;
            line.Width = CardLine.Measure((TextBlock)line.Item.Element, line.Wordings[wording]).Width * line.Basis.M11 * line.Scale;
        }

        private static void SetWording(TextBlock line, string wording) { if (line.Text != wording) line.Text = wording; }

        private static bool SameRow(Rect a, Rect b)
        { return Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y) > 0.2 * Math.Min(a.Height, b.Height); }

        // Each line stays centered on its box unless an edge or a neighbour moves it. False when the row has no room.
        private static bool FitRow(List<Placement> row)
        {
            for (int n = 0; n < row.Count; n++)
            {
                Placement line = row[n];
                line.Left = Math.Max(line.Low, Math.Min(line.High - line.Width, line.Center - line.Width / 2));
                if (n > 0) line.Left = Math.Max(line.Left, row[n - 1].Left + row[n - 1].Width + LineGap);
            }
            for (int n = row.Count - 1; n >= 0; n--)
                row[n].Left = Math.Min(row[n].Left, (n == row.Count - 1 ? row[n].High : Math.Min(row[n].High, row[n + 1].Left - LineGap)) - row[n].Width);
            return row.All(line => line.Left >= line.Low - 0.01);
        }
    }

    internal static class LayoutSnap
    {
        // Coordinates are relative to the card's inner rectangle. Tolerance is converted
        // from screen DIPs by the caller, so zoom never changes the magnetic distance.
        internal static Rect Apply(Rect proposed, IEnumerable<Rect> siblings, bool resize,
            double toleranceX, double toleranceY, out double? guideX, out double? guideY)
        {
            double[] xs = new[] { 0.0, 0.5, 1.0 }.Concat(siblings.SelectMany(r => new[] { r.Left, r.Left + r.Width / 2, r.Right })).ToArray();
            double[] ys = new[] { 0.0, 0.5, 1.0 }.Concat(siblings.SelectMany(r => new[] { r.Top, r.Top + r.Height / 2, r.Bottom })).ToArray();
            guideX = guideY = null;
            if (!resize)
            {
                double x = Move(proposed.X, proposed.Width, xs, toleranceX, out guideX);
                double y = Move(proposed.Y, proposed.Height, ys, toleranceY, out guideY);
                return new Rect(x, y, proposed.Width, proposed.Height);
            }
            double factor = 1, best = 1.0000001;
            double minimum = Math.Max(0.025 / proposed.Width, 0.02 / proposed.Height);
            double maximum = Math.Min((1 - proposed.X) / proposed.Width, (1 - proposed.Y) / proposed.Height);
            foreach (double candidate in xs.SelectMany(line => new[] { (line - proposed.X) / proposed.Width, (line - proposed.X) * 2 / proposed.Width })
                .Concat(ys.SelectMany(line => new[] { (line - proposed.Y) / proposed.Height, (line - proposed.Y) * 2 / proposed.Height })))
            {
                if (candidate < minimum || candidate > maximum) continue;
                double distance = Math.Max(Math.Abs(candidate - 1) * proposed.Width / toleranceX,
                    Math.Abs(candidate - 1) * proposed.Height / toleranceY);
                if (distance < best) { best = distance; factor = candidate; }
            }
            Rect result = new Rect(proposed.X, proposed.Y, proposed.Width * factor, proposed.Height * factor);
            if (best <= 1.0000001)
            {
                guideX = MatchingLine(result.X, result.Width, xs);
                guideY = MatchingLine(result.Y, result.Height, ys);
            }
            return result;
        }

        private static double Move(double start, double length, double[] lines, double tolerance, out double? guide)
        {
            double best = tolerance + 0.000000001, result = start; guide = null;
            foreach (double line in lines)
                foreach (double anchor in new[] { 0.0, 0.5, 1.0 })
                {
                    double candidate = line - length * anchor, distance = Math.Abs(candidate - start);
                    if (candidate < 0 || candidate + length > 1 || distance >= best) continue;
                    best = distance; result = candidate; guide = line;
                }
            return result;
        }

        private static double? MatchingLine(double start, double length, double[] lines)
        {
            foreach (double line in lines)
                if (Math.Abs(start + length - line) < 0.0000001 || Math.Abs(start + length / 2 - line) < 0.0000001) return line;
            return null;
        }
    }

    internal sealed class LayoutContentAdorner : Adorner
    {
        private readonly LayoutTile _tile;
        private readonly Visual _dragSurface;
        private readonly Canvas _canvas = new Canvas { Background = Brushes.Transparent, ClipToBounds = true };
        private readonly Dictionary<string, ItemHandles> _handles = new Dictionary<string, ItemHandles>();
        private readonly Action<string> _select;
        private readonly Action<string, double, double, double, double> _change;
        // Only the selected and the pointed item show a name tag and handles; every other item keeps a faint outline
        // so the card content stays readable while its pieces remain grabbable.
        private static readonly Brush QuietBorder = Frozen("#5571717A"), ActiveBorder = Frozen("#72D4B5");
        private string _signature, _selectedId, _hoveredId;

        private sealed class ItemHandles
        {
            internal Grid Group;
            internal Thumb Move, Resize;
            internal Border NameTag;
        }

        private static Brush Frozen(string hex) { Brush brush = LayoutEditor.Brush(hex); brush.Freeze(); return brush; }
        private Rect _lastBounds = Rect.Empty;
        private readonly Canvas _guides = new Canvas { IsHitTestVisible = false };
        internal Func<ModifierKeys> ReadModifiers = () => Keyboard.Modifiers;

        internal LayoutContentAdorner(LayoutTile tile, Visual dragSurface, Action<string> select,
            Action<string, double, double, double, double> change) : base(tile.Card)
        {
            _tile = tile; _dragSurface = dragSurface; _select = select; _change = change;
            AddVisualChild(_canvas);
            Panel.SetZIndex(_guides, 100);
            Unloaded += delegate { ClearGuides(); };
        }

        internal void Refresh(string selected)
        {
            var items = CardContentLayout.VisibleItems(_tile);
            string signature = String.Join("|", items.Select(item => item.Id));
            if (_signature != signature)
            {
                _signature = signature; _canvas.Children.Clear(); _handles.Clear();
                foreach (LayoutContentItem item in items)
                {
                    string id = item.Id;
                    var parts = new ItemHandles { Group = new Grid { Tag = id }, Move = Handle(item, false), Resize = Handle(item, true) };
                    parts.NameTag = new Border { Tag = "name-tag:" + id, Background = LayoutEditor.Brush("#315D4E"), Padding = new Thickness(4, 1, 4, 1), IsHitTestVisible = false,
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                        Child = new TextBlock { Text = item.Label, FontSize = 10, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis } };
                    parts.Group.MouseEnter += delegate { _hoveredId = id; ApplyStates(); };
                    parts.Group.MouseLeave += delegate { if (_hoveredId == id) { _hoveredId = null; ApplyStates(); } };
                    parts.Group.Children.Add(parts.Move); parts.Group.Children.Add(parts.NameTag); parts.Group.Children.Add(parts.Resize);
                    _canvas.Children.Add(parts.Group); _handles.Add(id, parts);
                }
                _canvas.Children.Add(_guides);
                ClearGuides();
            }
            foreach (LayoutContentItem item in items)
            {
                Grid group = _handles[item.Id].Group;
                Rect bounds = item.Element.TransformToAncestor(_tile.Card).TransformBounds(new Rect(item.Element.RenderSize));
                Canvas.SetLeft(group, bounds.X); Canvas.SetTop(group, bounds.Y); group.Width = bounds.Width; group.Height = bounds.Height;
            }
            _selectedId = selected; ApplyStates();
            AdornerLayer layer = VisualTreeHelper.GetParent(this) as AdornerLayer;
            Visual parent = layer == null ? null : VisualTreeHelper.GetParent(layer) as Visual;
            if (parent != null)
            {
                Rect bounds = _tile.Card.TransformToAncestor(parent).TransformBounds(new Rect(_tile.Card.RenderSize));
                if (bounds != _lastBounds) { _lastBounds = bounds; layer.Update(_tile.Card); }
            }
        }

        private void ApplyStates()
        {
            foreach (KeyValuePair<string, ItemHandles> entry in _handles)
            {
                bool selected = entry.Key == _selectedId, hovered = entry.Key == _hoveredId, active = selected || hovered;
                ItemHandles parts = entry.Value;
                Panel.SetZIndex(parts.Group, selected ? 10 : hovered ? 5 : 0);
                parts.Move.BorderBrush = active ? ActiveBorder : QuietBorder;
                parts.Move.BorderThickness = new Thickness(active ? 2 : 1);
                parts.NameTag.Visibility = parts.Resize.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private Thumb Handle(LayoutContentItem item, bool resize)
        {
            Thumb thumb = new Thumb { Tag = (resize ? "resize:" : "move:") + item.Id, Cursor = resize ? Cursors.SizeNWSE : Cursors.SizeAll,
                ToolTip = item.Label + (resize ? " · 끌어서 크기 조절" : " · 끌어서 위치 이동"), BorderBrush = QuietBorder, BorderThickness = new Thickness(1) };
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, resize ? LayoutEditor.Brush("#315D4E") : Brushes.Transparent);
            if (resize) border.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            else
            {
                var parent = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent);
                border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = parent });
                border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = parent });
            }
            if (resize)
            {
                FrameworkElementFactory label = new FrameworkElementFactory(typeof(TextBlock));
                label.SetValue(TextBlock.TextProperty, "◢"); label.SetValue(TextBlock.FontSizeProperty, 16.0);
                label.SetValue(TextBlock.ForegroundProperty, Brushes.White); label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                label.SetValue(TextBlock.BackgroundProperty, LayoutEditor.Brush("#315D4E"));
                label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
                label.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                border.AppendChild(label);
            }
            thumb.Template = new ControlTemplate(typeof(Thumb)) { VisualTree = border };
            if (resize) { thumb.Width = 22; thumb.Height = 22; thumb.HorizontalAlignment = HorizontalAlignment.Right; thumb.VerticalAlignment = VerticalAlignment.Bottom; }
            LayoutItemSettings initial = null; Point anchor = new Point(), start = new Point(); double scaleX = 1, scaleY = 1, minimum = 0.02; Rect inner = Rect.Empty;
            thumb.PreviewMouseLeftButtonDown += delegate { _select(item.Id); };
            thumb.DragStarted += delegate(object sender, DragStartedEventArgs e) {
                ClearGuides();
                _select(item.Id); initial = null;
                LayoutContentItem current = CardContentLayout.VisibleItems(_tile).FirstOrDefault(value => value.Id == item.Id);
                if (current == null) return;
                initial = CardContentLayout.EditStart(_tile, current); minimum = CardContentLayout.MinimumHeight(_tile, current); inner = CardContentLayout.InnerBounds(_tile);
                anchor = new Point(e.HorizontalOffset, e.VerticalOffset); start = thumb.TransformToAncestor(_dragSurface).Transform(anchor);
                GeneralTransform transform = _tile.Card.TransformToAncestor(_dragSurface);
                Point origin = transform.Transform(new Point());
                scaleX = Math.Max(0.001, transform.Transform(new Point(1, 0)).X - origin.X);
                scaleY = Math.Max(0.001, transform.Transform(new Point(0, 1)).Y - origin.Y);
            };
            thumb.DragDelta += delegate(object sender, DragDeltaEventArgs e) {
                if (initial == null) return;
                Point pointer = thumb.TransformToAncestor(_dragSurface).Transform(new Point(anchor.X + e.HorizontalChange, anchor.Y + e.VerticalChange));
                double dx = (pointer.X - start.X) / scaleX / inner.Width, dy = (pointer.Y - start.Y) / scaleY / inner.Height;
                double x = initial.X, y = initial.Y, width = initial.Width, height = initial.Height;
                if (resize)
                {
                    double horizontal = dx / width, vertical = dy / height;
                    double factor = 1 + (Math.Abs(horizontal) >= Math.Abs(vertical) ? horizontal : vertical);
                    // A line whose longer text reaches the card edge can still be enlarged; it moves or is worded shorter.
                    factor = Math.Max(Math.Max(0.025 / width, minimum / height), Math.Min(factor, Math.Min((item.Line ? 1 : 1 - x) / width, (1 - y) / height)));
                    width *= factor; height *= factor;
                }
                else { x = Math.Max(0, Math.Min(1 - width, x + dx)); y = Math.Max(0, Math.Min(1 - height, y + dy)); }
                double? guideX = null, guideY = null;
                if ((ReadModifiers() & ModifierKeys.Alt) == 0)
                {
                    Rect[] siblings = CardContentLayout.VisibleItems(_tile).Where(value => value.Id != item.Id)
                        .Select(value => CardContentLayout.Position(_tile, value))
                        .Select(value => new Rect(value.X, value.Y, value.Width, value.Height)).ToArray();
                    Rect snapped = LayoutSnap.Apply(new Rect(x, y, width, height), siblings, resize,
                        6 / (inner.Width * scaleX), 6 / (inner.Height * scaleY), out guideX, out guideY);
                    x = snapped.X; y = snapped.Y; width = snapped.Width; height = snapped.Height;
                }
                _change(item.Id, x, y, width, height);
                Refresh(item.Id);
                ClearGuides();
                if (guideX.HasValue) AddGuide(inner.X + guideX.Value * inner.Width, inner.Top, inner.X + guideX.Value * inner.Width, inner.Bottom, scaleX);
                if (guideY.HasValue) AddGuide(inner.Left, inner.Y + guideY.Value * inner.Height, inner.Right, inner.Y + guideY.Value * inner.Height, scaleY);
            };
            thumb.DragCompleted += delegate { initial = null; ClearGuides(); };
            thumb.LostMouseCapture += delegate { initial = null; ClearGuides(); };
            return thumb;
        }

        internal void ClearGuides() { _guides.Children.Clear(); }
        private void AddGuide(double x1, double y1, double x2, double y2, double scale)
        {
            _guides.Children.Add(new System.Windows.Shapes.Line {
                Tag = "layout-snap-guide", X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                Stroke = LayoutEditor.Brush("#6CCFFF"), StrokeThickness = 1 / scale
            });
        }

        protected override int VisualChildrenCount { get { return 1; } }
        protected override Visual GetVisualChild(int index) { return _canvas; }
        protected override Size MeasureOverride(Size constraint) { _canvas.Measure(AdornedElement.RenderSize); return AdornedElement.RenderSize; }
        protected override Size ArrangeOverride(Size finalSize) { _canvas.Arrange(new Rect(finalSize)); return finalSize; }
    }
}
