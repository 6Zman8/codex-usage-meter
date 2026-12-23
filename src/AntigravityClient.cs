using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CodexUsageMeter
{
    internal sealed class AntigravityOAuthClient
    {
        internal string Id, Secret;
    }

    // The OAuth client found in the installed Antigravity app: its client ID and every secret-shaped string in the files.
    internal sealed class AntigravityClientCandidates
    {
        internal string Id;
        internal readonly List<string> Secrets = new List<string>();
    }

    // Antigravity's own Google sign-in (installed-app OAuth with PKCE and a loopback callback) and the quota summary
    // the Antigravity app shows, read with the same request shape as Antigravity itself. Not an official public API.
    // Like Codex, the sign-in relies on the installed app: its OAuth client is read from the app's files at login,
    // so the repository carries no client credentials.
    internal sealed class AntigravityUsageAccount : IUsageAccount
    {
        // Project number of Antigravity's consumer OAuth client; the app also carries a client that returns placeholder quotas.
        internal const string ClientProject = "1071006060591";
        internal static readonly string[] InstalledFiles = { Path.Combine("resources", "bin", "language_server.exe"), Path.Combine("resources", "app.asar") };
        internal const string AuthorizeEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
        internal const string TokenEndpoint = "https://oauth2.googleapis.com/token";
        internal const string UserInfoEndpoint = "https://www.googleapis.com/oauth2/v1/userinfo?alt=json";
        internal const string LoadEndpoint = "https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist";
        internal const string QuotaEndpoint = "https://daily-cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary";
        internal const string ClientUserAgent = "antigravity/hub/2.19.1 windows/amd64";
        internal const string CallbackPath = "/oauth-callback";
        internal const string CredentialFileName = "credentials.json", ManualSubscriptionFile = "subscription-manual.json";
        internal const string Organization = "google";
        internal static readonly string Scope = String.Join(" ", new[] { "cloud-platform", "userinfo.email", "userinfo.profile", "cclog", "experimentsandconfigs" }
            .Select(name => "https://www.googleapis.com/auth/" + name));
        internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(50), PlanInterval = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(2), MaximumBackoff = TimeSpan.FromMinutes(10);
        private const int MaximumBytes = 1024 * 1024;
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly Func<ClaudeRequest, CancellationToken, Task<ClaudeResponse>> _transport;
        private readonly Func<DateTime> _now;
        private readonly Func<AntigravityClientCandidates> _installedClient;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private CancellationTokenSource _loginCancellation;
        private Task _login;
        private string _loginUrl;
        private DateTime _retryAt, _nextPoll;
        private int _rateLimitStreak;
        private AccountSnapshot _lastGood;
        private string _lastGoodCredentials, _terminalCredentials;
        private AccountProviderException _terminalError;
        private bool _disposed;

        public AccountProvider Provider { get { return AccountProviders.Antigravity; } }
        public string ProfileRoot { get; private set; }
        public event EventHandler AccountChanged;

        internal AntigravityUsageAccount(string profileRoot) : this(profileRoot, ClaudeUsageAccount.SendAsync, () => DateTime.UtcNow, ReadInstalledClient) { }
        internal AntigravityUsageAccount(string profileRoot, Func<ClaudeRequest, CancellationToken, Task<ClaudeResponse>> transport, Func<DateTime> now,
            Func<AntigravityClientCandidates> installedClient)
        { ProfileRoot = Path.GetFullPath(profileRoot); _transport = transport; _now = now; _installedClient = installedClient; }

        private sealed class Credentials
        {
            internal string Raw, Access, Refresh, Account, Email, Project, Plan, ClientId, ClientSecret;
            internal DateTime Expires, PlanChecked;
            internal Credentials Copy() { return (Credentials)MemberwiseClone(); }
        }

        private sealed class Session
        {
            internal Credentials Credentials;
            internal bool Renewed;
        }

        private string CredentialPath { get { return Path.Combine(ProfileRoot, CredentialFileName); } }

        // A manual refresh reads usage again even inside the poll interval; a Retry-After wait still applies.
        internal void ExpireCachedReading() { _nextPoll = default(DateTime); }

        public async Task<AccountSnapshot> RefreshAsync()
        {
            AccountSnapshot snapshot = new AccountSnapshot { ProviderId = Provider.Id, UpdatedAt = _now().ToLocalTime() };
            bool entered = false;
            string raw = null, account = null;
            Session session = null;
            try
            {
                await _gate.WaitAsync(_lifetime.Token).ConfigureAwait(false); entered = true;
                if (_login != null && !_login.IsCompleted)
                    throw Fault(AccountErrorKind.LoginRequired, "브라우저에서 Google 로그인을 마쳐 주세요. 다른 계정은 계속 갱신됩니다.");
                raw = ReadOptional(CredentialPath);
                if (raw == null)
                    throw Fault(AccountErrorKind.LoginRequired, "연결에서 Antigravity에 쓰는 Google 계정으로 로그인해 주세요.");
                if (raw == _terminalCredentials && _terminalError != null) throw _terminalError;
                session = new Session { Credentials = ParseCredentials(raw) };
                account = session.Credentials.Account;
                snapshot.IsAuthenticated = true;
                if (_now() < _retryAt)
                    throw Fault(AccountErrorKind.RateLimited, "Antigravity 요청이 많아 잠시 대기합니다. " + _retryAt.ToLocalTime().ToString("HH:mm") + " 이후 자동으로 다시 확인합니다.");
                if (_lastGood != null && raw == _lastGoodCredentials && _now() < _nextPoll) return Refreshed(_lastGood);
                if (session.Credentials.Access == null || session.Credentials.Expires <= _now().AddMinutes(1))
                { session.Credentials = await RenewAsync(session.Credentials, _lifetime.Token).ConfigureAwait(false); session.Renewed = true; }
                if (_now() - session.Credentials.PlanChecked >= PlanInterval || session.Credentials.PlanChecked > _now())
                    await LoadPlanAsync(session, _lifetime.Token).ConfigureAwait(false);
                string project = session.Credentials.Project;
                ClaudeResponse quota = await AuthorizedAsync(session, QuotaEndpoint, Serialize(project == null
                    ? new Dictionary<string, object>() : new Dictionary<string, object> { { "project", project } }), _lifetime.Token).ConfigureAwait(false);
                Credentials credentials = session.Credentials;
                DateTime observed = _now();
                if (ReadOptional(CredentialPath) != credentials.Raw)
                    throw Fault(AccountErrorKind.IdentityMismatch, "조회 중 계정이 바뀌어 이번 사용량을 저장하지 않았습니다. 다시 연결 상태를 확인해 주세요.");
                List<QuotaGroup> groups = ParseQuotaGroups(ParseObject(quota.Body));
                if (groups.Count == 0)
                    throw Fault(AccountErrorKind.QuotaUnavailable, "Antigravity가 유효한 5시간·주간 한도를 제공하지 않았습니다.");
                snapshot.QuotaGroups = groups;
                snapshot.Primary = groups[0].Primary; snapshot.Secondary = groups[0].Secondary;
                snapshot.Email = credentials.Email;
                snapshot.PlanType = credentials.Plan;
                snapshot.RemoteAccountId = credentials.Account;
                snapshot.RemoteOrganizationId = Organization;
                snapshot.IdentityVerified = true;
                snapshot.HistoryKey = UsageHistoryStore.ProviderAccountKey(Provider.Id, credentials.Account, Organization);
                snapshot.RateLimitsObservedAtUtc = observed;
                snapshot.ResetCreditCount = 0;
                snapshot.ResetCreditsNote = "Antigravity는 한도 초기화권을 제공하지 않습니다.";
                snapshot.Subscription = ReadManualSubscription(ProfileRoot, credentials.Account, observed.ToLocalTime());
                _lastGood = snapshot; _lastGoodCredentials = credentials.Raw; _rateLimitStreak = 0;
                _nextPoll = observed + PollInterval;
            }
            catch (Exception error)
            {
                AccountProviderException safe = SafeError(error, _lifetime.IsCancellationRequested);
                snapshot.ErrorKind = safe.Kind; snapshot.Error = safe.Message;
                snapshot.Primary = null; snapshot.Secondary = null; snapshot.QuotaGroups = null; snapshot.HistoryKey = null;
                snapshot.IdentityVerified = false; snapshot.RateLimitsObservedAtUtc = default(DateTime);
                if (safe.Kind == AccountErrorKind.LoginRequired || safe.Kind == AccountErrorKind.UnsupportedAuthentication) snapshot.IsAuthenticated = false;
                snapshot.NotLinked = raw == null && safe.Kind == AccountErrorKind.LoginRequired;
                // Renewal and plan reloads rewrite the sign-in during a poll; the text now on disk is the one to block.
                string current = session != null ? session.Credentials.Raw : raw;
                if (current != null && (safe.Kind == AccountErrorKind.LoginRequired || safe.Kind == AccountErrorKind.ScopeDenied ||
                    safe.Kind == AccountErrorKind.RenewalBlocked || safe.Kind == AccountErrorKind.IdentityMismatch))
                { _terminalCredentials = current; _terminalError = safe; }
                snapshot.RetryAfterUtc = _retryAt > _now() ? (DateTime?)_retryAt : null;
                if (safe.Kind == AccountErrorKind.RateLimited && _lastGood != null && account != null && account == _lastGood.RemoteAccountId)
                {
                    // Throttling does not make the same Google account's last verified reading wrong, even after the sign-in
                    // file was rewritten; keep showing it with its own time. No new history.
                    AccountSnapshot kept = Refreshed(_lastGood);
                    kept.UpdatedAt = snapshot.UpdatedAt; kept.HistoryKey = null; kept.ErrorKind = safe.Kind; kept.RetryAfterUtc = snapshot.RetryAfterUtc;
                    kept.Error = "Antigravity 요청 제한으로 " + _lastGood.RateLimitsObservedAtUtc.ToLocalTime().ToString("HH:mm") +
                        "에 받은 값을 표시합니다. " + _retryAt.ToLocalTime().ToString("HH:mm") + " 이후 다시 확인합니다.";
                    return kept;
                }
                if (safe.Kind != AccountErrorKind.RateLimited) { _lastGood = null; _lastGoodCredentials = null; }
                if (snapshot.IsAuthenticated && account != null)
                {
                    // The entered renewal date belongs to the slot's Google account, not to this poll's outcome.
                    snapshot.RemoteAccountId = account;
                    snapshot.Subscription = ReadManualSubscription(ProfileRoot, account, _now().ToLocalTime());
                }
            }
            finally { if (entered) _gate.Release(); }
            return snapshot;
        }

        // A reused reading still shows the current manual renewal date (it may have been edited or passed midnight).
        private AccountSnapshot Refreshed(AccountSnapshot reading)
        {
            AccountSnapshot copy = reading.ShallowCopy();
            copy.Subscription = ReadManualSubscription(ProfileRoot, reading.RemoteAccountId, _now().ToLocalTime());
            return copy;
        }

        public async Task<AccountLoginPrompt> StartLoginAsync()
        {
            try
            {
                // Read and verified before the browser opens, so a missing or changed app is reported at once.
                AntigravityOAuthClient client = await ResolveClientAsync(_lifetime.Token).ConfigureAwait(false);
                await _gate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
                try
                {
                    if (_login != null && !_login.IsCompleted) return LoginPrompt();
                    Directory.CreateDirectory(ProfileRoot);
                    ClaudeLoopbackLogin browser = new ClaudeLoopbackLogin("Google", CallbackPath,
                        (redirect, challenge, state) => AuthorizeUrl(client.Id, redirect, challenge, state));
                    _loginCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    _loginCancellation.CancelAfter(TimeSpan.FromMinutes(10));
                    _terminalCredentials = null; _terminalError = null; _retryAt = default(DateTime);
                    _loginUrl = browser.AuthorizeUrl;
                    _login = CompleteLoginAsync(browser, client, _loginCancellation.Token);
                    return LoginPrompt();
                }
                finally { _gate.Release(); }
            }
            catch (Exception error) { throw SafeError(error, _lifetime.IsCancellationRequested); }
        }

        internal static string AuthorizeUrl(string clientId, string redirect, string challenge, string state)
        {
            return AuthorizeEndpoint + "?client_id=" + Uri.EscapeDataString(clientId) + "&redirect_uri=" + Uri.EscapeDataString(redirect) +
                "&response_type=code&scope=" + Uri.EscapeDataString(Scope) + "&access_type=offline&prompt=consent&code_challenge=" + challenge +
                "&code_challenge_method=S256&state=" + state;
        }

        // The app's files hold several secret-shaped strings. Google authenticates the client before the grant, so with a
        // dummy refresh token only the client's own secret gets past invalid_client to invalid_grant; nothing is granted.
        private async Task<AntigravityOAuthClient> ResolveClientAsync(CancellationToken cancellation)
        {
            AntigravityClientCandidates found = await Task.Run(_installedClient, cancellation).ConfigureAwait(false);
            if (found == null || found.Id == null || found.Secrets.Count == 0)
                throw Fault(AccountErrorKind.InstallNeeded, "이 PC에서 Antigravity 앱을 찾지 못했습니다. Antigravity를 설치한 뒤 다시 연결해 주세요.");
            foreach (string secret in found.Secrets)
            {
                cancellation.ThrowIfCancellationRequested();
                ClaudeResponse response = await _transport(new ClaudeRequest { Url = TokenEndpoint, Method = "POST", Anthropic = false,
                    Body = Form("grant_type", "refresh_token", "refresh_token", "meter-client-check", "client_id", found.Id, "client_secret", secret) },
                    cancellation).ConfigureAwait(false);
                if (response.Status == 400 && (response.Body ?? "").Contains("\"invalid_grant\""))
                    return new AntigravityOAuthClient { Id = found.Id, Secret = secret };
                if (response.Status != 400 && response.Status != 401)
                    throw Fault(AccountErrorKind.Network, "Google 로그인 서버를 확인하지 못했습니다. 잠시 후 다시 연결해 주세요.");
            }
            throw Fault(AccountErrorKind.InstallNeeded, "Antigravity 앱에서 Google 로그인 정보를 찾지 못했습니다. Antigravity를 최신 버전으로 업데이트한 뒤 다시 연결해 주세요.");
        }

        internal static AntigravityClientCandidates ReadInstalledClient()
        {
            foreach (string root in new[] {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Antigravity"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Antigravity") })
            {
                AntigravityClientCandidates found = new AntigravityClientCandidates();
                foreach (string relative in InstalledFiles)
                {
                    string path = Path.Combine(root, relative);
                    if (!File.Exists(path)) continue;
                    // A running Antigravity keeps its files open for reading only.
                    using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
                        ScanClient(stream, found, 1 << 20);
                }
                if (found.Id != null && found.Secrets.Count > 0) return found;
            }
            return null;
        }

        private static readonly byte[] SecretMarker = Encoding.ASCII.GetBytes("GOCSPX-"), ClientMarker = Encoding.ASCII.GetBytes(ClientProject + "-");
        private static readonly byte[] ClientSuffix = Encoding.ASCII.GetBytes(".apps.googleusercontent.com");
        private const int SecretLength = 28, MaximumClientName = 64;

        // Strings in the app's binaries are packed without separators, so a secret is exactly the marker plus 28 characters.
        // chunk is the read size; each read keeps a tail longer than any value so a value split across reads is seen whole.
        internal static void ScanClient(Stream stream, AntigravityClientCandidates found, int chunk)
        {
            const int Tail = 160;
            byte[] buffer = new byte[chunk + Tail];
            int length = 0;
            while (true)
            {
                int read = stream.Read(buffer, length, buffer.Length - length);
                length += read;
                int limit = read == 0 ? length : Math.Max(0, length - Tail);
                for (int index = 0; index < limit; index++)
                {
                    byte first = buffer[index];
                    if (first == SecretMarker[0] && At(buffer, index, length, SecretMarker))
                    {
                        int start = index + SecretMarker.Length, end = start;
                        while (end < length && end - start < SecretLength && SecretCharacter(buffer[end])) end++;
                        string secret = end - start == SecretLength ? Encoding.ASCII.GetString(buffer, index, end - index) : null;
                        if (secret != null && !found.Secrets.Contains(secret)) found.Secrets.Add(secret);
                    }
                    else if (first == ClientMarker[0] && found.Id == null && At(buffer, index, length, ClientMarker))
                    {
                        int start = index + ClientMarker.Length, end = start;
                        while (end < length && end - start < MaximumClientName && ((buffer[end] >= '0' && buffer[end] <= '9') || (buffer[end] >= 'a' && buffer[end] <= 'z'))) end++;
                        if (end > start && At(buffer, end, length, ClientSuffix))
                            found.Id = Encoding.ASCII.GetString(buffer, index, end + ClientSuffix.Length - index);
                    }
                }
                if (read == 0) return;
                Buffer.BlockCopy(buffer, limit, buffer, 0, length - limit);
                length -= limit;
            }
        }

        private static bool At(byte[] buffer, int index, int length, byte[] marker)
        {
            if (index + marker.Length > length) return false;
            for (int offset = 0; offset < marker.Length; offset++) if (buffer[index + offset] != marker[offset]) return false;
            return true;
        }

        private static bool SecretCharacter(byte value)
        { return (value >= '0' && value <= '9') || (value >= 'a' && value <= 'z') || (value >= 'A' && value <= 'Z') || value == '-' || value == '_'; }

        private AccountLoginPrompt LoginPrompt()
        {
            CancellationTokenSource cancellation = _loginCancellation;
            return new AccountLoginPrompt { Completion = _login, Cancel = () => cancellation.Cancel(), VerificationUrl = _loginUrl,
                Message = "브라우저에서 Antigravity에 쓰는 Google 계정으로 로그인해 주세요. 로그인이 끝나면 브라우저를 닫아도 모델군별 5시간·주간 한도가 자동 갱신됩니다." };
        }

        private async Task CompleteLoginAsync(ClaudeLoopbackLogin browser, AntigravityOAuthClient client, CancellationToken cancellation)
        {
            try
            {
                using (browser)
                    await browser.ReceiveAsync(code => ExchangeAsync(browser, client, code, cancellation), cancellation).ConfigureAwait(false);
            }
            catch (Exception error) { throw SafeError(error, cancellation.IsCancellationRequested); }
            finally
            {
                EventHandler changed = AccountChanged;
                if (!_disposed && changed != null) changed(this, EventArgs.Empty);
            }
        }

        private async Task ExchangeAsync(ClaudeLoopbackLogin browser, AntigravityOAuthClient client, string code, CancellationToken cancellation)
        {
            ClaudeResponse response = await RequestAsync(new ClaudeRequest { Url = TokenEndpoint, Method = "POST", Anthropic = false,
                Body = Form("grant_type", "authorization_code", "code", code, "redirect_uri", browser.RedirectUri, "client_id", client.Id,
                    "client_secret", client.Secret, "code_verifier", browser.Verifier) }, cancellation).ConfigureAwait(false);
            Dictionary<string, object> token = ParseObject(response.Body);
            double seconds = TokenLifetime(token, AccountErrorKind.InvalidResponse, "Google 로그인 응답을 확인하지 못했습니다. 다시 연결해 주세요.");
            string access = Text(token, "access_token"), refresh = Text(token, "refresh_token");
            if (String.IsNullOrWhiteSpace(refresh))
                throw Fault(AccountErrorKind.RenewalBlocked, "Google이 자동 갱신 권한을 주지 않았습니다. 연결에서 다시 로그인해 주세요.");
            ClaudeResponse profile = await RequestAsync(new ClaudeRequest { Url = UserInfoEndpoint, AccessToken = access, Anthropic = false }, cancellation).ConfigureAwait(false);
            Dictionary<string, object> user = ParseObject(profile.Body);
            string account = JsonValue.AsString(JsonValue.Get(user, "id"));
            if (String.IsNullOrWhiteSpace(account) || !account.All(Char.IsDigit))
                throw Fault(AccountErrorKind.IdentityUnavailable, "Google 계정 식별을 확인하지 못해 연결하지 않았습니다.");
            // The client is kept with the sign-in, so renewals need neither the app nor its files.
            Credentials credentials = new Credentials { Access = access, Refresh = refresh, Expires = _now().AddSeconds(seconds),
                Account = account, Email = Text(user, "email"), ClientId = client.Id, ClientSecret = client.Secret };
            cancellation.ThrowIfCancellationRequested();
            ClaudeUsageAccount.AtomicWrite(CredentialPath, Serialize(credentials));
        }

        public async Task LogoutAsync()
        {
            if (_loginCancellation != null && _login != null && !_login.IsCompleted) _loginCancellation.Cancel();
            if (_login != null) { try { await _login.ConfigureAwait(false); } catch (AccountProviderException) { } }
            await _gate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            try
            {
                // Only this slot's own sign-in is removed; the Antigravity app keeps its own.
                if (File.Exists(CredentialPath)) File.Delete(CredentialPath);
                _terminalCredentials = null; _terminalError = null; _retryAt = default(DateTime); _lastGood = null; _lastGoodCredentials = null;
            }
            catch (Exception error) { throw SafeError(error, _lifetime.IsCancellationRequested); }
            finally { _gate.Release(); }
        }

        private async Task<Credentials> RenewAsync(Credentials old, CancellationToken cancellation)
        {
            ClaudeResponse response = await RequestAsync(new ClaudeRequest { Url = TokenEndpoint, Method = "POST", Anthropic = false,
                Body = Form("grant_type", "refresh_token", "refresh_token", old.Refresh, "client_id", old.ClientId, "client_secret", old.ClientSecret) },
                cancellation).ConfigureAwait(false);
            Dictionary<string, object> token = ParseObject(response.Body);
            double seconds = TokenLifetime(token, AccountErrorKind.RenewalBlocked, "Google 인증 갱신 응답을 확인하지 못했습니다. 연결에서 다시 로그인해 주세요.");
            string refresh = Text(token, "refresh_token");
            Credentials renewed = old.Copy();
            renewed.Access = Text(token, "access_token");
            renewed.Refresh = String.IsNullOrEmpty(refresh) ? old.Refresh : refresh;
            renewed.Expires = _now().AddSeconds(seconds);
            return Store(old, renewed, cancellation);
        }

        // Plan and Code Assist project change rarely; they are read at most every 30 minutes and kept with the sign-in.
        private async Task LoadPlanAsync(Session session, CancellationToken cancellation)
        {
            ClaudeResponse response = await AuthorizedAsync(session, LoadEndpoint, Serialize(new Dictionary<string, object> { { "metadata",
                new Dictionary<string, object> { { "ideType", "ANTIGRAVITY" }, { "platform", "PLATFORM_UNSPECIFIED" }, { "pluginType", "GEMINI" } } } }),
                cancellation).ConfigureAwait(false);
            Dictionary<string, object> body = ParseObject(response.Body);
            Credentials old = session.Credentials, updated = old.Copy();
            updated.Plan = PlanOf(body) ?? old.Plan;
            updated.Project = ProjectOf(body) ?? old.Project;
            updated.PlanChecked = _now();
            session.Credentials = Store(old, updated, cancellation);
        }

        internal static string PlanOf(Dictionary<string, object> body)
        {
            foreach (string key in new[] { "paidTier", "currentTier" })
            {
                string name = Text(JsonValue.AsObject(JsonValue.Get(body, key)), "name");
                if (!String.IsNullOrWhiteSpace(name)) return name.Trim();
            }
            return null;
        }

        internal static string ProjectOf(Dictionary<string, object> body)
        {
            object project = JsonValue.Get(body, "cloudaicompanionProject");
            string id = project as string ?? Text(JsonValue.AsObject(project), "id");
            return String.IsNullOrWhiteSpace(id) ? null : id.Trim();
        }

        private Credentials Store(Credentials old, Credentials updated, CancellationToken cancellation)
        {
            string text = Serialize(updated);
            cancellation.ThrowIfCancellationRequested();
            if (ReadOptional(CredentialPath) != old.Raw)
                throw Fault(AccountErrorKind.IdentityMismatch, "다른 로그인에서 인증을 변경하여 갱신 저장을 취소했습니다.");
            ClaudeUsageAccount.AtomicWrite(CredentialPath, text);
            return ParseCredentials(text);
        }

        private async Task<ClaudeResponse> AuthorizedAsync(Session session, string url, string body, CancellationToken cancellation)
        {
            Func<ClaudeRequest> request = () => new ClaudeRequest { Url = url, Method = "POST", ContentType = "application/json", Body = body,
                AccessToken = session.Credentials.Access, UserAgent = ClientUserAgent, Anthropic = false };
            cancellation.ThrowIfCancellationRequested();
            ClaudeResponse response = await _transport(request(), cancellation).ConfigureAwait(false);
            // An access token can be revoked before its stated expiry; one renewal per refresh, then the status decides.
            if (response.Status == 401 && !session.Renewed)
            {
                session.Credentials = await RenewAsync(session.Credentials, cancellation).ConfigureAwait(false);
                session.Renewed = true;
                cancellation.ThrowIfCancellationRequested();
                response = await _transport(request(), cancellation).ConfigureAwait(false);
            }
            return Check(response, url, cancellation);
        }

        private async Task<ClaudeResponse> RequestAsync(ClaudeRequest request, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            return Check(await _transport(request, cancellation).ConfigureAwait(false), request.Url, cancellation);
        }

        private ClaudeResponse Check(ClaudeResponse response, string url, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (response.Status == 401 || (url == TokenEndpoint && response.Status == 400))
                throw Fault(AccountErrorKind.LoginRequired, "Google 인증이 만료되었거나 취소되었습니다. 연결에서 다시 로그인해 주세요.");
            if (response.Status == 403)
                throw Fault(AccountErrorKind.ScopeDenied, "Antigravity 사용량 조회가 거부되었습니다. 이 Google 계정으로 Antigravity를 한 번 사용한 뒤 다시 연결해 주세요.");
            if (response.Status == 429)
            {
                double seconds;
                DateTimeOffset date;
                if (!Double.TryParse(response.RetryAfter, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) || !Finite(seconds))
                    seconds = DateTimeOffset.TryParse(response.RetryAfter, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date)
                        ? (date.UtcDateTime - _now()).TotalSeconds : 0;
                if (seconds <= 0)
                    seconds = Math.Min(MaximumBackoff.TotalSeconds, FirstBackoff.TotalSeconds * Math.Pow(2, Math.Min(_rateLimitStreak, 10)));
                _rateLimitStreak++;
                _retryAt = _now().AddSeconds(Math.Max(1, Math.Min(86400, seconds)));
                throw Fault(AccountErrorKind.RateLimited, "Antigravity 요청이 많아 잠시 대기합니다. 잠시 후 자동으로 다시 확인합니다.");
            }
            if (response.Status != 200)
                throw Fault(AccountErrorKind.Network, "Antigravity 서비스에서 사용량을 확인하지 못했습니다. 잠시 후 다시 시도해 주세요.");
            return response;
        }

        private double TokenLifetime(Dictionary<string, object> token, AccountErrorKind kind, string message)
        {
            string access = Text(token, "access_token"), type = Text(token, "token_type");
            double seconds = Number(JsonValue.Get(token, "expires_in"));
            if (String.IsNullOrWhiteSpace(access) || !Finite(seconds) || seconds <= 0 || seconds > (DateTime.MaxValue - _now()).TotalSeconds ||
                (type != null && !String.Equals(type, "Bearer", StringComparison.OrdinalIgnoreCase)))
                throw Fault(kind, message);
            return seconds;
        }

        // Each group is one model family with its own 5-hour and weekly buckets. The default (Gemini) family comes first.
        internal static List<QuotaGroup> ParseQuotaGroups(Dictionary<string, object> body)
        {
            List<QuotaGroup> groups = new List<QuotaGroup>();
            foreach (object item in JsonValue.AsItems(JsonValue.Get(body, "groups")))
            {
                Dictionary<string, object> group = JsonValue.AsObject(item);
                if (group == null) continue;
                RateWindow five = null, weekly = null;
                foreach (object bucketItem in JsonValue.AsItems(JsonValue.Get(group, "buckets")))
                {
                    Dictionary<string, object> bucket = JsonValue.AsObject(bucketItem);
                    string window = WindowOf(bucket);
                    if (window == "5h") five = five ?? ParseBucket(bucket, 300, "5시간 한도");
                    else if (window == "weekly") weekly = weekly ?? ParseBucket(bucket, 10080, "주간 한도");
                }
                if (five == null && weekly == null) continue;
                groups.Add(new QuotaGroup { Name = GroupName(Text(group, "displayName")), Primary = five, Secondary = weekly });
            }
            return groups.Where(group => group.Name == "Gemini").Concat(groups.Where(group => group.Name != "Gemini")).ToList();
        }

        private static string WindowOf(Dictionary<string, object> bucket)
        {
            string window = (Text(bucket, "window") ?? "").Trim().ToLowerInvariant();
            if (window == "5h" || window == "weekly") return window;
            string id = (Text(bucket, "bucketId") ?? "").Trim().ToLowerInvariant();
            return id.EndsWith("-5h", StringComparison.Ordinal) ? "5h" : id.EndsWith("-weekly", StringComparison.Ordinal) ? "weekly" : null;
        }

        internal static string GroupName(string displayName)
        {
            string name = Regex.Replace((displayName ?? "").Trim(), @"\s+models?$", "", RegexOptions.IgnoreCase).Trim();
            if (name.Length == 0) return "기타 모델";
            if (name.Equals("Gemini", StringComparison.OrdinalIgnoreCase)) return "Gemini";
            if (name.IndexOf("Claude", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("GPT", StringComparison.OrdinalIgnoreCase) >= 0) return "Claude·GPT";
            return name;
        }

        internal static RateWindow ParseBucket(Dictionary<string, object> bucket, int minutes, string name)
        {
            if (bucket == null) return null;
            DateTime? resets = Instant(Text(bucket, "resetTime"));
            object value = JsonValue.Get(bucket, "remainingFraction") ?? JsonValue.Get(JsonValue.AsObject(JsonValue.Get(bucket, "remaining")), "remainingFraction");
            double fraction = Number(value);
            // Protobuf JSON omits a zero fraction; an exhausted bucket still carries its reset time.
            if (value == null && resets.HasValue) fraction = 0;
            if (Object.Equals(JsonValue.Get(bucket, "disabled"), true)) fraction = 0;
            if (!Finite(fraction) || fraction < 0 || fraction > 1) return null;
            double remaining = Math.Round(fraction * 100, 4);
            return new RateWindow { Name = name, RemainingPercent = remaining, UsedPercent = 100 - remaining, DurationMinutes = minutes, ResetsAt = resets };
        }

        private static DateTime? Instant(string raw)
        {
            DateTimeOffset value;
            // A reset without a timezone is not a confirmed instant. Local like the other providers' resets.
            return raw != null && (raw.EndsWith("Z", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(raw, @"[+-]\d{2}:\d{2}$")) &&
                DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out value) ? (DateTime?)value.LocalDateTime : null;
        }

        // Google does not report the Google One renewal date to Antigravity, so the person enters it once per account.
        internal static AccountSubscriptionInfo ReadManualSubscription(string profileRoot, string account, DateTime now)
        {
            string anchor, cycle;
            if (!ReadManualInput(profileRoot, account, out anchor, out cycle)) return null;
            SubscriptionEntry entry = new SubscriptionEntry { AnchorDate = anchor, Cycle = cycle };
            try { return new AccountSubscriptionInfo { Date = entry.NextRenewal(now.Date), Kind = "renewal", CheckedAt = now }; }
            catch (FormatException) { return null; }
            catch (ArgumentException) { return null; }
        }

        internal static bool ReadManualInput(string profileRoot, string account, out string anchor, out string cycle)
        {
            anchor = null; cycle = null;
            Dictionary<string, object> saved;
            try { saved = ParseObject(ReadOptional(Path.Combine(profileRoot, ManualSubscriptionFile)) ?? "{}"); }
            catch (AccountProviderException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            DateTime date;
            // A date entered for another Google account in this slot does not belong to the current sign-in.
            if (String.IsNullOrEmpty(account) || Text(saved, "account") != account || !SubscriptionEntry.TryParseDate(Text(saved, "anchorDate"), out date))
                return false;
            anchor = Text(saved, "anchorDate");
            cycle = Text(saved, "cycle") == "yearly" ? "yearly" : "monthly";
            return true;
        }

        // An empty anchor removes the entered date.
        internal static void SaveManualSubscription(string profileRoot, string account, string anchor, string cycle)
        {
            string path = Path.Combine(profileRoot, ManualSubscriptionFile);
            if (String.IsNullOrEmpty(account)) throw new ArgumentException("연결된 Google 계정을 확인한 뒤 다시 시도해 주세요.");
            if (String.IsNullOrWhiteSpace(anchor)) { if (File.Exists(path)) File.Delete(path); return; }
            DateTime date;
            if (!SubscriptionEntry.TryParseDate(anchor, out date) || (cycle != "monthly" && cycle != "yearly"))
                throw new ArgumentException("갱신일을 저장할 수 없습니다.");
            ClaudeUsageAccount.AtomicWrite(path, Serialize(new Dictionary<string, object> {
                { "account", account }, { "anchorDate", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }, { "cycle", cycle } }));
        }

        private static Credentials ParseCredentials(string raw)
        {
            Dictionary<string, object> document = ParseObject(raw);
            string refresh = Text(document, "refreshToken"), account = Text(document, "account");
            string clientId = Text(document, "clientId"), clientSecret = Text(document, "clientSecret");
            if (String.IsNullOrWhiteSpace(refresh) || String.IsNullOrWhiteSpace(account) || String.IsNullOrWhiteSpace(clientId) || String.IsNullOrWhiteSpace(clientSecret))
                throw Fault(AccountErrorKind.LoginRequired, "이 칸의 Google 인증을 확인하지 못했습니다. 다시 연결해 주세요.");
            return new Credentials { Raw = raw, Access = Text(document, "accessToken"), Refresh = refresh, Account = account, ClientId = clientId, ClientSecret = clientSecret,
                Email = Text(document, "email"), Project = Text(document, "project"), Plan = Text(document, "plan"),
                Expires = Milliseconds(JsonValue.Get(document, "expiresAt")), PlanChecked = Milliseconds(JsonValue.Get(document, "planCheckedAt")) };
        }

        private static string Serialize(Credentials value)
        {
            Dictionary<string, object> document = new Dictionary<string, object> {
                { "refreshToken", value.Refresh }, { "accessToken", value.Access }, { "expiresAt", (long)(value.Expires - Epoch).TotalMilliseconds },
                { "account", value.Account }, { "email", value.Email }, { "project", value.Project }, { "plan", value.Plan },
                { "clientId", value.ClientId }, { "clientSecret", value.ClientSecret }, { "planCheckedAt", value.PlanChecked <= Epoch ? 0L : (long)(value.PlanChecked - Epoch).TotalMilliseconds } };
            return Serialize(document);
        }

        private static DateTime Milliseconds(object value)
        {
            double number = Number(value);
            return Finite(number) && number > 0 && number < (DateTime.MaxValue - Epoch).TotalMilliseconds ? Epoch.AddMilliseconds(number) : Epoch;
        }

        private static string Form(params string[] pairs)
        {
            StringBuilder text = new StringBuilder();
            for (int index = 0; index + 1 < pairs.Length; index += 2)
                text.Append(index == 0 ? "" : "&").Append(Uri.EscapeDataString(pairs[index])).Append('=').Append(Uri.EscapeDataString(pairs[index + 1]));
            return text.ToString();
        }

        private static string Serialize(object value) { return new JavaScriptSerializer().Serialize(value); }

        private static string ReadOptional(string path)
        {
            if (!File.Exists(path)) return null;
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaximumBytes) throw Fault(AccountErrorKind.InvalidResponse, "Antigravity 인증 파일 크기가 예상 범위를 벗어났습니다.");
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
            }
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
            throw Fault(AccountErrorKind.InvalidResponse, "Antigravity 응답 또는 인증 형식을 확인하지 못했습니다. 다시 연결해 주세요.");
        }

        private static string Text(Dictionary<string, object> value, string key) { return JsonValue.Get(value, key) as string; }
        private static double Number(object value)
        { return value is int || value is long || value is double || value is decimal ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : Double.NaN; }
        private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        private static AccountProviderException Fault(AccountErrorKind kind, string message) { return new AccountProviderException(kind, message); }
        private static AccountProviderException SafeError(Exception error, bool canceled)
        {
            if (error is AccountProviderException) return (AccountProviderException)error;
            if (canceled || error is OperationCanceledException) return Fault(AccountErrorKind.Canceled, "Antigravity 작업을 취소했습니다.");
            if (error is TimeoutException || (error is WebException && ((WebException)error).Status == WebExceptionStatus.Timeout))
                return Fault(AccountErrorKind.Timeout, "Antigravity 응답 시간이 초과되었습니다. 다음 갱신에서 다시 확인합니다.");
            if (error is IOException || error is UnauthorizedAccessException)
                return Fault(AccountErrorKind.Storage, "Antigravity 전용 인증을 안전하게 읽거나 저장하지 못했습니다. 다른 로그인 작업을 마치고 다시 연결해 주세요.");
            return Fault(AccountErrorKind.Network, "Antigravity 연결을 확인하지 못했습니다. 네트워크 상태를 확인해 주세요.");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true; _lifetime.Cancel();
        }
    }
}
