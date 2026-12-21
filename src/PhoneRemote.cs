using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CodexUsageMeter
{
    // Serves the phone app's API on the home network (docs/PHONE_APP.md). Everything lives under /r/<secret>/,
    // so only a phone that scanned the pairing QR code can read the status or send Screen off / Sleep.
    internal sealed class PhoneRemoteServer : IDisposable
    {
        internal const int DefaultPort = 43130;
        internal const string InstallLink = "https://github.com/6Zman8/codex-usage-meter/releases/latest/download/CodexMeterRemote.apk";
        internal static readonly string[] Actions = { "screen-off", "sleep", "wake", "screen-on", "restart", "shutdown" };
        // Added with the signed API; the clear-text /r/ path keeps its original two actions.
        private static readonly string[] SignedOnly = { "wake", "screen-on", "restart", "shutdown" };
        internal const int ClockSkewSeconds = 300;
        private const uint HandleFlagInherit = 1;
        private readonly TcpListener _listener;
        private volatile string _token, _id;
        // Nonces of accepted signed requests until their time leaves the accepted window; only valid signatures add one.
        private readonly Dictionary<string, long> _nonces = new Dictionary<string, long>(StringComparer.Ordinal);
        internal Func<long> Clock = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private volatile byte[] _status = Encoding.UTF8.GetBytes("{\"status\":\"ok\"}");
        private readonly Action<string> _run;
        private readonly SemaphoreSlim _clients = new SemaphoreSlim(8, 8);
        private volatile bool _stopped;
        // Whole-request deadline, so a slow sender cannot hold one of the few connection slots.
        internal int RequestMilliseconds = 5000;

        internal PhoneRemoteServer(IPAddress address, int port, string token, Action<string> run)
        {
            _token = token; _run = run;
            _listener = new TcpListener(address, port);
            // .NET Framework sockets are inheritable: codex app-server, the updater and other children started
            // without shell execute would keep the port open after Stop, so switching off or on again would fail.
            if (!SetHandleInformation(_listener.Server.Handle, HandleFlagInherit, 0))
            {
                Win32Exception error = new Win32Exception();
                _listener.Stop();
                throw error;
            }
            try { _listener.Start(16); }
            catch { _listener.Stop(); throw; }
            Task.Run((Func<Task>)Listen);
        }

        internal int Port { get { return ((IPEndPoint)_listener.LocalEndpoint).Port; } }

        // A new link takes effect at once on the same port; the old link stops working.
        internal string Token { set { _token = value; } }

        // What GET status answers: the PC id and name the app shows, the MAC it wakes, the address it uses outside
        // and whether the screen is on ("on", "off" or "" when unknown).
        internal void SetStatus(string id, string name, string version, string mac, string publicHost, int publicPort, string screen, string wake)
        {
            _id = id;
            _status = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                { "status", "ok" }, { "id", id }, { "name", name }, { "version", version }, { "api", 2 }, { "mac", mac ?? "" },
                { "publicHost", publicHost ?? "" }, { "publicPort", publicHost == null ? 0 : publicPort }, { "wakePort", publicHost == null ? 0 : publicPort },
                { "screen", screen ?? "" }, { "wake", wake ?? "" } }));
        }

        internal static string Sign(string token, string method, string path, string time, string nonce)
        {
            using (HMACSHA256 mac = new HMACSHA256(Encoding.UTF8.GetBytes(token)))
                return Base64Url(mac.ComputeHash(Encoding.UTF8.GetBytes(method + "\n" + path + "\n" + time + "\n" + nonce)));
        }

        private static string Base64Url(byte[] bytes) { return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

        internal static string NewToken() { return RandomText(16); }

        // The PC's stable id in the pairing QR code; 64 bits keep the QR code within version 6.
        internal static string NewId() { return RandomText(8); }

        private static string RandomText(int byteCount)
        {
            byte[] bytes = new byte[byteCount];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        // The home-network IPv4 address the phone on the same Wi-Fi can reach: the source address of the
        // default route when it is a private address on an adapter with a gateway, else the first such address.
        internal static IPAddress LanAddress()
        {
            IPAddress routed = null;
            try
            {
                // Connecting a UDP socket only consults the routing table; no packet is sent.
                using (Socket probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    probe.Connect(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9));
                    routed = ((IPEndPoint)probe.LocalEndPoint).Address;
                }
            }
            catch (SocketException) { /* No IPv4 route while offline; the adapter list below decides. */ }
            List<IPAddress> home = new List<IPAddress>();
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                IPInterfaceProperties properties = adapter.GetIPProperties();
                if (!properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any))) continue;
                home.AddRange(properties.UnicastAddresses.Select(item => item.Address).Where(address =>
                    address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(address)));
            }
            if (routed != null && home.Contains(routed)) return routed;
            return home.FirstOrDefault();
        }

        private static bool IsPrivate(IPAddress address)
        {
            byte[] b = address.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
        }

        // Home network or this PC: where the unsigned /r/<token>/ requests may come from.
        internal static bool IsLocal(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            return address.AddressFamily == AddressFamily.InterNetwork && (IPAddress.IsLoopback(address) || IsPrivate(address));
        }

        // The pairing QR code; the id and token are base64url, so nothing needs escaping.
        internal static string PairLink(string id, IPAddress address, int port, string token)
        {
            return "codexmeter://pair?v=1&id=" + id + "&host=" + address + "&port=" + port.ToString(CultureInfo.InvariantCulture) + "&token=" + token;
        }

        private async Task Listen()
        {
            while (!_stopped)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { break; }
                catch (InvalidOperationException) { break; }
                // Same reason as the listener; a short-lived connection socket needs no failure handling.
                SetHandleInformation(client.Client.Handle, HandleFlagInherit, 0);
                if (!_clients.Wait(0)) { client.Close(); continue; }
                ThreadPool.QueueUserWorkItem(delegate { try { Handle(client); } finally { _clients.Release(); } });
            }
        }

        private void Handle(TcpClient client)
        {
            using (client)
            {
                client.SendTimeout = 5000;
                try
                {
                    NetworkStream stream = client.GetStream();
                    byte[] buffer = new byte[8192];
                    int total = 0, end = -1;
                    Stopwatch clock = Stopwatch.StartNew();
                    while (end < 0)
                    {
                        int remaining = RequestMilliseconds - (int)clock.ElapsedMilliseconds;
                        if (remaining <= 0) return;
                        if (total == buffer.Length)
                        {
                            Reply(stream, 400, "text/plain", Encoding.ASCII.GetBytes("bad request"));
                            // Closing with unread bytes sends a reset, which can discard the reply before the sender reads it.
                            client.Client.Shutdown(SocketShutdown.Send);
                            while (clock.ElapsedMilliseconds < RequestMilliseconds)
                            {
                                client.ReceiveTimeout = Math.Max(1, RequestMilliseconds - (int)clock.ElapsedMilliseconds);
                                if (stream.Read(buffer, 0, buffer.Length) <= 0) break;
                            }
                            return;
                        }
                        client.ReceiveTimeout = remaining;
                        int read = stream.Read(buffer, total, buffer.Length - total);
                        if (read <= 0) return;
                        int from = Math.Max(0, total - 3);
                        total += read;
                        for (int i = from; i + 3 < total && end < 0; i++)
                            if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10) end = i;
                    }
                    string[] lines = Encoding.ASCII.GetString(buffer, 0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string[] request = lines[0].Split(' ');
                    if (request.Length != 3 || !request[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) { Reply(stream, 400, "text/plain", Encoding.ASCII.GetBytes("bad request")); return; }
                    Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length && lines[i].Length > 0; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0) fields[lines[i].Substring(0, colon)] = lines[i].Substring(colon + 1).Trim();
                    }
                    string length;
                    if (fields.ContainsKey("Transfer-Encoding") || (fields.TryGetValue("Content-Length", out length) && length != "0"))
                    { Reply(stream, 413, "text/plain", Encoding.ASCII.GetBytes("no body")); return; }
                    Route(stream, request[0], request[1], fields, ((IPEndPoint)client.Client.RemoteEndPoint).Address);
                }
                catch (Exception) { /* A broken phone connection must never disturb the meter. */ }
            }
        }

        private void Route(Stream stream, string method, string target, Dictionary<string, string> fields, IPAddress source)
        {
            string token = _token;
            int query = target.IndexOf('?');
            if (query >= 0) target = target.Substring(0, query);
            string[] parts = target.Split('/');
            if (parts.Length != 4 || parts[0].Length != 0) { NotFound(stream); return; }
            // /s/<pcId>/ is signed; /r/<token>/ carries the secret in clear text, so it is answered only on the home network.
            bool signed = parts[1] == "s";
            if (signed && !SameToken(parts[2], _id)) { NotFound(stream); return; }
            if (!signed && (parts[1] != "r" || !IsLocal(source) || !SameToken(parts[2], token))) { NotFound(stream); return; }
            string resource = parts[3];
            bool status = resource == "status";
            if (!status && (Array.IndexOf(Actions, resource) < 0 || (!signed && Array.IndexOf(SignedOnly, resource) >= 0))) { NotFound(stream); return; }
            if (method != (status ? "GET" : "POST")) { Reply(stream, 405, "text/plain", Encoding.ASCII.GetBytes("method not allowed")); return; }
            // A custom header cannot be sent cross-site without a preflight this server never approves.
            string marker;
            if (!fields.TryGetValue("X-Codex-Remote", out marker) || marker != "1") { Reply(stream, 403, "text/plain", Encoding.ASCII.GetBytes("forbidden")); return; }
            if (signed && !Verified(stream, method, target, fields, token)) return;
            if (status) { Reply(stream, 200, "application/json; charset=utf-8", _status); return; }
            Reply(stream, 200, "application/json", Encoding.ASCII.GetBytes("{\"status\":\"ok\"}"));
            stream.Flush();
            _run(resource);
        }

        // A bad signature looks like a renewed secret (404); a good one from a wrong clock or a replay gets 409.
        private bool Verified(Stream stream, string method, string path, Dictionary<string, string> fields, string token)
        {
            string time, nonce, signature;
            long seconds;
            if (!fields.TryGetValue("X-Codex-Time", out time) || !fields.TryGetValue("X-Codex-Nonce", out nonce) || !fields.TryGetValue("X-Codex-Signature", out signature) ||
                !Int64.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || nonce.Length < 16 || nonce.Length > 64 ||
                !nonce.All(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_') ||
                !SameToken(signature, Sign(token, method, path, time, nonce)))
            { LinkNotFound(stream); return false; }
            long now = Clock();
            if (Math.Abs(now - seconds) > ClockSkewSeconds)
            {
                Reply(stream, 409, "application/json", Encoding.ASCII.GetBytes("{\"status\":\"clock\",\"time\":" + now.ToString(CultureInfo.InvariantCulture) + "}"));
                return false;
            }
            lock (_nonces)
            {
                foreach (string old in _nonces.Where(item => item.Value < now).Select(item => item.Key).ToList()) _nonces.Remove(old);
                if (_nonces.ContainsKey(nonce)) { Reply(stream, 409, "application/json", Encoding.ASCII.GetBytes("{\"status\":\"replay\"}")); return false; }
                _nonces[nonce] = seconds + ClockSkewSeconds;
            }
            return true;
        }

        private static bool SameToken(string left, string right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            int different = 0; for (int i = 0; i < left.Length; i++) different |= left[i] ^ right[i]; return different == 0;
        }

        private static void NotFound(Stream stream) { Reply(stream, 404, "text/plain", Encoding.ASCII.GetBytes("not found")); }

        // Names this meter, so the app tells a renewed secret here from a stranger's 404 at the same address.
        private void LinkNotFound(Stream stream)
        {
            string id = _id;
            if (id == null) { NotFound(stream); return; }
            Reply(stream, 404, "application/json", Encoding.ASCII.GetBytes("{\"status\":\"link\",\"id\":\"" + id + "\"}"));
        }

        private static void Reply(Stream stream, int status, string type, byte[] body)
        {
            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " Result\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length +
                "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n");
            stream.Write(head, 0, head.Length); stream.Write(body, 0, body.Length);
        }

        public void Dispose() { _stopped = true; _listener.Stop(); }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
    }

    // Where the phone remote keeps its switch, secret, PC id and name; tests supply an in-memory store and a loopback address.
    internal sealed class PhoneRemoteStore
    {
        internal const string TokenKey = "PhoneRemoteToken", IdKey = "PhoneRemoteId", NameKey = "PhoneRemoteName",
            ExternalKey = "PhoneRemoteExternal", PublicHostKey = "PhoneRemotePublicHost";
        internal Func<bool> LoadEnabled;
        internal Action<bool> SaveEnabled;
        internal Func<string, string> LoadValue;
        internal Action<string, string> SaveValue;
        internal string Version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        internal IPAddress Address = IPAddress.Any;
        internal int Port = PhoneRemoteServer.DefaultPort;
        internal Func<IPAddress> FindAddress = PhoneRemoteServer.LanAddress;
        internal Func<int, PhoneRemoteFirewall.State> CheckFirewall = port => PhoneRemoteFirewall.Check(PhoneRemoteFirewall.Program, port);
        // Runs off the UI thread; true when the rule was added (and, given an address, its connection made private).
        internal Func<int, IPAddress, bool> AllowFirewall = (port, makePrivate) => PhoneRemoteFirewall.Allow(PhoneRemoteFirewall.Program, port, makePrivate);
        internal Action<IPAddress> OpenNetworkSettings = PhoneRemoteFirewall.OpenNetworkSettings;
        // Router and network card calls run off the UI thread.
        internal Func<IPAddress, int, string, PhoneRemoteRouter.Opening> OpenRouter = PhoneRemoteRouter.Open;
        internal Func<PhoneRemoteRouter, string, bool> CloseRouter = PhoneRemoteRouter.Close;
        internal Func<IPAddress, PhoneRemoteWake.Card> FindCard = PhoneRemoteWake.Find;
        internal Func<PhoneRemoteWake.Card, int?> AllowWake = PhoneRemoteWake.Allow;

        internal static PhoneRemoteStore User()
        {
            return new PhoneRemoteStore { LoadEnabled = UserSettings.LoadPhoneRemoteEnabled, SaveEnabled = UserSettings.SavePhoneRemoteEnabled,
                LoadValue = UserSettings.LoadPhoneRemoteValue, SaveValue = UserSettings.SavePhoneRemoteValue };
        }

        // Created on first use and kept, so the app recognises a re-scanned PC.
        internal string Ensure(string key, Func<string> create)
        {
            string value = LoadValue(key);
            if (String.IsNullOrEmpty(value)) { value = create(); SaveValue(key, value); }
            return value;
        }

        internal string Name()
        {
            string name = LoadValue(NameKey);
            return String.IsNullOrWhiteSpace(name) ? Environment.MachineName : name.Trim();
        }
    }

    // Windows Firewall blocks the phone unless an inbound rule exists. This PC had prompts on new listeners
    // turned off, so the meter checks the rules itself and offers a one-time elevated rule.
    internal static class PhoneRemoteFirewall
    {
        internal enum State { Allowed, Blocked, PublicNetwork }
        internal const string RuleName = "CodexUsageMeter Phone Remote";
        private const int ProfilePrivate = 2, ProfilePublic = 4;

        internal static string Program { get { return Assembly.GetExecutingAssembly().Location; } }

        // Reads the policy through the firewall COM API, which needs no elevation.
        internal static State Check(string program, int port)
        {
            object policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2"));
            int current = (int)Get(policy, "CurrentProfileTypes");
            bool allowed = false;
            foreach (object rule in (System.Collections.IEnumerable)Get(policy, "Rules"))
            {
                if (!(bool)Get(rule, "Enabled") || (int)Get(rule, "Direction") != 1 || (int)Get(rule, "Action") != 1) continue;
                if (((int)Get(rule, "Profiles") & current) == 0) continue;
                int protocol = (int)Get(rule, "Protocol");
                if (protocol != 6 && protocol != 256) continue;
                if (RuleAllows(Get(rule, "ApplicationName") as string, Get(rule, "LocalPorts") as string, program, port)) { allowed = true; break; }
            }
            if (allowed) return State.Allowed;
            return (current & ProfilePublic) != 0 && (current & ProfilePrivate) == 0 ? State.PublicNetwork : State.Blocked;
        }

        // Rules without a program and port are usually scoped to a Store package or service, which COM does not
        // show reliably; trust only rules naming this program or naming this port.
        internal static bool RuleAllows(string application, string ports, string program, int port)
        {
            bool forProgram = !String.IsNullOrEmpty(application) && String.Equals(Environment.ExpandEnvironmentVariables(application), program, StringComparison.OrdinalIgnoreCase);
            bool forPort = String.IsNullOrEmpty(application) && !String.IsNullOrEmpty(ports) && ports != "*";
            return (forProgram || forPort) && PortMatches(ports, port);
        }

        internal static bool PortMatches(string ports, int port)
        {
            if (String.IsNullOrEmpty(ports) || ports == "*") return true;
            foreach (string part in ports.Split(','))
            {
                string[] range = part.Trim().Split('-');
                int low, high;
                if (range.Length == 1 && Int32.TryParse(range[0], out low) && low == port) return true;
                if (range.Length == 2 && Int32.TryParse(range[0], out low) && Int32.TryParse(range[1], out high) && low <= port && port <= high) return true;
            }
            return false;
        }

        // Private networks only, this program only, this port only. A positive interface index also switches that
        // one connection to the private profile, in the same administrator prompt.
        internal static string Command(string program, int port, int privateInterface)
        {
            string p = port.ToString(CultureInfo.InvariantCulture);
            string command = "/c netsh advfirewall firewall delete rule name=\"" + RuleName + "\" >nul & netsh advfirewall firewall add rule name=\"" + RuleName +
                "\" dir=in action=allow protocol=TCP localport=" + p + " profile=private program=\"" + program + "\"";
            if (privateInterface > 0)
                command += " && powershell -NoProfile -NonInteractive -Command \"Set-NetConnectionProfile -InterfaceIndex " +
                    privateInterface.ToString(CultureInfo.InvariantCulture) + " -NetworkCategory Private -ErrorAction Stop\"";
            return command;
        }

        // The adapter holding the address in the pairing QR code.
        internal static NetworkInterface Adapter(IPAddress address)
        {
            if (address == null) return null;
            return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(adapter => adapter.GetIPProperties().UnicastAddresses.Any(item => item.Address.Equals(address)));
        }

        // Opens the Settings page for that connection's kind, where its network profile type is changed.
        internal static void OpenNetworkSettings(IPAddress address)
        {
            NetworkInterface adapter = Adapter(address);
            string page = adapter == null ? "ms-settings:network-status"
                : adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "ms-settings:network-wifi"
                : adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "ms-settings:network-ethernet" : "ms-settings:network-status";
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
        }

        internal static bool Allow(string program, int port, IPAddress makePrivate)
        {
            int privateInterface = 0;
            if (makePrivate != null)
            {
                NetworkInterface adapter = Adapter(makePrivate);
                if (adapter == null) return false;
                privateInterface = adapter.GetIPProperties().GetIPv4Properties().Index;
            }
            try
            {
                using (Process process = Process.Start(new ProcessStartInfo("cmd.exe", Command(program, port, privateInterface)) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }))
                {
                    process.WaitForExit();
                    return process.ExitCode == 0;
                }
            }
            catch (Win32Exception) { return false; } // The user declined the administrator prompt.
        }

        private static object Get(object target, string name)
        {
            return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null);
        }
    }

    // The Settings section: toggle, app install and PC pairing QR codes, the name the app shows,
    // and a button to replace the secret.
    internal sealed class PhoneRemoteSettings : IDisposable
    {
        private readonly Window _window;
        private readonly PhoneRemoteStore _store;
        private readonly CheckBox _toggle;
        private readonly Button _reset, _firewall, _network;
        private readonly TextBlock _firewallText;
        private readonly TextBox _name;
        private readonly Action<string> _footer;
        private readonly Action _screenOff, _sleep, _screenOn, _restart, _shutdown;
        private PhoneRemoteDisplay _display;
        // "on", "off" or "" before Windows has reported the display state.
        private string _screen = "";
        private readonly DispatcherTimer _retry, _refresh;
        private readonly CheckBox _external;
        private readonly TextBox _publicHost;
        private readonly TextBlock _externalText, _wakeText;
        private readonly Button _wake;
        private readonly PhoneRemoteKeepAwake _keepAwake = new PhoneRemoteKeepAwake();
        private PhoneRemoteServer _server;
        private bool _allowed, _setting, _disposed;
        // One router conversation at a time; _again repeats it with the latest switches. _mapped: the router may hold our forwarding.
        private bool _busy, _again, _mapped;
        // The allow button ran; a card still not armed afterwards points at the BIOS or the driver.
        private bool _wakeTried;
        // The last router answer, and the last one that gave an outside address (what the status publishes).
        private PhoneRemoteRouter.Opening _opened, _published;
        // The router that holds our forwarding, closed directly rather than searched for again.
        private PhoneRemoteRouter _router;
        private PhoneRemoteWake.Card _card;
        // The address whose connection is on a public network, or null; the firewall button then also makes it private.
        private IPAddress _publicAddress;

        // The pairing link the QR code shows, or null while it is hidden.
        internal string PairLink { get; private set; }

        internal PhoneRemoteSettings(Window window, PhoneRemoteStore store, Action<string> footer, Action screenOff, Action sleep, Action screenOn, Action restart, Action shutdown)
        {
            _window = window; _store = store; _footer = footer; _screenOff = screenOff; _sleep = sleep; _screenOn = screenOn; _restart = restart; _shutdown = shutdown;
            _toggle = (CheckBox)window.FindName("PhoneRemoteCheckBox");
            _reset = (Button)window.FindName("PhoneRemoteResetButton");
            _firewall = (Button)window.FindName("PhoneRemoteFirewallButton");
            _firewallText = (TextBlock)window.FindName("PhoneRemoteFirewallText");
            _network = (Button)window.FindName("PhoneRemoteNetworkButton");
            _network.Click += delegate
            {
                try { _store.OpenNetworkSettings(_publicAddress); }
                catch (Exception ex) { _footer("Windows 네트워크 설정을 열지 못했습니다: " + ex.Message); }
            };
            _name = (TextBox)window.FindName("PhoneRemoteNameText");
            _name.Text = store.Name();
            _name.LostKeyboardFocus += delegate { SaveName(); };
            _name.KeyDown += (sender, e) => { if (e.Key == System.Windows.Input.Key.Enter) SaveName(); };
            _firewall.Click += delegate
            {
                _firewall.IsEnabled = false;
                int port = _store.Port;
                IPAddress makePrivate = _publicAddress;
                Task.Run(() => _store.AllowFirewall(port, makePrivate)).ContinueWith(task => _window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    _firewall.IsEnabled = true;
                    bool added = task.Status == TaskStatus.RanToCompletion && task.Result;
                    if (makePrivate == null)
                        _footer(added ? "폰 리모컨: Windows 방화벽에서 폰 연결을 허용했습니다." : "폰 리모컨: 방화벽 허용이 취소되었거나 실패했습니다.");
                    else
                        _footer(added ? "폰 리모컨: 이 연결을 개인 네트워크로 바꾸고 방화벽에서 폰 연결을 허용했습니다."
                            : "폰 리모컨: 개인 네트워크 변경이 취소되었거나 실패했습니다. 'Windows 네트워크 설정 열기'로 직접 바꿔 주세요.");
                    Apply();
                })));
            };
            _retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _retry.Tick += delegate { Apply(); };
            // A router restart forgets UPnP forwarding; renewing it brings the outside address back.
            _refresh = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
            _refresh.Tick += delegate { Apply(); };
            _external = (CheckBox)window.FindName("PhoneRemoteExternalCheckBox");
            _external.IsChecked = store.LoadValue(PhoneRemoteStore.ExternalKey) == "1";
            _external.Checked += delegate { ExternalChanged(); };
            _external.Unchecked += delegate { ExternalChanged(); };
            _publicHost = (TextBox)window.FindName("PhoneRemotePublicHostText");
            _publicHost.Text = store.LoadValue(PhoneRemoteStore.PublicHostKey) ?? "";
            _publicHost.LostKeyboardFocus += delegate { SavePublicHost(); };
            _publicHost.KeyDown += (sender, e) => { if (e.Key == System.Windows.Input.Key.Enter) SavePublicHost(); };
            _externalText = (TextBlock)window.FindName("PhoneRemoteExternalText");
            _wakeText = (TextBlock)window.FindName("PhoneRemoteWakeText");
            _wake = (Button)window.FindName("PhoneRemoteWakeButton");
            _wake.Click += delegate
            {
                PhoneRemoteWake.Card card = _card;
                if (card == null) return;
                _wake.IsEnabled = false;
                Task.Run(() => _store.AllowWake(card)).ContinueWith(task => _window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    _wake.IsEnabled = true;
                    int? code = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                    // Whether Windows armed the card shows in the wake text once the card is read again.
                    if (code != null) _wakeTried = true;
                    _footer(code == null ? "폰 리모컨: 관리자 승인이 취소되어 랜카드 깨우기 설정을 바꾸지 않았습니다."
                        : code == 0 ? "폰 리모컨: 랜카드 깨우기 설정을 적용했습니다." : "폰 리모컨: 랜카드 깨우기 설정 중 오류가 났습니다(코드 " + code + ").");
                    Apply();
                })));
            };
            _setting = true; _toggle.IsChecked = store.LoadEnabled(); _setting = false;
            _toggle.Checked += delegate { Changed(); };
            _toggle.Unchecked += delegate { Changed(); };
            _reset.Click += delegate
            {
                string token = PhoneRemoteServer.NewToken();
                _store.SaveValue(PhoneRemoteStore.TokenKey, token);
                if (_server != null) _server.Token = token;
                Apply();
                _footer("폰 리모컨 등록 QR을 새로 만들었습니다. 폰 앱에서 QR을 다시 찍어 주세요.");
            };
            ((Button)window.FindName("PhoneRemoteInstallTab")).Click += delegate { SelectCode(_window, true); };
            ((Button)window.FindName("PhoneRemotePairTab")).Click += delegate { SelectCode(_window, false); };
            Show(null, "켜면 이 PC에서 폰 리모컨을 엽니다.");
        }

        internal static void SelectCode(Window window, bool install)
        {
            ((FrameworkElement)window.FindName("PhoneRemoteInstallQrPanel")).Visibility = install ? Visibility.Visible : Visibility.Collapsed;
            ((FrameworkElement)window.FindName("PhoneRemotePairQrPanel")).Visibility = install ? Visibility.Collapsed : Visibility.Visible;
            Button installTab = (Button)window.FindName("PhoneRemoteInstallTab"), pairTab = (Button)window.FindName("PhoneRemotePairTab");
            Style selected = (Style)installTab.FindResource("AccentButton"), plain = (Style)installTab.FindResource(typeof(Button));
            installTab.Style = install ? selected : plain;
            pairTab.Style = install ? plain : selected;
        }

        private void SaveName()
        {
            string name = _name.Text.Trim();
            // Compared with the name in use, so leaving the box showing the computer name keeps "no custom name".
            if (name != _store.Name())
            {
                try { _store.SaveValue(PhoneRemoteStore.NameKey, name); }
                catch (Exception ex) { _footer("폰 리모컨 이름 저장 실패: " + ex.Message); return; }
                UpdateStatus();
            }
            // An emptied box shows the computer name the app receives instead.
            _name.Text = _store.Name();
        }

        private void UpdateStatus()
        {
            if (_server == null) return;
            PhoneRemoteRouter.Opening published = _external.IsChecked == true ? _published : null;
            _server.SetStatus(_store.Ensure(PhoneRemoteStore.IdKey, PhoneRemoteServer.NewId), _store.Name(), _store.Version, _card == null ? "" : _card.Mac,
                published == null ? null : PublicHost() ?? published.Address, published == null ? 0 : published.Port, _screen, PhoneRemoteWake.State(_card));
        }

        // Called with Windows' display state: 0 off, 1 on, 2 dimmed (still on).
        internal void ScreenChanged(int state)
        {
            _screen = state == 0 ? "off" : "on";
            UpdateStatus();
        }

        private string PublicHost()
        {
            string host = (_store.LoadValue(PhoneRemoteStore.PublicHostKey) ?? "").Trim();
            return host.Length == 0 ? null : host;
        }

        private void SavePublicHost()
        {
            string host = _publicHost.Text.Trim().TrimEnd('.').ToLowerInvariant();
            UriHostNameType kind = Uri.CheckHostName(host);
            if (host.Length > 0 && kind != UriHostNameType.Dns && kind != UriHostNameType.IPv4)
            {
                _footer("폰 리모컨: '" + host + "'은 주소 형식이 아닙니다. 예: myhome.iptime.org");
                _publicHost.Text = PublicHost() ?? "";
                return;
            }
            if (host != (PublicHost() ?? ""))
            {
                try { _store.SaveValue(PhoneRemoteStore.PublicHostKey, host); }
                catch (Exception ex) { _footer("폰 리모컨 주소 저장 실패: " + ex.Message); return; }
                UpdateStatus();
                ShowOutside();
            }
            _publicHost.Text = host;
        }

        private void ExternalChanged()
        {
            try { _store.SaveValue(PhoneRemoteStore.ExternalKey, _external.IsChecked == true ? "1" : "0"); }
            catch (Exception ex) { _footer("폰 리모컨 설정 저장 실패: " + ex.Message); }
            Apply();
        }

        // Opens or closes the router forwarding to match the switches and reads the network card's wake state.
        private void Outside(IPAddress address)
        {
            if (_busy) { _again = true; return; }
            bool open = address != null && _external.IsChecked == true, close = !open && _mapped;
            if (address == null && !close) { _opened = null; _published = null; ShowOutside(); return; }
            _busy = true; _again = false;
            string id = _store.Ensure(PhoneRemoteStore.IdKey, PhoneRemoteServer.NewId);
            int port = _server == null ? 0 : _server.Port;
            PhoneRemoteRouter router = _router;
            if (open && _opened == null)
            {
                _externalText.Text = "공유기에 포트를 여는 중입니다…";
                _externalText.Visibility = Visibility.Visible;
            }
            Task.Run(() =>
            {
                PhoneRemoteWake.Card card = null;
                if (address != null)
                    try { card = _store.FindCard(address); }
                    catch (Exception) { /* Without the network card's details the status carries no MAC and wake is shown as unknown. */ }
                PhoneRemoteRouter.Opening opening = open ? _store.OpenRouter(address, port, id) : null;
                bool closed = close && _store.CloseRouter(router, id);
                return Tuple.Create(card, opening, closed);
            }).ContinueWith(task => _window.Dispatcher.BeginInvoke(new Action(delegate
            {
                _busy = false;
                if (_disposed) return;
                bool ran = task.Status == TaskStatus.RanToCompletion;
                if (ran && address != null) _card = task.Result.Item1;
                if (open)
                {
                    _opened = ran ? task.Result.Item2 : new PhoneRemoteRouter.Opening { Error = "공유기에 포트를 열지 못했습니다: " + task.Exception.GetBaseException().Message };
                    // A failed renewal keeps the last working address in the status: the forwarding usually still stands,
                    // and a phone that forgot the address could not reach the PC again until it is back home.
                    if (_opened.Address != null) _published = _opened;
                    if (_opened.Router != null) _router = _opened.Router;
                    _mapped = true;
                }
                else { _opened = null; _published = null; }
                if (close)
                {
                    if (ran && task.Result.Item3) _mapped = false;
                    else
                    {
                        _footer("폰 리모컨: 공유기에 열어 둔 포트를 닫지 못했습니다. 10분마다 다시 시도합니다.");
                        _refresh.Start();
                    }
                }
                UpdateStatus();
                ShowOutside();
                if (_again) Apply();
            })));
        }

        private void ShowOutside()
        {
            bool external = _external.IsChecked == true;
            if (!external) _externalText.Text = "";
            else if (_opened == null) { if (!_busy) _externalText.Text = ""; }
            else if (_opened.Error != null)
                _externalText.Text = _opened.Error + (_published == null ? "" : " 폰에는 마지막으로 연 주소(" + (PublicHost() ?? _published.Address) + ":" + _published.Port + ")를 계속 알려 줍니다.");
            else _externalText.Text = "밖에서 쓸 주소: " + (PublicHost() ?? _opened.Address) + ":" + _opened.Port +
                ". 폰 앱이 집 와이파이에서 한 번 연결되면 이 주소를 기억해 LTE에서도 씁니다.";
            _externalText.Visibility = _externalText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            PhoneRemoteWake.Card card = _card;
            _wake.Visibility = card != null && card.Wired && card.Mac.Length > 0 && card.Name != null && !card.Ready ? Visibility.Visible : Visibility.Collapsed;
            const string press = " 아래 버튼을 누르고 관리자 승인 창에서 '예'를 누르세요. 랜카드가 몇 초 다시 연결될 수 있습니다.";
            _wakeText.Text = card == null ? "" : !card.Wired || card.Mac.Length == 0 ? "무선으로 연결된 PC는 깨울 수 없습니다. 깨우기는 유선 랜에 연결한 PC에서만 됩니다."
                : card.Name == null ? "랜카드 정보를 읽지 못해 깨우기 준비 상태를 확인할 수 없습니다."
                : card.Ready ? "깨우기 준비됨: 폰 앱에서 절전 중인 이 PC를 깨울 수 있습니다."
                : !card.Armed && _wakeTried ? "버튼을 눌렀는데도 Windows가 랜카드를 깨우기 장치로 등록하지 않았습니다. 메인보드 BIOS에서 'Wake on LAN'(또는 'PCIe 장치로 켜기')을 켜고 'ErP'를 끈 뒤, 랜카드 드라이버를 최신으로 바꿔 보세요."
                : !card.Armed ? "Windows가 랜카드를 깨우기 장치로 등록하지 않아 절전된 PC를 깨울 수 없습니다." + press
                : !card.MagicPacket ? "랜카드의 '매직 패킷 웨이크'가 꺼져 있어 폰이 PC를 깨울 수 없습니다." + press
                : "랜카드의 '패턴 일치 웨이크'가 켜져 있어 폰이 연결을 확인할 때도 PC가 깨어날 수 있습니다. 매직 패킷으로만 깨우게 바꾸려면" + press;
            _wakeText.Visibility = _wakeText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        // Only the real meter listens; self-tests and previews construct the controller without it.
        internal void Enable()
        {
            _allowed = true;
            // A new DHCP lease or a different network changes the address in the QR code.
            NetworkChange.NetworkAddressChanged += AddressChanged;
            _display = new PhoneRemoteDisplay(ScreenChanged);
            Apply();
        }

        private void AddressChanged(object sender, EventArgs e) { _window.Dispatcher.BeginInvoke(new Action(Apply)); }

        private void Changed()
        {
            if (_setting) return;
            try { _store.SaveEnabled(_toggle.IsChecked == true); }
            catch (Exception ex) { _footer("폰 리모컨 설정 저장 실패: " + ex.Message); }
            if (_toggle.IsChecked != true) Stop();
            Apply();
        }

        private void Apply()
        {
            if (_disposed) return;
            _retry.Stop();
            _refresh.Stop();
            if (_toggle.IsChecked != true) { Show(null, "켜면 이 PC에서 폰 리모컨을 엽니다."); Outside(null); return; }
            if (!_allowed) { Show(null, "미터기를 다시 시작하면 열립니다."); return; }
            string token = _store.Ensure(PhoneRemoteStore.TokenKey, PhoneRemoteServer.NewToken);
            string id = _store.Ensure(PhoneRemoteStore.IdKey, PhoneRemoteServer.NewId);
            if (_server == null)
            {
                try
                {
                    _server = new PhoneRemoteServer(_store.Address, _store.Port, token, Run);
                    UpdateStatus();
                }
                catch (SocketException)
                {
                    // Right after an update the previous meter can still hold the port for a moment.
                    Show(null, "폰 리모컨 포트(" + _store.Port + ")를 열지 못했습니다. 잠시 뒤 다시 시도합니다.");
                    _retry.Start();
                    return;
                }
                catch (Win32Exception ex) { Show(null, "폰 리모컨을 열지 못했습니다: " + ex.Message); return; }
            }
            IPAddress address = _store.FindAddress();
            if (address == null) { Show(null, "네트워크 연결을 찾지 못했습니다. 인터넷 공유기에 연결된 뒤 다시 확인합니다."); _retry.Start(); return; }
            string link = PhoneRemoteServer.PairLink(id, address, _server.Port, token);
            PhoneRemoteFirewall.State firewall;
            try { firewall = _store.CheckFirewall(_server.Port); }
            catch (Exception) { firewall = PhoneRemoteFirewall.State.Blocked; }
            if (firewall == PhoneRemoteFirewall.State.Blocked)
            {
                Show(link, "Windows 방화벽이 폰 연결을 막고 있습니다. 아래 '방화벽 허용'을 누르고 관리자 승인 창에서 '예'를 누르세요.");
                _firewallText.Text = "방화벽 허용 (관리자 승인 1회)";
                _firewall.Visibility = Visibility.Visible;
                return;
            }
            if (firewall == PhoneRemoteFirewall.State.PublicNetwork)
            {
                Show(link, "이 PC의 네트워크가 '공용'으로 설정돼 있어 폰이 연결할 수 없습니다. 집 와이파이라면 아래 버튼을 누르고 관리자 승인 창에서 '예'를 누르세요. 이 연결이 '개인 네트워크'로 바뀌고 방화벽도 허용됩니다. 직접 바꾸려면 'Windows 네트워크 설정 열기'를 누르세요.");
                _publicAddress = address;
                _firewallText.Text = "개인 네트워크로 바꾸고 방화벽 허용 (관리자 승인 1회)";
                _firewall.Visibility = Visibility.Visible;
                _network.Visibility = Visibility.Visible;
                // Picks up a change made in Windows Settings, or one the firewall reports a moment after the button ran.
                _retry.Start();
                return;
            }
            Show(link, "폰의 'PC 리모컨' 앱에서 'QR 찍어서 PC 추가'를 누르고 '2. PC 등록' QR을 찍으세요. 앱이 없으면 위의 '1. 폰에 앱 설치'를 눌러 나온 QR로 먼저 설치합니다. 폰은 이 PC와 같은 공유기(와이파이)에 연결돼 있어야 합니다.");
            // Only once the phone can connect: a blocked or public network would forward ports nothing answers on.
            Outside(address);
            _refresh.Start();
        }

        private void Run(string action)
        {
            _window.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (action == "sleep")
                {
                    _footer("폰 리모컨: 절전 요청을 받았습니다.");
                    _keepAwake.Stop();
                    PowerHoldButton.RunLater(TimeSpan.FromMilliseconds(1500), _sleep);
                }
                else if (action == "restart" || action == "shutdown")
                {
                    bool restart = action == "restart";
                    _footer(restart ? "폰 리모컨: 다시 시작 요청을 받았습니다." : "폰 리모컨: 컴퓨터 종료 요청을 받았습니다.");
                    PowerHoldButton.RunLater(TimeSpan.FromMilliseconds(1500), restart ? _restart : _shutdown);
                }
                else if (action == "wake")
                {
                    _footer("폰 리모컨: 폰에서 이 PC를 깨웠습니다. 쓰지 않으면 전원 설정의 절전 시간 뒤에 다시 절전합니다.");
                    _keepAwake.Start();
                }
                else if (action == "screen-on")
                {
                    _footer("폰 리모컨: 화면 켜기 요청을 받았습니다.");
                    _screenOn();
                }
                else
                {
                    _footer("폰 리모컨: 화면 끄기 요청을 받았습니다.");
                    PowerHoldButton.RunLater(TimeSpan.FromMilliseconds(300), _screenOff);
                }
            }));
        }

        private void Show(string link, string status) { PairLink = link; _publicAddress = null; ShowCodes(_window, link, status); }

        internal static void ShowCodes(Window window, string link, string status)
        {
            ((TextBlock)window.FindName("PhoneRemoteStatusText")).Text = status;
            ((FrameworkElement)window.FindName("PhoneRemoteLinkPanel")).Visibility = link == null ? Visibility.Collapsed : Visibility.Visible;
            ((FrameworkElement)window.FindName("PhoneRemoteResetButton")).Visibility = link == null ? Visibility.Collapsed : Visibility.Visible;
            ((FrameworkElement)window.FindName("PhoneRemoteFirewallButton")).Visibility = Visibility.Collapsed;
            ((FrameworkElement)window.FindName("PhoneRemoteNetworkButton")).Visibility = Visibility.Collapsed;
            ((Image)window.FindName("PhoneRemoteQrImage")).Source = link == null ? null : QrImage(QrCode.Encode(link), 3);
            ((Image)window.FindName("PhoneRemoteInstallQrImage")).Source = link == null ? null : QrImage(QrCode.Encode(PhoneRemoteServer.InstallLink), 3);
        }

        // Black modules on white with the 4-module quiet zone scanners need, even in the dark theme.
        internal static BitmapSource QrImage(bool[,] modules, int scale)
        {
            int count = modules.GetLength(0), size = (count + 8) * scale;
            byte[] pixels = new byte[size * size];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = 255;
            for (int y = 0; y < count; y++)
                for (int x = 0; x < count; x++)
                    if (modules[y, x])
                        for (int dy = 0; dy < scale; dy++)
                            for (int dx = 0; dx < scale; dx++)
                                pixels[((y + 4) * scale + dy) * size + (x + 4) * scale + dx] = 0;
            BitmapSource bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, pixels, size);
            bitmap.Freeze();
            return bitmap;
        }

        private void Stop()
        {
            if (_server != null) { _server.Dispose(); _server = null; }
        }

        public void Dispose()
        {
            _disposed = true;
            NetworkChange.NetworkAddressChanged -= AddressChanged;
            _retry.Stop();
            _refresh.Stop();
            _keepAwake.Dispose();
            if (_display != null) { _display.Dispose(); _display = null; }
            Stop();
        }
    }
}
