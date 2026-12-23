using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CodexUsageMeter
{
    // Resets a source really listed: the usable ones (empty: listed as none) and when the list was read.
    internal sealed class ResetInventory
    {
        public DateTime CheckedAtUtc { get; set; }
        public List<ResetCreditInfo> Credits { get; set; }
        public string Note { get; set; }
    }

    // The cedar_ember block of Claude's usage response, the same for the meter's own request and claude.ai's page.
    internal static class ClaudeResets
    {
        internal const int MaximumResets = 50;
        private const int MaximumLabel = 120;
        private const string FiveHours = "five_hour", Week = "seven_day", Fable = "seven_day_overage_included", OtherWindow = "other";
        private static readonly TimeSpan PlausibleSpan = TimeSpan.FromDays(3650);

        // Null when the resets are unknown. An empty list only means none when the source lists this person's resets:
        // Claude withholds the list from other clients with the same empty answer ("surface").
        internal static ResetInventory Parse(Dictionary<string, object> block, DateTime readUtc)
        {
            readUtc = readUtc.ToUniversalTime();
            object[] grants = Items(JsonValue.Get(block, "grants"));
            if (grants == null || grants.Length > MaximumResets) return null;
            List<ResetCreditInfo> credits = new List<ResetCreditInfo>();
            bool unreadable = false, usedUp = grants.Length > 0;
            foreach (object item in grants)
            {
                Dictionary<string, object> grant = JsonValue.AsObject(item);
                object left = JsonValue.Get(grant, "resets_left"), paused = JsonValue.Get(grant, "paused");
                DateTime? starts, ends;
                // An unreadable grant is dropped; other grants stay valid.
                if (!(left is int) || (int)left < 0 || (paused != null && !(paused is bool)) ||
                    !Instant(JsonValue.Get(grant, "starts_at"), readUtc, out starts) || !Instant(JsonValue.Get(grant, "ends_at"), readUtc, out ends))
                { unreadable = true; continue; }
                if ((int)left == 0 || (ends.HasValue && ends.Value <= readUtc)) continue;
                usedUp = false;
                if ((paused is bool && (bool)paused) || (starts.HasValue && starts.Value > readUtc)) continue;
                List<string> clears = Clears(JsonValue.Get(grant, "clears"));
                for (int index = 0; index < (int)left; index++)
                {
                    if (credits.Count == MaximumResets) return null;
                    credits.Add(new ResetCreditInfo { Status = "available", Title = Name(clears, JsonValue.Get(grant, "label") as string), Clears = clears,
                        // Local like the 5-hour/weekly resets: the display subtracts local time.
                        GrantedAt = starts.HasValue ? (DateTime?)starts.Value.ToLocalTime() : null,
                        ExpiresAt = ends.HasValue ? (DateTime?)ends.Value.ToLocalTime() : null });
                }
            }
            object eligible = JsonValue.Get(block, "eligible");
            string reason = JsonValue.Get(block, "ineligible_reason") as string;
            if (credits.Count == 0 && (unreadable || !(usedUp || Object.Equals(eligible, true) || reason == "no_grant"))) return null;
            return new ResetInventory { CheckedAtUtc = readUtc, Credits = credits,
                Note = credits.Count > 0 && Object.Equals(eligible, false) && reason != "surface" && Regex.IsMatch(reason ?? "", "^[a-z0-9_]{1,40}$")
                    ? "claude.ai에서 현재 사용할 수 없는 상태입니다(" + reason + ")." : null };
        }

        private static object[] Items(object value)
        {
            System.Collections.IList list = value as System.Collections.IList;
            return list == null ? null : list.Cast<object>().ToArray();
        }

        private static List<string> Clears(object value)
        {
            return (Items(value) ?? new object[0]).Select(window => window as string)
                .Select(window => window == FiveHours || window == Week || window == Fable ? window : OtherWindow).Distinct().ToList();
        }

        // What a reset refills tells the kinds apart; every grant has type "full".
        private static string Name(List<string> clears, string label)
        {
            if (clears.Contains(Week)) return "전체 초기화";
            if (clears.Contains(Fable)) return "Fable 초기화";
            if (clears.Count == 1 && clears[0] == FiveHours) return "5시간 초기화";
            label = Regex.Replace(label ?? "", @"[\s\p{C}]+", " ").Trim();
            return label.Length == 0 ? null : label.Length > MaximumLabel ? label.Substring(0, MaximumLabel) : label;
        }

        // Null for a reset that refills the whole weekly limit or says nothing about it.
        internal static string Scope(ResetCreditInfo credit)
        {
            if (credit.Clears == null || !credit.Clears.Contains(Fable) || credit.Clears.Contains(Week)) return null;
            return (credit.Clears.Contains(FiveHours) ? "Fable 한도와 5시간 한도만" : "Fable 한도만") + " 다시 채웁니다. 주간 한도 전체는 채우지 않습니다.";
        }

        private static bool Instant(object value, DateTime readUtc, out DateTime? instant)
        {
            instant = null;
            if (value == null) return true;
            string text = value as string;
            DateTimeOffset parsed;
            if (text == null || text.Length > 64 || !(text.EndsWith("Z", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(text, @"[+-]\d{2}:?\d{2}$")) ||
                !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed) ||
                (parsed.UtcDateTime - readUtc).Duration() > PlausibleSpan) return false;
            instant = parsed.UtcDateTime;
            return true;
        }
    }

    // The reset texts of the full card, the widget card and their tooltips at one moment.
    internal sealed class ResetCreditsText
    {
        internal const string ClaudeUsagePage = "claude.ai 설정 → 사용량";
        internal int? Count;
        internal string Value, Detail, Compact, ToolTip;
        // Shorter wordings of Compact for a widget row without room; the tooltip and the full card keep the details.
        private string[] _shorter = new string[0];
        internal string[] CompactWordings { get { return new[] { Compact }.Concat(_shorter).ToArray(); } }

        internal static ResetCreditsText For(AccountSnapshot snapshot, DateTime now)
        {
            if (snapshot.ProviderId == AccountProviders.Claude.Id) return ForClaude(snapshot, now);
            string note = String.IsNullOrWhiteSpace(snapshot.ResetCreditsNote) ? null : snapshot.ResetCreditsNote.Split('\n')[0];
            ResetCreditsText text = !snapshot.ResetCreditCount.HasValue
                ? new ResetCreditsText { Value = "초기화권 정보 없음", Compact = "초기화권 정보 없음", Detail = note ?? "현재 계정에서 상세 정보를 제공하지 않습니다." }
                : snapshot.ResetCreditCount.Value <= 0 ? None(note ?? "사용 가능한 리셋권이 없습니다.")
                : Held(snapshot.ResetCreditCount.Value, snapshot.ResetCredits, now);
            text.ToolTip = snapshot.ResetCreditsNote;
            return text;
        }

        private static ResetCreditsText None(string detail)
        { return new ResetCreditsText { Count = 0, Value = "초기화권 없음", Compact = "초기화권 없음", Detail = detail }; }

        private static ResetCreditsText Held(int count, List<ResetCreditInfo> credits, DateTime now)
        {
            DateTime? nearest = credits == null ? null : credits.Min(credit => credit.ExpiresAt);
            string held = "초기화권 " + count + "개", remaining = nearest.HasValue ? DashboardController.FormatRemaining(nearest.Value, now) : null;
            ResetCreditsText text = new ResetCreditsText { Count = count, Value = held + " 보유",
                Detail = nearest.HasValue ? "최근 만료 " + nearest.Value.ToString("MM'/'dd HH:mm") + " · " + remaining
                    : "보유 개수만 제공됨 · 만료 상세 없음",
                Compact = held + (nearest.HasValue ? " · " + remaining : String.Empty) };
            const string Left = " 남음";
            if (remaining != null && remaining.EndsWith(Left, StringComparison.Ordinal))
            {
                string time = remaining.Substring(0, remaining.Length - Left.Length);
                text._shorter = new[] { held + " · " + time, held + " · " + time.Split(' ')[0], held }.Distinct().ToArray();
            }
            else if (remaining != null) text._shorter = new[] { held };
            return text;
        }

        // Claude's list is the newer of the meter's own reading and Chrome's; resets leave it at their expiry without a new
        // reading, and a list of which nothing is left says nothing about resets granted since.
        private static ResetCreditsText ForClaude(AccountSnapshot snapshot, DateTime now)
        {
            ResetInventory own = !snapshot.ResetCreditCount.HasValue || (snapshot.ResetCreditCount.Value <= 0 && !snapshot.ResetCreditsCheckedAtUtc.HasValue) ? null :
                new ResetInventory { CheckedAtUtc = snapshot.ResetCreditsCheckedAtUtc ?? snapshot.RateLimitsObservedAtUtc,
                    Credits = snapshot.ResetCredits ?? new List<ResetCreditInfo>(), Note = snapshot.ResetCreditsNote };
            bool chrome = snapshot.ChromeResets != null && (own == null || snapshot.ChromeResets.CheckedAtUtc > own.CheckedAtUtc);
            ResetInventory listed = chrome ? snapshot.ChromeResets : own;
            string read = listed == null || listed.CheckedAtUtc == default(DateTime) ? null :
                (chrome ? "Chrome에서 " : "미터기 조회로 ") + listed.CheckedAtUtc.ToLocalTime().ToString("M'/'d HH:mm") + " 마지막 확인";
            List<ResetCreditInfo> left = listed == null ? new List<ResetCreditInfo>() :
                listed.Credits.Where(credit => !credit.ExpiresAt.HasValue || credit.ExpiresAt.Value > now).ToList();
            ResetCreditsText text;
            if (left.Count > 0)
            {
                text = Held(left.Count, left, now);
                text.ToolTip = Lines(left.OrderBy(credit => credit.ExpiresAt ?? DateTime.MaxValue)
                    .GroupBy(credit => new { credit.Title, credit.ExpiresAt, Scope = ClaudeResets.Scope(credit) })
                    .Select(group => Lines((String.IsNullOrWhiteSpace(group.Key.Title) ? "초기화권" : group.Key.Title) + (group.Count() > 1 ? " " + group.Count() + "개" : "") + " · " +
                        (group.Key.ExpiresAt.HasValue ? group.Key.ExpiresAt.Value.ToString(group.Key.ExpiresAt.Value.Year == now.Year ? "MM'/'dd HH:mm" : "yyyy'/'MM'/'dd HH:mm") + " 만료" : "만료일 정보 없음"),
                        group.Key.Scope == null ? null : "   " + group.Key.Scope))
                    .Concat(new[] { ClaudeUsagePage + "에서 사용합니다.", listed.Note, read }).ToArray());
            }
            else if (listed != null && listed.Credits.Count == 0)
            {
                text = None("사용 가능한 초기화권이 없습니다.");
                text.ToolTip = Lines("Claude가 알려 준 사용 가능한 초기화권이 없습니다.", read);
            }
            else
            {
                text = new ResetCreditsText { Value = "초기화권 확인 필요", Detail = ClaudeUsagePage + "에서 확인", Compact = "초기화권 확인 필요" };
                text.ToolTip = listed == null
                    ? Lines("이 계정의 초기화권 목록을 아직 받지 못했습니다. " + ClaudeUsagePage + "에서 확인해 주세요.",
                        "구독 날짜를 눌러 크롬 연결 스크립트(1.5.0 이상)를 설치하면 크롬에서 claude.ai를 열 때 여기에 표시됩니다.")
                    : Lines("마지막으로 확인한 초기화권은 모두 만료되었습니다. 새로 받은 초기화권은 " + ClaudeUsagePage + "에서 확인해 주세요.", read);
            }
            return text;
        }

        private static string Lines(params string[] lines) { return String.Join("\n", lines.Where(line => !String.IsNullOrEmpty(line))); }
    }
}
