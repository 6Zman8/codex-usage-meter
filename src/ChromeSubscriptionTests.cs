using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web.Script.Serialization;

namespace CodexUsageMeter
{
    internal static class ChromeSubscriptionTests
    {
        internal static void Run(Action<string> report, string evidence)
        {
            DateTime now = DateTime.UtcNow;
            string json = new JavaScriptSerializer().Serialize(new {
                AccountId = "chrome-fixture", Plan = "plus", Source = "chrome",
                Subscription = new AccountSubscriptionInfo { Date = now.AddDays(20), Kind = "renewal", CheckedAt = now.AddDays(-2) }
            });
            WebSubscriptionRecord record = new JavaScriptSerializer().Deserialize<WebSubscriptionRecord>(json);
            AccountSubscriptionInfo value = WebSubscriptionStore.Fresh(record, now);
            Require(value != null && value.Date.HasValue && AccountSubscription.Format(value, now).Contains("재확인"),
                "Chrome's last observed date must remain visible and explicitly stale after 24 hours.");
            Require(!WebSubscriptionStore.IsDue(record, now), "Chrome observations must not start the embedded browser.");
            report("PASS Chrome observations retain an explicitly stale date without embedded web refresh");

            string root = Path.Combine(evidence, "chrome-subscription-fixture"); Directory.CreateDirectory(root);
            string auth = AccountSubscriptionRegressionTests.Auth("chrome-fixture", "chrome-user", "plus", null, null, "fixture");
            File.WriteAllText(Path.Combine(root, "auth.json"), auth);
            string body = Payload(now, "chrome-fixture", "plus", now.AddDays(20).ToString("o"));
            Require(ChromeSubscriptionBridge.Accept(root, "chrome-fixture", "chrome-user@example.invalid", "plus", body, now), "Matching Chrome response rejected.");
            WebSubscriptionRecord stored = WebSubscriptionStore.Load(root, "chrome-fixture", "plus");
            Require(stored.Source == "chrome" && !stored.WebProfileLinked && !WebSubscriptionStore.IsDue(stored, now.AddDays(3)), "Chrome import activated an embedded browser.");
            AccountSubscriptionInfo legacy;
            Require(!WebSubscriptionStore.TryAccept(root, "chrome-fixture", "chrome-user@example.invalid", "plus", body, now.AddSeconds(1), out legacy), "An in-flight embedded response replaced the Chrome connection.");
            Require(!ChromeSubscriptionBridge.Accept(root, "chrome-fixture", "other@example.invalid", "plus", body, now), "Wrong identity accepted.");
            Require(!ChromeSubscriptionBridge.Accept(root, "chrome-fixture", "chrome-user@example.invalid", "pro", body, now), "Wrong plan accepted.");
            Require(!ChromeSubscriptionBridge.Accept(root, "chrome-fixture", "chrome-user@example.invalid", "plus", Payload(now.AddMinutes(-11), "chrome-fixture", "plus", now.AddDays(20).ToString("o")), now), "Stale page response accepted.");
            Require(!ChromeSubscriptionBridge.Accept(root, "chrome-fixture", "chrome-user@example.invalid", "plus", Payload(now.AddMinutes(1), "chrome-fixture", "plus", now.AddDays(20).ToString("o")), now), "Future page response accepted.");
            Require(!ChromeSubscriptionBridge.Accept(root, "chrome-fixture", "chrome-user@example.invalid", "plus", Payload(now.AddSeconds(-1), "chrome-fixture", "plus", now.AddDays(20).ToString("o")), now), "Out-of-order response overwrote a newer date.");
            Require(WebSubscriptionStore.Fresh(stored, now.AddDays(21)).IsStale && AccountSubscription.Format(WebSubscriptionStore.Fresh(stored, now.AddDays(21)), now.AddDays(21)).Contains("재확인"), "Elapsed date was silently advanced or presented as current.");
            File.WriteAllText(Path.Combine(root, "auth.json"), AccountSubscriptionRegressionTests.Auth("other", "chrome-user", "plus", null, null, "fixture"));
            Require(!ChromeSubscriptionBridge.Accept(root, "chrome-fixture", "chrome-user@example.invalid", "plus", body, now), "Changed account retained import permission.");
            File.WriteAllText(Path.Combine(root, "auth.json"), auth);
            report("PASS Chrome account/plan isolation, response freshness, ordering and elapsed date handling");

            string connectionRoot = Path.Combine(root, "connection");
            string key = ChromeSubscriptionBridge.ReadKey(connectionRoot);
            Require(key.Length == 64 && ChromeSubscriptionBridge.ReadKey(connectionRoot) == key && !File.ReadAllText(Path.Combine(connectionRoot, "connection.bin")).Contains(key), "Local connection key was not protected/reused.");
            int requests = 0;
            using (ChromeSubscriptionBridge bridge = new ChromeSubscriptionBridge(0, key, delegate(string payload) {
                requests++; return ChromeSubscriptionBridge.Accept(root, "chrome-fixture", "chrome-user@example.invalid", "plus", payload, now) ? 1 : 0;
            }))
            {
                int port = bridge.ListeningPort;
                Require(Request(port, key, body, "127.0.0.1:" + port).StartsWith("HTTP/1.1 200"), "Local POST did not update the date.");
                Require(Request(port, new string('0', 64), body, "127.0.0.1:" + port, sendBody: false).StartsWith("HTTP/1.1 403"), "Wrong connection key admitted.");
                Require(Request(port, key, body, "evil.invalid:" + port, sendBody: false).StartsWith("HTTP/1.1 403"), "DNS-rebinding host admitted.");
                Require(Request(port, key, body, "127.0.0.1:" + port, "OPTIONS", false).StartsWith("HTTP/1.1 404"), "Page CORS preflight admitted.");
                Require(Request(port, key, new string('x', 65537), "127.0.0.1:" + port).StartsWith("HTTP/1.1 400"), "Oversized import admitted.");
                Require(requests == 1, "Rejected request reached the billing parser.");
                Require(Request(port, key, Payload(now.AddSeconds(1), "chrome-fixture", "plus", null), "127.0.0.1:" + port).StartsWith("HTTP/1.1 200"), "Authoritative no-date result rejected.");
                Require(!WebSubscriptionStore.Load(root, "chrome-fixture", "plus").Subscription.Date.HasValue, "New no-date result retained the old date.");
            }
            Require(File.ReadAllText(Path.Combine(root, "auth.json")) == auth, "Chrome bridge altered Codex credentials.");
            Require(!File.ReadAllText(WebSubscriptionStore.PathFor(root)).Contains("token"), "Date cache leaked credentials.");
            report("PASS real loopback POST, rejected key/host/CORS/oversize, DPAPI key reuse and credential preservation");
            ClaudeRouting(Path.Combine(evidence, "chrome-claude-fixture"), root, now);
            report("PASS claude.ai payloads reach only the Claude slot whose OAuth email+organization match; mismatch/unknown/logged-out slots and ChatGPT slots ignore them");
            ClaudeResetRouting(Path.Combine(evidence, "chrome-resets-fixture"));
            report("PASS claude.ai reset list: script payload to stored list to full/widget card texts and tooltip, expiry, use, unknown/older/foreign/malformed readings, independence from the subscription date");
        }

