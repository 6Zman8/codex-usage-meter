using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace CodexUsageMeter
{
    // Focus and key checks need a focused window. On a desktop of its own that window can never take the focus
    // from the person's windows, and their pointer and keys never reach the checks.
    internal static class HiddenDesktop
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktop(string name, string device, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        internal static void Run(Action action)
        {
            IntPtr desktop = CreateDesktop("CodexUsageMeter-Test-" + System.Diagnostics.Process.GetCurrentProcess().Id, null, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            Exception failure = null;
            var thread = new System.Threading.Thread(delegate() {
                try
                {
                    if (!SetThreadDesktop(desktop)) throw new System.ComponentModel.Win32Exception();
                    action();
                }
                catch (Exception ex) { failure = ex; }
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA); thread.Start(); thread.Join();
            CloseDesktop(desktop);
            if (failure != null) throw new Exception(failure.Message, failure);
        }
    }
    internal static class SystemHistoryRegressionTests
    {
        private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
        internal static void Run(Action<string> log, string testRoot)
        {
            var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var s = new SystemSnapshot { CpuAvailable = true, MemoryAvailable = true };
            for (int i = 0; i < 150; i++)
            {
                s.Gpus.Add(new GpuSnapshot { Key = "secret-g" + i, Name = "그래픽 장치 " + i, Available = true, Percent = i % 100 });
                s.Disks.Add(new DiskSnapshot { Key = "secret-d" + i, Name = "디스크 " + i, Available = true, ReadBytesPerSecond = i, WriteBytesPerSecond = i + 1 });
                s.Networks.Add(new NetworkSnapshot { Key = "secret-n" + i, Name = "이더넷 " + i, Connected = true, RatesAvailable = true, LinkSpeedBitsPerSecond = 1000, SendBytesPerSecond = i });
            }
            var store = new SystemHistory(); Require(store.Read(now).Count == 0, "Empty");
            store.Add(now.AddMinutes(-30), s); store.Add(now, null);
            Require(store.Read(now).Count == 2 && store.Read(now)[0].Values.Count == 1053, "All device metrics / inclusive cutoff");
            Require(!store.Read(now)[0].Metrics.Values.Any(m => m.Key.EndsWith(":total") || m.Label.Contains("전체 용량")), "A capacity that never changes has no history");
            Require(store.Read(now)[0].Values["cpu"] == 0, "Real zero");
            Require(store.Read(now)[0].Values["disk:secret-d149:write"] == 150 && store.Read(now)[0].Values["network:secret-n149:send"] == 149, "Device identity");
            Require(store.Read(now.AddTicks(1)).Count == 1, "Actual timestamp cutoff");
            var chartStore = new SystemHistory();
            chartStore.Add(now.AddMinutes(-30), s);
            s.CpuPercent = 50; chartStore.Add(now.AddMinutes(-30).AddSeconds(1), s);
            s.CpuAvailable = false; s.Warning = null; chartStore.Add(now.AddMinutes(-30).AddSeconds(2), s);
            s.CpuAvailable = true; s.CpuPercent = 100; s.Warning = "CPU"; chartStore.Add(now, s);
            bool back = false;
            var view = new SystemHistoryView(chartStore, delegate { back = true; }, delegate { return now; });
            view.Measure(new Size(600, 240)); view.Arrange(new Rect(0, 0, 600, 240)); view.UpdateLayout();
            var chart = view.Chart; chart.BuildGeometry(new Size(600, 180));
            Require(chart.Start == now.AddMinutes(-30) && chart.End == now && chart.Maximum == 100, "Fixed 30 minute axis");
            Require(chart.Segments.Count == 2 && chart.Segments[0].Count == 2 && chart.Segments[1].Count == 1, "Missing sensor breaks line");
            Require(Math.Abs(chart.Segments[0][0].X - chart.Plot.Left) < .001 && Math.Abs(chart.Segments[0][0].Y - chart.Plot.Bottom) < .001, "Zero coordinate");
            Require(Math.Abs(chart.Segments[0][1].X - chart.Plot.Left - chart.Plot.Width / 1800) < .001 &&
                Math.Abs(chart.Segments[0][1].Y - chart.Plot.Top - chart.Plot.Height / 2) < .001, "Time and percentage coordinates");
            Require(Math.Abs(chart.Segments[1][0].X - chart.Plot.Right) < .001 && Math.Abs(chart.Segments[1][0].Y - chart.Plot.Top) < .001, "Right axis coordinate / warning independence");
            Require(chart.Markers.Count == 2 && chart.Markers[0] == chart.Segments[0][1] && chart.Markers[1] == chart.Segments[1][0],
                "Dots only where the missing sensor cut the line and for the lone observation");
            var root = (DockPanel)view.Content;
            var selector = root.Children.OfType<ComboBox>().Single();
            Require(selector.Items.Count == 1053 && selector.Items.Cast<SystemHistoryMetric>().All(m => !m.Label.Contains("secret-")), "All metrics have friendly labels");
            selector.SelectedItem = selector.Items.Cast<SystemHistoryMetric>().Single(m => m.Key == "disk:secret-d149:write");
            chart.BuildGeometry(new Size(600, 180)); Require(chart.Maximum == 150, "Metric selection and B/s scale");
            var renamed = s.Disks[149]; renamed.Name = "저장장치 새 이름"; chartStore.Add(now, s); view.Reload();
            Require(((SystemHistoryMetric)selector.SelectedItem).Label == "저장장치 새 이름 쓰기", "Stable identity when renamed");
            VerifyDropdown(log, s, now);
            ((DockPanel)root.Children[0]).Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(back, "Return action");
            view.UpdateLayout();
            var bitmap = new RenderTargetBitmap(600, 240, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view); var pixels = new byte[600 * 240 * 4]; bitmap.CopyPixels(pixels, 600 * 4, 0);
            var drawn = SystemHistoryChart.MetricColor((SystemHistoryMetric)selector.SelectedItem);
            Require(drawn == Color.FromRgb(0xF4, 0x72, 0xB6), "Disk metrics use the disk color");
            Require(Enumerable.Range(0, 600 * 240).Any(i => pixels[i * 4] == drawn.B &&
                pixels[i * 4 + 1] == drawn.G && pixels[i * 4 + 2] == drawn.R && pixels[i * 4 + 3] == 255), "WPF graph stroke output");
            var image = new PngBitmapEncoder();
            image.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = System.IO.File.Create(System.IO.Path.Combine(testRoot, "pc-history.png"))) image.Save(output);
            var gapStore = new SystemHistory(); gapStore.Add(now.AddSeconds(-3), s); gapStore.Add(now, s);
            view = new SystemHistoryView(gapStore, delegate { }, delegate { return now; }); view.Chart.BuildGeometry(new Size(600, 180));
            Require(view.Chart.Segments.Count == 2, "Missing observations break line");
            s.Gpus[0].Available = false; s.Disks[0].Available = false; s.Networks[0].RatesAvailable = false;
            gapStore.Add(now, s); var last = gapStore.Read(now).Last();
            Require(!last.Values["gpu:secret-g0"].HasValue && !last.Values["disk:secret-d0"].HasValue &&
                !last.Values["network:secret-n0:receive"].HasValue, "Structured device availability");
            s.Networks[1].SendBytesPerSecond = 2097152;
            gapStore.Add(now, s); view.Reload();
            var rates = ((DockPanel)view.Content).Children.OfType<ComboBox>().Single();
            rates.SelectedItem = rates.Items.Cast<SystemHistoryMetric>().Single(m => m.Key == "network:secret-n1:send");
            view.Chart.BuildGeometry(new Size(600, 180));
            Require(view.Chart.AxisUnit == "MiB/s" && view.Chart.Maximum == 2097152, "Readable rate units without changing raw values");
            var empty = new SystemHistoryView(new SystemHistory(), delegate { }, delegate { return now; });
            empty.Chart.BuildGeometry(new Size(600, 180)); Require(empty.Chart.Segments.Count == 0, "Restart / empty graph");
            var bounded = new SystemHistory();
            for (int i = 0; i < 2000; i++) bounded.Add(now.AddMilliseconds(i), null);
            Require(bounded.Read(now.AddSeconds(2)).Count == 1801, "Sample bound");
            VerifyChartStyle(testRoot, now);
            VerifyEscapeAndTypography(now);
            VerifyMissingMetric();
            LayoutRegressionTests.VerifyReadingHistory(log, testRoot);
            SystemMonitorRegressionTests.Run(log);
            log("PASS system history: graph coordinates, fixed axis, gaps, structured availability, all device metrics, Korean labels, return action, restart and bounds");
            log("PASS system history chart: semantic colors, gap-only dots, line/area/background pixels, hover snap with guide, highlight and live badge, Esc return, Segoe UI header");
        }
        private static void VerifyMissingMetric()
        {
            var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var store = new SystemHistory();
            var system = new SystemSnapshot { CpuAvailable = true, MemoryAvailable = true };
            foreach (string key in new[] { "a", "b" }) system.Gpus.Add(new GpuSnapshot { Key = key, Name = "예시 " + key, Available = true });
            var view = new SystemHistoryView(store, delegate { }, delegate { return now; });
            view.Select("gpu:b");
            Require(view.SelectedKey == null, "An empty history has nothing to select");
            store.Add(now, system); view.Reload();
            Require(view.SelectedKey == "gpu:b", "The requested metric appears with the first measurement");
            view.Select("memory:total");
            Require(view.SelectedKey == "memory", "A removed metric falls back to its own kind");
            view.Select("unknown:device"); view.Chart.BuildGeometry(new Size(600, 180));
            Require(view.SelectedKey == "cpu" && view.Chart.Segments.Count == 1, "An unknown metric falls back to a drawn one");
            view.Select("gpu:b"); now = now.AddMinutes(31); system.Gpus.RemoveAt(1); store.Add(now, system); view.Reload();
            Require(view.SelectedKey == "gpu:a", "An expired GPU gives way to another GPU");
            now = now.AddMinutes(31); view.Reload();
            Require(view.SelectedKey == null, "Expired history");
            store.Add(now, system); view.Reload();
            Require(view.SelectedKey == "gpu:a", "The metric survives a long sleep");
            now = now.AddMinutes(31); store.Add(now, new SystemSnapshot()); view.Reload();
            Require(view.SelectedKey == "cpu", "Without any GPU the history shows the CPU");
        }
        private static Color Mixed(Color back, Color front, int alpha)
        {
            Func<byte, byte, byte> mix = (b, c) => (byte)Math.Round(b + (c - b) * alpha / 255.0);
            return Color.FromRgb(mix(back.R, front.R), mix(back.G, front.G), mix(back.B, front.B));
        }
        private static int Distance(Color a, Color b)
        { return Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B))); }
        private static void VerifyChartStyle(string testRoot, DateTime now)
        {
            Func<string, Color> color = key => SystemHistoryChart.MetricColor(new SystemHistoryMetric { Key = key });
            Color cpu = Color.FromRgb(0x38, 0xBD, 0xF8), background = Color.FromRgb(0x18, 0x1A, 0x20);
            Require(color("cpu") == cpu && color("memory") == Color.FromRgb(0xFB, 0xBF, 0x24) && color("memory:used") == color("memory") &&
                color("gpu:0") == Color.FromRgb(0xA7, 0x8B, 0xFA) && color("disk:d0:read") == Color.FromRgb(0xF4, 0x72, 0xB6) &&
                color("network:n0:send") == Color.FromRgb(0x34, 0xD3, 0x99), "Each kind of metric keeps its semantic color");
            var snapshot = new SystemSnapshot { CpuAvailable = true, CpuPercent = 25 };
            var store = new SystemHistory();
            for (int i = 0; i <= 1800; i++) store.Add(now.AddSeconds(i - 1800), snapshot);
            var view = new SystemHistoryView(store, delegate { }, delegate { return now; });
            view.Measure(new Size(600, 240)); view.Arrange(new Rect(0, 0, 600, 240)); view.UpdateLayout();
            var chart = view.Chart; chart.BuildGeometry(chart.RenderSize);
            Require(chart.Segments.Count == 1 && chart.Segments[0].Count == 1801 && chart.Markers.Count == 0,
                "A continuous 1,800 sample line must not carry a dot per sample");
            Func<double, double> at = seconds => chart.Plot.Left + seconds / 1800 * chart.Plot.Width;
            Func<RenderTargetBitmap, byte[]> read = bitmap => { var data = new byte[600 * 240 * 4]; bitmap.CopyPixels(data, 600 * 4, 0); return data; };
            Point origin = chart.TranslatePoint(new Point(), view);
            Func<byte[], double, double, Color> pixel = (data, x, y) =>
            {
                int offset = ((int)Math.Floor(origin.Y + y) * 600 + (int)Math.Floor(origin.X + x)) * 4;
                return Color.FromArgb(data[offset + 3], data[offset + 2], data[offset + 1], data[offset]);
            };
            var plain = new RenderTargetBitmap(600, 240, 96, 96, PixelFormats.Pbgra32); plain.Render(view);
            byte[] data0 = read(plain);
            double lineY = chart.Plot.Bottom - chart.Plot.Height * 0.25;
            Color above = pixel(data0, at(450), chart.Plot.Bottom - chart.Plot.Height * 0.75);
            Require(above.A == 255 && Distance(above, background) <= 1, "Chart background is #181A20");
            Color under = pixel(data0, at(450), chart.Plot.Bottom - chart.Plot.Height * 0.12);
            Require(Distance(under, Mixed(background, cpu, 46)) <= 2, "Area under the line is 18% of the metric color: " + under);
            Require(Enumerable.Range(-3, 7).Any(dy => Distance(pixel(data0, at(450), lineY + dy), cpu) <= 24), "Line is drawn in the metric color");
            Require(pixel(data0, 0, 0).A == 0 && pixel(data0, chart.ActualWidth / 2, 5).A == 255, "Chart corners are rounded");

            chart.SetHover(at(900.7));
            Require(chart.HoverSample != null && chart.HoverSample.Time == chart.Start.AddSeconds(901) && Math.Abs(chart.HoverPoint.X - at(901)) < .001 &&
                chart.HoverText == chart.Start.AddSeconds(901).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " · CPU 사용률 25%" &&
                view.BadgeText == chart.HoverText, "Pointer snaps to the nearest sample and the header badge shows its time, metric and value: " + chart.HoverText);
            view.UpdateLayout(); // InvalidateVisual re-runs OnRender during the next layout pass.
            var hovered = new RenderTargetBitmap(600, 240, 96, 96, PixelFormats.Pbgra32); hovered.Render(view);
            byte[] data1 = read(hovered);
            Point h = chart.HoverPoint;
            Require(Distance(pixel(data1, h.X, h.Y), cpu) <= 2, "Highlight point is filled with the metric color");
            Require(Enumerable.Range(3, 3).SelectMany(dx => Enumerable.Range(-1, 3).Select(dy => pixel(data1, h.X + dx, h.Y + dy)))
                .Any(c => Math.Min(c.R, Math.Min(c.G, c.B)) >= 190), "Highlight point has a white ring");
            Func<byte[], double, bool> guide = (data, x) => Enumerable.Range(-1, 3).Any(dx => Enumerable.Range(0, (int)(chart.Plot.Height * 0.75 - 8)).Any(dy =>
                pixel(data, x + dx, chart.Plot.Top + 2 + dy).R >= 70));
            Require(guide(data1, h.X) && !guide(data1, at(100)) && !guide(data0, h.X), "A dashed vertical guide follows only the hovered sample");
            using (var image = System.IO.File.Create(System.IO.Path.Combine(testRoot, "pc-history-hover.png")))
            { var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(hovered)); encoder.Save(image); }
            chart.SetHover(chart.Plot.Left - 3);
            Require(chart.HoverSample == null && chart.HoverText == null && view.BadgeText == null, "Leaving the plot hides the guide and the badge");
            chart.SetHover(at(10)); chart.SetHover(null);
            Require(view.BadgeText == null, "Pointer leave hides the badge");
        }
        private static void VerifyEscapeAndTypography(DateTime now)
        {
            bool back = false;
            var store = new SystemHistory(); store.Add(now, new SystemSnapshot { CpuAvailable = true });
            var view = new SystemHistoryView(store, delegate { back = true; }, delegate { return now; });
            var window = new Window { Content = view, Width = 600, Height = 300,
                Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            DarkTheme.Apply(window);
            try
            {
                window.Show(); Drain();
                var title = LogicalTexts(view).Single(t => t.Text == "이력 · 최근 30분");
                Require(view.FontFamily.Source == "Segoe UI" && title.FontSize == 13 && title.FontWeight == FontWeights.Bold &&
                    title.VerticalAlignment == VerticalAlignment.Center && view.FontSize >= 11.5 && view.FontSize <= 12, "History typography");
                var other = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view), 0, Key.A) { RoutedEvent = Keyboard.KeyDownEvent };
                view.RaiseEvent(other);
                Require(!back && !other.Handled, "Only Esc leaves the history");
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view), 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent };
                view.RaiseEvent(escape);
                Require(back && escape.Handled, "Esc returns to the current view");
            }
            finally { window.Close(); Drain(); }
        }
        private static System.Collections.Generic.IEnumerable<TextBlock> LogicalTexts(DependencyObject parent)
        {
            foreach (object child in LogicalTreeHelper.GetChildren(parent))
            {
                var element = child as DependencyObject; if (element == null) continue;
                if (element is TextBlock) yield return (TextBlock)element;
                foreach (TextBlock nested in LogicalTexts(element)) yield return nested;
            }
        }
        private static T FindVisual<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T) return (T)root;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                T found = FindVisual<T>(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }
        private static void Drain()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(delegate { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        private static void VerifyDropdown(Action<string> log, SystemSnapshot snapshot, DateTime now)
        {
            var store = new SystemHistory(); store.Add(now, snapshot);
            var view = new SystemHistoryView(store, delegate { }, delegate { return now; });
            var window = new Window { Content = view, Width = 600, Height = 300,
                Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            DarkTheme.Apply(window);
            try
            {
                window.Show(); Drain();
                var selector = ((DockPanel)view.Content).Children.OfType<ComboBox>().Single();
                selector.MaxDropDownHeight = 180;
                object source = selector.ItemsSource, selected = selector.SelectedItem;
                view.Reload(); Require(Object.ReferenceEquals(source, selector.ItemsSource), "Unchanged closed metadata replaced");
                selector.ApplyTemplate();
                var popup = (System.Windows.Controls.Primitives.Popup)selector.Template.FindName("PART_Popup", selector);
                ((UIElement)popup.Child).Opacity = 0;
                selector.IsDropDownOpen = true; Drain();
                var scroll = FindVisual<ScrollViewer>(popup.Child);
                Require(scroll != null && scroll.ScrollableHeight > 0, "Real popup must scroll");
                scroll.UpdateLayout(); Drain();
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2); scroll.UpdateLayout(); Drain();
                double offset = scroll.VerticalOffset;
                Require(offset > 0, "Scrolled away from selection");
                snapshot.Disks[0].Name = "최신 이름";
                snapshot.Gpus.Add(new GpuSnapshot { Key = "added", Name = "추가 장치", Available = true });
                for (int i = 0; i < 3; i++)
                {
                    now = now.AddSeconds(1); store.Add(now, snapshot); view.Reload(); Drain();
                    Require(Object.ReferenceEquals(source, selector.ItemsSource) && Object.ReferenceEquals(selected, selector.SelectedItem) &&
                        Math.Abs(scroll.VerticalOffset - offset) < .01, "Open popup scroll/selection changed");
                    view.Chart.BuildGeometry(new Size(600, 180));
                    Require(view.Chart.End == now && view.Chart.Segments.Last().Last().X == view.Chart.Plot.Right, "Open graph not fresh");
                }
                selector.IsDropDownOpen = false; Drain();
                Require(((SystemHistoryMetric)selector.SelectedItem).Key == ((SystemHistoryMetric)selected).Key &&
                    selector.Items.Cast<SystemHistoryMetric>().Any(m => m.Label == "최신 이름 쓰기") &&
                    selector.Items.Cast<SystemHistoryMetric>().Any(m => m.Key == "gpu:added"), "Close did not reconcile metadata/identity");
                selector.SelectedItem = selector.Items.Cast<SystemHistoryMetric>().Single(m => m.Key == "disk:secret-d149:write");
                view.Chart.BuildGeometry(new Size(600, 180)); Require(view.Chart.Maximum == 150, "User selection not rendered");
                now = now.AddMinutes(31); store.Add(now, new SystemSnapshot()); view.Reload();
                Require(((SystemHistoryMetric)selector.SelectedItem).Key == "cpu" && selector.Items.Count == 3, "Expired device removal fallback");
                log("PASS real hidden PC popup: scroll/selection stable across reloads, deferred metadata, identity, user selection, graph freshness, removal");
            }
            finally { window.Close(); Drain(); }
        }
    }
}
