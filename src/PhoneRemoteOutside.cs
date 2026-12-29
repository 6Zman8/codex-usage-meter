using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Xml;

namespace CodexUsageMeter
{
    // The home router's UPnP port forwarding (docs/PHONE_APP.md, "공유기 포트"): TCP to the remote server and
    // UDP to port 9, where the sleeping network card listens for the magic packet.
    internal sealed class PhoneRemoteRouter
    {
        internal const int FirstPort = PhoneRemoteServer.DefaultPort, Candidates = 10, WakeInternalPort = 9;
        private static readonly string[] Services = { "urn:schemas-upnp-org:service:WANIPConnection:2",
            "urn:schemas-upnp-org:service:WANIPConnection:1", "urn:schemas-upnp-org:service:WANPPPConnection:1" };
        internal readonly string ControlUrl, ServiceType;

        internal PhoneRemoteRouter(string controlUrl, string serviceType) { ControlUrl = controlUrl; ServiceType = serviceType; }

        internal sealed class Opening
        {
            internal string Address, Error;
            internal int Port;
            // The router asked, kept so closing does not depend on finding it again.
            internal PhoneRemoteRouter Router;
        }

        internal static string Description(string id) { return "CodexUsageMeter " + id; }

        internal static Opening Open(IPAddress local, int internalPort, string id)
        {
            PhoneRemoteRouter router = Find(local);
            if (router == null) return new Opening { Error = "공유기가 자동 포트 열기(UPnP)에 응답하지 않습니다. 공유기 설정에서 UPnP를 켜 주세요." };
            Opening opening = router.Forward(local, internalPort, id);
            opening.Router = router;
            return opening;
        }

        // Closes through the router that was opened. No such router means nothing was forwarded; a refused
        // connection means UPnP was switched off, which clears its forwarding. False (try again later) otherwise.
        internal static bool Close(PhoneRemoteRouter router, string id)
        {
            if (router == null) return true;
            try { router.Close(id); return true; }
            catch (WebException ex) { return ex.Status == WebExceptionStatus.ConnectFailure; }
            catch (XmlException) { return false; }
            catch (IOException) { return false; }
        }

