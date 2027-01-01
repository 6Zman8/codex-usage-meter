using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CodexUsageMeter
{
    // A saved header rectangle is an allocation, not a uniform scaling box.
    // Keep intrinsic descendants hittable when its height is below their minimum.
    internal sealed class FlexibleHeaderGrid : Grid
    {
        private double _naturalHeight;
        private bool _wrapped;
        // Expanded account headers: move the button row under the title when both no longer fit on one line.
        // Saved item placements keep the single-line shape so saved body items below it stay uncovered.
        internal bool WrapActions;
        private bool _savedPlacement;
        internal bool SavedPlacement
        {
            get { return _savedPlacement; }
            set { if (_savedPlacement != value) { _savedPlacement = value; InvalidateMeasure(); } }
        }
        internal double NaturalHeight { get { return _naturalHeight; } }
        protected override Size MeasureOverride(Size availableSize)
        {
            Size natural = base.MeasureOverride(new Size(availableSize.Width, Double.PositiveInfinity));
            if (WrapActions)
            {
                Panel title = (Panel)Children[0];
                bool wrap = !SavedPlacement && !Double.IsInfinity(availableSize.Width) &&
                    NaturalWidth((Panel)title.Children[0]) + 8 + NaturalWidth((Panel)Children[1]) > availableSize.Width;
                if (SetWrapped(wrap)) natural = base.MeasureOverride(new Size(availableSize.Width, Double.PositiveInfinity));
            }
            _naturalHeight = natural.Height;
            return natural;
        }
        // Horizontal rows measure their children at infinite width, so the children's sizes are the natural widths.
        private static double NaturalWidth(Panel row)
        {
            return row.Margin.Left + row.Margin.Right + row.Children.OfType<UIElement>().Sum(child => child.DesiredSize.Width);
        }
        private bool SetWrapped(bool wrap)
        {
            Panel actions = (Panel)Children[1];
            if (wrap == _wrapped) return false;
            _wrapped = wrap;
            Grid.SetRow(actions, wrap ? 1 : 0);
            Grid.SetColumn(actions, wrap ? 0 : 1);
            actions.HorizontalAlignment = wrap ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            actions.Margin = new Thickness(0, wrap ? 6 : 0, 0, 0);
            return true;
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            base.ArrangeOverride(new Size(finalSize.Width, Math.Max(finalSize.Height, _naturalHeight)));
            return finalSize;
        }
        protected override Geometry GetLayoutClip(Size layoutSlotSize) { return null; }
    }

    internal sealed class LayoutTile
    {
        public Border Card;
        public Viewbox Host;
        public Grid Content;
        public Grid Surface;
        public Grid Header;
        public Canvas HeaderHost;
        public Viewbox BodyHost;
        public Viewbox SurfaceHost;
        public HistoryView History;
        public bool ShowingHistory { get { return History != null && History.Visibility == Visibility.Visible; } }
        public Func<List<LayoutContentItem>> ContentItems;
        public readonly Dictionary<FrameworkElement, Visibility> SuppressedItems = new Dictionary<FrameworkElement, Visibility>();
        // Items whose content found no room at their saved size, with the factor they are drawn at.
        public readonly Dictionary<string, double> ShrunkItems = new Dictionary<string, double>();
        public LayoutCardSettings Settings;
        // The card's own padding. In a landscape window the card adds the height its content does not need.
        public Thickness Padding;
        public double MinimumHeight;
        public bool KeepNaturalHeight;
        public bool FitNaturalContent;
        public Rect Bounds;
    }

    // Keep finite fitting constraints even though ScrollViewer measures its content
    // with infinite height. Decide at the full width; only a shown scrollbar takes width.
    internal sealed class CardPanelScrollViewer : ScrollViewer
    {
        protected override Size MeasureOverride(Size constraint)
        {
            CardLayoutPanel panel = (CardLayoutPanel)Content;
            panel.ViewportHeight = constraint.Height;
            panel.LayoutWidth = constraint.Width;
            panel.Measure(new Size(Math.Max(1, constraint.Width), constraint.Height));
            VerticalScrollBarVisibility = panel.EmergencyScroll ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled;
            return base.MeasureOverride(constraint);
        }
    }

    // Fit complete rows to the viewport; preserve card edges while scaling their contents.
    internal sealed class CardLayoutPanel : Panel
    {
        internal readonly List<LayoutTile> Tiles = new List<LayoutTile>();
        internal int Columns = 1;
        internal double MinimumCardWidth = 360;
        internal double ViewportHeight = Double.PositiveInfinity;
        // Width without a scrollbar. A shown scrollbar narrows the measure; the cards keep
        // this layout and are scaled to the narrower width instead of reflowing their contents.
        internal double LayoutWidth = Double.NaN;
        internal bool EmergencyScroll;
        // A wide, short window: the window shape decides the columns, every row spans the full width,
        // and the cards are zoomed as a whole. Saved columns and card spans belong to the upright window.
        internal bool Landscape;
        private const double Gap = 10;

        internal LayoutTile Add(Border card)
        {
            card.Margin = new Thickness(0);
            Grid content = (Grid)card.Child;
            card.Child = null;
            Grid originalHeader = content.Children.OfType<Grid>().First(child => Grid.GetRow(child) == 0);
            content.Children.Remove(originalHeader);
            Grid header = new FlexibleHeaderGrid { WrapActions = "WrapActions".Equals(originalHeader.Tag) };
            while (originalHeader.RowDefinitions.Count > 0)
            {
                RowDefinition row = originalHeader.RowDefinitions[0];
                originalHeader.RowDefinitions.RemoveAt(0); header.RowDefinitions.Add(row);
            }
            while (originalHeader.ColumnDefinitions.Count > 0)
            {
                ColumnDefinition column = originalHeader.ColumnDefinitions[0];
                originalHeader.ColumnDefinitions.RemoveAt(0); header.ColumnDefinitions.Add(column);
            }
            while (originalHeader.Children.Count > 0)
            {
                UIElement child = originalHeader.Children[0];
                originalHeader.Children.RemoveAt(0); header.Children.Add(child);
            }
            content.RowDefinitions[0].Height = new GridLength(0);
            Grid surface = new Grid();
            Viewbox contentHost = new Viewbox { Child = content, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            Canvas headerHost = new Canvas(); headerHost.Children.Add(header);
            surface.Children.Add(contentHost); surface.Children.Add(headerHost);
            Viewbox surfaceHost = new Viewbox { Child = surface, Stretch = Stretch.None, StretchDirection = StretchDirection.DownOnly };
            card.Child = surfaceHost;
            Viewbox host = new Viewbox { Child = card, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            LayoutTile tile = new LayoutTile { Card = card, Host = host, Content = content, Surface = surface,
                Header = header, HeaderHost = headerHost, BodyHost = contentHost, SurfaceHost = surfaceHost, Padding = card.Padding };
            surface.LayoutUpdated += delegate { CardContentLayout.Apply(tile); };
            Tiles.Add(tile); Children.Add(host); return tile;
        }
        private static double NaturalHeight(LayoutTile tile)
        { return tile.MinimumHeight * (tile.Settings.Size == 0 ? 1 : tile.Settings.Size == 2 ? 1.5 : 1.15); }

        // The number of columns that lets complete cards be drawn largest.
        private int LandscapeColumns(List<LayoutTile> visible, double width, double height, out double zoom)
        {
            int best = 1;
            zoom = 0;
            for (int columns = 1; columns <= visible.Count; columns++)
            {
                int rows = (visible.Count + columns - 1) / columns;
                double natural = Enumerable.Range(0, rows).Sum(row => visible.Skip(row * columns).Take(columns).Max(tile => NaturalHeight(tile)));
                double fit = Math.Min(width / (MinimumCardWidth * columns + Gap * (columns - 1)), height / (natural + Gap * (rows - 1)));
                if (fit > zoom) { zoom = fit; best = columns; }
            }
            if (zoom == 0) zoom = 1;
            return best;
        }
        protected override Size MeasureOverride(Size available)
        {
            double width = Double.IsInfinity(available.Width) ? MinimumCardWidth : Math.Max(1, available.Width);
            double shrink = LayoutWidth > width && !Double.IsInfinity(LayoutWidth) ? width / LayoutWidth : 1;
            width /= shrink;
            List<LayoutTile> visible = Tiles.Where(tile => tile.Settings != null && tile.Settings.Visible && tile.Card.Visibility == Visibility.Visible).ToList();
            double zoom = 1;
            int columns;
            if (Landscape) columns = LandscapeColumns(visible, width, Math.Max(1, Math.Min(available.Height, ViewportHeight)), out zoom);
            else
            {
                columns = Math.Max(1, Columns);
                columns = Math.Max(1, Math.Min(columns, visible.Sum(tile => Math.Min(columns, tile.Settings.Span))));
            }
            width /= zoom;
            double horizontalGap = Math.Min(Gap, width / (columns * 4));
            double unit = (width - horizontalGap * (columns - 1)) / columns;
            List<List<LayoutTile>> rows = new List<List<LayoutTile>>();
            List<LayoutTile> row = null;
            int occupied = columns;
            foreach (LayoutTile tile in visible)
            {
                int span = Landscape ? 1 : Math.Min(columns, tile.Settings.Span);
                if (occupied + span > columns) { row = new List<LayoutTile>(); rows.Add(row); occupied = 0; }
                double cardWidth = unit * span + horizontalGap * (span - 1);
                double logicalWidth = Math.Max(MinimumCardWidth, cardWidth);
                double scale = cardWidth / logicalWidth;
                double height = NaturalHeight(tile) * scale;
                tile.Bounds = new Rect(occupied * (unit + horizontalGap), 0, cardWidth, height);
                tile.Card.Width = logicalWidth;
                row.Add(tile); occupied += span;
            }
            foreach (List<LayoutTile> items in rows)
            {
                if (Landscape)
                {
                    double rowUnit = (width - horizontalGap * (items.Count - 1)) / items.Count, rowHeight = items.Max(tile => tile.Bounds.Height);
                    for (int index = 0; index < items.Count; index++)
                    {
                        items[index].Bounds = new Rect(index * (rowUnit + horizontalGap), 0, rowUnit, rowHeight);
                        items[index].Card.Width = rowUnit;
                    }
                    continue;
                }
                foreach (IGrouping<int, LayoutTile> group in items.Where(tile => !tile.KeepNaturalHeight).GroupBy(tile => tile.Settings.Size))
                {
                    double alignedHeight = group.Max(tile => tile.Bounds.Height);
                    foreach (LayoutTile tile in group) tile.Bounds = new Rect(tile.Bounds.X, 0, tile.Bounds.Width, alignedHeight);
                }
            }
            double naturalHeight = rows.Sum(items => items.Max(tile => tile.Bounds.Height));
            double finiteHeight = Math.Min(available.Height, ViewportHeight) / zoom;
            double availableHeight = Double.IsInfinity(finiteHeight) ? naturalHeight + Gap * Math.Max(0, rows.Count - 1) : Math.Max(1, finiteHeight);
            double gap = rows.Count < 2 ? 0 : Math.Min(Gap, availableHeight / (rows.Count * 4));
            var minimums = visible.ToDictionary(tile => tile, tile => {
                Thickness padding = tile.Padding, border = tile.Card.BorderThickness;
                double verticalInsets = padding.Top + padding.Bottom + border.Top + border.Bottom;
                double innerWidth = tile.Card.Width - padding.Left - padding.Right - border.Left - border.Right;
                LayoutItemSettings saved = tile.Settings.ItemLayouts.FirstOrDefault(item => item.Id == "header");
                ((FlexibleHeaderGrid)tile.Header).SavedPlacement = tile.Settings.ItemLayouts.Count > 0;
                tile.Header.Width = innerWidth * (saved == null ? 1 : saved.Width);
                tile.Header.Height = Double.NaN;
                tile.Header.Measure(new Size(tile.Header.Width, Double.PositiveInfinity));
                double intrinsicHeader = tile.Header.Visibility == Visibility.Collapsed ? 0 : ((FlexibleHeaderGrid)tile.Header).NaturalHeight;
                // Saved Y is relative to the inner card. The intrinsic header
                // must fit below that anchor, even when its saved allocation is tiny.
                double requiredHeader = intrinsicHeader / (saved == null ? 1 : 1 - saved.Y);
                double bodyMinimum = RequiredControlHeight(tile.Content);
                double innerMinimum = saved == null ? intrinsicHeader + bodyMinimum : Math.Max(requiredHeader, bodyMinimum);
                return (innerMinimum + verticalInsets) * tile.Bounds.Width / tile.Card.Width;
            });
            double ordinaryFit = naturalHeight == 0 ? 1 : Math.Min(1,
                Math.Max(1, availableHeight - gap * Math.Max(0, rows.Count - 1)) / naturalHeight);
            bool scrolled = EmergencyScroll;
            EmergencyScroll = visible.Any(tile => !tile.FitNaturalContent && tile.Bounds.Height * ordinaryFit < minimums[tile]);
            // The viewer owns the scrollbar decision, and a re-measure of this panel alone
            // reports a viewport-clipped desired size that never reaches it.
            UIElement viewer = Parent as UIElement;
            if (EmergencyScroll != scrolled && viewer != null) viewer.InvalidateMeasure();
            if (EmergencyScroll)
            {
                foreach (LayoutTile tile in visible)
                    tile.Bounds = new Rect(tile.Bounds.X, 0, tile.Bounds.Width, Math.Max(tile.Bounds.Height, minimums[tile]));
                naturalHeight = rows.Sum(items => items.Max(tile => tile.Bounds.Height));
                availableHeight = naturalHeight + gap * Math.Max(0, rows.Count - 1);
            }
            double fit = naturalHeight == 0 ? 1 : Math.Min(Landscape ? Double.PositiveInfinity : 1, Math.Max(1, availableHeight - gap * Math.Max(0, rows.Count - 1)) / naturalHeight);
            double top = 0;
            foreach (List<LayoutTile> items in rows)
            {
                double natural = items.Max(tile => tile.Bounds.Height), height = natural * fit;
                foreach (LayoutTile tile in items)
                {
                    tile.Bounds = new Rect(tile.Bounds.X, top, tile.Bounds.Width, tile.Bounds.Height * fit);
                    tile.Card.Height = tile.Bounds.Height * tile.Card.Width / tile.Bounds.Width;
                    Thickness padding = tile.Padding, border = tile.Card.BorderThickness;
                    if (Landscape && !tile.ShowingHistory)
                    {
                        // Saved positions are shares of the upright card's height, so the content keeps that height:
                        // centered in a stretched row, with the headers of the row's cards on one line.
                        double above = Math.Max(0, tile.Card.Height - natural) / 2;
                        double content = Math.Min(natural, Math.Max(NaturalHeight(tile), minimums[tile]));
                        padding.Top += above;
                        padding.Bottom += Math.Max(0, tile.Card.Height - content - above);
                    }
                    tile.Card.Padding = padding;
                    double innerWidth = Math.Max(1, tile.Card.Width - padding.Left - padding.Right - border.Left - border.Right);
                    double innerHeight = Math.Max(1, tile.Card.Height - padding.Top - padding.Bottom - border.Top - border.Bottom);
                    tile.Content.Width = innerWidth;
                    bool custom = tile.Settings.ItemLayouts.Count > 0;
                    tile.Header.Width = innerWidth; tile.Header.Height = Double.NaN;
                    tile.Header.Measure(new Size(innerWidth, Double.PositiveInfinity));
                    double headerHeight = tile.Header.Visibility == Visibility.Collapsed ? 0 : tile.Header.DesiredSize.Height;
                    tile.BodyHost.Margin = custom ? new Thickness(0) : new Thickness(0, headerHeight, 0, 0);
                    tile.BodyHost.Stretch = custom ? Stretch.None : Stretch.Uniform;
                    tile.SurfaceHost.Stretch = tile.FitNaturalContent || tile.ShowingHistory ? Stretch.Uniform : Stretch.None;
                    tile.Content.VerticalAlignment = custom ? VerticalAlignment.Top : VerticalAlignment.Stretch;
                    tile.Content.Height = Double.NaN;
                    tile.Content.Measure(new Size(innerWidth, Double.PositiveInfinity));
                    // Automatic grids must use the card viewport: their star rows fit
                    // the body, while the header continues to span both card edges.
                    // Saved free placements retain their original natural coordinate space.
                    double bodyHeight = Math.Max(1, innerHeight - headerHeight);
                    tile.Content.Height = Math.Max(bodyHeight, tile.Content.DesiredSize.Height);
                    if (custom) tile.Content.Height = CardContentLayout.BodyHeight(tile, innerWidth, innerHeight, tile.Content.Height);
                    tile.Surface.Width = innerWidth;
                    tile.Surface.Height = tile.ShowingHistory ? Math.Max(170, innerHeight) : tile.FitNaturalContent && !custom ? Math.Max(innerHeight, tile.Content.Height + headerHeight) : innerHeight;
                    tile.Surface.ClipToBounds = custom;
                    tile.Host.Visibility = Visibility.Visible;
                    tile.Bounds.Scale(shrink * zoom, shrink * zoom);
                    tile.Host.StretchDirection = Landscape ? StretchDirection.Both : StretchDirection.DownOnly;
                    tile.Host.Measure(tile.Bounds.Size);
                }
                top += height + gap;
            }
            foreach (LayoutTile tile in Tiles.Except(visible)) { tile.Host.Visibility = Visibility.Collapsed; tile.Host.Measure(new Size(0, 0)); }
            return new Size(width * shrink * zoom, Math.Max(0, top - (rows.Count > 0 ? gap : 0)) * shrink * zoom);
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (LayoutTile tile in Tiles.Where(tile => tile.Host.Visibility == Visibility.Visible))
            {
                tile.Host.Arrange(tile.Bounds); CardContentLayout.Apply(tile);
            }
            return finalSize;
        }
        private static double RequiredControlHeight(DependencyObject parent)
        {
            double height = 1; // A positive body viewport is required even without buttons.
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                FrameworkElement element = child as FrameworkElement;
                if (element != null && element.Visibility == Visibility.Collapsed) continue;
                Button button = child as Button;
                if (button != null)
                {
                    button.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
                    height = Math.Max(height, button.DesiredSize.Height);
                }
                height = Math.Max(height, RequiredControlHeight(child));
            }
            return height;
        }
    }

    internal sealed class DashboardLayoutView
    {
        private readonly Window _window;
        private readonly CardLayoutPanel[] _panels = new CardLayoutPanel[2];
        private readonly LayoutTile[,] _tiles = new LayoutTile[2, 3];
        internal DateTime RenderDate { get; private set; }
        private readonly TextBlock[] _empty = new TextBlock[2];
        private readonly Grid[] _compactQuotas = new Grid[2];
        private readonly Viewbox[] _compactQuotaHosts = new Viewbox[2];
        private bool _editing;
        private readonly UniformGrid _compactPcItems;
        private static readonly GridLength[] PowerCells = { new GridLength(1, GridUnitType.Star), new GridLength(8), new GridLength(1, GridUnitType.Star) };
        private GridLength _portraitPowerRow;

        internal IEnumerable<LayoutTile> Tiles(bool compact) { return _panels[compact ? 1 : 0].Tiles; }

        internal bool Landscape { get { return _panels[1].Landscape; } }

        // The widget window on its side: cards next to each other, the power buttons in a column at the right edge.
        internal void SetLandscape(bool landscape)
        {
            if (landscape == Landscape) return;
            _panels[1].Landscape = landscape;
            _panels[1].InvalidateMeasure();
            // Like 전체/위젯, the button names the view it switches to.
            Button orientation = Find<Button>("WidgetOrientationButton");
            orientation.Content = landscape ? "세로" : "가로";
            orientation.ToolTip = "위젯을 " + orientation.Content + " 배치로 전환";
            Grid shell = (Grid)Find<Border>("CompactShell").Child;
            Button screenOff = Find<Button>("CompactScreenOffButton"), sleep = Find<Button>("CompactSleepButton");
            Grid power = (Grid)screenOff.Parent;
            shell.ColumnDefinitions.Clear();
            power.ColumnDefinitions.Clear(); power.RowDefinitions.Clear();
            if (landscape)
            {
                _portraitPowerRow = shell.RowDefinitions[2].Height;
                shell.ColumnDefinitions.Add(new ColumnDefinition());
                shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.16, GridUnitType.Star), MaxWidth = 250 });
                foreach (GridLength height in PowerCells) power.RowDefinitions.Add(new RowDefinition { Height = height });
            }
            else foreach (GridLength width in PowerCells) power.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            shell.RowDefinitions[2].Height = landscape ? new GridLength(0) : _portraitPowerRow;
            foreach (FrameworkElement child in shell.Children)
                if (Grid.GetRow(child) == 0 || Grid.GetRow(child) == 3) Grid.SetColumnSpan(child, landscape ? 2 : 1);
            Grid.SetRow(power, landscape ? 1 : 2); Grid.SetColumn(power, landscape ? 1 : 0);
            power.Margin = landscape ? new Thickness(0, 10, 10, 10) : new Thickness(10, 0, 10, 10);
            Grid.SetRow(sleep, landscape ? 2 : 0); Grid.SetColumn(sleep, landscape ? 0 : 2);
            foreach (Button button in new[] { screenOff, sleep })
            {
                StackPanel content = (StackPanel)button.Content, texts = content.Children.OfType<StackPanel>().Single();
                content.Orientation = landscape ? Orientation.Vertical : Orientation.Horizontal;
                // The tall buttons take the label size of the full window's power column (20 instead of 14).
                content.LayoutTransform = landscape ? new ScaleTransform(20.0 / 14, 20.0 / 14) : Transform.Identity;
                texts.Margin = landscape ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);
                foreach (TextBlock text in texts.Children) text.HorizontalAlignment = landscape ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            }
        }

        internal void ShowHistory(int slot, bool compact, HistoryView history)
        {
            HideHistory(slot, compact);
            LayoutTile tile = _tiles[compact ? 1 : 0, slot];
            tile.History = history; tile.Content.Visibility = _editing ? Visibility.Visible : Visibility.Collapsed;
            tile.HeaderHost.Visibility = tile.Content.Visibility;
            history.Background = tile.Card.Background;
            history.Visibility = _editing ? Visibility.Collapsed : Visibility.Visible;
            tile.Surface.Children.Add(history); _panels[compact ? 1 : 0].InvalidateMeasure();
        }

        internal void HideHistory(int slot, bool compact)
        {
            LayoutTile tile = _tiles[compact ? 1 : 0, slot];
            if (tile.History == null) return;
            // A usage history leaves tens of megabytes behind. Nothing else here allocates enough to have them collected soon.
            if (tile.History is UsageHistoryView) tile.Surface.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(GC.Collect));
            tile.Surface.Children.Remove(tile.History); tile.History = null;
            tile.Content.Visibility = tile.HeaderHost.Visibility = Visibility.Visible; _panels[compact ? 1 : 0].InvalidateMeasure();
        }

        internal void ReloadHistory()
        {
            foreach (LayoutTile tile in _tiles) if (tile.History != null) tile.History.Reload();
        }

        internal void SetEditing(bool editing)
        {
            _editing = editing;
            // Readings only move and resize while editing; cards created meanwhile inherit this.
            _tiles[0, 2].Content.IsEnabled = _tiles[1, 2].Content.IsEnabled = !editing;
            foreach (LayoutTile tile in _tiles)
                if (tile.History != null)
                {
                    tile.History.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
                    tile.Content.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
                    tile.HeaderHost.Visibility = tile.Content.Visibility;
                }
            foreach (CardLayoutPanel panel in _panels) panel.InvalidateMeasure();
        }

        internal DashboardLayoutView(Window window)
        {
            _window = window;
            for (int mode = 0; mode < 2; mode++)
            {
                string prefix = mode == 1 ? "Compact" : "";
                Border first = Find<Border>(prefix + "Account1Card"), second = Find<Border>(prefix + "Account2Card");
                Grid body = (Grid)first.Parent;
                Border pc = body.Children.OfType<Border>().Single(item => item != first && item != second);
                body.Children.Clear(); body.RowDefinitions.Clear(); body.ColumnDefinitions.Clear();
                CardLayoutPanel panel = new CardLayoutPanel { MinimumCardWidth = mode == 1 ? 390 : 400 };
                _panels[mode] = panel;
                _tiles[mode, 0] = panel.Add(first); _tiles[mode, 1] = panel.Add(second); _tiles[mode, 2] = panel.Add(pc);
                body.Children.Add(new CardPanelScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
                _empty[mode] = new TextBlock { Text = "표시할 카드가 없습니다.\n⚙ 설정 → 배치 편집에서 카드를 켜 주세요.", TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(170, 170, 175)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20), Visibility = Visibility.Collapsed };
                body.Children.Add(_empty[mode]);
            }
            for (int slot = 0; slot < 2; slot++)
            {
                Grid card = _tiles[1, slot].Content;
                Grid quota = card.Children.OfType<Grid>().Single(item => Grid.GetRow(item) == 1);
                card.Children.Remove(quota);
                Viewbox host = new Viewbox { Child = quota, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
                Grid.SetRow(host, 1); card.Children.Add(host);
                _compactQuotas[slot] = quota; _compactQuotaHosts[slot] = host;
                quota.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding("Width") { Source = card });
            }
            foreach (LayoutTile tile in _tiles) tile.ContentItems = delegate { return DescribeItems(tile); };
            // A line that appears inside a fixed row is measured after the panel gave the stretching row its height.
            for (int index = 0; index < 3; index++)
            {
                Grid content = _tiles[0, index].Content;
                foreach (FrameworkElement child in content.Children)
                    if (!content.RowDefinitions[Grid.GetRow(child)].Height.IsStar)
                        child.SizeChanged += (sender, e) => { if (e.HeightChanged) _panels[0].InvalidateMeasure(); };
            }
            // Fit the chart row, not the entire PC card: the header must retain
            // the full viewport width even when the natural chart is taller.
            Grid pcContent = _tiles[1, 2].Content;
            _compactPcItems = pcContent.Children.OfType<UniformGrid>().Single();
            Canvas guides = Find<Canvas>("CompactPcChartGuides");
            pcContent.Children.Remove(_compactPcItems); pcContent.Children.Remove(guides);
            Grid chart = new Grid();
            Grid.SetRow(_compactPcItems, 0); Grid.SetRow(guides, 0);
            chart.Children.Add(guides); chart.Children.Add(_compactPcItems);
            chart.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding("Width") { Source = pcContent });
            Viewbox chartHost = new Viewbox { Child = chart, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            Grid.SetRow(chartHost, 1); pcContent.Children.Add(chartHost);
            // The chart is added after the network row; the readings' own TabIndex keeps Tab in reading order.
            KeyboardNavigation.SetTabNavigation(pcContent, KeyboardNavigationMode.Local);
            _tiles[1, 2].Content.LayoutUpdated += delegate { UpdatePcChartGuides(_tiles[1, 2]); };
        }

        private List<LayoutContentItem> DescribeItems(LayoutTile tile)
        {
            var result = new List<LayoutContentItem>();
            Func<string, string, FrameworkElement, LayoutContentItem> add = (id, label, element) => {
                LayoutContentItem item = new LayoutContentItem { Id = id, Label = label, Element = element };
                if (element != null) result.Add(item);
                return item;
            };
            bool compact = tile == _tiles[1, 0] || tile == _tiles[1, 1] || tile == _tiles[1, 2];
            bool pc = tile == _tiles[0, 2] || tile == _tiles[1, 2];
            string account = (compact ? "CompactAccount" : "Account") + (tile == _tiles[0, 0] || tile == _tiles[1, 0] ? 1 : 2);
            Grid body = tile.Content;
            add("header", pc ? "제목·상태" : "제목·계정 버튼", tile.Header);
            if (!pc && !compact)
            {
                string[] keys = { "header", "short", "weekly", "credits", "stats", "calendar", "status" };
                string[] names = { "제목", "5시간 한도", "주간 한도", "초기화권·구독", "사용 통계", "달력·7일", "상태 안내" };
                foreach (FrameworkElement child in body.Children)
                {
                    string key = keys[Grid.GetRow(child)];
                    if (key == "header") continue;
                    LayoutContentItem item = add(key, names[Grid.GetRow(child)], child);
                    if (key == "weekly") item.Extra = Find<FrameworkElement>(account + "ScopedLimit");
                    if (key == "calendar") item.Fills = true;
                    if (key == "status") item.Wrapped = (TextBlock)child;
                }
            }
            else if (!pc)
            {
                int slot = tile == _tiles[1, 0] ? 0 : 1;
                foreach (FrameworkElement child in _compactQuotas[slot].Children)
                {
                    int column = Grid.GetColumn(child);
                    LayoutContentItem item = add(column == 0 ? "weekly" : column == 2 ? "short" : "countdown", column == 0 ? "주간 원형 게이지" : column == 2 ? "5시간 원형 게이지" : "갱신까지", child);
                    if (column == 0) item.Extra = Find<FrameworkElement>(account + "ScopedLimit");
                }
                add("credits", "초기화권", Find<TextBlock>(account + "ResetValue")).Line = true;
                add("subscription", "구독 날짜", Find<TextBlock>(account + "SubscriptionValue")).Line = true;
            }
            else
            {
                UniformGrid items = compact ? _compactPcItems : body.Children.OfType<UniformGrid>().Single();
                string[] keys = { "cpu", "gpu", "ram", "disk" }, names = { "CPU", "GPU", "RAM", "디스크" };
                for (int i = 0; i < items.Children.Count; i++)
                {
                    FrameworkElement child = (FrameworkElement)items.Children[i];
                    string key = compact ? keys[i] : Convert.ToString(child.Tag);
                    string label = compact ? names[i] : System.Windows.Automation.AutomationProperties.GetName(child);
                    if (String.IsNullOrWhiteSpace(label)) label = key == "memory" ? "RAM" : key.ToUpperInvariant();
                    add(key, label, child).Fills = !compact;
                }
                if (compact)
                {
                    add("networkDown", "내려받기", Find<Grid>("CompactNetworkDownGauge"));
                    add("networkUp", "올리기", Find<Grid>("CompactNetworkUpGauge"));
                }
                else add("status", "상태 안내", body.Children.OfType<FrameworkElement>().FirstOrDefault(child => Grid.GetRow(child) == 2)).Wrapped = Find<TextBlock>("SystemStatus");
            }
            return result;
        }

        internal void Apply(LayoutSettings settings, AccountView[] views, double fontScale)
        {
            RenderDate = DateTime.Today;
            for (int mode = 0; mode < 2; mode++)
            {
                LayoutModeSettings layout = settings.Mode(mode == 1);
                CardLayoutPanel panel = _panels[mode]; panel.Columns = layout.Columns;
                panel.MinimumCardWidth = (mode == 1 ? 390 : 400) * Math.Max(1, fontScale / 1.5);
                for (int slot = 0; slot < 2; slot++)
                {
                    AccountView view = views[slot];
                    LayoutTile tile = _tiles[mode, slot];
                    CardContentLayout.RestoreVisibility(tile);
                    tile.Settings = layout.Card("account" + (view.State == null ? slot + 1 : view.State.Number));
                    tile.Card.Visibility = view.State != null && tile.Settings.Visible ? Visibility.Visible : Visibility.Collapsed;
                    bool shortQuota = tile.Settings.Shows("short"), weekly = tile.Settings.Shows("weekly");
                    AccountProvider provider = AccountProviders.For(view.LastSnapshot);
                    if (mode == 0) ApplyExpandedAccount(tile, shortQuota, weekly, fontScale, provider.Supports(AccountCapabilities.UsageExtras));
                    else ApplyCompactAccount(slot, tile, shortQuota, weekly, fontScale, provider);
                    CardContentLayout.ApplyVisibility(tile);
                }
                LayoutTile pc = _tiles[mode, 2]; pc.Settings = layout.Card("pc");
                CardContentLayout.RestoreVisibility(pc);
                pc.Card.Visibility = pc.Settings.Visible ? Visibility.Visible : Visibility.Collapsed;
                if (mode == 0) ApplyExpandedPc(pc, fontScale); else ApplyCompactPc(pc, fontScale);
                CardContentLayout.ApplyVisibility(pc);
                panel.Tiles.Sort((a, b) => layout.Cards.IndexOf(a.Settings).CompareTo(layout.Cards.IndexOf(b.Settings)));
                _empty[mode].Visibility = panel.Tiles.Any(tile => tile.Card.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
                panel.InvalidateMeasure();
            }
        }
        private static void ApplyExpandedAccount(LayoutTile tile, bool shortQuota, bool weekly, double fontScale, bool extras)
        {
            Grid body = tile.Content;
            bool[] show = { true, shortQuota, weekly, extras && tile.Settings.Shows("credits"), extras && tile.Settings.Shows("stats"), extras && tile.Settings.Shows("calendar") };
            string[] ids = { "header", "short", "weekly", "credits", "stats", "calendar" };
            for (int row = 1; row <= 5; row++) show[row] = show[row] && tile.Settings.ShowsItem(ids[row]);
            for (int row = 1; row <= 5; row++)
            {
                foreach (FrameworkElement child in body.Children)
                    if (Grid.GetRow(child) == row)
                    {
                        child.Visibility = show[row] ? Visibility.Visible : Visibility.Collapsed;
                        Thickness margin = child.Margin; margin.Top = 14; child.Margin = margin;
                    }
                body.RowDefinitions[row].Height = !show[row] ? new GridLength(0) : row == 5 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            }
            tile.MinimumHeight = (95 + (show[1] ? 82 : 0) + (show[2] ? 82 : 0) + (show[3] ? 82 : 0) + (show[4] ? 62 : 0)) * Math.Max(1, fontScale / 1.3) + (show[5] ? 235 : 0);
        }
        private void ApplyCompactAccount(int slot, LayoutTile tile, bool shortQuota, bool weekly, double fontScale, AccountProvider provider)
        {
            Grid quota = _compactQuotas[slot];
            bool shortRing = shortQuota && tile.Settings.ShowsItem("short"), weeklyRing = weekly && tile.Settings.ShowsItem("weekly");
            bool countdownVisible = (shortQuota || weekly) && tile.Settings.ShowsItem("countdown");
            bool hasQuota = shortRing || weeklyRing || countdownVisible;
            bool single = shortRing != weeklyRing;
            foreach (UIElement item in quota.Children)
            {
                int column = Grid.GetColumn(item);
                item.Visibility = (column == 0 ? weeklyRing : column == 2 ? shortRing : countdownVisible) ? Visibility.Visible : Visibility.Collapsed;
                if (column == 4)
                {
                    // Keep the original content size so saved item layouts do not shrink on upgrade.
                    FrameworkElement countdown = (FrameworkElement)item;
                    countdown.Width = single ? (weeklyRing ? 208 : 212) : 132;
                    countdown.HorizontalAlignment = HorizontalAlignment.Center;
                    quota.ColumnDefinitions[4].MinWidth = countdownVisible ? countdown.Width : 0;
                }
            }
            quota.ColumnDefinitions[0].Width = weeklyRing ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            quota.ColumnDefinitions[0].MinWidth = weeklyRing ? (single ? 144 : 120) : 0;
            quota.ColumnDefinitions[1].Width = new GridLength(weeklyRing && (shortRing || countdownVisible) ? 18 : 0);
            quota.ColumnDefinitions[2].Width = shortRing ? new GridLength(single ? 1 : 0.8, GridUnitType.Star) : new GridLength(0);
            quota.ColumnDefinitions[2].MinWidth = shortRing ? (single ? 144 : 96) : 0;
            quota.ColumnDefinitions[3].Width = new GridLength(shortRing && countdownVisible ? 20 : 0);
            quota.ColumnDefinitions[4].Width = countdownVisible ? new GridLength(1.2, GridUnitType.Star) : new GridLength(0);
            quota.MinWidth = quota.ColumnDefinitions[0].MinWidth + quota.ColumnDefinitions[1].Width.Value +
                quota.ColumnDefinitions[2].MinWidth + quota.ColumnDefinitions[3].Width.Value + quota.ColumnDefinitions[4].MinWidth;
            quota.Height = 136 * Math.Max(1, fontScale / 1.5);
            foreach (FrameworkElement child in quota.Children.OfType<FrameworkElement>())
            {
                int column = Grid.GetColumn(child);
                if (column != 0 && column != 2) continue;
                double ringScale = single ? 132.0 / (column == 0 ? 120.0 : 96.0) : 1.0;
                child.LayoutTransform = new ScaleTransform(ringScale, ringScale);
            }
            _compactQuotaHosts[slot].Visibility = hasQuota ? Visibility.Visible : Visibility.Collapsed;
            string prefix = "CompactAccount" + (slot + 1);
            ((FrameworkElement)Find<ProgressBar>(prefix + "PrimaryTimeBar").Parent).Visibility = shortQuota ? Visibility.Visible : Visibility.Collapsed;
            ((FrameworkElement)Find<ProgressBar>(prefix + "SecondaryTimeBar").Parent).Visibility = weekly ? Visibility.Visible : Visibility.Collapsed;
            bool credits = provider.Supports(AccountCapabilities.UsageExtras) && tile.Settings.Shows("credits") && tile.Settings.ShowsItem("credits");
            Find<TextBlock>(prefix + "ResetValue").Visibility = credits ? Visibility.Visible : Visibility.Collapsed;
            bool subscription = provider.Supports(AccountCapabilities.SubscriptionDate);
            Find<TextBlock>(prefix + "SubscriptionValue").Visibility = subscription ? Visibility.Visible : Visibility.Collapsed;
            Grid body = tile.Content;
            body.RowDefinitions[1].Height = hasQuota ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            // The subscription line sits under the credits line; without its height the default layout clips it.
            tile.MinimumHeight = (85 + (credits ? 23 : 0) + (subscription ? 16 : 0)) * Math.Max(1, fontScale / 1.5) + (hasQuota ? 132 : 0);
        }
        private void ApplyExpandedPc(LayoutTile tile, double fontScale)
        {
            UniformGrid items = Find<UniformGrid>("PerformanceItemsPanel");
            foreach (FrameworkElement item in items.Children)
            {
                string key = Convert.ToString(item.Tag).Split(':')[0];
                if (key == "memory") key = "ram";
                item.Visibility = tile.Settings.Shows(key) && tile.Settings.ShowsItem(Convert.ToString(item.Tag)) ? Visibility.Visible : Visibility.Collapsed;
            }
            int count = items.Children.Cast<UIElement>().Count(item => item.Visibility == Visibility.Visible);
            // Saved cells keep the columns they were placed in when a device comes or goes; a cell of one column is wider than half the card.
            LayoutItemSettings[] placed = tile.Settings.ItemLayouts.Where(item => item.Id != "header" && item.Id != "status").ToArray();
            items.Columns = placed.Length >= 6 || (count >= 6 && !placed.Any(item => item.Width > 0.5)) ? 2 : 1;
            tile.MinimumHeight = 100 * Math.Max(1, fontScale / 1.3) + Math.Max(1, (int)Math.Ceiling(count / (double)items.Columns)) * 87 * Math.Max(1, fontScale / 1.5);
        }
        private void ApplyCompactPc(LayoutTile tile, double fontScale)
        {
            Grid body = tile.Content;
            UniformGrid items = _compactPcItems;
            string[] keys = { "cpu", "gpu", "ram", "disk" };
            for (int n = 0; n < keys.Length; n++) items.Children[n].Visibility = tile.Settings.Shows(keys[n]) && tile.Settings.ShowsItem(keys[n]) ? Visibility.Visible : Visibility.Collapsed;
            foreach (HistoryTarget item in items.Children)
            {
                StackPanel metric = (StackPanel)item.Content;
                TextBlock[] texts = metric.Children.OfType<TextBlock>().ToArray();
                FormattedText name = MeasurePcText(texts[0], "CPU GPU RAM 디스크 0");
                FormattedText value = MeasurePcText(texts[1], "100%");
                // Reserve the complete percentage field, never the current reading's width.
                // CardContentLayout must not rescale a saved item when 9% becomes 10%.
                metric.Width = Math.Max(42, Math.Ceiling(value.WidthIncludingTrailingWhitespace) + 8);
                texts[0].Height = Math.Ceiling(name.Height);
                texts[1].Height = Math.Ceiling(value.Height);
            }
            int count = keys.Count(key => tile.Settings.Shows(key) && tile.Settings.ShowsItem(key));
            items.Rows = 1; items.Columns = Math.Max(1, count);
            TextBlock tick = Find<Canvas>("CompactPcChartGuides").Children.OfType<TextBlock>().First();
            double tickInset = Math.Ceiling(MeasurePcText(tick, "100%").Height / 2);
            items.Margin = new Thickness(32 * Math.Max(1, fontScale / 1.5), 8, 0, tickInset);
            tile.KeepNaturalHeight = true;
            items.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
            body.RowDefinitions[1].Height = count == 0 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Find<Grid>("CompactNetworkPanel").Visibility = tile.Settings.Shows("network") &&
                (tile.Settings.ShowsItem("networkDown") || tile.Settings.ShowsItem("networkUp")) ? Visibility.Visible : Visibility.Collapsed;
            items.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
            tile.MinimumHeight = (50 + (tile.Settings.Shows("network") ? 31 : 0)) * Math.Max(1, fontScale / 1.5) +
                (count == 0 ? 0 : items.DesiredSize.Height);
        }

        private static FormattedText MeasurePcText(TextBlock text, string sample)
        {
            return new FormattedText(sample, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, text.Foreground);
        }

        private void UpdatePcChartGuides(LayoutTile tile)
        {
            Canvas guides = Find<Canvas>("CompactPcChartGuides");
            Rect[] tracks = new[] { "Cpu", "Gpu", "Memory", "Disk" }
                .Where(name => Find<HistoryTarget>("Compact" + name + "History").Visibility == Visibility.Visible)
                .Select(name => Find<Border>("Compact" + name + "Track")).Where(track => track.Visibility == Visibility.Visible &&
                    ((FrameworkElement)track.Parent).Visibility == Visibility.Visible &&
                    track.ActualHeight > 0)
                .Select(track => track.TransformToVisual(guides).TransformBounds(new Rect(track.RenderSize))).ToArray();
            // A shared percentage axis is meaningful only while the visible tracks
            // share a top and baseline. Free placement keeps its saved coordinates.
            bool aligned = tracks.Length > 0 && tracks.All(track =>
                Math.Abs(track.Top - tracks[0].Top) < 0.1 && Math.Abs(track.Bottom - tracks[0].Bottom) < 0.1);
            guides.Visibility = aligned ? Visibility.Visible : Visibility.Hidden;
            if (!aligned) return;
            double left = _compactPcItems.Margin.Left;
            Line[] lines = guides.Children.OfType<Line>().ToArray();
            TextBlock[] labels = guides.Children.OfType<TextBlock>().ToArray();
            for (int i = 0; i < lines.Length; i++)
            {
                double y = tracks[0].Top + tracks[0].Height * i / 4.0;
                lines[i].X1 = left; lines[i].X2 = guides.ActualWidth;
                lines[i].Y1 = lines[i].Y2 = y;
                labels[i].Width = left - 5;
                Canvas.SetLeft(labels[i], 0);
                Canvas.SetTop(labels[i], y - labels[i].ActualHeight / 2);
            }
        }
        private T Find<T>(string name) where T : FrameworkElement { return (T)_window.FindName(name); }
    }
}
