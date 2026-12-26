using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace CodexUsageMeter
{
    internal sealed class UsageHistoryQuota
    {
        public double RemainingPercent { get; set; }
        public int DurationMinutes { get; set; }
        public DateTime? ResetsAtUtc { get; set; }
    }

    internal sealed class UsageHistorySample
    {
        public DateTime FirstUtc { get; set; }
        public DateTime LastUtc { get; set; }
        public string Plan { get; set; }
        public UsageHistoryQuota Primary { get; set; }
        public UsageHistoryQuota Secondary { get; set; }
    }

    internal sealed class UsageHistoryAccount
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public DateTime LastUtc { get; set; }
        [ScriptIgnore]
        public bool MetadataUnavailable { get; set; }
    }

    internal sealed class UsageHistoryPeriod
    {
        public string Slot { get; set; }
        public string Plan { get; set; }
        public DateTime FirstUtc { get; set; }
        public DateTime LastUtc { get; set; }
        public UsageHistoryQuota Quota { get; set; }
        public string EndKind { get; set; }
        public DateTime? NextObservedUtc { get; set; }
    }

    internal sealed class UsageHistoryStore
    {
        private static readonly object Gate = new object();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly string _root;
        // Per account, under Gate: how the month file written last ends, and the statistics of the month files as last read.
        private readonly Dictionary<string, MonthTail> _tails = new Dictionary<string, MonthTail>();
        private readonly Dictionary<string, WeeklyCache> _weekly = new Dictionary<string, WeeklyCache>();
        private const int MaxFileBytes = 32 * 1024 * 1024;

        internal UsageHistoryStore(string root) { _root = Path.GetFullPath(root); }

        internal static string AccountKey(string accountId, string email)
        {
            if (String.IsNullOrWhiteSpace(accountId) || String.IsNullOrWhiteSpace(email)) return null;
            using (SHA256 hash = SHA256.Create())
                return String.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(accountId + "\n" + email.Trim().ToLowerInvariant()))
                    .Select(b => b.ToString("x2")));
        }

        internal void Record(AccountSnapshot snapshot)
        {
            if (snapshot == null || !snapshot.IsAuthenticated || !String.IsNullOrEmpty(snapshot.Error) ||
                String.IsNullOrEmpty(snapshot.HistoryKey) || snapshot.RateLimitsObservedAtUtc == default(DateTime)) return;
            if (AccountProviders.For(snapshot).Id != "codex" && (!snapshot.IdentityVerified ||
                snapshot.HistoryKey != ProviderAccountKey(snapshot.ProviderId, snapshot.RemoteAccountId, snapshot.RemoteOrganizationId))) return;
            DateTime observed = snapshot.RateLimitsObservedAtUtc.ToUniversalTime();
            UsageHistorySample sample = new UsageHistorySample { FirstUtc = observed, LastUtc = observed,
                Plan = snapshot.PlanType ?? "", Primary = Capture(snapshot.Primary, observed), Secondary = Capture(snapshot.Secondary, observed) };
            if (sample.Primary == null && sample.Secondary == null) return;
            string directory = AccountDirectory(snapshot.HistoryKey);
            lock (Gate)
            {
                string accountPath = Path.Combine(directory, "account.json");
                UsageHistoryAccount account = File.Exists(accountPath) ? LoadAccount(accountPath, snapshot.HistoryKey) : null;
                if (account != null && observed <= account.LastUtc) return;
                string monthPath = Path.Combine(directory, observed.ToString("yyyy-MM") + ".json");
                bool stored = File.Exists(monthPath) ? Append(monthPath, snapshot.HistoryKey, sample) : Rewrite(monthPath, snapshot.HistoryKey, sample, false);
                if (!stored) return;
                Save(accountPath, new UsageHistoryAccount { Key = snapshot.HistoryKey,
                    Label = String.IsNullOrWhiteSpace(snapshot.Email) ? AccountProviders.For(snapshot).DisplayName + " 계정" : snapshot.Email, LastUtc = observed });
            }
        }

        // The way 1.11.26 stores a reading, the whole month through JavaScriptSerializer: for a new month file and for one
        // that is not the text Save writes. False: the file already holds this or a later reading.
        private bool Rewrite(string path, string key, UsageHistorySample sample, bool exists)
        {
            UsageHistoryMonth month = exists ? LoadMonth(path, key) :
                new UsageHistoryMonth { Schema = 1, Key = key, Samples = new List<UsageHistorySample>() };
            UsageHistorySample last = month.Samples.LastOrDefault();
            if (last != null && sample.LastUtc <= last.LastUtc) return false;
            if (Continues(last, sample)) last.LastUtc = sample.LastUtc;
            else month.Samples.Add(sample);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Outdate(key, path); _tails.Remove(key);
            Save(path, month);
            return true;
        }

        // The same result as Rewrite for a file Save wrote, without building the month: the file is copied up to its last
        // sample while it is checked like any read, and only the end is written anew.
        private bool Append(string path, string key, UsageHistorySample sample)
        {
            string month = Path.GetFileNameWithoutExtension(path), pending = path + ".pending";
            MonthTail tail;
            bool remembered = _tails.TryGetValue(key, out tail) && tail.Stamp == Stamp(new FileInfo(path));
            while (true)
            {
                WeeklyCache weekly; WeeklyPercentTotals totals;
                using (FileStream source = OpenMonth(path))
                {
                    if (!remembered)
                    {
                        MonthScan whole = new MonthScan(source, key, month);
                        if (!whole.Run()) break;
                        tail = new MonthTail { Length = whole.Length, Last = whole.Last, LastStart = whole.LastStart };
                        source.Position = 0;
                    }
                    UsageHistorySample last = tail.Last;
                    if (last != null && sample.LastUtc <= last.LastUtc)
                    {
                        if (!remembered) return false;
                        remembered = false; continue;
                    }
                    bool extend = Continues(last, sample);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = MaxFileBytes };
                    string text = serializer.Serialize(!extend ? sample : new UsageHistorySample { FirstUtc = last.FirstUtc, LastUtc = sample.LastUtc,
                        Plan = last.Plan, Primary = last.Primary, Secondary = last.Secondary });
                    byte[] end = Utf8.GetBytes((extend || last == null ? "" : ",") + text + "]}");
                    long kept = extend ? tail.LastStart : tail.Length - 2;
                    if (kept + end.Length > MaxFileBytes) throw new IOException("월별 이력 파일 크기 한도를 초과했습니다. 기존 기록은 보존합니다.");
                    weekly = Outdate(key, path); totals = weekly == null ? null : weekly.Before.Copy();
                    _tails.Remove(key);
                    using (FileStream stream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        MonthScan copy = new MonthScan(source, key, month) { Copy = stream, CopyLength = kept };
                        if (totals != null) copy.Visit = totals.Add;
                        if (!copy.Run() || copy.Length != tail.Length || copy.LastStart != tail.LastStart || !Same(copy.Last, last))
                        {
                            // A remembered end can belong to another file of the same name, size and time. Read this one first.
                            if (!remembered) throw Damaged();
                            remembered = false; continue;
                        }
                        stream.Write(end, 0, end.Length); stream.Flush(true);
                    }
                    // The sample as the file gives it back, in whole milliseconds.
                    tail = new MonthTail { Length = kept + end.Length, Last = serializer.Deserialize<UsageHistorySample>(text),
                        LastStart = extend || last == null ? kept : kept + 1 };
                    if (totals != null && !extend) totals.Add(tail.Last);
                }
                Publish(path);
                FileInfo written = new FileInfo(path);
                if (written.Exists && written.Length == tail.Length)
                {
                    tail.Stamp = Stamp(written); _tails[key] = tail;
                    if (totals != null && !totals.Unordered) { weekly.Days = totals.Days; weekly.Last = tail.Stamp; }
                }
                return true;
            }
            return Rewrite(path, key, sample, true);
        }

        internal List<UsageHistorySample> Read(string key)
        {
            string directory = AccountDirectory(key);
            lock (Gate)
            {
                List<UsageHistorySample> samples = new List<UsageHistorySample>();
                if (!Directory.Exists(directory)) return samples;
                foreach (string path in Directory.GetFiles(directory, "????-??.json").OrderBy(p => p, StringComparer.Ordinal))
                {
                    int count = samples.Count;
                    if (Scan(path, key, samples.Add, true)) continue;
                    samples.RemoveRange(count, samples.Count - count);
                    samples.AddRange(LoadMonth(path, key).Samples);
                }
                // Month files follow each other in time, so there is normally nothing to sort.
                for (int i = 1; i < samples.Count; i++)
                    if (samples[i].FirstUtc < samples[i - 1].FirstUtc) return samples.OrderBy(s => s.FirstUtc).ToList();
                return samples;
            }
        }

        // UsageHistoryStats.WeeklyPercentByDay(Read(key)) without holding the samples. The result is kept until a month file
        // changes, and only the newest file is read again then; the caller must not change it.
        internal SortedDictionary<DateTime, double> WeeklyPercentByDay(string key)
        {
            string directory = AccountDirectory(key);
            lock (Gate)
            {
                if (!Directory.Exists(directory)) return new SortedDictionary<DateTime, double>();
                string[] paths = Directory.GetFiles(directory, "????-??.json").OrderBy(p => p, StringComparer.Ordinal).ToArray();
                string newest = paths.LastOrDefault();
                string older = String.Join("\n", paths.Take(paths.Length - 1).Select(p => Stamp(new FileInfo(p))));
                string last = newest == null ? "" : Stamp(new FileInfo(newest));
                WeeklyCache cache;
                if (!_weekly.TryGetValue(key, out cache) || cache.Older != older || cache.Newest != newest || cache.Zone != TimeZoneInfo.Local)
                {
                    WeeklyCache read = new WeeklyCache { Older = older, Newest = newest, Zone = TimeZoneInfo.Local, Before = new WeeklyPercentTotals() };
                    foreach (string path in paths.Take(paths.Length - 1)) read.Before = Total(read.Before, path, key);
                    _weekly[key] = cache = read;
                }
                if (cache.Last == null || cache.Last != last)
                {
                    WeeklyPercentTotals all = newest == null ? cache.Before : Total(cache.Before, newest, key);
                    if (all.Unordered) return UsageHistoryStats.WeeklyPercentByDay(Read(key));
                    cache.Days = all.Days; cache.Last = last;
                }
                return cache.Days;
            }
        }

        private static WeeklyPercentTotals Total(WeeklyPercentTotals before, string path, string key)
        {
            WeeklyPercentTotals after = before.Copy();
            if (Scan(path, key, after.Add, false)) return after;
            after = before.Copy();
            foreach (UsageHistorySample sample in LoadMonth(path, key).Samples) after.Add(sample);
            return after;
        }

        // A month file is about to change. Its account's statistics survive only when it is the newest file, for the
        // caller to bring them up to date.
        private WeeklyCache Outdate(string key, string path)
        {
            WeeklyCache cache;
            if (!_weekly.TryGetValue(key, out cache)) return null;
            if (cache.Newest != path) { _weekly.Remove(key); return null; }
            cache.Last = null;
            return cache;
        }

        // Null for a missing file. Two files of one name, size and time can still differ, so a match only saves reading
        // where a wrong guess is noticed (Append) or lasts until the next change (WeeklyPercentByDay).
        private static string Stamp(FileInfo file)
        {
            return file.Exists ? file.Name + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks : null;
        }

        internal List<UsageHistoryAccount> Accounts()
        {
            lock (Gate)
            {
                if (!Directory.Exists(_root)) return new List<UsageHistoryAccount>();
                List<UsageHistoryAccount> accounts = new List<UsageHistoryAccount>();
                foreach (string directory in Directory.GetDirectories(_root))
                {
                    string key = Path.GetFileName(directory), path = Path.Combine(directory, "account.json");
                    if (ValidKey(key) && File.Exists(path))
                    {
                        try { accounts.Add(LoadAccount(path, key)); }
                        catch (InvalidDataException)
                        {
                            accounts.Add(new UsageHistoryAccount { Key = key, Label = "이름을 읽지 못한 계정", MetadataUnavailable = true });
                        }
                    }
                }
                return accounts.OrderByDescending(a => a.LastUtc).ToList();
            }
        }

        internal static List<UsageHistoryPeriod> Periods(IEnumerable<UsageHistorySample> samples)
        {
            List<UsageHistoryPeriod> result = new List<UsageHistoryPeriod>();
            List<UsageHistorySample> ordered = samples.OrderBy(s => s.FirstUtc).ToList();
            foreach (string slot in new[] { "primary", "secondary" })
            {
                UsageHistoryPeriod previous = null;
                foreach (UsageHistorySample sample in ordered)
                {
                    UsageHistoryQuota quota = slot == "primary" ? sample.Primary : sample.Secondary;
                    if (quota == null)
                    {
                        // A known plan transition can remove a window altogether. A missing
                        // window on the same plan is only an observation gap, not a reset.
                        if (previous != null && !String.IsNullOrEmpty(sample.Plan) && !String.IsNullOrEmpty(previous.Plan) && previous.Plan != sample.Plan)
                        {
                            previous.EndKind = "changed"; previous.NextObservedUtc = sample.FirstUtc; previous = null;
                        }
                        continue;
                    }
                    bool same = previous != null && previous.Plan == sample.Plan &&
                        previous.Quota.DurationMinutes == quota.DurationMinutes && previous.Quota.ResetsAtUtc == quota.ResetsAtUtc;
                    if (same && quota.RemainingPercent <= previous.Quota.RemainingPercent)
                    {
                        previous.LastUtc = sample.LastUtc; previous.Quota = quota;
                        continue;
                    }
                    if (previous != null)
                    {
                        previous.NextObservedUtc = sample.FirstUtc;
                        previous.EndKind = previous.Plan == sample.Plan && previous.Quota.DurationMinutes == quota.DurationMinutes &&
                            previous.Quota.ResetsAtUtc.HasValue && quota.ResetsAtUtc.HasValue &&
                            sample.FirstUtc >= previous.Quota.ResetsAtUtc.Value && quota.ResetsAtUtc.Value > previous.Quota.ResetsAtUtc.Value
                            ? "scheduled" : "changed";
                    }
                    previous = new UsageHistoryPeriod { Slot = slot, Plan = sample.Plan, FirstUtc = sample.FirstUtc,
                        LastUtc = sample.LastUtc, Quota = quota };
                    result.Add(previous);
                }
            }
            return result.OrderBy(p => p.FirstUtc).ToList();
        }

        private static UsageHistoryQuota Capture(RateWindow window, DateTime observed)
        {
            if (window == null || window.DurationMinutes <= 0 || !ValidPercent(window.RemainingPercent)) return null;
            DateTime? reset = window.ResetsAt.HasValue ? (DateTime?)window.ResetsAt.Value.ToUniversalTime() : null;
            // An expired response is not a new observation of the quota before its deadline.
            if (reset.HasValue && reset.Value <= observed) return null;
            return new UsageHistoryQuota { RemainingPercent = window.RemainingPercent,
                DurationMinutes = window.DurationMinutes, ResetsAtUtc = reset };
        }

        private static bool Equal(UsageHistoryQuota a, UsageHistoryQuota b)
        {
            return a == null || b == null ? a == b : a.RemainingPercent == b.RemainingPercent &&
                a.DurationMinutes == b.DurationMinutes && a.ResetsAtUtc == b.ResetsAtUtc;
        }

        private static bool Same(UsageHistorySample a, UsageHistorySample b)
        {
            return a == null || b == null ? a == b : a.FirstUtc == b.FirstUtc && a.LastUtc == b.LastUtc && a.Plan == b.Plan &&
                Equal(a.Primary, b.Primary) && Equal(a.Secondary, b.Secondary);
        }

        private static bool Continues(UsageHistorySample last, UsageHistorySample sample)
        {
            return last != null && sample.LastUtc - last.LastUtc <= TimeSpan.FromMinutes(2) && last.Plan == sample.Plan &&
                Equal(last.Primary, sample.Primary) && Equal(last.Secondary, sample.Secondary);
        }

        private string AccountDirectory(string key)
        {
            if (!ValidKey(key)) throw new InvalidDataException("이력 계정 식별자가 올바르지 않습니다.");
            return Path.Combine(_root, key);
        }

        internal static string ProviderAccountKey(string providerId, string accountId, string organizationId)
        {
            if (String.IsNullOrWhiteSpace(providerId) || providerId == "codex" || !providerId.All(c => c >= 'a' && c <= 'z') ||
                String.IsNullOrWhiteSpace(accountId) || String.IsNullOrWhiteSpace(organizationId)) return null;
            using (SHA256 hash = SHA256.Create())
                return providerId + "-" + String.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(
                    providerId + "\n" + accountId + "\n" + organizationId)).Select(b => b.ToString("x2")));
        }

        private static bool ValidKey(string key)
        {
            if (key == null) return false;
            int split = key.IndexOf('-');
            if (split >= 0)
            {
                if (split == 0 || !key.Substring(0, split).All(c => c >= 'a' && c <= 'z')) return false;
                key = key.Substring(split + 1);
            }
            return key.Length == 64 && key.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
        }

        private static bool ValidPercent(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value) && value >= 0 && value <= 100; }
        private static bool ValidQuota(UsageHistoryQuota value)
        {
            return value == null || (value.DurationMinutes > 0 && ValidPercent(value.RemainingPercent));
        }

        private static UsageHistoryAccount LoadAccount(string path, string key)
        {
            UsageHistoryAccount account = Load<UsageHistoryAccount>(path);
            if (account == null || account.Key != key || String.IsNullOrWhiteSpace(account.Label) || account.LastUtc == default(DateTime))
                throw Damaged();
            return account;
        }

        private static UsageHistoryMonth LoadMonth(string path, string key)
        {
            UsageHistoryMonth month = Load<UsageHistoryMonth>(path);
            if (month == null || month.Schema != 1 || month.Key != key || month.Samples == null) throw Damaged();
            DateTime last = DateTime.MinValue; long day = -1;
            string expectedMonth = Path.GetFileNameWithoutExtension(path);
            foreach (UsageHistorySample sample in month.Samples) Verify(sample, expectedMonth, ref last, ref day);
            return month;
        }

        private static void Verify(UsageHistorySample sample, string month, ref DateTime last, ref long day)
        {
            // A sample may start exactly where the previous one ended (two meters overlapping during an update restart
            // recorded the same observation); only time running backwards is damage.
            if (sample == null || sample.FirstUtc < last || sample.LastUtc < sample.FirstUtc ||
                !InMonth(sample.FirstUtc, month, ref day) || !InMonth(sample.LastUtc, month, ref day) ||
                !ValidQuota(sample.Primary) || !ValidQuota(sample.Secondary) || (sample.Primary == null && sample.Secondary == null)) throw Damaged();
            last = sample.LastUtc;
        }

        // value.ToString("yyyy-MM") == month. The text depends on the calendar day only, so each day is formatted once.
        private static bool InMonth(DateTime value, string month, ref long day)
        {
            long current = value.Ticks / TimeSpan.TicksPerDay;
            if (current == day) return true;
            if (value.ToString("yyyy-MM") != month) return false;
            day = current;
            return true;
        }

        private static T Load<T>(string path)
        {
            try
            {
                if (new FileInfo(path).Length > MaxFileBytes) throw Damaged();
                return new JavaScriptSerializer { MaxJsonLength = MaxFileBytes }.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception ex)
            {
                if (Unreadable(ex)) throw Damaged();
                throw;
            }
        }

        private static bool Unreadable(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException ||
                ex is FormatException || ex is OverflowException || ex is InvalidCastException;
        }

        private static FileStream OpenMonth(string path)
        {
            FileStream source = null;
            try
            {
                source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (source.Length > MaxFileBytes) throw Damaged();
                return source;
            }
            catch (Exception ex)
            {
                if (source != null) source.Dispose();
                if (Unreadable(ex)) throw Damaged();
                throw;
            }
        }

        // False: the file is not the text Save writes, and LoadMonth has to say what it is.
        private static bool Scan(string path, string key, Action<UsageHistorySample> visit, bool keep)
        {
            using (FileStream source = OpenMonth(path))
                return new MonthScan(source, key, Path.GetFileNameWithoutExtension(path)) { Visit = visit, Keep = keep }.Run();
        }

        private static InvalidDataException Damaged()
        {
            return new InvalidDataException("사용량 이력 파일을 읽지 못했습니다. 원본을 보존했으며 덮어쓰지 않습니다.");
        }

        private static void Save(string path, object value)
        {
            string json = new JavaScriptSerializer { MaxJsonLength = MaxFileBytes }.Serialize(value);
            if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes) throw new IOException("월별 이력 파일 크기 한도를 초과했습니다. 기존 기록은 보존합니다.");
            // Reuse the unpublished staging file after a failed replacement. Repeated
            // polling must not accumulate full copies; the target and backup stay intact.
            string pending = path + ".pending";
            using (FileStream stream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                stream.Write(bytes, 0, bytes.Length); stream.Flush(true);
            }
            Publish(path);
        }

        private static void Publish(string path)
        {
            if (File.Exists(path)) File.Replace(path + ".pending", path, path + ".bak", true);
            else File.Move(path + ".pending", path);
        }

        private sealed class MonthTail
        {
            internal string Stamp;
            internal long Length, LastStart;
            internal UsageHistorySample Last;
        }

        private sealed class WeeklyCache
        {
            // The month files these belong to: every file but the newest, and the newest (null: to be read again).
            internal string Older, Newest, Last;
            // The days are local days. .NET replaces this object when it takes up a changed time zone.
            internal TimeZoneInfo Zone;
            internal WeeklyPercentTotals Before;
            internal SortedDictionary<DateTime, double> Days;
        }

        // Reads a month file in the text Save writes, sample by sample through one window, so that neither the text nor the
        // month is ever held as a whole. The properties of a sample or quota come in any order: the serializer takes the
        // order from a reflection cache that the garbage collector drops, and files of 1.11.26 hold several orders.
        // Run returns false for any other text, which JavaScriptSerializer may still accept; a file that merely ends early
        // is damaged for both.
        private sealed class MonthScan
        {
            // Shared by all files: every caller holds Gate. The table resolves a number text met before without a string;
            // it may forget, and half of it serves each of the two quotas so that they do not push each other out.
            private static readonly byte[] Window = new byte[64 * 1024];
            private static readonly ulong[] NumberTexts = new ulong[8192];
            private static readonly double[] Numbers = new double[8192];
            private static readonly byte[][] SampleNames = { Text("\"FirstUtc\":"), Text("\"LastUtc\":"), Text("\"Plan\":"),
                Text("\"Primary\":"), Text("\"Secondary\":") },
                QuotaNames = { Text("\"RemainingPercent\":"), Text("\"DurationMinutes\":"), Text("\"ResetsAtUtc\":") };
            private static readonly byte[] DateOpen = Text("\"\\/Date("), DateClose = Text(")\\/\""), Null = Text("null"),
                Open = Text("{"), Comma = Text(","), Close = Text("}"), End = Text("]}");

            internal Action<UsageHistorySample> Visit;
            // A new object for every sample, for a caller that keeps them.
            internal bool Keep;
            // Receives the first CopyLength bytes of the file.
            internal Stream Copy;
            internal long CopyLength;
            internal UsageHistorySample Last;
            internal long LastStart, Length;

            private readonly Stream _source;
            private readonly byte[] _open;
            private readonly string _month;
            private readonly UsageHistoryQuota[] _spare = { new UsageHistoryQuota(), new UsageHistoryQuota() };
            private byte[] _planText;
            private string _plan;
            private int _pos, _end;
            private long _offset;
            private bool _eof, _short;

            internal MonthScan(Stream source, string key, string month)
            {
                _source = source; _month = month; _open = Text("{\"Schema\":1,\"Key\":\"" + key + "\",\"Samples\":[");
            }

            private static byte[] Text(string text) { return Encoding.ASCII.GetBytes(text); }

            internal bool Run()
            {
                DateTime last = DateTime.MinValue; long day = -1;
                UsageHistorySample sample = null;
                // 0: the opening text, 1: the first sample or the end, 2: a further sample or the end.
                for (int step = 0; ; )
                {
                    int start = _pos; bool read, done = false;
                    _short = false;
                    if (step == 0) read = Literal(_open);
                    else if (Peek() == ']') read = done = Literal(End);
                    else
                    {
                        if (sample == null) sample = new UsageHistorySample();
                        read = (step == 1 || Literal(Comma)) && Sample(sample);
                    }
                    if (!read)
                    {
                        if (!_short) return false;
                        if (_eof) throw Damaged();
                        _pos = start;
                        if (!Fill()) return false;
                        continue;
                    }
                    if (done) break;
                    if (step == 0) { step = 1; continue; }
                    Verify(sample, _month, ref last, ref day);
                    Last = sample; LastStart = _offset + start + (step == 1 ? 0 : 1);
                    if (Visit != null) Visit(sample);
                    if (Keep) sample = null;
                    step = 2;
                }
                if (_pos == _end && !_eof) Fill();
                if (_pos < _end) return false;
                Flush(_pos);
                Length = _offset + _pos;
                return true;
            }

            private bool Sample(UsageHistorySample sample)
            {
                long first = 0, last = 0; string plan = null; UsageHistoryQuota primary = null, secondary = null;
                if (!Literal(Open)) return false;
                for (int seen = 0, name = 0; seen != 31; name++)
                {
                    if (seen != 0 && !Literal(Comma)) return false;
                    name = Name(SampleNames, name);
                    if (name < 0 || (seen & 1 << name) != 0) return false;
                    seen |= 1 << name;
                    bool read = name == 0 ? Date(out first) : name == 1 ? Date(out last) : name == 2 ? Plan(out plan) :
                        name == 3 ? Quota(0, out primary) : Quota(1, out secondary);
                    if (!read) return false;
                }
                if (!Literal(Close)) return false;
                sample.FirstUtc = Time(first); sample.LastUtc = Time(last); sample.Plan = plan; sample.Primary = primary; sample.Secondary = secondary;
                return true;
            }

            private bool Quota(int slot, out UsageHistoryQuota quota)
            {
                quota = null;
                if (Peek() == 'n') return Literal(Null);
                double percent = 0; long minutes = 0, resets = 0; bool timed = false;
                if (!Literal(Open)) return false;
                for (int seen = 0, name = 0; seen != 7; name++)
                {
                    if (seen != 0 && !Literal(Comma)) return false;
                    name = Name(QuotaNames, name);
                    if (name < 0 || (seen & 1 << name) != 0) return false;
                    seen |= 1 << name;
                    if (name == 2) timed = Peek() != 'n';
                    bool read = name == 0 ? Number(slot, out percent) : name == 1 ? Digits(9, out minutes) : timed ? Date(out resets) : Literal(Null);
                    if (!read) return false;
                }
                if (!Literal(Close)) return false;
                quota = Keep ? new UsageHistoryQuota() : _spare[slot];
                quota.RemainingPercent = percent; quota.DurationMinutes = (int)minutes; quota.ResetsAtUtc = timed ? (DateTime?)Time(resets) : null;
                return true;
            }

            // Which of the names comes next, trying the one that follows in the declared order first. -1: none of them.
            private int Name(byte[][] names, int expected)
            {
                for (int i = 0; i < names.Length && !_short; i++)
                    if (Literal(names[(expected + i) % names.Length])) return (expected + i) % names.Length;
                return -1;
            }

            private bool Date(out long milliseconds)
            {
                milliseconds = 0;
                return Literal(DateOpen) && Digits(14, out milliseconds) && Literal(DateClose);
            }

            private static DateTime Time(long milliseconds)
            {
                return new DateTime(milliseconds * 10000 + 621355968000000000, DateTimeKind.Utc);
            }

            // A whole number as the serializer writes it: no sign and no leading zero.
            private bool Digits(int limit, out long value)
            {
                value = 0;
                int start = _pos;
                for (; ; _pos++)
                {
                    if (_pos == _end) { _short = true; return false; }
                    int digit = Window[_pos] - '0';
                    if (digit < 0 || digit > 9) break;
                    if (_pos - start == limit || (_pos - start == 1 && value == 0)) return false;
                    value = value * 10 + digit;
                }
                return _pos > start;
            }

            // Double.TryParse is what JavaScriptSerializer ends up with for a number it wrote itself, and writing the value
            // back shows whether it did write it. Any other conversion could differ in the last bit, because Double.Parse
            // of .NET Framework does not always round to the nearest value.
            private bool Number(int slot, out double value)
            {
                value = 0;
                int start = _pos; ulong packed = 0;
                for (; ; _pos++)
                {
                    if (_pos == _end) { _short = true; return false; }
                    byte c = Window[_pos];
                    if ((c < '0' || c > '9') && c != '.' && c != '-' && c != '+' && c != 'E' && c != 'e') break;
                    if (_pos - start < 8) packed |= (ulong)c << 8 * (_pos - start);
                }
                int length = _pos - start, index = slot * 4096 + (int)(packed * 0x9E3779B97F4A7C15 >> 52);
                if (length == 0 || length > 32) return false;
                if (length <= 8 && NumberTexts[index] == packed) { value = Numbers[index]; return true; }
                string text = Encoding.ASCII.GetString(Window, start, length);
                if (!Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                    value.ToString("r", CultureInfo.InvariantCulture) != text) return false;
                if (length <= 8) { NumberTexts[index] = packed; Numbers[index] = value; }
                return true;
            }

            private bool Plan(out string value)
            {
                value = null;
                int quote = Peek();
                if (quote == 'n') return Literal(Null);
                if (quote != '"') return false;
                int end = _pos + 1;
                for (; ; end++)
                {
                    if (end >= _end) { _short = true; return false; }
                    if (Window[end] == '\\') end++;
                    else if (Window[end] == '"') break;
                }
                int length = end + 1 - _pos;
                if (_planText == null || !Matches(_planText, length))
                {
                    // The serializer itself says what the text means and whether it would write it this way.
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    string plan; byte[] written;
                    try
                    {
                        plan = serializer.Deserialize<string>(Encoding.UTF8.GetString(Window, _pos, length));
                        written = Utf8.GetBytes(serializer.Serialize(plan));
                    }
                    catch (Exception ex)
                    {
                        if (Unreadable(ex)) return false;
                        throw;
                    }
                    if (!Matches(written, length)) return false;
                    _planText = written; _plan = plan;
                }
                value = _plan; _pos += length;
                return true;
            }

            private bool Matches(byte[] text, int length)
            {
                if (text.Length != length) return false;
                for (int i = 0; i < length; i++) if (Window[_pos + i] != text[i]) return false;
                return true;
            }

            private bool Literal(byte[] text)
            {
                for (int i = 0; i < text.Length; i++)
                {
                    if (_pos + i == _end) { _short = true; return false; }
                    if (Window[_pos + i] != text[i]) return false;
                }
                _pos += text.Length;
                return true;
            }

            private int Peek()
            {
                if (_pos < _end) return Window[_pos];
                _short = true;
                return -1;
            }

            // Moves what is unread to the front of the window and reads on. False: one item fills the whole window.
            private bool Fill()
            {
                if (_pos == 0 && _end == Window.Length) return false;
                Flush(_pos);
                Buffer.BlockCopy(Window, _pos, Window, 0, _end - _pos);
                _offset += _pos; _end -= _pos; _pos = 0;
                int read;
                try { read = _source.Read(Window, _end, Window.Length - _end); }
                catch (Exception ex)
                {
                    if (Unreadable(ex)) throw Damaged();
                    throw;
                }
                if (read == 0) _eof = true;
                _end += read;
                return true;
            }

            private void Flush(int count)
            {
                if (Copy == null) return;
                long kept = Math.Min(count, CopyLength - _offset);
                if (kept > 0) Copy.Write(Window, 0, (int)kept);
            }
        }
    }

    // Statistics in % of the weekly limit, derived only from this meter's own samples (no tokens are known).
    internal static class UsageHistoryStats
    {
        internal const string WeeklyPercentUnit = "weekly-percent";

        internal static SortedDictionary<DateTime, double> WeeklyPercentByDay(IEnumerable<UsageHistorySample> samples)
        {
            WeeklyPercentTotals totals = new WeeklyPercentTotals();
            foreach (UsageHistorySample sample in samples.OrderBy(s => s.FirstUtc)) totals.Add(sample);
            return totals.Days;
        }

        internal static void ApplyWeeklyPercent(AccountSnapshot snapshot, IEnumerable<UsageHistorySample> samples, DateTime today)
        {
            ApplyWeeklyPercent(snapshot, WeeklyPercentByDay(samples), today);
        }

        internal static void ApplyWeeklyPercent(AccountSnapshot snapshot, SortedDictionary<DateTime, double> days, DateTime today)
        {
            today = today.Date;
            snapshot.UsageUnit = WeeklyPercentUnit;
            snapshot.DailyUsage = days.Select(p => new DailyUsageBucket { Date = p.Key, Percent = Math.Round(p.Value, 2) }).ToList();
            if (days.Count == 0) { snapshot.Usage = null; return; }
            double value;
            DateTime cursor = days.TryGetValue(today, out value) && value > 0 ? today : today.AddDays(-1);
            long current = 0, longest = 0, run = 0;
            while (days.TryGetValue(cursor, out value) && value > 0) { current++; cursor = cursor.AddDays(-1); }
            DateTime? last = null;
            foreach (KeyValuePair<DateTime, double> day in days)
            {
                if (day.Value <= 0) { run = 0; last = null; continue; }
                run = last.HasValue && last.Value.AddDays(1) == day.Key ? run + 1 : 1;
                longest = Math.Max(longest, run); last = day.Key;
            }
            snapshot.Usage = new UsageSummary { LifetimePercent = days.Values.Sum(), PeakDailyPercent = days.Values.Max(),
                CurrentStreakDays = current, LongestStreakDays = longest, RecordedSince = days.Keys.First() };
        }
    }

    // Daily consumed weekly-limit %: positive increases of used % within a window, plus the used % of a
    // new window (its reset passed before the reading). A drop within a window (a redeemed reset) only moves the baseline.
    // Samples are added in time order, and a copy goes on from where this one stands.
    internal sealed class WeeklyPercentTotals
    {
        internal SortedDictionary<DateTime, double> Days = new SortedDictionary<DateTime, double>();
        // A sample was older than the one before it: the samples have to be sorted first.
        internal bool Unordered;
        private bool _started;
        private double _remaining;
        private DateTime? _resets;
        private DateTime _latest;

        internal WeeklyPercentTotals Copy()
        {
            WeeklyPercentTotals copy = (WeeklyPercentTotals)MemberwiseClone();
            copy.Days = new SortedDictionary<DateTime, double>(Days);
            return copy;
        }

        internal void Add(UsageHistorySample sample)
        {
            if (sample.FirstUtc < _latest) Unordered = true;
            _latest = sample.FirstUtc;
            UsageHistoryQuota quota = sample.Secondary;
            if (quota == null || quota.DurationMinutes != 10080) return;
            double used = 100 - quota.RemainingPercent, consumed = 0;
            if (_started)
            {
                double before = 100 - _remaining;
                if (_resets.HasValue && sample.FirstUtc.ToUniversalTime() >= _resets.Value.ToUniversalTime()) consumed = used;
                else if (used > before) consumed = used - before;
            }
            DateTime day = sample.FirstUtc.ToLocalTime().Date;
            double total;
            Days.TryGetValue(day, out total);
            Days[day] = total + consumed;
            _started = true; _remaining = quota.RemainingPercent; _resets = quota.ResetsAtUtc;
        }
    }

    internal sealed class UsageHistoryMonth
    {
        public int Schema { get; set; }
        public string Key { get; set; }
        public List<UsageHistorySample> Samples { get; set; }
    }
}
