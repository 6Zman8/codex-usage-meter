using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexUsageMeter
{
    internal static class UpdateUiRegressionTests
    {
        public static void Run(Action<string> report, string previewDirectory)
        {
            string notes = String.Join("\n", Enumerable.Repeat(
                "Codex 재연결과 계정 전환 오류를 수정했습니다. 긴 변경사항도 버튼을 가리지 않아야 합니다.", 20));
            CheckLayout(430, 780, 1.5, notes, previewDirectory);
            CheckLayout(460, 780, 2.0, notes, previewDirectory);
            CheckLayout(320, 480, 2.0, notes, previewDirectory);
            CheckLayout(640, 360, 1.5, notes, previewDirectory);
            CheckLayout(320, 260, 1.0, notes, previewDirectory);
            report("PASS modal actions and close button stay inside the window and clickable at 100-200% font scale and compact sizes");
            CheckTitleUpdateButton(false, 430);
            CheckTitleUpdateButton(true, 320);
            report("PASS title-bar update button appears only with a newer release and stays clickable in full and compact modes");
            foreach (double scale in new[] { 1.0, 1.5, 2.0 })
            {
                CheckResizeGrip(false, 900, 640, scale);
                CheckResizeGrip(true, 430, 780, scale);
            }
            report("PASS resize grip sits in the window corner without overlapping the footer page buttons, and hides while maximized");
            CheckUtf8Response();
            report("PASS Korean release notes decode correctly from a UTF-8 HTTP response without charset");
            CheckReleaseManifest();
            report("PASS release manifest: assets resolve to fixed github.com download URLs with size and SHA-256; malformed manifests are rejected");
        }

        private static void CheckReleaseManifest()
        {
            string hash = new string('a', 64);
            string json = "{\"tag\":\"v1.2.3\",\"notes\":\"Fix update checks\",\"assets\":{\"CodexUsageMeter.exe\":{\"size\":2594304,\"sha256\":\"" +
                hash.ToUpperInvariant() + "\"},\"CodexUsageMeter.WindowsWidget.zip\":{\"size\":42,\"sha256\":\"" + new string('b', 64) + "\"}}}";
            UpdateReleaseInfo release = UpdateClient.ParseManifest(json, UpdateClient.ReleaseAssetName);
            Require(release.VersionText == "1.2.3" && release.TagName == "v1.2.3" && release.Size == 2594304 && release.Sha256 == hash &&
                release.Notes == "Fix update checks" &&
                release.DownloadUrl == "https://github.com/6Zman8/codex-usage-meter/releases/download/v1.2.3/CodexUsageMeter.exe",
                "Release manifest was not read correctly: " + release.DownloadUrl);
            UpdateReleaseInfo widget = UpdateClient.ParseManifest(json, WindowsWidgetInstaller.AssetName);
            Require(widget.Size == 42 && widget.Sha256 == new string('b', 64) &&
                widget.DownloadUrl == "https://github.com/6Zman8/codex-usage-meter/releases/download/v1.2.3/CodexUsageMeter.WindowsWidget.zip",
                "Widget asset was not read from the release manifest.");
            foreach (string broken in new[] { json.Replace(hash.ToUpperInvariant(), "abc"), json.Replace("2594304", "0"),
                json.Replace("\"v1.2.3\"", "\"v1.2.3/../x\""), json.Replace("\"CodexUsageMeter.exe\"", "\"Other.exe\""), "not json", "[]" })
            {
                bool rejected = false;
                try { UpdateClient.ParseManifest(broken, UpdateClient.ReleaseAssetName); }
                catch (InvalidOperationException) { rejected = true; }
                Require(rejected, "A malformed release manifest was accepted: " + broken);
            }
        }

        private static void CheckLayout(int width, int height, double scale, string notes, string previews)
        {
            // Load the real embedded view without showing a window or opening user profiles.
            Window window = DashboardController.LoadWindow();
            Grid root = (Grid)window.Content;
            foreach (UIElement child in root.Children) child.Visibility = Visibility.Collapsed;
            Grid overlay = (Grid)window.FindName("ModalOverlay");
            overlay.Visibility = Visibility.Visible;
            ScaleFonts(overlay, scale);
            ((TextBlock)window.FindName("ModalTitle")).Text = "새 버전 사용 가능";
            ((TextBlock)window.FindName("ModalMessage")).Text =
                "현재 v1.0.4 → 최신 v1.0.7\n\n다운로드 후 프로그램을 종료하고 새 버전으로 다시 시작합니다.\n\n" + notes;
            Button primary = (Button)window.FindName("ModalPrimaryButton");
            Button secondary = (Button)window.FindName("ModalSecondaryButton");
            Button close = (Button)window.FindName("ModalCloseButton");
            primary.Content = "다운로드 및 재시작";
            secondary.Content = "나중에";
            ScrollViewer scroll = window.FindName("ModalScrollViewer") as ScrollViewer;
            DashboardController controller = (DashboardController)FormatterServices.GetUninitializedObject(typeof(DashboardController));
            string[] modalFields = { "ModalOverlay", "ModalScrollViewer", "ModalTitle", "ModalMessage",
                "ModalCodePanel", "ModalCode", "ModalPrimaryButton", "ModalSecondaryButton", "ModalBadgeText", "ModalInputPanel" };
            foreach (string name in modalFields)
                typeof(DashboardController).GetField("_" + Char.ToLowerInvariant(name[0]) + name.Substring(1),
                    BindingFlags.NonPublic | BindingFlags.Instance).SetValue(controller, window.FindName(name));
            MethodInfo showModal = typeof(DashboardController).GetMethod("ShowModal", BindingFlags.NonPublic | BindingFlags.Instance);
            // Attach the view to a non-visible, non-activating native surface so WPF
            // can verify input hit testing without opening a window on the desktop.
            window.Content = null;
            root.Resources.MergedDictionaries.Add(window.Resources);
            root.SetValue(Control.FontFamilyProperty, window.FontFamily);
            root.SetValue(Control.ForegroundProperty, window.Foreground);
            root.SetValue(Control.FontSizeProperty, window.FontSize);
            HwndSourceParameters surfaceParameters = new HwndSourceParameters("CodexUsageMeter.UpdateUiTest");
            surfaceParameters.Width = width;
            surfaceParameters.Height = height;
            surfaceParameters.WindowStyle = unchecked((int)0x80000000); // WS_POPUP, without WS_VISIBLE
            surfaceParameters.ExtendedWindowStyle = 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            using (HwndSource surface = new HwndSource(surfaceParameters))
            {
            surface.RootVisual = root;
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            foreach (Button button in new Button[] { primary, secondary, close })
            {
                Rect bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
                Require(bounds.Width > 0 && bounds.Height > 0 && bounds.Left >= 0 && bounds.Top >= 0 &&
                    bounds.Right <= width + 0.5 && bounds.Bottom <= height + 0.5,
                    "Update button clipped at " + width + "x" + height + " scale=" + scale + ": " + bounds);
                Point center = button.TransformToAncestor(root).Transform(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                DependencyObject hit = root.InputHitTest(center) as DependencyObject;
                string hitDescription = hit == null ? "null" : hit.GetType().Name;
                while (hit != null && !Object.ReferenceEquals(hit, button)) hit = VisualTreeHelper.GetParent(hit);
                Require(hit != null, "Update button is not clickable at " + width + "x" + height +
                    ": bounds=" + bounds + ", root-visible=" + root.IsVisible + ", button-visible=" + button.IsVisible + ", hit=" + hitDescription);
            }
            Require(scroll != null && scroll.ScrollableHeight > 0, "Long content must scroll while actions remain visible.");
            scroll.ScrollToEnd();
            root.UpdateLayout();
            Require(scroll.VerticalOffset > 0, "The end of long notes must be reachable.");
            scroll.ScrollToHome();
            root.UpdateLayout();
            if (!String.IsNullOrWhiteSpace(previews))
            {
                Directory.CreateDirectory(previews);
                RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                PngBitmapEncoder encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (FileStream file = File.Create(Path.Combine(previews, "update-" + width + "x" + height + ".png")))
                    encoder.Save(file);
            }
            scroll.ScrollToEnd();
            root.UpdateLayout();
            showModal.Invoke(controller, new object[] { "계정 연결", notes, "ABCD-EFGH", "코드 복사", null, null, null, AccountProviders.Codex.Symbol });
            root.UpdateLayout();
            Require(((TextBlock)window.FindName("ModalBadgeText")).Text == "◎", "Codex login dialog does not show the Codex badge.");
            Require(scroll.VerticalOffset == 0 && secondary.Visibility == Visibility.Collapsed,
                "A new modal must start at the top and support a single action.");
            scroll.ScrollToEnd();
            root.UpdateLayout();
            TextBlock code = (TextBlock)typeof(DashboardController).GetField("_modalCode", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(controller);
            Rect codeBounds = code.TransformToAncestor(scroll).TransformBounds(new Rect(code.RenderSize));
            Require(codeBounds.Top >= 0 && codeBounds.Bottom <= scroll.ActualHeight + 0.5,
                "The connection code must be reachable by scrolling.");
            AccountView chromeView = new AccountView {
                Client = new CodexUsageAccount((CodexRpcClient)FormatterServices.GetUninitializedObject(typeof(CodexRpcClient))),
                LastSnapshot = new AccountSnapshot { IsAuthenticated = true, Email = "chrome@example.invalid", PlanType = "plus" }
            };
            typeof(DashboardController).GetMethod("ConnectWebSubscription", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(controller, new object[] { chromeView });
            root.UpdateLayout();
            Require((string)primary.Content == "크롬 열기" && (string)secondary.Content == "스크립트 설치" && secondary.Visibility == Visibility.Visible, "Chrome connection actions missing.");
            TextBlock badge = (TextBlock)window.FindName("ModalBadgeText"), message = (TextBlock)window.FindName("ModalMessage");
            Require(badge.Text == AccountProviders.Codex.Symbol && message.Text.Contains("‘크롬 열기’를 선택") && !message.Text.Contains("‘크롬 열기’을"),
                "Chrome connection dialog lost its Codex badge or the corrected particle.");
            foreach (Button button in new[] { primary, secondary, close })
            {
                Rect bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
                Require(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= width + 0.5 && bounds.Bottom <= height + 0.5, "Chrome connection button clipped.");
            }
            scroll.ScrollToEnd();
            root.UpdateLayout();
            Point closeCenter = close.TransformToAncestor(root).Transform(new Point(close.ActualWidth / 2, close.ActualHeight / 2));
            DependencyObject closeHit = root.InputHitTest(closeCenter) as DependencyObject;
            while (closeHit != null && !Object.ReferenceEquals(closeHit, close)) closeHit = VisualTreeHelper.GetParent(closeHit);
            Require(close.IsVisible && closeHit != null, "The dialog close button must stay clickable after scrolling.");
            if (!String.IsNullOrWhiteSpace(previews))
            {
                RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root); PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (FileStream file = File.Create(Path.Combine(previews, "chrome-connect-" + width + "x" + height + ".png"))) encoder.Save(file);
            }
            surface.RootVisual = null;
            }
        }

        private static void CheckTitleUpdateButton(bool compact, int width)
        {
            Window window = DashboardController.LoadWindow();
            Grid root = (Grid)window.Content;
            Button full = (Button)window.FindName("UpdateAvailableButton");
            Button small = (Button)window.FindName("CompactUpdateAvailableButton");
            Button mode = (Button)window.FindName(compact ? "ExpandedModeButton" : "CompactModeButton");
            FrameworkElement shellElement = (FrameworkElement)window.FindName(compact ? "CompactShell" : "ExpandedShell");
            DashboardController controller = (DashboardController)FormatterServices.GetUninitializedObject(typeof(DashboardController));
            foreach (var field in new[] { Tuple.Create("_updateAvailableButton", (object)full), Tuple.Create("_compactUpdateAvailableButton", (object)small),
                Tuple.Create("_updateStatusText", window.FindName("UpdateStatusText")) })
                typeof(DashboardController).GetField(field.Item1, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(controller, field.Item2);
            MethodInfo set = typeof(DashboardController).GetMethod("SetAvailableUpdate", BindingFlags.NonPublic | BindingFlags.Instance);
            Require(full.Visibility == Visibility.Collapsed && small.Visibility == Visibility.Collapsed, "Update button shown without an update.");
            set.Invoke(controller, new object[] { new UpdateCheckResult { UpdateAvailable = true, CurrentVersionText = "1.0.0", LatestVersionText = "9.9.9" } });
            Require(full.Visibility == Visibility.Visible && small.Visibility == Visibility.Visible, "Update button hidden with an update.");

            foreach (UIElement child in root.Children) child.Visibility = Visibility.Collapsed;
            for (FrameworkElement shell = shellElement;
                shell != null && !Object.ReferenceEquals(shell, root); shell = VisualTreeHelper.GetParent(shell) as FrameworkElement ?? shell.Parent as FrameworkElement)
                shell.Visibility = Visibility.Visible;
            window.Content = null;
            root.Resources.MergedDictionaries.Add(window.Resources);
            root.SetValue(Control.FontFamilyProperty, window.FontFamily);
            root.SetValue(Control.FontSizeProperty, window.FontSize);
            HwndSourceParameters parameters = new HwndSourceParameters("CodexUsageMeter.UpdateButtonTest");
            parameters.Width = width; parameters.Height = 600;
            parameters.WindowStyle = unchecked((int)0x80000000);
            parameters.ExtendedWindowStyle = 0x08000080;
            using (HwndSource surface = new HwndSource(parameters))
            {
                surface.RootVisual = root;
                root.Measure(new Size(width, 600)); root.Arrange(new Rect(0, 0, width, 600)); root.UpdateLayout();
                Button button = compact ? small : full;
                foreach (Button target in new[] { button, mode })
                {
                    Rect bounds = target.TransformToAncestor(root).TransformBounds(new Rect(target.RenderSize));
                    Require(bounds.Width > 0 && bounds.Left >= 0 && bounds.Right <= width + 0.5, "Title button clipped at " + width + ": " + bounds);
                    DependencyObject hit = root.InputHitTest(target.TransformToAncestor(root).Transform(
                        new Point(target.ActualWidth / 2, target.ActualHeight / 2))) as DependencyObject;
                    while (hit != null && !Object.ReferenceEquals(hit, target)) hit = VisualTreeHelper.GetParent(hit);
                    Require(hit != null, "Title button is not clickable at " + width + ".");
                }
                surface.RootVisual = null;
            }
            set.Invoke(controller, new object[] { null });
            Require(full.Visibility == Visibility.Collapsed && small.Visibility == Visibility.Collapsed, "Update button stayed after the update was gone.");
        }

        // The grip once covered the footer's ›/page buttons (15×15 at 15 px from the corner).
        private static void CheckResizeGrip(bool compact, int width, int height, double scale)
        {
            Window window = DashboardController.LoadWindow();
            Grid root = (Grid)window.Content;
            System.Windows.Shapes.Path grip = (System.Windows.Shapes.Path)window.FindName("WindowResizeGrip");
            Button page = (Button)window.FindName(compact ? "CompactAccountPageButton" : "AccountPageNextButton");
            foreach (UIElement child in root.Children) child.Visibility = Visibility.Collapsed;
            ((FrameworkElement)window.FindName(compact ? "CompactLayout" : "ExpandedLayout")).Visibility = Visibility.Visible;
            grip.Visibility = Visibility.Visible;
            ScaleFonts(root, scale);
            DashboardController controller = (DashboardController)FormatterServices.GetUninitializedObject(typeof(DashboardController));
            foreach (string name in new[] { "MaximizeButton", "CompactMaximizeButton", "ExpandedShell", "CompactShell", "WindowResizeGrip" })
                typeof(DashboardController).GetField("_" + Char.ToLowerInvariant(name[0]) + name.Substring(1), BindingFlags.NonPublic | BindingFlags.Instance)
                    .SetValue(controller, window.FindName(name));
            FieldInfo maximized = typeof(DashboardController).GetField("_customMaximized", BindingFlags.NonPublic | BindingFlags.Instance);
            MethodInfo chrome = typeof(DashboardController).GetMethod("UpdateMaximizedChrome", BindingFlags.NonPublic | BindingFlags.Instance);
            window.Content = null;
            root.Resources.MergedDictionaries.Add(window.Resources);
            root.SetValue(Control.FontFamilyProperty, window.FontFamily);
            root.SetValue(Control.FontSizeProperty, window.FontSize);
            HwndSourceParameters parameters = new HwndSourceParameters("CodexUsageMeter.ResizeGripTest");
            parameters.Width = width; parameters.Height = height;
            parameters.WindowStyle = unchecked((int)0x80000000);
            parameters.ExtendedWindowStyle = 0x08000080;
            using (HwndSource surface = new HwndSource(parameters))
            {
                surface.RootVisual = root;
                root.Measure(new Size(width, height)); root.Arrange(new Rect(0, 0, width, height)); root.UpdateLayout();
                Rect gripBounds = grip.TransformToAncestor(root).TransformBounds(new Rect(grip.RenderSize));
                Rect pageBounds = page.TransformToAncestor(root).TransformBounds(new Rect(page.RenderSize));
                Require(Math.Abs(gripBounds.Right - (width - 3)) < 0.5 && Math.Abs(gripBounds.Bottom - (height - 3)) < 0.5 &&
                    Math.Abs(gripBounds.Width - 10) < 0.5 && Math.Abs(gripBounds.Height - 10) < 0.5,
                    "Resize grip is not the 10×10 corner mark at 3 px: " + gripBounds);
                Require(pageBounds.Width > 0 && Rect.Intersect(gripBounds, pageBounds).IsEmpty,
                    "Resize grip overlaps the footer page button at " + width + "x" + height + " scale=" + scale + ": grip=" + gripBounds + " button=" + pageBounds);
                Require(pageBounds.Right <= width - 18 + 0.5, "Footer right padding no longer reserves 18 px: " + pageBounds);
                maximized.SetValue(controller, true); chrome.Invoke(controller, null);
                Require(grip.Visibility == Visibility.Collapsed, "Resize grip stays visible while maximized.");
                maximized.SetValue(controller, false); chrome.Invoke(controller, null);
                Require(grip.Visibility == Visibility.Visible, "Resize grip did not return after restoring.");
                surface.RootVisual = null;
            }
        }

        private static void ScaleFonts(DependencyObject element, double scale)
        {
            TextBlock text = element as TextBlock;
            Control control = element as Control;
            if (text != null) text.FontSize *= scale;
            else if (control != null) control.FontSize *= scale;
            foreach (object child in LogicalTreeHelper.GetChildren(element))
                if (child is DependencyObject) ScaleFonts((DependencyObject)child, scale);
        }

        private static void CheckUtf8Response()
        {
            const string expected = "{\"body\":\"재연결 오류 수정 · 다운로드 및 재시작\"}";
            byte[] payload = Encoding.UTF8.GetBytes(expected);
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Task response = Task.Run(delegate {
                    using (TcpClient socket = listener.AcceptTcpClient())
                    using (NetworkStream stream = socket.GetStream())
                    {
                        stream.ReadTimeout = 5000;
                        StreamReader reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                        while (!String.IsNullOrEmpty(reader.ReadLine())) { }
                        byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " +
                            payload.Length + "\r\nConnection: close\r\n\r\n");
                        stream.Write(headers, 0, headers.Length);
                        stream.Write(payload, 0, payload.Length);
                    }
                });
                MethodInfo factory = typeof(UpdateClient).GetMethod("CreateWebClient", BindingFlags.NonPublic | BindingFlags.Static);
                using (WebClient client = (WebClient)factory.Invoke(null, null))
                {
                    string actual = client.DownloadString("http://127.0.0.1:" + port + "/release");
                    Require(response.Wait(5000), "Local UTF-8 fixture did not complete.");
                    Require(actual == expected, "Korean release notes must use UTF-8 rather than the Windows default encoding.");
                }
            }
            finally { listener.Stop(); }
        }

        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
