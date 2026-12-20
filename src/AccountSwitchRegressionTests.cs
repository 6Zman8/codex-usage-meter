using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CodexUsageMeter
{
    internal static class AccountSwitchRegressionTests
    {
        public static void Run(Action<string> report)
        {
            TestQueuedAccountTarget("StartAccountLoginAsync");
            TestQueuedAccountTarget("LogoutConfirmed");
            report("PASS queued login and logout retain the clicked account after page changes");
            HashSet<int> ids = new HashSet<int> { 10 };
            List<KeyValuePair<int, int>> tree = new List<KeyValuePair<int, int>> {
                new KeyValuePair<int, int>(11, 10), new KeyValuePair<int, int>(12, 11),
                new KeyValuePair<int, int>(20, 11), new KeyValuePair<int, int>(21, 20),
                new KeyValuePair<int, int>(22, 21), new KeyValuePair<int, int>(30, 99)
            };
            SystemCodexDesktopProcessSource.IncludeDescendantsExceptMeter(ids, tree, 20);
            Require(ids.SetEquals(new int[] { 10, 11, 12 }), "Exclude meter, its descendants, and unrelated apps.");
            report("PASS process scope excludes meter and its children");
            TestMeterLaunchedDesktop();
            report("PASS meter-launched desktop is detected during startup and stopped before rollback while meter clients survive");
            TestStop();
            report("PASS orphaned backend exit, stop timeout, and inventory failure");
            TestStart();
            report("PASS delayed startup, window-only rejection, backend restart stability");
            TestTransientLifecycle();
            report("PASS transient inventory and activation failures recover in one bounded operation");
            TestReadRetry();
            report("PASS read-only transport retry is bounded and authentication errors are not retried");
            TestReaderReload();
            report("PASS changed credentials reload only the selected reader, recover after failed startup and preserve a pending slot login");
            TestCloseDuringSwitch();
            report("PASS closing the meter during a switch is cancelled before any cleanup");
            TestAuth();
            report("PASS same-account reconnect, fresh auth preservation, exit-time auth refresh");
            TestRollback();
            report("PASS failed stop, partial-start cleanup, and safe rollback");
            TestRealHandle();
            report("PASS real isolated child exit through retained native process handle");
            TestExitedProcessSnapshot();
            report("PASS terminated process in a captured desktop snapshot is treated as exited");
        }

        private static CodexDesktopLifecycle Lifecycle(Source source, Clock clock)
        { return new CodexDesktopLifecycle(source, new Starter(), clock, NullAccountSwitchJournal.Instance); }

        private static void TestMeterLaunchedDesktop()
        {
            foreach (int desktopParent in new int[] { 20, 40 })
            {
                Clock clock = new Clock();
                State desktop = new State(clock, 10, false, true, 0);
                State backend = new State(clock, 11, true, false, 1800);
                State worker = new State(clock, 12, false, false, 0);
                State meter = new State(clock, 20, false, true, 0);
                State meterClient = new State(clock, 21, true, false, 0);
                State meterWorker = new State(clock, 22, false, false, 0);
                State unrelated = new State(clock, 30, false, true, 0);
                State launcher = new State(clock, 40, false, false, 0);
                State[] states = { desktop, backend, worker, meter, meterClient, meterWorker, unrelated, launcher };
                List<KeyValuePair<int, int>> tree = new List<KeyValuePair<int, int>> {
                    new KeyValuePair<int, int>(12, 11), new KeyValuePair<int, int>(22, 21),
                    new KeyValuePair<int, int>(11, 10), new KeyValuePair<int, int>(21, 20),
                    new KeyValuePair<int, int>(10, desktopParent), new KeyValuePair<int, int>(40, 20),
                    new KeyValuePair<int, int>(20, 99), new KeyValuePair<int, int>(30, 99)
                };
                HashSet<int> detected = new HashSet<int> { 10 };
                SystemCodexDesktopProcessSource.IncludeDescendantsExceptMeter(detected, tree, 20);
                Require(detected.SetEquals(new int[] { 10, 11, 12 }),
                    "A verified Codex desktop launched by the meter must remain visible; exclude only the meter and its other children.");

                Source source = new Source(delegate {
                    HashSet<int> ids = new HashSet<int>();
                    if (!desktop.Exited) ids.Add(desktop.Id);
                    SystemCodexDesktopProcessSource.IncludeDescendantsExceptMeter(ids, tree, meter.Id);
                    return states.Where(state => ids.Contains(state.Id) && !state.Exited).ToArray();
                });
                string error;
                Require(Lifecycle(source, clock).TryStart(TimeSpan.FromSeconds(6), out error),
                    "A meter-launched desktop and its backend must satisfy startup verification: " + error);
                Require(clock.Milliseconds >= 3000 && source.OpenHandles == 0,
                    "Keep the startup stability interval and release snapshot handles.");
                Require(Lifecycle(source, clock).TryStop(TimeSpan.FromSeconds(10), out error), error);
                Require(desktop.Exited && backend.Exited && worker.Exited,
                    "Startup-failure cleanup must stop the desktop and all observed children before auth rollback.");
                Require(!meter.Exited && !meterClient.Exited && !meterWorker.Exited && !unrelated.Exited && !launcher.Exited,
                    "Desktop cleanup must preserve the meter, its account clients, its launcher, and unrelated applications.");
                Require(source.OpenHandles == 0, "Release all handles after meter-launched desktop cleanup.");
            }
        }

        private static void TestQueuedAccountTarget(string operation)
        {
            WithFiles(delegate(string home, string accounts, string auth) {
                int attemptedAccount = 0;
                // Stop at executable resolution: no real login, logout, browser, or credentials are used.
                using (CodexRpcClient first = new CodexRpcClient(delegate {
                    attemptedAccount = 1; throw new InvalidOperationException("isolated target probe");
                }, Path.Combine(home, "queued-account-1")))
                using (CodexRpcClient nextPage = new CodexRpcClient(delegate {
                    attemptedAccount = 3; throw new InvalidOperationException("isolated target probe");
                }, Path.Combine(home, "queued-account-3")))
                using (SemaphoreSlim gate = new SemaphoreSlim(0, 1))
                {
                    // Avoid the live dashboard constructor, which opens the user's account profiles.
                    DashboardController controller = (DashboardController)FormatterServices.GetUninitializedObject(
                        typeof(DashboardController));
                    BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                    typeof(DashboardController).GetField("_accountOperationGate", fields).SetValue(controller, gate);
                    typeof(DashboardController).GetField("_refreshing", fields).SetValue(controller, true);
                    AccountView view = new AccountView { Client = new CodexUsageAccount(first), Label = "계정 1",
                        LoginButton = new Button(), LogoutButton = new Button(), Status = new TextBlock() };
                    SynchronizationContext previous = SynchronizationContext.Current;
                    DispatcherTimer timer = new DispatcherTimer();
                    DispatcherFrame frame = new DispatcherFrame();
                    Stopwatch elapsed = Stopwatch.StartNew();
                    try
                    {
                        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                        typeof(DashboardController).GetMethod(operation, fields).Invoke(controller,
                            operation == "StartAccountLoginAsync" ? new object[] { view, null, null } : new object[] { view });
                        Require(attemptedAccount == 0, "Operation must wait behind the existing account refresh.");
                        view.Client = new CodexUsageAccount(nextPage);
                        view.Label = "계정 3";
                        view.Status.Text = "next page status";
                        gate.Release();
                        timer.Interval = TimeSpan.FromMilliseconds(10);
                        timer.Tick += delegate {
                            if ((attemptedAccount != 0 && gate.CurrentCount == 1) || elapsed.ElapsedMilliseconds > 5000)
                                frame.Continue = false;
                        };
                        timer.Start();
                        Dispatcher.PushFrame(frame);
                        Require(attemptedAccount == 1, operation + " must retain account 1 instead of using the rebound account 3.");
                        Require(view.Status.Text == "next page status", "Completion must not overwrite another account's status.");
                    }
                    finally
                    {
                        timer.Stop();
                        SynchronizationContext.SetSynchronizationContext(previous);
                    }
                }
            });
        }

        private static void TestStop()
        {
            Clock clock = new Clock();
            State root = new State(clock, 10, false, true, 0);
            State backend = new State(clock, 11, true, false, 1800);
            Source source = new Source(delegate { return root.Exited ? new State[0] : new State[] { root, backend }; });
            string error;
            Require(Lifecycle(source, clock).TryStop(TimeSpan.FromSeconds(10), out error), error);
            Require(backend.Exited && clock.Milliseconds >= 3100, "Track backend after parent disappears, until exit + quiet interval.");
            Require(source.OpenHandles == 0, "Release all retained handles.");
            clock = new Clock();
            State blocked = new State(clock, 30, false, true, Int32.MaxValue);
            source = new Source(delegate { return new State[] { blocked }; });
            Require(!Lifecycle(source, clock).TryStop(TimeSpan.FromSeconds(2), out error), "A live process must time out.");
            Require(source.OpenHandles == 0, "Release handles on timeout.");
            Source denied = new Source(delegate { throw new UnauthorizedAccessException(); });
            Require(!Lifecycle(denied, new Clock()).TryStop(TimeSpan.FromSeconds(2), out error), "Inventory failure is not an empty list.");
        }

        private static void TestStart()
        {
            Clock clock = new Clock();
            State window = new State(clock, 10, false, true, 0);
            State first = new State(clock, 11, true, false, 0);
            State replacement = new State(clock, 12, true, false, 0);
            Source source = new Source(delegate {
                if (clock.Milliseconds < 25000) return new State[] { window };
                return new State[] { window, clock.Milliseconds < 27000 ? first : replacement };
            });
            string error;
            Require(Lifecycle(source, clock).TryStart(TimeSpan.FromSeconds(60), out error), error);
            Require(clock.Milliseconds >= 30000, "The replacement backend needs a new stability interval.");
            Require(source.OpenHandles == 0, "Release startup snapshot handles.");
            source = new Source(delegate { return new State[] { window }; });
            Require(!Lifecycle(source, new Clock()).TryStart(TimeSpan.FromSeconds(5), out error), "Window alone cannot mean startup success.");
        }

        private static void TestAuth()
        {
            WithFiles(delegate(string home, string accounts, string auth) {
                Recorder recorder = new Recorder(auth);
                recorder.AfterStart = delegate { WriteAuth(auth, "external", "changed-outside", "2026-10-03T00:00:00Z"); };
                AccountSwitchResult result = new AccountSwitcher(home, accounts, recorder).SwitchTo(2, 1);
                Require(!result.Success && ReadAccount(auth) == "external" && recorder.Events.Count == 2,
                    "A different account after startup must not be reported as success or overwritten by rollback");
            });
            WithFiles(delegate(string home, string accounts, string auth) {
                Recorder recorder = new Recorder(auth);
                AccountSwitcher switcher = new AccountSwitcher(home, accounts, recorder);
                Require(switcher.SwitchTo(2, 1).Success, "Switch to target.");
                recorder.Events.Clear();
                Require(switcher.SwitchTo(2, 2).Success && recorder.Events.Count == 2, "Do not skip a same-account repair.");
            });
            WithFiles(delegate(string home, string accounts, string auth) {
                string registered = Path.Combine(accounts, "account-1", "auth.json");
                WriteAuth(registered, "old", "newer", "2026-09-13T02:00:00Z");
                AccountSwitcher switcher = new AccountSwitcher(home, accounts, new Recorder(auth));
                switcher.SynchronizeCurrentCredentials(2);
                Require(switcher.SwitchTo(2, 1).Success, "Switch with fresher meter auth.");
                Require(File.ReadAllText(registered).Contains("id-newer"), "Old desktop auth must not overwrite newer meter auth.");
            });
            WithFiles(delegate(string home, string accounts, string auth) {
                WriteAuth(auth, "unregistered", "only-copy", "2026-09-13T04:00:00Z");
                Recorder recorder = new Recorder(auth);
                Require(!new AccountSwitcher(home, accounts, recorder).SwitchTo(2, 1).Success &&
                    File.ReadAllText(auth).Contains("id-only-copy") && recorder.Events.Count == 0,
                    "A Codex sign-in held by no slot must not be overwritten or have Codex stopped.");
            });
            WithFiles(delegate(string home, string accounts, string auth) {
                Recorder recorder = new Recorder(auth);
                recorder.BeforeStop = delegate { WriteAuth(auth, "old", "on-exit", "2026-09-13T03:00:00Z"); };
                Require(new AccountSwitcher(home, accounts, recorder).SwitchTo(1, 1).Success, "Same-account restart.");
                Require(File.ReadAllText(auth).Contains("id-on-exit"), "Re-read auth refreshed during desktop shutdown.");
            });
        }

        private static void TestTransientLifecycle()
        {
            Clock clock = new Clock();
            int reads = 0;
            State window = new State(clock, 100, false, true, 0);
            State backend = new State(clock, 101, true, false, 0);
            Source source = new Source(delegate {
                if (++reads <= 2) throw new System.ComponentModel.Win32Exception(299);
                return new State[] { window, backend };
            });
            string error;
            Require(Lifecycle(source, clock).TryStart(TimeSpan.FromSeconds(15), out error), "A short-lived inspection race must not require a second click: " + error);
            Require(source.OpenHandles == 0, "Release handles after inspection retries");
            clock = new Clock();
            RetryStarter starter = new RetryStarter();
            window = new State(clock, 200, false, true, 0);
            backend = new State(clock, 201, true, false, 0);
            source = new Source(delegate { return starter.Attempts < 2 ? new State[0] : new State[] { window, backend }; });
            CodexDesktopLifecycle lifecycle = new CodexDesktopLifecycle(source, starter, clock, NullAccountSwitchJournal.Instance);
            Require(lifecycle.TryStart(TimeSpan.FromSeconds(20), out error) && starter.Attempts == 2,
                "An activation lost during shutdown should be retried once processes are absent");
            clock = new Clock();
            reads = 0;
            source = new Source(delegate { if (++reads == 1) throw new System.ComponentModel.Win32Exception(299); return new State[0]; });
            Require(Lifecycle(source, clock).TryStop(TimeSpan.FromSeconds(5), out error), "Transient stop enumeration should retry before failing");
        }

        private sealed class RetryStarter : ICodexDesktopStarter
        {
            public int Attempts;
            public bool TryLaunch(out string error) { Attempts++; error = "temporary activation race"; return Attempts > 1; }
        }

        private static void TestReadRetry()
        {
            int reads = 0, reconnects = 0;
            Func<System.Threading.Tasks.Task<int>> recover = delegate {
                if (++reads == 1) throw new IOException("isolated broken transport");
                return System.Threading.Tasks.Task.FromResult(42);
            };
            Require(CodexRpcClient.RetryReadAsync(recover, delegate { reconnects++; }).GetAwaiter().GetResult() == 42 && reads == 2 && reconnects == 1,
                "Broken transport must be reconnected once");
            reads = 0; reconnects = 0;
            try
            {
                CodexRpcClient.RetryReadAsync<int>(delegate { reads++; throw new TimeoutException(); }, delegate { reconnects++; }).GetAwaiter().GetResult();
                throw new InvalidOperationException("Persistent timeout was ignored");
            }
            catch (TimeoutException) { Require(reads == 2 && reconnects == 1, "Retries must be bounded"); }
            reads = 0; reconnects = 0;
            try
            {
                CodexRpcClient.RetryReadAsync<int>(delegate { reads++; throw new RpcException("authentication required"); }, delegate { reconnects++; }).GetAwaiter().GetResult();
                throw new InvalidOperationException("Authentication failure was ignored");
            }
            catch (RpcException) { Require(reads == 1 && reconnects == 0, "Authentication failure must not retry tokens"); }
        }

        internal const string ReaderFixture = "CODEX_METER_READER_FIXTURE";

        internal static int RunReaderFixture()
        {
            string mode = Environment.GetEnvironmentVariable(ReaderFixture);
            var json = new System.Web.Script.Serialization.JavaScriptSerializer();
            string line;
            while ((line = Console.ReadLine()) != null)
            {
                var request = json.Deserialize<Dictionary<string, object>>(line);
                if (!request.ContainsKey("id")) continue;
                object result = new object();
                string error = null;
                switch ((string)request["method"])
                {
                    case "initialize":
                        if (mode == "broken") error = "fixture startup failed";
                        result = new { codexHome = Environment.GetEnvironmentVariable("CODEX_HOME") };
                        break;
                    case "account/read":
                        result = new { account = new { type = "chatgpt", email = "reader@example.invalid", planType = "free" } };
                        break;
                    case "account/rateLimits/read":
                        if (mode == "stale") error = "token_expired";
                        result = new { rateLimits = new { planType = "prolite", primary = new { usedPercent = 4, windowDurationMins = 10080 } } };
                        break;
                    case "account/login/start":
                        result = new { loginId = "fixture", authUrl = "https://example.invalid/" };
                        break;
                }
                Console.WriteLine(json.Serialize(new { id = request["id"], result, error = error == null ? null : new { message = error } }));
            }
            return 0;
        }

        private static void TestReaderReload()
        {
            WithFiles(delegate(string home, string accounts, string auth) {
                string slot = Path.Combine(accounts, "account-1"), slotAuth = Path.Combine(slot, "auth.json");
                string previous = Environment.GetEnvironmentVariable(ReaderFixture);
                int starts = 0;
                try
                {
                    Environment.SetEnvironmentVariable(ReaderFixture, "stale");
                    using (var reader = new CodexRpcClient(delegate { starts++; return Assembly.GetExecutingAssembly().Location; },
                        slot, () => CodexAuthFileStore.SharedHomeFor(slot, home)))
                    {
                        AccountSnapshot old = reader.RefreshAsync().GetAwaiter().GetResult();
                        Require(old.PlanType == "free" && old.Error == "token_expired" && reader.ServerHome == home,
                            "Expected an expired shared reader with a cached Free plan.");
                        DateTime stamp = File.GetLastWriteTimeUtc(auth);
                        WriteAuth(auth, "old", "new", "2026-09-12T01:00:00Z");
                        File.SetLastWriteTimeUtc(auth, stamp);
                        Environment.SetEnvironmentVariable(ReaderFixture, "fresh");
                        AccountSnapshot fresh = reader.RefreshAsync().GetAwaiter().GetResult();
                        Require(fresh.Error == null && fresh.PlanType == "prolite" && fresh.Primary == null &&
                            fresh.Secondary != null && fresh.Secondary.RemainingPercent == 96 && reader.ServerHome == home,
                            "Same-home, same-account credential replacement left the reader on Free without its weekly quota.");
                        WriteAuth(slotAuth, "old", "slot", "2026-09-12T02:00:00Z");
                        reader.ProbeAsync().GetAwaiter().GetResult();
                        Require(starts == 2, "An unchanged active sign-in must reuse its helper even if the slot changes.");

                        Environment.SetEnvironmentVariable(ReaderFixture, "broken");
                        WriteAuth(auth, "old", "renewed", "2026-09-12T03:00:00Z");
                        try { reader.ProbeAsync().GetAwaiter().GetResult(); throw new InvalidOperationException("Failed startup went unnoticed."); }
                        catch (RpcException ex) { Require(ex.Message == "fixture startup failed", "Unexpected startup failure."); }
                        Environment.SetEnvironmentVariable(ReaderFixture, "fresh");
                        reader.ProbeAsync().GetAwaiter().GetResult();
                        Require(starts == 4 && reader.ServerHome == home, "A failed replacement must not pin the broken helper.");

                        BrowserLoginInfo login = reader.StartBrowserLoginAsync().GetAwaiter().GetResult();
                        WriteAuth(slotAuth, "old", "pending", "2026-09-12T04:00:00Z");
                        reader.ProbeAsync().GetAwaiter().GetResult();
                        Require(starts == 5 && reader.ServerHome == slot && !login.Completion.IsCompleted,
                            "A pending login must stay on its own slot helper until completion.");
                    }
                }
                finally { Environment.SetEnvironmentVariable(ReaderFixture, previous); }
            });
        }

        private static void TestCloseDuringSwitch()
        {
            DashboardController controller = (DashboardController)FormatterServices.GetUninitializedObject(typeof(DashboardController));
            BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(DashboardController).GetField("_switchingAccount", flags).SetValue(controller, true);
            foreach (string field in new string[] { "_footerStatus", "_compactFooterStatus" })
            {
                FieldInfo info = typeof(DashboardController).GetField(field, flags);
                if (info != null) info.SetValue(controller, new TextBlock());
            }
            System.ComponentModel.CancelEventArgs args = new System.ComponentModel.CancelEventArgs();
            typeof(DashboardController).GetMethod("WindowClosing", flags).Invoke(controller, new object[] { null, args });
            Require(args.Cancel, "Closing a meter mid-transaction must not terminate its authentication operation");
            // Tray Exit also must stop before touching timers, the icon or Application.Shutdown.
            typeof(DashboardController).GetMethod("ExitApplication", flags).Invoke(controller, new object[0]);
        }

        private static void TestRollback()
        {
            WithFiles(delegate(string home, string accounts, string auth) {
                Recorder recorder = new Recorder(auth) { StopAllowed = false };
                byte[] before = File.ReadAllBytes(auth);
                Require(!new AccountSwitcher(home, accounts, recorder).SwitchTo(2, 1).Success, "Stop failure.");
                Require(before.SequenceEqual(File.ReadAllBytes(auth)), "No auth write after stop failure.");
                Require(String.Join(",", recorder.Events) == "stop:old,start:old",
                    "If shutdown fails after closing the window, reopen Codex with the unchanged account.");
            });
            WithFiles(delegate(string home, string accounts, string auth) {
                Recorder recorder = new Recorder(auth) { ThrowOnStop = true };
                byte[] before = File.ReadAllBytes(auth);
                AccountSwitchResult result = new AccountSwitcher(home, accounts, recorder).SwitchTo(2, 1);
                Require(!result.Success && !result.RolledBack && before.SequenceEqual(File.ReadAllBytes(auth)),
                    "An unexpected stop error must leave existing authentication untouched.");
                Require(String.Join(",", recorder.Events) == "stop:old,start:old", "Recover even if shutdown throws.");
            });
            WithFiles(delegate(string home, string accounts, string auth) {
                Recorder recorder = new Recorder(auth) { StopAllowed = false, FailFirstStart = true };
                byte[] before = File.ReadAllBytes(auth);
                AccountSwitchResult result = new AccountSwitcher(home, accounts, recorder).SwitchTo(2, 1);
                Require(!result.Success && !result.RolledBack && before.SequenceEqual(File.ReadAllBytes(auth)),
                    "Recovery launch failure must not claim a switch or replace auth.");
                Require(recorder.Events.Count == 2, "Recovery launch is bounded and does not repeat shutdown.");
            });
            WithFiles(delegate(string home, string accounts, string auth) {
                Recorder recorder = new Recorder(auth) { FailFirstStart = true };
                AccountSwitchResult result = new AccountSwitcher(home, accounts, recorder).SwitchTo(2, 1);
                Require(!result.Success && result.RolledBack && ReadAccount(auth) == "old", "Restore previous account.");
                Require(String.Join(",", recorder.Events) == "stop:old,start:target,stop:target,start:old", "Stop partial launch BEFORE rollback.");
            });
            WithFiles(delegate(string home, string accounts, string auth) {
                Recorder recorder = new Recorder(auth) { FailFirstStart = true, FailSecondStop = true };
                AccountSwitchResult result = new AccountSwitcher(home, accounts, recorder).SwitchTo(2, 1);
                Require(!result.Success && !result.RolledBack && ReadAccount(auth) == "target", "Keep target auth if cleanup fails.");
                Require(recorder.Events.Count == 3, "No extra launch while previous instance is unconfirmed.");
            });
        }

        private static void TestRealHandle()
        {
            string executable;
            using (Process self = Process.GetCurrentProcess()) executable = self.MainModule.FileName;
            Process child = Process.Start(new ProcessStartInfo {
                FileName = executable, Arguments = "--process-exit-test-child", UseShellExecute = false,
                CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            });
            SystemCodexDesktopProcess wrapper = null;
            try
            {
                wrapper = new SystemCodexDesktopProcess(child, false);
                Require(!wrapper.HasExited, "Owned test child initially alive.");
                Require(wrapper.TryTerminate(), "Terminate only our isolated test child.");
                Stopwatch wait = Stopwatch.StartNew();
                while (!wrapper.HasExited && wait.ElapsedMilliseconds < 5000) Thread.Sleep(20);
                Require(wrapper.HasExited, "Retained handle must confirm actual exit.");
            }
            finally
            {
                try { if (!child.HasExited) { child.Kill(); child.WaitForExit(5000); } } catch { }
                if (wrapper != null) wrapper.Dispose(); else child.Dispose();
            }
        }

        private static void TestExitedProcessSnapshot()
        {
            string executable;
            using (Process self = Process.GetCurrentProcess()) executable = self.MainModule.FileName;
            using (Process child = Process.Start(new ProcessStartInfo {
                FileName = executable, Arguments = "--process-exit-test-child", UseShellExecute = false,
                CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            }))
            {
                Process snapshot = Process.GetProcessById(child.Id);
                try
                {
                    child.Kill();
                    Require(child.WaitForExit(5000), "Isolated child must exit before its snapshot is inspected.");
                    HashSet<int> ids = SystemCodexDesktopProcessSource.FindCodexChatGptProcessIds(
                        new Process[] { snapshot });
                    Require(ids.Count == 0, "An exited snapshot must not block reconnect or become a termination target.");
                }
                finally
                {
                    snapshot.Dispose();
                    if (!child.HasExited) { child.Kill(); child.WaitForExit(5000); }
                }
            }
        }

        private static void WithFiles(Action<string, string, string> test)
        {
            string root = Path.Combine(Path.GetTempPath(), "codex-meter-regression-" + Guid.NewGuid().ToString("N"));
            string home = Path.Combine(root, "default"), accounts = Path.Combine(root, "accounts"), auth = Path.Combine(home, "auth.json");
            try
            {
                WriteAuth(auth, "old", "old", "2026-09-12T01:00:00Z");
                WriteAuth(Path.Combine(accounts, "account-1", "auth.json"), "old", "old", "2026-09-12T01:00:00Z");
                WriteAuth(Path.Combine(accounts, "account-2", "auth.json"), "target", "target", "2026-09-12T01:00:00Z");
                test(home, accounts, auth);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        private static void WriteAuth(string path, string accountId, string marker, string timestamp)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string json = "{\"auth_mode\":\"chatgpt\",\"last_refresh\":\"" + timestamp + "\",\"tokens\":{" +
                "\"account_id\":\"" + accountId + "\",\"id_token\":\"id-" + marker + "\"," +
                "\"access_token\":\"access-" + marker + "\",\"refresh_token\":\"refresh-" + marker + "\"}}";
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }
        private static string ReadAccount(string path)
        {
            return new CodexAuthFileStore(Path.GetDirectoryName(path), Path.GetDirectoryName(path)).ReadDefault().AccountId;
        }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        private sealed class Recorder : ICodexDesktopLifecycle
        {
            private readonly string _auth;
            private int _stops, _starts;
            public readonly List<string> Events = new List<string>();
            public bool StopAllowed = true, FailFirstStart, FailSecondStop, ThrowOnStop;
            public Action BeforeStop, AfterStart;
            public Recorder(string auth) { _auth = auth; }
            public bool TryStop(TimeSpan timeout, out string error)
            {
                Events.Add("stop:" + ReadAccount(_auth));
                if (BeforeStop != null) BeforeStop();
                if (ThrowOnStop) throw new System.ComponentModel.Win32Exception(299);
                error = "simulated stop failure";
                return StopAllowed && !(++_stops == 2 && FailSecondStop);
            }
            public bool TryStart(TimeSpan timeout, out string error)
            { Events.Add("start:" + ReadAccount(_auth)); error = "simulated start failure";
                if (AfterStart != null) AfterStart();
                return !(++_starts == 1 && FailFirstStart); }
        }
        private sealed class Clock : IDesktopLifecycleClock
        { public long Milliseconds { get; private set; } public void Delay(int milliseconds) { Milliseconds += milliseconds; } }
        private sealed class Starter : ICodexDesktopStarter
        { public bool TryLaunch(out string error) { error = null; return true; } }
        private sealed class State
        {
            private readonly Clock _clock;
            private readonly int _exitDelay;
            private long? _exitAt;
            public int Id;
            public bool Backend, Window;
            public State(Clock clock, int id, bool backend, bool window, int delay)
            { _clock = clock; Id = id; Backend = backend; Window = window; _exitDelay = delay; }
            public bool Exited { get { return _exitAt.HasValue && _clock.Milliseconds >= _exitAt.Value; } }
            public void Terminate() { if (!_exitAt.HasValue) _exitAt = _clock.Milliseconds + _exitDelay; }
        }
        private sealed class Source : ICodexDesktopProcessSource
        {
            private readonly Func<State[]> _snapshot;
            public int OpenHandles;
            public Source(Func<State[]> snapshot) { _snapshot = snapshot; }
            public ICodexDesktopProcess[] FindCodexProcesses()
            { return _snapshot().Select(state => (ICodexDesktopProcess)new FakeProcess(state, this)).ToArray(); }
        }
        private sealed class FakeProcess : ICodexDesktopProcess
        {
            private readonly State _state;
            private readonly Source _source;
            private bool _disposed;
            public FakeProcess(State state, Source source) { _state = state; _source = source; source.OpenHandles++; }
            public int Id { get { return _state.Id; } }
            public bool IsAppServer { get { return _state.Backend; } }
            public bool HasMainWindow { get { return _state.Window; } }
            public bool HasExited { get { return _state.Exited; } }
            public bool TryCloseMainWindow() { return true; }
            public bool TryTerminate() { _state.Terminate(); return true; }
            public void Dispose() { if (!_disposed) { _disposed = true; _source.OpenHandles--; } }
        }
    }
}