        // Several PCs at home each get their own pair: a port held by another client is skipped, so the
        // phone learns the chosen one from the status.
        internal Opening Forward(IPAddress local, int internalPort, string id)
        {
            string description = Description(id);
            try
            {
                for (int i = 0; i < Candidates; i++)
                {
                    int port = FirstPort + 2 * i;
                    Soap tcp = Entry("TCP", port), udp = Entry("UDP", port);
                    if (!Ours(tcp, description) || !Ours(udp, description)) continue;
                    try
                    {
                        Renew(tcp, "TCP", port, local, internalPort, description);
                        Renew(udp, "UDP", port, local, WakeInternalPort, description);
                    }
                    catch (WebException ex)
                    {
                        // Our forwarding from the previous LAN address that this address may not replace: use the next pair.
                        if (Refused(ex)) continue;
                        throw;
                    }
                    string address = Call("GetExternalIPAddress").Value("NewExternalIPAddress");
                    IPAddress parsed;
                    if (!IPAddress.TryParse(address ?? "", out parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
                        return new Opening { Port = port, Error = "공유기가 인터넷 주소를 알려 주지 않습니다." };
                    if (IsPrivateOrShared(parsed))
                        return new Opening { Port = port, Error = "공유기가 받은 주소(" + parsed + ")가 인터넷 주소가 아닙니다. 공유기 앞에 다른 공유기나 통신사 장비가 있어 밖에서 들어올 수 없습니다." };
                    return new Opening { Port = port, Address = parsed.ToString() };
                }
                return new Opening { Error = "공유기의 " + FirstPort + "~" + (FirstPort + 2 * (Candidates - 1)) + "번 포트를 모두 다른 기기가 쓰고 있습니다." };
            }
            catch (WebException ex) { return Failed(ex); }
            catch (XmlException ex) { return Failed(ex); }
            catch (IOException ex) { return Failed(ex); }
        }

        private static Opening Failed(Exception ex) { return new Opening { Error = "공유기에 포트를 열지 못했습니다: " + ex.Message }; }

        internal void Close(string id)
        {
            string description = Description(id);
            for (int i = 0; i < Candidates; i++)
                foreach (string protocol in new[] { "TCP", "UDP" })
                {
                    int port = FirstPort + 2 * i;
                    Soap entry = Entry(protocol, port);
                    if (entry == null || entry.Value("NewPortMappingDescription") != description) continue;
                    try { Call("DeletePortMapping", "NewRemoteHost", "", "NewExternalPort", Text(port), "NewProtocol", protocol); }
                    catch (WebException ex) { if (!Refused(ex)) throw; }
                }
        }

        // 606: routers in secure mode let a client change only its own forwardings, so one left from this PC's
        // previous LAN address cannot be replaced or removed from the new one. 718: the IGD conflict refusal.
        private static bool Refused(WebException ex)
        {
            int code = UpnpError(ex);
            return code == 606 || code == 718;
        }

        private static bool Ours(Soap entry, string description) { return entry == null || entry.Value("NewPortMappingDescription") == description; }

        // Routers following the IGD spec refuse (718) to point an existing forwarding at another client, and some
        // refuse an identical repeat, so an unchanged forwarding is left alone and a moved one is replaced.
        private void Renew(Soap entry, string protocol, int port, IPAddress client, int internalPort, string description)
        {
            if (entry != null)
            {
                if (entry.Value("NewInternalClient") == client.ToString() && entry.Value("NewInternalPort") == Text(internalPort) &&
                    (entry.Value("NewEnabled") == "1" || String.Equals(entry.Value("NewEnabled"), "true", StringComparison.OrdinalIgnoreCase))) return;
                Call("DeletePortMapping", "NewRemoteHost", "", "NewExternalPort", Text(port), "NewProtocol", protocol);
            }
            Map(protocol, port, client, internalPort, description);
        }

        // 100.64/10 is the carrier-grade NAT range; like the private ranges it cannot be reached from outside.
        internal static bool IsPrivateOrShared(IPAddress address)
        {
            byte[] b = address.GetAddressBytes();
            return PhoneRemoteServer.IsLocal(address) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] == 0 || (b[0] == 169 && b[1] == 254);
        }

        private void Map(string protocol, int external, IPAddress client, int internalPort, string description)
        {
            // Lease 0 keeps the forwarding while the PC sleeps; the meter renews it after a router restart.
            Call("AddPortMapping", "NewRemoteHost", "", "NewExternalPort", Text(external), "NewProtocol", protocol, "NewInternalPort", Text(internalPort),
                "NewInternalClient", client.ToString(), "NewEnabled", "1", "NewPortMappingDescription", description, "NewLeaseDuration", "0");
        }

        // Null when the router has no such forwarding (UPnP error 714).
        private Soap Entry(string protocol, int port)
        {
            try { return Call("GetSpecificPortMappingEntry", "NewRemoteHost", "", "NewExternalPort", Text(port), "NewProtocol", protocol); }
            catch (WebException ex) { if (UpnpError(ex) == 714) return null; throw; }
        }

        private static string Text(int value) { return value.ToString(CultureInfo.InvariantCulture); }

        internal sealed class Soap
        {
            private readonly XmlDocument _document;
            internal Soap(XmlDocument document) { _document = document; }
            internal string Value(string name)
            {
                XmlNodeList nodes = _document.GetElementsByTagName(name);
                return nodes.Count == 0 ? null : nodes[0].InnerText;
            }
        }

        private Soap Call(string action, params string[] arguments)
        {
            StringBuilder body = new StringBuilder("<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:");
            body.Append(action).Append(" xmlns:u=\"").Append(ServiceType).Append("\">");
            for (int i = 0; i + 1 < arguments.Length; i += 2)
                body.Append('<').Append(arguments[i]).Append('>').Append(SecurityElement.Escape(arguments[i + 1])).Append("</").Append(arguments[i]).Append('>');
            body.Append("</u:").Append(action).Append("></s:Body></s:Envelope>");
            byte[] bytes = Encoding.UTF8.GetBytes(body.ToString());
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(ControlUrl);
            request.Method = "POST";
            request.Timeout = request.ReadWriteTimeout = 5000;
            request.Proxy = null;
            request.ContentType = "text/xml; charset=\"utf-8\"";
            request.Headers["SOAPAction"] = "\"" + ServiceType + "#" + action + "\"";
            request.ContentLength = bytes.Length;
            using (Stream output = request.GetRequestStream()) output.Write(bytes, 0, bytes.Length);
            using (WebResponse response = request.GetResponse())
            using (Stream input = response.GetResponseStream())
            {
                XmlDocument document = new XmlDocument { XmlResolver = null };
                document.Load(input);
                return new Soap(document);
            }
        }

        internal static int UpnpError(WebException ex)
        {
            HttpWebResponse response = ex.Response as HttpWebResponse;
            if (response == null) return 0;
            try
            {
                using (Stream input = response.GetResponseStream())
                {
                    XmlDocument document = new XmlDocument { XmlResolver = null };
                    document.Load(input);
                    XmlNodeList codes = document.GetElementsByTagName("errorCode");
                    int code;
                    return codes.Count > 0 && Int32.TryParse(codes[0].InnerText.Trim(), out code) ? code : 0;
                }
            }
            catch (XmlException) { return 0; }
        }

        // SSDP search sent from the pairing address, so it leaves on the adapter whose router the phone reaches.
        internal static PhoneRemoteRouter Find(IPAddress local)
        {
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                socket.Bind(new IPEndPoint(local, 0));
                byte[] search = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n");
                // SSDP runs over UDP; a second copy covers one lost datagram.
                socket.SendTo(search, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
                socket.SendTo(search, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
                byte[] buffer = new byte[4096];
                Stopwatch clock = Stopwatch.StartNew();
                // MX 2 lets devices answer within 2 seconds.
                while (clock.ElapsedMilliseconds < 3000)
                {
                    socket.ReceiveTimeout = Math.Max(1, 3000 - (int)clock.ElapsedMilliseconds);
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    int read;
                    try { read = socket.ReceiveFrom(buffer, ref from); }
                    catch (SocketException) { break; }
                    string location = Location(Encoding.ASCII.GetString(buffer, 0, read));
                    if (location == null) continue;
                    try
                    {
                        PhoneRemoteRouter router = FromDescription(location, Download(location));
                        if (router != null) return router;
                    }
                    // Another UPnP device answered with an unusable description; keep listening for the router.
                    catch (WebException) { }
                    catch (XmlException) { }
                    catch (IOException) { }
                    catch (UriFormatException) { }
                }
            }
            return null;
        }

        internal static string Location(string ssdpReply)
        {
            foreach (string line in ssdpReply.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                int colon = line.IndexOf(':');
                if (colon > 0 && line.Substring(0, colon).Trim().Equals("LOCATION", StringComparison.OrdinalIgnoreCase))
                {
                    string value = line.Substring(colon + 1).Trim();
                    Uri uri;
                    return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttp ? value : null;
                }
            }
            return null;
        }

        private static string Download(string location)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(location);
            request.Timeout = request.ReadWriteTimeout = 5000;
            request.Proxy = null;
            using (WebResponse response = request.GetResponse())
            using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        // The first WAN connection service of the device description, with its control URL made absolute.
        internal static PhoneRemoteRouter FromDescription(string location, string xml)
        {
            XmlDocument document = new XmlDocument { XmlResolver = null };
            document.LoadXml(xml);
            XmlNodeList bases = document.GetElementsByTagName("URLBase");
            Uri root = new Uri(bases.Count > 0 && bases[0].InnerText.Trim().Length > 0 ? bases[0].InnerText.Trim() : location);
            List<XmlElement> services = document.GetElementsByTagName("service").OfType<XmlElement>().ToList();
            foreach (string wanted in Services)
                foreach (XmlElement service in services)
                {
                    XmlNode type = service.GetElementsByTagName("serviceType").OfType<XmlNode>().FirstOrDefault();
                    XmlNode control = service.GetElementsByTagName("controlURL").OfType<XmlNode>().FirstOrDefault();
                    if (type != null && control != null && type.InnerText.Trim() == wanted)
                        return new PhoneRemoteRouter(new Uri(root, control.InnerText.Trim()).ToString(), wanted);
                }
            return null;
        }
    }

    // Wake-on-LAN readiness of the network card holding the pairing address.
    internal static class PhoneRemoteWake
    {
        internal sealed class Card
        {
            internal string Mac = "", Name, Alias;
            // Armed: listed by Windows as a device that wakes the PC. The Device Manager checkbox alone was on while a
            // Realtek 2.5GbE driver stayed unarmed. PatternWake also wakes the PC on ordinary traffic such as the phone's status checks.
            internal bool Wired, Armed, MagicPacket = true, PatternWake;
            internal bool Ready { get { return Armed && MagicPacket && !PatternWake; } }
        }

        // What the phone is told (docs/PHONE_APP.md, wake): a Wi-Fi card is off while the PC sleeps.
        internal static string State(Card card)
        {
            if (card == null || card.Mac.Length == 0) return "";
            if (!card.Wired) return "wireless";
            if (card.Name == null) return "";
            return card.Ready ? "ready" : "unarmed";
        }

        internal static bool ListedArmed(string powercfgOutput, string name)
        {
            return name != null && powercfgOutput.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Any(line => String.Equals(line.Trim(), name, StringComparison.OrdinalIgnoreCase));
        }

        private static string ArmedDevices()
        {
            ProcessStartInfo start = new ProcessStartInfo("powercfg.exe", "/devicequery wake_armed")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.GetEncoding((int)GetOEMCP())
            };
            using (Process process = Process.Start(start))
            {
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                return output;
            }
        }

        [DllImport("kernel32.dll")] private static extern uint GetOEMCP();

        internal static string Mac(PhysicalAddress address)
        {
            byte[] bytes = address == null ? new byte[0] : address.GetAddressBytes();
            return bytes.Length == 6 ? String.Join(":", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture))) : "";
        }

