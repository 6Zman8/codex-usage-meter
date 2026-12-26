using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexUsageMeter
{
    internal static class UsageHistoryRegressionTests
    {
        internal static void Run(Action<string> report, string evidenceRoot)
        {
            string root = Path.Combine(evidenceRoot, "history-fixtures-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            UsageHistoryStore store = new UsageHistoryStore(root);
            string key = new String('a', 64), other = new String('b', 64);
            DateTime time = new DateTime(2026, 10, 31, 23, 57, 0, DateTimeKind.Utc);
            DateTime reset = time.AddMinutes(3);
            store.Record(Snapshot(key, time, 80, reset));
            store.Record(Snapshot(key, time.AddMinutes(1), 37, reset));
            store.Record(Snapshot(key, time.AddMinutes(2), 37, reset));
            var saved = new UsageHistoryStore(root).Read(key);
            Require(saved.Count == 2 && saved[1].LastUtc == time.AddMinutes(2) && saved[1].Primary.RemainingPercent == 37,
                "persisted history must retain changes and the latest unchanged observation");
            report("PASS history: restart persistence and unchanged samples retain the last observation");
            {
                // Two meters overlapping during an update restart can leave a sample that starts exactly where the previous ended.
                string touchingRoot = Path.Combine(root, "touching");
                UsageHistoryStore touching = new UsageHistoryStore(touchingRoot);
                DateTime start = new DateTime(2026, 10, 27, 9, 20, 0, DateTimeKind.Utc), resetAt = start.AddHours(2);
                touching.Record(Snapshot(key, start, 80, resetAt));
                touching.Record(Snapshot(key, start.AddMinutes(1), 70, resetAt));
                string monthPath = Path.Combine(touchingRoot, key, "2026-10.json");
                var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
                UsageHistoryMonth month = serializer.Deserialize<UsageHistoryMonth>(File.ReadAllText(monthPath));
                UsageHistorySample previous = month.Samples.Last();
                month.Samples.Add(new UsageHistorySample { FirstUtc = previous.LastUtc, LastUtc = previous.LastUtc, Plan = previous.Plan,
                    Primary = new UsageHistoryQuota { RemainingPercent = 65, DurationMinutes = previous.Primary.DurationMinutes, ResetsAtUtc = previous.Primary.ResetsAtUtc } });
                File.WriteAllText(monthPath, serializer.Serialize(month));
                touching.Record(Snapshot(key, start.AddMinutes(3), 60, resetAt));
                var resumed = new UsageHistoryStore(touchingRoot).Read(key);
                Require(resumed.Count == 4 && resumed.Last().Primary.RemainingPercent == 60,
                    "a sample touching the previous one must not block reading or later recording");
                report("PASS history: a sample starting where the previous ended (update overlap) keeps history readable and writable");
            }

            store.Record(Snapshot(other, time, 12, reset));
            Require(store.Read(other).Single().Primary.RemainingPercent == 12 && store.Read(key).Count == 2,
                "accounts mixed their history");
            Require(UsageHistoryStore.AccountKey("account-a", "A@example.test") == UsageHistoryStore.AccountKey("account-a", "a@example.test") &&
                UsageHistoryStore.AccountKey("account-b", "a@example.test") != UsageHistoryStore.AccountKey("account-a", "a@example.test"), "unstable account identity");
            Require(UsageHistoryStore.AccountKey(null, "a@example.test") == null, "missing identity became a shared account");
            report("PASS history: stable account identity separates accounts independently of slots and plans");

            store.Record(Snapshot(key, reset.AddSeconds(5), 100, reset.AddHours(5)));
            saved = store.Read(key);
            var periods = UsageHistoryStore.Periods(saved).Where(p => p.Slot == "primary").ToList();
            Require(periods.Count == 2 && periods[0].Quota.RemainingPercent == 37 && periods[0].LastUtc == time.AddMinutes(2) &&
                periods[0].EndKind == "scheduled" && periods[1].EndKind == null, "reset overwrote the pre-reset remaining quota");
            Require(Directory.GetFiles(Path.Combine(root, key), "????-??.json").Length == 2, "month rollover lost history");
            report("PASS history: monthly rollover and scheduled reset preserve 37 percent before reset");

            var invalid = Snapshot(key, reset.AddMinutes(1), 0, reset.AddHours(5));
            invalid.Error = "offline"; store.Record(invalid);
            invalid.Error = null; invalid.IsAuthenticated = false; store.Record(invalid);
            invalid.IsAuthenticated = true; invalid.Primary.RemainingPercent = Double.NaN; store.Record(invalid);
            invalid.Primary = null; store.Record(invalid);
            store.Record(Snapshot(key, time, 0, reset));
            Require(store.Read(key).Count == 3, "failed, missing, invalid or out-of-order observations altered history");
            report("PASS history: failed, missing, invalid and old responses cannot create usage");

            var stale = Snapshot(other, reset.AddMinutes(1), 0, reset);
            store.Record(stale);
            Require(store.Read(other).Single().Primary.RemainingPercent == 12, "expired server data replaced a pre-reset value");
            periods = UsageHistoryStore.Periods(store.Read(other));
            Require(periods.Single().EndKind == null, "time alone invented a confirmed reset");
            report("PASS history: stale quota and offline gaps do not invent resets or zero remaining");

            string changedKey = new String('c', 64);
            store.Record(Snapshot(changedKey, time, 20, reset));
            store.Record(Snapshot(changedKey, time.AddMinutes(1), 100, reset));
            var changed = Snapshot(changedKey, time.AddMinutes(2), 90, reset); changed.PlanType = "pro"; store.Record(changed);
            periods = UsageHistoryStore.Periods(store.Read(changedKey));
            Require(periods.Count == 3 && periods[0].EndKind == "changed" && periods[1].EndKind == "changed", "manual or plan change was called a scheduled reset");
            report("PASS history: increases and plan changes are separate from scheduled resets");

            string weeklyKey = new String('d', 64);
            var weekly = Snapshot(weeklyKey, time, 60, reset); weekly.Secondary = weekly.Primary; weekly.Primary = null;
            weekly.Secondary.DurationMinutes = 10080; weekly.Secondary.ResetsAt = time.AddDays(7); store.Record(weekly);
            Require(store.Read(weeklyKey).Single().Primary == null && UsageHistoryStore.Periods(store.Read(weeklyKey)).Single().Slot == "secondary",
                "weekly-only account gained fabricated short quota");
            report("PASS history: weekly-only accounts retain unknown short quota");

            var beforePlanChange = Snapshot(key, time, 37, reset);
            var afterPlanChange = Snapshot(key, time.AddMinutes(1), 65, time.AddDays(7));
            afterPlanChange.Primary.DurationMinutes = 10080;
            afterPlanChange.Secondary = afterPlanChange.Primary; afterPlanChange.Primary = null; afterPlanChange.PlanType = "prolite";
            var transitionStore = new UsageHistoryStore(Path.Combine(root, "plan-transition"));
            transitionStore.Record(beforePlanChange); transitionStore.Record(afterPlanChange);
            Require(UsageHistoryStore.Periods(transitionStore.Read(key)).Single(p => p.Slot == "primary").EndKind == "changed",
                "removed short quota remains in progress after a weekly-only plan change");
            afterPlanChange.PlanType = "plus";
            transitionStore = new UsageHistoryStore(Path.Combine(root, "temporary-missing"));
            transitionStore.Record(beforePlanChange); transitionStore.Record(afterPlanChange);
            Require(UsageHistoryStore.Periods(transitionStore.Read(key)).Single(p => p.Slot == "primary").EndKind == null,
                "a temporarily missing quota was incorrectly closed as a plan change");
            report("PASS history: weekly-only plan changes end removed quotas while temporary gaps do not");

            var unknownReset = Snapshot(weeklyKey, time.AddMinutes(1), 0, reset); unknownReset.Primary.ResetsAt = null;
            store.Record(unknownReset);
            Require(store.Read(weeklyKey).Last().Primary.RemainingPercent == 0 &&
                UsageHistoryStore.Periods(store.Read(weeklyKey)).Last().Quota.ResetsAtUtc == null, "zero quota or unknown reset time was fabricated");
            report("PASS history: real zero remaining is distinct from missing quota and missing reset time");

            string file = Path.Combine(root, key, "2026-11.json");
            File.WriteAllText(file, "broken original");
            bool rejected = false;
            try { store.Record(Snapshot(key, reset.AddMinutes(2), 90, reset.AddHours(5))); } catch (InvalidDataException) { rejected = true; }
            Require(rejected && File.ReadAllText(file) == "broken original", "corrupt original was silently overwritten");
            report("PASS history: corrupt original blocks writes and is preserved");

            string damagedAccount = Path.Combine(root, other, "account.json");
            File.WriteAllText(damagedAccount, "broken account metadata");
            var accounts = store.Accounts();
            Require(accounts.Any(a => a.Key == key && a.Label == "fixture@example.test") &&
                accounts.Any(a => a.Key == other && a.MetadataUnavailable) && File.ReadAllText(damagedAccount) == "broken account metadata",
                "one damaged account metadata file blocked healthy accounts or was overwritten");
            report("PASS history: damaged account metadata is isolated from healthy account history");
            foreach (string invalidDate in new[] { "broken-date", "/Date(broken)/" })
            {
                string damagedJson = "{\"Key\":\"" + other + "\",\"Label\":\"fixture\",\"LastUtc\":\"" + invalidDate + "\"}";
                File.WriteAllText(damagedAccount, damagedJson);
                Require(store.Accounts().Any(a => a.Key == key && !a.MetadataUnavailable) &&
                    store.Accounts().Any(a => a.Key == other && a.MetadataUnavailable) && File.ReadAllText(damagedAccount) == damagedJson,
                    "invalid metadata timestamp blocked healthy accounts or changed the damaged file");
            }
            report("PASS history: malformed metadata timestamps are isolated without modifying their originals");

            string failureRoot = Path.Combine(root, "write-failure");
            string blockingPath = Path.Combine(failureRoot, key, "2026-10.json");
            Directory.CreateDirectory(blockingPath);
            var failureStore = new UsageHistoryStore(failureRoot);
            for (int i = 0; i < 3; i++)
            {
                bool failed = false;
                try { failureStore.Record(Snapshot(key, time.AddSeconds(i), 25, reset)); } catch (IOException) { failed = true; }
                Require(failed, "blocked publication did not report failure");
            }
            Require(Directory.GetFiles(Path.GetDirectoryName(blockingPath), "*.pending*").Length == 1 && Directory.Exists(blockingPath),
                "failed publication accumulated duplicate staging files or changed the original target");
            report("PASS history: repeated publication failures retain only one staging file and preserve the target");

            string content = String.Join("\n", Directory.GetFiles(root, "*.json", SearchOption.AllDirectories).Select(File.ReadAllText));
            Require(!content.Contains("access_token") && !content.Contains("id_token") && !content.Contains("refresh_token"), "authentication data leaked to history");

            TestStorage(root, report);

            Window dashboard = DashboardController.LoadWindow();
            try
            {
                foreach (string prefix in new[] { "Account1", "Account2", "CompactAccount1", "CompactAccount2" })
                    Require(dashboard.FindName(prefix + "HistoryButton") is Button, "history entry missing from " + prefix);
                report("PASS history: accessible from expanded and compact account cards");
            }
            finally { dashboard.Close(); }

            TestChart(report);
            TestView(root, evidenceRoot, report);
        }

        private static void TestStorage(string root, Action<string> report)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
            string storage = Path.Combine(root, "storage"), key = new String('1', 64);
            UsageHistoryStore store = new UsageHistoryStore(storage);
            DateTime start = new DateTime(2026, 11, 3, 8, 0, 0, DateTimeKind.Utc), reset = start.AddHours(5).AddMilliseconds(932), week = start.AddDays(4);
            // Every reading must leave what 1.11.26 leaves, and the kept statistics must be those of the stored samples.
            Action<AccountSnapshot> record = delegate(AccountSnapshot reading)
            {
                string path = Path.Combine(storage, reading.HistoryKey, reading.RateLimitsObservedAtUtc.ToString("yyyy-MM") + ".json");
                byte[] before = File.Exists(path) ? File.ReadAllBytes(path) : null;
                string expected = Legacy(storage, reading);
                store.Record(reading);
                if (expected != null) Require(Content(File.ReadAllText(path)) == Content(expected), "a month file differs from what 1.11.26 writes for the same readings");
                else Require(before == null ? !File.Exists(path) : before.SequenceEqual(File.ReadAllBytes(path)), "a reading that 1.11.26 ignores changed the month file");
                Require(store.WeeklyPercentByDay(reading.HistoryKey).SequenceEqual(UsageHistoryStats.WeeklyPercentByDay(store.Read(reading.HistoryKey))),
                    "kept statistics differ from the statistics of the stored samples");
            };
            string plan = "Max \"20x\" <\u00e4&'\ud55c>\\";
            record(Reading(key, start, "plus", 80, 97, reset, week));
            record(Reading(key, start.AddMinutes(1), "plus", 80, 97, reset, week));
            record(Reading(key, start.AddMinutes(2), "plus", 79.5, 97, reset, week));
            record(Reading(key, start.AddMinutes(5), "plus", 79.5, 97, reset, week));
            AccountSnapshot fine = Reading(key, start.AddMinutes(6).AddTicks(5123), "plus", 100.0 / 3, 1E-05, reset.AddTicks(77), week);
            record(fine); record(fine);
            record(Reading(key, start.AddMinutes(7), plan, 0, 96.875, reset, null));
            record(Reading(key, start.AddMinutes(8), plan, null, 96.875, null, null));
            record(Reading(key, start.AddMinutes(8), plan, 50, 96.875, reset, null));
            record(Reading(key, start.AddMinutes(-3), "plus", 50, 96.875, reset, week));
            record(Reading(key, start.AddDays(6), "plus", 100, 100, start.AddDays(6).AddHours(5), start.AddDays(11)));
            record(Reading(key, new DateTime(2026, 12, 1, 0, 0, 30, DateTimeKind.Utc), "plus", 64, 88, new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc), start.AddDays(32)));
            record(Reading(key, start.AddMinutes(20), "plus", 50, 96.875, reset, week));
            List<string> legacy = Directory.GetFiles(Path.Combine(storage, key), "????-??.json").OrderBy(p => p, StringComparer.Ordinal)
                .SelectMany(p => serializer.Deserialize<UsageHistoryMonth>(File.ReadAllText(p)).Samples).Select(Text).ToList();
            Require(legacy.Count >= 8 && legacy.Any(s => s.Contains(plan)) && store.Read(key).Select(Text).SequenceEqual(legacy),
                "the stored months do not read back the way 1.11.26 reads them");
            report("PASS history storage: extended, appended, fractional, escaped, ignored and next-month readings leave what 1.11.26 leaves");

            string other = new String('2', 64), otherPath = Path.Combine(storage, other, "2026-11.json");
            DateTime month = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), later = month.AddDays(2);
            Func<int, AccountSnapshot> next = minute => Reading(other, later.AddMinutes(minute), "pro", 70 - minute, 60 - minute * 0.125, later.AddHours(5), later.AddDays(7));
            Directory.CreateDirectory(Path.GetDirectoryName(otherPath));
            string text = MonthText(other, month, 700, true);
            File.WriteAllText(otherPath, text);
            Require(store.Read(other).Select(Text).SequenceEqual(serializer.Deserialize<UsageHistoryMonth>(text).Samples.Select(Text)),
                "a month with the other property orders of 1.11.26 reads differently");
            record(next(0));
            byte[] kept = Encoding.UTF8.GetBytes(text), grown = File.ReadAllBytes(otherPath);
            Require(grown.Length > kept.Length && kept.Take(kept.Length - 2).SequenceEqual(grown.Take(kept.Length - 2)), "a new reading rewrote the samples already stored");

            UsageHistoryMonth foreign = serializer.Deserialize<UsageHistoryMonth>(File.ReadAllText(otherPath));
            foreign.Samples.Add(new UsageHistorySample { FirstUtc = later.AddSeconds(20), LastUtc = later.AddSeconds(20), Plan = "pro",
                Secondary = new UsageHistoryQuota { RemainingPercent = 55, DurationMinutes = 10080, ResetsAtUtc = later.AddDays(7) } });
            File.WriteAllText(otherPath, serializer.Serialize(foreign));
            Require(store.WeeklyPercentByDay(other).SequenceEqual(UsageHistoryStats.WeeklyPercentByDay(store.Read(other))), "statistics ignored a reading another meter stored");
            record(next(1));
            // The same name, size and time with other content: first an earlier sample only, then the last one as well.
            foreach (bool last in new[] { false, true })
            {
                DateTime time = File.GetLastWriteTimeUtc(otherPath);
                foreign = serializer.Deserialize<UsageHistoryMonth>(File.ReadAllText(otherPath));
                foreign.Samples[1].Secondary.RemainingPercent = last ? 99.375 : 99.625;
                if (last) foreign.Samples.Last().Primary.RemainingPercent = 11;
                byte[] same = Encoding.UTF8.GetBytes(serializer.Serialize(foreign));
                Require(same.Length == new FileInfo(otherPath).Length, "fixture: the changed file must keep its size");
                File.WriteAllBytes(otherPath, same); File.SetLastWriteTimeUtc(otherPath, time);
                record(next(last ? 6 : 2));
                List<UsageHistorySample> read = store.Read(other);
                Require(read[1].Secondary.RemainingPercent == (last ? 99.375 : 99.625) && (!last || read[read.Count - 2].Primary.RemainingPercent == 11),
                    "a file changed under the same name, size and time was continued from what the meter remembered");
            }
            File.Copy(otherPath + ".bak", otherPath, true);
            record(next(10));
            int stored = store.Read(other).Count;
            File.WriteAllText(otherPath, File.ReadAllText(otherPath).Replace("{\"", "{ \"") + "\r\n");
            Require(store.Read(other).Count == stored, "a month in another layout that 1.11.26 reads was not read");
            record(next(20));
            Require(!File.ReadAllText(otherPath).Contains("{ \""), "a month in another layout was not rewritten whole");
            File.Delete(otherPath);
            record(next(30));
            Require(store.Read(other).Count == 1, "a deleted month was not started again");
            report("PASS history storage: other property orders, another meter's readings, a same-size same-time change, a restored backup, another layout and a deleted month are continued from the file");

            string damaged = new String('3', 64), damagedPath = Path.Combine(storage, damaged, "2026-11.json");
            Directory.CreateDirectory(Path.GetDirectoryName(damagedPath));
            File.WriteAllText(damagedPath, MonthText(damaged, month, 600, true));
            int minutes = 0, held = 600;
            next = minute => Reading(damaged, later.AddMinutes(minute), "pro", 70 - minute % 60, 60 - minute * 0.125, later.AddHours(5).AddMinutes(minute), later.AddDays(7));
            Func<int> pending = () => Directory.GetFiles(Path.GetDirectoryName(damagedPath), "*.pending*").Length;
            Action<Func<byte[], byte[]>> damage = delegate(Func<byte[], byte[]> change)
            {
                // A successful reading first, so that the meter remembers the file it is about to find damaged.
                store.Record(next(minutes += 3)); held++;
                byte[] intact = File.ReadAllBytes(damagedPath), backup = File.ReadAllBytes(damagedPath + ".bak"), broken = change(intact);
                DateTime time = File.GetLastWriteTimeUtc(damagedPath);
                UsageHistoryMonth accepted = null;
                try { accepted = serializer.Deserialize<UsageHistoryMonth>(Encoding.UTF8.GetString(broken)); } catch (ArgumentException) { } catch (InvalidOperationException) { }
                Require(accepted == null, "fixture: 1.11.26 reads the damaged file");
                File.WriteAllBytes(damagedPath, broken); File.SetLastWriteTimeUtc(damagedPath, time);
                Require(Throws<InvalidDataException>(() => store.Record(next(minutes + 3))) && Throws<InvalidDataException>(() => store.Read(damaged)),
                    "a damaged month was read or written");
                File.SetLastWriteTimeUtc(damagedPath, time.AddSeconds(2));
                Require(Throws<InvalidDataException>(() => store.WeeklyPercentByDay(damaged)), "a damaged month still gave statistics");
                Require(File.ReadAllBytes(damagedPath).SequenceEqual(broken) && File.ReadAllBytes(damagedPath + ".bak").SequenceEqual(backup) && pending() <= 1,
                    "a damaged month or its backup was replaced");
                File.WriteAllBytes(damagedPath, intact);
            };
            int size = (int)new FileInfo(damagedPath).Length;
            Require(size > 2 * 65536 + 4096, "fixture: the month must span several read windows");
            // Counted from the start, or from the end when negative.
            foreach (int spot in new[] { 0, 1, 20, 101, 65535, 65536, 65537, 131072, -40, -2, -1 }.Concat(Enumerable.Range(1, 6).Select(i => size / 7 * i)))
                damage(bytes => { byte[] broken = (byte[])bytes.Clone(); int at = spot < 0 ? broken.Length + spot : spot; broken[at] = (byte)(broken[at] == '"' ? 'x' : '"'); return broken; });
            foreach (int length in new[] { 0, 1, 30, size / 2, 65536, -2, -1 })
                damage(bytes => bytes.Take(length < 0 ? bytes.Length + length : length).ToArray());
            damage(bytes => bytes.Concat(new[] { (byte)'x' }).ToArray());
            record(next(minutes += 3));
            Require(store.Read(damaged).Count == held + 1, "readings between the damaged months were lost or stored twice");
            byte[] whole = File.ReadAllBytes(damagedPath);
            using (FileStream big = new FileStream(damagedPath, FileMode.Open, FileAccess.Write)) big.SetLength(32 * 1024 * 1024 + 1);
            Require(Throws<InvalidDataException>(() => store.Record(next(minutes + 3))) && new FileInfo(damagedPath).Length == 32 * 1024 * 1024 + 1,
                "an oversized month was read or replaced");
            File.WriteAllBytes(damagedPath, whole);
            report("PASS history storage: damage anywhere in a large month, a cut-off or oversized month is reported and neither it nor its backup is replaced");

            record(next(minutes += 3));
            byte[] target = File.ReadAllBytes(damagedPath), bak = File.ReadAllBytes(damagedPath + ".bak");
            AccountSnapshot blocked = next(minutes += 3);
            using (new FileStream(damagedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                for (int i = 0; i < 3; i++) Require(Throws<IOException>(() => store.Record(blocked)), "a replacement that failed was not reported");
            Require(File.ReadAllBytes(damagedPath).SequenceEqual(target) && File.ReadAllBytes(damagedPath + ".bak").SequenceEqual(bak) && pending() == 1,
                "a failed replacement changed the month or its backup, or left more than one staging file");
            Require(store.WeeklyPercentByDay(damaged).SequenceEqual(UsageHistoryStats.WeeklyPercentByDay(store.Read(damaged))), "statistics counted a reading that was not stored");
            record(blocked);
            Require(pending() == 0 && File.ReadAllBytes(damagedPath + ".bak").SequenceEqual(target), "the reading was not stored once the replacement worked again");
            report("PASS history storage: a failed replacement keeps the month and its backup, leaves one staging file and is made up for by the next reading");

            // The minute cycle of DashboardController.RefreshAccountsAsync: every Record, then the statistics of two accounts.
            string cycleRoot = Path.Combine(root, "cycle");
            string[] keys = { new String('4', 64), new String('5', 64), new String('6', 64) };
            UsageHistoryStore meter = new UsageHistoryStore(cycleRoot);
            for (int i = 0; i < keys.Length; i++)
            {
                Directory.CreateDirectory(Path.Combine(cycleRoot, keys[i]));
                File.WriteAllText(Path.Combine(cycleRoot, keys[i], "2026-10.json"), MonthText(keys[i], month.AddMonths(-1), 3000, i == 1));
                File.WriteAllText(Path.Combine(cycleRoot, keys[i], "2026-11.json"), MonthText(keys[i], month, 6000 - 2000 * i, i != 1));
            }
            Require(keys.All(k => new FileInfo(Path.Combine(cycleRoot, k, "2026-11.json")).Length > 512 * 1024), "fixture: the months must be far larger than the limits");
            Func<int, long> cycle = delegate(int minute)
            {
                AccountSnapshot[] readings = keys.Select((k, i) => Reading(k, month.AddDays(8).AddMinutes(minute), "pro", 90 - minute - i, 80 - minute * 0.125,
                    month.AddDays(8).AddHours(5), month.AddDays(14))).ToArray();
                long before = GC.GetAllocatedBytesForCurrentThread();
                foreach (AccountSnapshot reading in readings) meter.Record(reading);
                for (int i = 0; i < 2; i++) UsageHistoryStats.ApplyWeeklyPercent(readings[i], meter.WeeklyPercentByDay(keys[i]), DateTime.Today);
                return GC.GetAllocatedBytesForCurrentThread() - before;
            };
            cycle(0);
            long changed = cycle(1), unchanged = cycle(1);
            Require(changed < 2 * 1024 * 1024 && unchanged < 256 * 1024,
                "the minute cycle allocated " + changed + " bytes with new readings and " + unchanged + " bytes without");
            Require(keys.All(k => meter.WeeklyPercentByDay(k).SequenceEqual(UsageHistoryStats.WeeklyPercentByDay(meter.Read(k))) &&
                meter.Read(k).Last().Secondary.RemainingPercent == 79.875), "the cheap minute cycle stored or counted something else");
            Directory.Delete(cycleRoot, true);
            report("PASS history storage: the minute cycle on megabyte months allocates " + changed / 1024 + " KB with new readings and " + unchanged / 1024 + " KB without");
        }

        // The month text 1.11.26 leaves for a reading (the whole file through JavaScriptSerializer); null when it writes nothing.
        private static string Legacy(string root, AccountSnapshot reading)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
            string directory = Path.Combine(root, reading.HistoryKey), accountPath = Path.Combine(directory, "account.json");
            DateTime observed = reading.RateLimitsObservedAtUtc.ToUniversalTime();
            if (File.Exists(accountPath) && observed <= serializer.Deserialize<UsageHistoryAccount>(File.ReadAllText(accountPath)).LastUtc) return null;
            string path = Path.Combine(directory, observed.ToString("yyyy-MM") + ".json");
            UsageHistoryMonth month = File.Exists(path) ? serializer.Deserialize<UsageHistoryMonth>(File.ReadAllText(path)) :
                new UsageHistoryMonth { Schema = 1, Key = reading.HistoryKey, Samples = new List<UsageHistorySample>() };
            UsageHistorySample last = month.Samples.LastOrDefault(), sample = new UsageHistorySample { FirstUtc = observed, LastUtc = observed,
                Plan = reading.PlanType ?? "", Primary = Quota(reading.Primary), Secondary = Quota(reading.Secondary) };
            if (last != null && observed <= last.LastUtc) return null;
            if (last != null && observed - last.LastUtc <= TimeSpan.FromMinutes(2) && last.Plan == sample.Plan &&
                Same(last.Primary, sample.Primary) && Same(last.Secondary, sample.Secondary)) last.LastUtc = observed;
            else month.Samples.Add(sample);
            return serializer.Serialize(month);
        }

        private static UsageHistoryQuota Quota(RateWindow window)
        {
            return window == null ? null : new UsageHistoryQuota { RemainingPercent = window.RemainingPercent, DurationMinutes = window.DurationMinutes,
                ResetsAtUtc = window.ResetsAt.HasValue ? (DateTime?)window.ResetsAt.Value.ToUniversalTime() : null };
        }

        private static bool Same(UsageHistoryQuota a, UsageHistoryQuota b)
        {
            return a == null || b == null ? a == b : a.RemainingPercent == b.RemainingPercent && a.DurationMinutes == b.DurationMinutes && a.ResetsAtUtc == b.ResetsAtUtc;
        }

        // A month as 1.11.26 wrote it. Its serializer does not keep one property order, so `orders` rotates them as well.
        private static string MonthText(string key, DateTime start, int count, bool orders)
        {
            List<object> samples = new List<object>();
            for (int i = 0; i < count; i++)
            {
                DateTime time = start.AddSeconds(90 * i);
                Func<double, int, DateTime?, int, object> quota = (remaining, minutes, reset, shift) => Rotated(orders ? shift : 0,
                    Pair("RemainingPercent", remaining), Pair("DurationMinutes", minutes), Pair("ResetsAtUtc", reset));
                samples.Add(Rotated(orders ? i % 5 : 0, Pair("FirstUtc", time), Pair("LastUtc", i % 7 == 0 ? time.AddSeconds(45) : time), Pair("Plan", i < count / 2 ? "plus" : "pro"),
                    Pair("Primary", i % 11 == 3 ? null : quota(100 - i % 90, 300, start.AddHours(5 * (1 + i / 200)).AddMilliseconds(932), i % 3)),
                    Pair("Secondary", quota(100 - i % 400 * 0.125, 10080, i % 13 == 5 ? (DateTime?)null : start.AddDays(7 * (1 + i / 400)), (i + 1) % 3))));
            }
            return new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }.Serialize(new Dictionary<string, object> { { "Schema", 1 }, { "Key", key }, { "Samples", samples } });
        }

        private static KeyValuePair<string, object> Pair(string name, object value) { return new KeyValuePair<string, object>(name, value); }

        private static Dictionary<string, object> Rotated(int shift, params KeyValuePair<string, object>[] members)
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            for (int i = 0; i < members.Length; i++) result.Add(members[(i + shift) % members.Length].Key, members[(i + shift) % members.Length].Value);
            return result;
        }

        // What a file holds, whatever the order of its properties.
        private static string Content(string json) { return Content(new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }.DeserializeObject(json)); }

        private static string Content(object value)
        {
            Dictionary<string, object> members = value as Dictionary<string, object>;
            if (members != null) return "{" + String.Join(",", members.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => m.Key + ":" + Content(m.Value))) + "}";
            if (value is IEnumerable && !(value is string)) return "[" + String.Join(",", ((IEnumerable)value).Cast<object>().Select(Content)) + "]";
            if (value is DateTime) return "time " + ((DateTime)value).Ticks;
            if (value is double) return "double " + ((double)value).ToString("r", CultureInfo.InvariantCulture);
            return value == null ? "null" : value.GetType().Name + " " + Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static string Text(UsageHistorySample sample)
        {
            return sample.FirstUtc.Ticks + " " + sample.FirstUtc.Kind + " " + sample.LastUtc.Ticks + " " + sample.LastUtc.Kind + " " + (sample.Plan ?? "<null>") +
                " " + Text(sample.Primary) + " " + Text(sample.Secondary);
        }

        private static string Text(UsageHistoryQuota quota)
        {
            return quota == null ? "<null>" : BitConverter.DoubleToInt64Bits(quota.RemainingPercent) + "/" + quota.DurationMinutes + "/" +
                (quota.ResetsAtUtc.HasValue ? quota.ResetsAtUtc.Value.Ticks + " " + quota.ResetsAtUtc.Value.Kind : "<null>");
        }

        private static AccountSnapshot Reading(string key, DateTime observed, string plan, double? five, double? week, DateTime? fiveReset, DateTime? weekReset)
        {
            return new AccountSnapshot { IsAuthenticated = true, Email = "fixture@example.test", HistoryKey = key, PlanType = plan, RateLimitsObservedAtUtc = observed,
                Primary = five.HasValue ? new RateWindow { RemainingPercent = five.Value, UsedPercent = 100 - five.Value, DurationMinutes = 300, ResetsAt = fiveReset } : null,
                Secondary = week.HasValue ? new RateWindow { RemainingPercent = week.Value, UsedPercent = 100 - week.Value, DurationMinutes = 10080, ResetsAt = weekReset } : null };
        }

        private static bool Throws<T>(Action action) where T : Exception
        {
            try { action(); } catch (T) { return true; }
            return false;
        }

        private static void TestChart(Action<string> report)
        {
            DateTime time = DateTime.UtcNow.AddHours(-1), reset = time.AddHours(5);
            var samples = Enumerable.Range(0, 9).Select(i => new UsageHistorySample { FirstUtc = time.AddMinutes(i), LastUtc = time.AddMinutes(i),
                Plan = "plus", Primary = new UsageHistoryQuota { RemainingPercent = 90 - i, DurationMinutes = 300, ResetsAtUtc = reset } }).ToList();
            samples[2].Primary = null;
            samples[4].Primary.RemainingPercent = 100;
            samples[5].Plan = "pro";
            samples[6].Primary.ResetsAtUtc = reset.AddHours(5);
            samples[7].FirstUtc = samples[7].LastUtc = time.AddMinutes(20);
            samples[8].FirstUtc = samples[8].LastUtc = time.AddMinutes(21);
            var series = UsageHistoryChart.Series(samples, DateTime.MinValue, false);
            Require(series.Count == 8 && series[1].Connected && series.Last().Connected &&
                series.Skip(2).Take(5).All(s => !s.Connected), "chart connected a missing, increased, changed or offline observation");
            Require(UsageHistoryChart.Series(samples, DateTime.MinValue, true).Count == 0, "missing weekly quota became zero");
            report("PASS history graph: missing quotas, offline gaps, increases, plans and reset changes split lines");

            var spanning = new UsageHistorySample { FirstUtc = time, LastUtc = time.AddMinutes(10), Plan = "plus", Primary =
                new UsageHistoryQuota { RemainingPercent = 0, DurationMinutes = 300 } };
            var clipped = UsageHistoryChart.Series(new[] { spanning }, time.AddMinutes(5), false).Single();
            Require(clipped.FirstUtc == time.AddMinutes(5) && clipped.LastUtc == spanning.LastUtc && clipped.Quota.RemainingPercent == 0,
                "coalesced interval lost its in-range observations or real zero");
            Require(UsageHistoryChart.Series(new[] { spanning }, time.AddMinutes(11), false).Count == 0, "range filter retained expired observations");
            Require(UsageHistoryChart.Describe(clipped, false).Contains("0%") && UsageHistoryChart.Describe(clipped, false).Contains("예정 초기화 —"),
                "chart tooltip fabricated a missing reset time");
            report("PASS history graph: range clipping preserves coalesced intervals, real zero and unknown reset times");
        }

        private static void TestView(string root, string evidenceRoot, Action<string> report)
        {
            var store = new UsageHistoryStore(Path.Combine(root, "ui"));
            string key = new String('f', 64);
            DateTime now = DateTime.UtcNow;
            DateTime reset = now.AddMinutes(-10);
            for (int i = 0; i < 70; i++)
            {
                var snapshot = Snapshot(key, reset.AddMinutes(i - 70), 80 - i, reset);
                snapshot.Secondary = new RateWindow { DurationMinutes = 10080, RemainingPercent = 92 - i / 5, ResetsAt = now.AddDays(3) };
                store.Record(snapshot);
            }
            var afterReset = Snapshot(key, reset.AddMinutes(1), 100, reset.AddHours(5));
            afterReset.Secondary = new RateWindow { DurationMinutes = 10080, RemainingPercent = 70, ResetsAt = now.AddDays(3) };
            store.Record(afterReset);
            string damagedKey = new String('e', 64);
            store.Record(Snapshot(damagedKey, now.AddMinutes(-1), 12, now.AddHours(1)));
            File.WriteAllText(Path.Combine(root, "ui", damagedKey, "account.json"), "broken other account");
            Window theme = DashboardController.LoadWindow();
            bool returned = false;
            UsageHistoryView view = new UsageHistoryView(store, key, delegate { returned = true; });
            view.Resources.MergedDictionaries.Add(theme.Resources); view.Background = theme.Background;
            UsageHistoryChart chart = Field<UsageHistoryChart>(view, "_chart");
            DataGrid table = Field<DataGrid>(view, "_table"); ComboBox mode = Field<ComboBox>(view, "_mode");
            Require(chart.Visibility == Visibility.Visible && table.Visibility == Visibility.Collapsed && chart.Primary.Count == 71,
                "usage history must open with a visible chart by default");
            HwndSourceParameters parameters = new HwndSourceParameters("CodexUsageMeter.HistoryTest") {
                WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080, Width = 1080, Height = 690 };
            using (HwndSource surface = new HwndSource(parameters))
            {
                surface.RootVisual = view;
                foreach (bool small in new[] { false, true })
                {
                    int width = small ? 350 : 480, height = small ? 208 : 520;
                    foreach (int selection in new[] { 0, 1, 2 })
                    {
                        mode.SelectedIndex = selection;
                        view.Measure(new Size(width, height)); view.Arrange(new Rect(0, 0, width, height)); view.UpdateLayout();
                        Require(VisibleText(view).Contains("fixture@example.test"), "account picker displays an internal type instead of the account label");
                        Require(Field<Button>(view, "_backButton").ActualWidth > 40, "back button lost its usable layout");
                        if (selection == 0)
                        {
                            Require(chart.ActualHeight > 85 && chart.ActualWidth >= 340, "card chart lost its usable plot area");
                            Point start = chart.Position(reset.AddMinutes(-70), 0), end = chart.Position(reset.AddMinutes(1), 100);
                            Point mid = chart.Position(reset.AddMinutes(-34.5), 50);
                            Require(Math.Abs((start.X + end.X) / 2 - mid.X) < 0.01 && Math.Abs((start.Y + end.Y) / 2 - mid.Y) < 0.01,
                                "graph axes do not use real elapsed time and a fixed percent scale");
                        }
                        if (selection == 1) Require(table.Items.Count == 71 && ((UsageHistorySampleRow)table.Items[0]).Primary == "100%", "history table lost recorded remaining quota");
                        if (selection == 2)
                        {
                            var row = table.Items.Cast<UsageHistoryResetRow>().Single(r => r.Window == "5시간" && r.State.Contains("새 한도"));
                            Require(row.Remaining == "11%" && row.Gap == "1분 전", "reset table lost the pre-reset observation or gap");
                        }
                        RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
                        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using (FileStream output = File.Create(Path.Combine(evidenceRoot, "history-card-" + selection + (small ? "-small" : "") + ".png"))) encoder.Save(output);
                    }
                }
                mode.SelectedIndex = 0; view.SelectAccount(damagedKey);
                Require(chart.Primary.Single().Quota.RemainingPercent == 12 && chart.Secondary.Count == 0, "selecting an account retained another account's chart");
                var single = new UsageHistorySample { FirstUtc = now, LastUtc = now, Plan = "plus",
                    Secondary = new UsageHistoryQuota { RemainingPercent = 0, DurationMinutes = 10080 } };
                chart.SetSamples(new System.Collections.Generic.List<UsageHistorySample> { single }, DateTime.MinValue);
                view.UpdateLayout();
                RenderTargetBitmap lone = new RenderTargetBitmap(350, 208, 96, 96, PixelFormats.Pbgra32); lone.Render(view);
                Point zero = chart.Position(now, 0); bool secondary;
                Require(!Double.IsNaN(zero.X) && chart.FindObservation(zero, out secondary) != null && secondary && chart.Primary.Count == 0,
                    "lone weekly zero observation was not plotted as a selectable point");
                var drop = new[] { new UsageHistorySample { FirstUtc = now.AddMinutes(-1), LastUtc = now.AddMinutes(-1), Plan = "plus",
                    Primary = new UsageHistoryQuota { RemainingPercent = 100, DurationMinutes = 300 } },
                    new UsageHistorySample { FirstUtc = now, LastUtc = now, Plan = "plus",
                    Primary = new UsageHistoryQuota { RemainingPercent = 0, DurationMinutes = 300 } } }.ToList();
                chart.SetSamples(drop, DateTime.MinValue); view.UpdateLayout(); lone.Render(view);
                var picked = chart.FindObservation(chart.Position(now.AddSeconds(-30), 50), out secondary);
                Require(picked != null && (picked.Quota.RemainingPercent == 0 || picked.Quota.RemainingPercent == 100),
                    "hovering a steep line failed or invented an interpolated observation");
                drop[0].FirstUtc = drop[0].LastUtc = now.AddMinutes(-10);
                chart.SetSamples(drop, DateTime.MinValue); view.UpdateLayout(); lone.Render(view);
                Require(chart.FindObservation(chart.Position(now.AddMinutes(-5), 50), out secondary) == null, "empty gap became a hoverable observation");
                chart.SetSamples(new System.Collections.Generic.List<UsageHistorySample>(), DateTime.MinValue); view.UpdateLayout(); lone.Render(view);
                Require(chart.Primary.Count + chart.Secondary.Count == 0, "empty graph retained previous account data");
                view.SelectAccount(key);
                Field<Button>(view, "_backButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Require(returned, "back button failed");
            }
            string corruptUiPath = Directory.GetFiles(Path.Combine(root, "ui", key), "????-??.json").First();
            LayoutRegressionTests.VerifyHistoryCards(store, key, evidenceRoot, report);
            File.WriteAllText(corruptUiPath, "broken UI fixture");
            view.Reload(); Field<ComboBox>(view, "_range").SelectedIndex = 3; mode.SelectedIndex = 2;
            Require(Field<TextBlock>(view, "_empty").Text.Contains("읽지 못") && chart.Primary.Count == 0,
                "filtering an unreadable history disguised the error or retained stale graph data");
            theme.Close();
            report("PASS history: embedded graphs and tables render at normal and widget sizes with working account selection and back button");
            report("PASS history graph: lone zero, weekly-only, steep-line hover and empty gaps never invent observations");
            report("PASS history: read errors remain explicit after filtering unreadable history");
        }

        private static T Field<T>(UsageHistoryView view, string name)
        { return (T)typeof(UsageHistoryView).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(view); }

        private static string VisibleText(DependencyObject root)
        {
            TextBlock text = root as TextBlock;
            string result = text != null && text.IsVisible ? text.Text + "\n" : "";
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) result += VisibleText(VisualTreeHelper.GetChild(root, i));
            return result;
        }

        private static AccountSnapshot Snapshot(string key, DateTime observed, double remaining, DateTime reset)
        {
            return new AccountSnapshot { IsAuthenticated = true, Email = "fixture@example.test", HistoryKey = key, PlanType = "plus",
                RateLimitsObservedAtUtc = observed, Primary = new RateWindow { RemainingPercent = remaining, UsedPercent = 100 - remaining,
                    DurationMinutes = 300, ResetsAt = reset } };
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
