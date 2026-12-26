using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace CodexUsageMeter
{
    internal sealed class WindowsWidgetBridge
    {
        private readonly string _root;
        internal WindowsWidgetBridge(string root) { _root = root; }
        internal static string DefaultRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexUsageMeter", "windows-widget"); } }

        private const int EntrySize = 568, EntryName = 44;
        [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint process);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, IntPtr entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, IntPtr entry);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        // Windows runs the provider while a widget is shown; without it nobody sees the images. The names are read in
        // place: Process.GetProcesses would build hundreds of objects for one answer.
        internal static bool ProviderRunning()
        {
            const string provider = "CodexUsageMeter.WidgetProvider.exe";
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0), entry = Marshal.AllocHGlobal(EntrySize);
            try
            {
                Marshal.WriteInt32(entry, EntrySize);
                // An unreadable list says nothing about the provider, so the images stay as fresh as with it.
                if (!Process32FirstW(snapshot, entry)) return true;
                for (bool more = true; more; more = Process32NextW(snapshot, entry))
                {
                    int length = 0;
                    while (length < provider.Length && Char.ToUpperInvariant((char)Marshal.ReadInt16(entry, EntryName + length * 2)) == Char.ToUpperInvariant(provider[length])) length++;
                    if (length == provider.Length) return true;
                }
                return false;
            }
            finally { Marshal.FreeHGlobal(entry); CloseHandle(snapshot); }
        }

        internal static string Status(AccountSnapshot snapshot)
        {
            // A rate-limit wait still carries the last verified reading, which stays visible.
            bool keptReading = snapshot != null && snapshot.ErrorKind == AccountErrorKind.RateLimited &&
                snapshot.IsAuthenticated && snapshot.RateLimitsObservedAtUtc != default(DateTime);
            return snapshot == null ? "waiting" : !String.IsNullOrEmpty(snapshot.Error) && !keptReading ? "error" :
                !snapshot.IsAuthenticated ? "unlinked" : snapshot.RateLimitsObservedAtUtc == default(DateTime) ? "waiting" : "ok";
        }

        // A reading older than three minutes is stale, except during a server-requested wait, which keeps the last
        // reading until the poll after the wait.
        internal static bool Stale(AccountSnapshot snapshot, DateTime now)
        {
            DateTime limit = snapshot.RateLimitsObservedAtUtc + TimeSpan.FromMinutes(3);
            if (snapshot.ErrorKind == AccountErrorKind.RateLimited && snapshot.RetryAfterUtc.HasValue &&
                snapshot.RetryAfterUtc.Value + TimeSpan.FromMinutes(2) > limit) limit = snapshot.RetryAfterUtc.Value + TimeSpan.FromMinutes(2);
            return now > limit || snapshot.RateLimitsObservedAtUtc - now > TimeSpan.FromMinutes(1);
        }

        internal static string BuildJson(IEnumerable<AccountState> accounts, bool running, DateTime writtenAtUtc,
            Dictionary<string, List<WindowsWidgetPage>> widgetPages = null)
        {
            using (StringWriter writer = new StringWriter())
            {
                WriteJson(writer, accounts, running, writtenAtUtc, widgetPages);
                return writer.ToString();
            }
        }

        // The images are written piece by piece: as strings they would be the largest objects of the program.
        private static void WriteJson(TextWriter writer, IEnumerable<AccountState> accounts, bool running, DateTime writtenAtUtc,
            Dictionary<string, List<WindowsWidgetPage>> widgetPages)
        {
            List<object> items = new List<object>();
            foreach (AccountState account in accounts)
            {
                AccountSnapshot snapshot = account.LastSnapshot;
                string status = Status(snapshot);
                items.Add(new Dictionary<string, object> {
                    { "number", Shown(account) }, { "label", "계정 " + Shown(account) },
                    { "plan", snapshot == null ? String.Empty : snapshot.PlanType ?? String.Empty },
                    { "status", status },
                    { "observedAtUtc", status == "ok" ? Utc(snapshot.RateLimitsObservedAtUtc) : null },
                    { "primary", status == "ok" ? Limit(snapshot.Primary) : null },
                    { "secondary", status == "ok" ? Limit(snapshot.Secondary) : null }
                });
            }
            var result = new Dictionary<string, object> {
                { "schemaVersion", 1 }, { "writtenAtUtc", Utc(writtenAtUtc) }, { "running", running }, { "accounts", items }
            };
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(result);
            if (widgetPages == null) { writer.Write(json); return; }
            writer.Write(json.Substring(0, json.Length - 1)); writer.Write(",\"widgetPages\":{");
            char[] base64 = new char[4096];
            string sizeSeparator = "";
            foreach (KeyValuePair<string, List<WindowsWidgetPage>> size in widgetPages)
            {
                writer.Write(sizeSeparator + serializer.Serialize(size.Key) + ":[");
                sizeSeparator = ",";
                for (int page = 0; page < size.Value.Count; page++)
                {
                    writer.Write((page == 0 ? "" : ",") + "{\"image\":\"data:image/png;base64,");
                    byte[] png = size.Value[page].Png;
                    for (int offset = 0; offset < png.Length; offset += 3072)
                        writer.Write(base64, 0, Convert.ToBase64CharArray(png, offset, Math.Min(3072, png.Length - offset), base64, 0));
                    writer.Write("\",\"alt\":" + serializer.Serialize(size.Value[page].Alt) + "}");
                }
                writer.Write("]");
            }
            writer.Write("}}");
        }

        // Labels never leave the app; the widget only receives the displayed position.
        internal static int Shown(AccountState account) { return account.Position > 0 ? account.Position : account.Number; }

        private static object Limit(RateWindow window)
        {
            if (window == null || Double.IsNaN(window.RemainingPercent) || Double.IsInfinity(window.RemainingPercent)) return null;
            return new Dictionary<string, object> {
                { "remainingPercent", Math.Max(0, Math.Min(100, window.RemainingPercent)) },
                { "durationMinutes", window.DurationMinutes },
                { "resetsAtUtc", window.ResetsAt.HasValue ? Utc(window.ResetsAt.Value) : null }
            };
        }

        private static string Utc(DateTime value) { return value.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture); }

        internal void Publish(IEnumerable<AccountState> accounts, bool running, Dictionary<string, List<WindowsWidgetPage>> widgetPages = null)
        {
            Directory.CreateDirectory(_root);
            WriteAtomic(Path.Combine(_root, "snapshot.json"), writer => WriteJson(writer, accounts, running, DateTime.UtcNow, widgetPages));
        }

        internal void SetApplicationPath(string executable)
        {
            Directory.CreateDirectory(_root);
            WriteAtomic(Path.Combine(_root, "app-path.txt"), writer => writer.Write(Path.GetFullPath(executable)));
        }

        private static void WriteAtomic(string path, Action<TextWriter> write)
        {
            string temporary = path + ".new-" + Guid.NewGuid().ToString("N");
            using (StreamWriter writer = new StreamWriter(temporary, false, new UTF8Encoding(false))) write(writer);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
    }
}
