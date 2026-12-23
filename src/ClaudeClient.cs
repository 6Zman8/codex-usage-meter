using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CodexUsageMeter
{
    internal sealed class ClaudeRequest
    {
        internal string Url, Method = "GET", AccessToken, Body, ContentType = "application/x-www-form-urlencoded";
        // Other providers reuse the transport with their own client identification and without Anthropic headers.
        internal string UserAgent;
        internal bool Anthropic = true;
    }

    internal sealed class ClaudeResponse
    {
        internal int Status;
        internal string Body, RetryAfter;
    }

    // Claude Code's own browser sign-in (OAuth PKCE with a loopback callback), run by the meter itself
    // so no Claude Code installation is needed. Same request shape as Claude Code and Mixdog.
    internal sealed class ClaudeLoopbackLogin : IDisposable
    {
        internal const string AuthorizeEndpoint = "https://claude.com/cai/oauth/authorize";
        internal const string Scope = "org:create_api_key user:profile user:inference user:sessions:claude_code user:mcp_servers user:file_upload";
        private readonly string _callbackPath, _product;
        private readonly List<TcpListener> _listeners = new List<TcpListener>();
        internal readonly string State = RandomText(), Verifier = RandomText(), RedirectUri, AuthorizeUrl;

        internal ClaudeLoopbackLogin(string clientId) : this("Claude", "/callback", (redirect, challenge, state) =>
            AuthorizeEndpoint + "?code=true&client_id=" + Uri.EscapeDataString(clientId) + "&response_type=code&redirect_uri=" +
            Uri.EscapeDataString(redirect) + "&scope=" + Uri.EscapeDataString(Scope) + "&code_challenge=" + challenge +
            "&code_challenge_method=S256&state=" + state) { }

        // authorizeUrl(redirectUri, S256 challenge, state) builds the product's own authorize request.
        internal ClaudeLoopbackLogin(string product, string callbackPath, Func<string, string, string, string> authorizeUrl)
        {
            _product = product; _callbackPath = callbackPath;
            TcpListener first = new TcpListener(IPAddress.Loopback, 0);
            first.Start(); _listeners.Add(first);
            int port = ((IPEndPoint)first.LocalEndpoint).Port;
            // Browsers may try IPv6 localhost first; IPv4 alone stays a working fallback.
            try { TcpListener v6 = new TcpListener(IPAddress.IPv6Loopback, port); v6.Start(); _listeners.Add(v6); }
            catch (SocketException) { }
            RedirectUri = "http://localhost:" + port.ToString(CultureInfo.InvariantCulture) + callbackPath;
            string challenge;
            using (SHA256 hash = SHA256.Create()) challenge = Base64Url(hash.ComputeHash(Encoding.ASCII.GetBytes(Verifier)));
            AuthorizeUrl = authorizeUrl(RedirectUri, challenge, State);
        }

        // Waits for the matching browser callback. The page answers after the exchange so it shows the true outcome.
        internal async Task ReceiveAsync(Func<string, Task> exchange, CancellationToken cancellation)
        {
            using (cancellation.Register(Dispose))
            {
                Task<TcpClient>[] pending = _listeners.Select(listener => listener.AcceptTcpClientAsync()).ToArray();
                while (true)
                {
                    Task<TcpClient> accepted = await Task.WhenAny(pending).ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                    int index = Array.IndexOf(pending, accepted);
                    TcpClient client = await accepted.ConfigureAwait(false);
                    pending[index] = _listeners[index].AcceptTcpClientAsync();
                    using (client)
                    {
                        Dictionary<string, string> query = await ReadQueryAsync(client, _callbackPath, cancellation).ConfigureAwait(false);
                        if (query == null) { await RespondAsync(client, 404, "찾을 수 없는 주소입니다.").ConfigureAwait(false); continue; }
                        string state, code;
                        query.TryGetValue("state", out state); query.TryGetValue("code", out code);
                        if (state != State)
                        {
                            await RespondAsync(client, 400, "이 로그인 요청과 맞지 않는 응답입니다. 미터기에서 다시 연결해 주세요.").ConfigureAwait(false);
                            continue;
                        }
                        Exception failure = null;
                        if (String.IsNullOrEmpty(code))
                            failure = new AccountProviderException(AccountErrorKind.LoginRequired, "브라우저에서 " + _product + " 로그인을 승인하지 않았습니다. 다시 연결해 주세요.");
                        else
                        {
                            try { await exchange(code).ConfigureAwait(false); }
                            catch (Exception error) { failure = error; }
                        }
                        await RespondAsync(client, failure == null ? 200 : 500, failure == null
                            ? _product + " 연결을 마쳤습니다. 이 창을 닫고 미터기로 돌아가세요."
                            : _product + " 연결을 마치지 못했습니다. 미터기의 안내를 확인해 주세요.").ConfigureAwait(false);
                        if (failure != null) throw failure;
                        return;
                    }
                }
            }
        }

        private static async Task<Dictionary<string, string>> ReadQueryAsync(TcpClient client, string callbackPath, CancellationToken cancellation)
        {
            byte[] buffer = new byte[8192];
            int length = 0;
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                // A browser's idle speculative connection must not hold up the real callback.
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using (timeout.Token.Register(client.Close))
                try
                {
                    NetworkStream stream = client.GetStream();
                    while (length < buffer.Length && Encoding.ASCII.GetString(buffer, 0, length).IndexOf("\r\n", StringComparison.Ordinal) < 0)
                    {
                        int count = await stream.ReadAsync(buffer, length, buffer.Length - length).ConfigureAwait(false);
                        if (count == 0) break;
                        length += count;
                    }
                }
                catch (IOException) { return null; }
                catch (ObjectDisposedException) { return null; }
                catch (InvalidOperationException) { return null; }
            }
            string[] parts = Encoding.ASCII.GetString(buffer, 0, length).Split(new[] { "\r\n" }, StringSplitOptions.None)[0].Split(' ');
            if (parts.Length != 3 || parts[0] != "GET") return null;
            string target = parts[1];
            int mark = target.IndexOf('?');
            if ((mark < 0 ? target : target.Substring(0, mark)) != callbackPath) return null;
            Dictionary<string, string> query = new Dictionary<string, string>(StringComparer.Ordinal);
            if (mark >= 0)
                foreach (string pair in target.Substring(mark + 1).Split('&'))
                {
                    int equals = pair.IndexOf('=');
                    if (equals > 0) query[Decode(pair.Substring(0, equals))] = Decode(pair.Substring(equals + 1));
                }
            return query;
        }

        private static async Task RespondAsync(TcpClient client, int status, string message)
        {
            byte[] body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=\"utf-8\"><title>코덱스 미터기</title>" +
                "<body style=\"font-family:sans-serif;padding:48px\"><h2>" + WebUtility.HtmlEncode(message) + "</h2></body>");
            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status.ToString(CultureInfo.InvariantCulture) + (status == 200 ? " OK" : " Error") +
                "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) +
                "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
            // A browser that already left does not change the sign-in result.
            try
            {
                NetworkStream stream = client.GetStream();
                await stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
                await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private static string Decode(string value) { return Uri.UnescapeDataString(value.Replace('+', ' ')); }
        private static string Base64Url(byte[] bytes) { return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        private static string RandomText()
        {
            byte[] bytes = new byte[32];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        public void Dispose() { foreach (TcpListener listener in _listeners) listener.Stop(); }
    }

    internal sealed class ClaudeUsageAccount : IUsageAccount
    {
        // Public implementation reference (not an official quota API):
        // steipete/CodexBar, f66d18fc6fbb85c7df056bdeef56992de0619038,
        // Sources/CodexBarCore/Providers/Claude/ClaudeOAuth/ClaudeOAuthCredentials.swift.
        internal const string TokenEndpoint = "https://platform.claude.com/v1/oauth/token";
        internal const string OAuthClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
        internal const string ProfileEndpoint = "https://api.anthropic.com/api/oauth/profile";
        // cedar_ember=1 adds the reset-credit inventory to the same usage response (still one request per poll).
        internal const string UsageEndpoint = "https://api.anthropic.com/api/oauth/usage?cedar_ember=1";
        private const int MaximumResets = 50;
        private const int MaximumBytes = 1024 * 1024;
        // One usage request per three 60-second ticks. Polled every minute, the usage endpoint answered 429 within 7-30 minutes,
        // again and again; at this pace it held. Under 180 s so tick jitter never skips a poll and the tray/widget 3-minute
        // staleness never trips between polls.
        internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(170);
        // The usage endpoint throttles with 429 and Retry-After: 0; other clients of the same account (Mixdog) may poll it too.
        private static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(2), MaximumBackoff = TimeSpan.FromMinutes(10);
        // A shared reading older than this is not used; the meter's own poll is then due anyway.
        private static readonly TimeSpan SharedMaximumAge = TimeSpan.FromMinutes(10);
        // Shared readings replace own polls for at most this long, so the own reading and its extras are read again.
        internal static readonly TimeSpan OwnRefreshInterval = TimeSpan.FromMinutes(10);
        // The plan can change under the same sign-in (an upgrade keeps the token); the profile is read again this often.
        internal static readonly TimeSpan PlanRefreshInterval = TimeSpan.FromHours(1);
        // Reset instants identify an account only approximately (weekly resets are hour-aligned, with jitter).
        private static readonly TimeSpan ResetTolerance = TimeSpan.FromMinutes(2), AgreementWindow = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan FiveHours = TimeSpan.FromHours(5);
        // Latest own verified reading per profile, so a shared reading that fits two meter slots is refused.
        private static readonly Dictionary<string, AccountSnapshot> Verified = new Dictionary<string, AccountSnapshot>(StringComparer.OrdinalIgnoreCase);
        private readonly string _sharedPath;
        private bool _manual;
        // _ownGood is the meter's own last verified reading; _sharedAccount is the Mixdog account bound to it.
        private AccountSnapshot _ownGood;
        private string _sharedAccount;
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private readonly Func<ClaudeRequest, CancellationToken, Task<ClaudeResponse>> _transport;
        private readonly Func<DateTime> _now;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private CancellationTokenSource _loginCancellation;
        private Task _login;
        private string _loginUrl;
        private DateTime _retryAt, _nextPoll;
        // The sign-in the slot held when the server asked for the current wait.
        private string _retryCredentialHash;
        private int _rateLimitStreak;
        private AccountSnapshot _lastGood;
        private string _lastGoodCredentials;
        private string _terminalCredentials;
        private AccountProviderException _terminalError;
        private bool _disposed;

        public AccountProvider Provider { get { return AccountProviders.Claude; } }
        public string ProfileRoot { get; private set; }
        public event EventHandler AccountChanged;

        internal ClaudeUsageAccount(string profileRoot) : this(profileRoot, SendAsync, () => DateTime.UtcNow, MixdogUsageShare.DefaultPath) { }
        internal ClaudeUsageAccount(string profileRoot, Func<ClaudeRequest, CancellationToken, Task<ClaudeResponse>> transport, Func<DateTime> now)
            : this(profileRoot, transport, now, null) { }
        internal ClaudeUsageAccount(string profileRoot, Func<ClaudeRequest, CancellationToken, Task<ClaudeResponse>> transport, Func<DateTime> now, string sharedPath)
        { ProfileRoot = Path.GetFullPath(profileRoot); _transport = transport; _now = now; _sharedPath = sharedPath; RestoreState(); }

        private sealed class Credentials
        {
            internal string Raw, Access, Refresh, Plan;
            internal DateTime Expires;
            internal Dictionary<string, object> Document, OAuth;
        }

        private sealed class Identity
        {
            internal string Account, Organization, Email, Plan, Tier;
            // When the profile last showed Plan/Tier; null when the binding predates plan tracking.
            internal DateTime? PlanChecked;
            internal bool Same(Identity other) { return other != null && Account == other.Account && Organization == other.Organization; }
        }

        // A manual refresh reads usage again even inside the poll interval; a Retry-After wait still applies.
        internal void ExpireCachedReading() { _nextPoll = default(DateTime); _manual = true; }

        private static bool Near(DateTime? a, DateTime? b)
        { return a.HasValue && b.HasValue && (a.Value.ToUniversalTime() - b.Value.ToUniversalTime()).Duration() <= ResetTolerance; }

        // Whether a Mixdog reading can belong to this login (the cache carries no identity): the same weekly reset, the
        // same 5-hour reset while this login's window still runs, and otherwise a window that started after it.
        private static bool Plausible(AccountSnapshot own, SharedClaudeReading reading)
        {
            if (own == null || own.Secondary == null || !Near(own.Secondary.ResetsAt, reading.WeekReset)) return false;
            DateTime? ownFive = own.Primary == null ? null : own.Primary.ResetsAt;
            if (ownFive.HasValue && ownFive.Value.ToUniversalTime() > reading.ObservedUtc) return Near(ownFive, reading.FiveReset);
            if (!reading.FiveReset.HasValue) return true;
            DateTime started = ownFive.HasValue ? ownFive.Value.ToUniversalTime() : own.RateLimitsObservedAtUtc;
            return reading.FiveReset.Value.ToUniversalTime() >= started + FiveHours - ResetTolerance;
        }

        // A Mixdog reading taken within two minutes of this login's own reading that shows the same windows.
        private static bool Agrees(AccountSnapshot own, SharedClaudeReading reading)
        {
            if (own == null || own.Secondary == null || (reading.ObservedUtc - own.RateLimitsObservedAtUtc).Duration() > AgreementWindow ||
                !Near(own.Secondary.ResetsAt, reading.WeekReset) || Math.Abs(own.Secondary.UsedPercent - reading.WeekUsed) > 1) return false;
            if (own.Primary == null) return !reading.FiveUsed.HasValue;
            if (!reading.FiveUsed.HasValue || Math.Abs(own.Primary.UsedPercent - reading.FiveUsed.Value) > 2) return false;
            return own.Primary.ResetsAt.HasValue ? Near(own.Primary.ResetsAt, reading.FiveReset) : !reading.FiveReset.HasValue;
        }

        // Binds this login to the one Mixdog account that agrees with its own reading; refused while another Mixdog
        // account, or another meter account, could be the same.
        private void Bind(List<SharedClaudeReading> readings)
        {
            List<SharedClaudeReading> agreeing = readings.Where(reading => Agrees(_ownGood, reading)).ToList();
            if (agreeing.Count != 1 || readings.Count(reading => Plausible(_ownGood, reading)) != 1) return;
            lock (Verified)
                if (Verified.Any(other => !String.Equals(other.Key, ProfileRoot, StringComparison.OrdinalIgnoreCase) &&
                    other.Value.HistoryKey != _ownGood.HistoryKey && Plausible(other.Value, agreeing[0]))) return;
            _sharedAccount = agreeing[0].Account;
        }

        // The bound Mixdog account's reading when it is newer than the one shown and still fits this login.
        private SharedClaudeReading SharedReading()
        {
            if (_sharedPath == null || _ownGood == null || _lastGood == null) return null;
            List<SharedClaudeReading> readings = MixdogUsageShare.Read(_sharedPath);
            if (_sharedAccount == null) Bind(readings);
            if (_sharedAccount == null) return null;
            SharedClaudeReading reading = readings.FirstOrDefault(value => value.Account == _sharedAccount);
            DateTime now = _now();
            if (reading == null || reading.ObservedUtc <= _lastGood.RateLimitsObservedAtUtc || reading.ObservedUtc > now.AddMinutes(1) ||
                now - reading.ObservedUtc > SharedMaximumAge) return null;
            // A newer reading that no longer fits means Mixdog's account changed; binding starts over.
            if (!Plausible(_ownGood, reading) || reading.WeekUsed < _ownGood.Secondary.UsedPercent - 1) { _sharedAccount = null; return null; }
            return reading;
        }

        private AccountSnapshot FromShared(SharedClaudeReading reading)
        {
            AccountSnapshot own = _ownGood;
            return new AccountSnapshot {
                ProviderId = Provider.Id, UpdatedAt = _now().ToLocalTime(), IsAuthenticated = true, IdentityVerified = true,
                Email = own.Email, PlanType = own.PlanType, PlanTier = own.PlanTier, RemoteAccountId = own.RemoteAccountId,
                RemoteOrganizationId = own.RemoteOrganizationId, HistoryKey = own.HistoryKey, ModelShares = own.ModelShares,
                ScopedLimits = own.ScopedLimits, ResetCredits = own.ResetCredits, ResetCreditCount = own.ResetCreditCount, ResetCreditsNote = own.ResetCreditsNote,
                RateLimitsObservedAtUtc = reading.ObservedUtc,
                Primary = reading.FiveUsed.HasValue ? new RateWindow { Name = "5시간 한도", UsedPercent = reading.FiveUsed.Value,
                    RemainingPercent = 100 - reading.FiveUsed.Value, DurationMinutes = 300, ResetsAt = reading.FiveReset } : null,
                Secondary = new RateWindow { Name = "주간 한도", UsedPercent = reading.WeekUsed, RemainingPercent = 100 - reading.WeekUsed,
                    DurationMinutes = 10080, ResetsAt = reading.WeekReset }
            };
        }

        // Mixdog's reading replaces own polls until a poll interval after it, never past the own refresh deadline.
        private AccountSnapshot Adopt(SharedClaudeReading reading, string raw)
        {
            _lastGood = FromShared(reading);
            PostponePoll(reading.ObservedUtc);
            SaveState();
            if (!Waits(raw)) return _lastGood;
            // During a server-requested wait the reading is shown together with the wait.
            AccountSnapshot waiting = FromShared(reading);
            waiting.ErrorKind = AccountErrorKind.RateLimited; waiting.RetryAfterUtc = _retryAt;
            waiting.Error = "Claude 요청 제한으로 " + _retryAt.ToLocalTime().ToString("HH:mm") + " 이후 다시 확인합니다. Mixdog이 " +
                reading.ObservedUtc.ToLocalTime().ToString("HH:mm") + "에 받은 값을 표시합니다.";
            return waiting;
        }

        private void PostponePoll(DateTime sharedObservedUtc)
        {
            DateTime next = sharedObservedUtc + PollInterval, deadline = _ownGood.RateLimitsObservedAtUtc + OwnRefreshInterval;
            if (next > deadline) next = deadline;
            if (next > _nextPoll) _nextPoll = next;
        }

        private void RememberOwn(AccountSnapshot snapshot)
        {
            if (_ownGood == null || _ownGood.HistoryKey != snapshot.HistoryKey) _sharedAccount = null;
            _ownGood = snapshot; _lastGood = snapshot;
            lock (Verified) Verified[ProfileRoot] = snapshot;
            if (_sharedAccount == null || _sharedPath == null) return;
            // A Mixdog reading taken around this own reading must still agree with it.
            SharedClaudeReading bound = MixdogUsageShare.Read(_sharedPath).FirstOrDefault(reading => reading.Account == _sharedAccount);
            if (bound != null && (bound.ObservedUtc - snapshot.RateLimitsObservedAtUtc).Duration() <= AgreementWindow && !Agrees(snapshot, bound))
                _sharedAccount = null;
        }

        private void Forget()
        {
            bool had = _ownGood != null;
            _lastGood = null; _ownGood = null; _sharedAccount = null;
            lock (Verified) Verified.Remove(ProfileRoot);
            if (had) SaveState();
        }

        private string CredentialPath { get { return Path.Combine(ProfileRoot, ".credentials.json"); } }
        private string BindingPath { get { return Path.Combine(ProfileRoot, "meter-identity.json"); } }
        // The reading the card shows (with the own reading it rests on) and the server-requested wait outlive a restart
        // (an update or a new Windows session), each for the exact sign-in it belongs to, so a restart neither asks Claude
        // again inside the poll interval or the wait nor shows the card without values while it waits.
        private string StatePath { get { return Path.Combine(ProfileRoot, "meter-usage.json"); } }

        private sealed class SavedState
        {
            public string CredentialHash { get; set; }
            public AccountSnapshot Reading { get; set; }
            // A newer verified Mixdog reading shown instead of Reading; null when Reading is shown.
            public AccountSnapshot Shown { get; set; }
            public string WaitCredentialHash { get; set; }
            public DateTime RetryAtUtc { get; set; }
            public int RateLimitStreak { get; set; }
        }

        private void SaveState()
        {
            SavedState state = new SavedState { WaitCredentialHash = _retryCredentialHash, RetryAtUtc = _retryAt, RateLimitStreak = _rateLimitStreak };
            if (_ownGood != null && _lastGoodCredentials != null)
            {
                state.CredentialHash = Hash(_lastGoodCredentials); state.Reading = Stored(_ownGood);
                if (_lastGood != null && !Object.ReferenceEquals(_lastGood, _ownGood)) state.Shown = Stored(_lastGood);
            }
            try { AtomicWrite(StatePath, new JavaScriptSerializer().Serialize(state)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Only the provider's own fields; the dashboard adds subscription and statistics to the snapshots it receives.
        private static AccountSnapshot Stored(AccountSnapshot reading)
        {
            return new AccountSnapshot {
                ProviderId = reading.ProviderId, UpdatedAt = reading.UpdatedAt, IsAuthenticated = true, IdentityVerified = true, Email = reading.Email,
                PlanType = reading.PlanType, PlanTier = reading.PlanTier, RemoteAccountId = reading.RemoteAccountId, RemoteOrganizationId = reading.RemoteOrganizationId,
                HistoryKey = reading.HistoryKey, RateLimitsObservedAtUtc = reading.RateLimitsObservedAtUtc, Primary = reading.Primary, Secondary = reading.Secondary,
                ModelShares = reading.ModelShares, ScopedLimits = reading.ScopedLimits, ResetCredits = reading.ResetCredits,
                ResetCreditCount = reading.ResetCreditCount, ResetCreditsNote = reading.ResetCreditsNote, UsageError = reading.UsageError };
        }

        // A server-requested wait holds only for the sign-in that was throttled: a sign-in replaced since (a new login,
        // a Claude Code switch synchronized into the slot) asks at once.
        private bool Waits(string raw) { return raw != null && _now() < _retryAt && Hash(raw) == _retryCredentialHash; }

        // The slot's sign-in a server wait belongs to; null when it cannot be read.
        private string SignInHash()
        {
            try { string raw = ReadOptional(CredentialPath); return raw == null ? null : Hash(raw); }
            catch (AccountProviderException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static bool Readable(RateWindow window)
        {
            return window != null && !String.IsNullOrWhiteSpace(window.Name) && window.DurationMinutes > 0 &&
                window.UsedPercent >= 0 && window.UsedPercent <= 100 && window.RemainingPercent >= 0 && window.RemainingPercent <= 100;
        }

        // A stored reading in the shape the meter writes, with its instants counting down against local time again; else null.
        private static AccountSnapshot Restored(AccountSnapshot reading, DateTime now)
        {
            if (reading == null || reading.ProviderId != AccountProviders.Claude.Id || !reading.IdentityVerified || String.IsNullOrEmpty(reading.HistoryKey) ||
                reading.RateLimitsObservedAtUtc <= Epoch || reading.RateLimitsObservedAtUtc > now.AddMinutes(1) ||
                (reading.Primary == null && reading.Secondary == null) || (reading.Primary != null && !Readable(reading.Primary)) ||
                (reading.Secondary != null && !Readable(reading.Secondary)) || (reading.ScopedLimits != null && !reading.ScopedLimits.All(Readable)) ||
                (reading.ModelShares != null && reading.ModelShares.Any(share => share == null || String.IsNullOrWhiteSpace(share.Name) ||
                    !(share.Percent >= 0 && share.Percent <= 100))) ||
                (reading.ResetCredits != null && reading.ResetCredits.Any(credit => credit == null)) ||
                (reading.ResetCreditCount.HasValue && reading.ResetCreditCount.Value < 0)) return null;
            reading.UpdatedAt = reading.UpdatedAt.ToLocalTime();
            foreach (RateWindow window in new[] { reading.Primary, reading.Secondary }.Concat(reading.ScopedLimits ?? new List<RateWindow>()))
                if (window != null && window.ResetsAt.HasValue) window.ResetsAt = window.ResetsAt.Value.ToLocalTime();
            foreach (ResetCreditInfo credit in reading.ResetCredits ?? new List<ResetCreditInfo>())
            {
                if (credit.GrantedAt.HasValue) credit.GrantedAt = credit.GrantedAt.Value.ToLocalTime();
                if (credit.ExpiresAt.HasValue) credit.ExpiresAt = credit.ExpiresAt.Value.ToLocalTime();
            }
            return reading;
        }

        // A missing, damaged or reshaped state is ignored as a whole and the meter starts like before; nothing is applied
        // unless every stored part reads back in the shape the meter writes.
        private void RestoreState()
        {
            try
            {
                string text = ReadOptional(StatePath), raw = ReadOptional(CredentialPath);
                if (text == null || raw == null) return;
                SavedState state = new JavaScriptSerializer { MaxJsonLength = MaximumBytes }.Deserialize<SavedState>(text);
                DateTime now = _now();
                if (state == null || state.RateLimitStreak < 0) return;
                AccountSnapshot own = state.Reading == null ? null : Restored(state.Reading, now);
                AccountSnapshot shown = state.Shown == null ? own : Restored(state.Shown, now);
                if ((state.Reading != null && own == null) || (state.Shown != null && (shown == null || own == null ||
                    shown.HistoryKey != own.HistoryKey || shown.RateLimitsObservedAtUtc < own.RateLimitsObservedAtUtc))) return;
                string signIn = Hash(raw);
                // A wait beyond the one-day bound of Retry-After comes from a changed clock.
                if (state.WaitCredentialHash == signIn && state.RetryAtUtc <= now.AddDays(1))
                { _retryAt = state.RetryAtUtc; _rateLimitStreak = state.RateLimitStreak; _retryCredentialHash = signIn; }
                if (own == null || state.CredentialHash != signIn) return;
                RememberOwn(own); _lastGood = shown; _lastGoodCredentials = raw;
                _nextPoll = own.RateLimitsObservedAtUtc + PollInterval;
                if (!Object.ReferenceEquals(shown, own)) PostponePoll(shown.RateLimitsObservedAtUtc);
            }
            // Construction must not fail on this cache; any unreadable shape is the same as no cache.
            catch (Exception) { }
        }

        public async Task<AccountSnapshot> RefreshAsync()
        {
            AccountSnapshot snapshot = new AccountSnapshot { ProviderId = Provider.Id, UpdatedAt = _now().ToLocalTime() };
            bool entered = false, manual = false;
            string raw = null;
            try
            {
                await _gate.WaitAsync(_lifetime.Token).ConfigureAwait(false); entered = true;
                manual = _manual; _manual = false;
                if (_login != null && !_login.IsCompleted)
                    throw Fault(AccountErrorKind.LoginRequired, "브라우저에서 Claude 로그인을 마쳐 주세요. 다른 계정은 계속 갱신됩니다.");
                raw = ReadOptional(CredentialPath);
                if (raw == null)
                    throw Fault(AccountErrorKind.LoginRequired, "연결에서 Claude 구독 계정으로 로그인해 주세요.");
                if (raw == _terminalCredentials && _terminalError != null) throw _terminalError;
                bool sameLogin = _ownGood != null && raw == _lastGoodCredentials, waiting = Waits(raw);
                // Mixdog's reading of this login costs no request and replaces own polls up to the own refresh deadline;
                // a manual refresh asks the server itself unless the server told the meter to wait.
                if (sameLogin && (waiting || (!manual && _now() < _ownGood.RateLimitsObservedAtUtc + OwnRefreshInterval)))
                {
                    SharedClaudeReading shared = SharedReading();
                    if (shared != null) return Adopt(shared, raw);
                }
                if (waiting)
                {
                    // Still signed in while the server makes the meter wait: the card keeps its account line, not a login prompt.
                    ParseCredentials(raw); snapshot.IsAuthenticated = true;
                    throw Fault(AccountErrorKind.RateLimited, "Claude 요청이 많아 잠시 대기합니다. " + _retryAt.ToLocalTime().ToString("HH:mm") + " 이후 자동으로 다시 확인합니다.");
                }
                // Between polls the last verified reading is reused; a changed sign-in is read at once.
                if (sameLogin && _now() < _nextPoll) return _lastGood;
                Credentials credentials = ParseCredentials(raw);
                snapshot.IsAuthenticated = true;
                if (credentials.Expires <= _now().AddMinutes(1))
                    credentials = await RenewAsync(credentials, _lifetime.Token).ConfigureAwait(false);
                raw = credentials.Raw;
                // A token belongs to one account: its owner is read once per credential and kept in the binding. The plan
                // shown is the profile's, read again hourly and on a manual refresh; subscriptionType is only the login's.
                Identity bound = BoundIdentity(credentials.Raw), after = bound;
                if (bound == null || manual || !bound.PlanChecked.HasValue || _now() >= bound.PlanChecked.Value + PlanRefreshInterval)
                {
                    after = await ReadIdentityAsync(credentials.Access, _lifetime.Token).ConfigureAwait(false);
                    if (bound != null && !bound.Same(after))
                        throw Fault(AccountErrorKind.IdentityMismatch, "Claude 프로필의 계정이 연결된 계정과 달라 사용량을 저장하지 않았습니다. 연결에서 다시 로그인해 주세요.");
                }
                ClaudeResponse usage = await RequestAsync(new ClaudeRequest { Url = UsageEndpoint, AccessToken = credentials.Access }, _lifetime.Token).ConfigureAwait(false);
                DateTime observed = _now();
                if (ReadOptional(CredentialPath) != credentials.Raw)
                    throw Fault(AccountErrorKind.IdentityMismatch, "조회 중 계정이 바뀌어 이번 사용량을 저장하지 않았습니다. 다시 연결 상태를 확인해 주세요.");
                Dictionary<string, object> body = ParseObject(usage.Body);
                snapshot.Primary = ParseWindow(JsonValue.AsObject(JsonValue.Get(body, "five_hour")), 300, "5시간 한도");
                snapshot.Secondary = ParseWindow(JsonValue.AsObject(JsonValue.Get(body, "seven_day")), 10080, "주간 한도");
                snapshot.ModelShares = ParseModelShares(body);
                snapshot.ScopedLimits = ParseScopedLimits(body);
                ApplyResetCredits(snapshot, body, observed);
                if (!Object.ReferenceEquals(after, bound)) SaveBinding(credentials, after);
                snapshot.Email = after.Email;
                snapshot.PlanType = after.Plan ?? credentials.Plan;
                snapshot.PlanTier = snapshot.PlanType == "max" ? after.Tier : null;
                snapshot.RemoteAccountId = after.Account;
                snapshot.RemoteOrganizationId = after.Organization;
                snapshot.IdentityVerified = true;
                snapshot.HistoryKey = UsageHistoryStore.ProviderAccountKey(Provider.Id, after.Account, after.Organization);
                snapshot.RateLimitsObservedAtUtc = observed;
                if (snapshot.Primary == null && snapshot.Secondary == null)
                    snapshot.UsageError = "Claude가 유효한 단기·주간 한도를 제공하지 않았습니다.";
                RememberOwn(snapshot); _lastGoodCredentials = raw; _rateLimitStreak = 0;
                _nextPoll = observed + PollInterval;
                SaveState();
            }
            catch (Exception error)
            {
                AccountProviderException safe = SafeError(error, _lifetime.IsCancellationRequested);
                snapshot.ErrorKind = safe.Kind; snapshot.Error = safe.Message;
                snapshot.Primary = null; snapshot.Secondary = null; snapshot.HistoryKey = null;
                snapshot.IdentityVerified = false; snapshot.RateLimitsObservedAtUtc = default(DateTime);
                if (safe.Kind == AccountErrorKind.LoginRequired || safe.Kind == AccountErrorKind.UnsupportedAuthentication ||
                    safe.Kind == AccountErrorKind.InstallNeeded) snapshot.IsAuthenticated = false;
                snapshot.NotLinked = raw == null && safe.Kind == AccountErrorKind.LoginRequired;
                if (raw != null && (safe.Kind == AccountErrorKind.LoginRequired || safe.Kind == AccountErrorKind.ScopeDenied ||
                    safe.Kind == AccountErrorKind.RenewalBlocked || safe.Kind == AccountErrorKind.IdentityMismatch))
                { _terminalCredentials = raw; _terminalError = safe; }
                snapshot.RetryAfterUtc = Waits(raw) ? (DateTime?)_retryAt : null;
                if (safe.Kind == AccountErrorKind.RateLimited && raw == _lastGoodCredentials && _ownGood != null)
                {
                    SharedClaudeReading shared = SharedReading();
                    if (shared != null) return Adopt(shared, raw);
                }
                if (safe.Kind != AccountErrorKind.RateLimited || raw != _lastGoodCredentials) Forget();
                else if (_lastGood != null)
                {
                    // Throttling does not make the last verified reading wrong; keep showing it with its own time.
                    snapshot.IsAuthenticated = true; snapshot.Email = _lastGood.Email; snapshot.PlanType = _lastGood.PlanType; snapshot.PlanTier = _lastGood.PlanTier;
                    snapshot.Primary = _lastGood.Primary; snapshot.Secondary = _lastGood.Secondary;
                    snapshot.RateLimitsObservedAtUtc = _lastGood.RateLimitsObservedAtUtc;
                    // Same credential, so the verified owner still identifies statistics and the web connection; no new history is written.
                    snapshot.RemoteAccountId = _lastGood.RemoteAccountId; snapshot.RemoteOrganizationId = _lastGood.RemoteOrganizationId;
                    snapshot.ModelShares = _lastGood.ModelShares; snapshot.ScopedLimits = _lastGood.ScopedLimits;
                    snapshot.ResetCredits = _lastGood.ResetCredits; snapshot.ResetCreditCount = _lastGood.ResetCreditCount;
                    snapshot.ResetCreditsNote = _lastGood.ResetCreditsNote;
                    snapshot.Error = "Claude 요청 제한으로 " + _lastGood.RateLimitsObservedAtUtc.ToLocalTime().ToString("HH:mm") + "에 받은 값을 표시합니다. " +
                        (snapshot.RetryAfterUtc.HasValue ? snapshot.RetryAfterUtc.Value.ToLocalTime().ToString("HH:mm") + " 이후" : "잠시 후") + " 다시 확인합니다.";
                }
            }
            finally { if (entered) _gate.Release(); }
            return snapshot;
        }

        public async Task<AccountLoginPrompt> StartLoginAsync()
        {
            await _gate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            try
            {
                if (_login != null && !_login.IsCompleted)
                    return LoginPrompt();
                Directory.CreateDirectory(ProfileRoot);
                ClaudeLoopbackLogin browser = new ClaudeLoopbackLogin(OAuthClientId);
                _loginCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _loginCancellation.CancelAfter(TimeSpan.FromMinutes(10));
                _terminalCredentials = null; _terminalError = null; _retryAt = default(DateTime); SaveState();
                _loginUrl = browser.AuthorizeUrl;
                _login = CompleteLoginAsync(browser, _loginCancellation.Token);
                return LoginPrompt();
            }
            catch (Exception error) { throw SafeError(error, _lifetime.IsCancellationRequested); }
            finally { _gate.Release(); }
        }

        private AccountLoginPrompt LoginPrompt()
        {
            CancellationTokenSource cancellation = _loginCancellation;
            return new AccountLoginPrompt { Completion = _login, Cancel = () => cancellation.Cancel(), VerificationUrl = _loginUrl,
                Message = "브라우저에서 Claude 구독 계정으로 로그인해 주세요. 로그인이 끝나면 브라우저를 닫아도 사용량·초기화 시간·초기화권이 자동 갱신됩니다.\n\nAPI 키·Console 계정은 지원하지 않습니다." };
        }

        private async Task CompleteLoginAsync(ClaudeLoopbackLogin browser, CancellationToken cancellation)
        {
            try
            {
                using (browser)
                    await browser.ReceiveAsync(code => ExchangeAsync(browser, code, cancellation), cancellation).ConfigureAwait(false);
            }
            catch (Exception error) { throw SafeError(error, cancellation.IsCancellationRequested); }
            finally
            {
                EventHandler changed = AccountChanged;
                if (!_disposed && changed != null) changed(this, EventArgs.Empty);
            }
        }

        private async Task ExchangeAsync(ClaudeLoopbackLogin browser, string code, CancellationToken cancellation)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            ClaudeResponse response = await RequestAsync(new ClaudeRequest { Url = TokenEndpoint, Method = "POST", ContentType = "application/json",
                Body = serializer.Serialize(new Dictionary<string, object> { { "grant_type", "authorization_code" }, { "code", code },
                    { "redirect_uri", browser.RedirectUri }, { "client_id", OAuthClientId }, { "code_verifier", browser.Verifier }, { "state", browser.State } }) },
                cancellation).ConfigureAwait(false);
            Dictionary<string, object> token = ParseObject(response.Body);
            double seconds = TokenLifetime(token, AccountErrorKind.InvalidResponse, "Claude 로그인 응답을 확인하지 못했습니다. 다시 연결해 주세요.");
            string access = Text(token, "access_token");
            Identity identity = await ReadIdentityAsync(access, cancellation).ConfigureAwait(false);
            // OAuth omits scope when it equals the requested scope.
            string scope = Text(token, "scope") ?? ClaudeLoopbackLogin.Scope;
            string raw = serializer.Serialize(new Dictionary<string, object> { { "claudeAiOauth", new Dictionary<string, object> {
                { "accessToken", access }, { "refreshToken", Text(token, "refresh_token") },
                { "expiresAt", (_now().AddSeconds(seconds) - Epoch).TotalMilliseconds },
                { "scopes", scope.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries) }, { "subscriptionType", identity.Plan } } } });
            Credentials credentials = ParseCredentials(raw);
            cancellation.ThrowIfCancellationRequested();
            AtomicWrite(CredentialPath, raw);
            SaveBinding(credentials, identity);
        }

        private double TokenLifetime(Dictionary<string, object> token, AccountErrorKind kind, string message)
        {
            string access = Text(token, "access_token"), type = Text(token, "token_type");
            double seconds = Number(JsonValue.Get(token, "expires_in"));
            if (String.IsNullOrWhiteSpace(access) || !Finite(seconds) || seconds <= 0 ||
                seconds > (DateTime.MaxValue - _now()).TotalSeconds ||
                (type != null && !String.Equals(type, "Bearer", StringComparison.OrdinalIgnoreCase)))
                throw Fault(kind, message);
            return seconds;
        }

        public async Task LogoutAsync()
        {
            if (_loginCancellation != null && _login != null && !_login.IsCompleted) _loginCancellation.Cancel();
            if (_login != null) { try { await _login.ConfigureAwait(false); } catch (AccountProviderException) { } }
            await _gate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            try
            {
                // Only this slot's own sign-in is removed; Claude Code and other apps keep theirs.
                if (File.Exists(CredentialPath)) File.Delete(CredentialPath);
                if (File.Exists(BindingPath)) File.Delete(BindingPath);
                _terminalCredentials = null; _terminalError = null; _retryAt = default(DateTime);
                Forget();
                if (File.Exists(StatePath)) File.Delete(StatePath);
            }
            catch (Exception error) { throw SafeError(error, _lifetime.IsCancellationRequested); }
            finally { _gate.Release(); }
        }

        private async Task<Credentials> RenewAsync(Credentials old, CancellationToken cancellation)
        {
            Dictionary<string, object> binding = ParseObject(ReadOptional(BindingPath) ?? "{}");
            Identity expected = new Identity { Account = Text(binding, "account"), Organization = Text(binding, "organization") };
            if (String.IsNullOrEmpty(old.Refresh) || Text(binding, "credentialHash") != Hash(old.Raw) ||
                String.IsNullOrEmpty(expected.Account) || String.IsNullOrEmpty(expected.Organization))
                throw Fault(AccountErrorKind.RenewalBlocked, "만료된 Claude 인증의 계정 연결을 확인할 수 없어 자동 갱신을 중단했습니다. 연결에서 다시 로그인해 주세요.");
            ClaudeResponse response = await RequestAsync(new ClaudeRequest { Url = TokenEndpoint, Method = "POST",
                Body = "grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(old.Refresh) + "&client_id=" + Uri.EscapeDataString(OAuthClientId) }, cancellation).ConfigureAwait(false);
            Dictionary<string, object> token = ParseObject(response.Body);
            double seconds = TokenLifetime(token, AccountErrorKind.RenewalBlocked, "Claude 인증 갱신 응답을 확인하지 못했습니다. 연결에서 다시 로그인해 주세요.");
            string access = Text(token, "access_token"), refresh = Text(token, "refresh_token");
            Identity actual = await ReadIdentityAsync(access, cancellation).ConfigureAwait(false);
            if (!expected.Same(actual))
                throw Fault(AccountErrorKind.IdentityMismatch, "Claude 인증 갱신 계정이 일치하지 않아 저장하지 않았습니다. 다시 연결해 주세요.");
            old.OAuth["accessToken"] = access;
            old.OAuth["refreshToken"] = String.IsNullOrEmpty(refresh) ? old.Refresh : refresh;
            old.OAuth["expiresAt"] = (_now().AddSeconds(seconds) - Epoch).TotalMilliseconds;
            // The stored plan follows the profile, so a Claude Code switch does not hand over the plan of the login day.
            if (actual.Plan != null) old.OAuth["subscriptionType"] = actual.Plan;
            // OAuth allows scope to be omitted when unchanged. If returned, honor scope reduction.
            string scope = Text(token, "scope");
            if (scope != null) old.OAuth["scopes"] = scope.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string updated = new JavaScriptSerializer().Serialize(old.Document);
            Credentials current = ParseCredentials(updated);
            cancellation.ThrowIfCancellationRequested();
            if (ReadOptional(CredentialPath) != old.Raw)
                throw Fault(AccountErrorKind.IdentityMismatch, "다른 로그인에서 인증을 변경하여 갱신 저장을 취소했습니다.");
            AtomicWrite(CredentialPath, updated);
            SaveBinding(current, actual);
            return current;
        }

        private void SaveBinding(Credentials credentials, Identity identity)
        { WriteBinding(ProfileRoot, credentials.Raw, identity.Account, identity.Organization, identity.Email, identity.Plan, identity.Tier, identity.PlanChecked); }

        // The binding ties the slot's exact credential text to its verified owner and the plan the profile last showed;
        // Claude Code switching reuses it. Without planChecked the plan is read from the profile on the next poll.
        internal static void WriteBinding(string profileRoot, string raw, string account, string organization, string email,
            string plan = null, string tier = null, DateTime? planChecked = null)
        {
            Dictionary<string, object> binding = new Dictionary<string, object> {
                { "credentialHash", Hash(raw) }, { "account", account }, { "organization", organization }, { "email", email ?? "" } };
            if (planChecked.HasValue)
            { binding["plan"] = plan; binding["tier"] = tier; binding["planCheckedAt"] = (planChecked.Value - Epoch).TotalMilliseconds; }
            AtomicWrite(Path.Combine(profileRoot, "meter-identity.json"), new JavaScriptSerializer().Serialize(binding));
        }

        // Verified owner (account, organization, email) of the slot's current credential text, or null.
        internal static string[] BoundOwner(string profileRoot, string raw)
        {
            try
            {
                Dictionary<string, object> binding = ParseObject(ReadOptional(Path.Combine(profileRoot, "meter-identity.json")) ?? "{}");
                string account = Text(binding, "account"), organization = Text(binding, "organization");
                if (raw == null || Text(binding, "credentialHash") != Hash(raw) || String.IsNullOrEmpty(account) || String.IsNullOrEmpty(organization)) return null;
                return new[] { account, organization, Text(binding, "email") ?? "" };
            }
            catch (AccountProviderException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        // cedar_ember block of the usage response: usable resets are started, unpaused and unexpired grants.
        // eligible=false (e.g. "surface": redeemable only on claude.ai) still lists the person's grants, so they count.
        internal static void ApplyResetCredits(AccountSnapshot snapshot, Dictionary<string, object> body, DateTime nowUtc)
        {
            nowUtc = nowUtc.ToUniversalTime();
            snapshot.ResetCredits = new List<ResetCreditInfo>(); snapshot.ResetCreditCount = null; snapshot.ResetCreditsNote = null;
            Dictionary<string, object> block = JsonValue.AsObject(JsonValue.Get(body, "cedar_ember"));
            object rawGrants = JsonValue.Get(block, "grants");
            // Without a grants list the inventory is unknown, which is not the same as having none.
            if (block == null || !(rawGrants is System.Collections.IList)) return;
            List<ResetCreditInfo> credits = new List<ResetCreditInfo>();
            foreach (object item in JsonValue.AsItems(rawGrants))
            {
                Dictionary<string, object> grant = JsonValue.AsObject(item);
                object left = JsonValue.Get(grant, "resets_left"), paused = JsonValue.Get(grant, "paused");
                DateTime? starts, ends;
                // An unreadable grant is dropped; other grants stay valid.
                if (grant == null || !(left is int) || (int)left <= 0 || (paused != null && !(paused is bool)) || (paused is bool && (bool)paused) ||
                    !OptionalInstant(JsonValue.Get(grant, "starts_at"), out starts) || !OptionalInstant(JsonValue.Get(grant, "ends_at"), out ends) ||
                    (starts.HasValue && starts.Value > nowUtc) || (ends.HasValue && ends.Value <= nowUtc)) continue;
                string label = Text(grant, "label");
                for (int index = 0; index < (int)left && credits.Count <= MaximumResets; index++)
                    credits.Add(new ResetCreditInfo { Status = "available", Title = String.IsNullOrWhiteSpace(label) ? null : label.Trim(),
                        // Local like the 5-hour/weekly resets: the display subtracts DateTime.Now.
                        GrantedAt = starts.HasValue ? (DateTime?)starts.Value.ToLocalTime() : null,
                        ExpiresAt = ends.HasValue ? (DateTime?)ends.Value.ToLocalTime() : null });
            }
            if (credits.Count > MaximumResets) return;
            snapshot.ResetCredits = credits; snapshot.ResetCreditCount = credits.Count;
            if (Object.Equals(JsonValue.Get(block, "eligible"), false))
            {
                string reason = Text(block, "ineligible_reason");
                snapshot.ResetCreditsNote = "초기화권은 claude.ai의 설정 → 사용량에서 사용합니다." +
                    (String.IsNullOrWhiteSpace(reason) || reason == "surface" ? "" : "\nclaude.ai에서 현재 사용할 수 없는 상태입니다(" + reason.Trim() + ").");
            }
        }

        private static bool OptionalInstant(object value, out DateTime? instant)
        {
            instant = null;
            if (value == null) return true;
            string text = value as string;
            DateTimeOffset parsed;
            if (text == null || text.Length > 64 || !(text.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                System.Text.RegularExpressions.Regex.IsMatch(text, @"[+-]\d{2}:?\d{2}$")) ||
                !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)) return false;
            instant = parsed.UtcDateTime;
            return true;
        }

        private Identity BoundIdentity(string raw)
        {
            Dictionary<string, object> binding = ParseObject(ReadOptional(BindingPath) ?? "{}");
            Identity identity = new Identity { Account = Text(binding, "account"), Organization = Text(binding, "organization"), Email = Text(binding, "email"),
                Plan = Text(binding, "plan"), Tier = Text(binding, "tier") };
            double checkedAt = Number(JsonValue.Get(binding, "planCheckedAt"));
            if (Finite(checkedAt) && checkedAt > 0 && checkedAt < (DateTime.MaxValue - Epoch).TotalMilliseconds) identity.PlanChecked = Epoch.AddMilliseconds(checkedAt);
            // Bindings from older versions carry no email, or an empty one saved while the profile field name was wrong; re-read them once.
            return Text(binding, "credentialHash") == Hash(raw) && !String.IsNullOrEmpty(identity.Account) &&
                !String.IsNullOrEmpty(identity.Organization) && !String.IsNullOrWhiteSpace(identity.Email) ? identity : null;
        }

        private static Credentials ParseCredentials(string raw)
        {
            if (raw == null) throw Fault(AccountErrorKind.LoginRequired, "이 칸의 Claude 인증이 없습니다. 다시 연결해 주세요.");
            Dictionary<string, object> document = ParseObject(raw);
            Dictionary<string, object> oauth = JsonValue.AsObject(JsonValue.Get(document, "claudeAiOauth"));
            string access = Text(oauth, "accessToken"), plan = Text(oauth, "subscriptionType");
            if (String.IsNullOrWhiteSpace(access) || !new[] { "pro", "max", "team", "enterprise" }.Contains(plan))
                throw Fault(AccountErrorKind.UnsupportedAuthentication, "Claude 구독 로그인만 지원합니다. API 키·Console·setup-token 대신 연결에서 구독 계정으로 로그인해 주세요.");
            if (!JsonValue.AsItems(JsonValue.Get(oauth, "scopes")).Any(value => value as string == "user:profile"))
                throw Fault(AccountErrorKind.ScopeDenied, "Claude 사용량 조회 권한(user:profile)이 없습니다. 연결에서 구독 계정으로 다시 로그인해 주세요.");
            double expiry = Number(JsonValue.Get(oauth, "expiresAt"));
            if (!Finite(expiry) || expiry <= 0 || expiry >= (DateTime.MaxValue - Epoch).TotalMilliseconds)
                throw Fault(AccountErrorKind.RenewalBlocked, "Claude 인증 만료 시간을 확인하지 못했습니다. 다시 연결해 주세요.");
            return new Credentials { Raw = raw, Document = document, OAuth = oauth, Access = access,
                Refresh = Text(oauth, "refreshToken"), Expires = Epoch.AddMilliseconds(expiry), Plan = plan };
        }

        private async Task<Identity> ReadIdentityAsync(string access, CancellationToken cancellation)
        {
            ClaudeResponse response = await RequestAsync(new ClaudeRequest { Url = ProfileEndpoint, AccessToken = access }, cancellation).ConfigureAwait(false);
            Dictionary<string, object> body = ParseObject(response.Body);
            Dictionary<string, object> account = JsonValue.AsObject(JsonValue.Get(body, "account"));
            Dictionary<string, object> organization = JsonValue.AsObject(JsonValue.Get(body, "organization"));
            Guid accountId, organizationId;
            if (!Guid.TryParse(Text(account, "uuid"), out accountId) || accountId == Guid.Empty ||
                !Guid.TryParse(Text(organization, "uuid"), out organizationId) || organizationId == Guid.Empty)
                throw Fault(AccountErrorKind.IdentityUnavailable, "Claude 계정·조직 식별을 확인하지 못해 사용량을 저장하지 않았습니다.");
            return new Identity { Account = accountId.ToString("D"), Organization = organizationId.ToString("D"),
                Email = Text(account, "email"), Plan = PlanOf(account, organization), Tier = TierOf(organization), PlanChecked = _now() }; // /api/oauth/profile names it "email" (claude.ai /api/account uses "email_address").
        }

        // The token response carries no plan; Claude Code derives it from the profile the same way.
        internal static string PlanOf(Dictionary<string, object> account, Dictionary<string, object> organization)
        {
            switch (Text(organization, "organization_type"))
            {
                case "claude_max": return "max";
                case "claude_pro": return "pro";
                case "claude_team": return "team";
                case "claude_enterprise": return "enterprise";
            }
            if (Object.Equals(JsonValue.Get(account, "has_claude_max"), true)) return "max";
            if (Object.Equals(JsonValue.Get(account, "has_claude_pro"), true)) return "pro";
            return null;
        }

        // The Max usage level from the profile's rate_limit_tier, e.g. "default_claude_max_5x" -> "5x".
        internal static string TierOf(Dictionary<string, object> organization)
        {
            System.Text.RegularExpressions.Match tier = System.Text.RegularExpressions.Regex.Match(
                Text(organization, "rate_limit_tier") ?? "", @"^default_claude_max_(\d{1,3}x)$");
            return tier.Success ? tier.Groups[1].Value : null;
        }

        internal static RateWindow ParseWindow(Dictionary<string, object> body, int minutes, string name, string usedKey = "utilization")
        {
            double used = Number(JsonValue.Get(body, usedKey));
            if (!Finite(used) || used < 0 || used > 100) return null;
            DateTimeOffset reset;
            string raw = Text(body, "resets_at");
            DateTime? resets = DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out reset) &&
                // A reset without a timezone is not a confirmed instant.
                raw != null && (raw.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                System.Text.RegularExpressions.Regex.IsMatch(raw, @"[+-]\d{2}:\d{2}$")) ? (DateTime?)reset.LocalDateTime : null;
            // Local like Codex resets: the display subtracts DateTime.Now, which ignores DateTimeKind.
            return new RateWindow { Name = name, UsedPercent = used, RemainingPercent = 100 - used, DurationMinutes = minutes, ResetsAt = resets };
        }

        // Per-model share of the 7-day usage from the same usage response (no extra request).
        internal static List<ModelUsageShare> ParseModelShares(Dictionary<string, object> body)
        {
            List<ModelUsageShare> shares = new List<ModelUsageShare>();
            Dictionary<string, object> breakdown = JsonValue.AsObject(JsonValue.Get(body, "seven_day_breakdown"));
            foreach (object row in JsonValue.AsItems(JsonValue.Get(breakdown, "rows")))
            {
                Dictionary<string, object> item = JsonValue.AsObject(row);
                string name = Text(item, "display_name");
                double percent = Number(JsonValue.Get(item, "percent"));
                if (!String.IsNullOrWhiteSpace(name) && Finite(percent) && percent >= 0 && percent <= 100)
                    shares.Add(new ModelUsageShare { Name = name.Trim(), Percent = percent });
            }
            return shares.OrderByDescending(share => share.Percent).ToList();
        }

        // Weekly limits of one model (Claude Max's Fable) from the limits list of the same usage response; the 5-hour and
        // weekly entries of that list duplicate five_hour/seven_day, and limits scoped otherwise than by model are left out.
        internal static List<RateWindow> ParseScopedLimits(Dictionary<string, object> body)
        {
            List<RateWindow> limits = new List<RateWindow>();
            foreach (object item in JsonValue.AsItems(JsonValue.Get(body, "limits")))
            {
                Dictionary<string, object> limit = JsonValue.AsObject(item);
                Dictionary<string, object> model = JsonValue.AsObject(JsonValue.Get(JsonValue.AsObject(JsonValue.Get(limit, "scope")), "model"));
                string name = Text(model, "display_name");
                if (String.IsNullOrWhiteSpace(name)) name = Text(limit, "scope_key");
                if (Text(limit, "kind") != "weekly_scoped" || model == null || String.IsNullOrWhiteSpace(name)) continue;
                RateWindow window = ParseWindow(limit, 10080, name.Trim(), "percent");
                if (window != null) limits.Add(window);
            }
            return limits;
        }

        private async Task<ClaudeResponse> RequestAsync(ClaudeRequest request, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            ClaudeResponse response = await _transport(request, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (response.Status == 401 || (request.Url == TokenEndpoint && response.Status == 400))
                throw Fault(AccountErrorKind.LoginRequired, "Claude 인증이 만료되었거나 취소되었습니다. 연결에서 다시 로그인해 주세요.");
            if (response.Status == 403)
                throw Fault(AccountErrorKind.ScopeDenied, "Claude 사용량 조회 권한이 거부되었습니다. 구독 계정과 user:profile 권한을 확인하고 다시 연결해 주세요.");
            if (response.Status == 429)
            {
                double seconds;
                DateTimeOffset date;
                string signIn = SignInHash();
                // The backoff grows only while the same sign-in keeps being throttled.
                if (signIn != _retryCredentialHash) _rateLimitStreak = 0;
                if (!Double.TryParse(response.RetryAfter, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) || !Finite(seconds))
                    seconds = DateTimeOffset.TryParse(response.RetryAfter, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date)
                        ? (date.UtcDateTime - _now()).TotalSeconds : 0;
                // Retry-After: 0 or none is not a usable wait here; back off 2, 4, 8, then 10 minutes.
                if (seconds <= 0)
                    seconds = Math.Min(MaximumBackoff.TotalSeconds, FirstBackoff.TotalSeconds * Math.Pow(2, Math.Min(_rateLimitStreak, 10)));
                _rateLimitStreak++;
                _retryAt = _now().AddSeconds(Math.Max(1, Math.Min(86400, seconds)));
                _retryCredentialHash = signIn;
                SaveState();
                throw Fault(AccountErrorKind.RateLimited, "Claude 요청이 많아 잠시 대기합니다. 잠시 후 자동으로 다시 확인합니다.");
            }
            if (response.Status != 200)
                throw Fault(AccountErrorKind.Network, "Claude 서비스에서 사용량을 확인하지 못했습니다. 잠시 후 다시 시도해 주세요.");
            return response;
        }

        internal static HttpWebRequest CreateRequest(ClaudeRequest input)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(input.Url);
            request.Method = input.Method; request.Accept = "application/json";
            request.AllowAutoRedirect = false; request.Timeout = 15000; request.ReadWriteTimeout = 15000;
            if (input.AccessToken != null)
            {
                request.Headers["Authorization"] = "Bearer " + input.AccessToken;
                if (input.Anthropic) request.Headers["anthropic-beta"] = "oauth-2025-04-20";
            }
            if (input.UserAgent != null) request.UserAgent = input.UserAgent;
            if (input.Body != null) request.ContentType = input.ContentType;
            return request;
        }

        internal static async Task<ClaudeResponse> SendAsync(ClaudeRequest input, CancellationToken cancellation)
        {
            HttpWebRequest request = CreateRequest(input);
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using (timeout.Token.Register(request.Abort))
                try
                {
                    if (input.Body != null)
                    {
                        byte[] data = Encoding.UTF8.GetBytes(input.Body);
                        request.ContentLength = data.Length;
                        using (Stream stream = await request.GetRequestStreamAsync().ConfigureAwait(false))
                            await stream.WriteAsync(data, 0, data.Length, timeout.Token).ConfigureAwait(false);
                    }
                    HttpWebResponse response;
                    try { response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false); }
                    catch (WebException error)
                    {
                        response = error.Response as HttpWebResponse;
                        if (response == null) throw;
                    }
                    using (response)
                    using (Stream stream = response.GetResponseStream())
                    using (MemoryStream body = new MemoryStream())
                    {
                        byte[] bytes = new byte[4096]; int count;
                        while ((count = await stream.ReadAsync(bytes, 0, bytes.Length, timeout.Token).ConfigureAwait(false)) > 0)
                        {
                            if (body.Length + count > MaximumBytes) throw Fault(AccountErrorKind.InvalidResponse, "서비스 응답 크기가 예상 범위를 벗어났습니다.");
                            body.Write(bytes, 0, count);
                        }
                        return new ClaudeResponse { Status = (int)response.StatusCode, RetryAfter = response.Headers["Retry-After"],
                            Body = Encoding.UTF8.GetString(body.ToArray()) };
                    }
                }
                catch (Exception)
                {
                    if (cancellation.IsCancellationRequested) throw new OperationCanceledException(cancellation);
                    if (timeout.IsCancellationRequested) throw new TimeoutException();
                    throw;
                }
            }
        }

        private static string ReadOptional(string path)
        {
            if (!File.Exists(path)) return null;
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaximumBytes) throw Fault(AccountErrorKind.InvalidResponse, "Claude 인증 파일 크기가 예상 범위를 벗어났습니다.");
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
            }
        }

        internal static void AtomicWrite(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(text);
                    stream.Write(bytes, 0, bytes.Length); stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static Dictionary<string, object> ParseObject(string text)
        {
            try
            {
                Dictionary<string, object> value = new JavaScriptSerializer { MaxJsonLength = MaximumBytes }.DeserializeObject(text) as Dictionary<string, object>;
                if (value != null) return value;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            throw Fault(AccountErrorKind.InvalidResponse, "Claude 응답 또는 인증 형식을 확인하지 못했습니다. 다시 연결해 주세요.");
        }
        private static string Text(Dictionary<string, object> value, string key) { return JsonValue.Get(value, key) as string; }
        private static double Number(object value)
        { return value is int || value is long || value is double || value is decimal ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : Double.NaN; }
        private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        private static string Hash(string text)
        { using (SHA256 hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(text))); }
        private static AccountProviderException Fault(AccountErrorKind kind, string message) { return new AccountProviderException(kind, message); }
        private static AccountProviderException SafeError(Exception error, bool canceled)
        {
            if (error is AccountProviderException) return (AccountProviderException)error;
            if (canceled || error is OperationCanceledException) return Fault(AccountErrorKind.Canceled, "Claude 작업을 취소했습니다.");
            if (error is TimeoutException || (error is WebException && ((WebException)error).Status == WebExceptionStatus.Timeout))
                return Fault(AccountErrorKind.Timeout, "Claude 응답 시간이 초과되었습니다. 다음 갱신에서 다시 확인합니다.");
            if (error is IOException || error is UnauthorizedAccessException)
                return Fault(AccountErrorKind.Storage, "Claude 전용 인증을 안전하게 읽거나 저장하지 못했습니다. 다른 로그인 작업을 마치고 다시 연결해 주세요.");
            return Fault(AccountErrorKind.Network, "Claude 연결을 확인하지 못했습니다. 네트워크 상태를 확인해 주세요.");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true; _lifetime.Cancel();
            lock (Verified) Verified.Remove(ProfileRoot);
        }
    }

    internal sealed class SharedClaudeReading
    {
        internal string Account;
        internal DateTime ObservedUtc;
        internal double? FiveUsed;
        internal DateTime? FiveReset, WeekReset;
        internal double WeekUsed;
    }

    // Mixdog keeps its latest Claude usage readings in this cache; reading it costs no usage request.
    internal static class MixdogUsageShare
    {
        private const long MaximumBytes = 4 * 1024 * 1024;
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        internal static string DefaultPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mixdog", "data", "gateway-oauth-usage-cache.json"); }
        }

        // An absent, unreadable or reshaped cache yields no readings, and the meter polls on its own.
        internal static List<SharedClaudeReading> Read(string path)
        {
            try
            {
                FileInfo file = new FileInfo(path);
                if (!file.Exists || file.Length > MaximumBytes) return new List<SharedClaudeReading>();
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8)) return Parse(reader.ReadToEnd());
            }
            catch (Exception) { return new List<SharedClaudeReading>(); }
        }

        internal static List<SharedClaudeReading> Parse(string text)
        {
            Dictionary<string, object> root = new JavaScriptSerializer { MaxJsonLength = (int)MaximumBytes }.DeserializeObject(text) as Dictionary<string, object>;
            Dictionary<string, object> routes = JsonValue.AsObject(JsonValue.Get(root, "routes"));
            Dictionary<string, SharedClaudeReading> newest = new Dictionary<string, SharedClaudeReading>();
            if (routes == null) return new List<SharedClaudeReading>();
            foreach (KeyValuePair<string, object> entry in routes)
            {
                Dictionary<string, object> route = JsonValue.AsObject(entry.Value);
                if (JsonValue.AsString(JsonValue.Get(route, "provider")) != "anthropic-oauth") continue;
                double cachedAt = JsonValue.AsDouble(JsonValue.Get(route, "cachedAt"), Double.NaN);
                object[] windows = JsonValue.Get(route, "quotaWindows") as object[];
                if (Double.IsNaN(cachedAt) || Double.IsInfinity(cachedAt) || cachedAt <= 0 || windows == null) continue;
                SharedClaudeReading reading = new SharedClaudeReading { ObservedUtc = Epoch.AddMilliseconds(cachedAt), WeekUsed = Double.NaN };
                foreach (object item in windows)
                {
                    Dictionary<string, object> window = JsonValue.AsObject(item);
                    string label = JsonValue.AsString(JsonValue.Get(window, "label"));
                    double used = JsonValue.AsDouble(JsonValue.Get(window, "usedPct"), Double.NaN);
                    if (Double.IsNaN(used) || Double.IsInfinity(used) || used < 0 || used > 100) continue;
                    double resetMs = JsonValue.AsDouble(JsonValue.Get(window, "resetAt"), Double.NaN);
                    DateTime? reset = Double.IsNaN(resetMs) || Double.IsInfinity(resetMs) || resetMs <= 0 ? (DateTime?)null :
                        Epoch.AddMilliseconds(resetMs).ToLocalTime();
                    if (label == "5H") { reading.FiveUsed = used; reading.FiveReset = reset; }
                    else if (label == "7D") { reading.WeekUsed = used; reading.WeekReset = reset; }
                }
                if (Double.IsNaN(reading.WeekUsed) || !reading.WeekReset.HasValue) continue;
                // Routes without an account id stay separate, so they can never stand in for one another.
                string account = JsonValue.AsString(JsonValue.Get(route, "accountId"));
                reading.Account = String.IsNullOrEmpty(account) ? "route:" + entry.Key : account;
                SharedClaudeReading known;
                if (!newest.TryGetValue(reading.Account, out known) || known.ObservedUtc < reading.ObservedUtc) newest[reading.Account] = reading;
            }
            return newest.Values.ToList();
        }
    }
}
