using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexUsageMeter
{
    internal sealed class WindowsWidgetPage
    {
        internal byte[] Png;
        internal string Alt;
    }

    // Render the actual compact dashboard, not a second implementation of its gauges/layout.
    // This window has no controller, timers, tray icon, account clients or visible HWND.
    internal sealed class WindowsWidgetRenderer : IDisposable
    {
        internal readonly Window Window = DashboardController.LoadWindow();
        internal readonly DashboardLayoutView Layout;
        private readonly Grid _root;
        private readonly AccountView[] _views = new AccountView[2];
        private readonly List<DashboardController.FontTarget> _fonts = new List<DashboardController.FontTarget>();
        private readonly HwndSource _surface;
        // One bitmap for all pages: only the garbage collector frees a bitmap, and a publication has about ten pages.
        private readonly RenderTargetBitmap _bitmap = new RenderTargetBitmap(600, Heights.Max() * 2, 192, 192, PixelFormats.Pbgra32);
        private readonly MemoryStream _png = new MemoryStream(), _packed = new MemoryStream();
        internal static readonly string[] Sizes = { "Small", "Medium", "Large" };
        internal static readonly int[] Heights = { 100, 194, 350 };

        internal WindowsWidgetRenderer()
        {
            Layout = new DashboardLayoutView(Window);
            // The fixed 100-DIP Small image must scale a complete natural card.
            // Reserving an unscaled header first leaves almost no height for its gauges.
            // Interactive dashboard/editor cards still fit their header to the viewport.
            foreach (LayoutTile tile in Layout.Tiles(true)) tile.FitNaturalContent = true;
            _root = (Grid)Window.Content;
            _root.Resources.MergedDictionaries.Add(Window.Resources);
            _root.SetValue(Control.FontFamilyProperty, Window.FontFamily);
            _root.SetValue(Control.ForegroundProperty, Window.Foreground);
            _root.SetValue(Control.FontSizeProperty, Window.FontSize);
            foreach (FrameworkElement child in _root.Children)
                child.Visibility = child == Find<Grid>("CompactLayout") ? Visibility.Visible : Visibility.Collapsed;
            Grid shell = (Grid)Find<Border>("CompactShell").Child;
            foreach (FrameworkElement child in shell.Children)
                if (Grid.GetRow(child) != 1) child.Visibility = Visibility.Collapsed;
            // Only the card body is drawn; the title bar, power strip and footer rows collapse.
            for (int row = 0; row < shell.RowDefinitions.Count; row++)
                if (row != 1) shell.RowDefinitions[row].Height = new GridLength(0);
            ((FrameworkElement)shell.Children.Cast<FrameworkElement>().Single(child => Grid.GetRow(child) == 1)).Margin = new Thickness(0);
            for (int slot = 1; slot <= 2; slot++)
            {
                string prefix = "CompactAccount" + slot;
                _views[slot - 1] = new AccountView {
                    SubscriptionValue = Find<TextBlock>("Account" + slot + "SubscriptionValue"),
                    CompactSubscriptionValue = Find<TextBlock>(prefix + "SubscriptionValue"),
                    CompactPrimaryRing = Find<System.Windows.Shapes.Path>(prefix + "PrimaryRing"),
                    CompactPrimaryRecommendationRing = Find<System.Windows.Shapes.Path>(prefix + "PrimaryRecommendationRing"),
                    CompactPrimaryTimeBar = Find<ProgressBar>(prefix + "PrimaryTimeBar"),
                    CompactPrimaryTimeValue = Find<TextBlock>(prefix + "PrimaryTimeValue"),
                    CompactSecondaryRing = Find<System.Windows.Shapes.Path>(prefix + "SecondaryRing"),
                    CompactSecondaryRecommendationRing = Find<System.Windows.Shapes.Path>(prefix + "SecondaryRecommendationRing"),
                    CompactSecondaryTimeBar = Find<ProgressBar>(prefix + "SecondaryTimeBar"),
                    CompactSecondaryTimeValue = Find<TextBlock>(prefix + "SecondaryTimeValue")
                };
                // These are not interactive inside a Windows-hosted image. The card opens the meter.
                Find<Button>(prefix + "HistoryButton").Visibility = Visibility.Collapsed;
                Find<Button>(prefix + "CodexLoginButton").Visibility = Visibility.Collapsed;
                Find<Button>(prefix + "LoginButton").Visibility = Visibility.Collapsed;
            }
            Find<Button>("CompactPcHistoryButton").Visibility = Visibility.Collapsed;
            DashboardController.CollectFontTargets(_root, Window, _fonts, new HashSet<DependencyObject>());
            Window.Content = null;
            _surface = new HwndSource(new HwndSourceParameters("CodexUsageMeter.WidgetRender") {
                WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080, Width = 300, Height = 350
            });
            _surface.RootVisual = _root;
        }

        internal Dictionary<string, List<WindowsWidgetPage>> Render(IEnumerable<AccountState> accounts, LayoutSettings settings, SystemSnapshot system, double fontScale, DateTime now)
        {
            AccountState[] available = accounts.ToArray();
            string[] selected = settings.Widget.Cards.Where(card => card.Visible &&
                (card.Id == "pc" || available.Any(account => card.Id == "account" + account.Number))).Select(card => card.Id).ToArray();
            var result = new Dictionary<string, List<WindowsWidgetPage>>();
            DashboardController.ScaleFontTargets(_fonts, fontScale);
            if (system != null) DashboardController.RenderCompactSystem(Window, system);
            for (int size = 0; size < Sizes.Length; size++)
            {
                var pages = new List<WindowsWidgetPage>();
                int offset = 0;
                do
                {
                    // Keep saved order; page instead of squeezing three complete cards into Small.
                    var cards = new List<string>();
                    int accountCount = 0;
                    while (offset < selected.Length && cards.Count < (size == 2 ? 2 : 1))
                    {
                        string id = selected[offset];
                        if (id != "pc" && accountCount == 2) break;
                        cards.Add(id); offset++;
                        if (id != "pc") accountCount++;
                    }
                    LayoutSettings pageLayout = settings.Copy();
                    foreach (LayoutCardSettings card in pageLayout.Widget.Cards) card.Visible = cards.Contains(card.Id);
                    AccountState[] pageAccounts = cards.Where(id => id != "pc")
                        .Select(id => available.Single(account => id == "account" + account.Number)).ToArray();
                    for (int slot = 0; slot < 2; slot++)
                    {
                        _views[slot].State = slot < pageAccounts.Length ? pageAccounts[slot] : null;
                        if (_views[slot].State != null) RenderAccount(slot + 1, _views[slot].State, now);
                    }
                    Layout.Apply(pageLayout, _views, fontScale);
                    int height = Heights[size];
                    _root.Measure(new Size(300, height)); _root.Arrange(new Rect(0, 0, 300, height)); _root.UpdateLayout();
                    _bitmap.Clear(); _bitmap.Render(_root);
                    PngBitmapEncoder encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(new CroppedBitmap(_bitmap, new Int32Rect(0, 0, 600, height * 2))));
                    _png.SetLength(0); encoder.Save(_png);
                    ReencodePng(_png, _packed);
                    pages.Add(new WindowsWidgetPage { Png = _packed.ToArray(), Alt = String.Join(" · ", VisibleText(_root)) });
                } while (offset < selected.Length);
                result.Add(Sizes[size], pages);
            }
            return result;
        }

        internal static void ReencodePng(MemoryStream png, MemoryStream packed)
        {
            // GDI+ compresses these WPF PNGs more tightly without changing pixels or host resolution.
            png.Position = 0; packed.SetLength(0);
            using (System.Drawing.Image image = System.Drawing.Image.FromStream(png)) image.Save(packed, System.Drawing.Imaging.ImageFormat.Png);
        }

        private void RenderAccount(int slot, AccountState state, DateTime now)
        {
            AccountSnapshot original = state.LastSnapshot;
            string status = WindowsWidgetBridge.Status(original);
            bool expired = status == "ok" && new[] { original.Primary, original.Secondary }
                .Any(limit => limit != null && limit.ResetsAt.HasValue && limit.ResetsAt.Value.ToUniversalTime() <= now);
            bool stale = status == "ok" && WindowsWidgetBridge.Stale(original, now);
            bool limited = status == "ok" && original.ErrorKind == AccountErrorKind.RateLimited;
            // Only display fields enter the isolated surface; identity and raw errors never do.
            var display = new AccountSnapshot {
                ProviderId = state.Client == null ? (original == null ? null : original.ProviderId) : state.Client.Provider.Id,
                IsAuthenticated = status == "ok", Primary = status == "ok" && !expired ? original.Primary : null,
                Secondary = status == "ok" && !expired ? original.Secondary : null,
                ResetCreditCount = status == "ok" ? original.ResetCreditCount : null,
                ResetCredits = status == "ok" ? original.ResetCredits : null,
                ResetCreditsCheckedAtUtc = status == "ok" ? original.ResetCreditsCheckedAtUtc : null,
                ChromeResets = status == "ok" ? original.ChromeResets : null,
                Subscription = status == "ok" ? original.Subscription : null
            };
            _views[slot - 1].LastSnapshot = display;
            DashboardController.RenderCompactAccount(Window, _views[slot - 1], display, slot);
            string prefix = "CompactAccount" + slot;
            Find<TextBlock>(prefix + "TitleText").Text = AccountProviders.For(display).CardTitle("계정 " + WindowsWidgetBridge.Shown(state));
            Find<Button>(prefix + "CodexLoginButton").Visibility = Visibility.Collapsed;
            Find<Button>(prefix + "LoginButton").Visibility = Visibility.Collapsed;
            Find<TextBlock>(prefix + "BadgeText").Text = WindowsWidgetBridge.Shown(state).ToString();
            string plan = original == null ? "" : (original.PlanType ?? "").ToLowerInvariant();
            string[] known = { "free", "plus", "pro", "prolite", "business", "team", "enterprise", "edu", "max" };
            plan = !known.Contains(plan) ? "" : plan == "prolite" ? "Pro Lite" : Char.ToUpperInvariant(plan[0]) + plan.Substring(1);
            string notice = expired ? "초기화됨 · 갱신 대기" : stale ? "오래됨 · 마지막 기록" : limited ? "요청 제한 대기" :
                status == "error" ? "조회 실패" : status == "unlinked" ? "연결 안 됨" : status == "waiting" ? "조회 중" : "";
            Find<TextBlock>(prefix + "Identity").Text = String.Join(" · ", new[] { plan, notice }.Where(text => text.Length > 0));
        }

        private static IEnumerable<string> VisibleText(DependencyObject root)
        {
            TextBlock text = root as TextBlock;
            if (text != null && text.IsVisible && !String.IsNullOrEmpty(text.Text)) yield return text.Text;
            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                DependencyObject element = child as DependencyObject;
                if (element != null) foreach (string value in VisibleText(element)) yield return value;
            }
        }
        private T Find<T>(string name) where T : FrameworkElement { return (T)Window.FindName(name); }
        public void Dispose() { _surface.Dispose(); }
    }
}