        private const string ClaudeAccountA = "11111111-1111-4111-8111-111111111111", ClaudeAccountB = "22222222-2222-4222-8222-222222222222";
        private const string ClaudeOrgA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa", ClaudeOrgB = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";

        // Same shape the userscript posts from claude.ai (version, kind, observedAt, email, organizations[]).
        internal static string ClaudePayload(DateTime at, string email, params object[] organizations)
        {
            return new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "version", 1 }, { "kind", "claude" },
                { "observedAt", at.ToString("o") }, { "email", email }, { "organizations", organizations } });
        }
        internal static Dictionary<string, object> ClaudeOrganization(string uuid, string status, string nextChargeAt, string nextChargeDate, string endingAt, string endingBefore)
        {
            return new Dictionary<string, object> { { "uuid", uuid }, { "status", status }, { "next_charge_at", nextChargeAt }, { "next_charge_date", nextChargeDate },
                { "plan_ending_at", endingAt }, { "plan_ending_before", endingBefore } };
        }

        private static void ClaudeRouting(string root, string chatGptRoot, DateTime now)
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            string slotA = Path.Combine(root, "account-1"), slotB = Path.Combine(root, "account-2"), slotOut = Path.Combine(root, "account-3");
            foreach (string slot in new[] { slotA, slotB, slotOut }) Directory.CreateDirectory(slot);
            ChromeSubscriptionBridge.Stop();
            try
            {
                ChromeSubscriptionBridge.RegisterClaude(slotA, ClaudeAccountA, ClaudeOrgA, "a@example.test");
                ChromeSubscriptionBridge.RegisterClaude(slotB, ClaudeAccountB, ClaudeOrgB, "b@example.test");
                ChromeSubscriptionBridge.RegisterClaude(slotOut, null, null, null); // logged-out slot
                string charge = now.AddDays(12).ToString("yyyy-MM-ddTHH:mm:ssZ");
                Dictionary<string, object> renewal = ClaudeOrganization(ClaudeOrgA, "active", charge, null, null, null);
                renewal["billing_email"] = "secret@example.test"; renewal["sessionKey"] = "sk-ant-secret-cookie";

                // Match: only slot A (same email, case-insensitive, and its own organization among several).
                Require(ChromeSubscriptionBridge.Route(ClaudePayload(now, "A@Example.test", ClaudeOrganization(ClaudeOrgB, "active", null, null, null, null), renewal), now) == 1,
                    "Matching claude.ai payload was not routed to exactly one slot.");
                AccountSubscriptionInfo a = ClaudeSubscriptionStore.Read(slotA, ClaudeAccountA, ClaudeOrgA, now);
                Require(a != null && a.Kind == "renewal" && a.Date.Value.ToUniversalTime() == DateTime.Parse(charge, null, System.Globalization.DateTimeStyles.AdjustToUniversal) &&
                    a.Date.Value.Kind == DateTimeKind.Local && AccountSubscription.Format(a, now.ToLocalTime().Date).StartsWith("구독 갱신 ") && a.Error.StartsWith("Chrome에서 "),
                    "Routed renewal date was not stored/displayed like the ChatGPT Chrome date.");
                Require(ClaudeSubscriptionStore.Read(slotB, ClaudeAccountB, ClaudeOrgB, now) == null && !File.Exists(ClaudeSubscriptionStore.PathFor(slotOut)),
                    "Another or a logged-out slot received slot A's data.");
                string stored = File.ReadAllText(ClaudeSubscriptionStore.PathFor(slotA));
                Require(!stored.Contains("secret") && !stored.Contains("sk-ant") && !stored.Contains("a@example.test"), "Stored record contains page secrets or the email.");
                Require(ClaudeSubscriptionStore.Read(slotA, ClaudeAccountB, ClaudeOrgA, now) == null && ClaudeSubscriptionStore.Read(slotA, ClaudeAccountA, ClaudeOrgB, now) == null,
                    "Another OAuth owner of the slot inherited the stored date.");

                // Mismatch: wrong email, or the email without the slot's organization, changes nothing.
                Require(ChromeSubscriptionBridge.Route(ClaudePayload(now.AddSeconds(1), "other@example.test", ClaudeOrganization(ClaudeOrgA, "active", charge, null, null, null)), now) == 0 &&
                    ChromeSubscriptionBridge.Route(ClaudePayload(now.AddSeconds(1), "b@example.test", ClaudeOrganization(ClaudeOrgA, "active", charge, null, null, null)), now) == 0 &&
                    File.ReadAllText(ClaudeSubscriptionStore.PathFor(slotA)) == stored && ClaudeSubscriptionStore.Read(slotB, ClaudeAccountB, ClaudeOrgB, now) == null,
                    "A mismatched claude.ai payload was stored.");
                // Unknown slot: nobody registered for this account.
                Require(ChromeSubscriptionBridge.Route(ClaudePayload(now.AddSeconds(1), "c@example.test", ClaudeOrganization("cccccccc-cccc-4ccc-8ccc-cccccccccccc", "active", charge, null, null, null)), now) == 0,
                    "A payload without a matching slot was accepted.");
                // Freshness and ordering like ChatGPT.
                Require(ChromeSubscriptionBridge.Route(ClaudePayload(now.AddMinutes(-11), "a@example.test", renewal), now) == 0 &&
                    ChromeSubscriptionBridge.Route(ClaudePayload(now.AddMinutes(1), "a@example.test", renewal), now) == 0 &&
                    ChromeSubscriptionBridge.Route(ClaudePayload(now.AddSeconds(-1), "a@example.test", renewal), now) == 0, "Stale, future or out-of-order payload accepted.");
                Require(ChromeSubscriptionBridge.Route(new JavaScriptSerializer().Serialize(new { version = 2, kind = "claude", observedAt = now.ToString("o"),
                    email = "a@example.test", organizations = new[] { renewal } }), now) == 0, "Unknown payload version accepted.");

                // Ending date wins over the next charge; a calendar-only ending stays on its own local day.
                string endDay = now.ToLocalTime().AddDays(20).ToString("yyyy-MM-dd");
                Require(ChromeSubscriptionBridge.Route(ClaudePayload(now.AddSeconds(2), "a@example.test",
                    ClaudeOrganization(ClaudeOrgA, "active", charge, null, null, endDay)), now.AddSeconds(2)) == 1, "Ending payload rejected.");
                a = ClaudeSubscriptionStore.Read(slotA, ClaudeAccountA, ClaudeOrgA, now.AddSeconds(2));
                Require(a.Kind == "end" && a.Date.Value.ToString("yyyy-MM-dd") == endDay && AccountSubscription.Format(a, now.ToLocalTime().Date).StartsWith("구독 종료 "),
                    "plan_ending_before did not win over next_charge_at.");
                // Canceled without a date, unknown status and malformed dates never invent a date.
                foreach (Dictionary<string, object> entry in new[] { ClaudeOrganization(ClaudeOrgA, "canceled", charge, null, null, null),
                    ClaudeOrganization(ClaudeOrgA, "paused", charge, null, null, null), ClaudeOrganization(ClaudeOrgA, "active", "next week", null, null, null),
                    ClaudeOrganization(ClaudeOrgA, "active", null, "2030-02-30", null, null), ClaudeOrganization(ClaudeOrgA, "active", null, null, null, null) })
                {
                    AccountSubscriptionInfo parsed = ClaudeSubscriptionStore.Parse(entry, now);
                    Require(!parsed.Date.HasValue && !String.IsNullOrWhiteSpace(parsed.Error) && AccountSubscription.Format(parsed, now) == "구독 날짜 조회 불가",
                        "A claude.ai subscription without a valid date displayed one.");
                }

                // ChatGPT payloads never reach Claude slots, and claude.ai payloads never reach ChatGPT slots.
                ChromeSubscriptionBridge.Register(chatGptRoot, "chrome-user@example.invalid", "plus");
                string chatGptBefore = File.ReadAllText(WebSubscriptionStore.PathFor(chatGptRoot)), claudeBefore = File.ReadAllText(ClaudeSubscriptionStore.PathFor(slotA));
                Require(ChromeSubscriptionBridge.Route(ClaudePayload(now.AddSeconds(3), "chrome-user@example.invalid", ClaudeOrganization(ClaudeOrgA, "active", charge, null, null, null)), now.AddSeconds(3)) == 0 &&
                    File.ReadAllText(WebSubscriptionStore.PathFor(chatGptRoot)) == chatGptBefore, "A claude.ai payload reached a ChatGPT slot.");
                Require(ChromeSubscriptionBridge.Route(Payload(now.AddSeconds(3), "chrome-fixture", "plus", now.AddDays(25).ToString("o")), now.AddSeconds(3)) == 1 &&
                    File.ReadAllText(ClaudeSubscriptionStore.PathFor(slotA)) == claudeBefore, "The unchanged ChatGPT payload (old script) stopped working or reached a Claude slot.");
            }
            finally { ChromeSubscriptionBridge.Stop(); }
        }

        private static Dictionary<string, object> ResetList(string uuid, DateTime at, object eligible, string reason, params object[] grants)
        {
            return new Dictionary<string, object> { { "uuid", uuid }, { "observedAt", at.ToString("o") }, { "eligible", eligible }, { "ineligible_reason", reason }, { "grants", grants } };
        }
        private static Dictionary<string, object> Grant(int left, string ends, params string[] clears)
        {
            return new Dictionary<string, object> { { "resets_left", left }, { "starts_at", null }, { "ends_at", ends }, { "paused", false }, { "clears", clears }, { "label", "fixture" } };
        }
        private static string ResetPayload(DateTime at, string email, object[] organizations, params object[] resets)
        {
            Dictionary<string, object> body = AccountSubscription.ParseJson(ClaudePayload(at, email, organizations));
            body["resets"] = resets; return new JavaScriptSerializer().Serialize(body);
        }

        // The payload is the one browser/claude.test.cjs gets from the real script for claude.ai's two-reset answer.
        private static void ClaudeResetRouting(string root)
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            string slot = Path.Combine(root, "account-1"), other = Path.Combine(root, "account-2");
            foreach (string path in new[] { slot, other }) Directory.CreateDirectory(path);
            Dictionary<string, object> fixture;
            using (Stream resource = typeof(ChromeSubscriptionTests).Assembly.GetManifestResourceStream("CodexUsageMeter.ClaudeResetsFixture.json"))
            using (StreamReader reader = new StreamReader(resource, Encoding.UTF8)) fixture = AccountSubscription.ParseJson(reader.ReadToEnd());
            string payload = new JavaScriptSerializer().Serialize(fixture["payload"]);
            DateTime now = new DateTime(2026, 12, 23, 22, 10, 0, DateTimeKind.Utc);
            const string FullEnds = "2026-12-25T07:59:00+00:00", FableEnds = "2027-03-09T07:59:00+00:00";
            DateTime full = new DateTime(2026, 12, 25, 7, 59, 0, DateTimeKind.Utc), fable = new DateTime(2027, 3, 9, 7, 59, 0, DateTimeKind.Utc);
            object[] nothing = new object[0], subscription = { ClaudeOrganization(ClaudeOrgA, "active", "2027-01-05T03:00:00Z", null, null, null) };
            string[] week = { "five_hour", "seven_day", "seven_day_overage_included" }, model = { "five_hour", "seven_day_overage_included" };
            Func<DateTime, string, string> clock = (utc, format) => utc.ToLocalTime().ToString(format, System.Globalization.CultureInfo.InvariantCulture);
            Func<string> stored = () => File.ReadAllText(ClaudeResetStore.PathFor(slot));
            Func<string> date = () => File.ReadAllText(ClaudeSubscriptionStore.PathFor(slot));
            Func<string, DateTime, int> route = (json, at) => ChromeSubscriptionBridge.Route(json, at);
            System.Windows.Window window = DashboardController.LoadWindow();
            Func<string, System.Windows.Controls.TextBlock> find = name => (System.Windows.Controls.TextBlock)window.FindName(name);
            AccountView view = new AccountView { ResetCreditsValue = find("Account1ResetCreditsValue"), ResetCreditsDetail = find("Account1ResetCreditsDetail") };
            // The meter's own answer keeps withholding the list the whole time.
            Func<DateTime, string> card = at => {
                AccountSnapshot snapshot = new AccountSnapshot { ProviderId = "claude", IsAuthenticated = true, ChromeResets = ClaudeResetStore.Read(slot, ClaudeAccountA, ClaudeOrgA, at) };
                ClaudeUsageAccount.ApplyResetCredits(snapshot, AccountSubscription.ParseJson("{\"cedar_ember\":{\"eligible\":false,\"ineligible_reason\":\"surface\",\"at_limit\":false,\"exhausted\":[]," +
                    "\"grants\":[],\"next_grant_id\":null,\"weekly_resets_at\":null,\"cooldown_until\":null,\"event_props\":null}}"), at);
                DashboardController.UpdateResetCredits(view, snapshot, at.ToLocalTime());
                DashboardController.RenderCompactResets(find("CompactAccount1ResetValue"), snapshot, at.ToLocalTime());
                Require(Convert.ToString(find("CompactAccount1ResetValue").ToolTip) == Convert.ToString(view.ResetCreditsValue.ToolTip) &&
                    Convert.ToString(view.ResetCreditsDetail.ToolTip) == Convert.ToString(view.ResetCreditsValue.ToolTip), "Full and widget card tooltips differ.");
                return String.Join("|", new[] { view.ResetCreditsValue.Text, view.ResetCreditsDetail.Text, find("CompactAccount1ResetValue").Text, Convert.ToString(view.ResetCreditsValue.ToolTip) });
            };
            Action<string, string, string> shows = (actual, expected, message) => Require(actual == expected, message + "\n" + actual + "\nexpected\n" + expected);
            const string Unknown = "초기화권 확인 필요|claude.ai 설정 → 사용량에서 확인|초기화권 claude.ai에서 확인|";
            string fableLine = "Fable 초기화 · " + clock(fable, "yyyy'/'MM'/'dd HH:mm") + " 만료\n   Fable 한도와 5시간 한도만 다시 채웁니다. 주간 한도 전체는 채우지 않습니다.\n";
            string read = "Chrome에서 " + clock(now, "M'/'d HH:mm") + " 마지막 확인", use = "claude.ai 설정 → 사용량에서 사용합니다.\n";
            string two = "초기화권 2개 보유|최근 만료 " + clock(full, "MM'/'dd HH:mm") + " · 1일 9시간 남음|초기화권 2개 · 1일 9시간 남음|전체 초기화 · " + clock(full, "MM'/'dd HH:mm") + " 만료\n" + fableLine + use + read;
            ChromeSubscriptionBridge.Stop();
            try
            {
                ChromeSubscriptionBridge.RegisterClaude(slot, ClaudeAccountA, ClaudeOrgA, "a@example.test");
                ChromeSubscriptionBridge.RegisterClaude(other, ClaudeAccountB, ClaudeOrgB, "b@example.test");
                shows(card(now), Unknown + "이 계정의 초기화권 목록을 아직 받지 못했습니다. claude.ai 설정 → 사용량에서 확인해 주세요.\n구독 날짜를 눌러 크롬 연결 스크립트(1.5.0 이상)를 설치하면 크롬에서 claude.ai를 열 때 여기에 표시됩니다.",
                    "A withheld list without a Chrome reading is not shown as unknown.");
                Require(route(payload, now) == 1 && ClaudeSubscriptionStore.Read(slot, ClaudeAccountA, ClaudeOrgA, now).Kind == "renewal", "The script's payload was not stored with its subscription date.");
                shows(card(now), two, "The two resets are not shown with their names, count and expiry.");
                Require(!File.Exists(ClaudeResetStore.PathFor(other)) && ClaudeResetStore.Read(slot, ClaudeAccountB, ClaudeOrgA, now) == null && ClaudeResetStore.Read(slot, ClaudeAccountA, ClaudeOrgB, now) == null,
                    "Another slot or owner received the resets.");
                Require(!stored().Contains("example.test") && !stored().Contains("label"), "The stored list contains the email or the page's own fields.");

                // Expiry passes while nothing new is read.
                shows(card(full), "초기화권 1개 보유|최근 만료 " + clock(fable, "MM'/'dd HH:mm") + " · 74일 0시간 남음|초기화권 1개 · 74일 0시간 남음|" + fableLine + use + read, "An expired reset stayed.");
                shows(card(fable), Unknown + "마지막으로 확인한 초기화권은 모두 만료되었습니다. 새로 받은 초기화권은 claude.ai 설정 → 사용량에서 확인해 주세요.\n" + read, "Expired resets became none.");

                // Unknown, malformed, foreign, older, stale and future readings, and payloads of older scripts, keep the list and its time.
                string list = stored();
                DateTime later = now.AddMinutes(1);
                object grant = Grant(1, FullEnds, week);
                foreach (object resets in new object[] { ResetList(ClaudeOrgA, later, false, "surface"), ResetList(ClaudeOrgA, later, null, null), ResetList(ClaudeOrgA, later, true, null, "x", null),
                    ResetList(ClaudeOrgA, later, true, null, Grant(51, FullEnds, week)), ResetList(ClaudeOrgA, later, true, null, Grant(1, "2126-12-25T07:59:00+00:00", week)),
                    ResetList(ClaudeOrgA, now.AddSeconds(-1), true, null, grant), ResetList(ClaudeOrgA, now.AddMinutes(-11), true, null, grant), ResetList(ClaudeOrgA, later.AddMinutes(1), true, null, grant),
                    ResetList(ClaudeOrgB, later, true, null, grant), ResetList("x", later, true, null, grant), new Dictionary<string, object> { { "uuid", ClaudeOrgA }, { "eligible", true }, { "grants", new[] { grant } } }, "x", null })
                    Require(route(ResetPayload(later, "a@example.test", nothing, resets), later) == 0 && stored() == list, "An unknown, malformed, foreign or older reset list was accepted: " + new JavaScriptSerializer().Serialize(resets));
                Require(route(ResetPayload(later, "b@example.test", nothing, ResetList(ClaudeOrgA, later, true, null, grant)), later) == 0 && stored() == list && !File.Exists(ClaudeResetStore.PathFor(other)), "Another account's resets were stored.");
                Require(route(ClaudePayload(later, "a@example.test", subscription), later) == 1 && stored() == list, "A payload without resets changed the stored ones.");
                shows(card(now), two, "Refused readings changed the card.");

                // One reset used on claude.ai, then none listed; the subscription date is not part of these readings.
                string kept = date();
                Require(route(ResetPayload(later, "a@example.test", nothing, ResetList(ClaudeOrgA, later, true, null, Grant(0, FullEnds, week), Grant(1, FableEnds, model))), later) == 1 && date() == kept, "A reset-only payload was refused or changed the date.");
                Require(card(later).StartsWith("초기화권 1개 보유|") && !card(later).Contains("전체 초기화"), "A used reset stayed.");
                later = later.AddMinutes(1);
                Require(route(ResetPayload(later, "a@example.test", nothing, ResetList(ClaudeOrgA, later, true, null)), later) == 1, "A listed none was refused.");
                shows(card(later.AddYears(1)), "초기화권 없음|사용 가능한 초기화권이 없습니다.|초기화권 없음|Claude가 알려 준 사용 가능한 초기화권이 없습니다.\nChrome에서 " + clock(later, "M'/'d HH:mm") + " 마지막 확인", "A listed none is not shown.");

                // One part that cannot be saved, or whose file is damaged, does not affect the other.
                later = later.AddMinutes(1); list = stored(); kept = date();
                Directory.CreateDirectory(ClaudeResetStore.PathFor(slot) + ".new");
                Require(route(ResetPayload(later, "a@example.test", subscription, ResetList(ClaudeOrgA, later, true, null, grant)), later) == 1 && stored() == list && date() != kept, "A failed reset save blocked the date.");
                Directory.Delete(ClaudeResetStore.PathFor(slot) + ".new");
                Directory.CreateDirectory(ClaudeSubscriptionStore.PathFor(slot) + ".new"); kept = date();
                Require(route(ResetPayload(later, "a@example.test", subscription, ResetList(ClaudeOrgA, later, true, null, grant)), later) == 1 && stored() != list && date() == kept, "A failed date save blocked the resets.");
                Directory.Delete(ClaudeSubscriptionStore.PathFor(slot) + ".new");
                foreach (string damaged in new[] { "{", "null", list.Replace("\"Credits\":[]", "\"Credits\":[null]"), list.Replace("\"Credits\":[]", "\"Credits\":null"), new string(' ', 70000) })
                {
                    File.WriteAllText(ClaudeResetStore.PathFor(slot), damaged);
                    Require(card(later).StartsWith(Unknown) && ClaudeSubscriptionStore.Read(slot, ClaudeAccountA, ClaudeOrgA, later) != null, "A damaged reset file was used or hid the date.");
                }
                Require(route(payload, now) == 1 && ClaudeResetStore.Read(slot, ClaudeAccountA, ClaudeOrgA, now).Credits.Count == 2, "A damaged reset file blocked the next reading.");
            }
            finally { ChromeSubscriptionBridge.Stop(); window.Close(); }
        }

        private static string Payload(DateTime at, string account, string plan, string date)
        {
            var data = AccountSubscription.ParseJson(AccountSubscriptionRegressionTests.Body(account, plan, date == null ? (bool?)null : true, date, null, null, null));
            data["version"] = 1; data["observedAt"] = at.ToString("o"); return new JavaScriptSerializer().Serialize(data);
        }
        private static string Request(int port, string key, string body, string host, string method = "POST", bool sendBody = true)
        {
            using (TcpClient client = new TcpClient())
            {
                client.Connect(IPAddress.Loopback, port); client.ReceiveTimeout = 5000;
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                byte[] header = Encoding.ASCII.GetBytes(method + " /subscription HTTP/1.1\r\nHost: " + host + "\r\nX-Codex-Meter-Key: " + key + "\r\nContent-Type: application/json\r\nContent-Length: " + bytes.Length + "\r\n\r\n");
                NetworkStream stream = client.GetStream(); stream.Write(header, 0, header.Length);
                // Rejected headers must get a full response without waiting for a body.
                // Sending an unread body races the early close and can cause a TCP reset on Windows CI.
                if (sendBody && bytes.Length <= 65536) stream.Write(bytes, 0, bytes.Length);
                using (StreamReader reader = new StreamReader(stream))
                {
                    string status = reader.ReadLine(), line; int length = 0;
                    while (!String.IsNullOrEmpty(line = reader.ReadLine())) if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = Int32.Parse(line.Substring(15).Trim());
                    char[] content = new char[length]; int offset = 0;
                    while (offset < length) { int read = reader.Read(content, offset, length - offset); if (read <= 0) break; offset += read; }
                    return status + "\n" + new string(content, 0, offset);
                }
            }
        }
        internal static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
