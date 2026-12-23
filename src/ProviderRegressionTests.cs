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
            report("PASS providers: Claude reset lists (names, order, expiry without a new reading, malformed), unknown versus listed none, newer of own and Chrome list");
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
            ClaudePlanAndScopedLimits(root); report("PASS providers: Claude plan and Max level from the profile (hourly, manual, pre-plan binding, restart, renewal) and model-scoped weekly limits");
            Errors(root); report("PASS providers: per-account failure isolation, 401, scope denial, 429 backoff, one usage request per three minute ticks, last reading and wait kept across restarts, timeout, cancellation and safe errors");
            ClaudeSavedResets(root); report("PASS providers: Claude resets across restarts, throttling and Mixdog readings: old saved zero is unknown, a listed none stays, an answer without the list keeps the last one");
            RefreshRetry(root); report("PASS providers: parsed quota recovery, five-second Codex-only delay, per-invocation cap, concurrent accounts and preserved credentials/exclusions");
            LoginAndEnvironment(root); report("PASS providers: browser PKCE login, forged callback rejection, code exchange, plan detection, logout and nonblocking login");
            SwitchFiltering(root); report("PASS providers: Codex detection, synchronization and switching exclude retained non-Codex slots");
            AntigravityQuota(); report("PASS providers: Antigravity model-family groups, default Gemini first, unused/exhausted/disabled buckets and card group paging");
            AntigravityAccount(root); report("PASS providers: Antigravity Google renewal, 30-minute plan cache, 401 retry, 429 kept reading, revoked sign-in, empty quota and browser login");
            AntigravityManualSubscription(root); report("PASS providers: Antigravity manual renewal date per account, month-end clamping and removal");
        }

        // Shape observed from the live retrieveUserQuotaSummary response (values replaced).
        private const string AntigravitySummary = @"{""groups"":[{""displayName"":""Gemini Models"",""buckets"":[" +
            @"{""bucketId"":""gemini-weekly"",""displayName"":""Weekly"",""window"":""weekly"",""resetTime"":""2030-01-05T00:00:00Z"",""description"":""x"",""remainingFraction"":0.75}," +
            @"{""bucketId"":""gemini-5h"",""displayName"":""5 hour"",""window"":""5h"",""resetTime"":""2030-01-02T15:00:00Z"",""remainingFraction"":0.4}]}," +
            @"{""displayName"":""Claude and GPT models"",""buckets"":[{""bucketId"":""3p-weekly"",""window"":""weekly"",""remainingFraction"":1}," +
            @"{""bucketId"":""3p-5h"",""window"":""5h"",""remainingFraction"":1}]}]}";

        private static void AntigravityQuota()
        {
            List<QuotaGroup> groups = AntigravityUsageAccount.ParseQuotaGroups(Object(AntigravitySummary));
            Require(groups.Count == 2 && groups[0].Name == "Gemini" && groups[0].Primary.RemainingPercent == 40 && groups[0].Primary.UsedPercent == 60 &&
                groups[0].Primary.DurationMinutes == 300 && groups[0].Secondary.RemainingPercent == 75 && groups[0].Secondary.DurationMinutes == 10080 &&
                groups[0].Primary.ResetsAt == new DateTime(2030, 1, 2, 15, 0, 0, DateTimeKind.Utc).ToLocalTime() &&
                groups[1].Name == "Claude·GPT" && groups[1].Primary.RemainingPercent == 100 && !groups[1].Primary.ResetsAt.HasValue &&
                DashboardController.Unused(groups[1].Primary) && !DashboardController.Unused(groups[0].Primary), "The live quota summary shape was not read per model family.");
            groups = AntigravityUsageAccount.ParseQuotaGroups(Object(@"{""groups"":[" +
                @"{""displayName"":""Claude and GPT models"",""buckets"":[{""bucketId"":""3p-5h"",""remainingFraction"":0.5,""resetTime"":""2030-01-02T15:00:00+09:00""}," +
                @"{""bucketId"":""3p-weekly"",""remainingFraction"":0.9,""disabled"":true}]}," +
                @"{""displayName"":""Gemini 4 Argon"",""buckets"":[{""bucketId"":""argon-weekly"",""resetTime"":""2030-01-05T00:00:00Z""}]}," +
                @"{""displayName"":""Broken"",""buckets"":[{""bucketId"":""b-5h""},{""window"":""weekly"",""remainingFraction"":1.5},{""window"":""daily"",""remainingFraction"":0.2}]}," +
                @"{""displayName"":""Gemini Models"",""buckets"":[{""window"":""5h"",""remaining"":{""remainingFraction"":0.25},""resetTime"":""2030-01-02T15:00:00""}]}]}"));
            Require(groups.Select(g => g.Name).SequenceEqual(new[] { "Gemini", "Claude·GPT", "Gemini 4 Argon" }) &&
                groups[0].Primary.RemainingPercent == 25 && !groups[0].Primary.ResetsAt.HasValue && groups[0].Secondary == null &&
                groups[1].Primary.RemainingPercent == 50 && groups[1].Secondary.RemainingPercent == 0 &&
                groups[2].Primary == null && groups[2].Secondary.RemainingPercent == 0 && groups[2].Secondary.ResetsAt.HasValue,
                "Ordering, bucket-id windows, disabled/exhausted buckets, unreadable buckets or timezone-less resets changed.");
            Require(AntigravityUsageAccount.ParseQuotaGroups(Object(@"{""groups"":[]}")).Count == 0 &&
                AntigravityUsageAccount.ParseQuotaGroups(Object(@"{}")).Count == 0, "An empty summary produced a placeholder limit.");

            AccountSnapshot raw = new AccountSnapshot { ProviderId = "antigravity", QuotaGroups = AntigravityUsageAccount.ParseQuotaGroups(Object(AntigravitySummary)) };
            raw.Primary = raw.QuotaGroups[0].Primary; raw.Secondary = raw.QuotaGroups[0].Secondary;
            AccountSnapshot second = DashboardController.SelectQuotaGroup(raw, 1), wrapped = DashboardController.SelectQuotaGroup(raw, 3);
            Require(DashboardController.SelectQuotaGroup(raw, 0) == raw && second != raw && second.QuotaGroupIndex == 1 &&
                second.Primary == raw.QuotaGroups[1].Primary && raw.Primary == raw.QuotaGroups[0].Primary && raw.QuotaGroupIndex == 0 &&
                wrapped.QuotaGroupIndex == 1 && DashboardController.SelectQuotaGroup(raw, -1).QuotaGroupIndex == 1,
                "Paging a card changed the default-family reading used by history, tray and widget, or did not wrap.");
        }

        // Built at run time so the source never holds a string shaped like a real Google client or secret.
        private static readonly string FixtureClientId = AntigravityUsageAccount.ClientProject + "-fixture" + ".apps.googleusercontent" + ".com";
        private static string FixtureSecret(char fill) { return "GOCSPX" + "-" + new string(fill, 28); }

        private sealed class GoogleFixture
        {
            internal AntigravityClientCandidates Installed;
            internal readonly string Profile;
            internal DateTime Now = Initial;
            internal readonly List<ClaudeRequest> Requests = new List<ClaudeRequest>();
            internal Func<ClaudeRequest, ClaudeResponse> Respond;
            internal int TokenCalls, LoadCalls, QuotaCalls;
            internal GoogleFixture(string profile) { Profile = profile; Directory.CreateDirectory(profile); }
            internal AntigravityUsageAccount Create()
            {
                return new AntigravityUsageAccount(Profile, (request, token) => {
                    lock (Requests) Requests.Add(request);
                    if (request.Url == AntigravityUsageAccount.TokenEndpoint) TokenCalls++;
                    if (request.Url == AntigravityUsageAccount.LoadEndpoint) LoadCalls++;
                    if (request.Url == AntigravityUsageAccount.QuotaEndpoint) QuotaCalls++;
                    return Task.FromResult(Respond(request));
                }, () => Now, () => Installed);
            }
            internal void Sign(string access, DateTime expires, string refresh = "refresh-fixture")
            {
                File.WriteAllText(Path.Combine(Profile, AntigravityUsageAccount.CredentialFileName), new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                    { "refreshToken", refresh }, { "accessToken", access }, { "account", "123456789012345678901" }, { "email", "person@example.test" },
                    { "clientId", FixtureClientId }, { "clientSecret", FixtureSecret('s') },
                    { "expiresAt", (long)(expires - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds } }));
            }
            internal Dictionary<string, object> Saved()
            { return Object(File.ReadAllText(Path.Combine(Profile, AntigravityUsageAccount.CredentialFileName))); }
        }

        private static ClaudeResponse Ok(string body) { return new ClaudeResponse { Status = 200, Body = body }; }
        private const string GoogleToken = @"{""access_token"":""access-new"",""expires_in"":3599,""token_type"":""Bearer"",""scope"":""x""}";
        private const string CodeAssist = @"{""currentTier"":{""id"":""free-tier"",""name"":""Antigravity""},""paidTier"":{""id"":""g1-pro-tier"",""name"":""Google AI Pro""},""cloudaicompanionProject"":""project-fixture""}";

        private static void AntigravityAccount(string root)
        {
            GoogleFixture google = new GoogleFixture(Path.Combine(root, "antigravity-" + Guid.NewGuid().ToString("N")));
            google.Sign("access-old", Initial.AddMinutes(-1));
            google.Respond = request => request.Url == AntigravityUsageAccount.TokenEndpoint ? Ok(GoogleToken) :
                request.Url == AntigravityUsageAccount.LoadEndpoint ? Ok(CodeAssist) : Ok(AntigravitySummary);
            using (AntigravityUsageAccount account = google.Create())
            {
                AccountSnapshot snapshot = account.RefreshAsync().GetAwaiter().GetResult();
                ClaudeRequest token = google.Requests[0], quota = google.Requests[2];
                Require(google.Requests.Select(r => r.Url).SequenceEqual(new[] { AntigravityUsageAccount.TokenEndpoint, AntigravityUsageAccount.LoadEndpoint, AntigravityUsageAccount.QuotaEndpoint }) &&
                    token.Body.Contains("grant_type=refresh_token") && token.Body.Contains("refresh_token=refresh-fixture") &&
                    token.Body.Contains("client_id=" + Uri.EscapeDataString(FixtureClientId)) && token.Body.Contains("client_secret=" + Uri.EscapeDataString(FixtureSecret('s'))) && token.AccessToken == null &&
                    quota.AccessToken == "access-new" && quota.UserAgent == AntigravityUsageAccount.ClientUserAgent && !quota.Anthropic &&
                    Object(quota.Body)["project"] as string == "project-fixture" && Object(google.Requests[1].Body).ContainsKey("metadata"),
                    "An expired Google sign-in was not renewed before the plan and quota requests, or the requests changed shape.");
                Require(snapshot.ErrorKind == AccountErrorKind.None && snapshot.IsAuthenticated && snapshot.PlanType == "Google AI Pro" &&
                    snapshot.QuotaGroups.Count == 2 && snapshot.Primary.RemainingPercent == 40 && snapshot.IdentityVerified &&
                    snapshot.HistoryKey != null && snapshot.HistoryKey == UsageHistoryStore.ProviderAccountKey("antigravity", "123456789012345678901", "google") &&
                    snapshot.Email == "person@example.test" && snapshot.ResetCreditCount == 0 && snapshot.Subscription == null,
                    "A successful Antigravity reading lost its plan, groups or verified history identity.");
                Dictionary<string, object> saved = google.Saved();
                Require(saved["accessToken"] as string == "access-new" && saved["refreshToken"] as string == "refresh-fixture" &&
                    saved["project"] as string == "project-fixture" && saved["plan"] as string == "Google AI Pro" &&
                    saved["clientId"] as string == FixtureClientId && saved["clientSecret"] as string == FixtureSecret('s'),
                    "Renewal or plan was not kept with the sign-in, or the sign-in lost its OAuth client.");

                google.Requests.Clear(); google.Now = Initial.AddSeconds(30);
                account.RefreshAsync().GetAwaiter().GetResult();
                Require(google.Requests.Count == 0, "A poll inside the interval sent requests.");
                google.Now = Initial.AddMinutes(2);
                account.RefreshAsync().GetAwaiter().GetResult();
                Require(google.Requests.Select(r => r.Url).SequenceEqual(new[] { AntigravityUsageAccount.QuotaEndpoint }), "A regular poll renewed or reloaded the plan.");
                google.Requests.Clear(); google.Now = Initial.AddMinutes(31);
                account.RefreshAsync().GetAwaiter().GetResult();
                Require(google.Requests.Select(r => r.Url).SequenceEqual(new[] { AntigravityUsageAccount.LoadEndpoint, AntigravityUsageAccount.QuotaEndpoint }),
                    "The plan was not read again after 30 minutes.");

                google.Requests.Clear(); google.Now = Initial.AddMinutes(33);
                bool rejected = false;
                google.Respond = request => {
                    if (request.Url == AntigravityUsageAccount.TokenEndpoint) return Ok(GoogleToken.Replace("access-new", "access-third"));
                    if (request.Url == AntigravityUsageAccount.QuotaEndpoint && !rejected) { rejected = true; return new ClaudeResponse { Status = 401 }; }
                    return Ok(AntigravitySummary);
                };
                snapshot = account.RefreshAsync().GetAwaiter().GetResult();
                Require(snapshot.ErrorKind == AccountErrorKind.None && google.Requests.Select(r => r.Url).SequenceEqual(new[] {
                    AntigravityUsageAccount.QuotaEndpoint, AntigravityUsageAccount.TokenEndpoint, AntigravityUsageAccount.QuotaEndpoint }) &&
                    google.Requests[2].AccessToken == "access-third", "A revoked access token was not renewed once and retried.");

                google.Requests.Clear(); google.Now = Initial.AddMinutes(35);
                google.Respond = request => new ClaudeResponse { Status = 429 };
                snapshot = account.RefreshAsync().GetAwaiter().GetResult();
                Require(snapshot.ErrorKind == AccountErrorKind.RateLimited && snapshot.IsAuthenticated && snapshot.QuotaGroups.Count == 2 &&
                    snapshot.Primary.RemainingPercent == 40 && snapshot.HistoryKey == null && snapshot.RetryAfterUtc == Initial.AddMinutes(37) &&
                    snapshot.Error.Contains("요청 제한"), "Throttling hid the last reading, wrote history or ignored the backoff.");
                google.Requests.Clear(); google.Now = Initial.AddMinutes(36);
                account.RefreshAsync().GetAwaiter().GetResult();
                Require(google.Requests.Count == 0, "A request was sent during the backoff.");

                // The 30-minute plan reload rewrites the sign-in file in the same poll that is throttled.
                google.Requests.Clear(); google.Now = Initial.AddMinutes(62);
                google.Respond = request => request.Url == AntigravityUsageAccount.LoadEndpoint ? Ok(CodeAssist) : new ClaudeResponse { Status = 429 };
                snapshot = account.RefreshAsync().GetAwaiter().GetResult();
                Require(google.Requests.Select(r => r.Url).SequenceEqual(new[] { AntigravityUsageAccount.LoadEndpoint, AntigravityUsageAccount.QuotaEndpoint }) &&
                    snapshot.ErrorKind == AccountErrorKind.RateLimited && snapshot.IsAuthenticated && snapshot.QuotaGroups != null &&
                    snapshot.QuotaGroups.Count == 2 && snapshot.Primary.RemainingPercent == 40 && snapshot.HistoryKey == null,
                    "Throttling right after a plan reload rewrote the sign-in dropped the same account's last reading.");

                AntigravityUsageAccount.SaveManualSubscription(google.Profile, "123456789012345678901", "2030-01-20", "monthly");
                google.Now = Initial.AddMinutes(70);
                google.Respond = request => Ok(@"{""groups"":[]}");
                snapshot = account.RefreshAsync().GetAwaiter().GetResult();
                Require(snapshot.ErrorKind == AccountErrorKind.QuotaUnavailable && snapshot.Primary == null && snapshot.HistoryKey == null,
                    "An empty quota summary was shown as a limit.");
                Require(snapshot.IsAuthenticated && snapshot.RemoteAccountId == "123456789012345678901" && snapshot.Subscription != null &&
                    snapshot.Subscription.Date == new DateTime(2030, 1, 20), "A failed poll hid the entered renewal date or the slot's account.");
            }

            GoogleFixture revoked = new GoogleFixture(Path.Combine(root, "antigravity-revoked-" + Guid.NewGuid().ToString("N")));
            revoked.Sign(null, Initial.AddMinutes(-1));
            revoked.Respond = request => new ClaudeResponse { Status = 400, Body = @"{""error"":""invalid_grant""}" };
            using (AntigravityUsageAccount account = revoked.Create())
            {
                AccountSnapshot snapshot = account.RefreshAsync().GetAwaiter().GetResult();
                revoked.Now = Initial.AddMinutes(5);
                account.RefreshAsync().GetAwaiter().GetResult();
                Require(snapshot.ErrorKind == AccountErrorKind.LoginRequired && !snapshot.IsAuthenticated && revoked.TokenCalls == 1 &&
                    revoked.QuotaCalls == 0, "A revoked Google sign-in kept retrying or did not ask for a new login.");
            }

            GoogleFixture login = new GoogleFixture(Path.Combine(root, "antigravity-login-" + Guid.NewGuid().ToString("N")));
            login.Installed = new AntigravityClientCandidates { Id = FixtureClientId };
            login.Installed.Secrets.AddRange(new[] { FixtureSecret('a'), FixtureSecret('b'), FixtureSecret('c') });
            // Google authenticates the client first: only the client's own secret ('b') reaches invalid_grant for the dummy grant.
            Func<ClaudeRequest, bool> clientCheck = request => request.Url == AntigravityUsageAccount.TokenEndpoint && request.Body.Contains("refresh_token=meter-client-check");
            login.Respond = request => clientCheck(request)
                ? (request.Body.Contains(Uri.EscapeDataString(FixtureSecret('b'))) ? new ClaudeResponse { Status = 400, Body = @"{""error"":""invalid_grant""}" }
                    : new ClaudeResponse { Status = 401, Body = @"{""error"":""invalid_client""}" })
                : request.Url == AntigravityUsageAccount.TokenEndpoint
                ? Ok(@"{""access_token"":""access-login"",""refresh_token"":""refresh-login"",""expires_in"":3599,""token_type"":""Bearer""}")
                : Ok(@"{""id"":""123456789012345678901"",""email"":""person@example.test"",""verified_email"":true}");
            using (AntigravityUsageAccount account = login.Create())
            {
                AccountLoginPrompt prompt = account.StartLoginAsync().GetAwaiter().GetResult();
                Dictionary<string, string> query = new Uri(prompt.VerificationUrl).Query.TrimStart('?').Split('&')
                    .Select(pair => pair.Split(new[] { '=' }, 2)).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
                string redirect = query["redirect_uri"];
                Require(prompt.VerificationUrl.StartsWith(AntigravityUsageAccount.AuthorizeEndpoint + "?") && query["client_id"] == FixtureClientId &&
                    query["response_type"] == "code" && query["access_type"] == "offline" && query["prompt"] == "consent" && query["code_challenge_method"] == "S256" &&
                    query["scope"].Split(' ').Contains("https://www.googleapis.com/auth/cloud-platform") && redirect.StartsWith("http://localhost:") &&
                    redirect.EndsWith(AntigravityUsageAccount.CallbackPath) && !prompt.Completion.IsCompleted, "The Google login request changed.");
                Require(login.Requests.Count(clientCheck) == 2 && login.Requests.All(clientCheck), "The installed app's secrets were not checked in order before the browser opened.");
                Require(Callback(redirect + "?code=fixture&state=forged") == 400 && login.Requests.All(clientCheck), "A forged Google callback was accepted.");
                Require(Callback(redirect + "?code=fixture-code&state=" + Uri.EscapeDataString(query["state"])) == 200, "A valid Google callback failed.");
                prompt.Completion.GetAwaiter().GetResult();
                string exchange = login.Requests.First(r => r.Url == AntigravityUsageAccount.TokenEndpoint && !clientCheck(r)).Body;
                Dictionary<string, object> saved = login.Saved();
                Require(exchange.Contains("grant_type=authorization_code") && exchange.Contains("code=fixture-code") && exchange.Contains("code_verifier=") &&
                    exchange.Contains("redirect_uri=" + Uri.EscapeDataString(redirect)) && saved["refreshToken"] as string == "refresh-login" &&
                    exchange.Contains("client_secret=" + Uri.EscapeDataString(FixtureSecret('b'))) && saved["clientSecret"] as string == FixtureSecret('b') &&
                    saved["clientId"] as string == FixtureClientId &&
                    saved["account"] as string == "123456789012345678901" && login.Requests.Single(r => r.Url == AntigravityUsageAccount.UserInfoEndpoint).AccessToken == "access-login",
                    "The Google code exchange or the saved sign-in changed.");
                account.LogoutAsync().GetAwaiter().GetResult();
                Require(!File.Exists(Path.Combine(login.Profile, AntigravityUsageAccount.CredentialFileName)), "Logout kept the slot's Google sign-in.");
            }

            foreach (AntigravityClientCandidates installed in new[] { null, new AntigravityClientCandidates { Id = FixtureClientId } })
            {
                GoogleFixture missing = new GoogleFixture(Path.Combine(root, "antigravity-missing-" + Guid.NewGuid().ToString("N")));
                missing.Installed = installed;
                missing.Respond = request => { throw new InvalidOperationException("no request without the app"); };
                using (AntigravityUsageAccount account = missing.Create())
                {
                    AccountProviderException failure = null;
                    try { account.StartLoginAsync().GetAwaiter().GetResult(); }
                    catch (AccountProviderException error) { failure = error; }
                    Require(failure != null && failure.Kind == AccountErrorKind.InstallNeeded && failure.Message.Contains("Antigravity") && missing.Requests.Count == 0,
                        "A PC without the Antigravity app started a login or did not say the app is needed.");
                }
            }
            GoogleFixture changed = new GoogleFixture(Path.Combine(root, "antigravity-changed-" + Guid.NewGuid().ToString("N")));
            changed.Installed = new AntigravityClientCandidates { Id = FixtureClientId };
            changed.Installed.Secrets.Add(FixtureSecret('a'));
            changed.Respond = request => new ClaudeResponse { Status = 401, Body = @"{""error"":""invalid_client""}" };
            using (AntigravityUsageAccount account = changed.Create())
            {
                AccountProviderException failure = null;
                try { account.StartLoginAsync().GetAwaiter().GetResult(); }
                catch (AccountProviderException error) { failure = error; }
                Require(failure != null && failure.Kind == AccountErrorKind.InstallNeeded && failure.Message.Contains("업데이트"),
                    "An app without a working secret opened a login that cannot finish.");
            }

            // Values packed without separators, a decoy client, a secret split across reads and a repeated secret.
            string packed = "xx" + AntigravityUsageAccount.ClientProject.Substring(1) + "-decoy.apps.googleusercontent.com" + "!" +
                FixtureSecret('a') + FixtureSecret('b') + "9998887776-other.apps.googleusercontent.com" + FixtureClientId + "tail" +
                new string('.', 37) + FixtureSecret('c') + "." + FixtureSecret('a');
            AntigravityClientCandidates scanned = new AntigravityClientCandidates();
            using (MemoryStream stream = new MemoryStream(Encoding.ASCII.GetBytes(packed)))
                AntigravityUsageAccount.ScanClient(stream, scanned, 64);
            Require(scanned.Id == FixtureClientId && scanned.Secrets.SequenceEqual(new[] { FixtureSecret('a'), FixtureSecret('b'), FixtureSecret('c') }),
                "Reading the installed app's OAuth client changed: " + scanned.Id + " / " + scanned.Secrets.Count);
        }

        private static void AntigravityManualSubscription(string root)
        {
            string profile = Path.Combine(root, "antigravity-manual-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            const string account = "123456789012345678901";
            Require(AntigravityUsageAccount.ReadManualSubscription(profile, account, new DateTime(2026, 2, 10)) == null, "A date was invented before entry.");
            AntigravityUsageAccount.SaveManualSubscription(profile, account, "2026-01-31", "monthly");
            AccountSubscriptionInfo info = AntigravityUsageAccount.ReadManualSubscription(profile, account, new DateTime(2026, 2, 10, 9, 0, 0));
            Require(info.Date == new DateTime(2026, 2, 28) && info.Kind == "renewal" &&
                AccountSubscription.Format(info, new DateTime(2026, 2, 10)) == "구독 갱신 2/28 · 18일 남음" &&
                AntigravityUsageAccount.ReadManualSubscription(profile, account, new DateTime(2026, 3, 1)).Date == new DateTime(2026, 3, 31) &&
                AntigravityUsageAccount.ReadManualSubscription(profile, "999", new DateTime(2026, 2, 10)) == null,
                "The entered monthly date did not roll forward from its anchor, or showed for another Google account.");
            AntigravityUsageAccount.SaveManualSubscription(profile, account, "2025-08-15", "yearly");
            Require(AntigravityUsageAccount.ReadManualSubscription(profile, account, new DateTime(2026, 2, 10)).Date == new DateTime(2026, 8, 15), "Yearly renewal changed.");
            bool refused = false;
            try { AntigravityUsageAccount.SaveManualSubscription(profile, null, "", "monthly"); }
            catch (ArgumentException) { refused = true; }
            Require(refused && AntigravityUsageAccount.ReadManualSubscription(profile, account, new DateTime(2026, 2, 10)) != null,
                "Clearing without a known account deleted the entered date.");
            AntigravityUsageAccount.SaveManualSubscription(profile, account, "", "monthly");
            Require(AntigravityUsageAccount.ReadManualSubscription(profile, account, new DateTime(2026, 2, 10)) == null &&
                !File.Exists(Path.Combine(profile, AntigravityUsageAccount.ManualSubscriptionFile)), "Clearing the entered date kept it.");
        }

        private static void Migration(string root)
        {
            Require(AccountProviders.Registered.Select(p => p.Id).SequenceEqual(new[] { "codex", "claude", "antigravity" }), "Only Codex, Claude and Antigravity are registered.");
            Require(AccountProviders.Antigravity.ProfilePath(root, 3) == Path.Combine(root, "antigravity", "account-3") &&
                !AccountProviders.Antigravity.Supports(AccountCapabilities.AppSwitch) && !AccountProviders.Antigravity.Supports(AccountCapabilities.ChromeSubscription) &&
                AccountProviders.Antigravity.Supports(AccountCapabilities.ManualSubscription) &&
                AccountProviders.Registered.Select(p => p.CredentialFile).Distinct().Count() == AccountProviders.Registered.Length,
                "Antigravity must have its own profile and credential file, no app switch or Chrome bridge, and a manual renewal date.");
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
                fixture.Now = Initial.AddMinutes(3);
                AccountSnapshot polled = account.RefreshAsync().GetAwaiter().GetResult();
                Require(first.Email == "private@example.test" && polled.RemoteOrganizationId == Organization,
                    "The OAuth profile email/organization was not read, so the Chrome subscription date cannot be routed.");
                Require(ClaudeUsageAccount.UsageEndpoint == "https://api.anthropic.com/api/oauth/usage?cedar_ember=1" &&
                    fixture.Requests.Count(r => r.Url.StartsWith("https://api.anthropic.com/api/oauth/usage")) == 2,
                    "A poll must be exactly one usage request that includes the reset-credit inventory.");
                Require(polled.IdentityVerified && polled.RemoteAccountId == AccountA && polled.Email == first.Email && fixture.Requests.Count == 3 &&
                    fixture.Requests.Last().Url == ClaudeUsageAccount.UsageEndpoint, "A poll of an unchanged sign-in must send only the usage request.");
                UsageHistoryStore store = new UsageHistoryStore(Path.Combine(root, "h")); store.Record(first);
                fixture.Now = Initial.AddMinutes(4); fixture.Save("rotated-token", Initial.AddHours(3));
                AccountSnapshot rotated = account.RefreshAsync().GetAwaiter().GetResult(); store.Record(rotated);
                Require(rotated.HistoryKey == first.HistoryKey && store.Read(first.HistoryKey).Last().LastUtc == fixture.Now, "Token rotation changed account identity or observation time.");
                fixture.Account = AccountB; fixture.Now = Initial.AddMinutes(5); fixture.Save("replacement", Initial.AddHours(4));
                AccountSnapshot replaced = account.RefreshAsync().GetAwaiter().GetResult(); store.Record(replaced);
                Require(replaced.HistoryKey != first.HistoryKey && store.Read(replaced.HistoryKey).Single().FirstUtc == fixture.Now &&
                    store.Read(first.HistoryKey).Last().LastUtc == Initial.AddMinutes(4), "Account replacement inherited old history.");
                AccountSnapshot codex = new AccountSnapshot { IsAuthenticated = true, ProviderId = "codex",
                    RemoteAccountId = replaced.RemoteAccountId, Email = replaced.Email, IdentityVerified = true };
                Require(AccountProviders.DuplicateKey(codex) != AccountProviders.DuplicateKey(replaced), "Cross-provider email/identity marked duplicate.");
                fixture.Now = Initial.AddMinutes(8); fixture.Profile = "{}"; File.Delete(Path.Combine(fixture.Root, "meter-identity.json"));
                AccountSnapshot missing = account.RefreshAsync().GetAwaiter().GetResult();
                Require(missing.ErrorKind == AccountErrorKind.IdentityUnavailable && missing.HistoryKey == null &&
                    missing.RateLimitsObservedAtUtc == default(DateTime), "Missing identity created a sample.");
                fixture.Profile = null;
                fixture.OnUsage = () => fixture.Save("changed-during-query", Initial.AddHours(3));
                fixture.Save("before-concurrent-change", Initial.AddHours(3));
                Require(account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.IdentityMismatch, "Concurrent credential replacement accepted.");
                replaced.IdentityVerified = false; replaced.RateLimitsObservedAtUtc = Initial.AddMinutes(6); store.Record(replaced);
                Require(store.Read(replaced.HistoryKey).Single().LastUtc == Initial.AddMinutes(5), "Unverified snapshot wrote history.");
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
                for (int poll = 1; poll <= 2; poll++)
                {
                    fixture.Now = Initial.AddMinutes(3 * poll);
                    AccountSnapshot polled = account.RefreshAsync().GetAwaiter().GetResult();
                    Require(polled.IdentityVerified && polled.Email == "private@example.test" && fixture.Requests.Count == 2 + poll &&
                        fixture.Requests.Last().Url == ClaudeUsageAccount.UsageEndpoint, "A poll after the email repair re-read the profile.");
                }
            }
            fixture.Now = Initial.AddMinutes(9);
            using (ClaudeUsageAccount restart = fixture.Create())
                Require(restart.RefreshAsync().GetAwaiter().GetResult().Email == "private@example.test" && fixture.Requests.Count == 5 &&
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
            fixture.Now = Initial.AddMinutes(8);
            using (ClaudeUsageAccount restart = fixture.Create())
                Require(restart.RefreshAsync().GetAwaiter().GetResult().IdentityVerified && fixture.Requests.Last().Url == ClaudeUsageAccount.UsageEndpoint &&
                    fixture.Requests.Last().AccessToken == "renewed-access", "Renewed isolated credentials failed after restart.");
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

        // Shape of the live usage response of a Max account (values replaced): limits repeats the 5-hour and weekly windows
        // and adds the weekly limit scoped to one model.
        private const string ClaudeMaxUsage = @"{""five_hour"":{""utilization"":10.0,""resets_at"":""2030-01-02T14:40:00.402165+00:00""}," +
            @"""seven_day"":{""utilization"":2.0,""resets_at"":""2030-01-05T04:00:00.402184+00:00""},""seven_day_opus"":null," +
            @"""limits"":[{""kind"":""session"",""group"":""session"",""percent"":10,""resets_at"":""2030-01-02T14:40:00.402165+00:00"",""scope"":null}," +
            @"{""kind"":""weekly_all"",""group"":""weekly"",""percent"":2,""resets_at"":""2030-01-05T04:00:00.402184+00:00"",""scope"":null}," +
            @"{""kind"":""weekly_scoped"",""group"":""weekly"",""percent"":2,""severity"":""normal"",""resets_at"":""2030-01-05T04:00:00.402317+00:00""," +
            @"""scope"":{""model"":{""id"":null,""display_name"":""Fable""},""surface"":null},""is_active"":false,""percent_precise"":2.0,""scope_key"":""fable""}]," +
            @"""weekly_scoped_shares"":[{""limit_index"":2,""used_percent_of_weekly"":1,""allowance_percent_of_weekly"":50}]}";
        private const string ClaudeProUsage = @"{""five_hour"":{""utilization"":25,""resets_at"":""2030-01-02T16:00:00Z""}," +
            @"""seven_day"":{""utilization"":40,""resets_at"":""2030-01-09T12:00:00Z""},""limits"":[{""kind"":""weekly_all"",""percent"":40," +
            @"""resets_at"":""2030-01-09T12:00:00Z"",""scope"":null}]}";

        private static string ClaudeProfile(string organizationType, string tier)
        {
            return "{\"account\":{\"uuid\":\"" + AccountA + "\",\"email\":\"private@example.test\"},\"organization\":{\"uuid\":\"" + Organization +
                "\",\"organization_type\":\"" + organizationType + "\",\"rate_limit_tier\":\"" + tier + "\"}}";
        }

        // The plan shown is the profile's: an upgrade keeps the sign-in, whose subscriptionType stays the login day's.
        private static void ClaudePlanAndScopedLimits(string root)
        {
            Require(ClaudeUsageAccount.TierOf(Object("{\"rate_limit_tier\":\"default_claude_max_5x\"}")) == "5x" &&
                ClaudeUsageAccount.TierOf(Object("{\"rate_limit_tier\":\"default_claude_max_20x\"}")) == "20x" &&
                ClaudeUsageAccount.TierOf(Object("{\"rate_limit_tier\":\"default_claude_ai\"}")) == null && ClaudeUsageAccount.TierOf(null) == null,
                "The Max level was not read from rate_limit_tier.");
            List<RateWindow> scoped = ClaudeUsageAccount.ParseScopedLimits(Object(ClaudeMaxUsage));
            Require(scoped.Count == 1 && scoped[0].Name == "Fable" && scoped[0].UsedPercent == 2 && scoped[0].RemainingPercent == 98 &&
                scoped[0].DurationMinutes == 10080 && scoped[0].ResetsAt.HasValue && scoped[0].ResetsAt.Value.Kind == DateTimeKind.Local &&
                Math.Abs((scoped[0].ResetsAt.Value.ToUniversalTime() - new DateTime(2030, 1, 5, 4, 0, 0, DateTimeKind.Utc)).TotalSeconds) < 1,
                "The model-scoped weekly limit was not read from the limits list, or the 5-hour/weekly entries were repeated.");
            scoped = ClaudeUsageAccount.ParseScopedLimits(Object(@"{""limits"":[1,{""kind"":""weekly_scoped"",""percent"":5,""scope"":null,""scope_key"":""x""}," +
                @"{""kind"":""weekly_scoped"",""percent"":101,""scope"":{""model"":{""display_name"":""Over""}}}," +
                @"{""kind"":""weekly_scoped"",""percent"":7,""resets_at"":""2030-01-05T04:00:00"",""scope"":{""model"":{""display_name"":null}},""scope_key"":""opus""}," +
                @"{""kind"":""weekly_all"",""percent"":3,""scope"":{""model"":{""display_name"":""All""}}}]}"));
            Require(scoped.Count == 1 && scoped[0].Name == "opus" && scoped[0].UsedPercent == 7 && !scoped[0].ResetsAt.HasValue,
                "A malformed, unscoped or out-of-range limit was shown, or a model limit without a display name was dropped.");
            Require(ClaudeUsageAccount.ParseScopedLimits(Object("{\"limits\":null}")).Count == 0 && ClaudeUsageAccount.ParseScopedLimits(Object(ClaudeProUsage)).Count == 0,
                "An account without a model limit got one.");

            Fixture fixture = new Fixture(Path.Combine(root, "plan-upgrade")); fixture.Save("token-p", Initial.AddHours(8));
            fixture.Profile = ClaudeProfile("claude_pro", "default_claude_ai"); fixture.Usage = ClaudeProUsage;
            using (ClaudeUsageAccount account = fixture.Create())
            {
                AccountSnapshot pro = account.RefreshAsync().GetAwaiter().GetResult();
                Require(pro.IdentityVerified && pro.PlanType == "pro" && pro.PlanTier == null && pro.ScopedLimits.Count == 0, "A Pro account changed.");
                fixture.Profile = ClaudeProfile("claude_max", "default_claude_max_20x"); fixture.Usage = ClaudeMaxUsage;
                fixture.Now = Initial.AddMinutes(30);
                AccountSnapshot within = account.RefreshAsync().GetAwaiter().GetResult();
                Require(within.PlanType == "pro" && within.ScopedLimits.Count == 1 && fixture.Requests.Last().Url == ClaudeUsageAccount.UsageEndpoint &&
                    fixture.Requests.Count(r => r.Url == ClaudeUsageAccount.ProfileEndpoint) == 1, "A regular poll inside the hour read the profile again.");
                fixture.Now = Initial.AddMinutes(61);
                AccountSnapshot upgraded = account.RefreshAsync().GetAwaiter().GetResult();
                Require(upgraded.IdentityVerified && upgraded.PlanType == "max" && upgraded.PlanTier == "20x" &&
                    fixture.Requests.Count(r => r.Url == ClaudeUsageAccount.ProfileEndpoint) == 2, "An upgrade under the same sign-in was not shown within the hour.");
                fixture.Now = Initial.AddMinutes(64); fixture.Status = 429;
                AccountSnapshot limited = account.RefreshAsync().GetAwaiter().GetResult();
                Require(limited.ErrorKind == AccountErrorKind.RateLimited && limited.PlanType == "max" && limited.PlanTier == "20x" && limited.ScopedLimits.Count == 1,
                    "Throttling dropped the plan level or the model limit of the last reading.");
                fixture.Status = 200;
            }
            fixture.Now = Initial.AddMinutes(67);
            using (ClaudeUsageAccount restart = fixture.Create())
            {
                int profiles = fixture.Requests.Count(r => r.Url == ClaudeUsageAccount.ProfileEndpoint);
                AccountSnapshot again = restart.RefreshAsync().GetAwaiter().GetResult();
                Require(again.RateLimitsObservedAtUtc == fixture.Now && again.PlanType == "max" && again.PlanTier == "20x" &&
                    fixture.Requests.Count(r => r.Url == ClaudeUsageAccount.ProfileEndpoint) == profiles,
                    "After a restart the plan saved with the binding was not used, or the profile was read again.");
                fixture.Profile = ClaudeProfile("claude_pro", "default_claude_ai"); fixture.Usage = ClaudeProUsage;
                fixture.Now = Initial.AddMinutes(68); restart.ExpireCachedReading();
                AccountSnapshot manual = restart.RefreshAsync().GetAwaiter().GetResult();
                Require(manual.PlanType == "pro" && manual.PlanTier == null && manual.ScopedLimits.Count == 0, "A manual refresh kept the previous plan or model limit.");
            }

            // A binding saved before plan tracking (the meter's slots before this version) reads the profile once.
            Fixture legacy = new Fixture(Path.Combine(root, "plan-legacy-binding")); legacy.Save("token-l", Initial.AddHours(8));
            ClaudeUsageAccount.WriteBinding(legacy.Root, File.ReadAllText(legacy.CredentialPath), AccountA, Organization, "private@example.test");
            legacy.Profile = ClaudeProfile("claude_max", "default_claude_max_5x"); legacy.Usage = ClaudeMaxUsage;
            using (ClaudeUsageAccount account = legacy.Create())
            {
                AccountSnapshot value = account.RefreshAsync().GetAwaiter().GetResult();
                Require(value.PlanType == "max" && value.PlanTier == "5x" && value.ScopedLimits.Single().Name == "Fable" &&
                    legacy.Requests.Select(r => r.Url).SequenceEqual(new[] { ClaudeUsageAccount.ProfileEndpoint, ClaudeUsageAccount.UsageEndpoint }),
                    "A binding saved before plan tracking kept the login-day plan.");
                legacy.Now = Initial.AddMinutes(3);
                account.RefreshAsync().GetAwaiter().GetResult();
                Require(legacy.Requests.Count == 3 && legacy.Requests.Last().Url == ClaudeUsageAccount.UsageEndpoint, "The repaired binding read the profile again.");
                legacy.Account = AccountB; legacy.Profile = null; legacy.Now = Initial.AddMinutes(62);
                Require(account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.IdentityMismatch,
                    "A profile of another account was accepted for the bound sign-in.");
            }

            Fixture renewal = new Fixture(Path.Combine(root, "plan-renewal")); renewal.Save("old", Initial.AddMinutes(3));
            renewal.Profile = ClaudeProfile("claude_max", "default_claude_max_5x");
            using (ClaudeUsageAccount account = renewal.Create())
            {
                account.RefreshAsync().GetAwaiter().GetResult();
                renewal.Now = Initial.AddMinutes(5);
                AccountSnapshot renewed = account.RefreshAsync().GetAwaiter().GetResult();
                Dictionary<string, object> oauth = JsonValue.AsObject(Object(File.ReadAllText(renewal.CredentialPath))["claudeAiOauth"]);
                Require(renewed.PlanType == "max" && renewed.PlanTier == "5x" && (string)oauth["subscriptionType"] == "max" && (string)oauth["accessToken"] == "renewed-access",
                    "Renewal kept the login-day subscriptionType that a Claude Code switch hands over.");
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
                        AccountSnapshot waiting = account.RefreshAsync().GetAwaiter().GetResult();
                        Require(fixture.Requests.Count == 1, "Backoff issued another request.");
                        Require(waiting.ErrorKind == AccountErrorKind.RateLimited && waiting.IsAuthenticated && waiting.Primary == null &&
                            waiting.RetryAfterUtc == Initial.AddMinutes(2), "A signed-in slot waiting for Claude asked for a login.");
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
                Require(good.ResetCreditCount == 1 && good.ResetCreditsCheckedAtUtc == Initial, "Reset credits were not read from the usage response.");
                busy.Now = Initial.AddSeconds(30);
                Require(good.IdentityVerified && System.Object.ReferenceEquals(account.RefreshAsync().GetAwaiter().GetResult(), good) &&
                    busy.Requests.Count == 2, "Claude was polled again before the poll interval.");
                busy.Now = Initial.AddMinutes(5); busy.Status = 429; busy.RetryAfter = "0";
                AccountSnapshot limited = account.RefreshAsync().GetAwaiter().GetResult();
                Require(limited.ErrorKind == AccountErrorKind.RateLimited && limited.RetryAfterUtc == busy.Now.AddMinutes(2) &&
                    limited.Primary.RemainingPercent == 75 && limited.RateLimitsObservedAtUtc == Initial && limited.HistoryKey == null &&
                    limited.ResetCreditCount == 1 && limited.ResetCreditsCheckedAtUtc == Initial,
                    "Throttling hid the last reading, recorded it again or ignored Retry-After: 0.");
                busy.Now = Initial.AddMinutes(10);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RetryAfterUtc == busy.Now.AddMinutes(4), "Repeated throttling did not back off.");
                busy.Status = 200; busy.Now = Initial.AddMinutes(20);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == busy.Now, "Throttled account never recovered.");
                int polls = busy.Requests.Count;
                busy.Now = Initial.AddMinutes(21);
                account.RefreshAsync().GetAwaiter().GetResult();
                Require(busy.Requests.Count == polls, "Claude was polled again inside the poll interval after throttling.");
                busy.Now = Initial.AddMinutes(21).AddSeconds(10); account.ExpireCachedReading();
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == busy.Now, "A manual refresh reused the cached Claude reading.");
            }
            // One request per three minute ticks; a restart (an update) keeps the last reading and the wait instead of asking at once.
            Fixture restarted = new Fixture(Path.Combine(root, "throttle-restart")); restarted.Save("token", Initial.AddHours(2)); restarted.RetryAfter = "0";
            using (ClaudeUsageAccount account = restarted.Create())
            {
                account.RefreshAsync().GetAwaiter().GetResult();
                for (int tick = 1; tick <= 30; tick++) { restarted.Now = Initial.AddMinutes(tick); account.RefreshAsync().GetAwaiter().GetResult(); }
                Require(restarted.Requests.Count(r => r.Url == ClaudeUsageAccount.UsageEndpoint) == 11, "Claude was polled more often than every third minute tick.");
            }
            int sent = restarted.Requests.Count;
            restarted.Now = Initial.AddMinutes(31);
            using (ClaudeUsageAccount account = restarted.Create())
            {
                AccountSnapshot kept = account.RefreshAsync().GetAwaiter().GetResult();
                Require(restarted.Requests.Count == sent && kept.IdentityVerified && kept.Primary.RemainingPercent == 75 && kept.Secondary.RemainingPercent == 60 &&
                    kept.RateLimitsObservedAtUtc == Initial.AddMinutes(30) && kept.Primary.ResetsAt.Value.Kind == DateTimeKind.Local &&
                    kept.Primary.ResetsAt.Value.ToUniversalTime() == new DateTime(2030, 1, 2, 16, 0, 0, DateTimeKind.Utc),
                    "A restart inside the poll interval asked Claude again or changed the last reading.");
                restarted.Now = Initial.AddMinutes(33); restarted.Status = 429;
                Require(account.RefreshAsync().GetAwaiter().GetResult().RetryAfterUtc == Initial.AddMinutes(35), "The restarted meter did not poll or back off.");
            }
            restarted.Status = 200; restarted.Now = Initial.AddMinutes(34);
            using (ClaudeUsageAccount account = restarted.Create())
            {
                AccountSnapshot waiting = account.RefreshAsync().GetAwaiter().GetResult();
                Require(restarted.Requests.Count == sent + 1 && waiting.IsAuthenticated && waiting.ErrorKind == AccountErrorKind.RateLimited &&
                    waiting.RetryAfterUtc == Initial.AddMinutes(35) && waiting.Primary.RemainingPercent == 75 && waiting.Secondary.RemainingPercent == 60 &&
                    waiting.RateLimitsObservedAtUtc == Initial.AddMinutes(30) && waiting.HistoryKey == null && waiting.Error.Contains("받은 값을 표시"),
                    "A restart during a Claude wait asked again or showed the card without its last values.");
                restarted.Now = Initial.AddMinutes(35);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == restarted.Now && restarted.Requests.Count == sent + 2,
                    "The restarted meter did not read again after the wait.");
                restarted.Now = Initial.AddMinutes(38); restarted.Status = 429;
                account.RefreshAsync().GetAwaiter().GetResult();
            }
            // A sign-in replaced while the meter runs (a Claude Code switch synchronized into the slot before a poll) or before it
            // starts inherits neither the reading nor the wait, nor the backoff streak; it asks Claude itself at once.
            restarted.Now = Initial.AddMinutes(39);
            using (ClaudeUsageAccount account = restarted.Create())
            {
                Require(account.RefreshAsync().GetAwaiter().GetResult().RetryAfterUtc == Initial.AddMinutes(40) && restarted.Requests.Count == sent + 3,
                    "The same sign-in did not keep its wait after a restart.");
                restarted.Save("other-token", Initial.AddHours(2)); account.ExpireCachedReading();
                AccountSnapshot other = account.RefreshAsync().GetAwaiter().GetResult();
                Require(restarted.Requests.Count == sent + 4 && restarted.Requests.Last().AccessToken == "other-token" &&
                    other.ErrorKind == AccountErrorKind.RateLimited && other.RetryAfterUtc == Initial.AddMinutes(41) && other.Primary == null &&
                    other.RemoteAccountId == null, "A sign-in replaced after the start inherited the old wait, backoff or reading.");
            }
            restarted.Save("third-token", Initial.AddHours(2)); restarted.Now = Initial.AddMinutes(40);
            using (ClaudeUsageAccount account = restarted.Create())
            {
                AccountSnapshot third = account.RefreshAsync().GetAwaiter().GetResult();
                Require(restarted.Requests.Count == sent + 5 && restarted.Requests.Last().AccessToken == "third-token" &&
                    third.ErrorKind == AccountErrorKind.RateLimited && third.Primary == null, "A sign-in replaced before the start inherited the stored wait.");
            }
            string statePath = Path.Combine(restarted.Root, "meter-usage.json");
            File.WriteAllText(statePath, "{not json");
            restarted.Status = 200; restarted.Now = Initial.AddMinutes(41);
            using (ClaudeUsageAccount account = restarted.Create())
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == restarted.Now, "A damaged meter-usage.json blocked the poll.");
            // Parseable states with damaged parts are ignored as a whole: no exception, no stored reading and no stored wait.
            restarted.Now = Initial.AddMinutes(44); restarted.Status = 429;
            using (ClaudeUsageAccount account = restarted.Create()) account.RefreshAsync().GetAwaiter().GetResult();
            string valid = File.ReadAllText(statePath);
            Func<Action<Dictionary<string, object>>, string> damage = change => {
                Dictionary<string, object> state = Object(valid); change(state); return new JavaScriptSerializer().Serialize(state); };
            Func<Dictionary<string, object>, Dictionary<string, object>> stored = state => (Dictionary<string, object>)state["Reading"];
            restarted.Now = Initial.AddMinutes(45);
            foreach (string text in new[] { "null", "[]", "{\"Reading\":5}",
                damage(state => stored(state)["ResetCredits"] = new object[] { null }), damage(state => stored(state)["ScopedLimits"] = new object[] { null }),
                damage(state => stored(state)["ModelShares"] = new object[] { null }),
                damage(state => ((Dictionary<string, object>)stored(state)["Primary"])["RemainingPercent"] = 500),
                damage(state => stored(state)["Primary"] = "75"), damage(state => state["RetryAtUtc"] = "soon"), damage(state => state["RateLimitStreak"] = -1) })
            {
                File.WriteAllText(statePath, text);
                int before = restarted.Requests.Count;
                using (ClaudeUsageAccount account = restarted.Create())
                {
                    AccountSnapshot value = account.RefreshAsync().GetAwaiter().GetResult();
                    Require(restarted.Requests.Count == before + 1 && value.ErrorKind == AccountErrorKind.RateLimited && value.Primary == null,
                        "A damaged meter-usage.json broke the account or was partly used: " + text);
                }
            }
            File.WriteAllText(statePath, valid);
            int unchanged = restarted.Requests.Count;
            using (ClaudeUsageAccount account = restarted.Create())
            {
                AccountSnapshot value = account.RefreshAsync().GetAwaiter().GetResult();
                Require(restarted.Requests.Count == unchanged && value.ErrorKind == AccountErrorKind.RateLimited && value.Primary.RemainingPercent == 75,
                    "The undamaged state was not restored.");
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
                // A restart during the wait shows what the card showed, not the older own reading.
                using (ClaudeUsageAccount restart = mixdog.Create(null, cache))
                {
                    mixdog.Now = Initial.AddMinutes(5).AddSeconds(10);
                    AccountSnapshot again = restart.RefreshAsync().GetAwaiter().GetResult();
                    Require(mixdog.Requests.Count == polls + 1 && again.ErrorKind == AccountErrorKind.RateLimited && again.Primary.RemainingPercent == 64 &&
                        again.RateLimitsObservedAtUtc == Initial.AddMinutes(5).AddSeconds(-5) && again.RetryAfterUtc == Initial.AddMinutes(6),
                        "A restart during the wait showed an older reading than the card.");
                }
                // Without the running 5-hour window the reading belongs to another account.
                WriteMixdog(cache, MixdogRoute("x", Initial.AddMinutes(5).AddSeconds(30), null, null, 43, "2030-01-09T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(5).AddSeconds(40);
                AccountSnapshot missing = account.RefreshAsync().GetAwaiter().GetResult();
                Require(mixdog.Requests.Count == polls + 1 && missing.Primary != null && missing.Primary.RemainingPercent == 64,
                    "A reading without the running 5-hour window was shown.");
                mixdog.Status = 200; mixdog.Now = Initial.AddMinutes(7).AddSeconds(50);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == mixdog.Now && mixdog.Requests.Count == polls + 2,
                    "An unbound login did not read itself after the wait.");
                WriteMixdog(cache, MixdogRoute("x", Initial.AddMinutes(8), 25, "2030-01-02T15:30:20Z", 40, "2030-01-09T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(8).AddSeconds(10);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == Initial.AddMinutes(8) &&
                    mixdog.Requests.Count == polls + 2, "Binding did not resume after an agreeing reading.");
                // A reading of another week is another account: not shown, and binding starts over.
                WriteMixdog(cache, MixdogRoute("x", Initial.AddMinutes(8).AddSeconds(30), 50, "2030-01-02T15:30:20Z", 43, "2030-01-16T09:00:10Z"));
                mixdog.Now = Initial.AddMinutes(8).AddSeconds(40);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == Initial.AddMinutes(8) &&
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
                twin.Now = Initial.AddMinutes(3);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == twin.Now && twin.Requests.Count == polls + 1,
                    "An ambiguous Mixdog reading replaced the own poll.");
                WriteMixdog(twinCache, MixdogRoute("x", Initial.AddMinutes(3).AddSeconds(20), 25, "2030-01-02T14:10:20Z", 40, "2030-01-09T06:00:10Z"));
                twin.Now = Initial.AddMinutes(4);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == Initial.AddMinutes(3).AddSeconds(20) &&
                    twin.Requests.Count == polls + 1, "An agreeing Mixdog reading was not used.");
                WriteMixdog(twinCache, MixdogRoute("x", Initial.AddMinutes(13).AddSeconds(5), 26, "2030-01-02T14:10:20Z", 40, "2030-01-09T06:00:10Z"));
                twin.Now = Initial.AddMinutes(13).AddSeconds(10);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == twin.Now && twin.Requests.Count == polls + 2,
                    "Mixdog's readings postponed the own refresh past its deadline.");
            }
            // Once a replaced sign-in has read Claude itself, the previous sign-in's wait does not mark Mixdog's reading as throttled.
            Fixture replaced = new Fixture(Path.Combine(root, "mixdog-replaced")); replaced.Save("token-a", Initial.AddHours(2)); replaced.RetryAfter = "0";
            string replacedCache = Path.Combine(replaced.Root, "mixdog-cache.json");
            using (ClaudeUsageAccount account = replaced.Create(null, replacedCache))
            {
                account.RefreshAsync().GetAwaiter().GetResult();
                replaced.Now = Initial.AddMinutes(3); replaced.Status = 429;
                Require(account.RefreshAsync().GetAwaiter().GetResult().RetryAfterUtc == Initial.AddMinutes(5), "The first sign-in was not throttled.");
                replaced.Status = 200; replaced.Save("token-b", Initial.AddHours(2)); replaced.Now = Initial.AddMinutes(3).AddSeconds(10);
                Require(account.RefreshAsync().GetAwaiter().GetResult().RateLimitsObservedAtUtc == replaced.Now, "The replaced sign-in did not read itself.");
                WriteMixdog(replacedCache, MixdogRoute("x", Initial.AddMinutes(3).AddSeconds(20), 25, "2030-01-02T16:00:10Z", 40, "2030-01-09T12:00:10Z"));
                replaced.Now = Initial.AddMinutes(3).AddSeconds(30);
                AccountSnapshot adopted = account.RefreshAsync().GetAwaiter().GetResult();
                Require(adopted.RateLimitsObservedAtUtc == Initial.AddMinutes(3).AddSeconds(20) && adopted.ErrorKind == AccountErrorKind.None &&
                    adopted.RetryAfterUtc == null && String.IsNullOrEmpty(adopted.Error),
                    "Mixdog's reading for a replaced sign-in showed the previous sign-in's wait.");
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

        // The live answer to the meter's own request for an account with two resets: Claude withholds the list.
        private const string WithheldResets = "{\"eligible\":false,\"ineligible_reason\":\"surface\",\"at_limit\":false,\"exhausted\":[],\"grants\":[]," +
            "\"next_grant_id\":null,\"weekly_resets_at\":null,\"cooldown_until\":null,\"event_props\":null}";

        private static void ClaudeSavedResets(string root)
        {
            Func<string, string> usage = block => "{\"five_hour\":{\"utilization\":25,\"resets_at\":\"2030-01-02T16:00:00Z\"},\"seven_day\":{\"utilization\":40,\"resets_at\":\"2030-01-09T12:00:00Z\"},\"cedar_ember\":" + block + "}";
            Func<AccountSnapshot, string> value = snapshot => ResetCreditsText.For(snapshot, Initial.ToLocalTime()).Value;
            Fixture fixture = new Fixture(Path.Combine(root, "saved-resets")); fixture.Save("token", Initial.AddHours(2)); fixture.RetryAfter = "0";
            string path = Path.Combine(fixture.Root, "meter-usage.json");
            fixture.Usage = usage(WithheldResets);
            using (ClaudeUsageAccount account = fixture.Create())
            {
                AccountSnapshot withheld = account.RefreshAsync().GetAwaiter().GetResult();
                Require(withheld.IdentityVerified && !withheld.ResetCreditCount.HasValue && value(withheld) == "초기화권 확인 필요", "A withheld reset list was shown as none.");
            }
            // What versions that took the withheld list for none saved, in the own reading and in the Mixdog reading shown instead.
            Dictionary<string, object> state = Object(File.ReadAllText(path)), reading = (Dictionary<string, object>)state["Reading"];
            reading["ResetCreditCount"] = 0; reading["ResetCreditsNote"] = "초기화권은 claude.ai의 설정 → 사용량에서 사용합니다."; reading.Remove("ResetCreditsCheckedAtUtc");
            state["Shown"] = new Dictionary<string, object>(reading);
            File.WriteAllText(path, new JavaScriptSerializer().Serialize(state));
            fixture.Now = Initial.AddMinutes(1);
            using (ClaudeUsageAccount account = fixture.Create())
            {
                int polls = fixture.Requests.Count;
                AccountSnapshot old = account.RefreshAsync().GetAwaiter().GetResult();
                Require(fixture.Requests.Count == polls && old.Primary.RemainingPercent == 75 && !old.ResetCreditCount.HasValue && old.ResetCreditsNote == null && value(old) == "초기화권 확인 필요",
                    "An old saved zero came back as none.");
                fixture.Now = Initial.AddMinutes(3); fixture.Status = 429;
                AccountSnapshot limited = account.RefreshAsync().GetAwaiter().GetResult();
                Require(limited.ErrorKind == AccountErrorKind.RateLimited && limited.Primary.RemainingPercent == 75 && !limited.ResetCreditCount.HasValue, "Throttling turned an old saved zero into none.");
                fixture.Status = 200; fixture.Now = Initial.AddMinutes(6); fixture.Usage = usage("{\"eligible\":true,\"ineligible_reason\":null,\"grants\":[]}");
                Require(value(account.RefreshAsync().GetAwaiter().GetResult()) == "초기화권 없음", "A listed none was not shown.");
            }
            string cache = Path.Combine(fixture.Root, "mixdog-cache.json");
            WriteMixdog(cache, MixdogRoute("x", Initial.AddMinutes(7), 25, "2030-01-02T16:00:10Z", 40, "2030-01-09T12:00:10Z"));
            fixture.Now = Initial.AddMinutes(7).AddSeconds(5);
            foreach (bool shared in new[] { false, true })
                using (ClaudeUsageAccount account = fixture.Create(null, shared ? cache : null))
                {
                    AccountSnapshot none = account.RefreshAsync().GetAwaiter().GetResult();
                    Require(none.RateLimitsObservedAtUtc == Initial.AddMinutes(shared ? 7 : 6) && none.ResetCreditCount == 0 && value(none) == "초기화권 없음" &&
                        none.ResetCreditsCheckedAtUtc.Value.ToUniversalTime() == Initial.AddMinutes(6), "A listed none or its own time was lost by a restart or a Mixdog reading.");
                }
            using (ClaudeUsageAccount account = fixture.Create())
            {
                fixture.Now = Initial.AddMinutes(10); fixture.Usage = usage("{\"eligible\":true,\"grants\":[{\"resets_left\":1,\"ends_at\":\"2030-01-09T00:00:00Z\",\"clears\":[\"five_hour\",\"seven_day\"]}]}");
                Require(account.RefreshAsync().GetAwaiter().GetResult().ResetCreditCount == 1, "A new reset was not read.");
                fixture.Now = Initial.AddMinutes(13); fixture.Usage = usage(WithheldResets);
                AccountSnapshot kept = account.RefreshAsync().GetAwaiter().GetResult();
                Require(kept.RateLimitsObservedAtUtc == fixture.Now && kept.ResetCreditCount == 1 && kept.ResetCreditsCheckedAtUtc == Initial.AddMinutes(10), "An answer without the list replaced the last list.");
            }
            fixture.Now = Initial.AddMinutes(14);
            using (ClaudeUsageAccount account = fixture.Create())
            {
                ResetCreditInfo restored = account.RefreshAsync().GetAwaiter().GetResult().ResetCredits.Single();
                Require(restored.Title == "전체 초기화" && restored.Clears.SequenceEqual(new[] { "five_hour", "seven_day" }) && restored.ExpiresAt.Value.Kind == DateTimeKind.Local &&
                    restored.ExpiresAt.Value.ToUniversalTime() == new DateTime(2030, 1, 9, 0, 0, 0, DateTimeKind.Utc), "A saved reset lost its name, scope or local expiry.");
                fixture.Save("other-token", Initial.AddHours(2)); fixture.Account = AccountB;
                Require(!account.RefreshAsync().GetAwaiter().GetResult().ResetCreditCount.HasValue, "Another account inherited the last reset list.");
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
                    account.RefreshAsync().GetAwaiter().GetResult().ErrorKind == AccountErrorKind.LoginRequired &&
                    !File.Exists(Path.Combine(login.Root, "meter-usage.json")), "Logout kept the sign-in or its last reading.");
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
                PlanType = "max", PlanTier = "5x", Primary = new RateWindow { Name = "5시간 한도", DurationMinutes = 300, RemainingPercent = 75 },
                Secondary = new RateWindow { Name = "주간 한도", DurationMinutes = 10080, RemainingPercent = 60 }, UpdatedAt = Initial,
                ResetCreditCount = 2, ResetCredits = new List<ResetCreditInfo> { new ResetCreditInfo { ExpiresAt = DateTime.Now.AddDays(3) }, new ResetCreditInfo { ExpiresAt = DateTime.Now.AddDays(3) } },
                Subscription = new AccountSubscriptionInfo { Date = DateTime.Today.AddDays(10), Kind = "renewal", CheckedAt = DateTime.UtcNow },
                ModelShares = new List<ModelUsageShare> { new ModelUsageShare { Name = "Sonnet", Percent = 62 }, new ModelUsageShare { Name = "Opus", Percent = 30 }, new ModelUsageShare { Name = "Haiku", Percent = 8 } },
                ScopedLimits = new List<RateWindow> { new RateWindow { Name = "Fable", UsedPercent = 2, RemainingPercent = 98, DurationMinutes = 10080, ResetsAt = DateTime.Now.AddDays(3).AddHours(2) } },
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
            AntigravityCard(window, dashboard, controller, second);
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
            FrameworkElement scopedFullHost = (FrameworkElement)window.FindName("Account2ScopedLimit"), scopedCompactHost = (FrameworkElement)window.FindName("CompactAccount2ScopedLimit");
            TextBlock scopedFullValue = (TextBlock)window.FindName("Account2ScopedLimitValue"), scopedCompactValue = (TextBlock)window.FindName("CompactAccount2ScopedLimitValue");
            Canvas weeklyGauge = (Canvas)window.FindName("CompactAccount2SecondaryGauge");
            Require(((TextBlock)window.FindName("Account2Identity")).Text.EndsWith("·  Max 5x") && ((TextBlock)window.FindName("CompactAccount2Identity")).Text.EndsWith("· Max 5x"),
                "The Claude plan label lacks the Max level.");
            string fullTip = (string)scopedFullHost.ToolTip, compactTip = (string)scopedCompactHost.ToolTip, gaugeTip = (string)weeklyGauge.ToolTip;
            Require(scopedFullHost.Visibility == Visibility.Visible && !(scopedFullHost is Border) && scopedFullValue.Text == "Fable 98%" &&
                !scopedFullValue.Text.Contains("사용") && fullTip != null && fullTip.StartsWith("Fable 주간 한도 98% 남음 · 초기화 ") && !fullTip.Contains("사용") &&
                window.FindName("Account2ScopedLimitBar") == null && window.FindName("CompactAccount2ScopedLimitBar") == null &&
                ((FrameworkElement)window.FindName("Account1ScopedLimit")).Visibility == Visibility.Hidden &&
                ((FrameworkElement)window.FindName("CompactAccount1ScopedLimit")).Visibility == Visibility.Collapsed,
                "The full-mode Fable label did not show remaining %, kept the old chip/bar, showed on an account without it, or broke row alignment.");
            // In widget mode Fable sits directly beneath the untouched single weekly ring with no arc/bar, no separate reset time and no separate layout item.
            FrameworkElement countdownGrid = (FrameworkElement)((FrameworkElement)((FrameworkElement)window.FindName("CompactAccount2PrimaryTimeBar")).Parent).Parent;
            FrameworkElement countdownBox = (FrameworkElement)countdownGrid.Parent;
            double boxLabelSize = ((TextBlock)window.FindName("CompactAccount2PrimaryTimeName")).FontSize;
            Require(scopedCompactHost.Visibility == Visibility.Visible && !(scopedCompactHost is Border) &&
                ReferenceEquals(scopedCompactHost.Parent, weeklyGauge.Parent) &&
                !countdownBox.IsAncestorOf(scopedCompactHost) && ((Grid)countdownGrid).RowDefinitions.Count == 3 &&
                weeklyGauge.Children.Count == 4 &&
                scopedCompactValue.Text == "Fable 98%" && !scopedCompactValue.Text.Contains("사용") &&
                scopedCompactValue.FontSize >= boxLabelSize &&
                scopedCompactValue.FontSize < ((TextBlock)window.FindName("CompactAccount2PrimaryValue")).FontSize &&
                compactTip != null && compactTip.StartsWith("Fable 주간 한도 98% 남음 · 초기화 ") && !compactTip.Contains("사용") &&
                gaugeTip != null && gaugeTip.Contains("Fable 주간 한도 98% 남음 · 초기화 ") && !gaugeTip.Contains("사용"),
                "The widget Fable label must sit beneath the single weekly ring with remaining %, readable >=8pt text, no arc/bar, and shared reset time in the weekly tooltip.");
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
            Require(scopedFullHost.Visibility == Visibility.Collapsed && scopedFullValue.Text.Length == 0 && scopedFullHost.ToolTip == null &&
                scopedCompactHost.Visibility == Visibility.Collapsed && scopedCompactValue.Text.Length == 0 && scopedCompactHost.ToolTip == null &&
                !Convert.ToString(weeklyGauge.ToolTip).Contains("Fable") &&
                ((FrameworkElement)window.FindName("Account1ScopedLimit")).Visibility == Visibility.Collapsed,
                "An account without a model limit kept the previous Fable label/tooltip, or its neighbour kept the reserved space.");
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
                Require(((DashboardLayoutView)layout).Tiles(true).All(tile => tile.ContentItems().All(item => item.Id != "scoped")),
                    "A separate scoped layout item remained in the widget card.");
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

        // The card pages through model families with its own arrows (default Gemini); the stored reading keeps the default family.
        private static void AntigravityCard(Window window, Type dashboard, object controller, object view)
        {
            MethodInfo update = dashboard.GetMethod("UpdateAccount", Private);
            object state = view.GetType().GetField("State").GetValue(view);
            Type stateType = state.GetType();
            List<QuotaGroup> groups = new List<QuotaGroup> {
                new QuotaGroup { Name = "Gemini", Primary = new RateWindow { Name = "5시간 한도", DurationMinutes = 300, RemainingPercent = 40, ResetsAt = DateTime.Now.AddHours(2) },
                    Secondary = new RateWindow { Name = "주간 한도", DurationMinutes = 10080, RemainingPercent = 75, ResetsAt = DateTime.Now.AddDays(3) } },
                new QuotaGroup { Name = "Claude·GPT", Primary = new RateWindow { Name = "5시간 한도", DurationMinutes = 300, RemainingPercent = 100 },
                    Secondary = new RateWindow { Name = "주간 한도", DurationMinutes = 10080, RemainingPercent = 100 } } };
            AccountSnapshot reading = new AccountSnapshot { ProviderId = "antigravity", IsAuthenticated = true, Email = "person@example.test", PlanType = "Google AI Pro",
                UpdatedAt = Initial, QuotaGroups = groups, Primary = groups[0].Primary, Secondary = groups[0].Secondary, ResetCreditCount = 0,
                ResetCreditsNote = "Antigravity는 한도 초기화권을 제공하지 않습니다.", UsageUnit = UsageHistoryStats.WeeklyPercentUnit };
            stateType.GetField("LastSnapshot").SetValue(state, reading);
            update.Invoke(controller, new[] { view, reading });
            Func<string, string> text = name => ((TextBlock)window.FindName(name)).Text;
            Func<string, bool> shown = name => ((FrameworkElement)window.FindName(name)).Visibility == Visibility.Visible;
            Require(shown("Account2QuotaGroupBar") && shown("CompactAccount2QuotaGroupBar") && text("Account2QuotaGroupName") == "Gemini 1/2" &&
                text("CompactAccount2QuotaGroupName") == "Gemini 1/2" && text("Account2PrimaryValue") == "40%" && text("Account2Identity").Contains("Google AI Pro") &&
                text("Account2TitleText").StartsWith("▲ Antigravity") && !shown("Account2CodexLoginButton") && !shown("CompactAccount2CodexLoginButton") &&
                text("Account2SubscriptionValue") == DashboardController.ManualSubscriptionChipText &&
                text("CompactAccount2SubscriptionValue") == DashboardController.ManualSubscriptionChipText,
                "The Antigravity card does not open on the default family with paging, or offers switching / the Chrome bridge.");
            ((Button)window.FindName("Account2QuotaGroupNext")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(text("Account2QuotaGroupName") == "Claude·GPT 2/2" && text("CompactAccount2QuotaGroupName") == "Claude·GPT 2/2" &&
                text("Account2PrimaryValue") == "100%" && text("Account2PrimaryReset") == DashboardController.UnusedResetText &&
                text("CompactAccount2PrimaryTimeValue") == "사용 전" && ((AccountSnapshot)stateType.GetField("LastSnapshot").GetValue(state)).Primary.RemainingPercent == 40,
                "The next arrow did not show the other family's limits, or changed the stored default reading.");
            ((Button)window.FindName("CompactAccount2QuotaGroupNext")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(text("Account2QuotaGroupName") == "Gemini 1/2" && text("Account2PrimaryValue") == "40%", "Paging did not wrap around.");
            ((Button)window.FindName("Account2QuotaGroupPrevious")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            update.Invoke(controller, new[] { view, reading });
            Require(text("Account2QuotaGroupName") == "Claude·GPT 2/2", "A refresh reset the family the person chose.");
            AccountSnapshot single = reading.ShallowCopy();
            single.QuotaGroups = groups.Take(1).ToList();
            update.Invoke(controller, new[] { view, single });
            Require(!shown("Account2QuotaGroupBar") && !shown("CompactAccount2QuotaGroupBar") && text("Account2PrimaryValue") == "40%",
                "A single family still shows paging arrows.");
            AccountSnapshot claude = new AccountSnapshot { ProviderId = "claude", IsAuthenticated = true, Email = "person@example.test", UpdatedAt = Initial,
                Primary = new RateWindow { Name = "5시간 한도", DurationMinutes = 300, RemainingPercent = 100 },
                Secondary = new RateWindow { Name = "주간 한도", DurationMinutes = 10080, RemainingPercent = 100 } };
            update.Invoke(controller, new[] { view, claude });
            Require(text("Account2PrimaryReset") == "초기화 정보 없음" && text("CompactAccount2PrimaryTimeValue") == "정보 없음" &&
                !shown("Account2QuotaGroupBar"), "Another provider's limit without a reset instant took Antigravity's first-use wording.");
            stateType.GetField("LastSnapshot").SetValue(state, null);
            stateType.GetField("QuotaGroupIndex").SetValue(state, 0);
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
            foreach (string name in new[] { "SubscriptionValue", "LoginButton", "LogoutButton", "HistoryButton" })
                Require(text("Account1" + name) == text("Account2" + name), "Codex and Claude show different text in " + name + ": " + text("Account1" + name) + " / " + text("Account2" + name));
            foreach (string name in new[] { "SubscriptionValue", "CodexLoginButton", "HistoryButton" })
                Require(text("CompactAccount1" + name) == text("CompactAccount2" + name), "Compact Codex and Claude differ in " + name + ".");
            // Only Claude can tell where its unknown resets are listed.
            Require(text("Account1ResetCreditsValue") == "초기화권 정보 없음" && text("CompactAccount1ResetValue") == "초기화권 정보 없음" &&
                text("Account2ResetCreditsValue") == "초기화권 확인 필요" && text("Account2ResetCreditsDetail") == "claude.ai 설정 → 사용량에서 확인" &&
                text("CompactAccount2ResetValue") == "초기화권 확인 필요" && Convert.ToString(((TextBlock)window.FindName("CompactAccount2ResetValue")).ToolTip).Contains("claude.ai 설정 → 사용량에서 확인") && text("Account2SubscriptionValue") == DashboardController.SubscriptionChipText &&
                ((TextBlock)window.FindName("Account2SubscriptionValue")).ToolTip.ToString().EndsWith("클릭하여 크롬 열기 · 탬퍼몽키 연결 스크립트 최초 1회 설치") &&
                ((TextBlock)window.FindName("Account1SubscriptionValue")).ToolTip.ToString() == ((TextBlock)window.FindName("Account2SubscriptionValue")).ToolTip.ToString(),
                "Missing Claude data does not use the Codex missing-data texts and Chrome guidance.");
            AccountSnapshot listedCodex = missing("codex"), oldClaude = missing("claude"); listedCodex.ResetCreditCount = oldClaude.ResetCreditCount = 0;
            Require(ResetCreditsText.For(listedCodex, DateTime.Now).Value == "초기화권 없음" && ResetCreditsText.For(oldClaude, DateTime.Now).Value == "초기화권 확인 필요",
                "A Codex count of 0 changed its meaning, or a Claude 0 without a list became none.");
            update.Invoke(controller, new object[] { claude, new AccountSnapshot { ProviderId = "claude" } });
            Require(((TextBlock)window.FindName("CompactAccount2ResetValue")).ToolTip == null && ((TextBlock)window.FindName("Account2ResetCreditsValue")).ToolTip == null,
                "A signed-out card kept the reset tooltip.");
            update.Invoke(controller, new object[] { claude, missing("claude") });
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

        private static void ClaudeResetCredits()
        {
            DateTime now = new DateTime(2030, 1, 2, 3, 0, 0, DateTimeKind.Utc);
            Func<string, ResetInventory> parse = block => ClaudeResets.Parse(Object(block), now);
            Func<string, string, string> grant = (left, rest) => "{\"resets_left\":" + left + (rest.Length == 0 ? "" : ",") + rest + "}";
            string good = grant("2", "\"label\":\"Full reset\",\"starts_at\":\"2030-01-01T00:00:00Z\",\"ends_at\":\"2030-01-05T16:00:00+00:00\",\"paused\":false");
            string soon = grant("1", "\"ends_at\":\"2030-01-04T00:00:00Z\"");
            string[] unusable = { grant("1", "\"paused\":true"), grant("1", "\"starts_at\":\"2030-01-03T00:00:00Z\"") };
            string[] usedUp = { grant("0", ""), grant("1", "\"ends_at\":\"2030-01-01T00:00:00Z\"") };
            string[] unreadable = { grant("\"many\"", ""), grant("-1", ""), grant("1.5", ""), grant("1", "\"ends_at\":\"next tuesday\""), grant("1", "\"ends_at\":\"2030-01-05T16:00:00\""),
                grant("1", "\"ends_at\":\"9999-12-31T00:00:00Z\""), grant("1", "\"starts_at\":5"), grant("1", "\"paused\":\"no\""), "null", "[]", "\"x\"" };
            ResetInventory mixed = parse("{\"eligible\":true,\"grants\":[" + String.Join(",", new[] { good, soon }.Concat(unusable).Concat(usedUp).Concat(unreadable)) + "]}");
            Require(mixed.Credits.Count == 3 && mixed.CheckedAtUtc == now && mixed.Note == null && mixed.Credits.All(c => c.ExpiresAt.Value.Kind == DateTimeKind.Local) &&
                mixed.Credits.Min(c => c.ExpiresAt.Value) == new DateTime(2030, 1, 4, 0, 0, 0, DateTimeKind.Utc).ToLocalTime() && mixed.Credits.Count(c => c.Title == "Full reset") == 2,
                "Started, unpaused, unexpired grants were not counted, or lost their label or local expiry.");
            Require(parse("{\"eligible\":false,\"ineligible_reason\":\"surface\",\"grants\":[" + good + "]}").Credits.Count == 2, "A surface-ineligible inventory was zeroed.");
            Require(parse("{\"eligible\":false,\"ineligible_reason\":\"tier\",\"grants\":[" + good + "]}").Note.Contains("(tier)") &&
                parse("{\"eligible\":false,\"ineligible_reason\":\"<b>\\n\",\"grants\":[" + good + "]}").Note == null, "Another ineligibility reason was hidden, or arbitrary text shown.");

            // None only when Claude lists this person's resets; every other empty answer is unknown.
            foreach (string none in new[] { "{\"eligible\":true,\"ineligible_reason\":null,\"grants\":[]}", "{\"eligible\":false,\"ineligible_reason\":\"no_grant\",\"grants\":[]}",
                "{\"eligible\":false,\"ineligible_reason\":\"surface\",\"grants\":[" + String.Join(",", usedUp) + "]}" })
                Require(parse(none) != null && parse(none).Credits.Count == 0, "A listed none was not recognized: " + none);
            foreach (string unknown in new[] { WithheldResets, "{}", "{\"grants\":[]}", "{\"eligible\":true}", "{\"grants\":{}}", "{\"eligible\":true,\"grants\":\"x\"}",
                "{\"eligible\":\"yes\",\"grants\":[]}", "{\"eligible\":true,\"grants\":[{\"resets_left\":51}]}", "{\"eligible\":true,\"grants\":[{\"resets_left\":2000000000}]}",
                "{\"eligible\":true,\"grants\":[" + String.Join(",", Enumerable.Repeat(usedUp[0], 51)) + "]}", "{\"eligible\":false,\"ineligible_reason\":\"surface\",\"grants\":[" + unusable[0] + "]}" }
                .Concat(new[] { "config_off", "tier", "seat", "mobile", "cli_version", "tenure", "other_experiment", "unavailable", "unknown", "region" }
                    .Select(reason => "{\"eligible\":false,\"ineligible_reason\":\"" + reason + "\",\"grants\":[]}"))
                .Concat(unreadable.Select(item => "{\"eligible\":true,\"grants\":[" + item + "]}")).Concat(new[] { "{\"eligible\":false,\"grants\":[" + usedUp[0] + "," + unreadable[0] + "]}" }))
                Require(parse(unknown) == null, "An absent, withheld or unreadable inventory became a count: " + unknown);
            foreach (string body in new[] { "{}", "{\"cedar_ember\":null}", "{\"cedar_ember\":\"x\"}", "{\"cedar_ember\":" + WithheldResets + "}" })
            {
                AccountSnapshot snapshot = new AccountSnapshot { ProviderId = "claude", ResetCreditCount = 0, ResetCreditsCheckedAtUtc = now };
                ClaudeUsageAccount.ApplyResetCredits(snapshot, Object(body), now);
                Require(!snapshot.ResetCreditCount.HasValue && !snapshot.ResetCreditsCheckedAtUtc.HasValue && snapshot.ResetCredits.Count == 0, "An unknown answer kept a count: " + body);
            }

            // The windows a reset refills name it; its type is always "full".
            Func<string, string> name = rest => parse("{\"grants\":[" + grant("1", rest) + "]}").Credits[0].Title;
            Require(name("\"clears\":[\"five_hour\",\"seven_day\",\"seven_day_overage_included\"],\"label\":\"x\"") == "전체 초기화" && name("\"clears\":[\"seven_day_overage_included\"]") == "Fable 초기화" &&
                name("\"type\":\"full\",\"clears\":[\"five_hour\",\"seven_day_overage_included\"]") == "Fable 초기화" && name("\"clears\":[\"five_hour\"]") == "5시간 초기화" &&
                name("\"clears\":[\"five_hour\",\"new_window\"],\"label\":\" New\\n reset \"") == "New reset" && name("\"label\":\"" + new string('L', 500) + "\"").Length == 120 && name("\"clears\":\"seven_day\",\"label\":7") == null,
                "Reset names do not follow the windows they refill.");

            // One list, earliest first; resets leave it at their own expiry, and an emptied list is unknown again.
            Func<ResetInventory, ResetInventory, DateTime, ResetCreditsText> show = (own, chrome, at) => ResetCreditsText.For(new AccountSnapshot { ProviderId = "claude", ChromeResets = chrome,
                ResetCredits = own == null ? null : own.Credits, ResetCreditCount = own == null ? (int?)null : own.Credits.Count, ResetCreditsCheckedAtUtc = own == null ? (DateTime?)null : own.CheckedAtUtc,
                ResetCreditsNote = own == null ? null : own.Note }, at.ToLocalTime());
            Func<DateTime, string, string> clock = (utc, format) => utc.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);
            DateTime first = new DateTime(2030, 1, 4, 0, 0, 0, DateTimeKind.Utc), second = new DateTime(2030, 1, 5, 16, 0, 0, DateTimeKind.Utc);
            ResetInventory listed = parse("{\"eligible\":true,\"grants\":[" + good + "," + soon + "," + grant("1", "\"clears\":[\"seven_day_overage_included\"]") + "]}");
            ResetCreditsText text = show(listed, null, now);
            Require(text.Value == "초기화권 4개 보유" && text.Detail == "최근 만료 " + clock(first, "MM'/'dd HH:mm") + " · 1일 21시간 남음" && text.Compact == "초기화권 4개 · 1일 21시간 남음" &&
                text.ToolTip == "초기화권 · " + clock(first, "MM'/'dd HH:mm") + " 만료\nFull reset 2개 · " + clock(second, "MM'/'dd HH:mm") + " 만료\nFable 초기화 · 만료일 정보 없음\n" +
                    "   Fable 한도만 다시 채웁니다. 주간 한도 전체는 채우지 않습니다.\nclaude.ai 설정 → 사용량에서 사용합니다.\n미터기 조회로 " + clock(now, "M'/'d HH:mm") + " 마지막 확인",
                "The reset list is not named, ordered or dated: " + text.Detail + " / " + text.ToolTip);
            Require(show(listed, null, first).Count == 3 && show(listed, null, second.AddSeconds(-1)).Count == 3 && show(listed, null, second).Count == 1, "Resets did not leave the list at their expiry.");
            ResetInventory one = parse("{\"eligible\":true,\"grants\":[" + soon + "]}"), empty = parse("{\"eligible\":true,\"grants\":[]}");
            Require(show(one, null, first).Value == "초기화권 확인 필요" && !show(one, null, first).Count.HasValue && show(one, null, first).ToolTip.EndsWith(" 마지막 확인") &&
                show(empty, null, first.AddYears(1)).Value == "초기화권 없음", "An expired list became none, or a listed none became unknown.");

            // The newer list wins whichever side read it; an unknown answer of the meter's own request never hides Chrome's.
            empty.CheckedAtUtc = now.AddMinutes(-1);
            Require(show(null, one, now).Count == 1 && show(null, one, now).ToolTip.Contains("\nChrome에서 ") && show(empty, one, now).Count == 1 && show(one, empty, now).Count == 1 &&
                show(one, empty, now).ToolTip.Contains("미터기 조회로") && show(null, empty, now).Count == 0, "The newer reset list did not win.");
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
