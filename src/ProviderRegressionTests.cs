using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace CodexUsageMeter
{
    internal static class ProviderRegressionTests
    {
        private const string AccountA = "11111111-1111-4111-8111-111111111111";
        private const string AccountB = "22222222-2222-4222-8222-222222222222";
        private const string Organization = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
        private static readonly DateTime Initial = new DateTime(2030, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        // No real process, auth profile, API or inference request is used by these tests.
        internal static void Run(Action<string> report, string testRoot)
        {
            RunCore(report, testRoot);
            ClaudeResetCredits();
            report("PASS providers: cedar_ember grants (started/paused/expired/malformed), surface-ineligible note, absent inventory and local expiry");
            WeeklyPercentStats();
            report("PASS providers: Claude weekly-limit % statistics, weekly resets, redeemed resets, streaks and model shares");
            Views();
            report("PASS providers: full/compact names, symbols, identity, post-layout capabilities, switching and billing guards");
        }

        internal static void RunCore(Action<string> report, string testRoot)
        {
            string root = Path.Combine(testRoot, "p-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Migration(root); report("PASS providers: legacy paths/keys, mixed slots, metadata restart, retained profiles, unknown IDs and no Gemini");
            Quotas(); report("PASS providers: missing/invalid/zero quotas, independent windows and timezone-correct resets");
            IdentityAndHistory(root); report("PASS providers: verified identity, replacement, token rotation, isolation and truthful observations");
            EmptyBindingEmail(root); report("PASS providers: a binding saved with an empty email re-reads the profile once, then polls send only usage");
            Renewal(root); report("PASS providers: encoded OAuth refresh contract, isolated atomic persistence and renewal blockers");
            Errors(root); report("PASS providers: per-account failure isolation, 401, scope denial, 429 backoff with usage-only minute polling and kept last reading, timeout, cancellation and safe errors");
            RefreshRetry(root); report("PASS providers: parsed quota recovery, five-second Codex-only delay, per-invocation cap, concurrent accounts and preserved credentials/exclusions");
            LoginAndEnvironment(root); report("PASS providers: browser PKCE login, forged callback rejection, code exchange, plan detection, logout and nonblocking login");
            SwitchFiltering(root); report("PASS providers: Codex detection, synchronization and switching exclude retained non-Codex slots");
        }

        private static void Migration(string root)
        {
            Require(AccountProviders.Registered.Select(p => p.Id).SequenceEqual(new[] { "codex", "claude" }), "Only Codex and Claude are registered.");
            Require(AccountProviders.Resolve(null) == AccountProviders.Codex &&
                AccountProviders.Resolve("gemini").Create == null && AccountProviders.Resolve("").Id == "", "Unknown IDs must not silently migrate.");
            Require(AccountProviders.Codex.ProfilePath(root, 3) == Path.Combine(root, "account-3") &&
                AccountProviders.Claude.ProfilePath(root, 3) == Path.Combine(root, "claude", "account-3"), "Legacy/isolated paths changed.");
            string oldKey;
            using (SHA256 sha = SHA256.Create())
                oldKey = String.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes("account-id\nperson@example.test")).Select(b => b.ToString("x2")));
            Require(UsageHistoryStore.AccountKey("account-id", " Person@EXAMPLE.test ") == oldKey, "Legacy AccountKey bytes changed.");
            Require(UsageHistoryStore.ProviderAccountKey("claude", AccountA, Organization).StartsWith("claude-") &&
                UsageHistoryStore.ProviderAccountKey("claude", null, Organization) == null, "New history keys need remote account and organization.");
            string keyPath = "Software\\CodexUsageMeter-ProviderTests-" + Guid.NewGuid().ToString("N");
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(keyPath))
                {
                    Require(AccountProviders.LoadSlot(key, 4) == "codex", "Absent metadata must preserve Codex.");
                    AccountProviders.SaveSlot(key, 1, "codex"); AccountProviders.SaveSlot(key, 2, "claude");
                    AccountProviders.SaveSlot(key, 4, "claude");
                    key.SetValue("AccountCount", 1); // Count reduction must not delete other slot IDs.
                    key.SetValue("AccountProvider3", "future-unknown");
                }
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath))
                {
                    Require(AccountProviders.LoadSlot(key, 1) == "codex" && AccountProviders.LoadSlot(key, 2) == "claude" &&
                        AccountProviders.LoadSlot(key, 4) == "claude" && AccountProviders.LoadSlot(key, 3) == "future-unknown", "Slot metadata/restart changed.");
                }
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(keyPath); }
            string codexPath = AccountProviders.Codex.ProfilePath(root, 2);
            Directory.CreateDirectory(codexPath);
            File.WriteAllText(Path.Combine(codexPath, "auth.json"), "retained-codex-credential-fixture");
            using (IUsageAccount claude = AccountProviders.Create("claude", root, 2))
                Require(claude.ProfileRoot != codexPath && !AccountProviders.HasRetainedCredentials(claude), "Providers share a profile.");
            using (IUsageAccount codex = AccountProviders.Create("codex", root, 2))
                Require(AccountProviders.HasRetainedCredentials(codex), "Reassignment lost retained credentials.");
            Require(File.ReadAllText(Path.Combine(codexPath, "auth.json")) == "retained-codex-credential-fixture", "Reassignment overwrote credentials.");
        }

        private static void Quotas()
        {
            foreach (string value in new[] { "{}", "{\"utilization\":null}", "{\"utilization\":\"0\"}", "{\"utilization\":true}",
                "{\"utilization\":-1}", "{\"utilization\":101}" })
                Require(ClaudeUsageAccount.ParseWindow(Object(value), 300, "5시간 한도") == null, "Absent/invalid quota became free quota.");
            RateWindow zero = ClaudeUsageAccount.ParseWindow(Object("{\"utilization\":100,\"resets_at\":\"2030-01-02T21:00:00+09:00\"}"), 300, "5시간 한도");
            Require(zero.RemainingPercent == 0 && zero.ResetsAt.Value.ToUniversalTime() == Initial && zero.ResetsAt.Value.Kind == DateTimeKind.Local &&
                zero.ResetsAt.Value - Initial.ToLocalTime() == TimeSpan.Zero, "Zero or timezone reset changed, or would not count down against local time.");
            RateWindow full = ClaudeUsageAccount.ParseWindow(Object("{\"utilization\":0,\"resets_at\":\"not-a-date\"}"), 10080, "주간 한도");
            Require(full.RemainingPercent == 100 && full.ResetsAt == null && full.DurationMinutes == 10080, "Valid 0% usage or unavailable reset changed.");
            RateWindow unzoned = ClaudeUsageAccount.ParseWindow(Object("{\"utilization\":12,\"resets_at\":\"2030-01-02T12:00:00\"}"), 300, "5시간 한도");
            Require(unzoned.ResetsAt == null, "A local timestamp was invented as a remote reset.");
        }

        private static void IdentityAndHistory(string root)
        {
            Fixture fixture = new Fixture(Path.Combine(root, "identity")); fixture.Save("token-a", Initial.AddHours(2));
            using (ClaudeUsageAccount account = fixture.Create())
            {
                AccountSnapshot first = account.RefreshAsync().GetAwaiter().GetResult();
                Require(first.IdentityVerified && first.ProviderId == "claude" && first.RemoteAccountId == AccountA &&
                    first.RemoteOrganizationId == Organization && first.Primary.RemainingPercent == 75 &&
                    first.Secondary.RemainingPercent == 60 && first.RateLimitsObservedAtUtc == Initial, "Verified quota mapping failed.");
                Require(fixture.Requests.Count == 2 && fixture.Requests.All(r => r.AccessToken == "token-a") &&
                    fixture.Requests.Select(r => r.Url).SequenceEqual(new[] { ClaudeUsageAccount.ProfileEndpoint, ClaudeUsageAccount.UsageEndpoint }),
                    "Quota and identity must use the same isolated credential and exact endpoints.");
                fixture.Now = Initial.AddSeconds(55);
                AccountSnapshot polled = account.RefreshAsync().GetAwaiter().GetResult();
                Require(first.Email == "private@example.test" && polled.RemoteOrganizationId == Organization,
                    "The OAuth profile email/organization was not read, so the Chrome subscription date cannot be routed.");
                Require(ClaudeUsageAccount.UsageEndpoint == "https://api.anthropic.com/api/oauth/usage?cedar_ember=1" &&
                    fixture.Requests.Count(r => r.Url.StartsWith("https://api.anthropic.com/api/oauth/usage")) == 2,
                    "The minute poll must be exactly one usage request that includes the reset-credit inventory.");
                Require(polled.IdentityVerified && polled.RemoteAccountId == AccountA && polled.Email == first.Email && fixture.Requests.Count == 3 &&
                    fixture.Requests.Last().Url == ClaudeUsageAccount.UsageEndpoint, "A minute poll of an unchanged sign-in must send only the usage request.");
                UsageHistoryStore store = new UsageHistoryStore(Path.Combine(root, "h")); store.Record(first);
                fixture.Now = Initial.AddMinutes(1); fixture.Save("rotated-token", Initial.AddHours(3));
                AccountSnapshot rotated = account.RefreshAsync().GetAwaiter().GetResult(); store.Record(rotated);
                Require(rotated.HistoryKey == first.HistoryKey && store.Read(first.HistoryKey).Last().LastUtc == fixture.Now, "Token rotation changed account identity or observation time.");
                fixture.Account = AccountB; fixture.Now = Initial.AddMinutes(2); fixture.Save("replacement", Initial.AddHours(4));
                AccountSnapshot replaced = account.RefreshAsync().GetAwaiter().GetResult(); store.Record(replaced);
                Require(replaced.HistoryKey != first.HistoryKey && store.Read(replaced.HistoryKey).Single().FirstUtc == fixture.Now &&
                    store.Read(first.HistoryKey).Last().LastUtc == Initial.AddMinutes(1), "Account replacement inherited old history.");
                AccountSnapshot codex = new AccountSnapshot { IsAuthenticated = true, ProviderId = "codex",
                    RemoteAccountId = replaced.RemoteAccountId, Email = replaced.Email, IdentityVerified = true };
                Require(AccountProviders.DuplicateKey(codex) != AccountProviders.DuplicateKey(replaced), "Cross-provider email/identity marked duplicate.");
                fixture.Now = Initial.AddMinutes(7); fixture.Profile = "{}"; File.Delete(Path.Combine(fixture.Root, "meter-identity.json"));
                AccountSnapshot missing = account.RefreshAsync().GetAwaiter().GetResult();
                Require(missing.ErrorKind == AccountErrorKind.IdentityUnavailable && missing.HistoryKey == null &&
                    missing.RateLimitsObservedAtUtc == default(DateTime), "Missing identity created a sample.");
                fixture.Profile = null;
                fixture.OnUsage = () => fixture.Save("changed-during-query", Initial.AddHours(3));
                fixture.Save("before-concurrent-change", Initial.AddHours(3));
                Require(account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.IdentityMismatch, "Concurrent credential replacement accepted.");
                replaced.IdentityVerified = false; replaced.RateLimitsObservedAtUtc = Initial.AddMinutes(3); store.Record(replaced);
                Require(store.Read(replaced.HistoryKey).Single().LastUtc == Initial.AddMinutes(2), "Unverified snapshot wrote history.");
            }
            Fixture other = new Fixture(Path.Combine(root, "other-profile")); other.Save("other-profile-token", Initial.AddHours(2));
            using (ClaudeUsageAccount account = other.Create())
                Require(account.RefreshAsync().GetAwaiter().GetResult().IdentityVerified && other.Requests.All(r => r.AccessToken == "other-profile-token"),
                    "Separate profile borrowed credentials.");
            Fixture missingWindow = new Fixture(Path.Combine(root, "missing-window")); missingWindow.Save("token", Initial.AddHours(1));
            missingWindow.Usage = "{\"seven_day\":{\"utilization\":30},\"seven_day_opus\":{\"utilization\":90}}";
            using (ClaudeUsageAccount account = missingWindow.Create())
            {
                AccountSnapshot value = account.RefreshAsync().GetAwaiter().GetResult();
                Require(value.Primary == null && value.Secondary.RemainingPercent == 70, "Weekly/model-specific quota became primary.");
            }
        }

        // Older versions saved "email":"" (wrong profile field); such a binding must be re-read exactly once.
        private static void EmptyBindingEmail(string root)
        {
            Fixture fixture = new Fixture(Path.Combine(root, "empty-email")); fixture.Save("token-e", Initial.AddHours(2));
            string hash, bindingPath = Path.Combine(fixture.Root, "meter-identity.json");
            using (SHA256 sha = SHA256.Create())
                hash = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(File.ReadAllText(fixture.CredentialPath))));
            File.WriteAllText(bindingPath, new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                { "credentialHash", hash }, { "account", AccountA }, { "organization", Organization }, { "email", "" } }));
            using (ClaudeUsageAccount account = fixture.Create())
            {
                AccountSnapshot first = account.RefreshAsync().GetAwaiter().GetResult();
                Require(first.IdentityVerified && first.Email == "private@example.test" && first.RemoteOrganizationId == Organization &&
                    fixture.Requests.Select(r => r.Url).SequenceEqual(new[] { ClaudeUsageAccount.ProfileEndpoint, ClaudeUsageAccount.UsageEndpoint }) &&
                    (string)Object(File.ReadAllText(bindingPath))["email"] == "private@example.test", "An empty-email binding was not re-read once and saved with the email.");
                for (int minute = 1; minute <= 2; minute++)
                {
                    fixture.Now = Initial.AddMinutes(minute);
                    AccountSnapshot polled = account.RefreshAsync().GetAwaiter().GetResult();
                    Require(polled.IdentityVerified && polled.Email == "private@example.test" && fixture.Requests.Count == 2 + minute &&
                        fixture.Requests.Last().Url == ClaudeUsageAccount.UsageEndpoint, "A minute poll after the email repair re-read the profile.");
                }
            }
            using (ClaudeUsageAccount restart = fixture.Create())
                Require(restart.RefreshAsync().GetAwaiter().GetResult().Email == "private@example.test" &&
                    fixture.Requests.Count(r => r.Url == ClaudeUsageAccount.ProfileEndpoint) == 1, "The repaired binding was read again after a restart.");
        }

        private static void Renewal(string root)
        {
            Fixture fixture = new Fixture(Path.Combine(root, "renewal")); fixture.Save("old-access", Initial.AddMinutes(3), "refresh+a&b=c");
            using (ClaudeUsageAccount account = fixture.Create())
            {
                string originalKey = account.RefreshAsync().GetAwaiter().GetResult().HistoryKey;
                fixture.Now = Initial.AddMinutes(5);
                AccountSnapshot refreshed = account.RefreshAsync().GetAwaiter().GetResult();
                ClaudeRequest request = fixture.Requests.Single(r => r.Method == "POST");
                Require(request.Url == "https://platform.claude.com/v1/oauth/token" && request.AccessToken == null &&
                    request.Body == "grant_type=refresh_token&refresh_token=refresh%2Ba%26b%3Dc&client_id=9d1c250a-e61b-44d9-88ed-5944d1962f5e",
                    "OAuth contract or form encoding changed.");
                Dictionary<string, object> document = Object(File.ReadAllText(fixture.CredentialPath));
                Dictionary<string, object> oauth = JsonValue.AsObject(document["claudeAiOauth"]);
                Require((string)oauth["accessToken"] == "renewed-access" && (string)oauth["refreshToken"] == "renewed-refresh" &&
                    (string)document["fixture-preserved"] == "keep" && refreshed.IdentityVerified && refreshed.HistoryKey == originalKey,
                    "Renewal lost unrelated metadata, binding or rotated credentials.");
                Require(Directory.GetFiles(fixture.Root, "*.tmp").Length == 0, "Atomic persistence left temporary credentials.");
            }
            using (ClaudeUsageAccount restart = fixture.Create())
                Require(restart.RefreshAsync().GetAwaiter().GetResult().IdentityVerified, "Renewed isolated credentials failed after restart.");
            Fixture expired = new Fixture(Path.Combine(root, "unbound-expired")); expired.Save("expired", Initial.AddHours(-1));
            using (ClaudeUsageAccount account = expired.Create())
            {
                Require(account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.RenewalBlocked &&
                    expired.Requests.Count == 0, "Expired unbound credentials must expose a blocker, not invent identity.");
            }
            Fixture mismatch = new Fixture(Path.Combine(root, "renewal-mismatch")); mismatch.Save("old", Initial.AddMinutes(3));
            using (ClaudeUsageAccount account = mismatch.Create())
            {
                account.RefreshAsync().GetAwaiter().GetResult();
                string saved = File.ReadAllText(mismatch.CredentialPath);
                mismatch.Account = AccountB; mismatch.Now = Initial.AddMinutes(5);
                Require(account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.IdentityMismatch &&
                    File.ReadAllText(mismatch.CredentialPath) == saved, "Renewal overwrote a mismatched identity.");
            }
        }

        private static void Errors(string root)
        {
            foreach (int status in new[] { 401, 403, 429, 500 })
            {
                Fixture fixture = new Fixture(Path.Combine(root, "status-" + status)); fixture.Save("never-display-token", Initial.AddHours(2));
                fixture.Status = status;
                using (ClaudeUsageAccount account = fixture.Create())
                {
                    AccountSnapshot error = account.RefreshAsync().GetAwaiter().GetResult();
                    Require(error.ErrorKind == (status == 401 ? AccountErrorKind.LoginRequired : status == 403 ? AccountErrorKind.ScopeDenied :
                        status == 429 ? AccountErrorKind.RateLimited : AccountErrorKind.Network) && error.HistoryKey == null &&
                        !error.Error.Contains("never-display-token") && !error.Error.Contains("server-secret"), "HTTP failure was not safely classified.");
                    fixture.Status = 200;
                    if (status == 429)
                    {
                        Require(error.RetryAfterUtc == Initial.AddMinutes(2), "Retry-After not honored.");
                        account.RefreshAsync().GetAwaiter().GetResult();
                        Require(fixture.Requests.Count == 1, "Backoff issued another request.");
                        fixture.Now = Initial.AddMinutes(2);
                        Require(account.RefreshAsync().GetAwaiter().GetResult().IdentityVerified, "Backoff never recovered.");
                    }
                    else if (status == 401 || status == 403)
                    {
                        account.RefreshAsync().GetAwaiter().GetResult();
                        Require(fixture.Requests.Count == 1, "Terminal auth denial retried unchanged credentials.");
                        fixture.Save("new-auth", Initial.AddHours(2));
                        Require(account.RefreshAsync().GetAwaiter().GetResult().IdentityVerified, "Changed login failed to recover.");
                    }
                }
            }
            Fixture busy = new Fixture(Path.Combine(root, "throttle")); busy.Save("token", Initial.AddHours(2));
            busy.Usage = "{\"five_hour\":{\"utilization\":25,\"resets_at\":\"2030-01-02T16:00:00Z\"},\"seven_day\":{\"utilization\":40}," +
                "\"cedar_ember\":{\"eligible\":false,\"ineligible_reason\":\"surface\",\"grants\":[{\"resets_left\":1,\"ends_at\":\"2030-01-09T00:00:00Z\"}]}}";
            using (ClaudeUsageAccount account = busy.Create())
            {
                AccountSnapshot good = account.RefreshAsync().GetAwaiter().GetResult();
                Require(good.ResetCreditCount == 1 && good.ResetCreditsNote.Contains("설정 → 사용량"), "Reset credits were not read from the usage response.");
                busy.Now = Initial.AddSeconds(30);
                Require(good.IdentityVerified && System.Object.ReferenceEquals(account.RefreshAsync().GetAwaiter().GetResult(), good) &&
                    busy.Requests.Count == 2, "Claude was polled again before the poll interval.");
                busy.Now = Initial.AddMinutes(5); busy.Status = 429; busy.RetryAfter = "0";
                AccountSnapshot limited = account.RefreshAsync().GetAwaiter().GetResult();
                Require(limited.ErrorKind == AccountErrorKind.RateLimited && limited.RetryAfterUtc == busy.Now.AddMinutes(2) &&
                    limited.Primary.RemainingPercent == 75 && limited.RateLimitsObservedAtUtc == Initial && limited.HistoryKey == null &&
                    limited.ResetCreditCount == 1 && limited.ResetCreditsNote == good.ResetCreditsNote,
                    "Throttling hid the last reading, recorded it again or ignored Retry-After: 0.");
                busy.Now = Initial.AddMinutes(10);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RetryAfterUtc == busy.Now.AddMinutes(4), "Repeated throttling did not back off.");
                busy.Status = 200; busy.Now = Initial.AddMinutes(20);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == busy.Now, "Throttled account never recovered.");
                int polls = busy.Requests.Count;
                busy.Now = Initial.AddMinutes(21);
                account.RefreshAsync().GetAwaiter().GetResult();
                Require(busy.Requests.Count == polls, "After throttling the meter kept polling every minute.");
                busy.Now = Initial.AddMinutes(21).AddSeconds(10); account.ExpireCachedReading();
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == busy.Now, "A manual refresh reused the cached Claude reading.");
            }
            // Mixdog's cached reading stands in for own polls only once it agrees with an own reading of the same login.
            Fixture mixdog = new Fixture(Path.Combine(root, "mixdog-share")); mixdog.Save("token", Initial.AddHours(2)); mixdog.RetryAfter = "0";
            mixdog.Usage = "{\"five_hour\":{\"utilization\":25,\"resets_at\":\"2030-01-02T15:30:00Z\"},\"seven_day\":{\"utilization\":40,\"resets_at\":\"2030-01-09T09:00:00Z\"}}";
            string cache = Path.Combine(mixdog.Root, "mixdog-cache.json");
            using (ClaudeUsageAccount account = mixdog.Create(null, cache))
            {
                AccountSnapshot own = account.RefreshAsync().GetAwaiter().GetResult();
                int polls = mixdog.Requests.Count;
                WriteMixdog(cache, MixdogRoute("x", Initial.AddSeconds(30), 25, "2030-01-02T15:30:20Z", 40, "2030-01-09T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(1);
                AccountSnapshot bound = account.RefreshAsync().GetAwaiter().GetResult();
                Require(own.IdentityVerified && mixdog.Requests.Count == polls && bound.RateLimitsObservedAtUtc == Initial.AddSeconds(30) &&
                    bound.HistoryKey == own.HistoryKey && String.IsNullOrEmpty(bound.Error), "An agreeing Mixdog reading did not replace the own poll.");
                WriteMixdog(cache, MixdogRoute("x", Initial.AddSeconds(100), 30, "2030-01-02T15:30:20Z", 41, "2030-01-09T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(2);
                AccountSnapshot borrowed = account.RefreshAsync().GetAwaiter().GetResult();
                Require(mixdog.Requests.Count == polls && borrowed.Primary.RemainingPercent == 70 && borrowed.Secondary.RemainingPercent == 59,
                    "A newer Mixdog reading was not shown.");
                WriteMixdog(cache, MixdogRoute("x", Initial.AddMinutes(4).AddSeconds(-5), 35, "2030-01-02T15:30:20Z", 42, "2030-01-09T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(4); mixdog.Status = 429; account.ExpireCachedReading();
                AccountSnapshot throttled = account.RefreshAsync().GetAwaiter().GetResult();
                Require(mixdog.Requests.Count == polls + 1 && throttled.ErrorKind == AccountErrorKind.RateLimited &&
                    throttled.RetryAfterUtc == mixdog.Now.AddMinutes(2) && throttled.Primary.RemainingPercent == 65 && throttled.Error.Contains("Mixdog"),
                    "A manual refresh skipped its own request or a throttled poll ignored Mixdog's reading.");
                WriteMixdog(cache, MixdogRoute("x", Initial.AddMinutes(5).AddSeconds(-5), 36, "2030-01-02T15:30:20Z", 42, "2030-01-09T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(5);
                AccountSnapshot waiting = account.RefreshAsync().GetAwaiter().GetResult();
                Require(mixdog.Requests.Count == polls + 1 && waiting.ErrorKind == AccountErrorKind.RateLimited && waiting.Primary.RemainingPercent == 64,
                    "Mixdog's reading was not shown during the wait.");
                // Without the running 5-hour window the reading belongs to another account.
                WriteMixdog(cache, MixdogRoute("x", Initial.AddMinutes(5).AddSeconds(30), null, null, 43, "2030-01-09T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(5).AddSeconds(40);
                AccountSnapshot missing = account.RefreshAsync().GetAwaiter().GetResult();
                Require(mixdog.Requests.Count == polls + 1 && missing.Primary != null && missing.Primary.RemainingPercent == 64,
                    "A reading without the running 5-hour window was shown.");
                mixdog.Status = 200; mixdog.Now = Initial.AddMinutes(6).AddSeconds(10);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == mixdog.Now && mixdog.Requests.Count == polls + 2,
                    "An unbound login did not read itself after the wait.");
                WriteMixdog(cache, MixdogRoute("x", Initial.AddMinutes(6).AddSeconds(20), 25, "2030-01-02T15:30:20Z", 40, "2030-01-09T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(6).AddSeconds(30);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == Initial.AddMinutes(6).AddSeconds(20) &&
                    mixdog.Requests.Count == polls + 2, "Binding did not resume after an agreeing reading.");
                // A reading of another week is another account: not shown, and binding starts over.
                WriteMixdog(cache, MixdogRoute("x", Initial.AddMinutes(7), 50, "2030-01-02T15:30:20Z", 43, "2030-01-16T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(7).AddSeconds(10);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == Initial.AddMinutes(6).AddSeconds(20) &&
                    mixdog.Requests.Count == polls + 2, "A Mixdog reading of another week was shown.");
            }
            // Two Mixdog accounts that could both be this login: neither is used. Fresh readings never pass the own refresh deadline.
            Fixture twin = new Fixture(Path.Combine(root, "mixdog-twin")); twin.Save("token", Initial.AddHours(2));
            twin.Usage = "{\"five_hour\":{\"utilization\":25,\"resets_at\":\"2030-01-02T14:10:00Z\"},\"seven_day\":{\"utilization\":40,\"resets_at\":\"2030-01-09T06:00:00Z\"}}";
            string twinCache = Path.Combine(twin.Root, "mixdog-cache.json");
            using (ClaudeUsageAccount account = twin.Create(null, twinCache))
            {
                account.RefreshAsync().GetAwaiter().GetResult();
                int polls = twin.Requests.Count;
                WriteMixdog(twinCache, MixdogRoute("x", Initial.AddSeconds(30), 25, "2030-01-02T14:10:20Z", 40, "2030-01-09T06:00:10Z"),
                    MixdogRoute("y", Initial.AddMinutes(-20), 20, "2030-01-02T14:11:00Z", 38, "2030-01-09T06:00:00Z"));
                twin.Now = Initial.AddMinutes(1);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == twin.Now && twin.Requests.Count == polls + 1,
                    "An ambiguous Mixdog reading replaced the own poll.");
                WriteMixdog(twinCache, MixdogRoute("x", Initial.AddMinutes(1).AddSeconds(20), 25, "2030-01-02T14:10:20Z", 40, "2030-01-09T06:00:10Z"));
                twin.Now = Initial.AddMinutes(2);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == Initial.AddMinutes(1).AddSeconds(20) &&
                    twin.Requests.Count == polls + 1, "An agreeing Mixdog reading was not used.");
                WriteMixdog(twinCache, MixdogRoute("x", Initial.AddMinutes(11).AddSeconds(5), 26, "2030-01-02T14:10:20Z", 40, "2030-01-09T06:00:10Z"));
                twin.Now = Initial.AddMinutes(11).AddSeconds(10);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == twin.Now && twin.Requests.Count == polls + 2,
                    "Mixdog's readings postponed the own refresh past its deadline.");
            }
            Require(MixdogUsageShare.Read(Path.Combine(root, "absent-mixdog.json")).Count == 0, "A missing Mixdog cache produced readings.");
            File.WriteAllText(Path.Combine(root, "broken-mixdog.json"), "{not json");
            Require(MixdogUsageShare.Read(Path.Combine(root, "broken-mixdog.json")).Count == 0, "A damaged Mixdog cache produced readings.");
            Require(MixdogUsageShare.Parse("{\"routes\":{\"a\":{\"provider\":\"anthropic-oauth\",\"cachedAt\":1,\"quotaWindows\":[{\"label\":\"7D\",\"usedPct\":1,\"resetAt\":2}]}," +
                "\"b\":{\"provider\":\"anthropic-oauth\",\"cachedAt\":1,\"quotaWindows\":[{\"label\":\"7D\",\"usedPct\":1,\"resetAt\":2}]}}}").Count == 2,
                "Mixdog routes without an account id were merged.");
            Fixture timed = new Fixture(Path.Combine(root, "timeout")); timed.Save("token", Initial.AddHours(2));
            using (ClaudeUsageAccount account = timed.Create((request, cancellation) => { throw new TimeoutException("secret"); }))
                Require(account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.Timeout, "Timeout became auth denial.");
            using (ClaudeUsageAccount account = timed.Create((request, cancellation) => {
                var pending = new TaskCompletionSource<ClaudeResponse>();
                cancellation.Register(() => pending.TrySetCanceled());
                return pending.Task;
            }))
            {
                Task<AccountSnapshot> pending = account.RefreshAsync(); account.Dispose();
                Require(pending.GetAwaiter().GetResult().ErrorKind == AccountErrorKind.Canceled, "Dispose did not cancel pending work.");
            }
            using (IUsageAccount broken = new FailingAccount())
            using (ClaudeUsageAccount healthy = timed.Create())
            {
                var results = Task.WhenAll(AccountProviders.RefreshSafelyAsync(broken), AccountProviders.RefreshSafelyAsync(healthy)).GetAwaiter().GetResult();
                Require(results[0].Error != null && !results[0].Error.Contains("secret") && results[1].IdentityVerified, "One account failure prevented another refresh.");
            }
        }

        private static void LoginAndEnvironment(string root)
        {
            var request = ClaudeUsageAccount.CreateRequest(new ClaudeRequest { Url = ClaudeUsageAccount.UsageEndpoint, AccessToken = "fixture-bearer" });
            Require(request.Address.AbsoluteUri == "https://api.anthropic.com/api/oauth/usage?cedar_ember=1" && request.Method == "GET" &&
                request.Headers["Authorization"] == "Bearer fixture-bearer" && request.Headers["anthropic-beta"] == "oauth-2025-04-20" &&
                !request.AllowAutoRedirect && request.Timeout == 15000 && request.ReadWriteTimeout == 15000 &&
                request.CookieContainer == null && String.IsNullOrEmpty(request.UserAgent), "Auth headers, request bounds or fingerprint isolation changed.");
            var renewal = ClaudeUsageAccount.CreateRequest(new ClaudeRequest { Url = ClaudeUsageAccount.TokenEndpoint, Method = "POST", Body = "fixture" });
            Require(renewal.Headers["Authorization"] == null && renewal.ContentType == "application/x-www-form-urlencoded",
                "Renewal leaked a bearer or changed the evidenced content type.");
            Require(ClaudeUsageAccount.CreateRequest(new ClaudeRequest { Url = ClaudeUsageAccount.TokenEndpoint, Method = "POST",
                ContentType = "application/json", Body = "{}" }).ContentType == "application/json", "Code exchange content type changed.");
            Require(ClaudeUsageAccount.PlanOf(null, Object("{\"organization_type\":\"claude_team\"}")) == "team" &&
                ClaudeUsageAccount.PlanOf(Object("{\"has_claude_pro\":true}"), null) == "pro" &&
                ClaudeUsageAccount.PlanOf(Object("{}"), Object("{\"organization_type\":\"api\"}")) == null, "Plan detection changed.");
            Fixture login = new Fixture(Path.Combine(root, "browser-login"));
            login.Profile = "{\"account\":{\"uuid\":\"" + AccountA + "\",\"email\":\"private@example.test\"},\"organization\":{\"uuid\":\"" +
                Organization + "\",\"organization_type\":\"claude_max\"}}";
            using (ClaudeUsageAccount account = login.Create())
            {
                Task<AccountLoginPrompt> promptTask = account.StartLoginAsync();
                Require(promptTask.IsCompleted, "Login waited for the person instead of returning a prompt.");
                AccountLoginPrompt prompt = promptTask.GetAwaiter().GetResult();
                Dictionary<string, string> query = new Uri(prompt.VerificationUrl).Query.TrimStart('?').Split('&')
                    .Select(pair => pair.Split(new[] { '=' }, 2)).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
                string redirect = query["redirect_uri"];
                Require(prompt.VerificationUrl.StartsWith(ClaudeLoopbackLogin.AuthorizeEndpoint + "?") && query["code"] == "true" &&
                    query["client_id"] == ClaudeUsageAccount.OAuthClientId && query["response_type"] == "code" &&
                    query["code_challenge_method"] == "S256" && query["scope"].Split(' ').Contains("user:profile") &&
                    redirect.StartsWith("http://localhost:") && redirect.EndsWith("/callback") && prompt.Message.StartsWith("브라우저에서"),
                    "Default-browser login request or its wording changed.");
                Require(!prompt.Completion.IsCompleted && account.RefreshAsync().GetAwaiter().GetResult().HistoryKey == null,
                    "Pending login blocked refresh or fabricated usage.");
                Require(Callback(redirect + "?code=fixture-code&state=forged") == 400 && Callback(redirect.Replace("/callback", "/favicon.ico")) == 404 &&
                    !prompt.Completion.IsCompleted && login.Requests.Count == 0, "Forged callback was accepted.");
                Require(Callback(redirect + "?code=fixture-code&state=" + Uri.EscapeDataString(query["state"])) == 200, "Valid callback failed.");
                prompt.Completion.GetAwaiter().GetResult();
                ClaudeRequest exchange = login.Requests.Single(sentRequest => sentRequest.Url == ClaudeUsageAccount.TokenEndpoint);
                Dictionary<string, object> sent = Object(exchange.Body);
                string challenge;
                using (SHA256 sha = SHA256.Create())
                    challenge = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes((string)sent["code_verifier"])))
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                Require(exchange.ContentType == "application/json" && exchange.AccessToken == null &&
                    (string)sent["grant_type"] == "authorization_code" && (string)sent["code"] == "fixture-code" &&
                    (string)sent["redirect_uri"] == redirect && (string)sent["state"] == query["state"] &&
                    (string)sent["client_id"] == ClaudeUsageAccount.OAuthClientId && challenge == query["code_challenge"], "Code exchange contract changed.");
                var oauth = (Dictionary<string, object>)Object(File.ReadAllText(login.CredentialPath))["claudeAiOauth"];
                Require((string)oauth["subscriptionType"] == "max" && (string)oauth["accessToken"] == "renewed-access" &&
                    (string)oauth["refreshToken"] == "renewed-refresh", "Login did not store the subscription sign-in.");
                Require(account.RefreshAsync().GetAwaiter().GetResult().IdentityVerified, "Completed browser login did not become usable.");
                account.LogoutAsync().GetAwaiter().GetResult();
                Require(!File.Exists(login.CredentialPath) &&
                    account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.LoginRequired, "Logout kept the sign-in.");
            }
            using (ClaudeUsageAccount account = login.Create())
            {
                AccountLoginPrompt prompt = account.StartLoginAsync().GetAwaiter().GetResult(); prompt.Cancel();
                try { prompt.Completion.GetAwaiter().GetResult(); throw new Exception("Cancel unexpectedly succeeded."); }
                catch (AccountProviderException error) { Require(error.Kind == AccountErrorKind.Canceled, "Login cancellation not classified."); }
            }
            using (ClaudeUsageAccount absent = new ClaudeUsageAccount(Path.Combine(root, "unconnected"),
                (r, c) => { throw new Exception("Network forbidden"); }, () => Initial))
                Require(absent.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.LoginRequired, "Unconnected slot did not ask for login.");
            Fixture nonSubscription = new Fixture(Path.Combine(root, "api-login"));
            nonSubscription.Save("api-auth", Initial.AddHours(2), "refresh", "api");
            using (ClaudeUsageAccount account = nonSubscription.Create())
                Require(account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.UnsupportedAuthentication &&
                    nonSubscription.Requests.Count == 0, "Non-subscription auth was used.");
            nonSubscription.Save("inference-only", Initial.AddHours(2), "refresh", "pro", new[] { "user:inference" });
            using (ClaudeUsageAccount account = nonSubscription.Create())
                Require(account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.ScopeDenied &&
                    nonSubscription.Requests.Count == 0, "setup-token/inference-only auth was accepted.");
        }

        private static void SwitchFiltering(string root)
        {
            string home = Path.Combine(root, "switch-home"), accounts = Path.Combine(root, "switch-accounts");
            Directory.CreateDirectory(home);
            string auth = "{\"auth_mode\":\"chatgpt\",\"tokens\":{\"account_id\":\"retained\",\"access_token\":\"fixture-access\",\"refresh_token\":\"fixture-refresh\",\"id_token\":\"fixture-id\"}}";
            File.WriteAllText(Path.Combine(home, "auth.json"), auth);
            foreach (int number in new[] { 1, 2 })
            {
                string profile = Path.Combine(accounts, "account-" + number); Directory.CreateDirectory(profile);
                File.WriteAllText(Path.Combine(profile, "auth.json"), auth);
            }
            var lifecycle = new NeverDesktop();
            var switcher = new AccountSwitcher(home, accounts, lifecycle, NullAccountSwitchJournal.Instance, number => number == 2);
            var store = new CodexAuthFileStore(home, accounts, number => number == 2);
            Require(switcher.DetectActiveAccountNumber(2) == 2 && store.DetectActiveAccountNumber(2) == 2, "Retained Claude-slot Codex auth detected as active.");
            switcher.SynchronizeCurrentCredentials(2);
            Require(!switcher.SwitchTo(1, 2).Success && lifecycle.Calls == 0 &&
                File.ReadAllText(Path.Combine(accounts, "account-1", "auth.json")) == auth, "Non-Codex target reached switching or overwrote retained credentials.");
        }

        private static void Views()
        {
            // Reflection avoids constructing a live dashboard (which would read actual profiles).
            Type dashboard = typeof(ProviderRegressionTests).Assembly.GetType("CodexUsageMeter.DashboardController", true);
            Window window = (Window)dashboard.GetMethod("LoadWindow", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            object controller = FormatterServices.GetUninitializedObject(dashboard);
            dashboard.GetField("_window", Private).SetValue(controller, window);
            object first = dashboard.GetMethod("CreateAccountView", Private).Invoke(controller, new object[] { 1, "계정 1", null });
            object second = dashboard.GetMethod("CreateAccountView", Private).Invoke(controller, new object[] { 2, "계정 2", null });
            dashboard.GetField("_account1", Private).SetValue(controller, first);
            dashboard.GetField("_account2", Private).SetValue(controller, second);
            AccountSnapshot snapshot = new AccountSnapshot { ProviderId = "claude", IsAuthenticated = true, Email = "private@example.test",
                PlanType = "max", Primary = new RateWindow { Name = "5시간 한도", DurationMinutes = 300, RemainingPercent = 75 },
                Secondary = new RateWindow { Name = "주간 한도", DurationMinutes = 10080, RemainingPercent = 60 }, UpdatedAt = Initial,
                ResetCreditCount = 2, ResetCredits = new List<ResetCreditInfo> { new ResetCreditInfo { ExpiresAt = DateTime.Now.AddDays(3) }, new ResetCreditInfo { ExpiresAt = DateTime.Now.AddDays(3) } },
                Subscription = new AccountSubscriptionInfo { Date = DateTime.Today.AddDays(10), Kind = "renewal", CheckedAt = DateTime.UtcNow },
                ModelShares = new List<ModelUsageShare> { new ModelUsageShare { Name = "Sonnet", Percent = 62 }, new ModelUsageShare { Name = "Opus", Percent = 30 }, new ModelUsageShare { Name = "Haiku", Percent = 8 } },
                UsageUnit = UsageHistoryStats.WeeklyPercentUnit,
                Usage = new UsageSummary { LifetimePercent = 30, PeakDailyPercent = 20, CurrentStreakDays = 2, LongestStreakDays = 2, RecordedSince = DateTime.Today.AddDays(-1) },
                DailyUsage = new List<DailyUsageBucket> { new DailyUsageBucket { Date = DateTime.Today.AddDays(-1), Percent = 10 }, new DailyUsageBucket { Date = DateTime.Today, Percent = 20 } } };
            Type viewType = second.GetType();
            Type stateType = typeof(ProviderRegressionTests).Assembly.GetType("CodexUsageMeter.AccountState", true);
            IUsageAccount codexClient = new UnsupportedUsageAccount(AccountProviders.Codex), claudeClient = new UnsupportedUsageAccount(AccountProviders.Claude);
            foreach (Tuple<object, IUsageAccount, int> card in new[] { Tuple.Create(first, codexClient, 1), Tuple.Create(second, claudeClient, 2) })
            {
                object state = Activator.CreateInstance(stateType);
                stateType.GetField("Client").SetValue(state, card.Item2); stateType.GetField("Number").SetValue(state, card.Item3);
                viewType.GetField("State").SetValue(card.Item1, state); viewType.GetField("Client").SetValue(card.Item1, card.Item2);
            }
            ProviderParity(window, dashboard, controller, first, second);
            dashboard.GetMethod("UpdateAccount", Private).Invoke(controller, new[] { second, snapshot });
            AccountSnapshot claudeSnapshot = snapshot;
            snapshot = new AccountSnapshot { IsAuthenticated = false, ProviderId = "codex" };
            dashboard.GetMethod("UpdateAccount", Private).Invoke(controller, new[] { first, snapshot });
            foreach (string prefix in new[] { "", "Compact" })
            {
                string codex = ((TextBlock)window.FindName(prefix + "Account1TitleText")).Text;
                string claude = ((TextBlock)window.FindName(prefix + "Account2TitleText")).Text;
                Require(codex.Contains("GPT/Codex") && codex.Contains("◎") && claude.Contains("Claude") && claude.Contains("✳") &&
                    claude.Contains("계정 2") && ((TextBlock)window.FindName(prefix + "Account2Identity")).Text.Contains("private@example.test"),
                    "Provider header replaced account identification or lost its distinct symbol/name.");
                Button switchButton = (Button)window.FindName(prefix + "Account2CodexLoginButton");
                Require(switchButton.Visibility == Visibility.Visible && (string)switchButton.Content == (prefix.Length == 0 ? "Claude Code로 전환" : "전환"),
                    "Claude lacks the same switch button as Codex.");
                Require(((TextBlock)window.FindName(prefix + "Account2SubscriptionValue")).Visibility == Visibility.Visible &&
                    ((TextBlock)window.FindName(prefix + "Account2SubscriptionValue")).Text.StartsWith("구독 갱신"),
                    "Claude subscription line is hidden or does not show the claude.ai date.");
                if (prefix.Length == 0)
                    Require(((Button)window.FindName("Account2LoginButton")).Visibility == Visibility.Visible, "Provider selection/reconnect inaccessible.");
                else
                {
                    // The widget (first-run default) offers '연결 ▾' only to an unconnected account; a connected header stays compact.
                    Button connected = (Button)window.FindName("CompactAccount2LoginButton"), unconnected = (Button)window.FindName("CompactAccount1LoginButton");
                    Require(connected.Visibility == Visibility.Collapsed && unconnected.Visibility == Visibility.Visible &&
                        (string)unconnected.Content == "연결 ▾" && ((TextBlock)window.FindName("CompactAccount1Identity")).Text == "오른쪽 위 '연결 ▾'을 눌러 계정을 등록하세요.",
                        "Widget mode hides the connection entry of an unconnected account or shows it on a connected one.");
                }
            }
            TextBlock pace = new TextBlock();
            DashboardController.SetPaceText(pace, 40.0, 62.4);
            Require(pace.Text == "권장 62% · -22%p 과속" && ((System.Windows.Media.SolidColorBrush)pace.Foreground).Color == System.Windows.Media.Color.FromRgb(0xFC, 0xD3, 0x4D) && pace.Visibility == Visibility.Visible,
                "An overspent limit does not show the recommended pace warning.");
            DashboardController.SetPaceText(pace, 62.4, 62.0);
            Require(pace.Text == "권장 62% · 여유" && ((System.Windows.Media.SolidColorBrush)pace.Foreground).Color == System.Windows.Media.Color.FromRgb(0x8D, 0xE0, 0xC4), "A limit on pace is reported as overspent.");
            dashboard.GetMethod("UpdateAccount", Private).Invoke(controller, new[] { second, new AccountSnapshot { ProviderId = "claude", IsAuthenticated = true, Email = "private@example.test",
                Primary = new RateWindow { Name = "5시간 한도", DurationMinutes = 300, RemainingPercent = 20, ResetsAt = DateTime.Now.AddMinutes(150) },
                Secondary = new RateWindow { Name = "주간 한도", DurationMinutes = 10080, RemainingPercent = 90, ResetsAt = DateTime.Now.AddMinutes(5040) }, UpdatedAt = Initial } });
            ProgressBar primaryPace = (ProgressBar)window.FindName("Account2PrimaryPaceBar"), secondaryPace = (ProgressBar)window.FindName("Account2SecondaryPaceBar");
            Require(Math.Abs(primaryPace.Value - 50.0) < 0.5 && Math.Abs(secondaryPace.Value - 50.0) < 0.5 &&
                ((ProgressBar)window.FindName("Account2PrimaryBar")).Value == 20.0 &&
                ((TextBlock)window.FindName("Account2PrimaryPace")).Text == "권장 50% · -30%p 과속" && ((TextBlock)window.FindName("Account2SecondaryPace")).Text == "권장 50% · 여유",
                "Expanded limit bars do not layer the recommended remaining amount under the real remaining amount.");
            primaryPace.Value = 0.0; ((TextBlock)window.FindName("Account2PrimaryPace")).Text = String.Empty;
            dashboard.GetMethod("UpdateAccountCountdown", Private).Invoke(controller, new[] { second });
            Require(Math.Abs(primaryPace.Value - 50.0) < 0.5 && ((TextBlock)window.FindName("Account2PrimaryPace")).Text == "권장 50% · -30%p 과속",
                "The recommended layer and its text stop following the cycle clock between account refreshes.");
            dashboard.GetMethod("UpdateAccount", Private).Invoke(controller, new[] { second, claudeSnapshot });
            Require(((TextBlock)window.FindName("CompactAccount2ResetValue")).Visibility == Visibility.Visible &&
                ((TextBlock)window.FindName("CompactAccount2ResetValue")).Text.StartsWith("초기화권 2개"), "Claude hides reset credits.");
            Require(((TextBlock)window.FindName("Account2ResetCreditsValue")).Text == "초기화권 2개 보유" &&
                ((TextBlock)window.FindName("Account2LifetimeValue")).Text == "30%" && ((TextBlock)window.FindName("Account2PeakValue")).Text == "20%" &&
                ((TextBlock)window.FindName("Account2CalendarTitle")).Text.EndsWith("%") && !((TextBlock)window.FindName("Account2CalendarTitle")).Text.Contains("토큰") &&
                ((TextBlock)window.FindName("Account2WeeklyUsageValue")).Text.EndsWith("%") &&
                ((TextBlock)window.FindName("Account2LongestTurnValue")).Text == "7일 Sonnet 62% · Opus 30%", "Claude extras are not filled with % data.");
            Require(((TextBlock)viewType.GetField("LifetimeLabel").GetValue(second)).Text.StartsWith("누적 %"), "Claude statistics still say tokens.");
            foreach (FrameworkElement extra in (FrameworkElement[])viewType.GetField("UsageExtras").GetValue(second))
                Require(extra.Visibility == Visibility.Visible, "Claude hides usage extras.");
            // A client that is neither the Codex nor the Claude implementation never enters switching.
            dashboard.GetMethod("ConfirmCodexLoginChange", Private).Invoke(controller, new[] { second });
            dashboard.GetMethod("BeginCodexLoginChange", Private).Invoke(controller, new[] { second });
            Require(!(bool)dashboard.GetField("_switchingAccount", Private).GetValue(controller), "An unsupported client entered switching.");
            Type layoutType = typeof(ProviderRegressionTests).Assembly.GetType("CodexUsageMeter.DashboardLayoutView", true);
            object layout = Activator.CreateInstance(layoutType, Private, null, new object[] { window }, null);
            Type settingsType = typeof(ProviderRegressionTests).Assembly.GetType("CodexUsageMeter.LayoutSettings", true);
            object settings = settingsType.GetMethod("Defaults", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, null);
            Array views = Array.CreateInstance(viewType, 2);
            views.SetValue(first, 0); views.SetValue(second, 1);
            foreach (double scale in new[] { 1.0, 2.0 })
            {
                layoutType.GetMethod("Apply", Private).Invoke(layout, new object[] { settings, views, scale });
                foreach (FrameworkElement extra in (FrameworkElement[])viewType.GetField("UsageExtras").GetValue(second))
                    Require(extra.Visibility == Visibility.Visible, "Layout hid Claude usage extras.");
                Require(((TextBlock)window.FindName("CompactAccount2ResetValue")).Visibility == Visibility.Visible &&
                    ((TextBlock)window.FindName("CompactAccount2SubscriptionValue")).Visibility == Visibility.Visible,
                    "Layout hid Claude reset credits or subscription.");
                Require(((TextBlock)window.FindName("CompactAccount1ResetValue")).Visibility == Visibility.Visible,
                    "Claude capability filtering also hid supported Codex content.");
            }
            // The layout editor's per-item toggles still apply to the Claude card.
            LayoutSettings hidden = LayoutSettings.Defaults();
            foreach (string item in new[] { "credits", "stats", "calendar" }) hidden.Expanded.Card("account2").SetItemVisible(item, false);
            hidden.Widget.Card("account2").SetItemVisible("credits", false);
            layoutType.GetMethod("Apply", Private).Invoke(layout, new object[] { hidden, views, 1.0 });
            foreach (FrameworkElement extra in (FrameworkElement[])viewType.GetField("UsageExtras").GetValue(second))
            {
                bool collapsed = false;
                for (FrameworkElement node = extra; node != null && !collapsed; node = System.Windows.Media.VisualTreeHelper.GetParent(node) as FrameworkElement ?? node.Parent as FrameworkElement)
                    collapsed = node.Visibility == Visibility.Collapsed;
                Require(collapsed, "Hidden Claude items stayed visible.");
            }
            Require(((TextBlock)window.FindName("CompactAccount2ResetValue")).Visibility == Visibility.Collapsed &&
                ((TextBlock)window.FindName("CompactAccount1ResetValue")).Visibility == Visibility.Visible, "Compact Claude credits toggle failed.");
            window.Close();
        }

        // Codex and Claude cards with the same (missing) data show the same elements, states and texts;
        // only the provider name/symbol and the app named on the switch button differ.
        private static void ProviderParity(Window window, Type dashboard, object controller, object codex, object claude)
        {
            MethodInfo update = dashboard.GetMethod("UpdateAccount", Private);
            Func<string, AccountSnapshot> missing = provider => new AccountSnapshot { ProviderId = provider, IsAuthenticated = true,
                Email = "same@example.test", PlanType = "pro", UpdatedAt = Initial,
                Primary = new RateWindow { Name = "5시간 한도", DurationMinutes = 300, RemainingPercent = 75 },
                Secondary = new RateWindow { Name = "주간 한도", DurationMinutes = 10080, RemainingPercent = 60 },
                ResetCredits = new List<ResetCreditInfo>(), DailyUsage = new List<DailyUsageBucket>(),
                Subscription = AccountSubscription.Unavailable("구독 정보를 받지 못했습니다.", DateTime.UtcNow),
                UsageUnit = provider == "claude" ? UsageHistoryStats.WeeklyPercentUnit : null };
            update.Invoke(controller, new object[] { codex, missing("codex") });
            update.Invoke(controller, new object[] { claude, missing("claude") });
            Type viewType = codex.GetType();
            int compared = 0;
            foreach (FieldInfo field in viewType.GetFields().Where(f => typeof(FrameworkElement).IsAssignableFrom(f.FieldType)))
            {
                FrameworkElement left = (FrameworkElement)field.GetValue(codex), right = (FrameworkElement)field.GetValue(claude);
                if (left == null || right == null) continue;
                compared++;
                Require(left.Visibility == right.Visibility && left.IsEnabled == right.IsEnabled, "Codex and Claude differ in " + field.Name + ".");
            }
            foreach (string name in new[] { "HistoryButton", "LoginButton", "CodexLoginButton", "LogoutButton", "SubscriptionValue", "Identity" })
            {
                FrameworkElement left = (FrameworkElement)window.FindName("Account1" + name), right = (FrameworkElement)window.FindName("Account2" + name);
                Require(left.Visibility == Visibility.Visible && right.Visibility == Visibility.Visible, "Card element is not shown for both providers: " + name);
            }
            foreach (string name in new[] { "HistoryButton", "CodexLoginButton", "SubscriptionValue", "ResetValue", "Identity" })
            {
                FrameworkElement left = (FrameworkElement)window.FindName("CompactAccount1" + name), right = (FrameworkElement)window.FindName("CompactAccount2" + name);
                Require(left.Visibility == Visibility.Visible && right.Visibility == Visibility.Visible, "Compact element is not shown for both providers: " + name);
            }
            Func<string, string> text = name => {
                object element = window.FindName(name);
                return element is TextBlock ? ((TextBlock)element).Text : Convert.ToString(((ContentControl)element).Content);
            };
            foreach (string name in new[] { "ResetCreditsValue", "SubscriptionValue", "LoginButton", "LogoutButton", "HistoryButton" })
                Require(text("Account1" + name) == text("Account2" + name), "Codex and Claude show different text in " + name + ": " + text("Account1" + name) + " / " + text("Account2" + name));
            foreach (string name in new[] { "ResetValue", "SubscriptionValue", "CodexLoginButton", "HistoryButton" })
                Require(text("CompactAccount1" + name) == text("CompactAccount2" + name), "Compact Codex and Claude differ in " + name + ".");
            Require(text("Account2ResetCreditsValue") == "초기화권 정보 없음" && text("Account2SubscriptionValue") == DashboardController.SubscriptionChipText &&
                ((TextBlock)window.FindName("Account2SubscriptionValue")).ToolTip.ToString().EndsWith("클릭하여 크롬 열기 · 탬퍼몽키 연결 스크립트 최초 1회 설치") &&
                ((TextBlock)window.FindName("Account1SubscriptionValue")).ToolTip.ToString() == ((TextBlock)window.FindName("Account2SubscriptionValue")).ToolTip.ToString(),
                "Missing Claude data does not use the Codex missing-data texts and Chrome guidance.");
            Require(compared > 20 && text("Account1CodexLoginButton") == "Codex로 전환" && text("Account2CodexLoginButton") == "Claude Code로 전환" &&
                text("CompactAccount2CodexLoginButton") == "전환", "Switch buttons are not the same apart from the app name.");
            dashboard.GetField("_activeCodexAccountNumber", Private).SetValue(controller, 1);
            dashboard.GetField("_activeClaudeAccountNumber", Private).SetValue(controller, 2);
            MethodInfo button = dashboard.GetMethod("UpdateCodexLoginButton", Private);
            button.Invoke(controller, new object[] { codex, true }); button.Invoke(controller, new object[] { claude, true });
            Require(text("Account1CodexLoginButton") == "Codex 다시 연결" && text("Account2CodexLoginButton") == "Claude Code 다시 연결" &&
                text("CompactAccount1CodexLoginButton") == "재연결" && text("CompactAccount2CodexLoginButton") == "재연결" &&
                text("Account1Identity").StartsWith("현재 Codex · ") && text("Account2Identity").StartsWith("현재 Claude Code · "),
                "The current-account state differs between Codex and Claude.");
            button.Invoke(controller, new object[] { claude, false });
            Require(!((Button)window.FindName("Account2CodexLoginButton")).IsEnabled && !((Button)window.FindName("CompactAccount2CodexLoginButton")).IsEnabled,
                "Claude's switch button ignores the disabled state.");
            dashboard.GetField("_activeCodexAccountNumber", Private).SetValue(controller, null);
            dashboard.GetField("_activeClaudeAccountNumber", Private).SetValue(controller, null);
        }

        // cedar_ember fixtures; the grant item shape follows third-party docs (resets_left, starts_at, ends_at, paused, label).
        private static void ClaudeResetCredits()
        {
            DateTime now = new DateTime(2030, 1, 2, 3, 0, 0, DateTimeKind.Utc);
            Func<string, Dictionary<string, object>> usage = block => Object("{\"five_hour\":{\"utilization\":5},\"cedar_ember\":" + block + "}");
            string good = "{\"label\":\"Full reset\",\"resets_left\":2,\"starts_at\":\"2030-01-01T00:00:00Z\",\"ends_at\":\"2030-01-05T16:00:00+00:00\",\"paused\":false}";
            string soon = "{\"resets_left\":1,\"ends_at\":\"2030-01-04T00:00:00Z\"}";
            AccountSnapshot snapshot = new AccountSnapshot();
            ClaudeUsageAccount.ApplyResetCredits(snapshot, usage("{\"eligible\":true,\"grants\":[" + good + "," + soon + "," +
                "{\"resets_left\":1,\"paused\":true},{\"resets_left\":1,\"ends_at\":\"2030-01-01T00:00:00Z\"}," +
                "{\"resets_left\":1,\"starts_at\":\"2030-01-03T00:00:00Z\"},{\"resets_left\":\"many\"},{\"resets_left\":1,\"ends_at\":\"next tuesday\"}," +
                "{\"resets_left\":0},{\"resets_left\":1,\"paused\":\"no\"}]}"), now);
            DateTime nearest = snapshot.ResetCredits.Where(c => c.ExpiresAt.HasValue).Min(c => c.ExpiresAt.Value);
            Require(snapshot.ResetCreditCount == 3 && snapshot.ResetCredits.Count == 3 && snapshot.ResetCreditsNote == null &&
                snapshot.ResetCredits.All(c => c.ExpiresAt.Value.Kind == DateTimeKind.Local) &&
                nearest.ToUniversalTime() == new DateTime(2030, 1, 4, 0, 0, 0, DateTimeKind.Utc) &&
                nearest == new DateTime(2030, 1, 4, 0, 0, 0, DateTimeKind.Utc).ToLocalTime(),
                "Started, unpaused, unexpired grants were not counted or their expiry is not local.");
            Require(snapshot.ResetCredits.Count(c => c.Title == "Full reset") == 2, "Grant label was lost.");
            ClaudeUsageAccount.ApplyResetCredits(snapshot, usage("{\"eligible\":false,\"ineligible_reason\":\"surface\",\"grants\":[" + good + "]}"), now);
            Require(snapshot.ResetCreditCount == 2 && snapshot.ResetCreditsNote == "초기화권은 claude.ai의 설정 → 사용량에서 사용합니다.",
                "A surface-ineligible inventory was zeroed or lacks the claude.ai note.");
            // The live-verified shape of an account without grants.
            ClaudeUsageAccount.ApplyResetCredits(snapshot, usage("{\"at_limit\":false,\"cooldown_until\":null,\"eligible\":false,\"event_props\":{}," +
                "\"exhausted\":false,\"grants\":[],\"ineligible_reason\":\"surface\",\"next_grant_id\":null,\"weekly_resets_at\":null}"), now);
            Require(snapshot.ResetCreditCount == 0 && snapshot.ResetCredits.Count == 0 && snapshot.ResetCreditsNote.Contains("설정 → 사용량"),
                "An empty inventory was not shown as no resets with the claude.ai note.");
            ClaudeUsageAccount.ApplyResetCredits(snapshot, usage("{\"eligible\":false,\"ineligible_reason\":\"region\",\"grants\":[]}"), now);
            Require(snapshot.ResetCreditCount == 0 && snapshot.ResetCreditsNote.Contains("(region)"), "Another ineligibility reason was hidden.");
            foreach (string unknown in new[] { "{}", "{\"cedar_ember\":null}", "{\"cedar_ember\":{\"eligible\":true}}", "{\"cedar_ember\":{\"grants\":{}}}",
                "{\"cedar_ember\":\"x\"}", "{\"cedar_ember\":{\"grants\":[{\"resets_left\":51}]}}" })
            {
                ClaudeUsageAccount.ApplyResetCredits(snapshot, Object(unknown), now);
                Require(!snapshot.ResetCreditCount.HasValue && snapshot.ResetCredits.Count == 0 && snapshot.ResetCreditsNote == null,
                    "An absent or unreadable inventory became a count: " + unknown);
            }
        }

        private static void WeeklyPercentStats()
        {
            DateTime day = DateTime.Today.AddDays(-3);
            DateTime resetOne = day.AddDays(1).AddHours(12).ToUniversalTime(), resetTwo = resetOne.AddDays(7);
            Func<double, int, DateTime, UsageHistorySample> sample = (remaining, hour, reset) => new UsageHistorySample {
                FirstUtc = day.AddHours(hour).ToUniversalTime(), LastUtc = day.AddHours(hour).ToUniversalTime(),
                Secondary = new UsageHistoryQuota { RemainingPercent = remaining, DurationMinutes = 10080, ResetsAtUtc = reset } };
            List<UsageHistorySample> samples = new List<UsageHistorySample> {
                sample(80, 1, resetOne), sample(75, 2, resetOne), sample(70, 3, resetOne), // day 0: +10 (first reading is a baseline)
                sample(65, 25, resetOne), sample(95, 26, resetOne), sample(90, 27, resetOne), // day 1: +5, redeemed reset, +5
                sample(96, 37, resetTwo), // day 1 after the weekly reset: 4 used in the new window
                new UsageHistorySample { FirstUtc = day.AddHours(38).ToUniversalTime(), LastUtc = day.AddHours(38).ToUniversalTime(),
                    Primary = new UsageHistoryQuota { RemainingPercent = 10, DurationMinutes = 300 } },
                sample(90, 73, resetTwo) }; // day 3 (today): +6; day 2 has no record
            SortedDictionary<DateTime, double> days = UsageHistoryStats.WeeklyPercentByDay(samples);
            Require(days.Count == 3 && days[day] == 10 && days[day.AddDays(1)] == 14 && days[day.AddDays(3)] == 6, "Daily weekly-limit % derivation changed.");
            AccountSnapshot snapshot = new AccountSnapshot();
            UsageHistoryStats.ApplyWeeklyPercent(snapshot, samples, DateTime.Today);
            Require(snapshot.UsageUnit == UsageHistoryStats.WeeklyPercentUnit && snapshot.Usage.LifetimePercent == 30 && snapshot.Usage.PeakDailyPercent == 14 &&
                snapshot.Usage.CurrentStreakDays == 1 && snapshot.Usage.LongestStreakDays == 2 && snapshot.Usage.RecordedSince == day &&
                snapshot.DailyUsage.Count == 3 && snapshot.DailyUsage.All(b => b.Tokens == 0), "Weekly % summary changed.");
            AccountSnapshot empty = new AccountSnapshot();
            UsageHistoryStats.ApplyWeeklyPercent(empty, new UsageHistorySample[0], DateTime.Today);
            Require(empty.Usage == null && empty.DailyUsage.Count == 0, "No history invented statistics.");
            List<ModelUsageShare> shares = ClaudeUsageAccount.ParseModelShares(Object("{\"seven_day_breakdown\":{\"rows\":[{\"display_name\":\"Opus\",\"percent\":30}," +
                "{\"display_name\":\"Sonnet\",\"percent\":62.5},{\"display_name\":\"\",\"percent\":5},{\"display_name\":\"Bad\",\"percent\":\"7\"}]}}"));
            Require(shares.Count == 2 && shares[0].Name == "Sonnet" && shares[0].Percent == 62.5 && ClaudeUsageAccount.ParseModelShares(Object("{}")).Count == 0,
                "Model share parsing changed.");
        }

        private static void RefreshRetry(string root)
        {
            string profile = Path.Combine(root, "refresh-retry-" + Guid.NewGuid().ToString("N"));
            string otherProfile = Path.Combine(root, "refresh-retry-other-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            Directory.CreateDirectory(otherProfile);
            foreach (AccountProvider provider in AccountProviders.Registered)
                File.WriteAllText(Path.Combine(profile, provider.CredentialFile), "retained-fixture-" + provider.Id);
            File.WriteAllText(Path.Combine(otherProfile, AccountProviders.Codex.CredentialFile), "retained-other-codex-fixture");

            AccountSnapshot success = ParseCodexQuota(@"{""rateLimits"":{""primary"":{""usedPercent"":25,""windowDurationMins"":300}}}");
            AccountSnapshot quotaUnavailable = ParseCodexQuota(@"{""rateLimits"":{}}");
            AccountSnapshot network = new AccountSnapshot { ProviderId = "codex", ErrorKind = AccountErrorKind.Network, Error = "offline" };
            TaskCompletionSource<int> delay = new TaskCompletionSource<int>();
            TaskCompletionSource<int> otherDelay = new TaskCompletionSource<int>();
            int delays = 0, otherDelays = 0;
            RefreshAccount recovering = new RefreshAccount(AccountProviders.Codex, profile,
                call => Task.FromResult(call == 1 ? quotaUnavailable : success));
            Task<AccountSnapshot> pending = AccountProviders.RefreshSafelyAsync(recovering, milliseconds => {
                Require(milliseconds == 5000, "Refresh recovery did not wait five seconds.");
                delays++; return delay.Task;
            });
            Require(!pending.IsCompleted && recovering.RefreshCalls == 1 && delays == 1, "Retry did not wait before the second read.");
            AccountSnapshot otherQuotaUnavailable = ParseCodexQuota(@"{}");
            otherQuotaUnavailable.Email = "other@example.test";
            RefreshAccount other = new RefreshAccount(AccountProviders.Codex, otherProfile, call => Task.FromResult(otherQuotaUnavailable));
            Task<AccountSnapshot> otherPending = AccountProviders.RefreshSafelyAsync(other, milliseconds => {
                Require(milliseconds == 5000, "Second account recovery did not wait five seconds.");
                otherDelays++; return otherDelay.Task;
            });
            Require(!otherPending.IsCompleted && other.RefreshCalls == 1 && otherDelays == 1, "Second account did not have its own retry delay.");
            RefreshAccount healthy = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(success));
            Require(System.Object.ReferenceEquals(RefreshForTest(healthy, 1), success), "Healthy account changed while another account waited.");
            delay.SetResult(0);
            Require(System.Object.ReferenceEquals(pending.GetAwaiter().GetResult(), success) && recovering.RefreshCalls == 2 &&
                delays == 1 && recovering.LoginCalls == 0 && recovering.LogoutCalls == 0, "Delayed recovery did not return the second snapshot.");
            Require(!otherPending.IsCompleted && other.RefreshCalls == 1, "One account's completion released another account's retry.");
            otherDelay.SetResult(0);
            Require(System.Object.ReferenceEquals(otherPending.GetAwaiter().GetResult(), otherQuotaUnavailable) && other.RefreshCalls == 2 &&
                otherDelays == 1 && other.LoginCalls == 0 && other.LogoutCalls == 0, "Second account did not stop after its own single retry.");

            foreach (string json in new[] {
                @"{""rateLimits"":{""primary"":{""usedPercent"":0,""windowDurationMins"":300}}}",
                @"{""rateLimits"":{""primary"":{""usedPercent"":100,""windowDurationMins"":300}}}",
                @"{""rateLimits"":{""secondary"":{""usedPercent"":0,""windowDurationMins"":10080}}}",
                @"{""rateLimits"":{""secondary"":{""usedPercent"":100,""windowDurationMins"":10080}}}",
                @"{""rateLimits"":{""primary"":{""usedPercent"":0,""windowDurationMins"":10080}}}",
                @"{""rateLimits"":{""primary"":{""usedPercent"":100,""windowDurationMins"":10080}}}",
                @"{""rateLimits"":{""primary"":{""usedPercent"":25,""windowDurationMins"":300},""secondary"":{""usedPercent"":75,""windowDurationMins"":10080}}}",
                @"{""rateLimits"":{""primary"":{""usedPercent"":75,""windowDurationMins"":10080},""secondary"":{""usedPercent"":25,""windowDurationMins"":300}}}",
                @"{""rateLimits"":{""primary"":{},""secondary"":{""usedPercent"":0}}}",
                @"{""rateLimits"":{""primary"":{""usedPercent"":100},""secondary"":{""usedPercent"":""invalid""}}}",
                @"{""rateLimitsByLimitId"":{""codex"":{""primary"":{""usedPercent"":0}}}}",
                @"{""rateLimitsByLimitId"":{""codex"":{""secondary"":{""usedPercent"":100,""windowDurationMins"":10080}}},""rateLimits"":{""limitId"":""other""}}"
            })
            {
                AccountSnapshot parsed = ParseCodexQuota(json);
                Require((parsed.Primary != null || parsed.Secondary != null) && parsed.ErrorKind == AccountErrorKind.None &&
                    String.IsNullOrEmpty(parsed.Error), "Valid quota was classified as unavailable: " + json);
                RefreshAccount account = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(parsed));
                Require(System.Object.ReferenceEquals(RefreshForTest(account, 1), parsed), "Valid quota was replaced or retried.");
                parsed.UsageError = "optional usage unavailable";
                Require(System.Object.ReferenceEquals(RefreshForTest(account, 1), parsed), "Optional usage error retried valid quota.");
            }

            foreach (string json in new[] {
                @"{}", @"{""rateLimits"":null}", @"{""rateLimits"":{}}",
                @"{""rateLimits"":{""primary"":null,""secondary"":null}}",
                @"{""rateLimitsByLimitId"":{""codex"":{}}}",
                @"{""rateLimits"":{""limitId"":""other"",""primary"":{""usedPercent"":25}}}",
                @"{""rateLimits"":{""primary"":{},""secondary"":{""usedPercent"":""invalid""}}}"
            })
            {
                AccountSnapshot parsed = ParseCodexQuota(json);
                Require(parsed.Primary == null && parsed.Secondary == null && parsed.ErrorKind == AccountErrorKind.QuotaUnavailable &&
                    !String.IsNullOrWhiteSpace(parsed.Error), "Parsed empty quota lacked its explicit outcome: " + json);
                RefreshAccount account = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(call == 1 ? parsed : success));
                Require(System.Object.ReferenceEquals(RefreshForTest(account, 2), success), "Parsed empty quota did not recover.");
                RefreshAccount repeated = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(parsed));
                foreach (string invocation in new[] { "startup", "poll", "manual refresh" })
                    Require(System.Object.ReferenceEquals(RefreshForTest(repeated, 2), parsed),
                        "Quota retry allowance was not bounded/reset for " + invocation + ".");
                parsed.RetryAfterUtc = Initial.AddMinutes(2);
                Require(System.Object.ReferenceEquals(RefreshForTest(repeated, 1), parsed), "Quota recovery ignored server backoff.");
            }

            foreach (AccountSnapshot failed in new[] {
                network,
                quotaUnavailable,
                new AccountSnapshot { ProviderId = "codex", IsAuthenticated = true, ErrorKind = AccountErrorKind.Timeout, Error = "timeout" },
                new AccountSnapshot { ProviderId = "codex" }
            })
            {
                RefreshAccount account = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(call == 1 ? failed : success));
                Require(System.Object.ReferenceEquals(RefreshForTest(account, 2), success), "Transient or empty retained Codex account did not recover.");
                RefreshAccount unconnected = new RefreshAccount(AccountProviders.Codex, Path.Combine(profile, "unconnected"),
                    call => Task.FromResult(new AccountSnapshot { ProviderId = "codex", ErrorKind = failed.ErrorKind, Error = failed.Error }));
                RefreshForTest(unconnected, 1);
                AccountSnapshot claudeFailure = new AccountSnapshot { ProviderId = "claude", IsAuthenticated = failed.IsAuthenticated,
                    ErrorKind = failed.ErrorKind, Error = failed.Error };
                RefreshAccount claude = new RefreshAccount(AccountProviders.Claude, profile, call => Task.FromResult(claudeFailure));
                Require(System.Object.ReferenceEquals(RefreshForTest(claude, 1), claudeFailure), "Claude refresh was repeated or replaced.");
            }
            AccountSnapshot last = new AccountSnapshot { ProviderId = "codex", ErrorKind = AccountErrorKind.Timeout, Error = "last failure" };
            RefreshAccount persistent = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(call % 2 == 1 ? network : last));
            Require(System.Object.ReferenceEquals(RefreshForTest(persistent, 2), last), "Retry did not return the final failure.");
            Require(System.Object.ReferenceEquals(RefreshForTest(persistent, 2), last), "Retry allowance did not reset for the next refresh.");
            RefreshAccount empty = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(new AccountSnapshot { ProviderId = "codex" }));
            RefreshForTest(empty, 2);
            AccountSnapshot optionalUsage = ParseCodexQuota(@"{""rateLimits"":{""secondary"":{""usedPercent"":100,""windowDurationMins"":10080}}}");
            optionalUsage.UsageError = "optional usage unavailable";
            RefreshAccount usageOnly = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(optionalUsage));
            RefreshForTest(usageOnly, 1);
            RefreshAccount backoff = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(
                new AccountSnapshot { ProviderId = "codex", ErrorKind = AccountErrorKind.Network, Error = "offline", RetryAfterUtc = Initial.AddMinutes(2) }));
            RefreshForTest(backoff, 1);

            foreach (AccountErrorKind kind in new[] { AccountErrorKind.InstallNeeded, AccountErrorKind.LoginRequired,
                AccountErrorKind.UnsupportedAuthentication, AccountErrorKind.ScopeDenied, AccountErrorKind.RateLimited,
                AccountErrorKind.Canceled, AccountErrorKind.IdentityUnavailable, AccountErrorKind.IdentityMismatch,
                AccountErrorKind.RenewalBlocked, AccountErrorKind.Storage, AccountErrorKind.InvalidResponse, AccountErrorKind.UnknownProvider })
            {
                AccountSnapshot blocked = new AccountSnapshot { ProviderId = "codex", IsAuthenticated = true, ErrorKind = kind, Error = "connection timed out" };
                RefreshAccount account = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(blocked));
                Require(System.Object.ReferenceEquals(RefreshForTest(account, 1), blocked), "Permanent snapshot was replaced or retried: " + kind);
                RefreshAccount throwing = new RefreshAccount(AccountProviders.Codex, profile, call => { throw new AccountProviderException(kind, "blocked"); });
                Require(RefreshForTest(throwing, 1).ErrorKind == kind, "Permanent exception classification changed: " + kind);
            }
            foreach (string message in new[] { "account/read 응답 시간이 초과되었습니다.", "Codex app-server 연결이 종료되었습니다.",
                "error sending request for url (https://example.test/usage)", "HTTP 503 Service Unavailable",
                "계정 연결이 필요합니다.", "authentication required: request timed out",
                "401 Unauthorized: connection reset", "403 Forbidden: temporarily unavailable", "scope denied: timeout",
                "429 Too Many Requests: service unavailable", "rate limit exceeded: timeout", "token expired: timeout",
                "request canceled: timed out", "credential file unavailable: timeout", "identity mismatch: network error",
                "저장 실패: 응답 시간이 초과되었습니다.", "알 수 없는 오류", "Codex 요청이 실패했습니다." })
            {
                AccountSnapshot blocked = new AccountSnapshot { ProviderId = "codex", IsAuthenticated = true, Error = message };
                RefreshAccount account = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(blocked));
                Require(System.Object.ReferenceEquals(RefreshForTest(account, 1), blocked), "Untyped RPC failure was retried: " + message);
            }

            foreach (Exception error in new Exception[] { new TimeoutException("secret"),
                new AccountProviderException(AccountErrorKind.Network, "offline"), new AccountProviderException(AccountErrorKind.Timeout, "timeout") })
            {
                RefreshAccount account = new RefreshAccount(AccountProviders.Codex, profile, call => {
                    if (call == 1) throw error;
                    return Task.FromResult(success);
                });
                Require(System.Object.ReferenceEquals(RefreshForTest(account, 2), success), "Thrown transient failure did not recover: " + error.GetType().Name);
                TaskCompletionSource<AccountSnapshot> fault = new TaskCompletionSource<AccountSnapshot>(); fault.SetException(error);
                RefreshAccount faulted = new RefreshAccount(AccountProviders.Codex, profile, call => call == 1 ? fault.Task : Task.FromResult(success));
                Require(System.Object.ReferenceEquals(RefreshForTest(faulted, 2), success), "Faulted transient task did not recover.");
                RefreshAccount repeated = new RefreshAccount(AccountProviders.Codex, profile, call => { throw error; });
                Require(RefreshForTest(repeated, 2).Error != null, "Persistent thrown failure was lost.");
                RefreshAccount unconnected = new RefreshAccount(AccountProviders.Codex, Path.Combine(profile, "unconnected"), call => { throw error; });
                RefreshForTest(unconnected, 1);
                RefreshAccount claude = new RefreshAccount(AccountProviders.Claude, profile, call => { throw error; });
                RefreshForTest(claude, 1);
            }
            foreach (Exception error in new Exception[] { new OperationCanceledException("secret"), new TaskCanceledException("secret"),
                new IOException("secret connection reset"), new UnauthorizedAccessException("secret"), new FileNotFoundException("secret"),
                new DirectoryNotFoundException("secret"), new InvalidOperationException("secret"), new ObjectDisposedException("secret"),
                new RpcException("connection reset by peer"), new RpcException("authentication required: timeout"), new Exception("secret") })
            {
                RefreshAccount account = new RefreshAccount(AccountProviders.Codex, profile, call => { throw error; });
                AccountSnapshot failed = RefreshForTest(account, 1);
                Require(!String.IsNullOrWhiteSpace(failed.Error) && !failed.Error.Contains("secret"), "Thrown error was not safely reported.");
                if (error is OperationCanceledException || error is ObjectDisposedException)
                    Require(failed.ErrorKind == AccountErrorKind.Canceled, "Cancellation was reported as a network failure.");
                if (error is IOException || error is UnauthorizedAccessException)
                    Require(failed.ErrorKind == AccountErrorKind.Storage, "Storage error was reported as a network failure.");
            }
            Require(CodexRpcClient.RefreshErrorKind(new IOException("pipe closed")) == AccountErrorKind.Network &&
                CodexRpcClient.RefreshErrorKind(new TimeoutException("request expired")) == AccountErrorKind.Timeout,
                "Codex transport failures lost their type before friendly formatting.");
            foreach (Exception error in new Exception[] { new RpcException("connection reset by peer"), new RpcException("authentication required"),
                new FileNotFoundException(), new DirectoryNotFoundException(), new PathTooLongException(), new InvalidDataException(),
                new UnauthorizedAccessException(), new OperationCanceledException(), new ObjectDisposedException("fixture"), new Exception("unknown") })
            {
                Require(CodexRpcClient.RefreshErrorKind(error) == AccountErrorKind.None, "Codex classified a permanent/unknown error as transient.");
                AccountSnapshot blocked = new AccountSnapshot { ProviderId = "codex", IsAuthenticated = true,
                    ErrorKind = CodexRpcClient.RefreshErrorKind(error), Error = error.Message };
                RefreshAccount account = new RefreshAccount(AccountProviders.Codex, profile, call => Task.FromResult(blocked));
                Require(System.Object.ReferenceEquals(RefreshForTest(account, 1), blocked), "Codex error without quota outcome was retried.");
            }
            foreach (AccountProvider provider in AccountProviders.Registered)
                Require(File.ReadAllText(Path.Combine(profile, provider.CredentialFile)) == "retained-fixture-" + provider.Id, "Retry changed retained credentials.");
            Require(Directory.GetFiles(profile).Length == AccountProviders.Registered.Length && Directory.GetDirectories(profile).Length == 0,
                "Retry created credential/profile artifacts.");
            Require(File.ReadAllText(Path.Combine(otherProfile, AccountProviders.Codex.CredentialFile)) == "retained-other-codex-fixture" &&
                Directory.GetFiles(otherProfile).Length == 1 && Directory.GetDirectories(otherProfile).Length == 0,
                "Concurrent retry changed the other account's credentials/profile.");
        }

        private static AccountSnapshot ParseCodexQuota(string json)
        {
            AccountSnapshot snapshot = new AccountSnapshot { ProviderId = "codex", IsAuthenticated = true,
                Email = "fixture@example.test", ResetCredits = new List<ResetCreditInfo>() };
            // The parser uses no process/client state; exercise it without launching Codex or accessing real credentials.
            typeof(CodexRpcClient).GetMethod("ParseRateLimits", Private).Invoke(
                FormatterServices.GetUninitializedObject(typeof(CodexRpcClient)), new object[] { Object(json), snapshot });
            return snapshot;
        }

        private static AccountSnapshot RefreshForTest(RefreshAccount account, int expectedCalls)
        {
            int before = account.RefreshCalls, delays = 0;
            AccountSnapshot result = AccountProviders.RefreshSafelyAsync(account, milliseconds => {
                Require(milliseconds == 5000, "Refresh recovery did not wait five seconds.");
                delays++; return Task.FromResult(0);
            }).GetAwaiter().GetResult();
            Require(account.RefreshCalls - before == expectedCalls && delays == expectedCalls - 1,
                "Unexpected refresh/delay count for " + account.Provider.Id + ".");
            Require(account.LoginCalls == 0 && account.LogoutCalls == 0, "Refresh invoked login/logout.");
            return result;
        }

        private sealed class RefreshAccount : IUsageAccount
        {
            private readonly Func<int, Task<AccountSnapshot>> _refresh;
            internal int RefreshCalls, LoginCalls, LogoutCalls;
            internal RefreshAccount(AccountProvider provider, string profile, Func<int, Task<AccountSnapshot>> refresh)
            { Provider = provider; ProfileRoot = profile; _refresh = refresh; }
            public AccountProvider Provider { get; private set; }
            public string ProfileRoot { get; private set; }
            public event EventHandler AccountChanged { add { } remove { } }
            public Task<AccountSnapshot> RefreshAsync() { return _refresh(++RefreshCalls); }
            public Task<AccountLoginPrompt> StartLoginAsync() { LoginCalls++; throw new InvalidOperationException("Unexpected login."); }
            public Task LogoutAsync() { LogoutCalls++; throw new InvalidOperationException("Unexpected logout."); }
            public void Dispose() { }
        }

        private static string Millis(DateTime utc)
        { return (utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds.ToString(CultureInfo.InvariantCulture); }

        private static string Millis(string utc)
        { return Millis(DateTime.Parse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)); }

        // One route of Mixdog's usage cache; a null five leaves the 5-hour window out.
        private static string MixdogRoute(string account, DateTime at, double? five, string fiveReset, double week, string weekReset)
        {
            string fiveWindow = five.HasValue ? "{\"label\":\"5H\",\"usedPct\":" + five.Value.ToString(CultureInfo.InvariantCulture) +
                (fiveReset == null ? "" : ",\"resetAt\":" + Millis(fiveReset)) + "}," : "";
            return "\"anthropic-oauth\\u0002" + account + "\":{\"provider\":\"anthropic-oauth\",\"accountId\":\"" + account + "\",\"cachedAt\":" +
                Millis(at) + ",\"quotaWindows\":[" + fiveWindow + "{\"label\":\"7D\",\"usedPct\":" + week.ToString(CultureInfo.InvariantCulture) +
                ",\"resetAt\":" + Millis(weekReset) + "}]}";
        }

        private static void WriteMixdog(string path, params string[] routes)
        { File.WriteAllText(path, "{\"routes\":{" + String.Join(",", routes) + "}}"); }

        private sealed class Fixture
        {
            internal readonly string Root;
            internal string CredentialPath { get { return Path.Combine(Root, ".credentials.json"); } }
            internal DateTime Now = Initial;
            internal string Account = AccountA, Profile, Usage;
            internal int Status = 200;
            internal string RetryAfter = "120";
            internal Action OnUsage;
            internal readonly List<ClaudeRequest> Requests = new List<ClaudeRequest>();
            internal Fixture(string root) { Root = Path.GetFullPath(root); Directory.CreateDirectory(Root); }
            internal void Save(string token, DateTime expires, string refresh = "fixture-refresh", string plan = "pro", string[] scopes = null)
            {
                File.WriteAllText(CredentialPath, new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                    { "fixture-preserved", "keep" }, { "claudeAiOauth", new Dictionary<string, object> {
                        { "accessToken", token }, { "refreshToken", refresh }, { "subscriptionType", plan },
                        { "expiresAt", (expires - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds },
                        { "scopes", scopes ?? new[] { "user:profile", "user:inference" } } } } }));
            }
            internal ClaudeUsageAccount Create(Func<ClaudeRequest, CancellationToken, Task<ClaudeResponse>> transport = null, string mixdogCache = null)
            {
                return new ClaudeUsageAccount(Root, transport ?? Send, () => Now, mixdogCache);
            }
            private Task<ClaudeResponse> Send(ClaudeRequest request, CancellationToken cancellation)
            {
                Requests.Add(request);
                if (Status != 200) return Task.FromResult(new ClaudeResponse { Status = Status, Body = "server-secret", RetryAfter = RetryAfter });
                string body;
                if (request.Url == ClaudeUsageAccount.ProfileEndpoint)
                    body = Profile ?? "{\"account\":{\"uuid\":\"" + Account + "\",\"email\":\"private@example.test\"},\"organization\":{\"uuid\":\"" + Organization + "\"}}";
                else if (request.Url == ClaudeUsageAccount.UsageEndpoint)
                {
                    if (OnUsage != null) OnUsage();
                    body = Usage ?? "{\"five_hour\":{\"utilization\":25,\"resets_at\":\"2030-01-02T16:00:00Z\"},\"seven_day\":{\"utilization\":40,\"resets_at\":\"2030-01-09T12:00:00Z\"}}";
                }
                else if (request.Url == ClaudeUsageAccount.TokenEndpoint)
                    body = "{\"access_token\":\"renewed-access\",\"refresh_token\":\"renewed-refresh\",\"expires_in\":3600,\"token_type\":\"Bearer\"}";
                else throw new Exception("Unexpected endpoint.");
                return Task.FromResult(new ClaudeResponse { Status = 200, Body = body });
            }
        }

        private sealed class NeverDesktop : ICodexDesktopLifecycle
        {
            internal int Calls;
            public bool TryStop(TimeSpan timeout, out string error) { Calls++; error = "Forbidden"; return false; }
            public bool TryStart(TimeSpan timeout, out string error) { Calls++; error = "Forbidden"; return false; }
        }

        private sealed class FailingAccount : IUsageAccount
        {
            public AccountProvider Provider { get { return AccountProviders.Codex; } }
            public string ProfileRoot { get { return "unused"; } }
            public event EventHandler AccountChanged { add { } remove { } }
            public Task<AccountSnapshot> RefreshAsync() { throw new Exception("secret"); }
            public Task<AccountLoginPrompt> StartLoginAsync() { throw new NotSupportedException(); }
            public Task LogoutAsync() { throw new NotSupportedException(); }
            public void Dispose() { }
        }

        private static Dictionary<string, object> Object(string json)
        { return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json); }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        // Plays the browser returning to the meter's loopback address.
        private static int Callback(string url)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Proxy = null; request.Timeout = 15000;
            try { using (HttpWebResponse response = (HttpWebResponse)request.GetResponse()) return (int)response.StatusCode; }
            catch (WebException error)
            {
                HttpWebResponse response = error.Response as HttpWebResponse;
                if (response == null) throw;
                using (response) return (int)response.StatusCode;
            }
        }
    }

#if PROVIDER_CORE_TEST
    // Focused runner: Codex billing is an inert boundary; no dashboard/global profile is constructed.
    // Production builds do not define PROVIDER_CORE_TEST and use the real billing implementation.
    internal sealed class AccountSubscriptionInfo { }
    internal sealed class AccountSubscriptionReader
    {
        internal AccountSubscriptionReader(string profile) { }
        internal Task<AccountSubscriptionInfo> ReadAsync(string plan, string email) { throw new InvalidOperationException("Billing is outside this test boundary."); }
    }
    internal static class WebSubscriptionStore
    {
        internal static string AccountId(string profile, string email) { throw new InvalidOperationException("Codex credentials are outside this test boundary."); }
    }
    internal static class ProviderCoreTestRunner
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                if (args.Length == 1) ProviderRegressionTests.RunCore(Console.WriteLine, args[0]);
                else foreach (string test in args.Skip(1))
                {
                    typeof(ProviderRegressionTests).GetMethod(test, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { args[0] });
                    Console.WriteLine("PASS providers: " + test);
                }
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
#endif
}
