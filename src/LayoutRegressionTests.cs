using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexUsageMeter
{
    internal static class LayoutRegressionTests
    {
        internal static int CheckReload(string path)
        {
            string serialized = File.ReadAllText(path);
            LayoutSettings loaded = LayoutSettings.Parse(serialized);
            return CanonicalJson(loaded.ToJson()) == CanonicalJson(serialized) && loaded.Widget.Cards[0].Id == "pc" && loaded.Widget.VisibleAccounts(4).SequenceEqual(new[] { 3 }) &&
                loaded.Widget.Card("pc").Span == 2 && loaded.Widget.Card("pc").Size == 2 &&
                loaded.Widget.Card("pc").ItemLayouts.Any(item => item.Id == "cpu" && item.X == 0.25 && item.Width == 0.4) &&
                !loaded.Widget.Card("pc").ShowsItem("networkUp") && loaded.Widget.Card("pc").ShowsItem("networkDown") &&
                loaded.Expanded.VisibleAccounts(4).Length == 4 ? 0 : 1;
        }

        public static void Run(Action<string> report, string previewDirectory, string evidenceDirectory)
        {
            LayoutSettings itemLayout = LayoutSettings.Parse("{\"Version\":1,\"Widget\":{\"Columns\":1,\"Cards\":[{\"Id\":\"account1\",\"Visible\":true,\"Span\":1,\"Size\":1,\"ItemLayouts\":[{\"Id\":\"weekly\",\"X\":0.2,\"Y\":0.3,\"Width\":0.4,\"Height\":0.5}]}]}}");
            VerifyRefreshStates(report, previewDirectory, evidenceDirectory);
            VerifyClaudeResets(report, previewDirectory);
            VerifyDrawnTextSize(report, previewDirectory);
            VerifyVerticalShrink(report);
            VerifySavedLowHeader(report);
            VerifyCardEdges(report);
            VerifyPowerButtons(report, previewDirectory);
            VerifyLandscape(report, previewDirectory);
            Require(itemLayout.Copy().ToJson().Contains("\"X\":0.2"), "individual item positions and sizes did not survive save/reload");
            VerifyEditorZoom(report, previewDirectory);
            using (Fixture fixture = new Fixture())
                LayoutPreviewParityTests.Run(report, fixture.Window, fixture.Root,
                    (DashboardLayoutView)typeof(DashboardController).GetField("_layoutView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(fixture.Controller),
                    fixture.Layout, fixture.Render, fixture.FontScale,
                    (editor, check) => RenderEditor(editor, check, null),
                    settings => fixture.Editor(settings, true, state => { }, state => { }));
            VerifyDefaultSpacing(report, previewDirectory);
            VerifyCardCorrections(report);
            VerifyContentLayout(report, previewDirectory);
            VerifyItemVisibility(report);
            VerifyEditorAffordances(report, previewDirectory);
            VerifySnapping(report, previewDirectory);
            VerifyUpgradeLayout(report);
            VerifyInitialLayout(report, previewDirectory);
            VerifyNetworkSplit(report, previewDirectory ?? evidenceDirectory);
            VerifyDiskDriveLabels(report);
            VerifyPcBarLayout(report, evidenceDirectory);
            CheckAccountAlignmentAndFit(report, previewDirectory);
            SubscriptionRegressionTests.Run(report);
            AccountSubscriptionRegressionTests.Run(report);
            WebSubscriptionTests.RunData(report, evidenceDirectory);
            ChromeSubscriptionTests.Run(report, evidenceDirectory);
            LayoutSettings saved = LayoutSettings.Defaults();
            LayoutSettings edit = saved.Copy();
            edit.Widget.UseSingleAccount(3, true);
            edit.Widget.Card("account3").SetSection("short", false);
            edit.Widget.Columns = 2;
            edit.Widget.Card("pc").Span = 2;
            edit.Widget.Card("pc").Size = 2;
            edit.Widget.Card("pc").ItemLayouts.Add(new LayoutItemSettings { Id = "cpu", X = 0.25, Y = 0.15, Width = 0.4, Height = 0.35 });
            edit.Widget.Card("pc").SetItemVisible("networkUp", false);
            edit.Widget.Move("pc", "account1");
            Require(saved.Widget.VisibleAccounts(4).Length == 4 && saved.Widget.Card("account3").Shows("short"), "Editing a draft mutated the original layout.");
            LayoutSettings loaded = LayoutSettings.Parse(edit.ToJson());
            Require(loaded.Widget.VisibleAccounts(4).SequenceEqual(new[] { 3 }) && loaded.Widget.Cards[0].Id == "pc" &&
                loaded.Widget.Card("pc").Span == 2 && loaded.Widget.Card("pc").Size == 2 && !loaded.Widget.Card("account3").Shows("short"), "Saved layout did not round-trip.");
            Require(loaded.Expanded.VisibleAccounts(4).Length == 4 && loaded.Expanded.Columns == 3, "Widget editing changed the expanded screen.");
            report("PASS per-mode save/reload, order, dimensions, single-account preset and draft isolation");
            string fixturePath = Path.Combine(evidenceDirectory, "layout-storage-fixture.json");
            File.WriteAllText(fixturePath, edit.ToJson());
            using (Process child = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                "--layout-reload-check \"" + fixturePath + "\"") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden }))
                Require(child.WaitForExit(10000) && child.ExitCode == 0, "Saved layout failed to reload in a fresh process.");
            report("PASS persisted layout reloads with identical selections in a fresh executable process");
            Require(LayoutSettings.Parse("broken").Widget.VisibleAccounts(4).Length == 4, "Damaged storage did not fall back safely.");
            int[] accountOrder = AccountOrder.Move(AccountOrder.Parse("2,9,2,x"), 3, -2);
            Require(accountOrder.SequenceEqual(new[] { 3, 2, 1, 4 }) && AccountOrder.Position(accountOrder, 3) == 1 &&
                AccountOrder.Move(accountOrder, 3, -1).SequenceEqual(accountOrder) &&
                AccountOrder.Shown(AccountOrder.Move(accountOrder, 4, -3), 2).SequenceEqual(new[] { 4, 3 }),
                "Account order did not normalize, move across every slot or show the top accounts.");
            LayoutModeSettings ordered = LayoutSettings.DefaultMode(false);
            ordered.Move("pc", "account2"); ordered.Card("account4").Visible = false;
            ordered.ArrangeAccounts(accountOrder);
            Require(ordered.Cards.Select(card => card.Id).SequenceEqual(new[] { "account3", "pc", "account2", "account1", "account4" }) &&
                ordered.VisibleAccounts(4).SequenceEqual(new[] { 3, 2, 1 }) &&
                ordered.VisibleAccounts(AccountOrder.Shown(accountOrder, 2)).SequenceEqual(new[] { 3, 2 }), "Account order did not rearrange cards while keeping the PC card and hidden cards.");
            report("PASS account order normalizes, moves and rearranges account cards");
            Rect? savedBounds = UserSettings.ParseWindowBounds("-1500.5,20,460,780");
            Require(savedBounds.HasValue && savedBounds.Value == new Rect(-1500.5, 20, 460, 780) && !UserSettings.ParseWindowBounds("1,2,3") .HasValue &&
                !UserSettings.ParseWindowBounds("0,0,NaN,500").HasValue && !UserSettings.ParseWindowBounds("0,0,10,10").HasValue && !UserSettings.ParseWindowBounds(null).HasValue,
                "Saved window bounds were not read safely.");
            report("PASS saved window bounds parse, including other-monitor positions, and reject damaged values");
            LayoutSettings broken = LayoutSettings.Parse("{\"Version\":1,\"Widget\":{\"Columns\":-7,\"Cards\":[null,{\"Id\":\"account1\",\"Visible\":true,\"Span\":99,\"Size\":-4,\"Sections\":[\"weekly\",\"bad\"]},{\"Id\":\"account1\"},{\"Id\":\"bad\"}]}}");
            Require(broken.Widget.Columns == 1 && broken.Widget.Cards.Count == 5 && broken.Widget.Card("account1").Span == 3 && broken.Widget.Card("account1").Size == 0 && broken.Widget.Card("account1").Sections.SequenceEqual(new[] { "weekly" }), "Invalid or duplicate settings were not normalized.");
            LayoutSettings reminders = LayoutSettings.Defaults();
            reminders.Subscriptions.Add(new SubscriptionEntry { Name = "예시 구독", AnchorDate = "2026-01-31", Cycle = "monthly" });
            reminders.Widget.Cards.Add(new LayoutCardSettings { Id = "subscriptions", Visible = true });
            LayoutSettings remindersReloaded = LayoutSettings.Parse(reminders.ToJson());
            Require(remindersReloaded.Subscriptions.Count == 1 && remindersReloaded.Subscriptions[0].NextRenewal(new DateTime(2026, 3, 1)) == new DateTime(2026, 3, 31) && remindersReloaded.Widget.VisibleAccounts(4).Length == 4, "Subscription storage broke recurrence or account selection.");
            remindersReloaded.Widget.UseSingleAccount(1, true);
            Require(!remindersReloaded.Widget.Cards.Any(card => card.Id == "subscriptions") && remindersReloaded.Subscriptions.Count == 1, "Legacy service data was erased or its removed card reappeared.");
            report("PASS corrupt/partial settings recover without duplicate cards or invalid dimensions");

            using (Fixture fixture = new Fixture())
            {
                LayoutSettings layout = LayoutSettings.Defaults();
                layout.Expanded.UseSingleAccount(3, false);
                layout.Expanded.Card("account3").SetSection("short", false);
                fixture.Layout(layout, false);
                Require(fixture.First.State.Number == 3 && fixture.Second.State == null && fixture.Accounts.Count == 4, "Hidden accounts were removed or bound to the wrong card.");
                fixture.Render(1280, 820);
                Border first = fixture.First.Container;
                CardLayoutPanel panel = (CardLayoutPanel)((Viewbox)first.Parent).Parent;
                Require(panel.Tiles.Count(tile => tile.Host.Visibility == Visibility.Visible) == 2, "Single-account layout keeps an empty account slot.");
                Rect accountBounds = panel.Tiles.Single(tile => tile.Card == first).Bounds;
                Require(accountBounds.Width > panel.ActualWidth * .45, "Single-account layout failed to reclaim the unused column.");
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "expanded-single.png"));
                layout.Expanded.Move("pc", "account1"); fixture.Layout(layout, false); fixture.Render(1280, 820);
                Require(panel.Tiles.First(tile => tile.Host.Visibility == Visibility.Visible).Settings.Id == "pc", "Moving a card did not change the rendered order.");
                layout.Expanded.Card("pc").Span = 2; layout.Expanded.Card("pc").Size = 2;
                fixture.Layout(layout, false); fixture.Render(1280, 820);
                Require(panel.Tiles.Single(tile => tile.Settings.Id == "pc").Bounds.Width > panel.ActualWidth * .95, "Card column span did not change its actual width.");
                fixture.Layout(LayoutSettings.Defaults(), false); fixture.Page(1);
                Require(fixture.First.State.Number == 3 && fixture.Second.State.Number == 4 && fixture.Accounts.Count == 4, "Restoring multiple accounts lost page 2.");
                fixture.Page(0); Require(fixture.First.State.Number == 1 && fixture.Second.State.Number == 2, "Account page restoration failed.");
                fixture.Render(1280, 820);
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "expanded-multiple.png"));
                fixture.FontScale(2); fixture.Render(900, 620);
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "expanded-200.png"));
                fixture.FontScale(1.5);
                report("PASS real account binding, hidden-account preservation, reclaimed columns, reorder, span and restored pages");

                layout = LayoutSettings.Defaults();
                layout.Widget.UseSingleAccount(1, true);
                layout.Widget.Card("account1").SetSection("short", true);
                fixture.Accounts[0].LastSnapshot.Primary = null;
                fixture.Layout(layout, true); fixture.Render(460, 780);
                Require(Ancestor<Canvas>((FrameworkElement)fixture.Window.FindName("CompactAccount1PrimaryTrack")).Visibility == Visibility.Visible, "Unavailable short quota lost its reserved place.");
                Require(fixture.First.CompactSecondaryRing.Data != null && !fixture.First.CompactSecondaryRing.Data.IsEmpty(), "Weekly quota disappeared.");
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "widget-single.png"));
                fixture.Accounts[0].LastSnapshot.Error = "temporary query error";
                fixture.Layout(layout, true);
                Require(Ancestor<Canvas>((FrameworkElement)fixture.Window.FindName("CompactAccount1PrimaryTrack")).Visibility == Visibility.Visible, "A query error incorrectly hid a quota.");
                fixture.Accounts[0].LastSnapshot.Error = null;
                foreach (double[] traffic in new[] { new[] { 300e6, 50e6 }, new[] { 2.5e9, 100e6 }, new[] { 0.0, 1e6 } })
                {
                    SystemSnapshot system = new SystemSnapshot { CpuPercent = 28, MemoryPercent = 63,
                        NetworkReceiveBytesPerSecond = traffic[0] / 8, NetworkSendBytesPerSecond = traffic[1] / 8 };
                    system.Gpus.Add(new GpuSnapshot { Key = "gpu:0", Name = "예시 GPU", Percent = 41 });
                    system.Disks.Add(new DiskSnapshot { Key = "disk:0", Name = "디스크 0", Percent = 12 });
                    DashboardController.RenderCompactSystem(fixture.Window, system);
                    fixture.Render(460, 780);
                    foreach (string direction in new[] { "Down", "Up" })
                    {
                        double bits = direction == "Down" ? traffic[0] : traffic[1];
                        double green = Math.Min(1, bits / 100e6), giga = bits > 100e6 ? Math.Min(1, bits / 1e9) : 0;
                        Require(Math.Abs(GaugeFill(fixture.Window, "CompactNetwork" + direction + "Fill") - green) < 0.02 &&
                            Math.Abs(GaugeFill(fixture.Window, "CompactNetwork" + direction + "GigaFill") - giga) < 0.02,
                            "Network gauge " + direction + " at " + bits + " bit/s did not fill green to 100 Mbps and overlay up to 1 Gbps.");
                    }
                    if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "widget-network-" + (traffic[0] / 1e6) + "M.png"));
                }
                fixture.FontScale(2); fixture.Render(320, 480);
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "widget-network-small-200.png"));
                fixture.FontScale(1.5);
                report("PASS network gauges fill at 100 Mbps and overlay the gigabit layer on the same bar");
                layout.Widget.Card("pc").SetSection("gpu", false);
                layout.Widget.Card("pc").SetSection("network", false);
                fixture.Layout(layout, true);
                Require(((FrameworkElement)fixture.Window.FindName("CompactNetworkPanel")).Visibility == Visibility.Collapsed &&
                    !((FrameworkElement)fixture.Window.FindName("CompactNetworkDownGauge")).IsVisible && !((FrameworkElement)fixture.Window.FindName("CompactNetworkUpGauge")).IsVisible,
                    "Network hiding did not reach both bars of the real widget.");
                foreach (double scale in new[] { 1.0, 1.5, 2.0 })
                {
                    fixture.FontScale(scale);
                    foreach (int[] size in new[] { new[] { 320, 480 }, new[] { 460, 780 }, new[] { 900, 500 } })
                    {
                        fixture.Render(size[0], size[1]);
                        CardLayoutPanel compactPanel = (CardLayoutPanel)((Viewbox)fixture.First.CompactContainer.Parent).Parent;
                        foreach (LayoutTile tile in compactPanel.Tiles.Where(tile => tile.Host.Visibility == Visibility.Visible))
                            Require(tile.Bounds.Width > 0 && tile.Bounds.X >= 0 && tile.Bounds.Right <= size[0] && !Double.IsNaN(tile.Bounds.Height), "A narrow window produced clipped or invalid card bounds.");
                        if (previewDirectory != null && scale == 2 && size[0] == 320) fixture.Capture(Path.Combine(previewDirectory, "widget-small-200.png"));
                    }
                }
                foreach (LayoutCardSettings card in layout.Widget.Cards) card.Visible = false;
                fixture.Layout(layout, true); fixture.Render(460, 780);
                Require(Descendants<TextBlock>(fixture.Root).Any(text => text.Visibility == Visibility.Visible && text.Text.StartsWith("표시할 카드가 없습니다.")), "Empty layout has no recovery instruction.");
                Require(fixture.Accounts.Count == 4, "Empty layout changed account data.");
                report("PASS unavailable-quota rules, PC visibility, empty-state recovery and 100-200% narrow-window rendering");
                layout = LayoutSettings.Defaults(); layout.Widget.UseSingleAccount(1, true); layout.Widget.Card("pc").Visible = false;
                fixture.Layout(layout, true); fixture.FontScale(1.5); fixture.Render(460, 780);
                Rect normal = fixture.First.CompactContainer.TransformToAncestor(fixture.Root).TransformBounds(new Rect(fixture.First.CompactContainer.RenderSize));
                layout.Widget.Card("account1").Size = 0; fixture.Layout(layout, true); fixture.Render(460, 780);
                Rect shortCard = fixture.First.CompactContainer.TransformToAncestor(fixture.Root).TransformBounds(new Rect(fixture.First.CompactContainer.RenderSize));
                bool fixedWidth = Math.Abs(normal.Width - shortCard.Width) < 1 && shortCard.Height < normal.Height;
                fixture.FontScale(2);
                ((Grid)fixture.Window.FindName("SettingsOverlay")).Visibility = Visibility.Visible;
                fixture.Render(320, 480);
                Button editButton = (Button)fixture.Window.FindName("LayoutEditButton");
                Rect editBounds = editButton.TransformToAncestor(fixture.Root).TransformBounds(new Rect(editButton.RenderSize));
                bool accessible = editBounds.Top >= 0 && editBounds.Bottom <= 480 && editBounds.Left >= 0 && editBounds.Right <= 320;
                if (!fixedWidth || !accessible) throw new InvalidOperationException("Card height preserves width=" + fixedWidth + "; small-window editor entry accessible=" + accessible);
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "settings-small-200.png"));
                report("PASS independent card height preserves width and editor entry stays accessible in small settings");
                ((Grid)fixture.Window.FindName("SettingsOverlay")).Visibility = Visibility.Collapsed;
                fixture.FontScale(1.5); fixture.Layout(remindersReloaded, true); fixture.Render(460, 780);
                Require(!Descendants<TextBlock>(fixture.Root).Any(text => text.IsVisible && text.Text == "예시 구독"), "Removed generic subscription card is still displayed.");
            }
            using (Fixture fixture = new Fixture())
            {
                LayoutSettings accepted = null, previewed = null;
                LayoutEditor editor = fixture.Editor(saved, true, state => previewed = state, state => accepted = state);
                RenderEditor(editor, root => {
                    Require(Descendants<CardLayoutPanel>(root).Any(), "Layout editor has no actual dashboard preview for direct card editing.");
                    Require(Descendants<Grid>(root).Contains(fixture.Root), "The editor replaced the real dashboard with a mock preview.");
                    Require(Descendants<Button>(fixture.Root).Where(button => !button.Name.Contains("AccountPage")).All(button => !button.IsHitTestVisible && !button.Focusable), "The preview allows a live dashboard action through mouse or keyboard.");
                    Require(!((Border)fixture.Window.FindName("TitleBar")).IsHitTestVisible && !((Border)fixture.Window.FindName("CompactTitleBar")).IsHitTestVisible, "Preview title bars can still move or maximize the live dashboard.");
                    Border target = Descendants<Border>(root).FirstOrDefault(row => row.AllowDrop);
                    Require(target != null, "The preview has no card drag targets. Adorners=" + Descendants<LayoutCardAdorner>(root).Count());
                    DragEventArgs drop = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), BindingFlags.Instance | BindingFlags.NonPublic,
                        null, new object[] { new DataObject("CodexMeter.Card", "pc"), DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, target, new Point(8, 8) }, null);
                    drop.RoutedEvent = UIElement.DropEvent; target.RaiseEvent(drop);
                    Require(drop.Handled && previewed.Widget.Cards[0].Id == "pc" && saved.Widget.Cards[0].Id == "account1", "Dragging a preview card did not move it independently.");
                    root.UpdateLayout();
                    LayoutTile pcTile = Descendants<CardLayoutPanel>(root).SelectMany(panel => panel.Tiles).First(tile => tile.Settings.Id == "pc" && tile.Card.IsVisible);
                    double beforeHeight = pcTile.Bounds.Height;
                    LayoutCardAdorner pcAdorner = Descendants<LayoutCardAdorner>(root).Single(item => item.AdornedElement == pcTile.Card);
                    Thumb handle = Descendants<Thumb>(pcAdorner).Single();
                    Point dragOrigin = handle.TransformToAncestor(root).Transform(new Point());
                    double dragScale = handle.TransformToAncestor(root).Transform(new Point(0, 1)).Y - dragOrigin.Y;
                    handle.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                    foreach (double offset in new double[] { 1, 2, 3, 4, 5, 6, 7, 8, 31, 50, 70, 90, 90 })
                    {
                        Point pointer = root.TransformToDescendant(handle).Transform(new Point(dragOrigin.X, dragOrigin.Y + offset * dragScale));
                        handle.RaiseEvent(new DragDeltaEventArgs(pointer.X, pointer.Y) { RoutedEvent = Thumb.DragDeltaEvent });
                        root.UpdateLayout();
                        Require(pcTile.Settings.Size == (offset < 30 ? 1 : 2), "Small repeated pointer movements accumulated or the snapped size oscillated.");
                    }
                    handle.RaiseEvent(new DragCompletedEventArgs(0, 90, false) { RoutedEvent = Thumb.DragCompletedEvent });
                    root.UpdateLayout();
                    Require(previewed.Widget.Card("pc").Size == 2 && previewed.Expanded.Card("pc").Size == 1 && pcTile.Bounds.Height > beforeHeight, "Dragging a size handle did not resize only the edited mode.");
                    CheckAdornerAlignment(root);
                    Require(!Descendants<ScrollViewer>(root).Any(item => item.IsVisible && item.Content is CardLayoutPanel && item.ScrollableHeight > .1), "Layout preview still requires scrolling after a card resize.");
                    foreach (CardLayoutPanel panel in Descendants<CardLayoutPanel>(root).Where(item => item.IsVisible))
                        Require(panel.Tiles.Where(item => item.Card.IsVisible).All(item => item.Bounds.Bottom <= panel.ActualHeight + 1), "Resizing a preview card pushed another card below the viewport.");
                    CheckAdornerAlignment(root);
                    Button thirdAccount = Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "계정 3");
                    thirdAccount.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
                    Require(fixture.First.State.Number == 3, "Selecting an account on another page did not show it in the preview.");
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "계정 1").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "PC 상태").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    root.UpdateLayout(); CheckAdornerAlignment(root);
                }, previewDirectory == null ? null : Path.Combine(previewDirectory, "layout-editor-widget.png"));
                editor.SwitchMode(false);
                RenderEditor(editor, root => {
                    Require(fixture.First.Container.IsVisible && !fixture.First.CompactContainer.IsVisible, "Mode switch did not show the real expanded preview.");
                    CheckAdornerAlignment(root);
                    ComboBox viewport = Descendants<ComboBox>(root).Single(); viewport.SelectedIndex = 1; root.UpdateLayout();
                    CheckAdornerAlignment(root);
                    viewport.SelectedIndex = 0; root.UpdateLayout();
                }, previewDirectory == null ? null : Path.Combine(previewDirectory, "layout-editor-expanded.png"));
                RenderEditor(editor, root => {
                    foreach (Button button in Descendants<Button>(root).Where(item => Convert.ToString(item.Content) == "배치 저장" || Convert.ToString(item.Content) == "취소"))
                    {
                        Rect bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
                        Require(bounds.Left >= 0 && bounds.Right <= 780 && bounds.Top >= 0 && bounds.Bottom <= 540, "Small editor hides save or cancel.");
                    }
                    CheckAdornerAlignment(root);
                }, previewDirectory == null ? null : Path.Combine(previewDirectory, "layout-editor-small.png"), 780, 540);
                Require(editor.TrySave() && accepted.Widget.Cards[0].Id == "pc", "Editor save did not commit both mode drafts.");
                editor.Close();
                Require(Object.ReferenceEquals(fixture.Window.Content, fixture.Root) && Double.IsNaN(fixture.Root.Width), "Closing the editor did not restore the live dashboard and its size.");
                Require(((Button)fixture.Window.FindName("CloseButton")).Focusable && ((Button)fixture.Window.FindName("CloseButton")).IsHitTestVisible && ((Border)fixture.Window.FindName("TitleBar")).IsHitTestVisible, "Closing the editor did not restore dashboard interaction.");
                LayoutSettings cancelledPreview = null;
                LayoutEditor cancelled = fixture.Editor(saved, true, state => cancelledPreview = state, state => { throw new Exception("Cancel must not save"); });
                cancelled.MoveCard("pc", "account1"); cancelled.SwitchMode(false); cancelled.Close();
                Require(!cancelled.Saved && cancelledPreview.Widget.Cards[0].Id == "account1", "Closing the editor did not undo the live preview.");
                LayoutEditor failed = fixture.Editor(saved, false, state => { }, state => { throw new IOException("fixture write failure"); });
                Require(!failed.TrySave() && !failed.Saved, "Editor reported success after persistence failed."); failed.Close();
                bool initializationFailed = false;
                try { fixture.Editor(saved, true, state => { throw new IOException("fixture preview failure"); }, state => { }); }
                catch (IOException) { initializationFailed = true; }
                Require(initializationFailed && Object.ReferenceEquals(fixture.Window.Content, fixture.Root), "Preview initialization failure did not restore the live dashboard.");
                report("PASS real preview, routed drag/drop/resize without overflow, handle alignment, account/mode/viewport changes, save/cancel and failure restoration");
            }
        }

        private static void VerifyEditorZoom(Action<string> report, string previewDirectory)
        {
            VerifyWindowPlacement(report);
            using (Fixture fixture = new Fixture())
            {
                LayoutSettings settings = LayoutSettings.Defaults();
                foreach (double scale in new[] { 1.0, 1.5, 2.0 })
                {
                    fixture.FontScale(scale);
                    foreach (bool compact in new[] { true, false })
                    {
                        fixture.Layout(settings, compact); fixture.Render(900, 820);
                        if (!compact) continue; // These buttons belong to the compact surface only.
                        Button pcButton = (Button)fixture.Window.FindName("CompactPcHistoryButton");
                        Button accountButton = (Button)fixture.Window.FindName("CompactAccount1HistoryButton");
                        Size pcSize = pcButton.TransformToAncestor(fixture.Root).TransformBounds(new Rect(pcButton.RenderSize)).Size;
                        Size accountSize = accountButton.TransformToAncestor(fixture.Root).TransformBounds(new Rect(accountButton.RenderSize)).Size;
                        Require(Math.Abs(pcSize.Width - accountSize.Width) < .01 && Math.Abs(pcSize.Height - accountSize.Height) < .01,
                            "PC/account history actual size differs at font scale " + scale);
                    }
                }
                fixture.FontScale(1);
                LayoutEditor editor = fixture.Editor(settings, false, state => { }, state => { });
                new WindowInteropHelper(editor).EnsureHandle();
                Rect originalBounds = WindowPlacement.Bounds(editor);
                LayoutSettings originalLayout = editor.Draft.Copy();
                RenderEditor(editor, root => {
                    Button maximize = Descendants<Button>(root).FirstOrDefault(button => button.Name == "LayoutMaximizeButton");
                    Require(maximize != null, "layout editor has no maximize/restore control");
                    foreach (long context in new long[] { -1, -2, -4 })
                    {
                        IntPtr previous = WindowPlacement.SetThreadDpiAwarenessContext(new IntPtr(context));
                        Require(previous != IntPtr.Zero, "could not enter editor test DPI context");
                        try
                        {
                            maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Require(Convert.ToString(maximize.ToolTip) == "이전 크기로 복원", "maximize control did not change state");
                            AssertWorkArea(editor);
                            maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Require(WindowPlacement.Bounds(editor) == originalBounds, "restore lost the original editor bounds");
                        }
                        finally { WindowPlacement.SetThreadDpiAwarenessContext(previous); }
                    }
                    Border title = Descendants<Border>(root).Single(item => item.Name == "LayoutTitleBar");
                    for (int n = 0; n < 2; n++)
                    {
                        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent };
                        typeof(MouseButtonEventArgs).GetProperty("ClickCount").SetValue(click, 2, null); title.RaiseEvent(click);
                        Require(click.Handled && Convert.ToString(maximize.Content) == (n == 0 ? "❐" : "□"), "title double-click did not toggle maximize");
                        if (n == 0) AssertWorkArea(editor);
                        else Require(WindowPlacement.Bounds(editor) == originalBounds, "double-click restore changed window bounds");
                    }
                    ScrollViewer scroll = Descendants<ScrollViewer>(root).Single(item => item.Name == "LayoutPreviewScroll");
                    editor.SetPreviewZoom(2); root.UpdateLayout();
                    double displayedScale = fixture.Root.TransformToAncestor(root).Transform(new Point(1, 0)).X - fixture.Root.TransformToAncestor(root).Transform(new Point()).X;
                    Require(Math.Abs(displayedScale - 2) < 0.001 && scroll.ScrollableWidth > 0 && scroll.ScrollableHeight > 0,
                        "200% zoom did not enlarge the real preview with scrollable overflow");
                    scroll.ScrollToHorizontalOffset(240); scroll.ScrollToVerticalOffset(180); root.UpdateLayout();
                    Point anchor = new Point(180, 140), originalPoint = scroll.TranslatePoint(anchor, fixture.Root);
                    editor.ZoomWithWheel(120, anchor); editor.ZoomWithWheel(120, anchor); root.UpdateLayout();
                    Point afterZoom = fixture.Root.TranslatePoint(originalPoint, scroll);
                    Require(editor.PreviewZoom > 2 && Math.Abs(afterZoom.X - anchor.X) < 1 && Math.Abs(afterZoom.Y - anchor.Y) < 1,
                        "consecutive wheel zoom moved the content away from the pointer: " + afterZoom);
                    CheckAdornerAlignment(root);
                    if (previewDirectory != null) Capture(root, 1220, 860, Path.Combine(previewDirectory, "editor-zoom-scrolled.png"));
                    editor.SetPreviewZoom(99); root.UpdateLayout();
                    Require(editor.PreviewZoom == 4 && !Descendants<Button>(root).Single(button => button.Name == "LayoutZoomIn").IsEnabled, "zoom upper bound failed");
                    editor.SetPreviewZoom(0); root.UpdateLayout();
                    Require(editor.PreviewZoom == 0.25 && !Descendants<Button>(root).Single(button => button.Name == "LayoutZoomOut").IsEnabled, "zoom lower bound failed");
                    editor.FitPreview(); root.UpdateLayout();
                    bool layoutUnchanged = CanonicalJson(editor.Draft.ToJson()) == CanonicalJson(originalLayout.ToJson());
                    Require(scroll.ScrollableWidth < 1 && scroll.ScrollableHeight < 1 && layoutUnchanged,
                        "fit-to-screen changed saved layout or left unreachable content: scroll=" +
                        scroll.ScrollableWidth + "x" + scroll.ScrollableHeight + " zoom=" + editor.PreviewZoom +
                        " layoutUnchanged=" + layoutUnchanged);
                    editor.SetPreviewZoom(1.5); root.UpdateLayout();
                    editor.SetItemEditing(true); root.UpdateLayout();
                    scroll.ScrollToTop(); scroll.ScrollToLeftEnd(); root.UpdateLayout();
                    Thumb weekly = Descendants<Thumb>(root).Single(thumb => Convert.ToString(thumb.Tag) == "move:weekly");
                    LayoutTile tile = Descendants<CardLayoutPanel>(root).Single(panel => panel.IsVisible).Tiles.First();
                    LayoutItemSettings before = CardContentLayout.Position(tile, tile.ContentItems().Single(item => item.Id == "weekly"));
                    DragItem(root, weekly, 0, 20);
                    LayoutItemSettings after = CardContentLayout.Position(tile, tile.ContentItems().Single(item => item.Id == "weekly"));
                    Require(after.Y > before.Y && Math.Abs(after.Width - before.Width) < 0.001, "item dragging broke in the zoomed preview");
                    editor.FitPreview(); root.UpdateLayout();
                }, previewDirectory == null ? null : Path.Combine(previewDirectory, "editor-zoom-normal.png"));
                editor.SwitchMode(true);
                RenderEditor(editor, root => {
                    editor.FitPreview(); root.UpdateLayout();
                    Require(editor.PreviewZoom > 1, "maximized work area still refuses to enlarge a widget preview");
                }, previewDirectory == null ? null : Path.Combine(previewDirectory, "editor-zoom-large.png"), 1920, 1200);
                RenderEditor(editor, root => {
                    foreach (Button button in Descendants<Button>(root).Where(item => item.Name.StartsWith("LayoutZoom") || item.Name == "LayoutMaximizeButton" || Convert.ToString(item.Content) == "배치 저장"))
                    {
                        Rect bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
                        Require(bounds.Left >= 0 && bounds.Right <= 780 && bounds.Top >= 0 && bounds.Bottom <= 540, "small editor hides a zoom or window control: " + button.Name);
                    }
                }, previewDirectory == null ? null : Path.Combine(previewDirectory, "editor-zoom-small.png"), 780, 540);
                editor.Close();
            }
            report("PASS editor: maximize/restore and preview zoom remain usable without changing saved card dimensions");
        }

        private static void AssertWorkArea(Window window)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            IntPtr previous = WindowPlacement.SetThreadDpiAwarenessContext(WindowPlacement.GetWindowDpiAwarenessContext(handle));
            try
            {
                WindowPlacement.MonitorInfo monitor = new WindowPlacement.MonitorInfo { Size = Marshal.SizeOf(typeof(WindowPlacement.MonitorInfo)) };
                WindowPlacement.NativeRect actual = new WindowPlacement.NativeRect();
                Require(WindowPlacement.GetMonitorInfo(WindowPlacement.MonitorFromWindow(handle, 2), ref monitor) &&
                    WindowPlacement.GetWindowRect(handle, out actual), "native window/monitor query failed");
                Require(actual.Left == monitor.Work.Left && actual.Top == monitor.Work.Top &&
                    actual.Right == monitor.Work.Right && actual.Bottom == monitor.Work.Bottom,
                    "maximized window does not exactly fill the native monitor work area");
            }
            finally { WindowPlacement.SetThreadDpiAwarenessContext(previous); }
        }

        private static void VerifyWindowPlacement(Action<string> report)
        {
            using (Fixture fixture = new Fixture())
            {
                Window window = fixture.Window;
                new WindowInteropHelper(window).EnsureHandle();
                Rect original = WindowPlacement.Bounds(window);
                foreach (bool compact in new[] { false, true })
                {
                    fixture.Set("_compactMode", compact);
                    foreach (long context in new long[] { -1, -2, -4 })
                    {
                        IntPtr previous = WindowPlacement.SetThreadDpiAwarenessContext(new IntPtr(context));
                        Require(previous != IntPtr.Zero, "could not enter test DPI context");
                        IntPtr active = WindowPlacement.GetThreadDpiAwarenessContext();
                        try
                        {
                            fixture.Call("ApplyCustomMaximize"); AssertWorkArea(window);
                            fixture.Call("RestoreCustomMaximize");
                            Require(WindowPlacement.Bounds(window) == original, "dashboard maximize/restore lost native bounds");
                            Require(WindowPlacement.GetThreadDpiAwarenessContext() == active, "maximize changed the caller DPI context");
                            // WPF caps normal windows at the real desktop's maximum tracking size.
                            // Only the synthetic 4K fixture supplies a matching limit on smaller CI desktops.
                            HwndSource source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
                            HwndSourceHook fixtureLimits = Allow4KFixture;
                            source.AddHook(fixtureLimits);
                            try
                            {
                                foreach (int dpi in new[] { 96, 144, 192 })
                                {
                                    int taskbar = 48 * dpi / 96;
                                    foreach (Rect work in new[] { new Rect(0, 0, 3840, 2160 - taskbar),
                                        new Rect(-3840 + taskbar, 0, 3840 - taskbar, 2160),
                                        new Rect(3840, -2160 + taskbar, 3840, 2160 - taskbar) })
                                    {
                                        WindowPlacement.SetBounds(window, work);
                                        Rect actual = WindowPlacement.Bounds(window);
                                        Require(actual == work, "4K pixel bounds changed with DPI/origin/taskbar: " + dpi +
                                            " expected=" + work + " actual=" + actual);
                                    }
                                }
                            }
                            finally { source.RemoveHook(fixtureLimits); }
                            WindowPlacement.SetBounds(window, original);
                        }
                        finally { WindowPlacement.SetThreadDpiAwarenessContext(previous); }
                    }
                }
                window.Close();
            }
            report("PASS native maximize: exact monitor edges, restore, caller DPI context; 4K 100/150/200% taskbar/origin fixtures");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            internal int ReservedX, ReservedY, MaxSizeX, MaxSizeY, MaxPositionX, MaxPositionY;
            internal int MinTrackX, MinTrackY, MaxTrackX, MaxTrackY;
        }

        private static IntPtr Allow4KFixture(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x0024)
            {
                MinMaxInfo limits = (MinMaxInfo)Marshal.PtrToStructure(lParam, typeof(MinMaxInfo));
                limits.MaxTrackX = Math.Max(limits.MaxTrackX, 3840);
                limits.MaxTrackY = Math.Max(limits.MaxTrackY, 2160);
                Marshal.StructureToPtr(limits, lParam, false);
            }
            return IntPtr.Zero;
        }

        private static void VerifyCardCorrections(Action<string> report)
        {
            using (Fixture fixture = new Fixture())
            {
                LayoutSettings settings = LayoutSettings.Defaults();
                foreach (bool compact in new[] { true, false })
                {
                    fixture.Layout(settings, compact);
                    foreach (int[] size in compact ? new[] { new[] { 320, 480 }, new[] { 900, 820 } } : new[] { new[] { 900, 620 }, new[] { 1600, 820 } })
                    {
                    fixture.Render(size[0], size[1]);
                    foreach (LayoutTile tile in Descendants<CardLayoutPanel>(fixture.Root).Single(panel => panel.IsVisible).Tiles)
                    {
                        FrameworkElement header = tile.ContentItems().Single(item => item.Id == "header").Element;
                        Rect bounds = header.TransformToAncestor(tile.Card).TransformBounds(new Rect(header.RenderSize));
                        Rect inner = CardContentLayout.InnerBounds(tile);
                        Require(Math.Abs(bounds.Left - inner.Left) < 1 && Math.Abs(bounds.Right - inner.Right) < 1,
                            "default header is not edge anchored: compact=" + compact + " card=" + tile.Settings.Id + " header=" + bounds + " inner=" + inner);
                        if (tile.Settings.Id == "pc")
                        {
                            Require(!Descendants<TextBlock>(header).Any(text => text.Text == "LIVE") &&
                                !Descendants<System.Windows.Shapes.Ellipse>(header).Any(),
                                "PC header still contains a LIVE badge: compact=" + compact);
                            TextBlock title = Descendants<TextBlock>(header).Single(text => text.Text == (compact ? "PC 상태" : "PC 성능"));
                            Button history = (Button)fixture.Window.FindName(compact ? "CompactPcHistoryButton" : "PcHistoryButton");
                            Rect titleBounds = title.TransformToAncestor(header).TransformBounds(new Rect(title.RenderSize));
                            Rect historyBounds = history.TransformToAncestor(header).TransformBounds(new Rect(history.RenderSize));
                            Require(history.IsVisible && titleBounds.Left < 1 && titleBounds.Right <= historyBounds.Left &&
                                historyBounds.Right <= header.ActualWidth + 1 &&
                                (!compact || historyBounds.Right > header.ActualWidth - 1),
                                "PC title/history header alignment changed: compact=" + compact);
                        }
                    }
                    }
                }
                // Narrow expanded account cards must not draw the account buttons over the title.
                fixture.Layout(settings, false);
                Button switchButton = (Button)fixture.Window.FindName("Account1CodexLoginButton");
                switchButton.Content = "Codex 다시 연결"; switchButton.Visibility = Visibility.Visible;
                foreach (int width in new[] { 900, 2400 })
                {
                    fixture.Render(width, 820);
                    LayoutTile tile = Descendants<CardLayoutPanel>(fixture.Root).Single(panel => panel.IsVisible).Tiles.Single(t => t.Settings.Id == "account1");
                    FrameworkElement headline = (FrameworkElement)((FrameworkElement)fixture.Window.FindName("Account1TitleText")).Parent;
                    Rect titleBounds = headline.TransformToAncestor(tile.Header).TransformBounds(new Rect(headline.RenderSize));
                    List<Rect> buttons = Descendants<Button>(tile.Header).Where(button => button.IsVisible)
                        .Select(button => button.TransformToAncestor(tile.Header).TransformBounds(new Rect(button.RenderSize))).ToList();
                    Require(buttons.Count >= 2 &&buttons.All(button => { Rect overlap = Rect.Intersect(button, titleBounds); return overlap.IsEmpty || overlap.Width < .5 || overlap.Height < .5; }),
                        "account buttons cover the title: width=" + width + " title=" + titleBounds + " buttons=" + String.Join(" ", buttons));
                    Require(width == 900 || buttons.All(button => button.Top < titleBounds.Bottom),
                        "wide account header no longer keeps buttons beside the title: title=" + titleBounds + " buttons=" + String.Join(" ", buttons));
                }
                switchButton.Visibility = Visibility.Collapsed;
                fixture.Layout(settings, true); fixture.Render(613, 947);
                Canvas actualGuides = (Canvas)fixture.Window.FindName("CompactPcChartGuides");
                double[] actualTicks = actualGuides.Children.OfType<System.Windows.Shapes.Line>()
                    .Select(line => actualGuides.TranslatePoint(new Point(line.X1, line.Y1), fixture.Root).Y).ToArray();
                Rect[] actualLabels = actualGuides.Children.OfType<TextBlock>()
                    .Select(label => label.TransformToAncestor(fixture.Root).TransformBounds(new Rect(label.RenderSize))).ToArray();
                // The menu is inspected, never opened: a real popup would appear on the desktop during the hidden test
                // and keep capturing input for the tests that follow.
                Func<AccountView, string[]> loginMenu = view => {
                    ContextMenu menu = (ContextMenu)fixture.Call("CreateLoginMenu", view);
                    return menu == null ? null : menu.Items.OfType<MenuItem>().Select(item => Convert.ToString(item.Header)).ToArray();
                };
                string[] providerChoices = AccountProviders.Registered.Select(provider => provider.Symbol + " " + provider.DisplayName + " 연결").ToArray();
                Require(providerChoices.Contains("◎ GPT/Codex 연결") && providerChoices.Contains("✳ Claude 연결"), "provider choices changed");
                foreach (AccountView view in new[] { fixture.First, fixture.Second })
                {
                    StackPanel headerActions = (StackPanel)view.CompactCodexLoginButton.Parent;
                    Button[] headerButtons = headerActions.Children.OfType<Button>().ToArray();
                    Require(headerButtons.Length == 3 && Convert.ToString(headerButtons[0].Content) == "이력" &&
                        headerButtons[1] == view.CompactLoginButton && headerButtons[2] == view.CompactCodexLoginButton,
                        "compact header must contain only history, the first-connection menu and the original rightmost Codex action");
                    Require(view.CompactLoginButton.Visibility == Visibility.Collapsed && loginMenu(view) == null,
                        "a connected widget account shows or opens the connection menu");
                    Require(view.CompactCodexLoginButton.Visibility == Visibility.Visible, "widget lost Codex switch");
                    AccountSnapshot snapshot = view.LastSnapshot;
                    fixture.Call("UpdateAccount", view, new AccountSnapshot());
                    string[] choices = loginMenu(view);
                    Require(view.LoginButton.Visibility == Visibility.Visible && view.CompactLoginButton.Visibility == Visibility.Visible &&
                        Convert.ToString(view.CompactLoginButton.Content) == "연결 ▾" && choices != null && choices.SequenceEqual(providerChoices),
                        "an unconnected widget account must choose exactly between GPT/Codex and Claude: " + (choices == null ? "no menu" : String.Join(", ", choices)));
                    fixture.Call("UpdateAccount", view, snapshot);
                }
                fixture.Set("_compactMode", false);
                string[] fullChoices = loginMenu(fixture.First);
                Require(fullChoices != null && fullChoices.Length == providerChoices.Length + 1 && fullChoices[0].EndsWith(" 다시 로그인") && fullChoices.Skip(1).SequenceEqual(providerChoices),
                    "the full dashboard lost reconnecting a connected account");
                fixture.Set("_compactMode", true);
                string profile = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)),
                    "work", "card-reconnect-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(profile);
                {
                    AccountView view = fixture.First;
                    IUsageAccount original = view.Client;
                    AccountSnapshot originalSnapshot = view.LastSnapshot;
                    CompactLoginGuardAccount fake = new CompactLoginGuardAccount(profile);
                    view.Client = view.State.Client = fake;
                    try
                    {
                        fixture.Call("UpdateAccount", view, new AccountSnapshot());
                        Require(loginMenu(view) != null && fake.LoginCalls == 0, "a fresh widget account must offer the provider menu without starting a login");
                        fixture.Call("UpdateAccount", view, new AccountSnapshot { IsAuthenticated = true });
                        Require(loginMenu(view) == null && fake.LoginCalls == 0, "an authenticated widget account offers provider login");
                        File.WriteAllText(Path.Combine(profile, fake.Provider.CredentialFile), "{}");
                        fixture.Call("UpdateAccount", view, new AccountSnapshot());
                        Require(loginMenu(view) != null && fake.LoginCalls == 0, "retained credentials must leave the choice to the user without starting a login");
                    }
                    finally
                    {
                        view.Client = view.State.Client = original;
                        fixture.Call("UpdateAccount", view, originalSnapshot);
                    }
                }
                LayoutEditor editor = fixture.Editor(settings, true, state => { }, state => { });
                RenderEditor(editor, root => {
                    Require(fixture.Root.Width == 613 && fixture.Root.Height == 947, "preview does not use actual dashboard content size");
                    ComboBox viewport = Descendants<ComboBox>(root).Single(box => box.Items.Count == 3 && Convert.ToString(box.Items[0]) == "기본 창 크기");
                    viewport.SelectedIndex = 1;
                    Require(fixture.Root.Width == 320 && fixture.Root.Height == 480, "narrow preset changed");
                    viewport.SelectedIndex = 2;
                    Require(fixture.Root.Width == 900 && fixture.Root.Height == 780, "wide preset changed");
                    viewport.SelectedIndex = 0;
                    editor.SwitchMode(false); editor.SwitchMode(true); root.UpdateLayout();
                    Require(fixture.Root.Width == 613 && fixture.Root.Height == 947, "mode switch lost actual preview size");
                    Canvas guides = (Canvas)fixture.Window.FindName("CompactPcChartGuides");
                    Require(guides.Visibility == Visibility.Visible && guides.Children.OfType<System.Windows.Shapes.Line>().Count(line => line.X2 > line.X1) == 5,
                        "editor lost PC percentage guides");
                    Require(guides.Children.OfType<TextBlock>().All(label => label.Visibility == Visibility.Visible && label.Width > 0),
                        "editor lost PC percentage labels");
                    double[] previewTicks = guides.Children.OfType<System.Windows.Shapes.Line>()
                        .Select(line => guides.TranslatePoint(new Point(line.X1, line.Y1), fixture.Root).Y).ToArray();
                    Require(actualTicks.Zip(previewTicks, (a, b) => Math.Abs(a - b) < 0.1).All(equal => equal),
                        "actual and preview PC percentage grids differ");
                    Rect[] previewLabels = guides.Children.OfType<TextBlock>()
                        .Select(label => label.TransformToAncestor(fixture.Root).TransformBounds(new Rect(label.RenderSize))).ToArray();
                    for (int i = 0; i < actualLabels.Length; i++)
                        RequireSamePcBounds(actualLabels[i], previewLabels[i], "actual/preview percentage label");
                }, null);
                editor.RestoreDashboard(); editor.Close();
            }
            report("PASS card header edge anchoring, history and original rightmost Codex action only, widget connection menu only for unconnected accounts (fresh/retained) with no automatic login, full-mode reconnect, actual-size preview/presets/mode restore, editor PC guides");
        }

        private sealed class CompactLoginGuardAccount : IUsageAccount
        {
            private readonly string _profile;
            internal int LoginCalls;
            internal CompactLoginGuardAccount(string profile) { _profile = profile; }
            public AccountProvider Provider { get { return AccountProviders.Codex; } }
            public string ProfileRoot { get { return _profile; } }
            public event EventHandler AccountChanged { add { } remove { } }
            public System.Threading.Tasks.Task<AccountSnapshot> RefreshAsync() { return System.Threading.Tasks.Task.FromResult(new AccountSnapshot()); }
            public System.Threading.Tasks.Task<AccountLoginPrompt> StartLoginAsync()
            {
                LoginCalls++;
                throw new InvalidOperationException("isolated fake login");
            }
            public System.Threading.Tasks.Task LogoutAsync() { return System.Threading.Tasks.Task.FromResult(0); }
            public void Dispose() { }
        }

        private static void VerifyDefaultSpacing(Action<string> report, string previewDirectory)
        {
            using (Fixture fixture = new Fixture())
            {
                // The widget power strip takes 134 px, so 914 keeps the card area of the former 460x780 default.
                fixture.Layout(LayoutSettings.Defaults(), true); fixture.Render(460, 914);
                LayoutTile tile = Descendants<CardLayoutPanel>(fixture.Root).Single(panel => panel.IsVisible).Tiles.First();
                Func<string, Rect> bounds = id => {
                    FrameworkElement element = tile.ContentItems().Single(item => item.Id == id).Element;
                    return element.TransformToAncestor(tile.Card).TransformBounds(new Rect(element.RenderSize));
                };
                double narrowGap = bounds("short").Left - bounds("weekly").Right;
                double ringWidth = bounds("weekly").Width;
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "default-spacing-widget.png"));
                Require(narrowGap >= 12, "default widget gauges are crowded: gap=" + narrowGap);
                fixture.Render(900, 914);
                double wideGap = bounds("short").Left - bounds("weekly").Right;
                Require(wideGap > narrowGap + 20 && bounds("weekly").Width >= ringWidth - 1, "wider cards keep their contents clustered at a fixed width");
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "default-spacing-wide.png"));
                foreach (double font in new[] { 1.0, 1.5, 2.0 })
                    foreach (int height in new[] { 780, 1000 })
                    {
                        fixture.FontScale(font); fixture.Render(320, height);
                        Rect inner = CardContentLayout.InnerBounds(tile);
                        foreach (string id in new[] { "weekly", "short", "countdown" })
                        {
                            Rect item = bounds(id);
                            Require(item.Left >= inner.Left - 1 && item.Right <= inner.Right + 1,
                                "roomier defaults overflow a narrow card: " + id + ", " + item + ", inner=" + inner);
                        }
                    }
                fixture.FontScale(1.5);
                LayoutSettings legacy = LayoutSettings.Parse("{\"Version\":1,\"Widget\":{\"Columns\":1}}");
                legacy.Widget.Card("account1").ItemLayouts.Add(new LayoutItemSettings { Id = "countdown", X = 0.5501, Y = 0.3028, Width = 0.1271, Height = 0.4169 });
                fixture.Layout(legacy, true); fixture.Render(900, 780);
                LayoutItemSettings restored = CardContentLayout.Position(tile, tile.ContentItems().Single(item => item.Id == "countdown"));
                LayoutItemSettings savedCountdown = legacy.Widget.Card("account1").ItemLayouts.Single(item => item.Id == "countdown");
                Require(savedCountdown.Y == 0.3028 && savedCountdown.Height == 0.4169 &&
                    restored.Y >= savedCountdown.Y - 0.002 && restored.Y + restored.Height <= savedCountdown.Y + savedCountdown.Height + 0.002,
                    "compact PC conversion changed the account's saved coordinates or let its countdown escape the saved rectangle");
                fixture.Layout(LayoutSettings.Defaults(), false); fixture.Render(1280, 820);
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "default-spacing-expanded.png"));
            }
            report("PASS defaults: separated quota groups spread across wider cards without shrinking the gauges");
        }

        private static void CheckAccountAlignmentAndFit(Action<string> report, string previewDirectory)
        {
            List<string> failures = new List<string>();
            using (Fixture fixture = new Fixture())
            {
                LayoutSettings settings = LayoutSettings.Defaults();
                fixture.Layout(settings, false); fixture.Render(1280, 820);
                foreach (string suffix in new[] { "PrimaryValue", "SecondaryValue", "ResetCreditsValue", "LifetimeValue" })
                {
                    FrameworkElement first = (FrameworkElement)fixture.Window.FindName("Account1" + suffix);
                    FrameworkElement second = (FrameworkElement)fixture.Window.FindName("Account2" + suffix);
                    if (!first.IsVisible || Math.Abs(first.TransformToAncestor(fixture.Root).Transform(new Point()).Y - second.TransformToAncestor(fixture.Root).Transform(new Point()).Y) > 1)
                        failures.Add("Missing 5-hour limit shifts the account row: " + suffix);
                }
                fixture.Accounts[0].LastSnapshot.UsageError = "fixture usage failure";
                fixture.Layout(settings, false); fixture.Render(1280, 820);
                foreach (string suffix in new[] { "PrimaryValue", "SecondaryValue", "ResetCreditsValue", "LifetimeValue", "CalendarTitle" })
                {
                    FrameworkElement first = (FrameworkElement)fixture.Window.FindName("Account1" + suffix);
                    FrameworkElement second = (FrameworkElement)fixture.Window.FindName("Account2" + suffix);
                    if (Math.Abs(first.TransformToAncestor(fixture.Root).Transform(new Point()).Y - second.TransformToAncestor(fixture.Root).Transform(new Point()).Y) > 1)
                        failures.Add("An account status message shifts the aligned rows: " + suffix);
                }
                fixture.Accounts[0].LastSnapshot.UsageError = null;
                foreach (bool compact in new[] { false, true })
                {
                    fixture.Layout(settings, compact);
                    foreach (double scale in new[] { 1.0, 1.5, 2.0 })
                    {
                        fixture.FontScale(scale);
                        foreach (int[] size in compact ? new[] { new[] { 460, 780 }, new[] { 320, 480 } } : new[] { new[] { 1280, 820 }, new[] { 900, 620 } })
                        {
                            fixture.Render(size[0], size[1]);
                            CardLayoutPanel panel = Descendants<CardLayoutPanel>(fixture.Root).Single(item => item.IsVisible);
                            Rect viewport = panel.TransformToAncestor(fixture.Root).TransformBounds(new Rect(panel.RenderSize));
                            foreach (LayoutTile tile in panel.Tiles.Where(item => item.Card.IsVisible))
                            {
                                Rect bounds = tile.Card.TransformToAncestor(fixture.Root).TransformBounds(new Rect(tile.Card.RenderSize));
                                if (bounds.Left < viewport.Left - 1 || bounds.Right > viewport.Right + 1 || bounds.Top < viewport.Top - 1 || bounds.Bottom > Math.Min(viewport.Bottom, size[1] - (compact ? 32 : 42)) + 1)
                                    failures.Add("A dashboard card is outside the visible viewport: " + compact + ", " + size[0] + "x" + size[1] + ", " + scale);
                                foreach (TextBlock text in Descendants<TextBlock>(tile.Card).Where(item => item.IsVisible && item.ActualWidth > 0 && item.ActualHeight > 0))
                                {
                                    Rect textBounds = text.TransformToAncestor(fixture.Root).TransformBounds(new Rect(text.RenderSize));
                                    if (textBounds.Top < bounds.Top - 1 || textBounds.Bottom > bounds.Bottom + 1)
                                        failures.Add("A card hides overflowing text: " + text.Name + ", " + compact + ", " + size[0] + ", " + scale);
                                }
                            }
                            if (compact)
                            {
                                FrameworkElement scoped = (FrameworkElement)fixture.Window.FindName("CompactAccount2ScopedLimit");
                                FrameworkElement footer = (FrameworkElement)fixture.Window.FindName("CompactAccount2ResetValue");
                                if (scoped.IsVisible && footer.IsVisible)
                                {
                                    Rect scopedBounds = scoped.TransformToAncestor(fixture.Root).TransformBounds(new Rect(scoped.RenderSize));
                                    Rect footerBounds = footer.TransformToAncestor(fixture.Root).TransformBounds(new Rect(footer.RenderSize));
                                    if (scopedBounds.Bottom > footerBounds.Top + 1)
                                        failures.Add("Compact Fable label overlaps the footer: " + size[0] + "x" + size[1] + ", " + scale);
                                }
                            }
                            if (!compact)
                                foreach (string suffix in new[] { "PrimaryValue", "SecondaryValue", "ResetCreditsValue", "SubscriptionValue", "LifetimeValue", "CalendarTitle" })
                                {
                                    FrameworkElement first = (FrameworkElement)fixture.Window.FindName("Account1" + suffix);
                                    FrameworkElement second = (FrameworkElement)fixture.Window.FindName("Account2" + suffix);
                                    if (Math.Abs(first.TransformToAncestor(fixture.Root).Transform(new Point()).Y - second.TransformToAncestor(fixture.Root).Transform(new Point()).Y) > 1)
                                        failures.Add("Account rows lost alignment at font scale " + scale + ": " + suffix);
                                }
                            if (Descendants<ScrollViewer>(fixture.Root).Any(item => item.IsVisible && item.Content is CardLayoutPanel && item.ScrollableHeight > .1)) failures.Add("Dashboard still scrolls.");
                            if (previewDirectory != null && scale == 1.5) fixture.Capture(Path.Combine(previewDirectory, (compact ? "widget" : "expanded") + "-fit-" + size[0] + ".png"));
                        }
                    }
                }
                if (!(fixture.Window.FindName("Account1SubscriptionValue") is TextBlock) || !(fixture.Window.FindName("CompactAccount1SubscriptionValue") is TextBlock))
                    failures.Add("Subscription date is missing below the account credits.");
                Require(fixture.First.SubscriptionValue.Text.Contains("→ Plus") && fixture.Second.SubscriptionValue.Text.Contains("갱신") &&
                    fixture.First.SubscriptionValue.Text == fixture.First.CompactSubscriptionValue.Text, "Account subscription type/date does not follow the account across both views.");
                fixture.Page(1);
                Require(fixture.First.State.Number == 3 && fixture.First.SubscriptionValue.Text == DashboardController.SubscriptionChipText &&
                    !fixture.First.SubscriptionValue.Text.Contains("→ Plus"), "Paging retained another account's subscription date.");
                fixture.Accounts[2].LastSnapshot.Subscription = new AccountSubscriptionInfo { Date = DateTime.Today.AddDays(2), Kind = "period", Error = "최근 24시간 이내 확인 · HTTP 403", CheckedAt = DateTime.Now };
                fixture.Page(1);
                Require(Convert.ToString(fixture.First.SubscriptionValue.ToolTip).Contains("HTTP 403") &&
                    Convert.ToString(fixture.First.CompactSubscriptionValue.ToolTip).Contains("24시간"), "A cached period hides the automatic billing lookup failure.");
                settings.Widget.UseSingleAccount(2, true); settings.Widget.Card("pc").Visible = false;
                fixture.Accounts[1].LastSnapshot.Primary.RemainingPercent = 100;
                fixture.Accounts[1].LastSnapshot.Secondary.RemainingPercent = 100;
                fixture.Layout(settings, true); fixture.FontScale(2); fixture.Render(460, 780);
                foreach (string name in new[] { "CompactAccount1PrimaryValue", "CompactAccount1SecondaryValue" })
                {
                    TextBlock value = (TextBlock)fixture.Window.FindName(name);
                    Geometry clip = LayoutInformation.GetLayoutClip(value);
                    Require(value.Text == "100%" && (clip == null || clip.Bounds.Width >= value.ActualWidth - 1), "The full 100% quota text is clipped at 200% fonts: " + name);
                    Canvas canvas = Ancestor<Canvas>(value);
                    Rect labelBounds = value.TransformToAncestor(canvas).TransformBounds(new Rect(value.RenderSize));
                    Require(labelBounds.Left >= 0 && labelBounds.Right <= canvas.ActualWidth && labelBounds.Top >= 0 && labelBounds.Bottom <= canvas.ActualHeight,
                        "A quota percentage leaves its circle at 200% fonts: " + name);
                }
                foreach (string period in new[] { "Primary", "Secondary" })
                {
                    TextBlock name = (TextBlock)fixture.Window.FindName("CompactAccount1" + period + "TimeName");
                    TextBlock value = (TextBlock)fixture.Window.FindName("CompactAccount1" + period + "TimeValue");
                    Rect nameBounds = name.TransformToAncestor(fixture.Root).TransformBounds(new Rect(name.RenderSize));
                    Rect valueBounds = value.TransformToAncestor(fixture.Root).TransformBounds(new Rect(value.RenderSize));
                    Require(nameBounds.Right + 1 < valueBounds.Left, "Quota name overlaps its countdown at 200% fonts: " + period);
                }
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "widget-quota-100-200.png"));
            }
            foreach (string failure in failures.Distinct()) report("FAIL " + failure);
            Require(failures.Count == 0, "Account row/viewport regressions: " + failures.Count);
            report("PASS missing-quota row alignment, account subscription line and complete dashboards without scrolling at 100-200% fonts");
        }

        private static T Ancestor<T>(FrameworkElement element) where T : FrameworkElement
        { while (element != null && !(element is T)) element = element.Parent as FrameworkElement; return (T)element; }
        private static double GaugeFill(Window window, string name)
        {
            Grid fill = (Grid)window.FindName(name);
            Require(fill.ActualWidth > 0, name + " was not laid out.");
            return fill.ColumnDefinitions[0].ActualWidth / fill.ActualWidth;
        }
        private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int n = 0; n < VisualTreeHelper.GetChildrenCount(parent); n++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, n);
                if (child is T) yield return (T)child;
                foreach (T nested in Descendants<T>(child)) yield return nested;
            }
        }
        private static void RenderEditor(LayoutEditor editor, Action<Grid> check, string path, int width = 1220, int height = 860)
        {
            Grid content = (Grid)editor.Content; editor.Content = null;
            content.Resources.MergedDictionaries.Add(editor.Resources);
            content.Background = editor.Background; content.SetValue(Control.ForegroundProperty, editor.Foreground);
            content.SetValue(Control.FontFamilyProperty, editor.FontFamily); content.SetValue(Control.FontSizeProperty, editor.FontSize);
            try
            {
                using (HwndSource surface = Surface(width, height))
                {
                    surface.RootVisual = content; content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
                    content.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Render, new Action(delegate { })); content.UpdateLayout();
                    check(content); content.UpdateLayout();
                    if (path != null) Capture(content, width, height, path);
                    surface.RootVisual = null;
                }
            }
            finally { content.Resources.MergedDictionaries.Remove(editor.Resources); editor.Content = content; }
        }
        private static void CheckAdornerAlignment(Grid root)
        {
            foreach (LayoutCardAdorner adorner in Descendants<LayoutCardAdorner>(root).Where(item => item.IsVisible))
            {
                Rect actual = adorner.TransformToAncestor(root).TransformBounds(new Rect(adorner.RenderSize));
                FrameworkElement card = (FrameworkElement)adorner.AdornedElement;
                Rect expected = card.TransformToAncestor(root).TransformBounds(new Rect(card.RenderSize));
                Require(Math.Abs(actual.X - expected.X) < 2 && Math.Abs(actual.Y - expected.Y) < 2 && Math.Abs(actual.Width - expected.Width) < 2 && Math.Abs(actual.Height - expected.Height) < 2,
                    "Editing handles do not match their actual card bounds: " + card.Name + " " + actual + " / " + expected);
            }
        }
        private static HwndSource Surface(int width, int height)
        {
            HwndSourceParameters parameters = new HwndSourceParameters("CodexUsageMeter.LayoutTest");
            parameters.WindowStyle = unchecked((int)0x80000000); parameters.ExtendedWindowStyle = 0x08000080;
            parameters.Width = width; parameters.Height = height;
            return new HwndSource(parameters);
        }
        private static void Capture(Visual visual, int width, int height, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream output = File.Create(path)) encoder.Save(output);
        }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        private static void VerifyVerticalShrink(Action<string> report)
        {
            using (Fixture fixture = new Fixture())
            foreach (bool compact in new[] { false, true })
            foreach (int width in new[] { 320, 460, 900 })
            foreach (double font in new[] { 1.0, 2.0 })
            foreach (int placement in new[] { 0, 1, 2 })
            {
                LayoutSettings settings = LayoutSettings.Defaults();
                settings.Mode(compact).UseSingleAccount(1, true);
                fixture.FontScale(font); fixture.Layout(settings, compact); fixture.Render(width, 820);
                DashboardLayoutView view = (DashboardLayoutView)typeof(DashboardController).GetField("_layoutView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(fixture.Controller);
                LayoutTile[] tiles = view.Tiles(compact).Where(t => t.Card.IsVisible).ToArray();
                if (placement != 0)
                {
                    foreach (LayoutTile tile in tiles) tile.Settings.ItemLayouts = CardContentLayout.Capture(tile);
                    if (placement == 2)
                        foreach (LayoutTile tile in tiles) tile.Settings.ItemLayouts.RemoveAll(i => i.Id == "header");
                    fixture.Layout(settings, compact); fixture.Render(width, 820);
                }
                string original = CanonicalJson(settings.ToJson());
                var before = tiles.ToDictionary(t => t, t => t.ContentItems().Where(i => i.Id == "header" && i.Element.IsVisible)
                    .ToDictionary(i => i.Id, i => i.Element.TransformToAncestor(t.Card).TransformBounds(new Rect(i.Element.RenderSize))));
                var headerControls = tiles.ToDictionary(t => t, t => Descendants<FrameworkElement>(t.Header)
                    .Where(e => e.IsVisible && (e is TextBlock || e is Button)).ToDictionary(e => e,
                        e => e.TransformToAncestor(t.Card).TransformBounds(new Rect(e.RenderSize))));
                var requiredBody = tiles.ToDictionary(t => t, t => Descendants<FrameworkElement>(t.Content)
                    .Where(e => e.IsVisible && !String.IsNullOrEmpty(e.Name) && (e is Button || e is TextBlock)).ToArray());
                foreach (int height in new[] { 620, 480, 320, 820 })
                {
                    fixture.Render(width, height);
                    CardPanelScrollViewer outer = Descendants<CardPanelScrollViewer>(fixture.Root).Single(s => s.IsVisible);
                    if (!compact && width == 900 && font == 2 && height == 320)
                        Require(outer.ScrollableHeight > 0 && outer.ComputedVerticalScrollBarVisibility == Visibility.Visible,
                            "extreme height did not expose a visible outer scrollbar");
                    if (height == 820)
                        Require(outer.ScrollableHeight < .1, "restored height retained emergency overflow");
                    foreach (LayoutTile tile in tiles)
                    foreach (LayoutContentItem item in tile.ContentItems().Where(i => i.Id == "header" && i.Element.IsVisible))
                    {
                        Rect expected = before[tile][item.Id];
                        Rect actual = item.Element.TransformToAncestor(tile.Card).TransformBounds(new Rect(item.Element.RenderSize));
                        Require(Math.Abs(expected.X - actual.X) < .1 && Math.Abs(expected.Width - actual.Width) < .1,
                            "vertical shrink changed header horizontal bounds: " + tile.Settings.Id + "/" + item.Id + " width=" + width + " height=" + height + " font=" + font + " placement=" + placement + " expected=" + expected + " actual=" + actual);
                    }
                    foreach (LayoutTile tile in tiles)
                    {
                        foreach (var entry in headerControls[tile])
                        {
                            entry.Key.BringIntoView(); fixture.Root.UpdateLayout();
                            Rect actual = entry.Key.TransformToAncestor(tile.Card).TransformBounds(new Rect(entry.Key.RenderSize));
                            Require(Math.Abs(actual.X - entry.Value.X) < .1 && Math.Abs(actual.Width - entry.Value.Width) < .1,
                                "header descendant changed horizontal position/size: " + entry.Key.Name +
                                " mode=" + compact + " width=" + width + " height=" + height + " font=" + font + " placement=" + placement + " expected=" + entry.Value + " actual=" + actual);
                            if (entry.Key is Button) CheckVisibleHit(fixture, tile, entry.Key);
                        }
                        foreach (FrameworkElement control in requiredBody[tile])
                        {
                            Require(control.IsVisible, "essential control unexpectedly hidden: " + control.Name);
                            control.BringIntoView(); fixture.Root.UpdateLayout();
                            Rect actual = control.TransformToAncestor(tile.Card).TransformBounds(new Rect(control.RenderSize));
                            Require(new[] { actual.X, actual.Y, actual.Width, actual.Height }.All(v => !Double.IsNaN(v) && !Double.IsInfinity(v)) &&
                                actual.Width > 0 && actual.Height > 0, "essential control has invalid bounds: " + control.Name);
                            Require(actual.Top >= -1 && actual.Bottom <= tile.Card.ActualHeight + 1,
                                "body essential text/control escapes card: " + control.Name);
                            Rect visibleBounds = control.TransformToAncestor(outer).TransformBounds(new Rect(control.RenderSize));
                            Require(visibleBounds.Left >= -1 && visibleBounds.Right <= outer.ActualWidth + 1 &&
                                visibleBounds.Top >= -1 && visibleBounds.Bottom <= outer.ActualHeight + 1,
                                "essential control remains outside the scroll viewport: " + control.Name);
                            if (control is Button) CheckVisibleHit(fixture, tile, control);
                        }
                    }
                    Require(CanonicalJson(settings.ToJson()) == original, "vertical shrink mutated saved placements mode=" + compact +
                        " width=" + width + " font=" + font + " placement=" + placement + " height=" + height +
                        " before=" + original + " after=" + settings.ToJson());
                }
            }
            report("PASS vertical shrink and emergency outer-scroll accessibility, account/PC, both modes, 320/460/900 widths, 820/620/480/320/820 heights, 100/200% fonts, automatic/full/partial placements, no mutation");
        }

        private static void VerifySavedLowHeader(Action<string> report)
        {
            using (Fixture fixture = new Fixture())
            {
                LayoutSettings settings = LayoutSettings.Defaults();
                settings.Widget.UseSingleAccount(1, true);
                fixture.FontScale(2); fixture.Layout(settings, true); fixture.Render(460, 820);
                DashboardLayoutView view = (DashboardLayoutView)typeof(DashboardController).GetField("_layoutView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(fixture.Controller);
                LayoutTile tile = view.Tiles(true).Single(t => t.Settings.Id == "account1");
                tile.Settings.ItemLayouts = CardContentLayout.Capture(tile);
                LayoutItemSettings header = tile.Settings.ItemLayouts.Single(i => i.Id == "header");
                header.Y = .8; header.Height = .02;
                string original = CanonicalJson(settings.ToJson());
                fixture.Layout(settings, true);
                Button[] buttons = Descendants<Button>(tile.Header).Where(b => b.Visibility == Visibility.Visible).ToArray();
                foreach (int height in new[] { 820, 480, 420, 400, 390, 380, 370, 360, 320, 820 })
                {
                    fixture.Render(460, height);
                    foreach (Button button in buttons)
                    {
                        button.BringIntoView(); fixture.Root.UpdateLayout();
                        Rect bounds = button.TransformToAncestor(tile.Card).TransformBounds(new Rect(button.RenderSize));
                        Require(new[] { bounds.X, bounds.Y, bounds.Width, bounds.Height }.All(v => !Double.IsNaN(v) && !Double.IsInfinity(v)) &&
                            bounds.Width > 0 && bounds.Height > 0, "saved low header has invalid button bounds");
                        CheckVisibleHit(fixture, tile, button);
                    }
                    Require(CanonicalJson(settings.ToJson()) == original, "saved low header coordinates mutated");
                }
                header.Y = .98;
                tile.Settings.SetItemVisible("header", false);
                fixture.Layout(settings, true); fixture.Render(460, 820);
                CardPanelScrollViewer outer = Descendants<CardPanelScrollViewer>(fixture.Root).Single(s => s.IsVisible);
                Require(tile.Header.Visibility == Visibility.Collapsed && outer.ScrollableHeight < .1,
                    "hidden saved header retained its cached minimum height");
                tile.Settings.SetItemVisible("header", true);
                fixture.Layout(settings, true); fixture.Render(460, 820);
                Require(tile.Header.Visibility == Visibility.Visible && outer.ScrollableHeight > 0,
                    "restored saved header lost its intrinsic minimum height");
                foreach (Button button in buttons)
                {
                    button.BringIntoView(); fixture.Root.UpdateLayout();
                    CheckVisibleHit(fixture, tile, button);
                }
            }
            report("PASS compact 460px/200% saved header Y=.8 Height=.02, 820-to-380 and boundary sweep, intrinsic button bounds and scrolled center hits, unchanged JSON");
        }

        // Cards span the widget power strip; a scrollbar takes width only while it is shown.
        private static void VerifyCardEdges(Action<string> report)
        {
            using (Fixture fixture = new Fixture())
            {
                Func<FrameworkElement, Rect> bounds = element => element.TransformToAncestor(fixture.Root).TransformBounds(new Rect(element.RenderSize));
                Func<double, double, bool> near = (actual, expected) => Math.Abs(actual - expected) < .5;
                FrameworkElement compactOff = (FrameworkElement)fixture.Window.FindName("CompactScreenOffButton"), compactSleep = (FrameworkElement)fixture.Window.FindName("CompactSleepButton");
                FrameworkElement off = (FrameworkElement)fixture.Window.FindName("ScreenOffButton");
                foreach (double font in new[] { 1.0, 1.5, 2.0 })
                {
                    fixture.FontScale(font);
                    foreach (int[] size in new[] { new[] { 460, 780 }, new[] { 320, 480 }, new[] { 460, 320 }, new[] { 320, 320 }, new[] { 460, 780 } })
                    {
                        fixture.Layout(LayoutSettings.Defaults(), true); fixture.Render(size[0], size[1]);
                        CardPanelScrollViewer outer = Descendants<CardPanelScrollViewer>(fixture.Root).Single(viewer => viewer.IsVisible);
                        Rect strip = Rect.Union(bounds(compactOff), bounds(compactSleep));
                        Rect[] cards = Descendants<CardLayoutPanel>(fixture.Root).Single(panel => panel.IsVisible).Tiles
                            .Where(tile => tile.Card.IsVisible).Select(tile => bounds(tile.Card)).ToArray();
                        bool scrolling = outer.ComputedVerticalScrollBarVisibility == Visibility.Visible;
                        double scrollbar = outer.ActualWidth - outer.ViewportWidth;
                        string where = size[0] + "x" + size[1] + " font=" + font + " strip=" + strip + " scrollbar=" + scrollbar + " cards=" + String.Join(" ", cards.Select(card => card.Left.ToString("0.##") + "-" + card.Right.ToString("0.##")));
                        Require(near(strip.Left, size[0] - strip.Right), "widget power strip margins are unequal: " + where);
                        if (size[1] != 320 || size[0] == 460)
                            Require(scrolling == (size[1] == 320), "widget outer scrollbar state is wrong: " + where);
                        Require(cards.Length == 3 && cards.All(card => near(card.Left, strip.Left) &&
                            near(card.Right, strip.Right - (scrolling ? scrollbar : 0))), "widget cards do not span the power strip width: " + where);
                        if (scrolling)
                        {
                            Require(scrollbar > 1 && outer.ScrollableHeight > 0, "widget overflow is not scrollable: " + where);
                            outer.ScrollToEnd(); fixture.Root.UpdateLayout();
                            double bottom = Descendants<CardLayoutPanel>(fixture.Root).Single(panel => panel.IsVisible).Tiles
                                .Where(tile => tile.Card.IsVisible).Max(tile => bounds(tile.Card).Bottom);
                            Require(outer.VerticalOffset > 0 && bottom <= bounds(outer).Bottom + .5, "scrolling did not reach the last widget card: " + where);
                            outer.ScrollToHome();
                        }
                        else Require(near(scrollbar, 0), "a hidden scrollbar still takes card width: " + where);
                    }
                    foreach (int[] size in new[] { new[] { 1280, 820 }, new[] { 900, 620 } })
                    {
                        fixture.Layout(LayoutSettings.Defaults(), false); fixture.Render(size[0], size[1]);
                        Rect[] cards = Descendants<CardLayoutPanel>(fixture.Root).Single(panel => panel.IsVisible).Tiles
                            .Where(tile => tile.Card.IsVisible).Select(tile => bounds(tile.Card)).ToArray();
                        double left = cards.Min(card => card.Left), gap = bounds(off).Left - cards.Max(card => card.Right);
                        Require(near(gap, left), "full-mode cards leave a gutter before the power column: " + size[0] + "x" + size[1] + " font=" + font + " left=" + left + " gap=" + gap);
                    }
                }
            }
            report("PASS card edges: widget cards span the power strip with equal margins at 320/460 widths and 100-200% fonts, overflow scrolls with the scrollbar taking width only while shown, full-mode cards keep the outer margin before the power column");
        }

        // The widget window on its side: same controls and texts as the upright widget, nothing moved for anyone who never turns it on.
        internal static void VerifyLandscape(Action<string> report, string previewDirectory)
        {
            using (Fixture fixture = new Fixture())
            {
                DashboardLayoutView view = View(fixture);
                FrameworkElement compact = (FrameworkElement)fixture.Window.FindName("CompactLayout");
                FrameworkElement off = (FrameworkElement)fixture.Window.FindName("CompactScreenOffButton"), sleep = (FrameworkElement)fixture.Window.FindName("CompactSleepButton");
                Func<double, double, bool> near = (actual, expected) => Math.Abs(actual - expected) < .6;
                // Lines choose their wording by room, so a named text is the same text whatever it says. The orientation button names the other view.
                Func<string> content = () => String.Join("|", Descendants<FrameworkElement>(compact).Where(item => item.IsVisible && (item is TextBlock || item is Button))
                    .Select(item => item.Name != "" ? item.Name : item is TextBlock ? ((TextBlock)item).Text.Replace("세로", "가로") : "button").OrderBy(name => name, StringComparer.Ordinal));
                Func<string> places = () => String.Join("|", Descendants<FrameworkElement>(compact).Where(item => item.IsVisible)
                    .Select(item => { Rect bounds = Drawn(item, fixture.Root); return item.GetType().Name + item.Name + String.Join(",", new[] { bounds.X, bounds.Y, bounds.Width, bounds.Height }.Select(value => value.ToString("0.##"))); }));
                DashboardController.RenderCompactSystem(fixture.Window, PcReadings());
                fixture.Accounts[1].LastSnapshot.Primary.RemainingPercent = 62; fixture.Accounts[1].LastSnapshot.Primary.UsedPercent = 38;
                TextStates[2].Apply(fixture);
                int[] order = { 2, 3, 1, 4 };
                foreach (AccountState account in fixture.Accounts) { account.Position = AccountOrder.Position(order, account.Number); account.Label = "계정 " + account.Position; }
                var layouts = new Dictionary<string, Func<LayoutSettings>> { { "automatic", LayoutSettings.Defaults }, { "initial", LayoutSettings.Initial }, { "user", UserWidgetLayout } };
                foreach (string layout in layouts.Keys)
                    foreach (double font in new[] { 1.0, 1.5, 2.0 })
                        for (int page = 0; page < 2; page++)
                        {
                            LayoutSettings settings = layouts[layout]();
                            // Columns and spans of the upright widget must not reach the sideways one.
                            settings.Widget.Columns = layout == "automatic" ? 2 : 1; settings.Widget.Card("pc").Span = settings.Widget.Columns;
                            string saved = settings.ToJson();
                            fixture.FontScale(font); fixture.Layout(settings, true); fixture.Page(page); fixture.Render(476, 1032); Pump();
                            string uprightContent = content(), uprightPlaces = places();
                            Dictionary<TextBlock, double> upright = view.Tiles(true).Where(tile => tile.Card.IsVisible).SelectMany(tile => Descendants<TextBlock>(tile.Card))
                                .Where(text => text.IsVisible && text.ActualWidth > 0).ToDictionary(text => text, text => DrawnFont(text, fixture.Root).Height);
                            if (previewDirectory != null && layout == "user" && font == 1.5 && page == 0) fixture.Capture(Path.Combine(previewDirectory, "current-476x1032.png"));
                            view.SetLandscape(true);
                            foreach (int[] size in new[] { new[] { 1920, 1032 }, new[] { 1920, 420 }, new[] { 2560, 1392 }, new[] { 1032, 476 }, new[] { 900, 320 } })
                            {
                                fixture.Render(size[0], size[1]); Pump();
                                string where = layout + " page " + (page + 1) + " " + size[0] + "x" + size[1] + " font=" + font;
                                if (previewDirectory != null && layout == "user" && font == 1.5) fixture.Capture(Path.Combine(previewDirectory, "landscape-" + size[0] + "x" + size[1] + (page == 0 ? "" : "-page2") + ".png"));
                                Require(content() == uprightContent, "the sideways widget shows other controls or texts than the upright one: " + where + "\n" + uprightContent + "\n" + content());
                                LayoutTile[] tiles = view.Tiles(true).Where(tile => tile.Card.IsVisible).ToArray();
                                Rect[] cards = tiles.Select(tile => Drawn(tile.Card, fixture.Root)).ToArray();
                                Rect offBounds = Drawn(off, fixture.Root), sleepBounds = Drawn(sleep, fixture.Root), all = cards.Aggregate(Rect.Union);
                                string drawn = where + " cards=" + String.Join(" / ", cards) + " power=" + offBounds + " / " + sleepBounds;
                                Require(!Descendants<CardPanelScrollViewer>(compact).Single().ComputedVerticalScrollBarVisibility.Equals(Visibility.Visible), "the sideways widget scrolls: " + drawn);
                                Require(near(all.Left, 10) && near(all.Top, 60) && near(all.Right + 10, offBounds.Left) && near(all.Bottom, size[1] - 42), "sideways cards do not fill the area beside the power column: " + drawn);
                                Require(near(offBounds.Top, all.Top) && near(sleepBounds.Bottom, all.Bottom) && near(sleepBounds.Top, offBounds.Bottom + 8) && near(offBounds.Right, size[0] - 10) &&
                                    near(offBounds.Width, sleepBounds.Width) && near(offBounds.Height, sleepBounds.Height) && offBounds.Width > 100 && offBounds.Height > 80, "the sideways power column is misplaced: " + drawn);
                                for (int a = 0; a < cards.Length; a++)
                                    for (int b = a + 1; b < cards.Length; b++)
                                    {
                                        Rect overlap = Rect.Intersect(cards[a], cards[b]);
                                        Require(overlap.IsEmpty || overlap.Width < .6 || overlap.Height < .6, "sideways cards overlap: " + drawn);
                                    }
                                foreach (LayoutTile tile in tiles)
                                    foreach (TextBlock text in Descendants<TextBlock>(tile.Card).Where(item => item.IsVisible && item.ActualWidth > 0))
                                    {
                                        Rect card = Drawn(tile.Card, fixture.Root), bounds = Drawn(text, fixture.Root);
                                        card.Inflate(.6, .6);
                                        Require(card.Contains(bounds), "sideways text leaves its card: " + where + " " + tile.Settings.Id + " " + text.Name + " '" + text.Text + "' " + bounds + " / " + card);
                                        double height = DrawnFont(text, fixture.Root).Height;
                                        // At the default strip and on a whole monitor nothing is harder to read than in the upright widget.
                                        if (size[0] >= 1920) Require(height >= upright[text] - .05, "sideways text is smaller than upright: " + where + " " + tile.Settings.Id + " " + text.Name + " '" + text.Text + "' " + height + " < " + upright[text]);
                                    }
                                // Stretched cards must not blow up the lines whose saved boxes are shares of the card height.
                                if (layout == "user" && font == 1.5)
                                    foreach (LayoutTile tile in tiles.Where(tile => tile.Settings.Id != "pc"))
                                    {
                                        List<TextBlock> lines = tile.ContentItems().Where(item => item.Line).Select(item => (TextBlock)item.Element).ToList();
                                        TextBlock title = Descendants<TextBlock>(tile.Header).First(text => text.Name.EndsWith("TitleText"));
                                        foreach (TextBlock line in lines)
                                        {
                                            double share = DrawnFont(line, fixture.Root).Height / DrawnFont(title, fixture.Root).Height, expected = upright[line] / upright[title];
                                            Require(share < expected * 1.02 && share > expected * .98, "a sideways line lost its size beside the title: " + where + " " + line.Name + " " + share + " / " + expected);
                                        }
                                    }
                                foreach (Button button in Descendants<Button>(compact).Where(item => item.IsVisible && item.IsEnabled))
                                {
                                    Point center = button.TransformToAncestor(fixture.Root).Transform(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                                    DependencyObject hit = fixture.Root.InputHitTest(center) as DependencyObject;
                                    while (hit != null && hit != button) hit = VisualTreeHelper.GetParent(hit);
                                    Require(hit == button, "sideways button cannot be clicked: " + where + " " + button.Name);
                                }
                            }
                            view.SetLandscape(false); fixture.Render(476, 1032); Pump();
                            Require(places() == uprightPlaces, "turning the widget back upright did not restore its layout: " + layout + " font=" + font);
                            Require(settings.ToJson() == saved, "the sideways widget rewrote the saved layout: " + layout);
                        }
                report("PASS sideways widget: same controls and texts as the upright widget, cards fill 900x320 to 2560x1392 beside the power column without overlap, clipping or scrolling at 100-200% text, text no smaller than upright from 1920 wide, upright layout and saved settings unchanged");

                fixture.FontScale(1.5);
                LayoutSettings edited = UserWidgetLayout();
                fixture.Layout(edited, true); view.SetLandscape(true); fixture.Render(1920, 420);
                LayoutEditor editor = fixture.Editor(edited, true, state => { }, state => { });
                RenderEditor(editor, root => {
                    Require(Descendants<TextBlock>(root).Any(text => text.Name == "LayoutLandscapeNote") && !Descendants<TextBlock>(root).Any(text => text.Text == "열 수" || text.Text == "폭"),
                        "the editor offers column or width controls the sideways widget ignores");
                    editor.ResizeCard("pc", 3, 2);
                    Require(editor.Draft.Widget.Columns == 1 && editor.Draft.Widget.Card("pc").Span == 1 && editor.Draft.Widget.Card("pc").Size == 2,
                        "dragging a sideways card changed the upright widget's columns or card width");
                    editor.ResizeCard("pc", 1, 0); root.UpdateLayout(); CheckAdornerAlignment(root);
                }, previewDirectory == null ? null : Path.Combine(previewDirectory, "landscape-editor.png"));
                editor.Close();
                LayoutSettings wide = UserWidgetLayout();
                wide.Widget.Columns = 2; wide.Widget.Card("pc").Span = 2;
                fixture.Layout(wide, true); fixture.Render(1920, 420);
                editor = fixture.Editor(wide, true, state => { }, state => { });
                RenderEditor(editor, root => {
                    Func<bool> kept = () => editor.Draft.Widget.Columns == 2 && editor.Draft.Widget.Card("pc").Span == 2 && editor.Draft.Widget.Card("account2").Span == 1;
                    editor.CenterSelectedAccount();
                    Require(kept() && !editor.Draft.Widget.Card("account3").Visible, "centering one account sideways changed the upright widget's columns or card widths");
                    editor.RequestDefaultLayout(); editor.RequestDefaultLayout();
                    Require(kept() && editor.Draft.Widget.Card("account4").Visible, "resetting sideways changed the upright widget's columns or card widths");
                }, null);
                editor.Close();
                fixture.Layout(edited, true);
                report("PASS sideways widget: the editor keeps upright columns and card widths");
            }
            VerifyOrientationButton(report, previewDirectory);
            VerifyLandscapeSwitch(report);
        }

        // The switch sits beside 전체 in the widget's title bar, looks like it and names the view it leads to.
        private static void VerifyOrientationButton(Action<string> report, string previewDirectory)
        {
            using (Fixture fixture = new Fixture())
            {
                DashboardLayoutView view = View(fixture);
                Button turn = (Button)fixture.Window.FindName("WidgetOrientationButton"), full = (Button)fixture.Window.FindName("ExpandedModeButton"), update = (Button)fixture.Window.FindName("CompactUpdateAvailableButton");
                FrameworkElement bar = (FrameworkElement)fixture.Window.FindName("CompactTitleBar"), title = (FrameworkElement)fixture.Window.FindName("CompactTitle");
                Require(fixture.Window.FindName("WidgetLandscapeCheckBox") == null, "the settings window still has a landscape switch");
                foreach (double font in new[] { 1.0, 1.5, 2.0 })
                    foreach (bool landscape in new[] { false, true })
                        foreach (bool newer in new[] { false, true })
                            foreach (int width in landscape ? new[] { 1920, 900, 476, 320 } : new[] { 476, 400, 320 })
                            {
                                fixture.FontScale(font); fixture.Layout(UserWidgetLayout(), true); view.SetLandscape(landscape);
                                update.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
                                fixture.Render(width, landscape ? 420 : 1032); Pump();
                                string where = width + " font=" + font + (landscape ? " sideways" : " upright") + (newer ? " with an update" : "");
                                Require((string)turn.Content == (landscape ? "세로" : "가로") && (string)turn.ToolTip == "위젯을 " + turn.Content + " 배치로 전환", "the orientation button does not name the other view: " + where);
                                TextBlock label = Descendants<TextBlock>(turn).Single(), other = Descendants<TextBlock>(full).Single();
                                Require(turn.Style == full.Style && turn.Padding == full.Padding && turn.Background == full.Background && Math.Abs(turn.ActualHeight - full.ActualHeight) < .01 &&
                                    label.FontSize == other.FontSize && label.FontWeight == other.FontWeight, "the orientation button looks unlike the full/widget button: " + where);
                                Button[] buttons = Descendants<Button>(bar).Where(item => item.IsVisible).ToArray();
                                Require(buttons.Length == (newer ? 9 : 8), "title buttons are missing: " + where);
                                Rect inside = Drawn(bar, fixture.Root), name = Drawn(title, fixture.Root), last = name;
                                inside.Inflate(-12.9, 0);
                                string drawn = where + " title=" + name + " buttons=" + String.Join(" / ", buttons.Select(item => Drawn(item, fixture.Root)));
                                Require(inside.Contains(name) && name.Width > Math.Min(title.DesiredSize.Width - 9, 71), "the title is cut or squeezed away: " + drawn);
                                foreach (Button button in buttons)
                                {
                                    Rect bounds = Drawn(button, fixture.Root), text = Drawn(Descendants<TextBlock>(button).First(), fixture.Root);
                                    Require(inside.Contains(bounds) && bounds.Left > last.Right && ((button != turn && button != full) || bounds.Contains(text)), "title bar parts overlap or are cut: " + drawn);
                                    Require(bounds.Width >= 15, "a title button is too small to hit: " + drawn);
                                    Point center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                                    DependencyObject hit = fixture.Root.InputHitTest(center) as DependencyObject;
                                    while (hit != null && hit != button) hit = VisualTreeHelper.GetParent(hit);
                                    Require(hit == button, "a title button cannot be clicked: " + button.Name + " " + drawn);
                                    last = bounds;
                                }
                                // From the default widget width on, nothing in the bar is scaled down for the extra button.
                                if (width >= 476 && font <= 1.5) Require(Math.Abs(Drawn(turn, fixture.Root).Height - turn.ActualHeight) < .01, "title buttons are scaled down in a normal window: " + drawn);
                                if (previewDirectory != null && !newer && !landscape && font <= 1.5) fixture.Capture(Path.Combine(previewDirectory, "title-" + width + "-" + font * 100 + ".png"));
                                if (previewDirectory != null && newer && width == 320) fixture.Capture(Path.Combine(previewDirectory, "title-update-320-" + font * 100 + (landscape ? "-sideways" : "") + ".png"));
                            }
                fixture.Layout(LayoutSettings.Defaults(), false); fixture.Render(1280, 820);
                Require(!turn.IsVisible, "the full window offers a widget orientation");
            }
            report("PASS orientation button: beside the full/widget button in the same look, names the other view, title and every button apart and clickable at 320-1920 widths, 100-200% text, with and without an update; absent from the full window and the settings");
        }

        private static void VerifyLandscapeSwitch(Action<string> report)
        {
            IntPtr currentUser = new IntPtr(unchecked((int)0x80000001));
            string path = "Software\\CodexUsageMeter-LandscapeTests-" + Guid.NewGuid().ToString("N");
            using (Fixture fixture = new Fixture())
            {
                Window window = fixture.Window;
                DashboardLayoutView view = View(fixture);
                new WindowInteropHelper(window).EnsureHandle();
                fixture.Layout(LayoutSettings.Defaults(), true);
                fixture.Set("_displayModeInitialized", true);
                fixture.Set("_compactBounds", (Rect?)new Rect(60, 40, 476, 700));
                window.Left = 60; window.Top = 40; window.Width = 476; window.Height = 700; window.UpdateLayout();
                Func<Rect> place = () => new Rect(window.Left, window.Top, window.Width, window.Height);
                Rect upright = place(), area = (Rect)fixture.Call("CurrentWorkArea");
                try
                {
                    using (Microsoft.Win32.RegistryKey empty = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path))
                    {
                        // The switch writes its setting, so it must not see this PC's own settings.
                        Require(RegOverridePredefKey(currentUser, empty.Handle.DangerousGetHandle()) == 0, "HKCU could not be mapped to an empty key");
                        try
                        {
                            Button turn = (Button)window.FindName("WidgetOrientationButton");
                            Require(!UserSettings.LoadWidgetLandscape() && !UserSettings.LoadWindowBounds(true, true).HasValue && (string)turn.Content == "가로", "a meter without the setting starts sideways");
                            fixture.Call("SetWidgetLandscape", true);
                            Rect sideways = place();
                            using (Microsoft.Win32.RegistryKey saved = empty.OpenSubKey("Software\\CodexUsageMeter"))
                                Require((string)turn.Content == "세로" && saved.GetValueNames().SequenceEqual(new[] { "WidgetLandscape" }), "the switch touched other settings: " + String.Join(", ", saved.GetValueNames()));
                            Require(view.Landscape && UserSettings.LoadWidgetLandscape() && sideways == new Rect(area.Left, area.Top, Math.Min(1920, area.Width), Math.Min(420, area.Height)),
                                "switching on did not open a wide strip on the meter's monitor: " + sideways + " / " + area);
                            window.Width = 900; window.Height = 330; window.UpdateLayout();
                            fixture.Call("SetWidgetLandscape", false);
                            Require(!view.Landscape && !UserSettings.LoadWidgetLandscape() && place() == upright, "switching off did not bring back the upright window: " + place() + " / " + upright);
                            fixture.Call("SetWidgetLandscape", true);
                            Require(place().Size == new Size(900, 330), "the sideways window lost its own size: " + place());
                            fixture.Call("SetWidgetLandscape", false);
                            UserSettings.SaveWindowBounds(true, new Rect(1, 2, 476, 1032)); UserSettings.SaveWindowBounds(true, new Rect(3, 4, 1920, 420), true); UserSettings.SaveWindowBounds(false, new Rect(5, 6, 1280, 820), true);
                            Require(UserSettings.LoadWindowBounds(true) == new Rect(1, 2, 476, 1032) && UserSettings.LoadWindowBounds(true, true) == new Rect(3, 4, 1920, 420) &&
                                UserSettings.LoadWindowBounds(false) == new Rect(5, 6, 1280, 820), "upright, sideways and full window bounds are not stored apart");
                        }
                        finally { RegOverridePredefKey(currentUser, IntPtr.Zero); }
                    }
                }
                finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(path, false); }
                window.Close();
            }
            report("PASS sideways widget switch: off without a setting, opens on the meter's monitor, each orientation keeps its own window size and place, and switching off restores the upright window");
        }

        // JavaScriptSerializer follows reflection property order, which .NET does not guarantee between runs.
        internal static string CanonicalJson(string json)
        {
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            return serializer.Serialize(SortJson(serializer.DeserializeObject(json)));
        }

        private static object SortJson(object value)
        {
            var dictionary = value as Dictionary<string, object>;
            if (dictionary != null)
            {
                var sorted = new SortedDictionary<string, object>(StringComparer.Ordinal);
                foreach (var entry in dictionary) sorted.Add(entry.Key, SortJson(entry.Value));
                return sorted;
            }
            var array = value as object[];
            return array == null ? value : array.Select(SortJson).ToArray();
        }

        private static void CheckVisibleHit(Fixture fixture, LayoutTile tile, FrameworkElement element)
        {
            Rect bounds = element.TransformToAncestor(tile.Card).TransformBounds(new Rect(element.RenderSize));
            Require(bounds.Left >= -1 && bounds.Right <= tile.Card.ActualWidth + 1 &&
                bounds.Top >= -1 && bounds.Bottom <= tile.Card.ActualHeight + 1, "control is clipped: " + element.Name);
            Point point = element.TransformToAncestor(fixture.Root).Transform(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
            Require(point.X >= 0 && point.Y >= 0 && point.X <= fixture.Root.ActualWidth && point.Y <= fixture.Root.ActualHeight,
                "control is outside the visible root: " + element.Name);
            DependencyObject hit = fixture.Root.InputHitTest(point) as DependencyObject;
            string path = "";
            for (DependencyObject node = hit; node != null; node = VisualTreeHelper.GetParent(node))
                path += node.GetType().Name + ":" + (node is FrameworkElement ? ((FrameworkElement)node).Name : "") + "/";
            while (hit != null && hit != element) hit = VisualTreeHelper.GetParent(hit);
            Require(hit == element, "visible control is not hit-test reachable: " + element.Name + " card=" + tile.Card.RenderSize +
                " header=" + tile.Header.RenderSize + " bounds=" + bounds + " hit=" + path);
        }

        private static void VerifyPowerButtons(Action<string> report, string previewDirectory)
        {
            HoldToConfirm hold = new HoldToConfirm(PowerHoldButton.HoldMilliseconds);
            hold.Press(0);
            Require(!hold.Release(300) && hold.Phase == HoldPhase.Draining, "an early release committed the power action");
            hold.Press(337.5);
            Require(Math.Abs(hold.Progress - .25) < 1e-6, "a new press did not resume from the draining gauge");
            hold.Cancel(487.5); hold.Advance(650);
            Require(hold.Phase == HoldPhase.Idle && hold.Progress == 0 && !hold.Release(700), "leaving the button did not drain and cancel the press");
            hold.Press(1000); hold.Advance(1599.5);
            Require(hold.Phase == HoldPhase.Holding, "the gauge filled before the hold time");
            hold.Advance(1600); hold.Cancel(1650);
            Require(hold.Phase == HoldPhase.Armed, "a full gauge was not committed");
            Require(hold.Release(1700) && hold.Phase == HoldPhase.Fired && !hold.Release(1750), "a committed press did not run exactly once on release");

            using (Fixture fixture = new Fixture())
            {
                Func<string, Button> button = name => (Button)fixture.Window.FindName(name);
                Func<FrameworkElement, Rect> bounds = element => element.TransformToAncestor(fixture.Root).TransformBounds(new Rect(element.RenderSize));
                Func<double, double, bool> near = (actual, expected) => Math.Abs(actual - expected) < 1;
                Button off = button("ScreenOffButton"), sleep = button("SleepButton"), compactOff = button("CompactScreenOffButton"), compactSleep = button("CompactSleepButton");
                Action<FrameworkElement> reachable = element =>
                {
                    Point center = element.TransformToAncestor(fixture.Root).Transform(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
                    DependencyObject hit = fixture.Root.InputHitTest(center) as DependencyObject;
                    while (hit != null && hit != element) hit = VisualTreeHelper.GetParent(hit);
                    Require(hit == element, "power button is not hit-test reachable: " + element.Name);
                };

                fixture.Layout(LayoutSettings.Defaults(), false); fixture.Render(1280, 820);
                Rect offBounds = bounds(off), sleepBounds = bounds(sleep);
                Rect cards = bounds(Descendants<CardPanelScrollViewer>(fixture.Root).Single(viewer => viewer.IsVisible));
                Require(near(offBounds.Width, 250) && near(offBounds.Height, 341) && near(offBounds.Right, 1268) &&
                    near(sleepBounds.Top, offBounds.Bottom + 10) && near(sleepBounds.Bottom, 820 - 42 - 12) && cards.Right <= offBounds.Left - 11,
                    "full-mode power column does not match the approved 250-pixel column: " + offBounds + " / " + sleepBounds + " cards=" + cards);
                reachable(off); reachable(sleep);

                fixture.Layout(LayoutSettings.Defaults(), true); fixture.Render(476, 591);
                Rect compactBounds = bounds(compactOff), compactSleepBounds = bounds(compactSleep);
                Require(near(compactBounds.Width, 224) && near(compactBounds.Height, 124) && near(compactBounds.Bottom, 591 - 32 - 10) &&
                    near(compactSleepBounds.Left, compactBounds.Right + 8) && near(compactSleepBounds.Height, 124),
                    "widget power strip does not match the approved 224x124 buttons: " + compactBounds + " / " + compactSleepBounds);
                reachable(compactOff); reachable(compactSleep);

                foreach (bool compact in new[] { false, true })
                foreach (int[] size in new[] { new[] { 320, 480 }, new[] { 460, 320 }, new[] { 900, 500 } })
                {
                    fixture.Layout(LayoutSettings.Defaults(), compact); fixture.Render(size[0], size[1]);
                    foreach (Button power in compact ? new[] { compactOff, compactSleep } : new[] { off, sleep })
                    {
                        Rect rect = bounds(power);
                        Require(rect.Width >= 40 && rect.Height >= 40 && rect.Left >= 0 && rect.Top >= 0 && rect.Right <= size[0] && rect.Bottom <= size[1],
                            "power button collapsed or left the window at " + size[0] + "x" + size[1] + ": " + power.Name + " " + rect);
                        reachable(power);
                    }
                }

                fixture.Layout(LayoutSettings.Defaults(), false); fixture.Render(1280, 820);
                TextBlock label = (TextBlock)fixture.Window.FindName("ScreenOffLabel"), hint = (TextBlock)fixture.Window.FindName("ScreenOffHint");
                Border fill = (Border)off.Template.FindName("Fill", off);
                int runs = 0; double now = 0, idle = 0; bool physicallyDown = false;
                List<Action> later = new List<Action>();
                List<double> delays = new List<double>();
                PowerHoldButton controller = PowerHoldButton.ScreenOff(off, label, hint, true, () => runs++);
                controller.Now = () => now; controller.IsKeyDown = key => physicallyDown; controller.IdleTime = () => idle;
                controller.After = (delay, action) => { later.Add(action); delays.Add(delay.TotalMilliseconds); };
                // Drive the real event wiring: ButtonBase's pressed state, mouse/Space routed events and capture loss.
                MethodInfo setPressed = typeof(ButtonBase).GetMethod("SetIsPressed", BindingFlags.Instance | BindingFlags.NonPublic);
                Action<bool> pressed = value => setPressed.Invoke(off, new object[] { value });
                Action<RoutedEvent, int> mouse = (routed, time) => off.RaiseEvent(routed == Mouse.LostMouseCaptureEvent
                    ? new MouseEventArgs(Mouse.PrimaryDevice, time) { RoutedEvent = routed }
                    : new MouseButtonEventArgs(Mouse.PrimaryDevice, time, MouseButton.Left) { RoutedEvent = routed });
                Action<int> release = time => { mouse(UIElement.PreviewMouseLeftButtonUpEvent, time); pressed(false); mouse(Mouse.LostMouseCaptureEvent, time); };
                PresentationSource source = PresentationSource.FromVisual(off);
                Action<RoutedEvent, int> space = (routed, time) => off.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, time, Key.Space) { RoutedEvent = routed });

                mouse(UIElement.PreviewMouseLeftButtonDownEvent, 0); pressed(true); now = 300; controller.Tick(); fixture.Root.UpdateLayout();
                Require(fill.IsVisible && Math.Abs(fill.ActualHeight - (off.ActualHeight - 2) / 2) < 2 && hint.Text == "계속 누르세요",
                    "the gauge does not follow the press: fill=" + fill.ActualHeight + " button=" + off.ActualHeight);
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "power-holding.png"));
                release(300); now = 500; controller.Tick(); fixture.Root.UpdateLayout();
                Require(runs == 0 && later.Count == 0 && !fill.IsVisible && controller.Phase == HoldPhase.Idle, "an early release ran the power action or kept the gauge");

                now = 1000; mouse(UIElement.PreviewMouseLeftButtonDownEvent, 1000); pressed(true); now = 1700; controller.Tick();
                release(1550);
                Require(runs == 0 && later.Count == 0 && controller.Phase == HoldPhase.Draining, "a release before the gauge filled ran after a late timer tick");
                now = 1900; controller.Tick();

                now = 2000; mouse(UIElement.PreviewMouseLeftButtonDownEvent, 2000); pressed(true); now = 2650; controller.Tick();
                Require(controller.Phase == HoldPhase.Armed && hint.Text == "손을 떼면 꺼집니다", "a full gauge did not show it is committed");
                physicallyDown = true; pressed(false); mouse(Mouse.LostMouseCaptureEvent, 2650);
                Require(controller.Phase == HoldPhase.Armed && later.Count == 0, "a lost capture ran the action while the button was still held");
                physicallyDown = false; now = 2700; controller.Tick();
                Require(label.Text == "화면 끄는 중…" && hint.Text == "움직임이 멈추면 꺼집니다" && runs == 0 && later.Count == 1 && delays[0] == 1500, "the physical release did not schedule the committed action");
                release(2700);
                Require(later.Count == 1, "a second release scheduled the action again");
                idle = 400; later[0]();
                Require(runs == 0 && later.Count == 2 && delays[1] == 1100, "the screen turned off while the hand was still leaving the mouse");
                idle = 1499; later[1]();
                Require(runs == 0 && later.Count == 3 && delays[2] == 1, "the screen turned off before the input was quiet for 1.5 s");
                idle = 1500; later[2]();
                Require(later.Count == 3, "the screen-off action was scheduled again after it ran");
                later.Clear(); fixture.Root.UpdateLayout();
                Require(runs == 1 && label.Text == "화면 끄기" && hint.Text == "꾹 누르기" && !fill.IsVisible, "the power action did not run once and reset");

                now = 3500; space(Keyboard.PreviewKeyDownEvent, 3500); pressed(true); now = 4150; controller.Tick();
                mouse(UIElement.PreviewMouseLeftButtonUpEvent, 4150);
                Require(controller.Phase == HoldPhase.Armed && later.Count == 0, "a mouse release ended a Space press");
                space(Keyboard.PreviewKeyUpEvent, 4200);
                Require(later.Count == 1, "the Space release did not run the committed press");
                later[0]();
                Require(runs == 2 && later.Count == 1, "the Space press did not run exactly once");

                int sleeps = 0; later.Clear(); delays.Clear(); now = 5000; idle = 0;
                PowerHoldButton sleeper = PowerHoldButton.Sleep(sleep, (TextBlock)fixture.Window.FindName("SleepLabel"), (TextBlock)fixture.Window.FindName("SleepHint"), true, () => sleeps++);
                sleeper.Now = () => now; sleeper.IsKeyDown = key => false; sleeper.IdleTime = () => idle;
                sleeper.After = (delay, action) => { later.Add(action); delays.Add(delay.TotalMilliseconds); };
                sleeper.PressedChanged(true); now = 5650; sleeper.Tick(); sleeper.Released(5650);
                Require(delays.SequenceEqual(new[] { 600.0, 2000.0 }), "the sleep button no longer runs 0.6 s after the release");
                later[0](); later[1]();
                Require(sleeps == 1 && sleeper.Phase == HoldPhase.Idle, "the sleep button waited for quiet input or did not reset");
            }
            report("PASS power buttons: 0.6 s hold gauge through real pressed/mouse/Space/capture events, early release and leave cancel, release judged by its own timestamp, full gauge runs once after its own physical release, screen off waits for 1.5 s without input while sleep still runs after 0.6 s, 250x341 full-mode column, 224x124 widget strip, reachable in 320/460/900 windows");
        }

        private static void VerifyContentLayout(Action<string> report, string previewDirectory)
        {
            using (Fixture fixture = new Fixture())
            {
                foreach (bool compact in new[] { false, true })
                {
                    LayoutSettings settings = LayoutSettings.Defaults(); fixture.Layout(settings, compact); fixture.Render(1280, 820);
                    DashboardLayoutView layout = (DashboardLayoutView)typeof(DashboardController).GetField("_layoutView", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(fixture.Controller);
                    LayoutTile tile = layout.Tiles(compact).First(t => t.Settings.Id == "account1");
                    Rect card = tile.Bounds;
                    settings.Mode(compact).Card("account1").ItemLayouts = CardContentLayout.Capture(tile);
                    LayoutItemSettings weekly = settings.Mode(compact).Card("account1").ItemLayouts.Single(i => i.Id == "weekly");
                    weekly.X = 0.5; weekly.Y = 0.3; weekly.Width = 0.4; weekly.Height = 0.2;
                    fixture.Layout(settings, compact); fixture.Render(1280, 820);
                    LayoutContentItem element = tile.ContentItems().Single(i => i.Id == "weekly");
                    LayoutItemSettings shown = CardContentLayout.Position(tile, element);
                    Require(shown.X >= 0.499 && shown.X + shown.Width <= 0.901 && shown.Y >= 0.299 && shown.Y + shown.Height <= 0.501 && tile.Bounds == card,
                        "custom item did not stay in its own bounds without resizing the card: " + shown.X + "," + shown.Y + "," + shown.Width + "," + shown.Height +
                        " compact=" + compact + " element=" + element.Element.RenderSize + " transform=" + element.Element.RenderTransform.Value + " surface=" + tile.Surface.RenderSize + " content=" + tile.Content.RenderSize + " card=" + tile.Card.RenderSize);
                    fixture.FontScale(2); fixture.Render(900, 620);
                    shown = CardContentLayout.Position(tile, element);
                    Require(shown.X >= 0 && shown.Y >= 0 && shown.X + shown.Width <= 1.001 && shown.Y + shown.Height <= 1.001, "custom item escaped a narrow card");
                    LayoutTile pc = layout.Tiles(compact).Single(t => t.Settings.Id == "pc");
                    settings.Mode(compact).Card("pc").ItemLayouts = CardContentLayout.Capture(pc);
                    LayoutItemSettings cpu = settings.Mode(compact).Card("pc").ItemLayouts.Single(i => i.Id == "cpu");
                    cpu.X = 0.1; cpu.Y = 0.55; cpu.Width = 0.35; cpu.Height = 0.25;
                    fixture.Layout(settings, compact); fixture.Render(900, 620);
                    shown = CardContentLayout.Position(pc, pc.ContentItems().Single(i => i.Id == "cpu"));
                    Require(shown.X >= 0.099 && shown.X + shown.Width <= 0.451 && shown.Y >= 0.549 && shown.Y + shown.Height <= 0.801,
                        "PC metric did not move and resize independently");
                    LayoutItemSettings header = settings.Mode(compact).Card("account1").ItemLayouts.Single(i => i.Id == "header");
                    header.X = 0.05; header.Y = 0.02; header.Width = 0.8; header.Height = 0.1;
                    fixture.Layout(settings, compact); fixture.Render(900, 620);
                    Button history = (Button)fixture.Window.FindName((compact ? "Compact" : "") + "Account1HistoryButton");
                    Point hitPoint = history.TransformToAncestor(fixture.Root).Transform(new Point(history.ActualWidth / 2, history.ActualHeight / 2));
                    DependencyObject hit = fixture.Root.InputHitTest(hitPoint) as DependencyObject;
                    bool buttonHit = false; string hitPath = "";
                    while (hit != null) { hitPath += hit.GetType().Name + " " + (hit is FrameworkElement ? ((FrameworkElement)hit).Name : "") + "/"; if (hit == history) { buttonHit = true; break; } hit = VisualTreeHelper.GetParent(hit); }
                    if (!buttonHit && previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "content-hit-failure.png"));
                    Require(buttonHit, "moving the header disconnected its visible button from hit testing: compact=" + compact + " point=" + hitPoint + " hit=" + hitPath);
                    fixture.Page(1); fixture.Render(900, 620);
                    Require(tile.ContentItems().All(i => i.Element.RenderTransform.Value.IsIdentity), "new account page inherited a previous account's item layout");
                    settings.Mode(compact).Card("account1").ItemLayouts.Clear(); fixture.Layout(settings, compact); fixture.Render(900, 620);
                    Require(tile.ContentItems().All(i => i.Element.RenderTransform.Value.IsIdentity), "reset did not restore automatic item layout");
                    fixture.FontScale(1.5);
                }
                LayoutSettings original = LayoutSettings.Defaults(), previewed = null, accepted = null;
                LayoutEditor editor = fixture.Editor(original, true, state => previewed = state, state => accepted = state);
                RenderEditor(editor, root => {
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "항목 편집").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Tag) == "item:weekly").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
                    LayoutContentAdorner adorner = Descendants<LayoutContentAdorner>(root).Single();
                    Thumb move = Descendants<Thumb>(adorner).Single(thumb => Convert.ToString(thumb.Tag) == "move:weekly");
                    LayoutTile tile = Descendants<CardLayoutPanel>(root).Where(panel => panel.IsVisible).SelectMany(panel => panel.Tiles).Single(t => t.Settings.Id == "account1");
                    LayoutItemSettings before = CardContentLayout.Position(tile, tile.ContentItems().Single(i => i.Id == "weekly"));
                    DragItem(root, move, 18, 0);
                    LayoutItemSettings moved = previewed.Widget.Card("account1").ItemLayouts.Single(item => item.Id == "weekly");
                    Require(moved.X > before.X && Math.Abs(moved.Width - before.Width) < 0.001 && original.Widget.Card("account1").ItemLayouts.Count == 0,
                        "drag did not move only the selected item in the draft");
                    Thumb resize = Descendants<Thumb>(adorner).Single(thumb => Convert.ToString(thumb.Tag) == "resize:weekly");
                    LayoutItemSettings afterMove = CardContentLayout.Position(tile, tile.ContentItems().Single(i => i.Id == "weekly"));
                    Require(Math.Abs(afterMove.Width - moved.Width) < 0.001 && Math.Abs(afterMove.Height - moved.Height) < 0.001,
                        "moving changed actual size: saved=" + moved.Width + "," + moved.Height + " actual=" + afterMove.Width + "," + afterMove.Height);
                    double previousWidth = moved.Width;
                    DragItem(root, resize, -10, -10);
                    LayoutItemSettings resized = previewed.Widget.Card("account1").ItemLayouts.Single(item => item.Id == "weekly");
                    Require(resized.Width < previousWidth && resized.Height < moved.Height && previewed.Expanded.Card("account1").ItemLayouts.Count == 0 &&
                        previewed.Widget.Card("account2").ItemLayouts.Count == 0, "resize changed unrelated card/mode or failed to shrink: before=" + moved.Width + "," + moved.Height + " after=" + resized.Width + "," + resized.Height);
                    Rect marker = move.TransformToAncestor(root).TransformBounds(new Rect(move.RenderSize));
                    Rect actual = tile.ContentItems().Single(i => i.Id == "weekly").Element.TransformToAncestor(root).TransformBounds(
                        new Rect(tile.ContentItems().Single(i => i.Id == "weekly").Element.RenderSize));
                    Require(Math.Abs(marker.Left - actual.Left) < 1 && Math.Abs(marker.Width - actual.Width) < 1, "item drag handle is detached from rendered content");
                    Require(!tile.Content.IsHitTestVisible, "item editor exposes live dashboard interactions");
                    DragItem(root, move, -10000, -10000);
                    LayoutItemSettings edge = CardContentLayout.Position(tile, tile.ContentItems().Single(i => i.Id == "weekly"));
                    Require(edge.X < 0.001 && edge.Y < 0.001, "item movement escaped the top-left card boundary");
                    DragItem(root, resize, 10000, 10000);
                    edge = CardContentLayout.Position(tile, tile.ContentItems().Single(i => i.Id == "weekly"));
                    Require(edge.X + edge.Width <= 1.001 && edge.Y + edge.Height <= 1.001, "resizing escaped the card boundary");
                    DragItem(root, resize, -10000, -10000);
                    edge = CardContentLayout.Position(tile, tile.ContentItems().Single(i => i.Id == "weekly"));
                    Require(edge.Width >= 0.024 && edge.Height >= 0.019, "resizing made an item disappear");
                    editor.EditItem(resized.Id, resized.X, resized.Y, resized.Width, resized.Height); root.UpdateLayout();
                }, previewDirectory == null ? null : Path.Combine(previewDirectory, "content-editor-widget.png"));
                Require(editor.TrySave() && accepted.Widget.Card("account1").ItemLayouts.Count > 0, "custom item settings were not saved");
                editor.Close();
                Require(fixture.First.CompactContainer.IsHitTestVisible, "closing item editor did not restore interaction");
                Require(((Button)fixture.Window.FindName("CompactAccount1HistoryButton")).IsHitTestVisible,
                    "closing the editor left a dashboard button disabled by its former parent");
                fixture.Layout(accepted, true); fixture.Render(460, 780);
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "content-custom-widget.png"));
                LayoutSettings restored = null;
                LayoutEditor cancel = fixture.Editor(accepted, true, state => restored = state, state => { throw new InvalidOperationException("cancel saved"); });
                RenderEditor(cancel, root => {
                    cancel.SetItemEditing(true); root.UpdateLayout();
                    cancel.EditItem("weekly", 0.75, 0.65, 0.2, 0.25); root.UpdateLayout();
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "카드 안쪽 모두 원래대로").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
                    Require(cancel.Draft.Widget.Card("account1").ItemLayouts.Count == 0, "card item reset did not clear custom positions");
                }, null, 780, 540);
                cancel.Close();
                Require(restored.Widget.Card("account1").ItemLayouts.Count == accepted.Widget.Card("account1").ItemLayouts.Count,
                    "cancel did not restore previously saved item positions");
                LayoutSettings devices = LayoutSettings.Defaults(); devices.Expanded.Card("pc").SetSection("gpu", false);
                LayoutEditor pcEditor = fixture.Editor(devices, false, state => { }, state => { });
                RenderEditor(pcEditor, root => {
                    pcEditor.SetItemEditing(true); root.UpdateLayout();
                    Require(Descendants<StackPanel>(root).Single(panel => panel.Name == "LayoutSectionGroup").Visibility == Visibility.Collapsed,
                        "item editing repeated the section toggles next to the item list");
                    foreach (bool visible in new[] { false, true })
                    {
                        // The section toggles are only offered outside item editing; the item list must still track them.
                        pcEditor.SetItemEditing(false); root.UpdateLayout();
                        CheckBox weekly = Descendants<CheckBox>(root).Single(box => Convert.ToString(box.Content) == "주간 한도");
                        weekly.IsChecked = visible; weekly.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        pcEditor.SetItemEditing(true); root.UpdateLayout();
                        Require(Descendants<Button>(root).Any(button => Convert.ToString(button.Tag) == "item:weekly") &&
                            Descendants<CheckBox>(root).Single(box => Convert.ToString(box.Tag) == "item-visible:weekly").IsChecked == visible,
                            "hidden section must remain in the item list with its current visibility");
                    }
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "PC 상태").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    pcEditor.SetItemEditing(true); root.UpdateLayout();
                    Thumb cpuHandle = Descendants<Thumb>(root).Single(thumb => Convert.ToString(thumb.Tag) == "move:cpu");
                    fixture.UpdatePc(true); root.UpdateLayout();
                    DragItem(root, cpuHandle, 4, 8);
                    Require(pcEditor.Draft.Expanded.Card("pc").ItemLayouts.Any(item => item.Id == "cpu"), "recreated PC metric could not be dragged");
                    pcEditor.SetItemEditing(false); root.UpdateLayout();
                    CheckBox gpu = Descendants<CheckBox>(root).Single(box => Convert.ToString(box.Content) == "GPU");
                    gpu.IsChecked = true; gpu.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    pcEditor.SetItemEditing(true); root.UpdateLayout();
                    Require(Descendants<Button>(root).Any(button => Convert.ToString(button.Tag) == "item:gpu:1"), "a new device is missing from the item selection list");
                }, previewDirectory == null ? null : Path.Combine(previewDirectory, "content-editor-pc.png"));
                pcEditor.Close();
            }
            report("PASS content: custom positions and sizes fit card bounds, survive viewport/font changes and reset independently");
            report("PASS content: routed item move/resize, aligned handles, draft isolation, save, cancel and restored interaction");
        }

        private static void VerifySnapping(Action<string> report, string previewDirectory)
        {
            foreach (double zoom in new[] { 0.25, 0.5, 1.0, 2.0, 4.0 })
            {
                double screenWidth = 600 * zoom, screenHeight = 400 * zoom;
                foreach (double anchor in new[] { 0.0, 0.5, 1.0 })
                {
                    double? gx, gy;
                    Rect input = new Rect(0.5 - 0.3 * anchor + 5 / screenWidth, 0.13, 0.3, 0.2);
                    Rect output = LayoutSnap.Apply(input, new Rect[0], false, 6 / screenWidth, 6 / screenHeight, out gx, out gy);
                    Require(Math.Abs(output.X + output.Width * anchor - 0.5) < 0.000001 && gx == 0.5,
                        "item edge/center did not snap at five screen DIPs, zoom=" + zoom);
                    input.X = 0.5 - 0.3 * anchor + 7 / screenWidth;
                    output = LayoutSnap.Apply(input, new Rect[0], false, 6 / screenWidth, 6 / screenHeight, out gx, out gy);
                    Require(output.X == input.X && !gx.HasValue, "snap captured an item beyond six screen DIPs");
                }
                double? x, y;
                Rect sibling = new Rect(0.61, 0.61, 0.2, 0.2);
                Rect near = new Rect(0.21, 0.21, 0.395, 0.395);
                Rect resized = LayoutSnap.Apply(near, new[] { sibling }, true, 6 / screenWidth, 6 / screenHeight, out x, out y);
                if (0.005 * Math.Max(screenWidth, screenHeight) <= 6)
                    Require(Math.Abs(resized.Right - sibling.Left) < 0.000001 && Math.Abs(resized.Bottom - sibling.Top) < 0.000001,
                        "aspect-preserving resize missed a sibling boundary");
                Require(resized.X == near.X && resized.Y == near.Y && Math.Abs(resized.Width / resized.Height - 1) < 0.000001 &&
                    resized.Right <= 1 && resized.Bottom <= 1, "resize snap changed its anchor, ratio or card boundary");
            }
            using (Fixture fixture = new Fixture())
            {
                foreach (bool compact in new[] { false, true })
                {
                    LayoutSettings settings = LayoutSettings.Defaults();
                    settings.Mode(compact).UseSingleAccount(1, compact);
                    LayoutCardSettings card = settings.Mode(compact).Card("account1");
                    card.HiddenItems.AddRange(new[] { "header", "short", "countdown", "credits", "subscription", "stats", "calendar", "status" });
                    string original = settings.ToJson();
                    LayoutEditor editor = fixture.Editor(settings, compact, state => { }, state => { });
                    RenderEditor(editor, root => {
                        editor.SetItemEditing(true); root.UpdateLayout();
                        foreach (double font in new[] { 1.0, 2.0 })
                        {
                            fixture.FontScale(font); root.UpdateLayout();
                            foreach (double zoom in new[] { 0.25, 0.5, 1.0, 2.0, 4.0 })
                            {
                                editor.SetPreviewZoom(zoom); root.UpdateLayout();
                                editor.EditItem("weekly", 0.1, 0.15, 0.3, 0.3); root.UpdateLayout();
                                LayoutContentAdorner adorner = Descendants<LayoutContentAdorner>(root).Single();
                                LayoutTile tile = Descendants<CardLayoutPanel>(root).Where(panel => panel.IsVisible)
                                    .SelectMany(panel => panel.Tiles).Single(t => t.Settings.Id == "account1");
                                LayoutContentItem item = tile.ContentItems().Single(value => value.Id == "weekly");
                                LayoutItemSettings before = CardContentLayout.Position(tile, item);
                                Rect inner = CardContentLayout.InnerBounds(tile);
                                GeneralTransform transform = tile.Card.TransformToAncestor(root);
                                Point origin = transform.Transform(new Point());
                                double sx = transform.Transform(new Point(1, 0)).X - origin.X;
                                double sy = transform.Transform(new Point(0, 1)).Y - origin.Y;
                                // Keep the center closer than either edge even for a thin row at 25% zoom.
                                double nearCenter = Math.Min(3, Math.Min(before.Width * inner.Width * sx, before.Height * inner.Height * sy) / 8);
                                Thumb move = Descendants<Thumb>(adorner).Single(handle => Convert.ToString(handle.Tag) == "move:weekly");
                                DragItem(root, move, (0.5 - before.X - before.Width / 2) * inner.Width * sx + nearCenter,
                                    (0.5 - before.Y - before.Height / 2) * inner.Height * sy + nearCenter,
                                    delegate {
                                        Require(Descendants<System.Windows.Shapes.Line>(adorner).Count(line => Convert.ToString(line.Tag) == "layout-snap-guide") == 2,
                                            "snapped item has no edge/center guides");
                                    });
                                LayoutItemSettings after = CardContentLayout.Position(tile, item);
                                LayoutItemSettings stored = editor.Draft.Mode(compact).Card("account1").ItemLayouts.Single(value => value.Id == "weekly");
                                // Saved coordinates are exact; WPF's rendered layout can round by a device pixel.
                                Require(Math.Abs(stored.X + stored.Width / 2 - 0.5) < 0.00001 &&
                                    Math.Abs(stored.Y + stored.Height / 2 - 0.5) < 0.00001 &&
                                    Math.Abs(after.X + after.Width / 2 - 0.5) * inner.Width * sx < 1 &&
                                    Math.Abs(after.Y + after.Height / 2 - 0.5) * inner.Height * sy < 1, "routed drag missed the card center: compact=" + compact +
                                    " zoom=" + zoom + " font=" + font + " x=" + after.X + " y=" + after.Y + " w=" + after.Width + " h=" + after.Height +
                                    " stored=" + stored.X + "," + stored.Y + "," + stored.Width + "," + stored.Height +
                                    " inner=" + CardContentLayout.InnerBounds(tile) + " surface=" + tile.Surface.RenderSize);
                                Require(!Descendants<System.Windows.Shapes.Line>(adorner).Any(), "release left stale alignment guides");
                                adorner.ReadModifiers = () => ModifierKeys.Alt;
                                DragItem(root, move, 3, 0, delegate { Require(!Descendants<System.Windows.Shapes.Line>(adorner).Any(), "Alt did not hide snap guides"); }, true);
                                LayoutItemSettings free = CardContentLayout.Position(tile, item);
                                Require(Math.Abs((free.X - after.X) * inner.Width * sx - 3) < 1, "Alt did not allow unsnapped movement");
                                adorner.ReadModifiers = () => ModifierKeys.None;
                                editor.EditItem("weekly", 0.1, 0.1, 0.3, 0.3); root.UpdateLayout();
                                before = CardContentLayout.Position(tile, item);
                                double fx = (0.5 - before.X) / before.Width, fy = (0.5 - before.Y) / before.Height;
                                double factor = Math.Min(fx, fy);
                                Thumb resize = Descendants<Thumb>(adorner).Single(handle => Convert.ToString(handle.Tag) == "resize:weekly");
                                DragItem(root, resize, before.Width * (factor - 1) * inner.Width * sx,
                                    before.Height * (factor - 1) * inner.Height * sy,
                                    delegate { Require(Descendants<System.Windows.Shapes.Line>(adorner).Any(), "resize missed its alignment guide"); }, true);
                                stored = editor.Draft.Mode(compact).Card("account1").ItemLayouts.Single(value => value.Id == "weekly");
                                Require(Math.Abs((fx <= fy ? stored.X + stored.Width : stored.Y + stored.Height) - 0.5) < 0.00001 &&
                                    Math.Abs(stored.Width / stored.Height - before.Width / before.Height) < 0.00001,
                                    "routed resize lost center alignment or aspect ratio at zoom=" + zoom);
                                Require(!Descendants<System.Windows.Shapes.Line>(adorner).Any(), "cancelled resize left stale guides");
                            }
                        }
                        if (previewDirectory != null) Capture(root, 1220, 860, Path.Combine(previewDirectory, compact ? "snap-widget.png" : "snap-expanded.png"));
                    }, null);
                    editor.Close();
                    Require(CanonicalJson(settings.ToJson()) == CanonicalJson(original), "snapping or cancelling rewrote the saved layout");
                }
            }
            report("PASS magnetic alignment: item/card edges and centers, aspect resize, six screen DIPs at 25-400% zoom, 100-200% text, Alt, guide cleanup and cancel");
        }

        private static void VerifyPcBarLayout(Action<string> report, string evidenceDirectory)
        {
            LayoutSettings old = LayoutSettings.Defaults();
            old.Widget.PcBarLayout = false;
            old.Widget.Move("pc", "account1");
            old.Widget.Card("pc").SetItemVisible("network", false);
            old.Widget.Card("pc").ItemLayouts.Add(new LayoutItemSettings { Id = "cpu", X = 0.12, Y = 0.61, Width = 0.4, Height = 0.3 });
            old.Expanded.Card("pc").ItemLayouts.Add(new LayoutItemSettings { Id = "cpu", X = 0.17, Y = 0.27, Width = 0.31, Height = 0.28 });
            old.Widget.Card("account1").ItemLayouts.Add(new LayoutItemSettings { Id = "weekly", X = 0.14, Y = 0.28, Width = 0.32, Height = 0.4 });
            LayoutSettings converted = LayoutSettings.Parse(old.ToJson());
            Require(converted.Widget.PcBarLayout && converted.Widget.Card("pc").ItemLayouts.Count == 0 &&
                converted.Widget.PreviousPcItemLayouts.Single().Y == 0.61 &&
                converted.Widget.Cards[0].Id == "pc" && !converted.Widget.Card("pc").ShowsItem("networkDown") && !converted.Widget.Card("pc").ShowsItem("networkUp") &&
                !converted.Widget.Card("pc").HiddenItems.Contains("network") &&
                converted.Expanded.Card("pc").ItemLayouts.Single().X == 0.17 &&
                converted.Widget.Card("account1").ItemLayouts.Single().X == 0.14, "PC conversion lost recoverable positions, visibility, order or another card");
            converted.Widget.Card("pc").ItemLayouts.Add(new LayoutItemSettings { Id = "cpu", X = 0.23, Y = 0.11, Width = 0.12, Height = 0.6 });
            Require(CanonicalJson(converted.Copy().ToJson()) == CanonicalJson(converted.ToJson()), "a later reload reset the new PC bar arrangement");
            using (Fixture fixture = new Fixture())
            {
                LayoutSettings settings = LayoutSettings.Defaults();
                settings.Widget.UseSingleAccount(1, true); settings.Widget.Columns = 2;
                foreach (double font in new[] { 1.0, 1.5, 2.0 })
                {
                    fixture.Layout(settings, true); fixture.FontScale(font); fixture.Render(900, 780);
                    var tiles = Descendants<CardLayoutPanel>(fixture.Root).Single(panel => panel.IsVisible).Tiles;
                    LayoutTile pc = tiles.Single(tile => tile.Settings.Id == "pc");
                    LayoutTile account = tiles.Single(tile => tile.Settings.Id == "account1");
                    Require(Math.Abs(pc.Bounds.Height / account.Bounds.Height - pc.MinimumHeight / account.MinimumHeight) < 0.001,
                        "compact PC card lost its independent content height");
                }
                settings.Widget.Card("account1").Visible = false;
                fixture.FontScale(1.5);
                LayoutEditor editor = fixture.Editor(settings, true, state => { }, state => { });
                RenderEditor(editor, root => {
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "PC 상태").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    editor.SetItemEditing(true); root.UpdateLayout();
                    LayoutTile pc = Descendants<CardLayoutPanel>(root).Where(panel => panel.IsVisible).SelectMany(panel => panel.Tiles)
                        .Single(tile => tile.Settings.Id == "pc");
                    Func<LayoutContentItem, Rect> bounds = item => item.Element.TransformToAncestor(root).TransformBounds(new Rect(item.Element.RenderSize));
                    var bars = pc.ContentItems().Where(item => new[] { "cpu", "gpu", "ram", "disk" }.Contains(item.Id)).ToArray();
                    for (int i = 1; i < bars.Length; i++)
                    {
                        Rect first = bounds(bars[0]), previous = bounds(bars[i - 1]), current = bounds(bars[i]);
                        Require(current.Left > previous.Right && Math.Abs(current.Top - first.Top) < 1,
                            "PC bars did not form a single compact row");
                    }
                    foreach (LayoutContentItem item in bars)
                    {
                        Rect actual = bounds(item);
                        Thumb handle = Descendants<Thumb>(root).Single(value => Convert.ToString(value.Tag) == "move:" + item.Id);
                        Rect box = handle.TransformToAncestor(root).TransformBounds(new Rect(handle.RenderSize));
                        Require(Math.Abs(box.Width - actual.Width) < 1 && Math.Abs(box.Height - actual.Height) < 1,
                            "PC adjustment box does not match the bar, label and reserved percentage field");
                    }
                    foreach (double zoom in new[] { 0.25, 1.0, 4.0 })
                    {
                        editor.SetPreviewZoom(zoom); root.UpdateLayout();
                        Rect[] before = bars.Select(bounds).ToArray();
                        foreach (double value in new[] { 9.0, 10.0, 100.0, 9.0 })
                        {
                            DashboardController.RenderCompactSystem(fixture.Window, new SystemSnapshot { CpuPercent = value, MemoryPercent = value });
                            root.UpdateLayout();
                            for (int i = 0; i < bars.Length; i++)
                            {
                                RequireSamePcBounds(before[i], bounds(bars[i]), "editor zoom " + zoom + " item " + bars[i].Id);
                                Thumb handle = Descendants<Thumb>(root).Single(thumb => Convert.ToString(thumb.Tag) == "move:" + bars[i].Id);
                                Rect box = handle.TransformToAncestor(root).TransformBounds(new Rect(handle.RenderSize));
                                RequireSamePcBounds(bounds(bars[i]), box, "editor adjustment box " + bars[i].Id, 1);
                            }
                        }
                    }
                    editor.SetPreviewZoom(1); root.UpdateLayout();
                    Capture(root, 1220, 860, Path.Combine(evidenceDirectory, "pc-bar-editor.png"));
                    LayoutItemSettings cpu = CardContentLayout.Position(pc, bars[0]);
                    editor.EditItem("cpu", cpu.X, cpu.Y, cpu.Width, cpu.Height); root.UpdateLayout();
                    Require(Descendants<UniformGrid>(pc.Content).Single().Rows == 1, "editing a PC bar restored the obsolete 2x2 layout");
                    editor.SetItemVisible("gpu", false); root.UpdateLayout();
                    Require(!bars.Single(item => item.Id == "gpu").Element.IsVisible &&
                        Descendants<UniformGrid>(pc.Content).Single().Columns == 3, "hidden PC bars left an unused grid cell");
                }, null);
                editor.Close();
            }
            report("PASS PC bars: one-time recoverable migration, one row after editing, tight adjustment boxes, reduced independent card height and saved new positions");
            VerifyPcChartStability(report, evidenceDirectory);
        }

        private static void RequireSamePcBounds(Rect expected, Rect actual, string label, double tolerance = 0.05)
        {
            Require(Math.Abs(expected.X - actual.X) <= tolerance && Math.Abs(expected.Y - actual.Y) <= tolerance &&
                Math.Abs(expected.Width - actual.Width) <= tolerance && Math.Abs(expected.Height - actual.Height) <= tolerance,
                "PC chart moved or resized when only a reading changed: " + label + " before=" + expected + " after=" + actual);
        }

        private static void VerifyDiskDriveLabels(Action<string> report)
        {
            string[] instances = { "0 C:", "1 D:", "2 C: D:", "10", "11   " };
            string[] expected = { "C:", "D:", "C: D:", "디스크 10", "디스크 11" };
            int[] indices = { 0, 1, 2, 10, 11 };
            Window window = DashboardController.LoadWindow();
            try
            {
                for (int i = 0; i < instances.Length; i++)
                {
                    string name = SystemMonitor.FormatDiskName(instances[i]);
                    Require(name == expected[i], "Physical disk drive-letter label: " + instances[i]);
                    var snapshot = new SystemSnapshot();
                    var disk = new DiskSnapshot {
                        Index = indices[i], Key = "disk:" + indices[i], Name = name, Detail = "SSD",
                        Percent = 34, ReadBytesPerSecond = 1000, WriteBytesPerSecond = 2000, Available = true
                    };
                    snapshot.Disks.Add(disk);
                    DashboardController.RenderCompactSystem(window, snapshot);
                    Require(((TextBlock)window.FindName("CompactDiskLabel")).Text == expected[i] &&
                        ((TextBlock)window.FindName("CompactDiskValue")).Text == "34%",
                        "Compact disk label or usage changed");
                    var items = (System.Collections.IEnumerable)typeof(DashboardController)
                        .GetMethod("BuildPerformanceItems", BindingFlags.Static | BindingFlags.NonPublic)
                        .Invoke(null, new object[] { snapshot });
                    object display = items.Cast<object>().Single(item =>
                        (string)item.GetType().GetField("Key").GetValue(item) == disk.Key);
                    Require((string)display.GetType().GetField("Name").GetValue(display) == expected[i],
                        "Expanded disk label differs from its drive letters");
                    var history = new SystemHistory();
                    DateTime now = DateTime.UtcNow;
                    history.Add(now, snapshot);
                    SystemHistorySample sample = history.Read(now).Single();
                    string key = "disk:" + disk.Key;
                    Require(sample.Metrics[key].Label == expected[i] + " 사용률" &&
                        sample.Metrics[key + ":read"].Label == expected[i] + " 읽기" &&
                        sample.Metrics[key + ":write"].Label == expected[i] + " 쓰기" &&
                        sample.Values[key] == 34 && sample.Values[key + ":read"] == 1000 &&
                        sample.Values[key + ":write"] == 2000,
                        "Disk history labels, identity or readings changed");
                }
                DashboardController.RenderCompactSystem(window, new SystemSnapshot());
                Require(((TextBlock)window.FindName("CompactDiskLabel")).Text == "디스크" &&
                    ((TextBlock)window.FindName("CompactDiskValue")).Text == "N/A",
                    "Missing disk no longer displays N/A");
            }
            finally { window.Close(); }
            report("PASS disk drive letters: C:, D:, multiple volumes, unlettered disks, expanded/compact labels, history identity/readings and missing disks");
        }

        private static void VerifyPcChartStability(Action<string> report, string directory)
        {
            string[] names = { "Cpu", "Gpu", "Memory", "Disk" };
            using (var fixture = new Fixture())
            {
                LayoutSettings settings = LayoutSettings.Defaults();
                foreach (LayoutCardSettings card in settings.Widget.Cards) card.Visible = card.Id == "pc";
                foreach (bool custom in new[] { false, true })
                {
                    settings.Widget.Card("pc").ItemLayouts.Clear();
                    if (custom)
                        settings.Widget.Card("pc").ItemLayouts.Add(new LayoutItemSettings { Id = "cpu", X = 0.137, Y = 0.21, Width = 0.18, Height = 0.62 });
                    string saved = settings.Copy().ToJson();
                    foreach (double font in new[] { 1.0, 1.5, 2.0 })
                    foreach (int width in new[] { 320, 460, 900 })
                    {
                        fixture.Layout(settings, true); fixture.FontScale(font); fixture.Render(width, 480);
                        LayoutTile pc = Descendants<CardLayoutPanel>(fixture.Root).Single(panel => panel.IsVisible).Tiles.Single(tile => tile.Settings.Id == "pc");
                        Func<FrameworkElement, Rect> bounds = element => element.TransformToAncestor(fixture.Root).TransformBounds(new Rect(element.RenderSize));
                        Rect[] before = null;
                        foreach (double percent in new[] { 9.0, 10.0, 99.0, 100.0, 0.0, 9.0 })
                        {
                            var system = new SystemSnapshot { CpuPercent = percent, MemoryPercent = percent };
                            system.Gpus.Add(new GpuSnapshot { Index = percent == 100 ? 10 : 0, Percent = percent, Name = "가상 GPU" });
                            system.Disks.Add(new DiskSnapshot { Index = percent == 100 ? 10 : 0, Percent = percent, Name = percent == 100 ? "C: D:" : "C:" });
                            DashboardController.RenderCompactSystem(fixture.Window, system);
                            fixture.Render(width, 480);
                            Rect[] current = names.Select(name => bounds((FrameworkElement)fixture.Window.FindName("Compact" + name + "Track")))
                                .Concat(pc.ContentItems().Where(item => names.Select(name => name.ToLowerInvariant() == "memory" ? "ram" : name.ToLowerInvariant()).Contains(item.Id))
                                    .Select(item => bounds(item.Element))).Concat(new[] { bounds(pc.Card) }).ToArray();
                            if (before == null) before = current;
                            for (int i = 0; i < current.Length; i++)
                                RequireSamePcBounds(before[i], current[i], "font=" + font + " width=" + width + " custom=" + custom);
                            for (int i = 0; i < names.Length; i++)
                            {
                                Border bar = (Border)fixture.Window.FindName("Compact" + names[i] + "Bar");
                                TextBlock value = (TextBlock)fixture.Window.FindName("Compact" + names[i] + "Value");
                                Require(value.Text == percent.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%" &&
                                    Math.Abs(bar.Height / ((FrameworkElement)bar.Parent).Height - percent / 100) < 0.000001,
                                    "PC chart changed the reading or fill fraction");
                                FormattedText measured = new FormattedText(value.Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                    new Typeface(value.FontFamily, value.FontStyle, value.FontWeight, value.FontStretch), value.FontSize, value.Foreground);
                                Require(measured.WidthIncludingTrailingWhitespace <= value.ActualWidth + 0.1, "PC percentage is clipped: " + names[i]);
                            }
                            Canvas guides = (Canvas)fixture.Window.FindName("CompactPcChartGuides");
                            if (!custom)
                            {
                                Require(guides.IsVisible && current.Take(4).All(rect => Math.Abs(rect.Bottom - current[0].Bottom) < 0.1),
                                    "Default PC tracks do not share a visible percentage axis and baseline");
                                var lines = guides.Children.OfType<System.Windows.Shapes.Line>().ToArray();
                                for (int tick = 0; tick < 5; tick++)
                                {
                                    Point location = guides.TranslatePoint(new Point(lines[tick].X1, lines[tick].Y1), fixture.Root);
                                    Require(Math.Abs(location.Y - (current[0].Top + current[0].Height * tick / 4)) < 0.1,
                                        "PC percentage grid does not align with the rendered track");
                                }
                            }
                        }
                        Require(CanonicalJson(settings.Copy().ToJson()) == CanonicalJson(saved), "PC chart rendering changed stored positions, sizes or visibility");
                        if (!custom && font == 1.5 && width != 900)
                        {
                            var sample = new SystemSnapshot { CpuPercent = 28, MemoryPercent = 62 };
                            sample.Gpus.Add(new GpuSnapshot { Percent = 47 }); sample.Disks.Add(new DiskSnapshot { Percent = 3 });
                            DashboardController.RenderCompactSystem(fixture.Window, sample); fixture.Render(width, 480);
                            Capture(pc.Host, (int)Math.Ceiling(pc.Host.ActualWidth), (int)Math.Ceiling(pc.Host.ActualHeight),
                                Path.Combine(directory, "pc-chart-" + width + ".png"));
                        }
                    }
                }
            }
            report("PASS PC chart: fixed track/item/card bounds through 0/9/10/99/100%, changing device labels, 320/460/900 widths, 100-200% fonts, saved placement and shared percentage grid");
        }

        private static void VerifyUpgradeLayout(Action<string> report)
        {
            // Legacy LayoutV1 values deliberately sit off the new magnetic lines.
            LayoutSettings saved = LayoutSettings.Parse("{\"Version\":1,\"Expanded\":{\"Columns\":2,\"Cards\":[{\"Id\":\"pc\",\"Visible\":true,\"Span\":2,\"Size\":2,\"Sections\":[\"cpu\",\"ram\"],\"ItemLayouts\":[{\"Id\":\"cpu\",\"X\":0.173,\"Y\":0.267,\"Width\":0.319,\"Height\":0.283}],\"HiddenItems\":[\"network\"]}]},\"Widget\":{\"Columns\":1,\"Cards\":[{\"Id\":\"account3\",\"Visible\":true,\"Span\":1,\"Size\":0,\"Sections\":[\"weekly\"],\"ItemLayouts\":[{\"Id\":\"weekly\",\"X\":0.123,\"Y\":0.237,\"Width\":0.333,\"Height\":0.417}],\"HiddenItems\":[\"subscription\"]},{\"Id\":\"pc\",\"Visible\":true,\"Span\":1,\"Size\":1,\"Sections\":[\"cpu\",\"ram\"],\"ItemLayouts\":[{\"Id\":\"cpu\",\"X\":0.173,\"Y\":0.267,\"Width\":0.319,\"Height\":0.283}],\"HiddenItems\":[\"network\"]}]}}");
            string original = saved.ToJson();
            Require(saved.Widget.Card("pc").HiddenItems.SequenceEqual(new[] { "networkDown", "networkUp" }) && saved.Expanded.Card("pc").HiddenItems.SequenceEqual(new[] { "network" }) &&
                saved.Widget.Card("account3").HiddenItems.SequenceEqual(new[] { "subscription" }), "a legacy hidden widget network row did not hide exactly its two bars");
            using (Fixture fixture = new Fixture())
            {
                foreach (bool compact in new[] { false, true })
                {
                    fixture.Layout(saved, compact); fixture.FontScale(2); fixture.Render(320, 480);
                    LayoutSettings accepted = null;
                    LayoutEditor editor = fixture.Editor(saved, compact, state => { }, state => accepted = state);
                    RenderEditor(editor, root => { editor.SetItemEditing(true); editor.SetPreviewZoom(4); root.UpdateLayout(); }, null);
                    Require(editor.TrySave(), "unchanged legacy layout could not be saved"); editor.Close();
                    Require(CanonicalJson(accepted.ToJson()) == CanonicalJson(original) && CanonicalJson(saved.ToJson()) == CanonicalJson(original),
                        "opening/rendering/saving after upgrade changed legacy coordinates, order, dimensions or hidden items");
                }
                using (var renderer = new WindowsWidgetRenderer())
                    renderer.Render(fixture.Accounts, saved, new SystemSnapshot(), 2, DateTime.UtcNow);
            }
            Require(CanonicalJson(saved.Copy().ToJson()) == CanonicalJson(original), "Windows widget rendering or reload changed the legacy layout");
            report("PASS upgrade preservation: LayoutV1 off-grid positions, sizes, order, sections and hidden items survive render, editor open/save, widget render and reload unchanged");
        }

        [DllImport("advapi32.dll")] private static extern int RegOverridePredefKey(IntPtr key, IntPtr replacement);

        private static void VerifyInitialLayout(Action<string> report, string previewDirectory)
        {
            // The real start-up loaders read an empty HKCU, so the PC's own saved settings are neither read nor changed.
            IntPtr currentUser = new IntPtr(unchecked((int)0x80000001));
            string emptyPath = "Software\\CodexUsageMeter-InitialLayoutTests-" + Guid.NewGuid().ToString("N");
            LayoutSettings layout; int count; int[] order; double font; bool topmost; Rect? saved; string[] providers;
            try
            {
                using (Microsoft.Win32.RegistryKey empty = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(emptyPath))
                {
                    Require(RegOverridePredefKey(currentUser, empty.Handle.DangerousGetHandle()) == 0, "HKCU could not be mapped to an empty key");
                    try
                    {
                        using (Microsoft.Win32.RegistryKey software = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software"))
                            Require(software == null, "the empty settings location still sees this PC's registry");
                        layout = LayoutSettingsStore.Load(); count = UserSettings.LoadAccountCount(); order = AccountOrder.Parse(UserSettings.LoadAccountOrder());
                        font = UserSettings.LoadFontScale(); topmost = UserSettings.LoadTopmost(); saved = UserSettings.LoadWindowBounds(true);
                        providers = Enumerable.Range(1, 4).Select(UserSettings.LoadAccountProvider).ToArray();
                    }
                    finally { RegOverridePredefKey(currentUser, IntPtr.Zero); }
                }
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(emptyPath, false); }
            Require(CanonicalJson(layout.ToJson()) == CanonicalJson(LayoutSettings.Initial().ToJson()) && count == 4 && order.SequenceEqual(new[] { 1, 2, 3, 4 }) &&
                font == 1.5 && !topmost && !saved.HasValue && providers.All(id => id == "codex"),
                "a meter without saved settings does not start from the initial layout, 4 account slots, 150% text, topmost off and Codex slots");
            LayoutModeSettings widget = layout.Widget;
            Require(widget.Columns == 1 && widget.PcBarLayout && widget.Cards.All(card => card.Visible && card.Span == 1 && card.HiddenItems.Count == 0) &&
                widget.Cards.Select(card => card.Id + ":" + card.Size + ":" + card.ItemLayouts.Count).SequenceEqual(new[] { "account1:0:6", "account2:0:6", "account3:1:0", "account4:1:0", "pc:0:7" }) &&
                CanonicalJson(new LayoutSettings { Expanded = layout.Expanded }.ToJson()) == CanonicalJson(new LayoutSettings { Expanded = LayoutSettings.Defaults().Expanded }.ToJson()),
                "the initial layout lost its widget order, short cards, item positions or the automatic full dashboard");
            Require(CanonicalJson(LayoutSettings.Parse(layout.ToJson()).ToJson()) == CanonicalJson(layout.ToJson()), "the initial layout changed after save and reload");
            string automatic = LayoutSettings.Defaults().ToJson();
            Require(CanonicalJson(LayoutSettings.Parse(automatic).ToJson()) == CanonicalJson(automatic), "a saved automatic layout was replaced by the initial layout");
            using (Fixture fixture = new Fixture())
            {
                // Like the reference screenshot, the first card shows both quotas and the Fable line.
                AccountSnapshot first = fixture.Accounts[0].LastSnapshot, second = fixture.Accounts[1].LastSnapshot;
                first.Primary = new RateWindow { Name = "5시간 한도", RemainingPercent = 89, UsedPercent = 11, DurationMinutes = 300, ResetsAt = DateTime.Now.AddMinutes(15) };
                first.ScopedLimits = second.ScopedLimits; second.ScopedLimits = null;
                foreach (AccountState state in fixture.Accounts) state.Position = AccountOrder.Position(order, state.Number);
                fixture.Set("_accountCount", count); fixture.FontScale(font); fixture.Layout(layout, true);
                int width = (int)DashboardController.DefaultCompactWidth, height = (int)DashboardController.DefaultCompactHeight;
                fixture.Render(width, height);
                List<LayoutTile> shown = Descendants<CardLayoutPanel>(fixture.Root).Single(item => item.IsVisible).Tiles.Where(tile => tile.Card.IsVisible).ToList();
                Button page = (Button)fixture.Window.FindName("CompactAccountPageButton");
                TextBlock summary = (TextBlock)fixture.Window.FindName("CompactAccountSummaryText");
                Require(shown.Select(tile => tile.Settings.Id).SequenceEqual(new[] { "account1", "account2", "pc" }) && fixture.First.State.Number == 1 && fixture.Second.State.Number == 2 &&
                    Convert.ToString(page.Content) == "1, 2 · 1/2" && page.IsEnabled && summary.Text == "계정 4개 표시 · PC 상태",
                    "the initial widget does not show accounts 1-2 and the PC with the 1/2 page button: " + page.Content + " / " + summary.Text);
                Require(!Descendants<ScrollViewer>(fixture.Root).Any(item => item.IsVisible && item.Content is CardLayoutPanel && item.ScrollableHeight > .1), "the initial widget scrolls at its default size");
                List<string> cards = new List<string>();
                foreach (LayoutTile tile in shown)
                {
                    Rect card = tile.Card.TransformToAncestor(fixture.Root).TransformBounds(new Rect(tile.Card.RenderSize));
                    foreach (TextBlock text in Descendants<TextBlock>(tile.Card).Where(item => item.IsVisible && item.ActualWidth > 0 && item.ActualHeight > 0))
                    {
                        Rect textBounds = text.TransformToAncestor(fixture.Root).TransformBounds(new Rect(text.RenderSize));
                        Require(textBounds.Top >= card.Top - 1 && textBounds.Bottom <= card.Bottom + 1, "initial layout text leaves its card: " + tile.Settings.Id + " " + text.Name);
                    }
                    if (tile.Settings.Id != "pc")
                    {
                        Func<string, double> center = id => {
                            FrameworkElement element = tile.ContentItems().Single(item => item.Id == id).Element;
                            Rect bounds = element.TransformToAncestor(tile.Card).TransformBounds(new Rect(element.RenderSize));
                            return bounds.Left + bounds.Width / 2;
                        };
                        Require(center("weekly") < center("short") && center("short") < center("countdown"), "initial account items are not weekly, 5-hour, countdown from left: " + tile.Settings.Id);
                    }
                    cards.Add(tile.Settings.Id + " " + Math.Round(card.Top) + "-" + Math.Round(card.Bottom));
                }
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "initial-widget.png"));
                fixture.Page(1); fixture.Render(width, height);
                Require(fixture.First.State.Number == 3 && fixture.Second.State.Number == 4 && Convert.ToString(page.Content) == "3, 4 · 2/2", "the initial widget's second page does not show accounts 3-4");
                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "initial-widget-page2.png"));
                report("PASS initial layout: an empty settings location starts the " + width + "x" + height + " widget with short account 1-2 and PC cards at preset item positions (" +
                    String.Join(", ", cards) + "), 4 account slots paged 1, 2 · 1/2 and 150% text; saved automatic layouts stay automatic");
            }
        }

        private static void VerifyNetworkSplit(Action<string> report, string previewDirectory)
        {
            double share = 1 / (2 + LayoutSettings.NetworkGap), gapShare = LayoutSettings.NetworkGap * share;
            double oldX = .0893, oldY = .9242, oldWidth = .836, oldHeight = .0758, barWidth = oldWidth * share;
            Func<LayoutCardSettings, string, LayoutItemSettings> find = (card, id) => card.ItemLayouts.SingleOrDefault(value => value.Id == id);
            Func<LayoutItemSettings, double, double, double, double, bool> at = (value, x, y, width, height) => value != null &&
                Math.Abs(value.X - x) < 1e-9 && Math.Abs(value.Y - y) < 1e-9 && Math.Abs(value.Width - width) < 1e-9 && Math.Abs(value.Height - height) < 1e-9;
            Func<LayoutCardSettings, bool> split = card => find(card, "network") == null &&
                at(find(card, "networkDown"), oldX, oldY, barWidth, oldHeight) && at(find(card, "networkUp"), oldX + oldWidth - barWidth, oldY, barWidth, oldHeight);
            Require(gapShare > .12 && gapShare < .16 && split(LayoutSettings.Initial().Widget.Card("pc")),
                "the initial PC card does not place the download and upload bars at the column sub-rects of the former network row");

            // The user's saved widget PC card before the split: one network item under the four bars.
            string items = "{\"Id\":\"header\",\"X\":0,\"Y\":0,\"Width\":1,\"Height\":0.1517},{\"Id\":\"cpu\",\"X\":0.1092,\"Y\":0.1498,\"Width\":0.1675,\"Height\":0.7089}," +
                "{\"Id\":\"gpu\",\"X\":0.3398,\"Y\":0.1498,\"Width\":0.1675,\"Height\":0.7089},{\"Id\":\"ram\",\"X\":0.5704,\"Y\":0.1498,\"Width\":0.1675,\"Height\":0.7089}," +
                "{\"Id\":\"disk\",\"X\":0.801,\"Y\":0.1498,\"Width\":0.1675,\"Height\":0.7089}";
            string networkItem = ",{\"Id\":\"network\",\"X\":0.0893,\"Y\":0.9242,\"Width\":0.836,\"Height\":0.0758}";
            Func<string, string, string> legacy = (pcItems, pcHidden) =>
                "{\"Version\":1,\"Expanded\":{\"Columns\":3,\"Cards\":[{\"Id\":\"pc\",\"Visible\":true,\"Span\":1,\"Size\":1,\"HiddenItems\":[\"network\"]}]}," +
                "\"Widget\":{\"Columns\":1,\"PcBarLayout\":true,\"Cards\":[{\"Id\":\"account1\",\"Visible\":true,\"Span\":1,\"Size\":0,\"ItemLayouts\":[{\"Id\":\"weekly\",\"X\":0.1,\"Y\":0.3,\"Width\":0.3,\"Height\":0.5}],\"HiddenItems\":[\"network\"]}," +
                "{\"Id\":\"pc\",\"Visible\":true,\"Span\":1,\"Size\":0,\"ItemLayouts\":[" + pcItems + "],\"HiddenItems\":[" + pcHidden + "]}]}}";
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            LayoutSettings without = LayoutSettings.Parse(legacy(items, "\"gpu\""));
            LayoutSettings placed = LayoutSettings.Parse(legacy(items + networkItem, "\"gpu\""));
            LayoutCardSettings pc = placed.Widget.Card("pc");
            Require(split(pc) && pc.ItemLayouts.Select(item => item.Id).SequenceEqual(new[] { "header", "cpu", "gpu", "ram", "disk", "networkDown", "networkUp" }) &&
                serializer.Serialize(pc.ItemLayouts.Take(5)) == serializer.Serialize(without.Widget.Card("pc").ItemLayouts) && pc.HiddenItems.SequenceEqual(new[] { "gpu" }) &&
                placed.Widget.Card("account1").HiddenItems.SequenceEqual(new[] { "network" }) && find(placed.Widget.Card("account1"), "weekly").X == 0.1 &&
                placed.Expanded.Card("pc").HiddenItems.SequenceEqual(new[] { "network" }) && !placed.ToJson().Contains("\"Id\":\"network\""),
                "a saved network row was not converted once into its download/upload sub-rects with every other item, card and hidden item kept");
            LayoutSettings hidden = LayoutSettings.Parse(legacy("", "\"network\",\"cpu\""));
            Require(hidden.Widget.Card("pc").ItemLayouts.Count == 0 && hidden.Widget.Card("pc").HiddenItems.SequenceEqual(new[] { "cpu", "networkDown", "networkUp" }),
                "a legacy hidden network row did not hide both bars or left the automatic layout");
            foreach (LayoutSettings settings in new[] { placed, hidden, without })
                Require(CanonicalJson(LayoutSettings.Parse(settings.ToJson()).ToJson()) == CanonicalJson(settings.ToJson()), "network conversion is not idempotent after save and reload");
            Require(without.Widget.Card("pc").ItemLayouts.Count == 5 && !without.ToJson().Contains("networkDown"), "a layout without a network row gained network items");

            using (Fixture fixture = new Fixture())
            {
                int width = (int)DashboardController.DefaultCompactWidth, height = (int)DashboardController.DefaultCompactHeight;
                FrameworkElement panel = (FrameworkElement)fixture.Window.FindName("CompactNetworkPanel");
                foreach (bool preset in new[] { false, true })
                {
                    LayoutSettings settings = preset ? LayoutSettings.Initial() : LayoutSettings.Defaults();
                    fixture.FontScale(1.5); fixture.Layout(settings, true); fixture.Render(width, height); fixture.Render(width, height);
                    LayoutTile tile = Descendants<CardLayoutPanel>(fixture.Root).Single(item => item.IsVisible).Tiles.Single(item => item.Settings.Id == "pc");
                    List<LayoutContentItem> content = tile.ContentItems();
                    LayoutContentItem down = content.SingleOrDefault(item => item.Id == "networkDown"), up = content.SingleOrDefault(item => item.Id == "networkUp");
                    Require(down != null && up != null && down.Label == "내려받기" && up.Label == "올리기" && !content.Any(item => item.Id == "network") &&
                        down.Element.IsVisible && up.Element.IsVisible, "the widget PC card does not offer separate 내려받기/올리기 items");
                    Func<FrameworkElement, Rect> inSurface = element => element.TransformToAncestor(tile.Surface).TransformBounds(new Rect(element.RenderSize));
                    Rect row = inSurface(panel), left = inSurface(down.Element), right = inSurface(up.Element);
                    double gap = right.Left - left.Right, ancestor = row.Height / panel.ActualHeight;
                    string geometry = " row=" + row + " down=" + left + " up=" + right;
                    foreach (string name in new[] { "CompactNetworkDownValue", "CompactNetworkUpValue" })
                    {
                        TextBlock text = (TextBlock)fixture.Window.FindName(name);
                        FormattedText measured = new FormattedText(text.Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, text.Foreground);
                        Require(measured.WidthIncludingTrailingWhitespace <= text.ActualWidth + 0.1, "network reading is clipped: " + name +
                            " text=" + measured.WidthIncludingTrailingWhitespace + "/" + text.ActualWidth + geometry);
                    }
                    if (!preset)
                    {
                        Require(Math.Abs(left.Left - row.Left) < 1 && Math.Abs(right.Right - row.Right) < 1 && Math.Abs(left.Width - right.Width) < 1 &&
                            Math.Abs(gap - row.Width * gapShare) < 1 && gap > row.Width * .12 && Math.Abs(left.Height - row.Height) < .5 && panel.ActualHeight >= 22,
                            "automatic network bars are not split to the row's left and right with the proportional middle gap:" + geometry);
                    }
                    else
                    {
                        double surfaceWidth = tile.Surface.ActualWidth, surfaceHeight = tile.Surface.ActualHeight;
                        double scale = Math.Min(oldWidth * surfaceWidth / row.Width, oldHeight * surfaceHeight / row.Height);
                        Func<Rect, double, bool> centered = (bounds, x) => Math.Abs(bounds.Left + bounds.Width / 2 - (x + barWidth / 2) * surfaceWidth) < 1 &&
                            Math.Abs(bounds.Top + bounds.Height / 2 - (oldY + oldHeight / 2) * surfaceHeight) < 1;
                        Require(centered(left, oldX) && centered(right, oldX + oldWidth - barWidth) && gap >= gapShare * oldWidth * surfaceWidth - 1 && gap > surfaceWidth * .1,
                            "initial network bars are not at the left and right sub-rects with the wider gap:" + geometry);
                        // The single network item was scaled by this factor; each bar and its reading must keep it.
                        foreach (Rect bar in new[] { left, right })
                            Require(Math.Abs(bar.Height - row.Height * scale) < .5, "initial network bar height shrank:" + geometry + " scale=" + scale);
                        foreach (string name in new[] { "CompactNetworkDownValue", "CompactNetworkUpValue" })
                        {
                            TextBlock text = (TextBlock)fixture.Window.FindName(name);
                            Require(Math.Abs(inSurface(text).Height - text.ActualHeight * ancestor * scale) < .5, "initial network reading shrank: " + name);
                        }
                    }
                    if (previewDirectory != null)
                        fixture.Capture(Path.Combine(previewDirectory, "widget-network-split-" + (preset ? "initial" : "auto") + ".png"));
                    settings.Widget.Card("pc").SetItemVisible("networkUp", false);
                    fixture.Layout(settings, true); fixture.Render(width, height); fixture.Render(width, height);
                    Require(down.Element.IsVisible && !up.Element.IsVisible && panel.IsVisible && Math.Abs(inSurface(down.Element).Left - left.Left) < 1 &&
                        Math.Abs(inSurface(down.Element).Width - left.Width) < 1, "hiding the upload bar moved or hid the download bar");
                    settings.Widget.Card("pc").SetItemVisible("networkDown", false);
                    fixture.Layout(settings, true); fixture.Render(width, height);
                    Require(!down.Element.IsVisible && !up.Element.IsVisible && panel.Visibility == Visibility.Collapsed, "hiding both bars left an empty network row");
                    settings.Widget.Card("pc").HiddenItems.Clear(); settings.Widget.Card("pc").SetSection("network", false);
                    fixture.Layout(settings, true); fixture.Render(width, height);
                    Require(!down.Element.IsVisible && !up.Element.IsVisible, "the network section toggle did not hide both bars");
                }

                LayoutSettings original = LayoutSettings.Initial();
                LayoutEditor editor = fixture.Editor(original, true, state => { }, state => { });
                RenderEditor(editor, root => {
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "PC 상태").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    editor.SetItemEditing(true); root.UpdateLayout();
                    LayoutTile tile = Descendants<CardLayoutPanel>(root).Where(item => item.IsVisible).SelectMany(item => item.Tiles).Single(item => item.Settings.Id == "pc");
                    Func<string, FrameworkElement> element = id => tile.ContentItems().Single(item => item.Id == id).Element;
                    Func<string, Rect> bounds = id => element(id).TransformToAncestor(root).TransformBounds(new Rect(element(id).RenderSize));
                    Require(new[] { "networkDown", "networkUp" }.All(id => Descendants<CheckBox>(root).Any(box => Convert.ToString(box.Tag) == "item-visible:" + id) &&
                        Descendants<Button>(root).Any(button => Convert.ToString(button.Tag) == "item:" + id)) &&
                        !Descendants<CheckBox>(root).Any(box => Convert.ToString(box.Tag) == "item-visible:network"), "the editor does not list the two network bars separately");
                    Rect downBefore = bounds("networkDown"), upBefore = bounds("networkUp");
                    string upSaved = serializer.Serialize(find(editor.Draft.Widget.Card("pc"), "networkUp"));
                    LayoutItemSettings moved = find(editor.Draft.Widget.Card("pc"), "networkDown");
                    editor.EditItem("networkDown", moved.X, moved.Y - .1, moved.Width, moved.Height); root.UpdateLayout();
                    Rect downAfter = bounds("networkDown"), upAfter = bounds("networkUp");
                    Require(downAfter.Top < downBefore.Top - 1 && Math.Abs(downAfter.Left - downBefore.Left) < 1 && Math.Abs(downAfter.Height - downBefore.Height) < .5 &&
                        Math.Abs(upAfter.Left - upBefore.Left) < .5 && Math.Abs(upAfter.Top - upBefore.Top) < .5 && Math.Abs(upAfter.Width - upBefore.Width) < .5 &&
                        serializer.Serialize(find(editor.Draft.Widget.Card("pc"), "networkUp")) == upSaved, "moving the download bar moved the upload bar");
                    editor.SetItemVisible("networkUp", false); root.UpdateLayout();
                    Require(!element("networkUp").IsVisible && element("networkDown").IsVisible && editor.Draft.Widget.Card("pc").HiddenItems.SequenceEqual(new[] { "networkUp" }) &&
                        original.Widget.Card("pc").HiddenItems.Count == 0, "hiding the upload bar in the editor was not independent of the download bar");
                    editor.Draft.Widget.Card("pc").SetSection("network", false);
                    editor.SetItemVisible("networkUp", true); root.UpdateLayout();
                    Require(editor.Draft.Widget.Card("pc").Shows("network") && element("networkUp").IsVisible && element("networkDown").IsVisible,
                        "restoring a network bar did not turn its section back on");
                    if (previewDirectory != null) Capture(root, 1220, 860, Path.Combine(previewDirectory, "widget-network-split-editor.png"));
                }, null);
                editor.Close();
            }
            report("PASS widget network split: 내려받기/올리기 are separate items at the row's left and right (gap " + gapShare.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                " of the row), initial sub-rects keep the former bar/text scale, independent move/hide, section toggle hides both, legacy layout/hidden conversion is idempotent");
        }

        private static void VerifyItemVisibility(Action<string> report)
        {
            using (Fixture fixture = new Fixture())
            {
                foreach (bool compact in new[] { false, true })
                {
                    LayoutSettings settings = LayoutSettings.Defaults();
                    settings.Mode(compact).Card("account1").SetItemVisible("header", false);
                    settings.Mode(compact).Card("account1").SetItemVisible("weekly", false);
                    settings.Mode(compact).Card("pc").SetItemVisible("cpu", false);
                    settings = settings.Copy();
                    fixture.Layout(settings, compact); fixture.Render(900, 620);
                    DashboardLayoutView layout = (DashboardLayoutView)typeof(DashboardController).GetField("_layoutView", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(fixture.Controller);
                    LayoutTile tile = layout.Tiles(compact).Single(value => value.Settings.Id == "account1");
                    Require(tile.ContentItems().Where(item => item.Id == "header" || item.Id == "weekly").All(item => !item.Element.IsVisible),
                        "hidden header or gauge was still rendered");
                    Require(!layout.Tiles(compact).Single(value => value.Settings.Id == "pc").ContentItems().Single(item => item.Id == "cpu").Element.IsVisible,
                        "hidden PC metric was still rendered");
                    if (compact)
                        Require(tile.ContentItems().Single(item => item.Id == "countdown").Element.IsVisible, "hiding a ring also hid its countdown");
                    fixture.Page(1); fixture.Render(900, 620);
                    Require(tile.ContentItems().Single(item => item.Id == "header").Element.IsVisible, "hidden item leaked into another account");
                    settings.Mode(compact).Card("account1").HiddenItems.Clear();
                    fixture.Layout(settings, compact); fixture.Render(900, 620);
                    Require(tile.ContentItems().Single(item => item.Id == "weekly").Element.IsVisible, "restored item stayed hidden");
                    Require(settings.Mode(!compact).Card("pc").ShowsItem("cpu"), "hiding changed the other mode");
                }
                LayoutSettings original = LayoutSettings.Defaults(), saved = null, restored = null;
                LayoutEditor editor = fixture.Editor(original, true, state => { }, state => saved = state);
                RenderEditor(editor, root => {
                    editor.SetItemEditing(true); root.UpdateLayout();
                    CheckBox box = Descendants<CheckBox>(root).Single(value => Convert.ToString(value.Tag) == "item-visible:subscription");
                    box.IsChecked = false; box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent)); root.UpdateLayout();
                    Require(!editor.Draft.Widget.Card("account1").ShowsItem("subscription") &&
                        original.Widget.Card("account1").ShowsItem("subscription"), "checkbox changed the saved settings instead of the draft");
                    Require(Descendants<Button>(root).Any(button => Convert.ToString(button.Tag) == "item:subscription"),
                        "hidden item cannot be selected for restoration");
                }, null);
                Require(editor.TrySave(), "hidden item settings were not saved"); editor.Close();
                LayoutEditor cancel = fixture.Editor(saved, true, state => restored = state, state => { throw new InvalidOperationException("cancel saved"); });
                RenderEditor(cancel, root => { cancel.SetItemVisible("subscription", true); root.UpdateLayout(); }, null);
                cancel.Close();
                Require(!restored.Widget.Card("account1").ShowsItem("subscription"), "cancel did not restore hidden items");
            }
            report("PASS item visibility: header/gauge/subscription/PC hide and restore, saved draft isolation, cancel, per-account/mode independence");
        }

        private static void VerifyRefreshStates(Action<string> report, string previewDirectory, string evidenceDirectory)
        {
            const string Register = "오른쪽 위 '연결 ▾'을 눌러 계정을 등록하세요.", Warning = "#FCD34D", Muted = "#A1A1AA", Green = "#2F9E7E";
            using (Fixture fixture = new Fixture())
            {
                Func<string, FrameworkElement> find = name => (FrameworkElement)fixture.Window.FindName(name);
                Func<string, string> text = name => ((TextBlock)find(name)).Text;
                Func<string, bool> shown = name => find(name).Visibility == Visibility.Visible;
                Action<AccountSnapshot, AccountSnapshot> bind = (first, second) => {
                    fixture.Accounts[0].LastSnapshot = first; fixture.Accounts[1].LastSnapshot = second;
                    fixture.Layout(LayoutSettings.Defaults(), true); fixture.Call("UpdateFooter");
                };
                Action<string, string> footer = (pattern, dot) => {
                    foreach (string prefix in new[] { "", "Compact" })
                    {
                        Require(System.Text.RegularExpressions.Regex.IsMatch(text(prefix + "FooterStatus"), "^" + pattern + "$"), "Wrong footer: " + text(prefix + "FooterStatus"));
                        RequireColor(((System.Windows.Shapes.Ellipse)find(prefix + "FooterStatusDot")).Fill, dot, "footer dot");
                    }
                };
                Action<string, string, string, string> card = (slot, identity, color, tip) => {
                    TextBlock line = (TextBlock)find("CompactAccount" + slot + "Identity");
                    Require(line.Text == identity && (tip == null ? line.ToolTip == null : Convert.ToString(line.ToolTip) == tip), "Wrong card line: " + line.Text + " / " + line.ToolTip);
                    RequireColor(line.Foreground, color, "card line of account " + slot);
                };
                AccountSnapshot good = fixture.Accounts[0].LastSnapshot, other = fixture.Accounts[1].LastSnapshot;
                const string NetworkError = "이 계정의 사용량을 갱신하지 못했습니다. 연결 상태를 확인해 주세요.", LoginError = "Claude 인증이 만료되었거나 취소되었습니다. 연결에서 다시 로그인해 주세요.";
                AccountSnapshot network = new AccountSnapshot { ProviderId = "codex", IsAuthenticated = true, Email = "person@example.test", PlanType = "plus",
                    ErrorKind = AccountErrorKind.Network, Error = NetworkError };
                AccountSnapshot login = new AccountSnapshot { ProviderId = "claude", ErrorKind = AccountErrorKind.LoginRequired, Error = LoginError };

                bind(good, other);
                footer(@"계정 사용량 \d\d:\d\d:\d\d 갱신", Green);
                RequireColor(((TextBlock)find("CompactAccount1Identity")).Foreground, Muted, "healthy card line");

                bind(network, login);
                card("1", "조회 실패 · 연결 오류", Warning, NetworkError); card("2", "조회 실패 · 다시 로그인 필요", Warning, LoginError);
                Require(!shown("CompactAccount1LoginButton") && shown("CompactAccount2LoginButton"), "A failed slot offers the wrong connect button.");
                footer(@"계정 1, 2 조회 실패 · \d\d:\d\d 시도", Warning);
                fixture.Call("SetFooterText", "계정 사용량을 확인하는 중…"); footer("계정 사용량을 확인하는 중…", Warning);
                fixture.Call("UpdateFooter");
                CheckRefreshTextFits(fixture, previewDirectory, "failed");

                bind(good, login);
                Require(text("CompactAccount1Identity").Contains(good.Email) && text("CompactAccount1SecondaryValue") == "98%", "One failure hid the other account's reading.");
                RequireColor(((TextBlock)find("CompactAccount1Identity")).Foreground, Muted, "card line after recovery");
                footer(@"계정 2 조회 실패 · \d\d:\d\d 시도", Warning);

                AccountSnapshot limited = good.ShallowCopy();
                limited.ErrorKind = AccountErrorKind.RateLimited; limited.Error = "요청 제한"; limited.RetryAfterUtc = DateTime.UtcNow.AddMinutes(10);
                bind(limited, other);
                card("1", "요청 제한 대기 · " + limited.RetryAfterUtc.Value.ToLocalTime().ToString("HH:mm") + " 이후 재확인", Muted, "요청 제한");
                Require(text("CompactAccount1SecondaryValue") == "98%", "A rate-limit wait dropped the kept reading.");
                footer(@"계정 사용량 \d\d:\d\d:\d\d 갱신", Green);

                AccountSnapshot same = good.ShallowCopy(), twin = other.ShallowCopy();
                same.RemoteAccountId = twin.RemoteAccountId = "same";
                bind(same, twin);
                footer("주의: 여러 칸에 같은 계정이 연결되어 있습니다\\.", Green);

                bind(null, null);
                foreach (string slot in new[] { "1", "2" })
                {
                    card(slot, "연결 확인 중…", Muted, null);
                    Require(text("Account" + slot + "Identity") == "연결 확인 중…" && !shown("CompactAccount" + slot + "LoginButton") &&
                        !shown("Account" + slot + "LoginButton") && !shown("Account" + slot + "Status"), "A slot without a first result asks to connect.");
                }
                fixture.Call("SetFooterText", "계정 사용량을 확인하는 중…");
                CheckRefreshTextFits(fixture, previewDirectory, "pending");

                bind(new AccountSnapshot(), null);
                card("1", Register, Muted, null);
                Require(shown("CompactAccount1LoginButton") && shown("Account1LoginButton") && text("Account1Identity") == "연결되지 않음" &&
                    text("Account1Status") == "연결 버튼으로 이 칸 전용 계정을 등록하세요." && text("CompactAccount2Identity") == "연결 확인 중…",
                    "The first result of an unconnected slot did not restore the connection entry.");
                footer(@"계정 사용량 \d\d:\d\d:\d\d 갱신", Green);
                string empty = Path.Combine(evidenceDirectory, "unlinked-" + Guid.NewGuid().ToString("N"));
                foreach (Func<IUsageAccount> create in new Func<IUsageAccount>[] { () => new ClaudeUsageAccount(empty), () => new AntigravityUsageAccount(empty) })
                    using (IUsageAccount account = create())
                    {
                        AccountSnapshot unlinked = account.RefreshAsync().GetAwaiter().GetResult();
                        bind(unlinked, other);
                        card("1", unlinked.Error, Muted, unlinked.Error);
                        Require(shown("CompactAccount1LoginButton"), "An unconnected " + account.Provider.Id + " slot lost its connect button.");
                        footer(@"계정 사용량 \d\d:\d\d:\d\d 갱신", Green);
                    }

                // The fixture has no account switcher, so the refresh throws before any slot gets a result.
                bind(null, other);
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                var context = System.Threading.SynchronizationContext.Current;
                fixture.Set("_accountOperationGate", new System.Threading.SemaphoreSlim(1, 1));
                using (var resume = new ResumeRefreshScheduler(dispatcher, () => false, () => System.Threading.Tasks.Task.FromResult(0), TimeSpan.FromSeconds(5)))
                    try
                    {
                        fixture.Set("_resumeRefresh", resume);
                        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
                        var refresh = (System.Threading.Tasks.Task)fixture.Call("RefreshAccountsAsync", false);
                        for (int wait = 0; wait < 100 && !refresh.IsCompleted; wait++) Wait(TimeSpan.FromMilliseconds(50));
                        Require(refresh.IsCompleted, "The throwing refresh did not finish."); refresh.GetAwaiter().GetResult();
                    }
                    finally { System.Threading.SynchronizationContext.SetSynchronizationContext(context); }
                Require(text("CompactAccount1Identity") == "조회 실패 · 기타 오류" && shown("CompactAccount1LoginButton") && shown("Account1LoginButton") &&
                    ReferenceEquals(fixture.Accounts[1].LastSnapshot, other), "A first refresh that throws leaves the slot pending or drops another reading.");
                footer("계정 갱신 실패: .+", Warning);
            }
            report("PASS refresh states: failed, mixed, rate-limited, duplicate, first-refresh pending, unconnected and a throwing first refresh; failed/pending text fits at 100/150%");
        }

        private static void CheckRefreshTextFits(Fixture fixture, string previewDirectory, string state)
        {
            foreach (bool compact in new[] { true, false })
                foreach (double scale in new[] { 1.0, 1.5 })
                {
                    fixture.FontScale(scale); fixture.Layout(LayoutSettings.Defaults(), compact);
                    int width = compact ? 476 : 1280, height = compact ? 1032 : 820;
                    fixture.Render(width, height);
                    if (previewDirectory != null)
                        fixture.Capture(Path.Combine(previewDirectory, "refresh-" + state + (compact ? "-widget-" : "-full-") + (scale * 100) + ".png"));
                    string prefix = compact ? "Compact" : "";
                    foreach (string name in new[] { prefix + "Account1Identity", prefix + "Account2Identity", prefix + "FooterStatus", "Account1Status", "Account2Status" })
                    {
                        TextBlock line = (TextBlock)fixture.Window.FindName(name);
                        if (!line.IsVisible) continue;
                        TextBlock free = new TextBlock { Text = line.Text, FontFamily = line.FontFamily, FontSize = line.FontSize, FontWeight = line.FontWeight };
                        TextOptions.SetTextFormattingMode(free, TextOptions.GetTextFormattingMode(line));
                        free.Measure(new Size(line.TextWrapping == TextWrapping.NoWrap ? Double.PositiveInfinity : line.ActualWidth, Double.PositiveInfinity));
                        Require(free.DesiredSize.Width <= line.ActualWidth + 1 && free.DesiredSize.Height <= line.ActualHeight + 1,
                            state + " text is cut off: " + name + " at " + scale + " needs " + free.DesiredSize + ", has " + line.RenderSize);
                    }
                    FrameworkElement status = (FrameworkElement)fixture.Window.FindName(prefix + "FooterStatus"),
                        next = (FrameworkElement)fixture.Window.FindName(compact ? "CompactAccountPageButton" : "AccountPagePreviousButton");
                    Require(status.TranslatePoint(new Point(status.ActualWidth, 0), fixture.Root).X <= next.TranslatePoint(new Point(0, 0), fixture.Root).X,
                        "The footer text runs under the page button at " + scale);
                }
            fixture.FontScale(1.5);
        }

        // The Claude card with resets from Chrome, without any list and with a listed none, beside a Codex card.
        private static void VerifyClaudeResets(Action<string> report, string previewDirectory)
        {
            List<string> cut = new List<string>();
            using (Fixture fixture = new Fixture())
            {
                Func<string, TextBlock> find = name => (TextBlock)fixture.Window.FindName(name);
                AccountSnapshot claude = fixture.Accounts[1].LastSnapshot;
                claude.ProviderId = AccountProviders.Claude.Id; claude.ResetCredits = new List<ResetCreditInfo>(); claude.ResetCreditCount = null;
                fixture.Accounts[1].Client = new UnsupportedUsageAccount(AccountProviders.Claude);
                DateTime read = DateTime.UtcNow.AddMinutes(-20);
                ResetInventory two = new ResetInventory { CheckedAtUtc = read, Credits = new List<ResetCreditInfo> {
                    new ResetCreditInfo { Title = "Fable 초기화", ExpiresAt = DateTime.Now.AddDays(75).AddHours(10), Clears = new List<string> { "five_hour", "seven_day_overage_included" } },
                    new ResetCreditInfo { Title = "전체 초기화", ExpiresAt = DateTime.Now.AddDays(11).AddHours(10).AddMinutes(30), Clears = new List<string> { "five_hour", "seven_day" } } } };
                foreach (var state in new[] { Tuple.Create("two", two, "초기화권 2개 보유", "초기화권 2개 · 11일 10시간 남음"),
                    Tuple.Create("unknown", (ResetInventory)null, "초기화권 확인 필요", "초기화권 확인 필요"),
                    Tuple.Create("none", new ResetInventory { CheckedAtUtc = read, Credits = new List<ResetCreditInfo>() }, "초기화권 없음", "초기화권 없음") })
                    foreach (string layout in new[] { "full", "widget", "widget-initial" })
                        foreach (double scale in new[] { 1.0, 1.5 })
                            foreach (int width in layout == "full" ? new[] { 1280, 900 } : new[] { 476, 320 })
                            {
                                bool compact = layout != "full";
                                claude.ChromeResets = state.Item2;
                                fixture.FontScale(scale); fixture.Layout(layout == "widget-initial" ? LayoutSettings.Initial() : LayoutSettings.Defaults(), compact);
                                fixture.Render(width, compact ? 1032 : 820); fixture.Render(width, compact ? 1032 : 820);
                                string where = state.Item1 + "-" + layout + "-" + width + "-" + scale * 100;
                                // The preset item positions put both lines into one row, where a narrow card words them shorter.
                                string shown = find("CompactAccount2ResetValue").Text;
                                Require(find("Account2ResetCreditsValue").Text == state.Item3 && (layout == "widget-initial" ? shown.Length > 0 && state.Item4.StartsWith(shown) : shown == state.Item4),
                                    "Wrong Claude reset text: " + find("Account2ResetCreditsValue").Text + " / " + find("CompactAccount2ResetValue").Text);
                                foreach (string name in compact ? new[] { "CompactAccount2ResetValue", "CompactAccount2SubscriptionValue" } :
                                    new[] { "Account2ResetCreditsValue", "Account2ResetCreditsDetail", "Account2SubscriptionValue" })
                                {
                                    TextBlock line = find(name);
                                    TextBlock free = new TextBlock { Text = line.Text, FontFamily = line.FontFamily, FontSize = line.FontSize, FontWeight = line.FontWeight, Padding = line.Padding };
                                    TextOptions.SetTextFormattingMode(free, TextOptions.GetTextFormattingMode(line));
                                    free.Measure(new Size(line.TextWrapping == TextWrapping.NoWrap ? Double.PositiveInfinity : line.ActualWidth, Double.PositiveInfinity));
                                    if (!line.IsVisible || free.DesiredSize.Width > line.ActualWidth + 1 || free.DesiredSize.Height > line.ActualHeight + 1)
                                        cut.Add(where + " " + name + " needs " + free.DesiredSize + ", has " + line.RenderSize);
                                }
                                if (previewDirectory != null) fixture.Capture(Path.Combine(previewDirectory, "resets-" + where + ".png"));
                            }
            }
            Require(cut.Count == 0, "Claude reset texts are cut off:\n" + String.Join("\n", cut));
            report("PASS Claude resets: two resets, unknown and listed none fit the full and widget cards (automatic and initial layout) at normal and narrow widths, 100/150%");
        }

        // The text size really drawn: the font size times every layout and render transform up to the window root.
        private static Size DrawnFont(TextBlock text, Visual root)
        {
            GeneralTransform transform = text.TransformToAncestor(root);
            Point origin = transform.Transform(new Point());
            return new Size(text.FontSize * (transform.Transform(new Point(1, 0)) - origin).Length, text.FontSize * (transform.Transform(new Point(0, 1)) - origin).Length);
        }

        private static Rect Drawn(FrameworkElement element, Visual root) { return element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize)); }

        private static LayoutItemSettings Item(string id, double x, double y, double width, double height)
        { return new LayoutItemSettings { Id = id, X = x, Y = y, Width = width, Height = height }; }

        // Item positions a user saved at 476x1031 with 150% text: Claude (2), Antigravity (3) and, on the second page, Codex (1).
        private static LayoutSettings UserWidgetLayout()
        {
            LayoutSettings settings = LayoutSettings.Defaults();
            LayoutModeSettings widget = settings.Widget;
            widget.Cards = new[] { "account2", "account3", "account1", "account4", "pc" }.Select(widget.Card).ToList();
            foreach (LayoutCardSettings card in widget.Cards) card.Size = 0;
            widget.Card("account4").Visible = false;
            widget.Card("account2").ItemLayouts = new List<LayoutItemSettings> { Item("header", 0, 0, 1, .2196), Item("weekly", 0, .2609, .3036, .6147), Item("short", .3065, .2609, .3198, .5858),
                Item("countdown", .6264, .3219, .3736, .4925), Item("subscription", .0796, .9005, .4919, .0995), Item("credits", .6867, .9005, .2530, .0995) };
            widget.Card("account3").ItemLayouts = new List<LayoutItemSettings> { Item("header", 0, 0, 1, .1852), Item("weekly", 0, .2415, .3097, .5434), Item("short", .3097, .2415, .3097, .5434),
                Item("countdown", .6132, .2557, .3868, .4886), Item("subscription", .0514, .8544, .5165, .1044), Item("credits", .6633, .8544, .2866, .1127) };
            widget.Card("account1").ItemLayouts = new List<LayoutItemSettings> { Item("header", 0, .0046, 1, .1955), Item("weekly", .0108, .2150, .3727, .7044),
                Item("countdown", .3835, .3071, .6165, .5202), Item("subscription", 0, .9194, .5064, .0806), Item("credits", .5422, .9194, .4578, .0806) };
            widget.Card("account1").HiddenItems.Add("short");
            widget.Card("pc").ItemLayouts = LayoutSettings.Initial().Widget.Card("pc").ItemLayouts;
            return settings;
        }

        // The same cards after their user enlarged the tiny resets as far as the v1.11.21 editor allowed: still below the subscription.
        private static LayoutSettings EnlargedWidgetLayout()
        {
            LayoutSettings settings = UserWidgetLayout();
            Action<string, LayoutItemSettings> place = (card, item) => { var items = settings.Widget.Card(card).ItemLayouts; items.RemoveAll(value => value.Id == item.Id); items.Add(item); };
            place("account2", Item("subscription", 0, .9005, .4495, .0995)); place("account2", Item("credits", .5895, .9196, .4105, .0804));
            place("account3", Item("subscription", 0, .8956, .4720, .1044)); place("account3", Item("credits", .7256, .8873, .2744, .1127));
            return settings;
        }

        private static DashboardLayoutView View(Fixture fixture)
        { return (DashboardLayoutView)typeof(DashboardController).GetField("_layoutView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(fixture.Controller); }

        // Claude, Antigravity and Codex in slots 2, 3 and 1, each with the given resets and subscription.
        private sealed class CardState
        {
            internal string Name;
            internal int? Count = 0;                    // null: the provider gave no answer
            internal TimeSpan? Left;
            internal string Kind = "renewal", Plan;     // null kind: no date
            internal int Days = 28;
            internal bool Stale, SignedOut;
            internal void Apply(Fixture fixture)
            {
                foreach (AccountState account in fixture.Accounts.Take(3))
                {
                    AccountProvider provider = account.Number == 2 ? AccountProviders.Claude : account.Number == 3 ? AccountProviders.Antigravity : AccountProviders.Codex;
                    AccountSnapshot snapshot = account.LastSnapshot;
                    if (account.Client.Provider.Id != provider.Id) account.Client = new UnsupportedUsageAccount(provider);
                    snapshot.ProviderId = provider.Id; snapshot.IsAuthenticated = !SignedOut;
                    List<ResetCreditInfo> credits = Enumerable.Range(0, Count ?? 0).Select(n => new ResetCreditInfo { Title = "전체 초기화",
                        ExpiresAt = Left.HasValue ? (DateTime?)DateTime.Now.Add(Left.Value).AddSeconds(30) : null, Clears = new List<string> { "seven_day" } }).ToList();
                    snapshot.ResetCreditCount = provider == AccountProviders.Claude ? null : Count; snapshot.ResetCredits = credits;
                    snapshot.ChromeResets = provider != AccountProviders.Claude || !Count.HasValue ? null : new ResetInventory { CheckedAtUtc = DateTime.UtcNow.AddMinutes(-3), Credits = credits };
                    snapshot.Subscription = Kind == null ? null : new AccountSubscriptionInfo { Date = DateTime.Today.AddDays(Days), Kind = Kind, NextPlan = Plan, IsStale = Stale, CheckedAt = DateTime.Now };
                }
            }
        }

        // The size of both lines of a widget card must be what their boxes state, whatever they say, and each must be complete,
        // inside the card and clear of everything else on it. sizes keeps the first (short) state of each cell.
        private static void CheckCardLines(Visual root, LayoutTile tile, string where, Dictionary<string, double> sizes, List<string> failures)
        {
            Rect inner = tile.Card.TransformToAncestor(root).TransformBounds(CardContentLayout.InnerBounds(tile));
            List<LayoutContentItem> items = tile.ContentItems().Where(item => item.Element.IsVisible && item.Element.ActualWidth > 0).ToList();
            var drawn = new Dictionary<string, double>();
            foreach (LayoutContentItem item in items.Where(value => value.Id == "credits" || value.Id == "subscription"))
            {
                TextBlock line = (TextBlock)item.Element;
                string name = where + " " + tile.Settings.Id + " " + item.Id + " '" + line.Text + "'";
                Size font = DrawnFont(line, root);
                Rect bounds = Drawn(line, root);
                drawn[item.Id] = font.Height;
                if (Math.Abs(font.Width / font.Height - 1) > 0.01) failures.Add(name + " is distorted: " + font);
                string key = tile.Settings.Id + item.Id;
                if (!sizes.ContainsKey(key)) sizes.Add(key, font.Height);
                if (Math.Abs(font.Height / sizes[key] - 1) > 0.01)
                    failures.Add(name + " is drawn at " + font.Height.ToString("0.0") + "px instead of " + sizes[key].ToString("0.0") + "px");
                TextBlock free = new TextBlock { Text = line.Text, FontFamily = line.FontFamily, FontSize = line.FontSize, FontWeight = line.FontWeight, Padding = line.Padding };
                TextOptions.SetTextFormattingMode(free, TextOptions.GetTextFormattingMode(line));
                free.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
                if (free.DesiredSize.Width > line.ActualWidth + 1 || free.DesiredSize.Height > line.ActualHeight + 1) failures.Add(name + " is cut off");
                if (bounds.Left < inner.Left - 1 || bounds.Right > inner.Right + 1 || bounds.Top < inner.Top - 1 || bounds.Bottom > inner.Bottom + 1)
                    failures.Add(name + " leaves its card: " + bounds + " / " + inner);
                IEnumerable<FrameworkElement> others = items.Where(value => value != item && value.Id != "header").Select(value => value.Element)
                    .Concat(Descendants<FrameworkElement>(tile.Header).Where(value => value.IsVisible && (value is TextBlock || value is Button)));
                foreach (FrameworkElement other in others)
                {
                    Rect overlap = Rect.Intersect(bounds, Drawn(other, root));
                    if (!overlap.IsEmpty && overlap.Width > 1 && overlap.Height > 1) failures.Add(name + " overlaps " + other.Name + other.GetType().Name + " by " + overlap.Size);
                }
            }
            if (drawn.Count < 2) { failures.Add(where + " " + tile.Settings.Id + " does not show both lines"); return; }
            LayoutItemSettings credits = tile.Settings.ItemLayouts.FirstOrDefault(item => item.Id == "credits"), subscription = tile.Settings.ItemLayouts.FirstOrDefault(item => item.Id == "subscription");
            double expected = credits == null || subscription == null ? 1 : Math.Max(1, credits.Height / subscription.Height);
            if (Math.Abs(drawn["credits"] / drawn["subscription"] / expected - 1) > 0.015)
                failures.Add(where + " " + tile.Settings.Id + " draws the resets at " + drawn["credits"].ToString("0.0") + "px beside a subscription at " + drawn["subscription"].ToString("0.0") + "px");
        }

        private static readonly CardState[] TextStates = {
            new CardState { Name = "none" },
            new CardState { Name = "signed-out", SignedOut = true },
            new CardState { Name = "two", Count = 2, Left = new TimeSpan(1, 9, 30, 0) },
            new CardState { Name = "longest", Count = 12, Left = new TimeSpan(75, 23, 30, 0), Kind = "change", Plan = "prolite", Days = 25 },
            new CardState { Name = "unknown-chip", Count = null, Kind = null },
            new CardState { Name = "hours-stale-change", Count = 12, Left = new TimeSpan(23, 59, 0), Kind = "change", Plan = "prolite", Days = 25, Stale = true },
            new CardState { Name = "unknown", Count = null },
            new CardState { Name = "twelve", Count = 12, Left = new TimeSpan(75, 23, 30, 0) },
            new CardState { Name = "twelve-chip", Count = 12, Left = new TimeSpan(75, 23, 30, 0), Kind = null },
            new CardState { Name = "hours", Count = 1, Left = new TimeSpan(23, 59, 0) },
            new CardState { Name = "minutes", Count = 3, Left = new TimeSpan(0, 59, 0) },
            new CardState { Name = "count-only", Count = 12 },
            new CardState { Name = "none-change", Kind = "change", Plan = "plus", Days = 25 },
            new CardState { Name = "two-end-today", Count = 2, Left = new TimeSpan(1, 9, 30, 0), Kind = "end", Days = 0 },
            new CardState { Name = "twelve-end", Count = 12, Left = new TimeSpan(75, 23, 30, 0), Kind = "end", Days = 362 },
            new CardState { Name = "twelve-period", Count = 12, Left = new TimeSpan(75, 23, 30, 0), Kind = "period", Days = 362 },
            new CardState { Name = "twelve-stale", Count = 12, Left = new TimeSpan(75, 23, 30, 0), Stale = true },
            new CardState { Name = "none-stale-change", Kind = "change", Plan = "prolite", Days = 25, Stale = true } };

        // v1.11.21 drew "초기화권 2개 · 1일 9시간 남음" at half size: an item with a saved position was scaled until it fitted the box saved with
        // a shorter text, and no check looked at the drawn size.
        private static void VerifyDrawnTextSize(Action<string> report, string previewDirectory)
        {
            List<string> failures = new List<string>(), measured = new List<string>();
            using (Fixture fixture = new Fixture())
            {
                Func<string, TextBlock> find = name => (TextBlock)fixture.Window.FindName(name);
                Action<LayoutSettings, bool> capture = (settings, compact) => {
                    foreach (LayoutTile tile in View(fixture).Tiles(compact).Where(item => item.Card.IsVisible)) tile.Settings.ItemLayouts = CardContentLayout.Capture(tile);
                };
                foreach (string layout in new[] { "user", "user-enlarged", "initial", "automatic", "captured", "full-automatic", "full-captured" })
                    foreach (double scale in new[] { 1.5, 1.0 })
                        foreach (int width in layout.StartsWith("full") ? new[] { 1280, 900 } : new[] { 476, 320 })
                        {
                            bool compact = !layout.StartsWith("full");
                            int height = compact ? 1031 : 820;
                            LayoutSettings settings = layout == "user" ? UserWidgetLayout() : layout == "user-enlarged" ? EnlargedWidgetLayout() : layout == "initial" ? LayoutSettings.Initial() : LayoutSettings.Defaults();
                            fixture.FontScale(scale); TextStates[0].Apply(fixture);
                            for (int page = 0; page < 2; page++)
                            {
                                fixture.Layout(settings, compact); fixture.Page(page); fixture.Render(width, height);
                                if (layout.EndsWith("captured")) capture(settings, compact);
                                // Queued render work that is never drained makes the next editor check take a minute.
                                Pump();
                                string saved = settings.ToJson();
                                var sizes = new Dictionary<string, double>(); var cards = new Dictionary<string, Rect>();
                                foreach (CardState state in TextStates.Take(layout == "user" ? TextStates.Length : 6))
                                {
                                    // Moving a line queues one more arrange. The window runs it before the next frame, so only the settled state is ever seen.
                                    state.Apply(fixture); fixture.Layout(settings, compact); fixture.Page(page); fixture.Render(width, height); Pump();
                                    string where = layout + " " + width + " " + scale * 100 + "% " + state.Name;
                                    foreach (LayoutTile tile in View(fixture).Tiles(compact).Where(item => item.Card.IsVisible && item.Settings.Id != "pc" && item.Settings.Id != "account4"))
                                    {
                                        if (compact)
                                        {
                                            CheckCardLines(fixture.Root, tile, where, sizes, failures);
                                            if (!cards.ContainsKey(tile.Settings.Id)) cards.Add(tile.Settings.Id, tile.Bounds);
                                            if (cards[tile.Settings.Id] != tile.Bounds) failures.Add(where + " changed the card " + tile.Settings.Id);
                                            if (layout == "user" && width == 476 && scale == 1.5)
                                                measured.Add(state.Name + " " + tile.Settings.Id + ": " + String.Join(" | ", tile.ContentItems().Where(item => item.Id == "credits" || item.Id == "subscription")
                                                    .Select(item => "'" + ((TextBlock)item.Element).Text + "' " + DrawnFont((TextBlock)item.Element, fixture.Root).Height.ToString("0.0") + "px")));
                                            continue;
                                        }
                                        string prefix = Object.ReferenceEquals(tile.Card, fixture.First.Container) ? "Account1" : "Account2";
                                        foreach (string name in new[] { "ResetCreditsValue", "ResetCreditsDetail", "SubscriptionValue" })
                                        {
                                            TextBlock text = find(prefix + name);
                                            Rect bounds = Drawn(text, fixture.Root), card = Drawn(tile.Card, fixture.Root);
                                            double font = DrawnFont(text, fixture.Root).Height;
                                            string key = tile.Settings.Id + name;
                                            if (!sizes.ContainsKey(key)) sizes.Add(key, font);
                                            // A signed-out card has fewer rows, so the whole automatic card is drawn a little larger.
                                            if (font / sizes[key] < 0.99 || font / sizes[key] > (state.SignedOut && layout == "full-automatic" ? 1.15 : 1.01))
                                                failures.Add(where + " " + key + " is drawn at " + font.ToString("0.0") + "px instead of " + sizes[key].ToString("0.0") + "px");
                                            if (!card.Contains(bounds)) failures.Add(where + " " + key + " leaves its card");
                                        }
                                    }
                                    if (settings.ToJson() != saved) failures.Add(where + " rewrote the saved positions");
                                    if (previewDirectory != null && layout.StartsWith("user") && width == 476 && scale == 1.5)
                                        fixture.Capture(Path.Combine(previewDirectory, "text-size-" + layout + "-476-150-page" + (page + 1) + "-" + state.Name + ".png"));
                                }
                            }
                        }
                VerifyDrawnBlockSize(fixture, failures);
            }
            VerifyEqualLines(report);
            VerifyWindowsWidgetTextSize(failures);
            if (previewDirectory != null) File.WriteAllLines(Path.Combine(previewDirectory, "text-size-user-476-150.txt"), measured);
            Require(failures.Count == 0, failures.Count + " card texts are drawn at a size their content decides:\n" + String.Join("\n", failures.Take(60)));
            VerifyLineEditing(report);
            report("PASS drawn text size: resets and subscription of Claude, Antigravity and Codex keep the size of their saved boxes in every state at 476/320 widths and 100/150% text, complete, inside the card and without overlap; full cards at 1280/900 and the Windows widget too");
            report("PASS drawn block size: weekly ring, calendar, status and PC readings keep their text size when a model limit line, an error or a device comes and goes");
        }

        // Two lines of the same width without room for both took turns being shortened: the layout never came to rest.
        private static void VerifyEqualLines(Action<string> report)
        {
            using (Fixture fixture = new Fixture())
                foreach (double scale in new[] { 1.0, 1.5 })
                    foreach (int width in new[] { 476, 440, 400 })
                    {
                        fixture.FontScale(scale); TextStates[0].Apply(fixture);
                        fixture.Layout(EnlargedWidgetLayout(), true); fixture.Render(width, 1031); Pump();
                        LayoutTile tile = View(fixture).Tiles(true).First(item => item.Settings.Id == "account2");
                        List<TextBlock> lines = tile.ContentItems().Where(item => item.Line).Select(item => (TextBlock)item.Element).ToList();
                        int changes = 0;
                        EventHandler changed = delegate { if (++changes > 60) throw new InvalidOperationException("equally wide lines keep swapping their wordings at " + width + " " + scale * 100 + "%"); };
                        var text = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
                        foreach (TextBlock line in lines) text.AddValueChanged(line, changed);
                        try
                        {
                            foreach (TextBlock line in lines) CardLine.Show(line, new[] { 30, 26, 22, 18, 14, 10, 6 }.Select(length => new string('0', length)).ToArray());
                            fixture.Root.UpdateLayout(); Pump();
                        }
                        finally { foreach (TextBlock line in lines) text.RemoveValueChanged(line, changed); }
                        string rest = String.Join("/", lines.Select(line => line.Text));
                        fixture.Root.UpdateLayout(); Pump();
                        Require(lines.Count == 2 && lines.Any(line => line.Text.Length < 30) && rest == String.Join("/", lines.Select(line => line.Text)), "equally wide lines did not settle: " + rest);
                    }
            report("PASS equal lines: two equally wide lines without room for both settle on one wording each");
        }

        // Items whose height, not width, follows the content.
        private static void VerifyDrawnBlockSize(Fixture fixture, List<string> failures)
        {
            TextStates[0].Apply(fixture);
            AccountSnapshot claude = fixture.Accounts[1].LastSnapshot;
            var fable = new List<RateWindow> { new RateWindow { Name = "Fable", UsedPercent = 23, RemainingPercent = 77, DurationMinutes = 10080, ResetsAt = DateTime.Now.AddDays(3) } };
            foreach (string layout in new[] { "user", "initial", "captured", "full-captured" })
                foreach (double scale in new[] { 1.5, 1.0 })
                    foreach (int width in layout.StartsWith("full") ? new[] { 1280, 900 } : new[] { 476, 320 })
                        foreach (bool savedWithLine in new[] { true, false })
                        {
                            bool compact = !layout.StartsWith("full");
                            LayoutSettings settings = layout == "user" ? UserWidgetLayout() : layout == "initial" ? LayoutSettings.Initial() : LayoutSettings.Defaults();
                            string prefix = (compact ? "CompactAccount" : "Account") + (layout == "user" ? 1 : 2);
                            Func<string, double> size = name => DrawnFont((TextBlock)fixture.Window.FindName(prefix + name), fixture.Root).Height;
                            string[] names = compact ? new[] { "SecondaryValue", "SecondaryName" } : new[] { "SecondaryValue", "SecondaryReset", "CalendarTitle", "WeeklyUsageValue" };
                            Action show = () => { fixture.Layout(settings, compact); fixture.Render(width, compact ? 1031 : 820); };
                            Pump(); fixture.FontScale(scale); claude.ScopedLimits = savedWithLine ? fable : null; claude.UsageError = null; claude.Error = null; show();
                            if (layout.EndsWith("captured"))
                                foreach (LayoutTile tile in View(fixture).Tiles(compact).Where(item => item.Card.IsVisible)) tile.Settings.ItemLayouts = CardContentLayout.Capture(tile);
                            show();
                            double[] before = names.Select(size).ToArray();
                            foreach (bool line in new[] { !savedWithLine, savedWithLine })
                            {
                                claude.ScopedLimits = line ? fable : null; show();
                                for (int n = 0; n < names.Length; n++)
                                    if (Math.Abs(size(names[n]) / before[n] - 1) > 0.03)
                                        failures.Add(layout + " " + width + " " + scale * 100 + "% saved " + (savedWithLine ? "with" : "without") + " the Fable line, now " + (line ? "with" : "without") + ": " + names[n] + " " + size(names[n]).ToString("0.0") + "px instead of " + before[n].ToString("0.0") + "px");
                                if (compact)
                                {
                                    LayoutTile tile = View(fixture).Tiles(true).Single(item => item.Settings.Id == "account2");
                                    CheckCardLines(fixture.Root, tile, layout + " fable " + line, new Dictionary<string, double>(), failures);
                                }
                            }
                            claude.ScopedLimits = null;
                            if (compact || !savedWithLine) continue;
                            // A one-line status saved with the card, then a long error.
                            claude.UsageError = "x"; settings = LayoutSettings.Defaults(); show();
                            foreach (LayoutTile tile in View(fixture).Tiles(false).Where(item => item.Card.IsVisible)) tile.Settings.ItemLayouts = CardContentLayout.Capture(tile);
                            show();
                            TextBlock status = (TextBlock)fixture.Window.FindName(prefix + "Status");
                            double oneLine = DrawnFont(status, fixture.Root).Height, calendar = size("CalendarTitle");
                            claude.UsageError = null; claude.Error = "이 계정의 사용량을 갱신하지 못했습니다. 연결 상태를 확인해 주세요. 잠시 뒤 자동으로 다시 시도합니다. 같은 오류가 이어지면 다시 로그인해 주세요."; show();
                            Rect bounds = Drawn(status, fixture.Root), card = Drawn(fixture.Second.Container, fixture.Root);
                            if (Math.Abs(DrawnFont(status, fixture.Root).Height / oneLine - 1) > 0.01 || Math.Abs(size("CalendarTitle") / calendar - 1) > 0.01 || !card.Contains(bounds) || Convert.ToString(status.ToolTip) != claude.Error)
                                failures.Add("full " + width + " " + scale * 100 + "% long error: status " + DrawnFont(status, fixture.Root).Height.ToString("0.0") + "px instead of " + oneLine.ToString("0.0") + "px, calendar " + size("CalendarTitle").ToString("0.0") + "/" + calendar.ToString("0.0") + ", " + bounds + " in " + card + ", tooltip " + status.ToolTip);
                            claude.Error = null; fixture.Layout(LayoutSettings.Defaults(), false); fixture.Render(width, 820);
                            if (status.ToolTip != null || !Double.IsPositiveInfinity(status.MaxHeight)) failures.Add("an automatic card kept the line limit of its status");

                            // Devices beside a saved PC card come and go, also across the switch to two columns.
                            Func<int, SystemSnapshot> system = disks => {
                                SystemSnapshot value = new SystemSnapshot { CpuPercent = 28, MemoryPercent = 63, MemoryUsedGb = 20, MemoryTotalGb = 32 };
                                value.Gpus.Add(new GpuSnapshot { Key = "gpu:0", Name = "예시 GPU", Percent = 41 });
                                for (int n = 0; n < disks; n++) value.Disks.Add(new DiskSnapshot { Index = n, Key = "disk:" + n, Name = "디스크 " + n, Percent = 12, Detail = "예시 SSD" });
                                value.Networks.Add(new NetworkSnapshot { Key = "network:0", Name = "네트워크", Connected = true, Percent = 4 });
                                return value;
                            };
                            foreach (int disks in new[] { 1, 2, 3 })
                            {
                                settings = LayoutSettings.Defaults(); fixture.UpdatePc(system(disks)); show();
                                LayoutTile pc = View(fixture).Tiles(false).Single(item => item.Settings.Id == "pc");
                                pc.Settings.ItemLayouts = CardContentLayout.Capture(pc); show();
                                Func<double> cpu = () => DrawnFont(Descendants<TextBlock>(pc.ContentItems().Single(item => item.Id == "cpu").Element).First(text => text.Text == "CPU"), fixture.Root).Height;
                                double normal = cpu();
                                foreach (int now in new[] { disks - 1, disks + 1, disks })
                                {
                                    fixture.UpdatePc(system(now)); fixture.Render(width, 820);
                                    // Crossing to two columns can only enlarge a cell that was wider than half the card.
                                    if (Math.Abs(cpu() / normal - 1) > 0.02)
                                        failures.Add("full " + width + " " + scale * 100 + "% PC card saved with " + disks + " disks, now " + now + ": " + cpu().ToString("0.0") + "px instead of " + normal.ToString("0.0") + "px");
                                }
                            }
                            fixture.UpdatePc(false);
                        }
        }

        // The Win+W picture draws the same cards at 300 DIPs and three heights.
        private static void VerifyWindowsWidgetTextSize(List<string> failures)
        {
            using (Fixture fixture = new Fixture())
            using (WindowsWidgetRenderer renderer = new WindowsWidgetRenderer())
            {
                FrameworkElement root = (FrameworkElement)renderer.Window.FindName("CompactLayout");
                while (VisualTreeHelper.GetParent(root) is FrameworkElement) root = (FrameworkElement)VisualTreeHelper.GetParent(root);
                foreach (string id in new[] { "account2", "account3", "account1" })
                    foreach (string layout in new[] { "user", "automatic" })
                        foreach (double scale in new[] { 1.0, 1.5 })
                        {
                            LayoutSettings settings = layout == "user" ? UserWidgetLayout() : LayoutSettings.Defaults();
                            foreach (LayoutCardSettings card in settings.Widget.Cards) card.Visible = card.Id == id;
                            Pump();
                            var sizes = WindowsWidgetRenderer.Heights.ToDictionary(height => height, height => new Dictionary<string, double>());
                            foreach (CardState state in TextStates.Where(state => !state.SignedOut).Take(5))
                            {
                                state.Apply(fixture); foreach (AccountState account in fixture.Accounts) account.LastSnapshot.UpdatedAt = DateTime.Now;
                                renderer.Render(fixture.Accounts.Where(account => "account" + account.Number == id), settings, null, scale, DateTime.UtcNow);
                                foreach (int height in WindowsWidgetRenderer.Heights)
                                {
                                    root.Measure(new Size(300, height)); root.Arrange(new Rect(0, 0, 300, height)); root.UpdateLayout();
                                    LayoutTile tile = renderer.Layout.Tiles(true).Single(item => item.Card.IsVisible);
                                    CheckCardLines(root, tile, "Win+W " + height + " " + layout + " " + scale * 100 + "% " + state.Name, sizes[height], failures);
                                }
                            }
                        }
            }
        }

        // What the editor saves is the size the user chose, never the size or width of the text shown at that moment.
        private static void VerifyLineEditing(Action<string> report)
        {
            using (Fixture fixture = new Fixture())
            {
                LayoutSettings original = UserWidgetLayout(), accepted = null;
                string untouched = original.ToJson();
                CardState two = TextStates.Single(state => state.Name == "two"), none = TextStates[0], longest = TextStates.Single(state => state.Name == "longest");
                two.Apply(fixture); fixture.FontScale(1.5); fixture.Layout(original, true); fixture.Render(476, 1031);
                LayoutEditor editor = fixture.Editor(original, true, state => { }, state => accepted = state);
                RenderEditor(editor, root => {
                    editor.SetItemEditing(true); root.UpdateLayout();
                    Func<LayoutTile> tile = () => View(fixture).Tiles(true).Single(item => item.Settings.Id == "account2" && item.Card.IsVisible);
                    Func<string, LayoutItemSettings> saved = id => editor.Draft.Widget.Card("account2").ItemLayouts.Single(item => item.Id == id);
                    Func<string, FrameworkElement> element = id => tile().ContentItems().Single(item => item.Id == id).Element;
                    Func<string, double> font = id => DrawnFont((TextBlock)element(id), fixture.Root).Height;
                    Func<string, string, Thumb> handle = (kind, id) => Descendants<Thumb>(Descendants<LayoutContentAdorner>(root).Single()).Single(thumb => Convert.ToString(thumb.Tag) == kind + ":" + id);
                    Action<CardState> say = state => { state.Apply(fixture); fixture.Call("BindAccountPage"); root.UpdateLayout(); };
                    double height = saved("credits").Height, neighbour = saved("subscription").Height, size = font("credits");
                    string others = String.Join("|", editor.Draft.Widget.Cards.SelectMany(card => card.ItemLayouts).Where(item => item.Id != "credits").Select(item => item.X + "," + item.Y + "," + item.Width + "," + item.Height));
                    Descendants<LayoutContentAdorner>(root).Single().ReadModifiers = () => ModifierKeys.Alt;
                    // The Korean fallback font of a CI runner is wider, so " 남음" or the hours may be dropped there.
                    Require(((TextBlock)element("credits")).Text.StartsWith("초기화권 2개 · 1일"), "The user's row has no room for the count and time left: " + ((TextBlock)element("credits")).Text);
                    // Moving up out of the shared row, with the text changing between the moves.
                    foreach (CardState state in new[] { two, longest, none, two, longest, none })
                    {
                        say(state);
                        Rect before = Drawn(element("credits"), root);
                        DragItem(root, handle("move", "credits"), 0, -3);
                        Require(Math.Abs(saved("credits").Height - height) < 0.000001 && Math.Abs(font("credits") / size - 1) < 0.001, "Moving a line after its text changed altered its size: " + saved("credits").Height + "/" + height);
                        Require(Math.Abs(Drawn(element("credits"), root).Top - before.Top + 3) < 1, "A moved line did not follow the pointer.");
                    }
                    Require(others == String.Join("|", editor.Draft.Widget.Cards.SelectMany(card => card.ItemLayouts).Where(item => item.Id != "credits").Select(item => item.X + "," + item.Y + "," + item.Width + "," + item.Height)), "Moving one line changed other saved items.");
                    // A deliberate resize sets the size for every later text, also when the long text already reaches the card edge.
                    foreach (double change in new[] { 0.2, -0.1 })
                    {
                        say(two); height = saved("credits").Height; size = font("credits");
                        Rect shown = Drawn(element("credits"), root);
                        DragItem(root, handle("resize", "credits"), shown.Width * change, shown.Height * change);
                        double factor = saved("credits").Height / height;
                        Require(Math.Abs(factor - 1 - change) < 0.05, "The resize handle did not change the size of a long line: " + factor + " for " + change);
                        foreach (CardState state in new[] { two, none, longest })
                        { say(state); Require(Math.Abs(font("credits") / size / factor - 1) < 0.01, "A resized line is not drawn at its new size: " + state.Name + " " + font("credits") + " / " + size * factor); }
                    }
                    // Beside the subscription the resets stop at its size.
                    say(two); editor.EditItem("credits", 0.6, 0.8805, 0.35, 0.1195); root.UpdateLayout();
                    Rect large = Drawn(element("credits"), root);
                    Require(font("credits") > font("subscription") * 1.15, "The line was not enlarged beside its neighbour.");
                    DragItem(root, handle("resize", "credits"), large.Width * -0.5, large.Height * -0.5);
                    Require(Math.Abs(font("credits") / font("subscription") - 1) < 0.01 && Math.Abs(saved("credits").Height / neighbour - 1) < 0.01,
                        "The resets were resized below the subscription beside them: " + font("credits") + " / " + font("subscription"));
                    Require(saved("subscription").Height == neighbour, "Resizing one line changed its neighbour.");
                    // Magnetic lines meet the text as it is drawn.
                    say(two); Descendants<LayoutContentAdorner>(root).Single().ReadModifiers = () => ModifierKeys.None;
                    editor.EditItem("credits", 0.5, 0.05, 0.3, 0.08); root.UpdateLayout();
                    double edge = tile().Card.TransformToAncestor(root).TransformBounds(CardContentLayout.InnerBounds(tile())).Right;
                    DragItem(root, handle("move", "credits"), edge - Drawn(element("credits"), root).Right - 3, 0);
                    Require(Math.Abs(Drawn(element("credits"), root).Right - edge) < 1, "A long line did not snap to the card edge.");
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "카드 안쪽 모두 원래대로").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
                    Require(((TextBlock)element("credits")).Text == "초기화권 2개 · 1일 9시간 남음" && ((TextBlock)element("credits")).RenderTransform.Value.IsIdentity, "The automatic layout kept a shortened line.");
                    editor.EditItem("credits", 0.6, 0.85, 0.3, 0.1); root.UpdateLayout();
                }, null, 1220, 1200);
                Require(editor.TrySave() && original.ToJson() == untouched, "The edited lines were not saved, or editing changed the settings in use."); editor.Close();
                string kept = accepted.ToJson();
                foreach (CardState state in new[] { longest, none, two })
                {
                    state.Apply(fixture); fixture.Layout(accepted, true); fixture.Render(476, 1031);
                    LayoutSettings again = null;
                    LayoutEditor reopened = fixture.Editor(accepted, true, value => { }, value => again = value);
                    RenderEditor(reopened, root => { reopened.SetItemEditing(true); root.UpdateLayout(); }, null);
                    Require(reopened.TrySave() && CanonicalJson(again.ToJson()) == CanonicalJson(kept), "Opening and saving the editor with another text changed the saved positions."); reopened.Close();
                    LayoutSettings restored = null;
                    LayoutEditor cancelled = fixture.Editor(accepted, true, value => restored = value, value => { throw new InvalidOperationException("cancel saved"); });
                    RenderEditor(cancelled, root => { cancelled.SetItemEditing(true); root.UpdateLayout(); cancelled.EditItem("credits", 0.1, 0.1, 0.5, 0.2); root.UpdateLayout(); }, null);
                    cancelled.Close();
                    Require(CanonicalJson(restored.ToJson()) == CanonicalJson(kept), "Cancelling did not restore the saved positions.");
                }
            }
            report("PASS line editing: text changes between repeated moves never change the saved size, a resize sets it for every text, and snap, reset, save, reopen and cancel keep working");
        }

        private static void Wait(TimeSpan time)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Send) { Interval = time };
            timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
            timer.Start(); System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        private static void RequireColor(Brush brush, string hex, string message)
        {
            SolidColorBrush solid = brush as SolidColorBrush;
            Require(solid != null && solid.Color == (Color)ColorConverter.ConvertFromString(hex), message + " (expected " + hex + ")");
        }

        private static void VerifyEditorAffordances(Action<string> report, string previewDirectory)
        {
            Require(LayoutEditor.ResetConfirmWindow == TimeSpan.FromSeconds(3), "the reset confirmation must last three seconds");
            using (Fixture fixture = new Fixture())
            {
                LayoutSettings original = LayoutSettings.Defaults();
                LayoutEditor editor = fixture.Editor(original, true, state => { }, state => { });
                RenderEditor(editor, root => {
                    Func<FrameworkElement, Rect> bounds = element => element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
                    Func<Border> badge = () => Descendants<Border>(root).Single(item => item.Name == "LayoutModeBadge");
                    Action<string, string, string, string> requireBadge = (text, background, foreground, message) => {
                        TextBlock label = (TextBlock)badge().Child;
                        Require(label.Text == text, message + ": " + label.Text);
                        RequireColor(badge().Background, background, message + " background"); RequireColor(label.Foreground, foreground, message + " text");
                    };
                    requireBadge("[자동 맞춤]", "#203B33", "#8DE0C4", "an untouched card is marked automatic");
                    Func<StackPanel> sections = () => Descendants<StackPanel>(root).Single(item => item.Name == "LayoutSectionGroup");
                    Require(sections().Visibility == Visibility.Visible && Descendants<TextBlock>(sections()).Any(item => item.Text == "표시 섹션") &&
                        Descendants<CheckBox>(sections()).Any(box => Convert.ToString(box.Content) == "주간 한도"), "section toggles are not offered under 표시 섹션");

                    editor.SetItemEditing(true); root.UpdateLayout();
                    Require(sections().Visibility == Visibility.Collapsed && !Descendants<CheckBox>(root).Any(box => box.IsVisible && Convert.ToString(box.Content) == "주간 한도") &&
                        Descendants<CheckBox>(root).Any(box => box.IsVisible && Convert.ToString(box.Tag) == "item-visible:weekly"),
                        "item editing must show only the inner item list, not a second copy of the section toggles");
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Tag) == "item:weekly").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
                    LayoutContentAdorner adorner = Descendants<LayoutContentAdorner>(root).Single();
                    Func<string, Border> nameTag = id => Descendants<Border>(adorner).Single(item => Convert.ToString(item.Tag) == "name-tag:" + id);
                    Func<string, Thumb> move = id => Descendants<Thumb>(adorner).Single(item => Convert.ToString(item.Tag) == "move:" + id);
                    Func<string, Thumb> resize = id => Descendants<Thumb>(adorner).Single(item => Convert.ToString(item.Tag) == "resize:" + id);
                    string other = Descendants<Thumb>(adorner).Select(item => Convert.ToString(item.Tag)).Where(tag => tag.StartsWith("move:") && tag != "move:weekly")
                        .Select(tag => tag.Substring(5)).First();
                    Action<string, bool, string> requireDrawn = (id, drawn, message) => {
                        Require((nameTag(id).Visibility == Visibility.Visible) == drawn && (resize(id).Visibility == Visibility.Visible) == drawn, message + " tag/handle");
                        RequireColor(move(id).BorderBrush, drawn ? "#72D4B5" : "#5571717A", message + " border");
                        Require(move(id).BorderThickness == new Thickness(drawn ? 2 : 1), message + " thickness");
                    };
                    requireDrawn("weekly", true, "the selected item");
                    requireDrawn(other, false, "an idle item");
                    Require(((TextBlock)nameTag("weekly").Child).Text == move("weekly").ToolTip.ToString().Split('·')[0].Trim(),"the name tag does not name its item");
                    Grid hovered = Descendants<Grid>(adorner).Single(item => Convert.ToString(item.Tag) == other);
                    hovered.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
                    requireDrawn(other, true, "a pointed item"); requireDrawn("weekly", true, "the selected item while another is pointed");
                    hovered.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
                    requireDrawn(other, false, "an item the pointer left");
                    editor.EditItem("weekly", 0.5, 0.3, 0.3, 0.2); root.UpdateLayout();
                    requireBadge("[직접 배치 중]", "#342B18", "#FCD34D", "a card with item positions is marked manual");
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "카드 안쪽 모두 원래대로").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
                    requireBadge("[자동 맞춤]", "#203B33", "#8DE0C4", "resetting the card items returns to automatic");
                    editor.SetItemEditing(false); root.UpdateLayout();
                    Require(sections().Visibility == Visibility.Visible, "leaving item editing did not bring the section toggles back");

                    Button reset = Descendants<Button>(root).Single(button => button.Name == "LayoutResetButton");
                    Button single = Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "선택 계정 중심");
                    Require(Ancestor<ScrollViewer>(reset) == null && bounds(reset).Top >= bounds(single).Bottom, "the default-layout button is not set apart at the bottom of the sidebar");
                    Func<int> span = () => editor.Draft.Widget.Card("account1").Span;
                    Action<string, bool, string> requireButton = (label, armed, message) => {
                        Require(Convert.ToString(reset.Content) == label, message + ": " + reset.Content);
                        if (armed) RequireColor(reset.Background, "#7F1D1D", message + " background"); else Require(reset.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue, message + " background");
                    };
                    requireButton("기본 배치", false, "idle");
                    editor.ResizeCard("account1", 2, 1); root.UpdateLayout();
                    Require(span() == 2, "fixture did not widen the card");
                    reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    requireButton("한 번 더 누르면 초기화", true, "first click"); Require(span() == 2, "the first click already reset the layout");
                    Wait(TimeSpan.FromSeconds(1.5));
                    requireButton("한 번 더 누르면 초기화", true, "still inside the three seconds");
                    Wait(TimeSpan.FromSeconds(2));
                    requireButton("기본 배치", false, "after three seconds"); Require(span() == 2, "the timeout reset the layout");
                    reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    requireButton("한 번 더 누르면 초기화", true, "re-armed"); Require(span() == 2, "a click after the timeout reset the layout at once");
                    editor.ResizeCard("account1", 2, 1);
                    requireButton("기본 배치", false, "context change"); Require(span() == 2, "changing the card must disarm the confirmation");
                    reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
                    requireButton("기본 배치", false, "after the second click");
                    Require(span() == 1 && CanonicalJson(new LayoutSettings { Widget = editor.Draft.Widget }.ToJson()) == CanonicalJson(new LayoutSettings { Widget = LayoutSettings.Initial().Widget }.ToJson()),
                        "the second click did not restore the default layout");
                    requireBadge("[직접 배치 중]", "#342B18", "#FCD34D", "the default layout places the first account's items");
                    if (previewDirectory != null) Capture(root, 1220, 860, Path.Combine(previewDirectory, "editor-affordances.png"));
                }, null);
                editor.Close();
                Require(CanonicalJson(original.ToJson()) == CanonicalJson(LayoutSettings.Defaults().ToJson()), "editor affordance checks changed the saved layout");
            }
            report("PASS editor affordances: 표시 섹션 hidden during item editing, auto/manual badge, selected/hovered-only name tags and handles, two-step 기본 배치 reset with 3 s timeout");
        }

        private static void DragItem(Grid root, Thumb handle, double dx, double dy, Action during = null, bool cancelled = false)
        {
            Point start = handle.TransformToAncestor(root).Transform(new Point());
            handle.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            foreach (double part in new[] { 0.25, 0.5, 1.0, 1.0 })
            {
                Point pointer = root.TransformToDescendant(handle).Transform(new Point(start.X + dx * part, start.Y + dy * part));
                handle.RaiseEvent(new DragDeltaEventArgs(pointer.X, pointer.Y) { RoutedEvent = Thumb.DragDeltaEvent }); root.UpdateLayout();
            }
            if (during != null) during();
            handle.RaiseEvent(new DragCompletedEventArgs(dx, dy, cancelled) { RoutedEvent = Thumb.DragCompletedEvent });
        }

        internal static void VerifyHistoryCards(UsageHistoryStore store, string key, string evidenceRoot, Action<string> report)
        {
            VerifyHistoryLayers(store, key, evidenceRoot);
            using (Fixture fixture = new Fixture())
            {
                fixture.Set("_usageHistory", store);
                foreach (bool compact in new[] { false, true })
                {
                    fixture.Accounts[0].LastSnapshot.HistoryKey = key;
                    fixture.FontScale(1.5); fixture.Layout(LayoutSettings.Defaults(), compact);
                    int width = compact ? 680 : 1280, height = compact ? 650 : 820;
                    fixture.Render(width, height);
                    DashboardLayoutView layout = (DashboardLayoutView)typeof(DashboardController).GetField("_layoutView", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(fixture.Controller);
                    var tiles = layout.Tiles(compact).ToList();
                    Rect cardBounds = tiles[0].Bounds, neighborBounds = tiles[1].Bounds;
                    Button entry = (Button)fixture.Window.FindName((compact ? "Compact" : "") + "Account1HistoryButton");
                    entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); fixture.Render(width, height);
                    Require(tiles[0].History != null && tiles[0].Content.Visibility == Visibility.Collapsed &&
                        tiles[1].History == null && cardBounds == tiles[0].Bounds && neighborBounds == tiles[1].Bounds,
                        "history did not replace only the selected card while preserving card bounds");
                    UsageHistoryView history = (UsageHistoryView)tiles[0].History;
                    Require(history.ActualWidth > 280 && history.ActualHeight > 150 && history.Parent == tiles[0].Surface,
                        "history is not hosted inside the card: " + history.ActualWidth + " x " + history.ActualHeight + ", compact=" + compact + ", parent=" + history.Parent);
                    fixture.Call("BindAccountPage"); fixture.Render(width, height);
                    Require(tiles[0].History == history, "a routine refresh removed the card history");
                    fixture.Capture(Path.Combine(evidenceRoot, compact ? "dashboard-history-widget.png" : "dashboard-history-expanded.png"));
                    layout.ShowHistory(1, compact, new UsageHistoryView(store, key, delegate { layout.HideHistory(1, compact); }));
                    LayoutEditor editor = fixture.Editor(LayoutSettings.Defaults(), compact, state => { }, state => { });
                    RenderEditor(editor, root => {
                        editor.SetItemEditing(true); root.UpdateLayout();
                        Require(tiles[0].History == history && history.Visibility == Visibility.Collapsed && tiles[0].Content.IsVisible && tiles[0].HeaderHost.IsVisible,
                            "item editing discarded the open history instead of temporarily hiding it");
                        Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "계정 2").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
                        Require(Descendants<Button>(root).Any(button => Convert.ToString(button.Tag) == "item:weekly"), "another card's history prevented item selection");
                    }, null);
                    editor.Close(); fixture.Render(width, height);
                    Require(tiles[0].History == history && history.IsVisible && tiles[0].Content.Visibility == Visibility.Collapsed && !tiles[0].HeaderHost.IsVisible,
                        "closing the editor did not restore the previous history view");
                    fixture.FontScale(2); fixture.Render(width, height);
                    Button back = (Button)typeof(UsageHistoryView).GetField("_backButton", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(history);
                    CheckVisibleHit(fixture, tiles[0], back);
                    back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); fixture.Render(width, height);
                    Require(tiles[0].History == null && tiles[0].Content.Visibility == Visibility.Visible && tiles[0].HeaderHost.IsVisible, "back did not restore the original card");
                    entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    fixture.Accounts[0].LastSnapshot.HistoryKey = new String('9', 64); fixture.Call("BindAccountPage");
                    Require(tiles[0].History == null, "another authenticated account inherited the previous account's history");
                    entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); fixture.Page(1);
                    Require(tiles[0].History == null, "account paging kept the old slot's history");
                }
            }
            report("PASS history: expanded and widget cards switch inline, preserve neighbors, return and discard stale account bindings");
        }

        private static void VerifyHistoryLayers(UsageHistoryStore store, string key, string evidenceRoot)
        {
            using (Fixture fixture = new Fixture())
            foreach (bool compact in new[] { false, true })
            foreach (double scale in new[] { 1.0, 1.5, 2.0 })
            foreach (bool small in new[] { false, true })
            {
                LayoutSettings settings = LayoutSettings.Defaults();
                LayoutModeSettings mode = compact ? settings.Widget : settings.Expanded;
                // Preserve user-hidden and moved headers as well as the default layout.
                if (small)
                {
                    mode.Card("account1").HiddenItems.Add("header");
                    mode.Card("account2").ItemLayouts.Add(new LayoutItemSettings {
                        Id = "header", X = 0.05, Y = 0.08, Width = 0.9, Height = 0.2 });
                }
                fixture.FontScale(scale); fixture.Layout(settings, compact);
                int width = compact ? (small ? 420 : 680) : (small ? 1040 : 1280);
                int height = small ? 560 : 820;
                fixture.Render(width, height);
                DashboardLayoutView layout = (DashboardLayoutView)typeof(DashboardController)
                    .GetField("_layoutView", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(fixture.Controller);
                var tiles = layout.Tiles(compact).ToList();
                Rect[] bounds = tiles.Select(tile => tile.Bounds).ToArray();
                Visibility[] headers = tiles.Select(tile => tile.Header.Visibility).ToArray();
                string saved = settings.ToJson();
                for (int slot = 0; slot < tiles.Count; slot++)
                {
                    int selected = slot;
                    HistoryView history = slot == 2
                        ? (HistoryView)new SystemHistoryView(new SystemHistory(), delegate { layout.HideHistory(selected, compact); })
                        : new UsageHistoryView(store, small ? null : key, delegate { layout.HideHistory(selected, compact); });
                    layout.SetEditing(true);
                    layout.ShowHistory(slot, compact, history);
                    fixture.Render(width, height);
                    Require(!history.IsVisible && tiles[slot].HeaderHost.IsVisible && tiles[slot].Content.IsVisible,
                        "opening history while editing hid the normal card");
                    layout.SetEditing(false); fixture.Render(width, height);
                    Require(!tiles[slot].HeaderHost.IsVisible && !tiles[slot].Content.IsVisible &&
                        history.IsVisible && history.Background == tiles[slot].Card.Background &&
                        history.Background is SolidColorBrush && ((SolidColorBrush)history.Background).Color.A == 255,
                        "history left normal controls visible or lost its opaque card background");
                    Require(tiles.Select(tile => tile.Bounds).SequenceEqual(bounds), "history changed card or neighbor bounds");
                    foreach (FrameworkElement control in Descendants<Button>(history).Cast<FrameworkElement>()
                        .Concat(Descendants<ComboBox>(history).Cast<FrameworkElement>()))
                        CheckVisibleHit(fixture, tiles[slot], control);
                    layout.SetEditing(true); fixture.Render(width, height);
                    Require(!history.IsVisible && tiles[slot].HeaderHost.IsVisible && tiles[slot].Content.IsVisible,
                        "editing did not restore the normal card layers");
                    layout.SetEditing(false); fixture.Render(width, height);
                    Require(tiles[slot].History == history && history.IsVisible && !tiles[slot].HeaderHost.IsVisible,
                        "editing did not restore the same history without the normal header");
                    if (!small && scale == 1.0 && slot == 2)
                        fixture.Capture(Path.Combine(evidenceRoot, compact ? "all-history-widget.png" : "all-history-expanded.png"));
                    Descendants<Button>(history).Single(button => Convert.ToString(button.Content) == "← 현재")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    fixture.Render(width, height);
                    Require(tiles[slot].History == null && tiles[slot].HeaderHost.IsVisible && tiles[slot].Content.IsVisible &&
                        tiles[slot].Header.Visibility == headers[slot] && CanonicalJson(settings.ToJson()) == CanonicalJson(saved),
                        "return changed saved header settings or failed to restore normal card layers");
                }
            }
        }

        // Sends a hidden surface the messages Windows would send, so WPF itself does the hit testing, capture, focus and click.
        private sealed class HiddenInput
        {
            [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr window);
            [DllImport("user32.dll")] private static extern IntPtr GetCapture();
            [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr window);
            [DllImport("user32.dll")] private static extern bool ReleaseCapture();
            [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
            [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
            private const int LeftButton = 0x01;
            private readonly HwndSource _source;
            // The no-activate test surfaces accept WPF focus once any window of this thread holds it; this one is never shown.
            private static HwndSource _focus;
            internal HiddenInput(Visual root)
            {
                _source = (HwndSource)PresentationSource.FromVisual(root);
                if (_focus == null) _focus = new HwndSource(new HwndSourceParameters("CodexUsageMeter.LayoutTestFocus") { WindowStyle = unchecked((int)0x80000000), Width = 1, Height = 1 });
                SetFocus(_focus.Handle);
            }
            // WPF hit-tests only a pointer that really moved, so arrive from the neighbouring pixel.
            internal void Move(Point point) { Mouse(0x0200, new Point(point.X + 1, point.Y)); Mouse(0x0200, point); }
            internal void Down(Point point) { Move(point); Held(LeftButton, true); Mouse(0x0201, point); }
            internal void Up(Point point) { Held(LeftButton, false); Mouse(0x0202, point); }
            internal void Click(Point point) { Down(point); Up(point); }
            internal void Wheel(Point point, int delta)
            {
                Point screen = _source.RootVisual.PointToScreen(point);
                SendMessage(_source.Handle, 0x020A, new IntPtr(delta << 16), Pack(screen));
            }
            internal void Press(Key key) { Keyboard(0x0100, key, 1); }
            internal void Release(Key key) { Keyboard(0x0101, key, unchecked((int)0xC0000001)); }
            // WPF ignores mouse messages for a window that neither lies under the real pointer nor holds its thread's capture.
            private void Mouse(int message, Point point)
            {
                bool borrowed = GetCapture() != _source.Handle;
                if (borrowed) SetCapture(_source.Handle);
                SendMessage(_source.Handle, message, IntPtr.Zero, Pack(_source.CompositionTarget.TransformToDevice.Transform(point)));
                if (borrowed && System.Windows.Input.Mouse.Captured == null) ReleaseCapture();
            }
            private void Keyboard(int message, Key key, int flags)
            {
                int code = KeyInterop.VirtualKeyFromKey(key);
                Held(code, message == 0x0100); SendMessage(_source.Handle, message, new IntPtr(code), new IntPtr(flags));
            }
            // Only this thread's own key table, which WPF asks for the button state; the PC's real input is untouched.
            private static void Held(int code, bool held)
            {
                byte[] state = new byte[256]; GetKeyboardState(state);
                state[code] = (byte)(held ? 0x80 : 0); SetKeyboardState(state);
            }
            private static IntPtr Pack(Point point) { return new IntPtr(((int)Math.Round(point.Y) << 16) | ((int)Math.Round(point.X) & 0xFFFF)); }
        }

        private static void Pump()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(delegate { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        // Three devices of each kind; the widget's single GPU, disk and network readings come from the busy ones.
        private static SystemSnapshot PcReadings(int busyGpu = 1, int busyDisk = 2)
        {
            var system = new SystemSnapshot { CpuAvailable = true, CpuPercent = 28, MemoryAvailable = true, MemoryPercent = 63, MemoryUsedGb = 20.2, MemoryTotalGb = 32 };
            for (int n = 0; n < 3; n++)
            {
                system.Gpus.Add(new GpuSnapshot { Index = n, Key = "gpu:" + (char)('a' + n), Name = "예시 GPU " + n, Available = true, Percent = n == busyGpu ? 47 : 5 + n });
                system.Disks.Add(new DiskSnapshot { Index = n, Key = "disk:" + n, Name = (char)('C' + n) + ":", Detail = "SSD · 1.0 TB", Available = true,
                    Percent = n == busyDisk ? 34 : 3 + n, ReadBytesPerSecond = 8400000 + n, WriteBytesPerSecond = 1200000 + n });
            }
            system.Networks.Add(new NetworkSnapshot { Key = "network:lan", Name = "이더넷", Connected = true, RatesAvailable = true, LinkSpeedBitsPerSecond = 1000000000, Percent = 9, ReceiveBytesPerSecond = 11300000, SendBytesPerSecond = 120000 });
            system.Networks.Add(new NetworkSnapshot { Key = "network:wifi", Name = "Wi-Fi", Connected = true, RatesAvailable = true, LinkSpeedBitsPerSecond = 2400000000, Percent = 2, ReceiveBytesPerSecond = 40000, SendBytesPerSecond = 684000 });
            system.Networks.Add(new NetworkSnapshot { Key = "network:off", Name = "이더넷 2", LinkSpeedBitsPerSecond = 2500000000 });
            foreach (NetworkSnapshot network in system.Networks)
            { system.NetworkReceiveBytesPerSecond += network.ReceiveBytesPerSecond; system.NetworkSendBytesPerSecond += network.SendBytesPerSecond; }
            return system;
        }

        internal static void VerifyReadingHistory(Action<string> report, string evidence)
        {
            using (Fixture fixture = new Fixture())
            {
                var store = new SystemHistory();
                fixture.Set("_systemHistory", store); fixture.Call("ConnectSystemHistory");
                HiddenInput input = new HiddenInput(fixture.Root);
                DashboardLayoutView layout = (DashboardLayoutView)typeof(DashboardController).GetField("_layoutView", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(fixture.Controller);
                Action<SystemSnapshot> sample = system => {
                    store.Add(DateTime.UtcNow, system);
                    fixture.UpdatePc(system); DashboardController.RenderCompactSystem(fixture.Window, system);
                };
                Func<bool, LayoutTile> pcTile = compact => layout.Tiles(compact).Single(tile => tile.Settings.Id == "pc");
                Func<LayoutTile, IEnumerable<HistoryTarget>> targets = tile => Descendants<HistoryTarget>(tile.Content).Where(target => target.IsVisible && target.IsEnabled).OrderBy(target => target.TabIndex);
                // A card is pressed on its bar and a widget column on its track; both lie above the bottom edge.
                Func<HistoryTarget, Point> at = target => target.TranslatePoint(new Point(target.ActualWidth / 2,
                    target.ActualHeight > 40 ? target.ActualHeight - 9.5 : target.ActualHeight / 2), fixture.Root);
                Func<LayoutTile, SystemHistoryView> opened = tile => (SystemHistoryView)tile.History;
                Func<LayoutTile, string, HistoryTarget> bar = (tile, key) => targets(tile).Single(target => target.Metric == key);
                int width = 1280, height = 1000;
                Action render = () => fixture.Render(width, height);
                Action<LayoutTile> back = tile => {
                    Button button = Descendants<Button>(tile.History).Single(item => Convert.ToString(item.Content) == "← 현재");
                    input.Click(button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), fixture.Root)); render();
                    Require(tile.History == null && tile.Content.IsVisible, "← 현재 did not return from the history");
                };
                Action<LayoutTile, string, string> showing = (tile, key, how) => {
                    render();
                    Require(tile.History != null && tile.History.IsVisible && opened(tile).SelectedKey == key,
                        how + " did not open " + key + " but " + (tile.History == null ? "nothing" : opened(tile).SelectedKey));
                };

                // Before the first measurement no reading has a history.
                fixture.Layout(LayoutSettings.Defaults(), true); render();
                Require(!targets(pcTile(true)).Any(), "an unmeasured widget reading is already clickable");
                input.Click(((FrameworkElement)fixture.Window.FindName("CompactCpuTrack")).TranslatePoint(new Point(14, 52), fixture.Root));
                Require(pcTile(true).History == null, "an unmeasured widget reading opened a history");

                string[] expandedKeys = { "cpu", "memory", "memory:used", "gpu:gpu:a", "gpu:gpu:b", "gpu:gpu:c",
                    "disk:disk:0", "disk:disk:0:read", "disk:disk:0:write", "disk:disk:1", "disk:disk:1:read", "disk:disk:1:write", "disk:disk:2", "disk:disk:2:read", "disk:disk:2:write",
                    "network:network:lan", "network:network:lan:receive", "network:network:lan:send", "network:network:wifi", "network:network:wifi:receive", "network:network:wifi:send", "network:network:off" };
                string[] compactKeys = { "cpu", "gpu:gpu:b", "memory", "disk:disk:2", "network:network:lan:receive", "network:network:wifi:send" };
                int clicks = 0, keys = 0;
                Func<Rect[], Rect[], bool> still = (before, after) => before.Length == after.Length && before.Zip(after, (a, b) =>
                    Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Width - b.Width) + Math.Abs(a.Height - b.Height)).All(change => change < 0.05);
                foreach (bool compact in new[] { false, true })
                foreach (bool arranged in new[] { false, true })
                foreach (double font in new[] { 1.0, 1.5 })
                {
                    LayoutSettings settings = LayoutSettings.Defaults();
                    LayoutModeSettings mode = settings.Mode(compact);
                    foreach (LayoutCardSettings card in mode.Cards) card.Visible = card.Id == "pc";
                    width = compact ? 680 : 1280; height = compact ? 650 : 1000;
                    fixture.FontScale(font); fixture.Layout(settings, compact); sample(PcReadings()); render();
                    LayoutTile tile = pcTile(compact);
                    if (arranged)
                    {
                        List<LayoutItemSettings> items = CardContentLayout.Capture(tile);
                        foreach (LayoutItemSettings item in items) { item.X = item.X * 0.9 + 0.05; item.Y = item.Y * 0.9 + 0.05; item.Width *= 0.9; item.Height *= 0.9; }
                        mode.Card("pc").ItemLayouts = items;
                        fixture.Layout(settings, compact); render(); render();
                    }
                    string place = (compact ? "widget" : "expanded") + (arranged ? " arranged" : " automatic") + " " + font * 100 + "%: ";
                    string[] expected = compact ? compactKeys : expandedKeys;
                    string found = String.Join(" ", targets(tile).Select(target => target.Metric));
                    Require(found == String.Join(" ", expected), place + "readings and histories differ: " + found);
                    Func<Rect[]> bounds = () => tile.ContentItems().Where(item => item.Element.IsVisible).Select(item => item.Element).Concat(targets(tile))
                        .Select(element => element.TransformToAncestor(fixture.Root).TransformBounds(new Rect(element.RenderSize))).ToArray();
                    Rect[] resting = bounds();
                    for (int n = 0; n < expected.Length; n++)
                    {
                        HistoryTarget target = targets(tile).ElementAt(n);
                        string key = expected[n], label = SystemHistory.Sample(DateTime.UtcNow, PcReadings()).Metric(key).Label;
                        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(target);
                        Require(peer.GetName() == label + " 이력 열기" && peer.IsControlElement() && peer.IsKeyboardFocusable() && peer.GetAutomationControlType() == AutomationControlType.Button,
                            place + "accessible name does not say what opens: " + peer.GetName());
                        input.Move(at(target)); render();
                        Border cue = (Border)target.Template.FindName("Cue", target);
                        Require(target.IsMouseOver && target.Cursor == Cursors.Hand && cue.Background != null && targets(tile).Count(item => item.IsMouseOver) == 1,
                            place + "pointing at " + key + " does not highlight exactly that reading: over=" + Mouse.DirectlyOver + " at " + Mouse.GetPosition(fixture.Root) + " sent " + at(target) +
                            " hit=" + fixture.Root.InputHitTest(at(target)) + " cue=" + cue.Background);
                        Require(still(resting, bounds()), place + "hover moved a reading");
                        input.Down(at(target));
                        Require(tile.History == null && target.IsPressed, place + "the press alone opened a history or was not taken: " + key);
                        input.Up(at(target)); showing(tile, key, place + "clicking"); clicks++;
                        Require(Descendants<TextBlock>(Descendants<ComboBox>(tile.History).Single()).Select(text => text.Text).SequenceEqual(new[] { label }), place + "the closed selector does not show " + label);
                        back(tile);
                        foreach (Key press in new[] { Key.Enter, Key.Space })
                        {
                            Require(target.Focus() && target.IsKeyboardFocused, place + "keyboard focus cannot reach " + key);
                            render();
                            Require(cue.BorderThickness.Left == 2 && still(resting, bounds()), place + "the focus cue is missing or moved a reading: " + key);
                            input.Press(press); if (press == Key.Space) Require(tile.History == null, "Space opened a history before its release");
                            input.Release(press); showing(tile, key, place + press); keys++;
                            back(tile);
                        }
                    }
                    HistoryTarget first = targets(tile).First();
                    first.Focus();
                    for (int n = 1; n < expected.Length; n++) ((UIElement)Keyboard.FocusedElement).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    Require(Keyboard.FocusedElement == targets(tile).Last(), place + "Tab does not walk through the readings in order");
                }
                report("PASS PC reading history: " + clicks + " hidden WPF clicks and " + keys + " Enter/Space presses on every bar and reading open its own metric, expanded/widget, automatic/arranged, 100/150%, 3 GPUs/disks/adapters, one hover cue, names, Tab order and no layout shift");

                VerifyReadingRebuild(fixture, input, sample, pcTile, bar, at, showing, back, render);
                report("PASS PC reading history: hover, focus and a mouse or Space press survive added, removed and reordered devices; the widget opens the device shown when the press began");
                VerifyReadingLimits(fixture, input, sample, pcTile, targets, bar, at, showing, back);
                report("PASS PC reading history: open history switches, 이력 button and selector, missing devices, trimmed readings, scrolling, drag-off cancel and layout editing");
                VerifyReadingPictures(fixture, input, sample, pcTile, bar, at, showing, back, evidence);
            }
        }

        private static void VerifyReadingRebuild(Fixture fixture, HiddenInput input, Action<SystemSnapshot> sample, Func<bool, LayoutTile> pcTile, Func<LayoutTile, string, HistoryTarget> bar,
            Func<HistoryTarget, Point> at, Action<LayoutTile, string, string> showing, Action<LayoutTile> back, Action render)
        {
            fixture.FontScale(1); fixture.Layout(LayoutSettings.Defaults(), false); sample(PcReadings()); render();
            LayoutTile tile = pcTile(false);
            // Every second: the same devices with new values.
            HistoryTarget target = bar(tile, "gpu:gpu:b");
            input.Move(at(target)); sample(PcReadings(2, 0)); render();
            Require(target.IsMouseOver && target.IsVisible && bar(tile, "gpu:gpu:b") == target, "a routine update dropped the hover");

            // Another GPU appears, a disk goes away and the adapters change order while the button is down.
            Func<SystemSnapshot> changed = () => {
                SystemSnapshot system = PcReadings();
                system.Gpus.Insert(0, new GpuSnapshot { Index = 0, Key = "gpu:new", Name = "새 GPU", Available = true, Percent = 70 });
                system.Gpus.Reverse(1, 3); system.Disks.RemoveAt(0); system.Networks.Reverse();
                return system;
            };
            foreach (string key in new[] { "gpu:gpu:b", "disk:disk:1", "network:network:wifi" })
            {
                sample(PcReadings()); render(); Pump();
                target = bar(tile, key); Point point = at(target);
                input.Down(point); sample(changed()); render(); Pump(); render();
                Require(bar(tile, "gpu:gpu:new") != null && bar(tile, key) == target && target.IsPressed && tile.History == null, "a device change broke the press on " + key);
                Require(Descendants<UniformGrid>(tile.Content).Single().Children.Cast<FrameworkElement>().Select(card => (string)card.Tag).SequenceEqual(
                    new[] { "cpu", "memory", "gpu:new", "gpu:c", "gpu:b", "gpu:a", "disk:1", "disk:2", "network:off", "network:wifi", "network:lan" }), "cards are not in the order of the devices");
                input.Up(point); showing(tile, key, "a press held through a device change"); back(tile);

                sample(PcReadings()); render(); target = bar(tile, key);
                target.Focus(); input.Press(Key.Space); sample(changed()); render(); Pump(); render();
                Require(target.IsKeyboardFocused && target.IsPressed && bar(tile, key) == target, "a device change dropped the focus or the Space press on " + key);
                input.Release(Key.Space); showing(tile, key, "Space held through a device change"); back(tile);
            }
            sample(changed()); render();
            HistoryTarget send = bar(tile, "network:network:lan:send"); send.Focus(); sample(PcReadings()); render(); Pump();
            Require(send.IsKeyboardFocused && bar(tile, "network:network:lan:send") == send, "a device change dropped the focus of a reading inside a card");
            fixture.FontScale(2); sample(changed()); render();
            Require(Descendants<TextBlock>(tile.Content).Where(text => text.FontWeight == FontWeights.SemiBold || text.FontWeight == FontWeights.Bold).Select(text => text.FontSize).Distinct().Count() == 1,
                "a card added after a font change has another title size");
            fixture.FontScale(1);

            fixture.Layout(LayoutSettings.Defaults(), true); sample(PcReadings()); render();
            tile = pcTile(true); target = bar(tile, "gpu:gpu:b");
            input.Down(at(target)); sample(PcReadings(2, 0)); render(); Pump(); render();
            Require(target.IsPressed && target.Metric == "gpu:gpu:c", "the widget GPU reading does not follow the busiest GPU");
            input.Up(at(target)); showing(tile, "gpu:gpu:b", "a widget press held while another GPU became the busiest"); back(tile);
            input.Click(at(target)); showing(tile, "gpu:gpu:c", "the next widget click"); back(tile);
            input.Click(at(bar(tile, "disk:disk:0"))); showing(tile, "disk:disk:0", "the busiest widget disk"); back(tile);
        }

        private static void VerifyReadingLimits(Fixture fixture, HiddenInput input, Action<SystemSnapshot> sample, Func<bool, LayoutTile> pcTile, Func<LayoutTile, IEnumerable<HistoryTarget>> targets,
            Func<LayoutTile, string, HistoryTarget> bar, Func<HistoryTarget, Point> at, Action<LayoutTile, string, string> showing, Action<LayoutTile> back)
        {
            foreach (bool compact in new[] { false, true })
            {
                int width = compact ? 680 : 1280, height = compact ? 900 : 1000;
                LayoutSettings settings = LayoutSettings.Defaults();
                fixture.FontScale(1); fixture.Layout(settings, compact); sample(PcReadings()); fixture.Render(width, height);
                LayoutTile tile = pcTile(compact);

                input.Down(at(bar(tile, "cpu"))); input.Move(new Point(3, 3)); input.Up(new Point(3, 3)); fixture.Render(width, height);
                Require(tile.History == null, "releasing off the bar still opened a history");
                HistoryTarget cpu = bar(tile, "cpu"); cpu.Focus(); input.Press(Key.Enter); input.Release(Key.Enter); showing(tile, "cpu", "Enter"); Pump();
                Require(tile.History.IsKeyboardFocusWithin, "a history opened from a bar does not take the keyboard");
                input.Press(Key.Escape); input.Release(Key.Escape); fixture.Render(width, height); Pump();
                Require(tile.History == null && tile.Content.IsVisible && !cpu.IsMouseOver, "Esc does not return from a history opened with a bar");

                ((Button)fixture.Window.FindName((compact ? "Compact" : "") + "PcHistoryButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); fixture.Render(width, height);
                SystemHistoryView open = (SystemHistoryView)tile.History;
                ComboBox selector = Descendants<ComboBox>(open).Single();
                Require(open.SelectedKey == "cpu", "the 이력 button no longer opens the history");
                selector.SelectedItem = selector.Items.Cast<SystemHistoryMetric>().Single(metric => metric.Key == "disk:disk:1:write");
                sample(PcReadings()); open.Reload();
                Require(open.SelectedKey == "disk:disk:1:write", "a metric chosen in the history was not kept");
                // Raise the card content above the open history: the bars are visible and take the click.
                tile.Content.Visibility = Visibility.Visible; Panel.SetZIndex(tile.BodyHost, 1); fixture.Render(width, height);
                input.Click(at(bar(tile, "memory")));
                Require(tile.History == open && open.SelectedKey == "memory" && ((SystemHistoryMetric)selector.SelectedItem).Label == "메모리 사용률", "a bar did not switch the open history");
                var invoke = (System.Windows.Automation.Provider.IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(bar(tile, "gpu:gpu:b")).GetPattern(PatternInterface.Invoke);
                invoke.Invoke(); Pump();
                Require(tile.History == open && open.SelectedKey == "gpu:gpu:b", "the accessible invoke did not switch the open history");
                tile.Content.Visibility = Visibility.Collapsed; tile.BodyHost.ClearValue(Panel.ZIndexProperty); fixture.Render(width, height);
                back(tile);

                // Layout editing: the bars move and never open a history, also for a device that appears meanwhile.
                LayoutEditor editor = fixture.Editor(settings, compact, state => { }, state => { });
                RenderEditor(editor, root => {
                    HiddenInput preview = new HiddenInput(root);
                    Descendants<Button>(root).Single(button => Convert.ToString(button.Content) == "PC 상태").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    foreach (bool items in new[] { false, true })
                    {
                        editor.SetItemEditing(items); root.UpdateLayout();
                        SystemSnapshot more = PcReadings(); more.Gpus.Add(new GpuSnapshot { Index = 3, Key = "gpu:late", Name = "편집 중 추가", Available = true, Percent = 90 });
                        sample(more); root.UpdateLayout();
                        Require(!targets(tile).Any(), "a reading stays clickable while the layout is edited");
                        foreach (HistoryTarget target in Descendants<HistoryTarget>(tile.Content).Where(item => item.IsVisible && item.Metric != null))
                        {
                            preview.Click(target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), root));
                            Require(!target.Focus() && tile.History == null, "a reading opened its history or took the focus while the layout is edited");
                        }
                    }
                    Thumb handle = Descendants<Thumb>(root).Single(thumb => Convert.ToString(thumb.Tag) == "move:cpu");
                    DragItem(root, handle, 12, 9);
                    Require(editor.Draft.Mode(compact).Card("pc").ItemLayouts.Any(item => item.Id == "cpu") && tile.History == null, "a bar can no longer be moved in the layout editor");
                }, null);
                editor.Close(); fixture.Render(width, height); sample(PcReadings()); fixture.Render(width, height);
                HiddenInput restored = new HiddenInput(fixture.Root);
                restored.Click(at(bar(tile, "cpu"))); showing(tile, "cpu", "a click after layout editing"); back(tile);

                sample(new SystemSnapshot { CpuAvailable = true, CpuPercent = 5 }); fixture.Render(width, height);
                Require(String.Join(" ", targets(tile).Select(target => target.Metric)) == (compact ? "cpu memory" : "cpu memory memory:used"), "a missing device kept a clickable reading");
                if (compact)
                {
                    FrameworkElement track = (FrameworkElement)fixture.Window.FindName("CompactGpuTrack");
                    input.Click(track.TranslatePoint(new Point(14, 52), fixture.Root));
                    Require(tile.History == null && !((HistoryTarget)fixture.Window.FindName("CompactGpuHistory")).IsMouseOver, "a widget reading without a device is clickable or highlighted");
                }
            }

            // Two narrow columns at 200% cut the detail lines: a reading behind the ellipsis is neither shown nor reachable.
            fixture.FontScale(2); fixture.Layout(LayoutSettings.Defaults(), false); sample(PcReadings()); fixture.Render(1040, 560);
            LayoutTile narrow = pcTile(false);
            Require(targets(narrow).All(target => target.ActualWidth > 1) && !targets(narrow).Any(target => target.Metric == "disk:disk:0:write"), "a reading cut off by the ellipsis can still be focused");
            fixture.FontScale(1); fixture.Layout(LayoutSettings.Defaults(), true); fixture.Render(460, 320); fixture.Render(460, 320);
            LayoutTile small = pcTile(true);
            CardPanelScrollViewer scroll = Descendants<CardPanelScrollViewer>(fixture.Root).Single(viewer => viewer.IsVisible);
            HistoryTarget low = bar(small, "cpu");
            Func<bool> reachable = () => new Rect(scroll.RenderSize).Contains(fixture.Root.TranslatePoint(at(low), scroll));
            Require(scroll.ScrollableHeight > 0 && !reachable(), "the small widget does not need scrolling to its PC card");
            scroll.ScrollToBottom(); fixture.Render(460, 320);
            Require(reachable(), "scrolling does not reach the widget bars");
            double offset = scroll.VerticalOffset;
            input.Move(at(low)); input.Wheel(at(low), 120); fixture.Render(460, 320);
            Require(scroll.VerticalOffset < offset, "the wheel does not scroll over a bar");
            scroll.ScrollToBottom(); fixture.Render(460, 320);
            input.Click(at(low)); showing(small, "cpu", "a scrolled bar"); fixture.Render(460, 320);
            CloseHistory(small);
        }
        private static void CloseHistory(LayoutTile tile)
        { Descendants<Button>(tile.History).Single(item => Convert.ToString(item.Content) == "← 현재").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }

        private static void VerifyReadingPictures(Fixture fixture, HiddenInput input, Action<SystemSnapshot> sample, Func<bool, LayoutTile> pcTile, Func<LayoutTile, string, HistoryTarget> bar,
            Func<HistoryTarget, Point> at, Action<LayoutTile, string, string> showing, Action<LayoutTile> back, string evidence)
        {
            foreach (bool compact in new[] { false, true })
            foreach (double font in new[] { 1.0, 1.5 })
            {
                int width = compact ? (int)DashboardController.DefaultCompactWidth : 1280, height = compact ? (int)DashboardController.DefaultCompactHeight : 1000;
                string name = Path.Combine(evidence, "reading-" + (compact ? "widget-" : "expanded-") + font * 100 + "-");
                fixture.FontScale(font); fixture.Layout(LayoutSettings.Initial(), compact); sample(PcReadings()); fixture.Render(width, height); fixture.Render(width, height);
                LayoutTile tile = pcTile(compact);
                Rect before = tile.Bounds;
                input.Move(new Point(2, 2)); Keyboard.ClearFocus(); fixture.Render(width, height);
                fixture.Capture(name + "rest.png");
                input.Move(at(bar(tile, "gpu:gpu:b"))); bar(tile, "disk:disk:2").Focus(); fixture.Render(width, height); fixture.Capture(name + "hover-gpu-focus-disk.png");
                HistoryTarget send = Descendants<HistoryTarget>(tile.Content).FirstOrDefault(target => target.IsVisible && target.IsEnabled && target.Metric.EndsWith(":send"));
                HistoryTarget receive = Descendants<HistoryTarget>(tile.Content).First(target => target.IsVisible && target.IsEnabled && target.Metric.EndsWith(":receive"));
                input.Move(at(receive)); if (send != null) send.Focus(); fixture.Render(width, height); fixture.Capture(name + "hover-receive-focus-send.png");
                input.Click(at(bar(tile, "gpu:gpu:b"))); fixture.Render(width, height);
                Require(((SystemHistoryView)tile.History).SelectedKey == "gpu:gpu:b" && tile.Bounds == before, "opening the history from a bar moved the card");
                fixture.Capture(name + "opened-gpu.png");
                CloseHistory(tile); fixture.Render(width, height);
                Require(tile.Bounds == before, "returning from the history moved the card");
            }
        }

        private sealed class Fixture : IDisposable
        {
            internal Window Window = DashboardController.LoadWindow();
            internal DashboardController Controller;
            internal AccountView First, Second;
            internal List<AccountState> Accounts = new List<AccountState>();
            internal Grid Root;
            private HwndSource _surface;
            private int _width, _height;
            private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
            internal Fixture()
            {
                Controller = (DashboardController)FormatterServices.GetUninitializedObject(typeof(DashboardController));
                Set("_window", Window);
                foreach (FieldInfo field in typeof(DashboardController).GetFields(Flags))
                {
                    if (typeof(FrameworkElement).IsAssignableFrom(field.FieldType))
                    {
                        string name = Char.ToUpperInvariant(field.Name[1]) + field.Name.Substring(2);
                        object value = Window.FindName(name);
                        if (value != null) field.SetValue(Controller, value);
                    }
                }
                foreach (string name in new[] { "_fontTargets", "_fontTargetElements", "_performanceCards", "_performanceHistory" })
                    Set(name, Activator.CreateInstance(typeof(DashboardController).GetField(name, Flags).FieldType));
                First = (AccountView)Call("CreateAccountView", 1, "계정 1", null);
                Second = (AccountView)Call("CreateAccountView", 2, "계정 2", null);
                Set("_account1", First); Set("_account2", Second); Set("_accounts", Accounts); Set("_accountCount", 4);
                for (int n = 1; n <= 4; n++)
                {
                    AccountSnapshot snapshot = (AccountSnapshot)typeof(DashboardController).GetMethod("CreatePreviewSnapshot", BindingFlags.NonPublic | BindingFlags.Static)
                        .Invoke(null, new object[] { "예시 계정 " + n, n == 1 ? "prolite" : "plus", 75.0, 98.0, 2, 0 });
                    if (n == 1) snapshot.Primary = null;
                    if (n <= 2) snapshot.Subscription = new AccountSubscriptionInfo { Date = DateTime.Today.AddDays(n == 1 ? 25 : 9), Kind = n == 1 ? "change" : "renewal", NextPlan = n == 1 ? "plus" : null, CheckedAt = DateTime.Now };
                    // A Claude Max model limit line, so narrow windows and 100-200% fonts are checked with it shown.
                    if (n == 2) snapshot.ScopedLimits = new List<RateWindow> { new RateWindow { Name = "Fable", UsedPercent = 2, RemainingPercent = 98, DurationMinutes = 10080, ResetsAt = DateTime.Now.AddDays(3).AddHours(2) } };
                    Accounts.Add(new AccountState { Number = n, Label = "계정 " + n,
                        Client = new UnsupportedUsageAccount(AccountProviders.Codex), LastSnapshot = snapshot });
                }
                Set("_layouts", LayoutSettings.Defaults());
                Set("_layoutView", new DashboardLayoutView(Window));
                Root = (Grid)Window.Content;
                Root.Resources.MergedDictionaries.Add(Window.Resources);
                Root.SetValue(Control.FontFamilyProperty, Window.FontFamily); Root.SetValue(Control.ForegroundProperty, Window.Foreground);
                Call("CaptureFontTargets", Root);
                FontScale(1.5);
                UpdatePc(false);
                foreach (string prefix in new[] { "Cpu", "Gpu", "Memory", "Disk" })
                {
                    ((TextBlock)Window.FindName("Compact" + prefix + "Value")).Text = "28%";
                    Border bar = (Border)Window.FindName("Compact" + prefix + "Bar");
                    bar.Height = ((FrameworkElement)bar.Parent).Height * 0.28;
                }
                ((TextBlock)Window.FindName("CompactNetworkDownValue")).Text = "↓ 11.3 MB/s";
                ((TextBlock)Window.FindName("CompactNetworkUpValue")).Text = "↑ 684 KB/s";
                Window.Content = null; _surface = Surface(1280, 820); _surface.RootVisual = Root;
            }
            internal void Layout(LayoutSettings settings, bool compact)
            {
                Set("_layouts", settings); Set("_compactMode", compact); Set("_accountPage", 0);
                ((Grid)Window.FindName("CompactLayout")).Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
                ((Grid)Window.FindName("ExpandedLayout")).Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                Call("BindAccountPage");
            }
            internal void Page(int page) { Call("SetAccountPage", page); }
            internal void UpdatePc(bool extraGpu)
            {
                SystemSnapshot system = new SystemSnapshot { CpuPercent = 28, MemoryPercent = 63, MemoryUsedGb = 20, MemoryTotalGb = 32 };
                system.Gpus.Add(new GpuSnapshot { Key = "gpu:0", Name = "예시 GPU", Percent = 41 });
                if (extraGpu) system.Gpus.Add(new GpuSnapshot { Index = 1, Key = "gpu:1", Name = "추가 GPU", Percent = 12 });
                system.Disks.Add(new DiskSnapshot { Key = "disk:0", Name = "디스크 0", Percent = 12, Detail = "예시 SSD" });
                system.Networks.Add(new NetworkSnapshot { Key = "network:0", Name = "네트워크", Connected = true, Percent = 4 });
                UpdatePc(system);
            }
            internal void UpdatePc(SystemSnapshot system)
            {
                object items = typeof(DashboardController).GetMethod("BuildPerformanceItems", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { system });
                Call("UpdatePerformanceCards", items);
            }
            internal LayoutEditor Editor(LayoutSettings settings, bool compact, Action<LayoutSettings> preview, Action<LayoutSettings> save)
            {
                _surface.RootVisual = null;
                // Render supplies window typography for the detached HwndSource.
                // Reattach with genuine inheritance, not fixture-local overrides.
                Root.ClearValue(Control.FontSizeProperty);
                Root.ClearValue(TextOptions.TextFormattingModeProperty);
                if (Window.Content == null) Window.Content = Root;
                return new LayoutEditor(settings, compact, 4, Window, (DashboardLayoutView)typeof(DashboardController).GetField("_layoutView", Flags).GetValue(Controller),
                    (draft, mode, selected) => {
                        Layout(draft, mode);
                        if (selected != null && selected.StartsWith("account"))
                        {
                            int index = Array.IndexOf(draft.Mode(mode).VisibleAccounts(4), Int32.Parse(selected.Substring(7)));
                            if (index >= 0) Page(index / 2);
                        }
                        preview(draft);
                    }, save);
            }
            internal void FontScale(double scale) { Call("ApplyFontScale", scale, false); }
            internal void Render(int width, int height)
            {
                if (Window.Content == Root) { Window.Content = null; _surface.RootVisual = Root; }
                // Detaching removes Window's inherited Display formatting. Keep
                // the actual dashboard measurement contract in hidden fixtures.
                Root.SetValue(Control.FontSizeProperty, Window.FontSize);
                Root.SetValue(TextOptions.TextFormattingModeProperty, TextOptions.GetTextFormattingMode(Window));
                _width = width; _height = height;
                Root.Measure(new Size(width, height)); Root.Arrange(new Rect(0, 0, width, height)); Root.UpdateLayout();
            }
            internal void Capture(string path) { LayoutRegressionTests.Capture(Root, _width, _height, path); }
            internal void Set(string name, object value) { typeof(DashboardController).GetField(name, Flags).SetValue(Controller, value); }
            internal object Call(string name, params object[] args) { return typeof(DashboardController).GetMethod(name, Flags).Invoke(Controller, args); }
            public void Dispose() { _surface.Dispose(); }
        }
    }
}