        internal static Card Find(IPAddress address)
        {
            NetworkInterface adapter = PhoneRemoteFirewall.Adapter(address);
            if (adapter == null) return null;
            Card card = new Card { Mac = Mac(adapter.GetPhysicalAddress()), Alias = adapter.Name,
                Wired = adapter.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 };
            string device = null;
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_NetworkAdapter WHERE GUID = '" + adapter.Id.Replace("'", "") + "'"))
                foreach (ManagementObject item in searcher.Get())
                    using (item) { card.Name = item["Name"] as string; device = item["PNPDeviceID"] as string; }
            if (device == null) return card;
            card.Armed = ListedArmed(ArmedDevices(), card.Name);
            // The driver's advanced properties; a keyword the driver does not expose keeps its default.
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\StandardCimv2",
                "SELECT RegistryKeyword, RegistryValue FROM MSFT_NetAdapterAdvancedPropertySettingData WHERE Name = '" + card.Alias.Replace("\\", "\\\\").Replace("'", "\\'") + "'"))
                foreach (ManagementObject item in searcher.Get())
                    using (item)
                    {
                        string keyword = item["RegistryKeyword"] as string;
                        string[] value = item["RegistryValue"] as string[];
                        bool on = value != null && value.Length > 0 && value[0] != "0";
                        if (keyword == "*WakeOnMagicPacket") card.MagicPacket = on;
                        else if (keyword == "*WakeOnPattern") card.PatternWake = on;
                    }
            return card;
        }

        // Magic packets only, then the device joins Windows' wake list. Names and keywords are compared exactly (the cmdlets'
        // -Name and -RegistryKeyword are wildcards), and a changed property applies once the card restarted and is up again.
        internal static string Script(Card card)
        {
            string alias = card.Alias.Replace("'", "''"), name = card.Name.Replace("'", "''");
            return "$ErrorActionPreference = 'Stop'; $changed = $false\n" +
                "$adapter = Get-NetAdapter | Where-Object { $_.Name -ceq '" + alias + "' }\n" +
                "if (-not $adapter) { exit 3 }\n" +
                "$properties = @($adapter | Get-NetAdapterAdvancedProperty)\n" +
                "foreach ($pair in @(@('*WakeOnMagicPacket', '1'), @('*WakeOnPattern', '0'))) {\n" +
                "  $property = $properties | Where-Object { $_.RegistryKeyword -ceq $pair[0] }\n" +
                "  if ($property -and @($property.RegistryValue)[0] -ne $pair[1]) { $property | Set-NetAdapterAdvancedProperty -RegistryValue $pair[1] -NoRestart; $changed = $true } }\n" +
                "if ($changed) {\n" +
                "  $adapter | Restart-NetAdapter\n" +
                "  for ($i = 0; $i -lt 30 -and (Get-NetAdapter | Where-Object { $_.Name -ceq '" + alias + "' }).Status -ne 'Up'; $i++) { Start-Sleep -Seconds 1 } }\n" +
                "powercfg /deviceenablewake '" + name + "'\n" +
                "exit $LASTEXITCODE";
        }

        // The script's exit code, or null when the administrator prompt was declined.
        internal static int? Allow(Card card)
        {
            try
            {
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script(card)));
                using (Process process = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded)
                    { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }))
                {
                    process.WaitForExit();
                    return process.ExitCode;
                }
            }
            catch (Win32Exception) { return null; }
        }
    }

    // Windows reports the console display state (0 off, 1 on, 2 dimmed) to a registered window, once at
    // registration and on every change. A hidden window of its own keeps the dashboard window's creation untouched.
    internal sealed class PhoneRemoteDisplay : IDisposable
    {
        private const int WmPowerBroadcast = 0x0218, PbtPowerSettingChange = 0x8013;
        private static readonly Guid ConsoleDisplayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        private readonly HwndSource _source;
        private readonly Action<int> _changed;
        private readonly IntPtr _registration;

        internal PhoneRemoteDisplay(Action<int> changed)
        {
            _changed = changed;
            _source = new HwndSource(new HwndSourceParameters("CodexUsageMeter.DisplayState") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080 });
            _source.AddHook(Hook);
            Guid setting = ConsoleDisplayState;
            _registration = RegisterPowerSettingNotification(_source.Handle, ref setting, 0);
        }

        private IntPtr Hook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmPowerBroadcast && wParam.ToInt64() == PbtPowerSettingChange && lParam != IntPtr.Zero &&
                (Guid)Marshal.PtrToStructure(lParam, typeof(Guid)) == ConsoleDisplayState)
                _changed(Marshal.ReadInt32(lParam, 20));
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_registration != IntPtr.Zero) UnregisterPowerSettingNotification(_registration);
            _source.RemoveHook(Hook);
            _source.Dispose();
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
        [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
    }

    // A Wake-on-LAN wake is unattended: Windows sleeps again after 2 minutes without input. After the phone's
    // wake request the meter keeps the PC awake as if someone had pressed a key, until real input arrives or
    // the power plan's sleep timeout passes without any.
    internal sealed class PhoneRemoteKeepAwake : IDisposable
    {
        private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001;
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        private uint _since;

        internal PhoneRemoteKeepAwake() { _timer.Tick += delegate { if (Release(_since, LastInput(), (uint)Environment.TickCount, SleepTimeoutSeconds())) Stop(); }; }

        internal bool Holding { get { return _timer.IsEnabled; } }

        internal void Start()
        {
            _since = (uint)Environment.TickCount;
            SetThreadExecutionState(EsContinuous | EsSystemRequired);
            _timer.Start();
        }

        internal void Stop()
        {
            if (!_timer.IsEnabled) return;
            _timer.Stop();
            SetThreadExecutionState(EsContinuous);
        }

        // Ticks wrap after 49.7 days, so only differences are compared. A timeout of 0 means the plan never sleeps.
        internal static bool Release(uint since, uint lastInput, uint now, uint timeoutSeconds)
        {
            if (unchecked(lastInput - since) < 0x80000000u && lastInput != since) return true;
            return timeoutSeconds > 0 && unchecked(now - since) >= timeoutSeconds * 1000UL;
        }

        private static uint LastInput()
        {
            LastInputInfo info = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
            return GetLastInputInfo(ref info) ? info.Time : 0;
        }

        // The input time is read first: input arriving in between would otherwise make the difference negative.
        internal static double IdleMilliseconds()
        {
            uint last = LastInput();
            return unchecked((uint)Environment.TickCount - last);
        }

        // The active power plan's "Sleep after" for the current power source.
        internal static uint SleepTimeoutSeconds()
        {
            Guid sleep = new Guid("238C9FA8-0AAD-41ED-83F4-97BE242C8F20"), standby = new Guid("29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA");
            IntPtr scheme;
            if (PowerGetActiveScheme(IntPtr.Zero, out scheme) != 0) return 0;
            try
            {
                uint value;
                bool battery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
                uint error = battery ? PowerReadDCValueIndex(IntPtr.Zero, scheme, ref sleep, ref standby, out value) : PowerReadACValueIndex(IntPtr.Zero, scheme, ref sleep, ref standby, out value);
                return error == 0 ? value : 0;
            }
            finally { LocalFree(scheme); }
        }

        public void Dispose() { Stop(); }

        [StructLayout(LayoutKind.Sequential)] private struct LastInputInfo { public uint Size; public uint Time; }
        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, IntPtr scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    }
}
