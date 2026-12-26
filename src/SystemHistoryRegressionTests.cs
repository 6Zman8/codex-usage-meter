using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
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
            VerifyStorage(log);
            VerifyHiddenLayouts(log);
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
        // 30 metrics; every reading differs from second to second.
        private static SystemSnapshot Reading(int second)
        {
            var system = new SystemSnapshot { CpuAvailable = true, CpuPercent = second % 100 + 0.25, MemoryAvailable = true, MemoryPercent = second % 90, MemoryUsedGb = second % 32 + 0.5 };
            for (int n = 0; n < 3; n++) system.Gpus.Add(new GpuSnapshot { Key = "gpu:" + n, Index = n, Name = "예시 GPU", Available = true, Percent = (second + n) % 100 });
            for (int n = 0; n < 4; n++) system.Disks.Add(new DiskSnapshot { Key = "disk:" + n, Index = n, Name = (char)('C' + n) + ":", Available = true, Percent = n, ReadBytesPerSecond = second * 3, WriteBytesPerSecond = second * 5 });
            for (int n = 0; n < 4; n++) system.Networks.Add(new NetworkSnapshot { Key = "network:" + n, Name = "이더넷 " + n, RatesAvailable = true, LinkSpeedBitsPerSecond = 1000, Percent = n, ReceiveBytesPerSecond = second * 7, SendBytesPerSecond = second * 9 });
            return system;
        }
        private static void VerifyStorage(Action<string> log)
        {
            var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            long before = GC.GetTotalMemory(true);
            var store = new SystemHistory();
            for (int i = 0; i <= 1800; i++) store.Add(now.AddSeconds(i), Reading(i));
            long kept = GC.GetTotalMemory(true) - before;
            Require(kept < 1000000, "A full history of 30 metrics keeps " + kept + " bytes");
            var samples = store.Read(now.AddSeconds(1800));
            Require(samples.Count == 1801 && samples.All(s => s.Metrics == samples[0].Metrics && s.Values.Count == 30), "Samples of the same devices do not share their metrics");
            Require(samples.Select((s, i) => s.Time == now.AddSeconds(i) && s.Values["cpu"] == i % 100 + 0.25 && s.Values["gpu:gpu:2"] == (i + 2) % 100 &&
                s.Values["disk:disk:3:write"] == i * 5 && s.Values["network:network:0:receive"] == i * 7).All(same => same), "Kept values differ from the measured ones");
            AppDomain.MonitoringIsEnabled = true;
            var next = Enumerable.Range(1801, 1000).Select(Reading).ToArray();
            before = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
            for (int i = 0; i < next.Length; i++) store.Add(now.AddSeconds(1801 + i), next[i]);
            long added = (AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - before) / next.Length;
            Require(added < 2000, "One added sample allocates " + added + " bytes");

            // A failed sample, an adapter that comes and goes and one that is renamed: each set of devices is described once.
            store = new SystemHistory();
            for (int i = 0; i < 100; i++)
            {
                SystemSnapshot system = Reading(i);
                if (i % 2 == 1) system.Networks.RemoveAt(1);
                if (i >= 90) system.Networks[0].Name = "새 이름";
                store.Add(now.AddSeconds(i), i % 10 == 5 ? null : system);
            }
            samples = store.Read(now.AddSeconds(99));
            Require(samples.Select(s => s.Metrics).Distinct().Count() == 5, "Returning devices are described again");
            Require(samples[5].Values.Count == 0 && samples[5].Values["cpu"] == null && samples[5].Metric("cpu") == null, "A failed sample has no reading");
            Require(samples[2].Values["network:network:1:send"] == 18 && samples[3].Values["network:network:1:send"] == null && samples[3].Values["network:network:2:send"] == 27, "A missing adapter shifted the others");
            Require(samples[89].Metric("network:network:0").Label == "이더넷 0 네트워크 사용률" && samples[90].Metric("network:network:0").Label == "새 이름 네트워크 사용률", "A new name changed older samples");
            var view = new SystemHistoryView(store, delegate { }, delegate { return now.AddSeconds(99); });
            var shown = ((DockPanel)view.Content).Children.OfType<ComboBox>().Single().Items.Cast<SystemHistoryMetric>().ToArray();
            Require(shown.Select(m => m.Key).SequenceEqual(samples[0].Metrics.Keys) && shown.Single(m => m.Key == "network:network:0").Label == "새 이름 네트워크 사용률",
                "The selector lost its order, the last name or a metric that is gone");
            view.Select("network:network:1:receive"); view.Chart.BuildGeometry(new Size(600, 180));
            Require(view.Chart.Segments.Count == 50 && view.Chart.Segments.All(s => s.Count == 1), "A metric that comes and goes has a dot for every reading");

            // Two devices with one key are one metric with the values of the last.
            var twice = Reading(1); twice.Disks[1].Key = "disk:0";
            var both = SystemHistory.Sample(now, twice);
            Require(both.Values.Count == 27 && both.Metric("disk:disk:0").Label == "D: 사용률" && both.Values["disk:disk:0"] == 1 && both.Values["disk:disk:2"] == 2, "Devices with the same key");
            twice.CpuPercent = Double.NaN; twice.MemoryPercent = Double.PositiveInfinity;
            both = SystemHistory.Sample(now, twice);
            Require(both.Values["cpu"] == null && both.Values["memory"] == null && both.Values["memory:used"] == 1.5, "Values that are no numbers");
            log("PASS PC history storage: 1801 samples of 30 metrics keep " + kept.ToString("N0") + " bytes, one more allocates " + added.ToString("N0") + "; shared metrics, equal values, devices that leave, return or change their name");
        }
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        private static object Field(object target, string name) { return target.GetType().GetField(name, Hidden | BindingFlags.Public).GetValue(target); }
        private static object Call(object target, string name, params object[] args) { return target.GetType().GetMethod(name, Hidden).Invoke(target, args); }
        // The one-second refresh only works on the visible layout; the other one must be right as soon as it is shown.
        private static void VerifyHiddenLayouts(Action<string> log)
        {
            object fixture = Activator.CreateInstance(typeof(LayoutRegressionTests).GetNestedType("Fixture", Hidden), true);
            using ((IDisposable)fixture)
            {
                object controller = Field(fixture, "Controller");
                var window = (Window)Field(controller, "_window");
                int load = 0, disks = 2;
                CounterReader reader = delegate(bool rates, string name, string[] counters)
                {
                    var rows = new List<CounterRow>();
                    if (name == "PhysicalDisk") for (int n = 0; n < disks; n++) rows.Add(new CounterRow { Name = n + " " + (char)('C' + n) + ":", Values = new long?[] { load + n, load * 5000, load * 7000 } });
                    if (name == "GPU Engine") rows.Add(new CounterRow { Name = "pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", Values = new long?[] { load * 2 } });
                    return rows;
                };
                Call(fixture, "Set", "_systemMonitor", new SystemMonitor(reader, new Dictionary<int, SystemMonitor.DiskDescriptor>(), new List<SystemMonitor.GpuDescriptor>()));
                Call(fixture, "Set", "_systemHistory", new SystemHistory()); Call(controller, "ConnectSystemHistory");
                Func<object[]> items = () => ((System.Collections.IEnumerable)Call(controller, "BuildPerformanceItems", Field(controller, "_lastSystemSnapshot"))).Cast<object>().ToArray();
                Func<string, object> card = key => ((System.Collections.IDictionary)Field(controller, "_performanceCards"))[key];
                Action refresh = delegate
                {
                    load++;
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    window.Dispatcher.BeginInvoke(new Action(async delegate { await (System.Threading.Tasks.Task)Call(controller, "RefreshSystemAsync"); frame.Continue = false; }));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    string status = ((TextBlock)Field(controller, "_systemStatus")).Text;
                    Require(status == "감지된 성능 항목 " + items().Length + "개를 개별 측정 중", "PC refresh: " + status);
                };
                Action<bool> show = compact => Call(fixture, "Layout", LayoutSettings.Defaults(), compact);
                Action<string> widgetIsCurrent = when => Require(((TextBlock)window.FindName("CompactGpuValue")).Text == load * 2 + "%" && ((TextBlock)window.FindName("CompactDiskValue")).Text == load + disks - 1 + "%" &&
                    ((HistoryTarget)window.FindName("CompactDiskHistory")).Metric == "disk:disk:" + (disks - 1), "The widget is not current " + when);
                Action<string> cardsAreCurrent = when =>
                {
                    object[] expected = items();
                    Require(((System.Collections.IDictionary)Field(controller, "_performanceCards")).Count == expected.Length && expected.All(item => {
                        object view = card((string)Field(item, "Key"));
                        return ((TextBlock)Field(view, "Value")).Text == (string)Field(item, "Value") && ((TextBlock)Field(Field(view, "Detail"), "_text")).Text == ((ReadingText)Field(item, "Detail")).Text;
                    }), "The cards are not current " + when);
                    var history = (Dictionary<string, Queue<double>>)Field(controller, "_performanceHistory");
                    Require(((double[])Field(card("disk:0"), "Drawn")).SequenceEqual(history["disk:0"]) && history["disk:0"].Skip(history["disk:0"].Count - load).SequenceEqual(Enumerable.Range(1, load).Select(n => (double)n)), "The graphs are not current " + when);
                };

                show(true); Call(fixture, "Render", 476, 1032);
                refresh(); refresh(); widgetIsCurrent("while it is visible");
                show(false); cardsAreCurrent("when they are shown first");
                Call(fixture, "Render", 1280, 820);
                var line = (System.Windows.Shapes.Path)Field(card("disk:0"), "Graph");
                Require(line.Data.Bounds.Width > 20, "The graph is empty after the first layout");
                refresh(); cardsAreCurrent("while they are visible");
                show(true); widgetIsCurrent("when it is shown again");
                disks = 3; refresh(); disks = 1; refresh(); widgetIsCurrent("after a disk was added and removed");
                show(false); cardsAreCurrent("after disks changed while they were hidden");
                Call(fixture, "Render", 1280, 820); double width = line.Data.Bounds.Width; Call(fixture, "Render", 1900, 820);
                Require(Math.Abs(line.Data.Bounds.Width - width) > 5, "The graph does not follow the size of its card");
                Geometry drawn = line.Data; Call(controller, "ShowPerformanceCards", Call(controller, "BuildPerformanceItems", Field(controller, "_lastSystemSnapshot")));
                Require(line.Data == drawn, "An unchanged graph is drawn again");
                log("PASS PC layouts: the hidden one is current with readings, devices and graphs as soon as it is visible");
            }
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
