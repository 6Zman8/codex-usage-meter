using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexUsageMeter
{
    internal static class PhoneRemoteTests
    {
        private const string Token = "AbCdEfGhIjKlMnOpQrStUv";

        internal static void Run(Action<string> report, string evidenceDirectory)
        {
            VerifyQrCode();
            report("PASS phone remote QR: byte mode, level M, versions 1/4/6 with forced masks match the Nayuki reference module for module; quiet-zone bitmap matches the matrix; longest pairing link and the app install link fit");
            VerifyServer();
            report("PASS phone remote server: secret path only, GET status with id/name/version (UTF-8), POST-only actions, remote header required everywhere, old web page paths gone, one action per request, 404/403/405/413 rejections, whole-request deadline for slow senders");
            VerifySignedApi();
            report("PASS phone remote signed API: docs test vector, status with api/mac/outside address, wake only when signed, wrong id/signature/path/token or missing headers 404 (signed refusals name this meter, none before its id is set), signed-only screen on, restart and shut down (each refused for another secret, another action's signature, no signature, no remote header or GET), Windows wake list read for arming, clock beyond 300 s 409 with the PC time, replayed nonce 409, unsigned secret path refused from internet addresses");
            VerifyRouter();
            report("PASS phone remote router: SSDP location parsed, WAN IP service found in the description, TCP and UDP-to-9 forwarding on the first port no other PC holds, own forwarding reused, carrier NAT address reported, close removes only this PC's forwarding");
            VerifyKeepAwake();
            report("PASS phone remote keep awake: released on input after the wake or after the plan's sleep timeout without input, never by timeout when the plan never sleeps, across tick wrap-around");
            VerifyLifecycle();
            report("PASS phone remote lifecycle: off by default, switch on with a stable PC id and pairing link, name edits reach the status, MAC in the status, signed screen on, restart and shut down reach only their own (fake) power actions, a disabled wake offered with its allow button, outside use opens the router and publishes its address or a typed DDNS name (invalid ones refused) and closes it when switched off, new secret on the same port keeps the id, blocked firewall explained with the allow button, public network with a Settings shortcut and an allow button that also makes the pairing connection private, allow refreshes, switch off frees the port, switch on again and close, all while a child process started without shell execute is running");
            VerifyFirewall();
            report("PASS phone remote firewall: rule limited to this program, TCP port and private networks; program-less any-port (Store/service) rules ignored; port lists/ranges matched; policy readable without elevation");
            VerifySettings(evidenceDirectory);
            report("PASS phone remote settings: one QR code at a time (PC pairing first, the install tab swaps it) at full 150 px with its tab highlighted at 560 px and 320 px, with the app name box inside the settings panel");
        }

        private static void VerifyQrCode()
        {
            // Reference matrices from qrcodegen (Nayuki) 1.8, Ecc.MEDIUM, boost off, row-major bits in hex.
            Check("HELLO", 3, 21, "fe93fc17906e8abb7555dba12ec10d07faafe01300b75a5b6bf32294076227a5f892807917fa6410543eba0fddd597aeb2c9044b1fea500");
            Check("http://192.168.0.107:43130/r/" + Token + "/", 2, 33, "fe0dd7bfc117e2506ea33d4bb75452c5dba99232ec158c6107faaaaafe01267a00be57793e029c0afb27ae4b0ad08e43d5cde5122dd20cdc903deb198a1ca8253abcff76e918f6866bfb50a0f02adcb09cadfd3e88fd440f09f9361cbeb0c5503618bc8ff169fb00530a453f924a6ad05ba0d15bacd2afc5d72c50feeaa18bd1048519fcfe84e9990");
            Check("https://example.com/" + new string('x', 70), 7, 41, "fe1a15153fc11fa08e106e8051eb8bb74d49d955dba1ac5182ec147cf29d07faaaaaaafe00148a3c0096e51ef950180654455342b66e18cbc98993be0969b0ddd4d747e84d4b9c10adffcc78e7d98c9a9a7296b1461c10c0d5b3c71a7b8672b2a2f6b410ab8eb23f6da37e67a7d856453e5b74fb0ebd92683ca397260c55f5f45aaf9c60822ceaf8c1a66ea6ea8b9b2cb3b469c50aa703d4b1a65c808e8a2e78048d38bbb60c0c61fe00553575477f83efb92bd051970a916ba4f3130fc5d447d72356e86d0fba2704bdaaade2fec5a794990");
            bool tooLong = false;
            try { QrCode.Encode(new string('x', 120)); } catch (ArgumentException) { tooLong = true; }
            Require(tooLong, "an oversized QR payload was not rejected");
            string longest = PhoneRemoteServer.PairLink(PhoneRemoteServer.NewId(), IPAddress.Parse("255.255.255.255"), 65535, PhoneRemoteServer.NewToken());
            Require(longest.Length <= 106 && QrCode.Encode(longest).GetLength(0) <= 41 && QrCode.Encode(PhoneRemoteServer.InstallLink).GetLength(0) <= 41,
                "the pairing or install link does not fit a version 6 QR code: " + longest);

            bool[,] modules = QrCode.Encode("http://192.168.0.107:43130/r/" + Token + "/");
            BitmapSource bitmap = PhoneRemoteSettings.QrImage(modules, 3);
            int count = modules.GetLength(0), size = bitmap.PixelWidth;
            byte[] pixels = new byte[size * size]; bitmap.CopyPixels(pixels, size, 0);
            Require(size == (count + 8) * 3 && pixels[0] == 255 && pixels[size * size - 1] == 255, "QR bitmap lacks its white quiet zone");
            for (int y = 0; y < count; y++)
                for (int x = 0; x < count; x++)
                    Require((pixels[((y + 4) * 3 + 1) * size + (x + 4) * 3 + 1] == 0) == modules[y, x], "QR bitmap differs from the matrix");
        }

        private static void Check(string text, int mask, int size, string hex)
        {
            bool[,] modules = QrCode.Encode(text, mask);
            Require(modules.GetLength(0) == size && modules.GetLength(1) == size, "QR version differs for " + text.Length + " bytes");
            for (int i = 0; i < size * size; i++)
            {
                int nibble = Convert.ToInt32(hex.Substring(i / 4, 1), 16);
                Require(((nibble >> (3 - i % 4)) & 1) == 1 == modules[i / size, i % size], "QR module differs from the reference at " + (i % size) + "," + (i / size) + " for " + text.Length + " bytes");
            }
        }

        private static void VerifyServer()
        {
            List<string> actions = new List<string>();
            using (PhoneRemoteServer server = new PhoneRemoteServer(IPAddress.Loopback, 0, Token, action => { lock (actions) actions.Add(action); }))
            {
                server.RequestMilliseconds = 400;
                int port = server.Port;
                string prefix = "/r/" + Token + "/";
                // A byte every 100 ms beats any per-read timeout; only a whole-request deadline closes it.
                using (Socket slow = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    slow.Connect(IPAddress.Loopback, port);
                    Stopwatch waited = Stopwatch.StartNew();
                    bool closed = false;
                    while (!closed && waited.ElapsedMilliseconds < 3000)
                    {
                        try { slow.Send(new[] { (byte)'G' }); }
                        catch (SocketException) { closed = true; break; }
                        closed = slow.Poll(100000, SelectMode.SelectRead) && slow.Available == 0;
                    }
                    Require(closed && waited.ElapsedMilliseconds < 1500, "a trickling request kept its connection past the whole-request deadline: " + waited.ElapsedMilliseconds + " ms");
                }
                server.SetStatus("Ab_9-xYz012", "데스크톱 \"메인\"", "1.9.31", "", null, 0, "", "");
                Response status = Send(port, "GET " + prefix + "status HTTP/1.1", "X-Codex-Remote: 1");
                Dictionary<string, object> body = status.Status == 200 ? new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(status.Text) : null;
                Require(body != null && status.Head.Contains("application/json; charset=utf-8") && (string)body["status"] == "ok" && (string)body["id"] == "Ab_9-xYz012" &&
                    (string)body["name"] == "데스크톱 \"메인\"" && (string)body["version"] == "1.9.31", "the status was not answered: " + status.Text);
                Require(Send(port, "GET " + prefix + "status?t=1 HTTP/1.1", "X-Codex-Remote: 1").Status == 200, "a query string broke the status");
                Require(Send(port, "GET " + prefix + "status HTTP/1.1").Status == 403, "the status was answered without the remote header");
                Require(Send(port, "POST " + prefix + "status HTTP/1.1", "X-Codex-Remote: 1").Status == 405, "POST was accepted for the status");

                foreach (string wrong in new[] { "/", "/r/", "/r/" + Token, prefix, prefix + "manifest.webmanifest", prefix + "icon.png", "/r/" + Token.Substring(1) + "x/status",
                    "/r/" + Token.ToLowerInvariant() + "/status", "/r/" + Token + "/../", "/r/" + Token + "/screen-off/x" })
                    Require(Send(port, "GET " + wrong + " HTTP/1.1", "X-Codex-Remote: 1").Status == 404, "an unknown path was answered: " + wrong);
                Require(Send(port, "POST /r/WRONGWRONGWRONGWRONG12/screen-off HTTP/1.1", "X-Codex-Remote: 1").Status == 404, "a wrong secret reached an action");
                Require(Send(port, "GET " + prefix + "screen-off HTTP/1.1", "X-Codex-Remote: 1").Status == 405, "GET ran an action");
                Require(Send(port, "HEAD " + prefix + "status HTTP/1.1", "X-Codex-Remote: 1").Status == 405, "HEAD was answered with a body");
                Require(Send(port, "POST " + prefix + "screen-off HTTP/1.1").Status == 403, "an action ran without the remote header");
                Require(Send(port, "POST " + prefix + "sleep HTTP/1.1", "X-Codex-Remote: 1", "Content-Length: 5").Status == 413, "an action with a body was accepted");
                Require(Send(port, "POST " + prefix + "reboot HTTP/1.1", "X-Codex-Remote: 1").Status == 404, "an unknown action was accepted");
                Require(Send(port, "POST " + prefix + "wake HTTP/1.1", "X-Codex-Remote: 1").Status == 404, "wake ran through the unsigned secret path");
                Require(Send(port, "POST " + prefix + "restart HTTP/1.1", "X-Codex-Remote: 1").Status == 404, "restart ran through the unsigned secret path");
                Require(Send(port, "POST " + prefix + "shutdown HTTP/1.1", "X-Codex-Remote: 1").Status == 404, "shut down ran through the unsigned secret path");
                Require(Send(port, "GET " + prefix + "status HTTP/1.1", "X-Big: " + new string('a', 9000)).Status == 400, "an oversized header was accepted");
                lock (actions) Require(actions.Count == 0, "a rejected request ran an action");

                Require(Send(port, "POST " + prefix + "screen-off HTTP/1.1", "X-Codex-Remote: 1", "Content-Length: 0").Status == 200, "screen off was not accepted");
                Require(Send(port, "POST " + prefix + "sleep HTTP/1.1", "X-Codex-Remote: 1").Status == 200, "sleep was not accepted");
                lock (actions) Require(actions.Count == 2 && actions[0] == "screen-off" && actions[1] == "sleep", "accepted requests did not run exactly one matching action each");
            }
            Require(PhoneRemoteServer.NewToken().Length == 22 && PhoneRemoteServer.NewToken() != PhoneRemoteServer.NewToken(), "secret links are not random 128-bit values");
            Require(PhoneRemoteServer.NewId().Length == 11 && PhoneRemoteServer.NewId() != PhoneRemoteServer.NewId(), "PC ids are not random 64-bit values");
            Require(PhoneRemoteServer.PairLink("Ab_9-xYz012", IPAddress.Parse("192.168.0.107"), 43130, Token) ==
                "codexmeter://pair?v=1&id=Ab_9-xYz012&host=192.168.0.107&port=43130&token=" + Token, "the pairing link differs from docs/PHONE_APP.md");
        }

        private static string[] Signed(string method, string path, long time, string nonce, string token)
        {
            string seconds = time.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new[] { "X-Codex-Remote: 1", "X-Codex-Time: " + seconds, "X-Codex-Nonce: " + nonce, "X-Codex-Signature: " + PhoneRemoteServer.Sign(token, method, path, seconds, nonce) };
        }

        private static void VerifySignedApi()
        {
            // Computed independently with Python hmac/hashlib; the same vector is in docs/PHONE_APP.md for the app.
            Require(PhoneRemoteServer.Sign(Token, "POST", "/s/Ab_9-xYz012/sleep", "1760000000", "q1w2e3r4t5y6u7i8") == "HxqTnkblh2EyT5-f7FBMvGsXUrWkx5iuMasd3h3PO3g",
                "the signature differs from the documented test vector");
            Require(PhoneRemoteServer.IsLocal(IPAddress.Loopback) && PhoneRemoteServer.IsLocal(IPAddress.Parse("192.168.0.5")) && PhoneRemoteServer.IsLocal(IPAddress.Parse("::ffff:10.1.2.3")) &&
                !PhoneRemoteServer.IsLocal(IPAddress.Parse("211.193.50.43")) && !PhoneRemoteServer.IsLocal(IPAddress.Parse("100.64.0.1")) && !PhoneRemoteServer.IsLocal(IPAddress.Parse("172.32.0.1")),
                "home-network addresses are not told apart from internet addresses");
            List<string> actions = new List<string>();
            using (PhoneRemoteServer server = new PhoneRemoteServer(IPAddress.Loopback, 0, Token, action => { lock (actions) actions.Add(action); }))
            {
                const long now = 1760000000;
                server.Clock = () => now;
                int port = server.Port;
                const string id = "Ab_9-xYz012", root = "/s/" + id + "/";
                Response early = Send(port, "GET " + root + "status HTTP/1.1", Signed("GET", root + "status", now, "statusbeforeid000", Token));
                Require(early.Status == 404 && early.Text == "not found", "the signed path answered, or named a PC, before the PC id was set: " + early.Text);
                server.SetStatus(id, "데스크톱", "1.9.31", "10:FF:E0:CE:8F:0E", "myhome.iptime.org", 43132, "off", "ready");
                Response status = Send(port, "GET " + root + "status HTTP/1.1", Signed("GET", root + "status", now, "statusnonce00001", Token));
                Dictionary<string, object> body = status.Status == 200 ? new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(status.Text) : null;
                Require(body != null && (string)body["id"] == id && (int)body["api"] == 2 && (string)body["mac"] == "10:FF:E0:CE:8F:0E" && (string)body["publicHost"] == "myhome.iptime.org" &&
                    (int)body["publicPort"] == 43132 && (int)body["wakePort"] == 43132 && (string)body["screen"] == "off" && (string)body["wake"] == "ready", "the signed status lacks the wake, outside or screen fields: " + status.Text);
                Require(Send(port, "GET " + root + "status?x=1 HTTP/1.1", Signed("GET", root + "status", now, "statusnonce00002", Token)).Status == 200, "a query string broke the signed path");
                server.SetStatus(id, "데스크톱", "1.9.31", "", null, 43132, "", "");
                body = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Send(port, "GET /r/" + Token + "/status HTTP/1.1", "X-Codex-Remote: 1").Text);
                Require((string)body["publicHost"] == "" && (int)body["publicPort"] == 0 && (int)body["wakePort"] == 0 && (int)body["api"] == 2, "outside fields were not empty while outside use is off");

                string[] good = Signed("POST", root + "sleep", now, "sleepnonce000001", Token);
                // Refusals on the signed path name this meter, so the app can tell them from a stranger's 404.
                const string linkBody = "{\"status\":\"link\",\"id\":\"" + id + "\"}";
                // A wrong PC id learns nothing, not even this meter's id.
                Response wrongId = Send(port, "POST /s/Xx_9-xYz012/sleep HTTP/1.1", Signed("POST", "/s/Xx_9-xYz012/sleep", now, "wrongidnonce0001", Token));
                Require(wrongId.Status == 404 && wrongId.Text == "not found", "a wrong PC id was accepted or told this meter's id: " + wrongId.Text);
                Response otherSecret = Send(port, "POST " + root + "sleep HTTP/1.1", Signed("POST", root + "sleep", now, "othertokennonce1", "ZZZZEfGhIjKlMnOpQrStUv"));
                Require(otherSecret.Status == 404 && otherSecret.Text == linkBody, "a signature with another secret was accepted or not answered as a changed link: " + otherSecret.Text);
                Require(Send(port, "POST /r/" + Token + "/screen-on HTTP/1.1", "X-Codex-Remote: 1").Status == 404, "screen on ran through the unsigned secret path");
                Require(Send(port, "POST " + root + "screen-off HTTP/1.1", good).Status == 404, "a signature for another action was accepted");
                Require(Send(port, "POST " + root + "sleep HTTP/1.1", good[0], good[1], good[2]).Status == 404, "a request without a signature was accepted");
                Require(Send(port, "POST " + root + "sleep HTTP/1.1", Signed("POST", root + "sleep", now, "short", Token)).Status == 404, "a short nonce was accepted");
                Require(Send(port, "POST " + root + "sleep HTTP/1.1", good[1], good[2], good[3]).Status == 403, "a signed request without the remote header was accepted");
                Require(Send(port, "GET " + root + "sleep HTTP/1.1", good).Status == 405, "GET ran a signed action");
                Response clock = Send(port, "POST " + root + "sleep HTTP/1.1", Signed("POST", root + "sleep", now - 301, "clocknonce000001", Token));
                Require(clock.Status == 409 && clock.Text == "{\"status\":\"clock\",\"time\":1760000000}", "a request from a clock 301 s behind was not refused with the PC time: " + clock.Status + " " + clock.Text);
                lock (actions) Require(actions.Count == 0, "a rejected signed request ran an action");
                Require(Send(port, "POST " + root + "sleep HTTP/1.1", good).Status == 200, "a signed sleep was not accepted");
                Response replay = Send(port, "POST " + root + "sleep HTTP/1.1", good);
                Require(replay.Status == 409 && replay.Text == "{\"status\":\"replay\"}", "a replayed request was not refused: " + replay.Status);
                Require(Send(port, "POST " + root + "wake HTTP/1.1", Signed("POST", root + "wake", now + 300, "wakenonce0000001", Token)).Status == 200, "a signed wake 300 s ahead was not accepted");
                Require(Send(port, "POST " + root + "screen-on HTTP/1.1", Signed("POST", root + "screen-on", now, "screenonnonce001", Token)).Status == 200, "a signed screen on was not accepted");
                foreach (string power in new[] { "restart", "shutdown" })
                {
                    string path = root + power;
                    string[] signedPower = Signed("POST", path, now, power + "nonce00000001", Token);
                    int before; lock (actions) before = actions.Count;
                    Response otherPowerSecret = Send(port, "POST " + path + " HTTP/1.1", Signed("POST", path, now, power + "othersecret01", "ZZZZEfGhIjKlMnOpQrStUv"));
                    Require(otherPowerSecret.Status == 404 && otherPowerSecret.Text == linkBody, "a " + power + " signed with another secret was accepted: " + otherPowerSecret.Text);
                    Require(Send(port, "POST " + path + " HTTP/1.1", Signed("POST", root + "sleep", now, power + "sleepsigned01", Token)).Status == 404, "a signature for sleep ran " + power);
                    Require(Send(port, "POST " + path + " HTTP/1.1", signedPower[0], signedPower[1], signedPower[2]).Status == 404, "a " + power + " without a signature was accepted");
                    Require(Send(port, "POST " + path + " HTTP/1.1", signedPower[1], signedPower[2], signedPower[3]).Status == 403, "a signed " + power + " without the remote header was accepted");
                    Require(Send(port, "GET " + path + " HTTP/1.1", signedPower).Status == 405, "GET ran a signed " + power);
                    lock (actions) Require(actions.Count == before, "a rejected " + power + " ran an action");
                    Require(Send(port, "POST " + path + " HTTP/1.1", signedPower).Status == 200, "a signed " + power + " was not accepted");
                }
                server.Token = "NewNewNewNewNewNewNewNe";
                Require(Send(port, "POST " + root + "sleep HTTP/1.1", Signed("POST", root + "sleep", now, "afterrenewnonce1", Token)).Status == 404, "the old secret still signed after renewal");
                lock (actions) Require(actions.Count == 5 && actions[0] == "sleep" && actions[1] == "wake" && actions[2] == "screen-on" && actions[3] == "restart" && actions[4] == "shutdown",
                    "signed requests did not run exactly their actions: " + String.Join(",", actions));
            }
            const string armed = "HID 키보드 장치\r\nRealtek PCIe 2.5GbE Family Controller \r\nHID 규격 마우스 (001)\r\n\r\n";
            Require(PhoneRemoteWake.ListedArmed(armed, "Realtek PCIe 2.5GbE Family Controller") && !PhoneRemoteWake.ListedArmed(armed, "Realtek PCIe 2.5GbE Family Controller #2") &&
                !PhoneRemoteWake.ListedArmed("없음\r\n", "Realtek PCIe 2.5GbE Family Controller") && !PhoneRemoteWake.ListedArmed(armed, null),
                "the network card's wake arming was not read from Windows' wake list");
            Require(PhoneRemoteWake.State(new PhoneRemoteWake.Card { Mac = "34:FD:70:66:67:CD", Name = "Intel Wi-Fi", Wired = false, Armed = true }) == "wireless" &&
                PhoneRemoteWake.State(new PhoneRemoteWake.Card { Mac = "10:FF:E0:CE:8F:0E", Name = "Realtek", Wired = true, Armed = true }) == "ready" &&
                PhoneRemoteWake.State(new PhoneRemoteWake.Card { Mac = "10:FF:E0:CE:8F:0E", Name = "Realtek", Wired = true }) == "unarmed" &&
                PhoneRemoteWake.State(new PhoneRemoteWake.Card { Mac = "10:FF:E0:CE:8F:0E", Wired = true }) == "" && PhoneRemoteWake.State(null) == "",
                "the wake state told to the phone is wrong for a Wi-Fi, ready, unarmed or unread card");
            Require(new PhoneRemoteWake.Card { Armed = true }.Ready && !new PhoneRemoteWake.Card().Ready && !new PhoneRemoteWake.Card { Armed = true, PatternWake = true }.Ready &&
                !new PhoneRemoteWake.Card { Armed = true, MagicPacket = false }.Ready, "wake readiness ignored the arming, the magic packet or pattern wake");
        }

        private static void VerifyRouter()
        {
            Require(PhoneRemoteRouter.Location("HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=120\r\nLocation: http://192.168.0.1:61410/rootDesc.xml\r\nST: x\r\n\r\n") == "http://192.168.0.1:61410/rootDesc.xml" &&
                PhoneRemoteRouter.Location("HTTP/1.1 200 OK\r\nST: x\r\n\r\n") == null && PhoneRemoteRouter.Location("HTTP/1.1 200 OK\r\nLOCATION: file:///etc/x\r\n\r\n") == null,
                "SSDP locations are not read as absolute HTTP URLs only");
            Require(PhoneRemoteRouter.IsPrivateOrShared(IPAddress.Parse("100.72.1.1")) && PhoneRemoteRouter.IsPrivateOrShared(IPAddress.Parse("192.168.1.2")) &&
                !PhoneRemoteRouter.IsPrivateOrShared(IPAddress.Parse("211.193.50.43")), "carrier NAT addresses are not recognised");
            Dictionary<string, string[]> mappings = new Dictionary<string, string[]>();
            mappings["TCP:43130"] = new[] { "192.168.0.50", "43130", "CodexUsageMeter OtherPc0001" };
            string external = "203.0.113.7", requester = null;
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            const string service = "urn:schemas-upnp-org:service:WANIPConnection:1";
            string description = "<?xml version=\"1.0\"?><root xmlns=\"urn:schemas-upnp-org:device-1-0\"><device><deviceType>urn:schemas-upnp-org:device:InternetGatewayDevice:1</deviceType><serviceList>" +
                "<service><serviceType>urn:schemas-upnp-org:service:Layer3Forwarding:1</serviceType><controlURL>/ctl/L3F</controlURL></service></serviceList><deviceList><device><deviceList><device><serviceList>" +
                "<service><serviceType>urn:schemas-upnp-org:service:WANCommonInterfaceConfig:1</serviceType><controlURL>/ctl/CmnIfCfg</controlURL></service>" +
                "<service><serviceType>" + service + "</serviceType><controlURL>/ctl/IPConn</controlURL></service></serviceList></device></deviceList></device></deviceList></device></root>";
            System.Threading.Thread thread = new System.Threading.Thread(() =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = listener.AcceptTcpClient(); } catch (SocketException) { return; }
                    using (client)
                    {
                        NetworkStream stream = client.GetStream();
                        StreamReader reader = new StreamReader(stream, Encoding.UTF8);
                        string first = reader.ReadLine(), line, action = null;
                        int length = 0;
                        while (!String.IsNullOrEmpty(line = reader.ReadLine()))
                        {
                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = Int32.Parse(line.Substring(15).Trim());
                            if (line.StartsWith("SOAPAction:", StringComparison.OrdinalIgnoreCase)) action = line.Substring(line.IndexOf('#') + 1).Trim('"', ' ');
                        }
                        char[] chars = new char[length];
                        int got = 0;
                        while (got < length) { int read = reader.Read(chars, got, length - got); if (read <= 0) break; got += read; }
                        int code = 200, error = 714;
                        string reply;
                        if (first.StartsWith("GET /desc.xml")) reply = description;
                        else
                        {
                            System.Xml.XmlDocument request = new System.Xml.XmlDocument();
                            request.LoadXml(new string(chars, 0, got));
                            Func<string, string> arg = name => request.GetElementsByTagName(name).Count > 0 ? request.GetElementsByTagName(name)[0].InnerText : null;
                            string key = arg("NewProtocol") + ":" + arg("NewExternalPort"), inner = "";
                            lock (mappings)
                            {
                                if (action == "GetExternalIPAddress") inner = "<NewExternalIPAddress>" + external + "</NewExternalIPAddress>";
                                // Strict like the IGD spec for another client (718), and like routers that also refuse an identical repeat.
                                else if (action == "AddPortMapping" && mappings.ContainsKey(key)) { code = 500; error = 718; }
                                else if (action == "AddPortMapping") mappings[key] = new[] { arg("NewInternalClient"), arg("NewInternalPort"), arg("NewPortMappingDescription") };
                                else if ((action == "GetSpecificPortMappingEntry" || action == "DeletePortMapping") && !mappings.ContainsKey(key)) code = 500;
                                else if (action == "GetSpecificPortMappingEntry")
                                    inner = "<NewInternalPort>" + mappings[key][1] + "</NewInternalPort><NewInternalClient>" + mappings[key][0] + "</NewInternalClient><NewEnabled>1</NewEnabled><NewPortMappingDescription>" +
                                        mappings[key][2] + "</NewPortMappingDescription><NewLeaseDuration>0</NewLeaseDuration>";
                                // Secure mode: only the forwarding's own client may delete it.
                                else if (action == "DeletePortMapping" && requester != null && mappings[key][0] != requester) { code = 500; error = 606; }
                                else if (action == "DeletePortMapping") mappings.Remove(key);
                            }
                            reply = code == 500
                                ? "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><s:Fault><faultcode>s:Client</faultcode><faultstring>UPnPError</faultstring><detail><UPnPError xmlns=\"urn:schemas-upnp-org:control-1-0\"><errorCode>" + error + "</errorCode><errorDescription>UPnP error</errorDescription></UPnPError></detail></s:Fault></s:Body></s:Envelope>"
                                : "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><u:" + action + "Response xmlns:u=\"" + service + "\">" + inner + "</u:" + action + "Response></s:Body></s:Envelope>";
                        }
                        byte[] bytes = Encoding.UTF8.GetBytes(reply);
                        byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " X\r\nContent-Type: text/xml\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n");
                        stream.Write(head, 0, head.Length); stream.Write(bytes, 0, bytes.Length);
                    }
                }
            }) { IsBackground = true };
            thread.Start();
            try
            {
                string location = "http://127.0.0.1:" + port + "/desc.xml";
                PhoneRemoteRouter router = PhoneRemoteRouter.FromDescription(location, description);
                Require(router != null && router.ControlUrl == "http://127.0.0.1:" + port + "/ctl/IPConn" && router.ServiceType == service, "the WAN IP service was not found in the description");
                IPAddress pc = IPAddress.Parse("192.168.0.107");
                PhoneRemoteRouter.Opening opening = router.Forward(pc, 43130, "Ab_9-xYz012");
                Func<string, string> mapping = key => { lock (mappings) return mappings.ContainsKey(key) ? String.Join("|", mappings[key]) : null; };
                Require(opening.Error == null && opening.Address == external && opening.Port == 43132 &&
                    mapping("TCP:43132") == "192.168.0.107|43130|CodexUsageMeter Ab_9-xYz012" && mapping("UDP:43132") == "192.168.0.107|9|CodexUsageMeter Ab_9-xYz012" &&
                    mapping("TCP:43130") == "192.168.0.50|43130|CodexUsageMeter OtherPc0001", "the forwarding did not skip the port another PC holds: " + opening.Error + " " + opening.Port);
                opening = router.Forward(pc, 43130, "Ab_9-xYz012");
                Require(opening.Error == null && opening.Port == 43132, "renewing an unchanged forwarding failed on a router refusing repeats: " + opening.Error);
                opening = router.Forward(IPAddress.Parse("192.168.0.108"), 43130, "Ab_9-xYz012");
                Require(opening.Error == null && opening.Port == 43132 && mapping("TCP:43132") == "192.168.0.108|43130|CodexUsageMeter Ab_9-xYz012" &&
                    mapping("UDP:43132") == "192.168.0.108|9|CodexUsageMeter Ab_9-xYz012", "this PC's own forwarding was not moved after an address change: " + opening.Error);
                // A secure-mode router refuses (606) to let the new address remove the forwarding of the old one.
                requester = "192.168.0.107";
                opening = router.Forward(pc, 43130, "Ab_9-xYz012");
                Require(opening.Error == null && opening.Port == 43134 && mapping("TCP:43134") == "192.168.0.107|43130|CodexUsageMeter Ab_9-xYz012" &&
                    mapping("TCP:43132") == "192.168.0.108|43130|CodexUsageMeter Ab_9-xYz012", "a refused move did not continue on the next port pair: " + opening.Error + " " + opening.Port);
                external = "100.72.10.20";
                opening = router.Forward(pc, 43130, "Ab_9-xYz012");
                Require(opening.Address == null && opening.Error != null && opening.Error.Contains("100.72.10.20"), "a carrier NAT address was offered as the outside address");
                router.Close("Ab_9-xYz012");
                Require(mapping("TCP:43134") == null && mapping("UDP:43134") == null && mapping("TCP:43132") != null && mapping("TCP:43130") != null,
                    "closing did not remove this PC's own forwarding past a refused one, or touched another PC's");
                requester = null;
                Require(PhoneRemoteRouter.Close(router, "Ab_9-xYz012"), "closing through the opened router did not report success");
                Require(mapping("TCP:43132") == null && mapping("UDP:43132") == null && mapping("TCP:43130") != null, "closing did not remove exactly this PC's forwarding");
                router.Close("Ab_9-xYz012");
            }
            finally { listener.Stop(); }
            TcpListener closedPort = new TcpListener(IPAddress.Loopback, 0);
            closedPort.Start(); int nobody = ((IPEndPoint)closedPort.LocalEndpoint).Port; closedPort.Stop();
            Require(PhoneRemoteRouter.Close(null, "Ab_9-xYz012") && PhoneRemoteRouter.Close(new PhoneRemoteRouter("http://127.0.0.1:" + nobody + "/ctl/IPConn", service), "Ab_9-xYz012"),
                "closing without an opened router, or with UPnP switched off (connection refused), was not treated as nothing left to close");
        }

        private static void VerifyKeepAwake()
        {
            Require(!PhoneRemoteKeepAwake.Release(1000, 900, 5000, 600) && PhoneRemoteKeepAwake.Release(1000, 1500, 2000, 600) &&
                PhoneRemoteKeepAwake.Release(1000, 1000, 601000, 600) && !PhoneRemoteKeepAwake.Release(1000, 1000, 600999, 600) &&
                !PhoneRemoteKeepAwake.Release(1000, 1000, 2000000000, 0) && PhoneRemoteKeepAwake.Release(0xFFFFF000, 0x10, 0x20, 600) &&
                !PhoneRemoteKeepAwake.Release(0xFFFFF000, 0xFFFFE000, 0x10, 600) && PhoneRemoteKeepAwake.Release(0xFFFFF000, 0xFFFFE000, 0x00093000, 600),
                "the keep-awake release decision is wrong");
        }

        private static bool WaitFor(Window window, Func<bool> condition)
        {
            Stopwatch waited = Stopwatch.StartNew();
            while (!condition() && waited.ElapsedMilliseconds < 5000) DoEvents(window);
            return condition();
        }

        private static void VerifyLifecycle()
        {
            int port;
            TcpListener free = new TcpListener(IPAddress.Loopback, 0);
            free.Start(); port = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
            bool enabled = false;
            Dictionary<string, string> values = new Dictionary<string, string>();
            PhoneRemoteStore store = new PhoneRemoteStore { LoadEnabled = () => enabled, SaveEnabled = value => enabled = value,
                LoadValue = key => values.ContainsKey(key) ? values[key] : null, SaveValue = (key, value) => values[key] = value,
                Address = IPAddress.Loopback, Port = port, FindAddress = () => IPAddress.Loopback, Version = "1.9.31" };
            Func<string> token = () => values.ContainsKey(PhoneRemoteStore.TokenKey) ? values[PhoneRemoteStore.TokenKey] : null;
            Func<string, Dictionary<string, object>> status = secret =>
            {
                Response reply = Send(port, "GET /r/" + secret + "/status HTTP/1.1", "X-Codex-Remote: 1");
                return reply.Status == 200 ? new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(reply.Text) : null;
            };
            PhoneRemoteFirewall.State firewall = PhoneRemoteFirewall.State.Allowed;
            int allowRequests = 0;
            store.CheckFirewall = checkedPort => firewall;
            IPAddress madePrivate = IPAddress.None, settingsFor = IPAddress.None;
            store.AllowFirewall = (checkedPort, makePrivate) => { allowRequests++; madePrivate = makePrivate; firewall = PhoneRemoteFirewall.State.Allowed; return true; };
            store.OpenNetworkSettings = address => settingsFor = address;
            List<string> routerCalls = new List<string>();
            bool openFails = false, closeWorks = true;
            PhoneRemoteRouter homeRouter = new PhoneRemoteRouter("http://192.168.0.1:61410/ctl/IPConn", "urn:schemas-upnp-org:service:WANIPConnection:1");
            store.OpenRouter = (address, internalPort, pcId) =>
            {
                lock (routerCalls) routerCalls.Add("open " + address + " " + internalPort + " " + pcId);
                return openFails ? new PhoneRemoteRouter.Opening { Error = "router busy", Router = homeRouter } : new PhoneRemoteRouter.Opening { Address = "203.0.113.7", Port = 43132, Router = homeRouter };
            };
            // Closing goes to the router that was opened, never to a new search.
            store.CloseRouter = (router, pcId) => { lock (routerCalls) routerCalls.Add("close " + (router == homeRouter ? "127.0.0.1" : "other") + " " + pcId); return closeWorks; };
            Func<int> closeCalls = () => { lock (routerCalls) return routerCalls.FindAll(call => call.StartsWith("close ")).Count; };
            PhoneRemoteWake.Card card = new PhoneRemoteWake.Card { Mac = "10:FF:E0:CE:8F:0E", Name = "Test NIC", Alias = "이더넷", Wired = true };
            int wakeRequests = 0;
            store.FindCard = address => card;
            // First: the prompt is declined; second: powercfg fails (BIOS or driver), card unarmed; third: armed but pattern wake on; fourth: ready.
            store.AllowWake = asked =>
            {
                wakeRequests++;
                if (wakeRequests == 1) return null;
                if (wakeRequests >= 3) card = new PhoneRemoteWake.Card { Mac = asked.Mac, Name = asked.Name, Alias = asked.Alias, Wired = true, Armed = true, PatternWake = wakeRequests == 3 };
                return wakeRequests == 2 ? 1 : 0;
            };
            int screenOns = 0, restarts = 0, shutdowns = 0;
            Func<string> lastRouterCall = () => { lock (routerCalls) return routerCalls.Count == 0 ? "" : routerCalls[routerCalls.Count - 1]; };
            Window window = DashboardController.LoadWindow();
            CheckBox toggle = (CheckBox)window.FindName("PhoneRemoteCheckBox");
            TextBox name = (TextBox)window.FindName("PhoneRemoteNameText");
            Image pairQr = (Image)window.FindName("PhoneRemoteQrImage"), installQr = (Image)window.FindName("PhoneRemoteInstallQrImage");
            Process child = null;
            try
            {
                using (PhoneRemoteSettings settings = new PhoneRemoteSettings(window, store, line => { }, () => { }, () => { }, () => screenOns++, () => restarts++, () => shutdowns++))
                {
                    Func<string> link = () => settings.PairLink ?? "";
                    settings.Enable();
                    Require(toggle.IsChecked != true && link() == "" && pairQr.Source == null && CanBind(port) && name.Text == Environment.MachineName,
                        "the remote listened while switched off or the default name is not the computer name");
                    toggle.IsChecked = true;
                    string id = values.ContainsKey(PhoneRemoteStore.IdKey) ? values[PhoneRemoteStore.IdKey] : null;
                    Dictionary<string, object> first = status(token());
                    Require(enabled && token() != null && id != null && id.Length == 11 && pairQr.Source != null && installQr.Source != null &&
                        link() == "codexmeter://pair?v=1&id=" + id + "&host=127.0.0.1&port=" + port + "&token=" + token() &&
                        first != null && (string)first["id"] == id && (string)first["name"] == Environment.MachineName && (string)first["version"] == "1.9.31",
                        "switching on did not open the remote: " + link());
                    Func<string> storedName = () => values.ContainsKey(PhoneRemoteStore.NameKey) ? values[PhoneRemoteStore.NameKey] : null;
                    name.Text = "";
                    PressEnter(name);
                    Require(name.Text == Environment.MachineName && String.IsNullOrEmpty(storedName()), "clearing the box before any name was saved left it empty");
                    PressEnter(name);
                    Require(name.Text == Environment.MachineName && String.IsNullOrEmpty(storedName()), "leaving the cleared box saved the computer name as a custom name");
                    name.Text = "  노트북  ";
                    PressEnter(name);
                    Require(values[PhoneRemoteStore.NameKey] == "노트북" && name.Text == "노트북" && (string)status(token())["name"] == "노트북", "a new name did not reach the status");
                    name.Text = "";
                    PressEnter(name);
                    Require(name.Text == Environment.MachineName && (string)status(token())["name"] == Environment.MachineName, "an empty name did not fall back to the computer name");

                    CheckBox external = (CheckBox)window.FindName("PhoneRemoteExternalCheckBox");
                    TextBox publicHost = (TextBox)window.FindName("PhoneRemotePublicHostText");
                    Button wakeButton = (Button)window.FindName("PhoneRemoteWakeButton");
                    TextBlock wakeText = (TextBlock)window.FindName("PhoneRemoteWakeText"), externalText = (TextBlock)window.FindName("PhoneRemoteExternalText");
                    Require(external.IsChecked != true && WaitFor(window, () => (string)status(token())["mac"] == "10:FF:E0:CE:8F:0E") && (string)status(token())["publicHost"] == "" &&
                        lastRouterCall() == "" && wakeButton.Visibility == Visibility.Visible && wakeText.Text.Contains("관리자") && (string)status(token())["wake"] == "unarmed",
                        "with outside use off the status lacked the MAC, the router was touched or the disabled wake was not offered");
                    wakeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(WaitFor(window, () => wakeRequests == 1 && wakeButton.IsEnabled) && !wakeText.Text.Contains("BIOS") && wakeButton.Visibility == Visibility.Visible,
                        "a declined administrator prompt was taken for a refusal by the BIOS: " + wakeText.Text);
                    wakeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(WaitFor(window, () => wakeRequests == 2 && wakeText.Text.Contains("BIOS")) && wakeButton.Visibility == Visibility.Visible,
                        "a card Windows refused to arm was not explained: " + wakeText.Text);
                    wakeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(WaitFor(window, () => wakeRequests == 3 && wakeText.Text.Contains("패턴")) && wakeButton.Visibility == Visibility.Visible,
                        "pattern wake was not offered to switch off: " + wakeText.Text);
                    wakeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(WaitFor(window, () => wakeButton.Visibility != Visibility.Visible && wakeText.Text.Contains("준비됨")) && wakeRequests == 4 &&
                        (string)status(token())["wake"] == "ready", "allowing wake did not refresh the wake state");

                    // Windows sends the display state once at registration; later changes reach the status.
                    Require(WaitFor(window, () => (string)status(token())["screen"] != ""), "Windows' display state never reached the status");
                    settings.ScreenChanged(0);
                    Require((string)status(token())["screen"] == "off", "a turned-off display was not reported");
                    settings.ScreenChanged(2);
                    Require((string)status(token())["screen"] == "on", "a dimmed display was not reported as on");
                    string onPath = "/s/" + id + "/screen-on";
                    Require(Send(port, "POST " + onPath + " HTTP/1.1", Signed("POST", onPath, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "lifecyclescreenon1", token())).Status == 200 &&
                        WaitFor(window, () => screenOns == 1), "a signed screen on did not turn the screen on");
                    string restartPath = "/s/" + id + "/restart", shutdownPath = "/s/" + id + "/shutdown";
                    Require(Send(port, "POST " + restartPath + " HTTP/1.1", Signed("POST", restartPath, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "lifecyclerestart01", token())).Status == 200 &&
                        WaitFor(window, () => restarts == 1) && shutdowns == 0, "a signed restart did not run the restart action alone");
                    Require(Send(port, "POST " + shutdownPath + " HTTP/1.1", Signed("POST", shutdownPath, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "lifecycleshutdown1", token())).Status == 200 &&
                        WaitFor(window, () => shutdowns == 1) && restarts == 1, "a signed shut down did not run the shut down action alone");
                    external.IsChecked = true;
                    Require(WaitFor(window, () => (string)status(token())["publicHost"] == "203.0.113.7") && values[PhoneRemoteStore.ExternalKey] == "1" &&
                        lastRouterCall() == "open 127.0.0.1 " + port + " " + id && (int)status(token())["publicPort"] == 43132 && (int)status(token())["wakePort"] == 43132 &&
                        externalText.Text.Contains("203.0.113.7:43132"), "switching outside use on did not open the router and publish the address: " + lastRouterCall() + " / " + externalText.Text);
                    publicHost.Text = " MyHome.iptime.org. ";
                    PressEnter(publicHost);
                    Require(values[PhoneRemoteStore.PublicHostKey] == "myhome.iptime.org" && publicHost.Text == "myhome.iptime.org" && (string)status(token())["publicHost"] == "myhome.iptime.org" &&
                        externalText.Text.Contains("myhome.iptime.org:43132"), "the typed outside address did not replace the router address");
                    publicHost.Text = "bad host!";
                    PressEnter(publicHost);
                    Require(values[PhoneRemoteStore.PublicHostKey] == "myhome.iptime.org" && publicHost.Text == "myhome.iptime.org", "an invalid outside address was saved");
                    publicHost.Text = "";
                    PressEnter(publicHost);
                    Require((string)status(token())["publicHost"] == "203.0.113.7", "clearing the outside address did not fall back to the router address");
                    external.IsChecked = false;
                    // The router call is recorded off the UI thread before the status and text follow on it.
                    Require(WaitFor(window, () => lastRouterCall() == "close 127.0.0.1 " + id && (string)status(token())["publicHost"] == "" && externalText.Visibility != Visibility.Visible) &&
                        (int)status(token())["publicPort"] == 0, "switching outside use off did not close the router forwarding: " + lastRouterCall() + " / " + (string)status(token())["publicHost"]);
                    external.IsChecked = true;
                    Require(WaitFor(window, () => (string)status(token())["publicHost"] == "203.0.113.7"), "switching outside use on again did not reopen");
                    Button resetButton = (Button)window.FindName("PhoneRemoteResetButton");
                    // A failed renewal (any action that re-applies the section) keeps publishing the last working address.
                    openFails = true;
                    int opens = routerCalls.Count;
                    resetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(WaitFor(window, () => externalText.Text.Contains("router busy") && externalText.Text.Contains("203.0.113.7:43132")) && routerCalls.Count > opens &&
                        (string)status(token())["publicHost"] == "203.0.113.7" && (int)status(token())["publicPort"] == 43132, "a failed renewal withdrew the outside address: " + externalText.Text);
                    openFails = false;
                    closeWorks = false;
                    int closes = closeCalls();
                    external.IsChecked = false;
                    Require(WaitFor(window, () => closeCalls() == closes + 1 && (string)status(token())["publicHost"] == ""), "a failed close kept publishing the outside address");
                    closeWorks = true;
                    resetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(WaitFor(window, () => closeCalls() == closes + 2), "a failed close was not retried when the section re-applied");
                    resetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int i = 0; i < 20; i++) DoEvents(window);
                    Require(closeCalls() == closes + 2, "a successful close was repeated");
                    external.IsChecked = true;
                    Require(WaitFor(window, () => (string)status(token())["publicHost"] == "203.0.113.7"), "outside use did not reopen after the close retry");
                    // Children started without shell execute (codex app-server, updater) inherit inheritable handles.
                    child = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--lifetime-test-child") { UseShellExecute = false, CreateNoWindow = true });
                    string old = token();
                    ((Button)window.FindName("PhoneRemoteResetButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(token() != old && link().EndsWith("&token=" + token()) && link().Contains("&id=" + id + "&") && status(old) == null &&
                        status(token()) != null && (string)status(token())["id"] == id, "a new secret did not replace the old one on the same port with the same PC id");
                    Button firewallButton = (Button)window.FindName("PhoneRemoteFirewallButton");
                    TextBlock statusText = (TextBlock)window.FindName("PhoneRemoteStatusText");
                    Require(firewallButton.Visibility != Visibility.Visible, "the firewall button showed although the port is allowed");
                    firewall = PhoneRemoteFirewall.State.Blocked;
                    toggle.IsChecked = false; toggle.IsChecked = true;
                    Button networkButton = (Button)window.FindName("PhoneRemoteNetworkButton");
                    TextBlock firewallText = (TextBlock)window.FindName("PhoneRemoteFirewallText");
                    Require(firewallButton.Visibility == Visibility.Visible && networkButton.Visibility != Visibility.Visible && statusText.Text.Contains("방화벽") &&
                        !firewallText.Text.Contains("개인 네트워크") && link() != "", "a blocked firewall was not explained with its button");
                    firewallButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Stopwatch waited = Stopwatch.StartNew();
                    while (firewallButton.Visibility == Visibility.Visible && waited.ElapsedMilliseconds < 5000) DoEvents(window);
                    Require(allowRequests == 1 && madePrivate == null && firewallButton.Visibility != Visibility.Visible && firewallButton.IsEnabled,
                        "allowing the firewall did not refresh the section or changed the network profile");
                    // A public network offers the Settings shortcut and a firewall button that also makes this one connection private.
                    firewall = PhoneRemoteFirewall.State.PublicNetwork;
                    toggle.IsChecked = false; toggle.IsChecked = true;
                    Require(firewallButton.Visibility == Visibility.Visible && networkButton.Visibility == Visibility.Visible && statusText.Text.Contains("공용") &&
                        firewallText.Text.Contains("개인 네트워크"), "a public network was not explained with its buttons");
                    networkButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(IPAddress.Loopback.Equals(settingsFor), "the network settings shortcut did not open for the pairing address: " + settingsFor);
                    firewallButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    waited = Stopwatch.StartNew();
                    while (firewallButton.Visibility == Visibility.Visible && waited.ElapsedMilliseconds < 5000) DoEvents(window);
                    Require(allowRequests == 2 && IPAddress.Loopback.Equals(madePrivate) && firewallButton.Visibility != Visibility.Visible && networkButton.Visibility != Visibility.Visible,
                        "the public-network button did not make the pairing connection private and refresh the section");
                    firewall = PhoneRemoteFirewall.State.PublicNetwork;
                    toggle.IsChecked = false; toggle.IsChecked = true;
                    firewall = PhoneRemoteFirewall.State.Allowed;
                    toggle.IsChecked = false;
                    Require(!enabled && link() == "" && CanBind(port) && firewallButton.Visibility != Visibility.Visible, "switching off left the port open while a child process runs");
                    Require(WaitFor(window, () => lastRouterCall() == "close 127.0.0.1 " + id), "switching the remote off left the router forwarding open");
                    toggle.IsChecked = true;
                    Require(status(token()) != null && values[PhoneRemoteStore.IdKey] == id, "switching on again failed while a child process runs or changed the PC id");
                }
                Require(CanBind(port), "closing the meter left the remote port open");
            }
            finally
            {
                if (child != null) { if (!child.HasExited) child.Kill(); child.Dispose(); }
                window.Close();
            }
        }

        private static void PressEnter(TextBox box)
        {
            using (HwndSource source = new HwndSource(new HwndSourceParameters("CodexUsageMeter.PhoneRemoteKeyTest") { WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080 }))
                box.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
        }

        private static void DoEvents(Window window)
        {
            System.Windows.Threading.DispatcherFrame frame = new System.Windows.Threading.DispatcherFrame();
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            System.Threading.Thread.Sleep(10);
        }

        private static void VerifyFirewall()
        {
            Require(PhoneRemoteFirewall.PortMatches(null, 43130) && PhoneRemoteFirewall.PortMatches("*", 43130) && PhoneRemoteFirewall.PortMatches("80,43130", 43130) &&
                PhoneRemoteFirewall.PortMatches("43000-43200", 43130) && !PhoneRemoteFirewall.PortMatches("80,443", 43130) && !PhoneRemoteFirewall.PortMatches("43131-43200", 43130),
                "firewall port matching is wrong");
            const string exe = @"B:\42b\mod\CodexUsageMeter.exe";
            Require(!PhoneRemoteFirewall.RuleAllows(null, null, exe, 43130) && !PhoneRemoteFirewall.RuleAllows("", "*", exe, 43130) &&
                PhoneRemoteFirewall.RuleAllows(exe.ToLowerInvariant(), null, exe, 43130) && PhoneRemoteFirewall.RuleAllows(exe, "43130", exe, 43130) &&
                !PhoneRemoteFirewall.RuleAllows(@"C:\other.exe", "43130", exe, 43130) && PhoneRemoteFirewall.RuleAllows(null, "43000-43200", exe, 43130) &&
                !PhoneRemoteFirewall.RuleAllows(exe, "80", exe, 43130),
                "package-scoped or unrelated firewall rules were treated as allowing the remote");
            const string rule = "/c netsh advfirewall firewall delete rule name=\"CodexUsageMeter Phone Remote\" >nul & netsh advfirewall firewall add rule name=\"CodexUsageMeter Phone Remote\" dir=in action=allow protocol=TCP localport=43130 profile=private program=\"B:\\42b\\mod\\CodexUsageMeter.exe\"";
            string command = PhoneRemoteFirewall.Command(@"B:\42b\mod\CodexUsageMeter.exe", 43130, 0);
            Require(command == rule, "the firewall rule command is not limited to this program, port and private networks: " + command);
            command = PhoneRemoteFirewall.Command(@"B:\42b\mod\CodexUsageMeter.exe", 43130, 12);
            Require(command == rule + " && powershell -NoProfile -NonInteractive -Command \"Set-NetConnectionProfile -InterfaceIndex 12 -NetworkCategory Private -ErrorAction Stop\"",
                "the public-network command does not switch only that connection to private after the rule: " + command);
            // Reading the real policy must work without elevation; the result depends on the PC.
            PhoneRemoteFirewall.State state = PhoneRemoteFirewall.Check(PhoneRemoteFirewall.Program, 43130);
            Require(Enum.IsDefined(typeof(PhoneRemoteFirewall.State), state), "the firewall policy could not be read");
        }

        private static bool CanBind(int port)
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, port);
            try { probe.Start(); return true; }
            catch (SocketException) { return false; }
            finally { probe.Stop(); }
        }

        private sealed class Response { internal int Status; internal string Head, Text; internal byte[] Body; }

        private static Response Send(int port, string requestLine, params string[] headers)
        {
            using (TcpClient client = new TcpClient())
            {
                client.Connect(IPAddress.Loopback, port);
                client.ReceiveTimeout = 5000; client.SendTimeout = 5000;
                NetworkStream stream = client.GetStream();
                StringBuilder request = new StringBuilder(requestLine + "\r\nHost: 127.0.0.1:" + port + "\r\n");
                foreach (string header in headers) request.Append(header + "\r\n");
                byte[] bytes = Encoding.UTF8.GetBytes(request.Append("\r\n").ToString());
                stream.Write(bytes, 0, bytes.Length);
                MemoryStream received = new MemoryStream();
                try { stream.CopyTo(received); } catch (IOException) { }
                byte[] all = received.ToArray();
                int split = 0;
                while (split + 3 < all.Length && !(all[split] == 13 && all[split + 1] == 10 && all[split + 2] == 13 && all[split + 3] == 10)) split++;
                Response response = new Response();
                response.Head = Encoding.ASCII.GetString(all, 0, Math.Min(split, all.Length));
                response.Body = new byte[Math.Max(0, all.Length - split - 4)];
                Array.Copy(all, Math.Min(all.Length, split + 4), response.Body, 0, response.Body.Length);
                response.Text = Encoding.UTF8.GetString(response.Body);
                string[] status = response.Head.Split(' ');
                response.Status = status.Length > 1 ? Int32.Parse(status[1]) : 0;
                return response;
            }
        }

        private static void VerifySettings(string evidenceDirectory)
        {
            Window window = DashboardController.LoadWindow();
            Grid root = (Grid)window.Content;
            foreach (UIElement child in root.Children) child.Visibility = Visibility.Collapsed;
            ((Grid)window.FindName("SettingsOverlay")).Visibility = Visibility.Visible;
            PhoneRemoteSettings.ShowCodes(window, PhoneRemoteServer.PairLink("Ab_9-xYz012", IPAddress.Parse("192.168.0.107"), 43130, Token), "폰 앱에서 QR을 찍으세요.");
            window.Content = null; root.Resources.MergedDictionaries.Add(window.Resources);
            root.SetValue(Control.FontFamilyProperty, window.FontFamily);
            root.SetValue(Control.ForegroundProperty, window.Foreground);
            root.SetValue(Control.FontSizeProperty, window.FontSize);
            // Only one code is ever on screen, at its scannable 150 px, in a wide and a narrow window.
            foreach (int width in new[] { 560, 320 })
            {
                HwndSourceParameters parameters = new HwndSourceParameters("CodexUsageMeter.PhoneRemoteTest") {
                    Width = width, Height = 900, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080
                };
                using (HwndSource surface = new HwndSource(parameters))
                {
                    surface.RootVisual = root;
                    Image install = (Image)window.FindName("PhoneRemoteInstallQrImage"), pair = (Image)window.FindName("PhoneRemoteQrImage");
                    Require(install.Source != null && pair.Source != null, "a QR code has no image");
                    ScrollViewer scroll = null;
                    for (DependencyObject node = pair; node != null && scroll == null; node = VisualTreeHelper.GetParent(node)) scroll = node as ScrollViewer;
                    // The pairing code is shown first; the install tab swaps it for the install code and back.
                    bool[] steps = { false, true, false };
                    for (int step = 0; step < steps.Length; step++)
                    {
                        bool showInstall = steps[step];
                        // The 560 px window first checks the state the settings open in.
                        if (step > 0 || width != 560) PhoneRemoteSettings.SelectCode(window, showInstall);
                        root.Measure(new Size(width, 900)); root.Arrange(new Rect(0, 0, width, 900)); root.UpdateLayout();
                        Image shown = showInstall ? install : pair, hidden = showInstall ? pair : install;
                        Require(shown.IsVisible && !hidden.IsVisible, "both or neither QR code is on screen at " + width + " px (install tab: " + showInstall + ")");
                        Rect inContent = shown.TransformToAncestor(scroll).TransformBounds(new Rect(shown.RenderSize));
                        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + inContent.Top - 80); root.UpdateLayout();
                        Rect bounds = shown.TransformToAncestor(scroll).TransformBounds(new Rect(shown.RenderSize));
                        Require(Math.Abs(bounds.Width - 150) < 1 && Math.Abs(bounds.Height - 150) < 1 && bounds.Top >= 0 && bounds.Bottom <= scroll.ViewportHeight &&
                            bounds.Left >= 0 && bounds.Right <= scroll.ViewportWidth,
                            "a QR code is not fully visible at 150 px inside the settings scroll area of a " + width + " px window: " + bounds + " viewport=" + scroll.ViewportWidth + "x" + scroll.ViewportHeight);
                        Button tab = (Button)window.FindName(showInstall ? "PhoneRemoteInstallTab" : "PhoneRemotePairTab");
                        Require(tab.IsVisible && tab.Style == (Style)tab.FindResource("AccentButton"), "the tab of the shown QR code is not highlighted at " + width + " px");
                    }
                    Require(((TextBox)window.FindName("PhoneRemoteNameText")).IsVisible && ((Button)window.FindName("PhoneRemoteResetButton")).IsVisible,
                        "the name box or the new-QR button is hidden while the codes are shown");
                    if (evidenceDirectory != null)
                    {
                        Directory.CreateDirectory(evidenceDirectory);
                        RenderTargetBitmap bitmap = new RenderTargetBitmap(width, 900, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
                        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using (FileStream output = File.Create(Path.Combine(evidenceDirectory, "phone-remote-settings-" + width + ".png"))) encoder.Save(output);
                    }
                    surface.RootVisual = null;
                }
            }
            window.Close();
        }

        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
