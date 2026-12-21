using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CodexUsageMeter
{
    internal sealed class LayoutItemSettings
    {
        public string Id { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }

        internal bool Normalize()
        {
            if (String.IsNullOrWhiteSpace(Id) || Id.Length > 80 ||
                new[] { X, Y, Width, Height }.Any(value => Double.IsNaN(value) || Double.IsInfinity(value)) || Width <= 0 || Height <= 0) return false;
            Width = Math.Max(0.025, Math.Min(1, Width)); Height = Math.Max(0.02, Math.Min(1, Height));
            X = Math.Max(0, Math.Min(1 - Width, X)); Y = Math.Max(0, Math.Min(1 - Height, Y));
            return true;
        }
    }

    internal sealed class LayoutCardSettings
    {
        public string Id { get; set; }
        public bool Visible { get; set; }
        public int Span { get; set; }
        public int Size { get; set; }
        public List<string> Sections { get; set; }
        public List<LayoutItemSettings> ItemLayouts { get; set; }
        public List<string> HiddenItems { get; set; }

        public LayoutCardSettings() { Visible = true; Span = 1; Size = 1; Sections = new List<string>(); ItemLayouts = new List<LayoutItemSettings>(); HiddenItems = new List<string>(); }
        public bool Shows(string section) { return Sections.Contains(section); }
        public bool ShowsItem(string id) { return !HiddenItems.Contains(id); }
        public void SetItemVisible(string id, bool visible)
        {
            HiddenItems.RemoveAll(value => value == id);
            if (!visible) HiddenItems.Add(id);
        }
        public void SetSection(string section, bool visible)
        {
            Sections.RemoveAll(value => value == section);
            if (visible) Sections.Add(section);
        }
    }

    internal sealed class LayoutModeSettings
    {
        public int Columns { get; set; }
        public bool HideUnavailable { get; set; }
        public bool PcBarLayout { get; set; }
        public List<LayoutItemSettings> PreviousPcItemLayouts { get; set; }
        public List<LayoutCardSettings> Cards { get; set; }

        public LayoutModeSettings() { Columns = 1; HideUnavailable = true; Cards = new List<LayoutCardSettings>(); PreviousPcItemLayouts = new List<LayoutItemSettings>(); }
        public LayoutCardSettings Card(string id) { return Cards.First(card => card.Id == id); }
        public int[] VisibleAccounts(int count) { return VisibleAccounts(Enumerable.Range(1, count)); }
        public int[] VisibleAccounts(IEnumerable<int> shown)
        {
            HashSet<int> slots = new HashSet<int>(shown);
            return Cards.Where(card => card.Visible && card.Id.StartsWith("account"))
                .Select(card => Int32.Parse(card.Id.Substring(7))).Where(slots.Contains).ToArray();
        }
        public void Move(string id, string targetId)
        {
            int from = Cards.FindIndex(card => card.Id == id), to = Cards.FindIndex(card => card.Id == targetId);
            if (from < 0 || to < 0 || from == to) return;
            LayoutCardSettings moved = Cards[from];
            Cards.RemoveAt(from);
            Cards.Insert(to, moved);
        }
        public void ArrangeAccounts(int[] order)
        {
            int[] places = Enumerable.Range(0, Cards.Count).Where(index => Cards[index].Id.StartsWith("account")).ToArray();
            LayoutCardSettings[] ordered = order.Select(number => Cards.FirstOrDefault(card => card.Id == "account" + number))
                .Where(card => card != null).ToArray();
            if (ordered.Length != places.Length) return;
            for (int i = 0; i < places.Length; i++) Cards[places[i]] = ordered[i];
        }
        public void UseSingleAccount(int number, bool compact)
        {
            Columns = compact ? 1 : 2;
            HideUnavailable = true;
            foreach (LayoutCardSettings card in Cards)
            {
                card.Visible = card.Id == "pc" || card.Id == "account" + number;
                card.Span = 1;
                card.Size = 1;
            }
        }
    }

    // Display order of account slots; slots keep their profile folders, only positions change.
    internal static class AccountOrder
    {
        internal static int[] Parse(string text)
        {
            List<int> order = new List<int>();
            foreach (string part in (text ?? String.Empty).Split(','))
            {
                int number;
                if (Int32.TryParse(part.Trim(), out number) && number >= 1 && number <= 4 && !order.Contains(number)) order.Add(number);
            }
            for (int number = 1; number <= 4; number++) if (!order.Contains(number)) order.Add(number);
            return order.ToArray();
        }
        internal static string Format(int[] order) { return String.Join(",", order); }
        internal static int Position(int[] order, int slot) { return Array.IndexOf(order, slot) + 1; }
        // The account count shows the top entries of the order, whichever slots they are.
        internal static int[] Shown(int[] order, int count) { return order.Take(Math.Max(1, Math.Min(4, count))).ToArray(); }
        internal static int[] Move(int[] order, int slot, int offset)
        {
            List<int> moved = order.ToList();
            int from = moved.IndexOf(slot), to = from + offset;
            if (from < 0 || to < 0 || to >= moved.Count) return order;
            moved.RemoveAt(from); moved.Insert(to, slot);
            return moved.ToArray();
        }
    }

    internal sealed class LayoutSettings
    {
        public int Version { get; set; }
        public LayoutModeSettings Expanded { get; set; }
        public LayoutModeSettings Widget { get; set; }
        public List<SubscriptionEntry> Subscriptions { get; set; }
        public LayoutSettings() { Version = 1; Subscriptions = new List<SubscriptionEntry>(); }
        public LayoutModeSettings Mode(bool compact) { return compact ? Widget : Expanded; }
        public LayoutSettings Copy() { return Parse(ToJson()); }
        public string ToJson() { return new JavaScriptSerializer().Serialize(this); }

        public static LayoutSettings Defaults()
        {
            return new LayoutSettings { Expanded = DefaultMode(false), Widget = DefaultMode(true) };
        }
        // A meter without a saved layout starts here. Accounts 3-4 and the full dashboard keep the automatic arrangement.
        public static LayoutSettings Initial()
        {
            LayoutSettings settings = Defaults();
            Arrange(settings.Widget.Card("account1"), Item("header", 0, 0, 1, .2196), Item("weekly", 0, .3292, .3256, .5714), Item("short", .3223, .3108, .3041, .608),
                Item("countdown", .6264, .346, .3736, .5377), Item("subscription", .0796, .9005, .4919, .0995), Item("credits", .6867, .9005, .253, .0995));
            Arrange(settings.Widget.Card("account2"), Item("header", 0, 0, 1, .1852), Item("weekly", 0, .2415, .3097, .5434), Item("short", .3097, .2415, .3097, .5434),
                Item("countdown", .6132, .2557, .3868, .4886), Item("subscription", .0514, .8544, .5165, .1044), Item("credits", .6633, .8544, .2866, .1127));
            Arrange(settings.Widget.Card("pc"), new[] { Item("header", 0, 0, 1, .1517), Item("cpu", .1092, .1498, .1675, .7089), Item("gpu", .3398, .1498, .1675, .7089),
                Item("ram", .5704, .1498, .1675, .7089), Item("disk", .801, .1498, .1675, .7089) }.Concat(SplitNetwork(Item("network", .0893, .9242, .836, .0758))).ToArray());
            return settings;
        }
        // The widget's download and upload bars share their row as the XAML columns *, NetworkGap*, *.
        internal const double NetworkGap = 0.32;
        internal static LayoutItemSettings[] SplitNetwork(LayoutItemSettings network)
        {
            double bar = network.Width / (2 + NetworkGap);
            return new[] { Item("networkDown", network.X, network.Y, bar, network.Height),
                Item("networkUp", network.X + network.Width - bar, network.Y, bar, network.Height) };
        }
        // Before the two bars became separate items the widget PC card saved them as one "network" item.
        private static void SplitNetworkItem(LayoutCardSettings pc)
        {
            int index = pc.ItemLayouts.FindIndex(item => item.Id == "network");
            if (index >= 0)
            {
                LayoutItemSettings network = pc.ItemLayouts[index];
                pc.ItemLayouts.RemoveAt(index);
                pc.ItemLayouts.InsertRange(index, SplitNetwork(network).Where(item => !pc.ItemLayouts.Any(existing => existing.Id == item.Id) && item.Normalize()).ToList());
            }
            if (pc.HiddenItems.Remove("network"))
                foreach (string id in new[] { "networkDown", "networkUp" })
                    if (!pc.HiddenItems.Contains(id)) pc.HiddenItems.Add(id);
        }
        private static void Arrange(LayoutCardSettings card, params LayoutItemSettings[] items)
        {
            card.Size = 0;
            card.ItemLayouts = items.Where(item => item.Normalize()).ToList();
        }
        private static LayoutItemSettings Item(string id, double x, double y, double width, double height)
        {
            return new LayoutItemSettings { Id = id, X = x, Y = y, Width = width, Height = height };
        }
        public static LayoutModeSettings DefaultMode(bool compact)
        {
            LayoutModeSettings mode = new LayoutModeSettings { Columns = compact ? 1 : 3, PcBarLayout = compact };
            for (int number = 1; number <= 4; number++)
                mode.Cards.Add(new LayoutCardSettings { Id = "account" + number,
                    Sections = new List<string>(compact ? new[] { "short", "weekly", "credits" } :
                        new[] { "short", "weekly", "credits", "stats", "calendar" }) });
            mode.Cards.Add(new LayoutCardSettings { Id = "pc", Sections = new List<string>(new[] { "cpu", "gpu", "ram", "disk", "network" }) });
            return mode;
        }
        public static LayoutSettings Parse(string json)
        {
            LayoutSettings parsed = null;
            if (!String.IsNullOrWhiteSpace(json) && json.Length <= 65536)
            {
                try { parsed = new JavaScriptSerializer().Deserialize<LayoutSettings>(json); }
                catch (Exception) { }
            }
            if (parsed == null || parsed.Version != 1) return Initial();
            parsed.Expanded = Normalize(parsed.Expanded, false);
            parsed.Widget = Normalize(parsed.Widget, true);
            parsed.Subscriptions = SubscriptionEntry.Normalize(parsed.Subscriptions);
            return parsed;
        }
        private static LayoutModeSettings Normalize(LayoutModeSettings input, bool compact)
        {
            if (input == null) return DefaultMode(compact);
            LayoutModeSettings defaults = DefaultMode(compact);
            input.Columns = Math.Max(1, Math.Min(3, input.Columns));
            List<LayoutCardSettings> cards = new List<LayoutCardSettings>();
            foreach (LayoutCardSettings card in input.Cards ?? new List<LayoutCardSettings>())
            {
                if (card == null || !defaults.Cards.Any(value => value.Id == card.Id) || cards.Any(value => value.Id == card.Id)) continue;
                card.Span = Math.Max(1, Math.Min(3, card.Span));
                card.Size = Math.Max(0, Math.Min(2, card.Size));
                card.ItemLayouts = (card.ItemLayouts ?? new List<LayoutItemSettings>()).Where(item => item != null && item.Normalize())
                    .GroupBy(item => item.Id, StringComparer.Ordinal).Select(group => group.First()).Take(128).ToList();
                card.HiddenItems = (card.HiddenItems ?? new List<string>()).Where(id => !String.IsNullOrWhiteSpace(id) && id.Length <= 80)
                    .Distinct(StringComparer.Ordinal).Take(128).ToList();
                List<string> allowed = defaults.Card(card.Id).Sections;
                card.Sections = card.Sections == null ? new List<string>(allowed) : card.Sections.Where(allowed.Contains).Distinct().ToList();
                cards.Add(card);
            }
            foreach (LayoutCardSettings card in defaults.Cards)
                if (!cards.Any(value => value.Id == card.Id)) cards.Add(card);
            input.Cards = cards;
            if (compact && !input.PcBarLayout)
            {
                // Convert only the obsolete PC interior once. Keep the old coordinates
                // recoverable when the user saves, without resetting other cards or hidden items.
                LayoutCardSettings pc = input.Card("pc");
                input.PreviousPcItemLayouts = pc.ItemLayouts;
                pc.ItemLayouts = new List<LayoutItemSettings>();
                input.PcBarLayout = true;
            }
            if (compact) SplitNetworkItem(input.Card("pc"));
            return input;
        }
    }

    internal static class LayoutSettingsStore
    {
        private const string KeyPath = "Software\\CodexUsageMeter";
        public static LayoutSettings Load()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(KeyPath, false))
                return LayoutSettings.Parse(key == null ? null : Convert.ToString(key.GetValue("LayoutV1")));
        }
        public static void Save(LayoutSettings settings)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath))
            {
                if (key == null) throw new InvalidOperationException("배치 설정을 저장할 수 없습니다.");
                key.SetValue("LayoutV1", settings.ToJson(), RegistryValueKind.String);
            }
        }
    }
}
