using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Codex Usage Meter")]
[assembly: AssemblyProduct("Codex Usage Meter")]
[assembly: AssemblyVersion("1.11.29.0")]
[assembly: AssemblyFileVersion("1.11.29.0")]

namespace CodexUsageMeter
{
    internal static class Program
    {
        private static Mutex _singleInstance;

        [STAThread]
        public static int Main(string[] args)
        {
            WebViewRuntime.Register();
            if (args.Length == 2 && args[0] == "app-server" && args[1] == "--stdio" &&
                Environment.GetEnvironmentVariable(AccountSwitchRegressionTests.ReaderFixture) != null)
                return AccountSwitchRegressionTests.RunReaderFixture();
            if (args.Length == 2 && (args[0] == "--provider-self-test" || args[0] == "--system-history-self-test"))
            {
                StringBuilder report = new StringBuilder();
                try
                {
                    string testRoot = Path.GetDirectoryName(Path.GetFullPath(args[1]));
                    if (args[0] == "--provider-self-test") ProviderRegressionTests.Run(line => report.AppendLine(line), testRoot);
                    else HiddenDesktop.Run(() => SystemHistoryRegressionTests.Run(line => report.AppendLine(line), testRoot));
                    File.WriteAllText(args[1], report.ToString());
                    return 0;
                }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.ToString()); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length == 2 && args[0] == "--resume-refresh-self-test")
            {
                StringBuilder report = new StringBuilder();
                try { ResumeRefreshRegressionTests.Run(line => report.AppendLine(line)); File.WriteAllText(args[1], report.ToString()); return 0; }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.ToString()); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length == 2 && args[0] == "--tray-usage-self-test")
            {
                StringBuilder report = new StringBuilder();
                try { TrayUsageRegressionTests.Run(line => report.AppendLine(line), Path.GetDirectoryName(Path.GetFullPath(args[1]))); File.WriteAllText(args[1], report.ToString()); return 0; }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.ToString()); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length == 1 && args[0] == "--tray-startup-test") return SingleInstanceRegressionTests.CheckTrayStartup();
            if (args.Length == 2 && args[0] == "--windows-widget-download-test")
            {
                try { string folder = WindowsWidgetInstaller.PreparePackage(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1])), "widget-download")); File.WriteAllText(args[1], "PASS verified widget package: " + folder); return 0; }
                catch (Exception ex) { File.WriteAllText(args[1], "FAIL " + ex.ToString()); return 1; }
            }
            if (args.Length == 2 && args[0] == "--windows-widget-self-test")
            {
                StringBuilder report = new StringBuilder();
                try { WindowsWidgetRegressionTests.Run(line => report.AppendLine(line), Path.GetDirectoryName(Path.GetFullPath(args[1]))); File.WriteAllText(args[1], report.ToString()); return 0; }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.ToString()); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length == 2 && args[0] == "--activation-test-send") return SingleInstanceRegressionTests.Send(args[1], false);
            if (args.Length == 2 && args[0] == "--activation-test-refresh") return SingleInstanceRegressionTests.Send(args[1], true);
            if (args.Length == 2 && args[0] == "--activation-test-install") return SingleInstanceActivation.RequestInstallUpdate(args[1], 4000) ? 0 : 1;
            // Release route: the running meter installs the latest release itself and restarts where it was.
            if (args.Length == 1 && args[0] == "--install-update")
                return SingleInstanceActivation.RequestInstallUpdate(SingleInstanceActivation.DefaultScope, 6000) ? 0 : 1;
            if (args.Length == 2 && args[0] == "--single-instance-self-test")
            {
                StringBuilder report = new StringBuilder();
                try { SingleInstanceRegressionTests.Run(line => report.AppendLine(line)); File.WriteAllText(args[1], report.ToString()); return 0; }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.ToString()); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length == 2 && args[0] == "--phone-remote-self-test")
            {
                StringBuilder report = new StringBuilder();
                try { PhoneRemoteTests.Run(line => report.AppendLine(line), Path.GetDirectoryName(Path.GetFullPath(args[1]))); File.WriteAllText(args[1], report.ToString()); return 0; }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.ToString()); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length == 2 && args[0] == "--usage-history-self-test")
            {
                StringBuilder report = new StringBuilder();
                try { UsageHistoryRegressionTests.Run(line => report.AppendLine(line), Path.GetDirectoryName(Path.GetFullPath(args[1]))); File.WriteAllText(args[1], report.ToString()); return 0; }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.ToString()); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length == 2 && args[0] == "--chrome-subscription-self-test")
            {
                StringBuilder report = new StringBuilder();
                try { ChromeSubscriptionTests.Run(line => report.AppendLine(line), Path.GetDirectoryName(Path.GetFullPath(args[1]))); File.WriteAllText(args[1], report.ToString()); return 0; }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.ToString()); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length == 2 && args[0] == "--web-subscription-self-test") return WebSubscriptionTests.RunBrowser(args[1]);
            if (args.Length == 2 && args[0] == "--web-subscription-online-probe") return WebSubscriptionTests.RunOnlineProbe(args[1]);
            if (args.Length == 2 && args[0] == "--layout-reload-check") return LayoutRegressionTests.CheckReload(args[1]);
            if (args.Length > 1 && args[0] == "--layout-self-test")
            {
                StringBuilder report = new StringBuilder();
                try { LayoutRegressionTests.Run(line => report.AppendLine(line), args.Length > 2 ? args[2] : null, Path.GetDirectoryName(Path.GetFullPath(args[1]))); File.WriteAllText(args[1], report.ToString()); return 0; }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.ToString()); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length == 1 && args[0] == "--lifetime-test-child") { Thread.Sleep(30000); return 0; }
            if (args.Length == 2 && args[0] == "--lifetime-test-host") return ProcessLifetimeTests.Host(args[1]);
            if (args.Length == 2 && args[0] == "--lifetime-self-test")
            {
                StringBuilder report = new StringBuilder();
                try { ProcessLifetimeTests.Run(line => report.AppendLine(line)); File.WriteAllText(args[1], report.ToString()); return 0; }
                catch (Exception ex) { report.AppendLine("FAIL " + ex.Message); File.WriteAllText(args[1], report.ToString()); return 1; }
            }
            if (args.Length > 1 && args[0] == "--rate-limit-self-test")
            {
                StringBuilder report = new StringBuilder();
                try
                {
                    RateLimitRegressionTests.Run(line => report.AppendLine(line), args.Length > 2 ? args[2] : null);
                    File.WriteAllText(Path.GetFullPath(args[1]), report.ToString());
                    return 0;
                }
                catch (Exception ex)
                {
                    report.AppendLine("FAIL " + ex.Message);
                    File.WriteAllText(Path.GetFullPath(args[1]), report.ToString());
                    return 1;
                }
            }
            if (args.Length > 1 && args[0] == "--update-ui-self-test")
            {
                StringBuilder report = new StringBuilder();
                try
                {
                    UpdateUiRegressionTests.Run(line => report.AppendLine(line), args.Length > 2 ? args[2] : null);
                    File.WriteAllText(Path.GetFullPath(args[1]), report.ToString());
                    return 0;
                }
                catch (Exception ex)
                {
                    report.AppendLine("FAIL " + ex.ToString());
                    File.WriteAllText(Path.GetFullPath(args[1]), report.ToString());
                    return 1;
                }
            }
            if (args.Length == 1 && args[0] == "--process-exit-test-child")
            {
                Thread.Sleep(10000);
                return 0;
            }
            if (args.Length > 0 && String.Equals(args[0], "--account-switch-self-test", StringComparison.OrdinalIgnoreCase))
            {
                StringBuilder report = new StringBuilder();
                try
                {
                    AccountSwitcherSelfTest.Run(line => report.AppendLine(line));
                    if (args.Length > 1) File.WriteAllText(Path.GetFullPath(args[1]), report.ToString());
                    return 0;
                }
                catch (Exception ex)
                {
                    report.AppendLine("FAIL " + ex.ToString());
                    if (args.Length > 1) File.WriteAllText(Path.GetFullPath(args[1]), report.ToString());
                    return 1;
                }
            }

            if (args.Length > 0 && String.Equals(args[0], "--update-check-test", StringComparison.OrdinalIgnoreCase))
            {
                string resultPath = args.Length > 1
                    ? Path.GetFullPath(args[1])
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update-check-result.txt");
                try
                {
                    Version assumedCurrentVersion = null;
                    if (args.Length > 2 && !Version.TryParse(args[2], out assumedCurrentVersion))
                    {
                        throw new ArgumentException("테스트 기준 버전 형식이 올바르지 않습니다: " + args[2]);
                    }
                    UpdateCheckResult result = UpdateClient.CheckLatestAsync(assumedCurrentVersion).GetAwaiter().GetResult();
                    string stagedPath = UpdateClient.DownloadAndVerifyAsync(result.Release).GetAwaiter().GetResult();
                    try { File.Delete(stagedPath); } catch { }
                    File.WriteAllText(resultPath, "PASS current=v" + result.CurrentVersionText +
                        " latest=v" + result.LatestVersionText + " available=" + result.UpdateAvailable.ToString() +
                        " asset=" + (result.Release == null ? String.Empty : result.Release.DownloadUrl) +
                        " sha256=" + (result.Release == null ? String.Empty : result.Release.Sha256) +
                        " downloadVerified=True", Encoding.UTF8);
                    return 0;
                }
                catch (Exception ex)
                {
                    File.WriteAllText(resultPath, "FAIL " + ex.ToString(), Encoding.UTF8);
                    return 1;
                }
            }

            if (args.Length > 0 && String.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
            {
                string resultPath = args.Length > 1
                    ? Path.GetFullPath(args[1])
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "self-test-result.txt");
                return SelfTest.Run(resultPath);
            }

            bool uiSmoke = args.Length > 0 && String.Equals(args[0], "--ui-smoke", StringComparison.OrdinalIgnoreCase);
            string previewPath = uiSmoke && args.Length > 1 ? Path.GetFullPath(args[1]) : null;
            string compactPreviewPath = uiSmoke && args.Length > 2 ? Path.GetFullPath(args[2]) : null;
            string responsivePreviewPath = uiSmoke && args.Length > 3 ? Path.GetFullPath(args[3]) : null;
            string maximizedPreviewPath = uiSmoke && args.Length > 4 ? Path.GetFullPath(args[4]) : null;
            string settingsPreviewPath = uiSmoke && args.Length > 5 ? Path.GetFullPath(args[5]) : null;
            string updateModalPreviewPath = uiSmoke && args.Length > 6 ? Path.GetFullPath(args[6]) : null;

            bool created = true;
            if (!uiSmoke)
            {
                // Forward shortcut activation before detaching so foreground permission is retained.
                Mutex running;
                if (Mutex.TryOpenExisting("Local\\CodexUsageMeter.Singleton", out running))
                {
                    using (running) { return ActivateRunningInstance(args); }
                }
                // Detach before acquiring the singleton, including when launched by an updater.
                try
                {
                    if (IndependentProcess.NeedsIsolation && !args.Contains("--standalone"))
                    {
                        using (Process independent = IndependentProcess.Start(Assembly.GetExecutingAssembly().Location,
                            "--standalone" + (args.Contains("--tray") || args.Contains("--widget-refresh") ? " --tray" : String.Empty) +
                            String.Concat(new[] { "--minimized", "--maximized", "--full" }.Where(args.Contains).Select(arg => " " + arg))))
                        {
                            // Older updaters observe this bootstrap PID for five seconds.
                            if (independent.WaitForExit(6500) && independent.ExitCode != 0)
                                throw new InvalidOperationException("독립 실행에 실패했습니다.");
                        }
                        return 0;
                    }
                }
                catch (Exception ex) { new FileAccountSwitchJournal().Write("independent-launch-failed", "error-type=" + ex.GetType().Name); }
                _singleInstance = new Mutex(true, "Local\\CodexUsageMeter.Singleton", out created);
                if (!created)
                {
                    _singleInstance.Dispose(); _singleInstance = null;
                    return ActivateRunningInstance(args);
                }
            }

            try
            {
                // Drawing through the graphics driver takes about 90 MB of commit and 50 to 110 MB of video memory for the
                // same picture, and no less processor time for a small window that changes once a second.
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                Application application = new Application();
                application.ShutdownMode = ShutdownMode.OnMainWindowClose;
                Window window = DashboardController.LoadWindow();
                window.ShowActivated = false;
                DashboardController controller = new DashboardController(window);
                if (!uiSmoke) controller.EnableWindowsWidgetPublishing();
                if (!uiSmoke) controller.EnableAutomaticUpdateCheck();
                if (!uiSmoke) controller.EnablePhoneRemote();
                if (!uiSmoke) controller.EnableWindowBoundsMemory();
                if (!uiSmoke && (args.Contains("--tray") || args.Contains("--widget-refresh"))) controller.StartInTray = true;
                // Restart state from a quiet update: minimized, custom-maximized and full mode come back as they were.
                if (!uiSmoke && args.Contains("--minimized")) window.WindowState = WindowState.Minimized;
                if (!uiSmoke) { controller.StartMaximized = args.Contains("--maximized"); controller.StartFull = args.Contains("--full"); }
                if (!uiSmoke)
                {
                    ChromeSubscriptionBridge.StartIfConfigured();
                    // The first attempt fails while a meter being replaced by an update still holds the port; keep retrying.
                    DispatcherTimer bridgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
                    bridgeTimer.Tick += delegate { ChromeSubscriptionBridge.StartIfConfigured(); };
                    bridgeTimer.Start();
                }
                DispatcherTimer smokeTimer = null;
                if (uiSmoke)
                {
                    smokeTimer = new DispatcherTimer();
                    smokeTimer.Interval = TimeSpan.FromSeconds(5);
                    smokeTimer.Tick += delegate
                    {
                        smokeTimer.Stop();
                        try
                        {
                            if (!String.IsNullOrWhiteSpace(previewPath))
                            {
                                controller.ApplyDesignPreview();
                                controller.SetDisplayModeForPreview(false);
                                controller.CapturePreview(previewPath);
                                if (!String.IsNullOrWhiteSpace(compactPreviewPath))
                                {
                                    controller.SetDisplayModeForPreview(true);
                                    controller.CapturePreview(compactPreviewPath);
                                }
                                if (!String.IsNullOrWhiteSpace(responsivePreviewPath))
                                {
                                    controller.SetDisplayModeForPreview(false);
                                    controller.SetWindowSizeForPreview(1280.0, 640.0);
                                    controller.CapturePreview(responsivePreviewPath);
                                }
                                if (!String.IsNullOrWhiteSpace(maximizedPreviewPath))
                                {
                                    controller.SetDisplayModeForPreview(false);
                                    controller.SetMaximizedForPreview();
                                    controller.CapturePreview(maximizedPreviewPath);
                                    controller.RestoreFromMaximizedForPreview();
                                }
                                if (!String.IsNullOrWhiteSpace(settingsPreviewPath))
                                {
                                    controller.SetDisplayModeForPreview(false);
                                    controller.ShowSettingsForPreview();
                                    controller.CapturePreview(settingsPreviewPath);
                                    controller.HideSettingsForPreview();
                                }
                                if (!String.IsNullOrWhiteSpace(updateModalPreviewPath))
                                {
                                    controller.SetDisplayModeForPreview(true);
                                    controller.ShowUpdateModalForPreview();
                                    controller.CapturePreview(updateModalPreviewPath);
                                }
                            }
                        }
                        finally
                        {
                            controller.RequestCloseForSmoke();
                        }
                    };
                    smokeTimer.Start();
                }
                using (SingleInstanceActivation activation = uiSmoke ? null :
                    new SingleInstanceActivation(SingleInstanceActivation.DefaultScope, controller.ShowWindow, controller.RefreshFromWindowsWidget,
                        controller.InstallUpdateQuietly))
                {
                    RunMainWindow(application, window, controller.StartInTray, controller.InitializeInTray);
                }
                controller.Dispose();
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("앱을 시작하지 못했습니다.\n\n" + ex.Message,
                    "Codex 사용량 미터기", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
            finally
            {
                ChromeSubscriptionBridge.Stop();
                if (_singleInstance != null)
                {
                    try { _singleInstance.ReleaseMutex(); } catch { }
                    _singleInstance.Dispose();
                }
            }
        }

        private static int ActivateRunningInstance(string[] args)
        {
            if (args.Contains("--widget-refresh"))
                return SingleInstanceActivation.Request(SingleInstanceActivation.DefaultScope, 6000, true) ? 0 : 1;
            if (args.Contains("--tray")) return 0;
            if (SingleInstanceActivation.Request(SingleInstanceActivation.DefaultScope, 6000)) return 0;
            MessageBox.Show("실행 중인 미터기가 창 열기 요청에 응답하지 않았습니다.\n\n이전 버전이 켜져 있다면 내장 업데이트로 업데이트한 뒤 다시 눌러 주세요.",
                "Codex 사용량 미터기", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }

        internal static void RunMainWindow(Application application, Window window, bool tray, Action initialize)
        {
            if (tray)
            {
                application.MainWindow = window;
                new WindowInteropHelper(window).EnsureHandle();
                initialize();
                application.Run();
            }
            else application.Run(window);
        }
    }

    internal sealed class AccountState
    {
        public int Number;
        public int Position;
        public string Label;
        public IUsageAccount Client;
        public AccountSnapshot LastSnapshot;
        public int CalendarMonthOffset;
        public int QuotaGroupIndex;
    }

    internal sealed class AccountView
    {
        public string Label;
        public IUsageAccount Client;
        public AccountState State;
        public Border Container;
        public Border CompactContainer;
        public TextBlock TitleText;
        public TextBlock CompactTitleText;
        public TextBlock BadgeText;
        public TextBlock CompactBadgeText;
        public TextBlock Identity;
        public Button LoginButton;
        public FrameworkElement[] UsageExtras;
        public TextBlock LifetimeLabel;
        public TextBlock PeakLabel;
        public TextBlock StreakLabel;
        public Button CodexLoginButton;
        public Button CompactCodexLoginButton;
        public Button LogoutButton;
        public TextBlock PrimaryName;
        public TextBlock PrimaryValue;
        public Button CompactLoginButton;
        public ProgressBar PrimaryBar;
        public ProgressBar PrimaryPaceBar;
        public TextBlock PrimaryPace;
        public ProgressBar PrimaryTimeBar;
        public TextBlock PrimaryReset;
        public TextBlock PrimaryRemaining;
        public TextBlock SecondaryName;
        public TextBlock SecondaryValue;
        public ProgressBar SecondaryBar;
        public ProgressBar SecondaryPaceBar;
        public TextBlock SecondaryPace;
        public ProgressBar SecondaryTimeBar;
        public TextBlock SecondaryReset;
        public TextBlock SecondaryRemaining;
        public TextBlock ResetCreditsValue;
        public TextBlock ResetCreditsDetail;
        public TextBlock SubscriptionValue;
        public TextBlock CompactSubscriptionValue;
        public TextBlock LifetimeValue;
        public TextBlock PeakValue;
        public TextBlock StreakValue;
        public TextBlock LongestTurnValue;
        public TextBlock CalendarTitle;
        public Button CalendarPreviousButton;
        public Button CalendarNextButton;
        public TextBlock WeeklyUsageValue;
        public UniformGrid WeeklyUsageGrid;
        public UniformGrid UsageGrid;
        public TextBlock UsageEmpty;
        public TextBlock Status;
        public AccountSnapshot LastSnapshot;
        public string HistoryAccountKey;
        public int CalendarMonthOffset;
        public int CalendarDetailLevel = -1;
        public System.Windows.Shapes.Path CompactPrimaryRing;
        public ProgressBar CompactPrimaryTimeBar;
        public TextBlock CompactPrimaryTimeValue;
        public System.Windows.Shapes.Path CompactPrimaryRecommendationRing;
        public System.Windows.Shapes.Path CompactSecondaryRing;
        public ProgressBar CompactSecondaryTimeBar;
        public TextBlock CompactSecondaryTimeValue;
        public System.Windows.Shapes.Path CompactSecondaryRecommendationRing;
        public TextBlock CompactPaceValue;
    }

    internal sealed class DashboardController : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private sealed class PerformanceDisplayItem
        {
            public string Key;
            public string Name;
            public string Value;
            public ReadingText Detail;
            public SystemHistoryMetric Metric;
            public double Percent;
            public string Accent;
        }

        private sealed class PerformanceCardView
        {
            public Border Card;
            public HistoryTarget Target;
            public TextBlock Name;
            public TextBlock Value;
            public ReadingLine Detail;
            public ProgressBar Bar;
            public Canvas GraphCanvas;
            public System.Windows.Shapes.Path Graph;
            // What the graph shows now.
            public double[] Drawn;
            public double DrawnWidth;
        }

        internal sealed class FontTarget
        {
            public DependencyObject Element;
            public double BaseSize;
        }

        private readonly Window _window;
        private readonly AccountView _account1;
        private readonly AccountView _account2;
        private readonly List<AccountState> _accounts;
        private readonly string _accountsRoot;
        private readonly AccountSwitcher _accountSwitcher;
        private readonly SystemMonitor _systemMonitor;
        private readonly SystemHistory _systemHistory = new SystemHistory();
        private readonly DispatcherTimer _systemTimer;
        private readonly DispatcherTimer _accountTimer;
        private readonly ResumeRefreshScheduler _resumeRefresh;
        private readonly Button _refreshButton;
        private readonly Button _hideButton;
        private readonly Button _topmostButton;
        private readonly Button _settingsButton;
        private readonly Button _maximizeButton;
        private readonly Button _closeButton;
        private readonly Border _titleBar;
        private readonly Border _expandedShell;
        private readonly Grid _expandedLayout;
        private readonly Grid _compactLayout;
        private readonly Button _compactModeButton;
        private readonly Button _expandedModeButton;
        private readonly Button _compactRefreshButton;
        private readonly Button _compactHideButton;
        private readonly Button _compactTopmostButton;
        private readonly Button _compactSettingsButton;
        private readonly Button _compactMaximizeButton;
        private readonly Button _compactCloseButton;
        private readonly Border _compactTitleBar;
        private readonly Border _compactShell;
        private readonly CheckBox _autostartCheckBox;
        private readonly CheckBox _startInTrayCheckBox;
        private readonly CheckBox _trayUsageCheckBox;
        private readonly ComboBox _trayAccountComboBox;
        private readonly ComboBox _trayLimitComboBox;
        private readonly StackPanel _trayUsageOptions;
        private TrayUsageSettings _trayUsageSettings;
        private TrayUsageIcon _trayUsageIcon;
        private bool _settingTrayUsage = true;
        private PhoneRemoteSettings _phoneRemote;
        private WindowsWidgetBridge _windowsWidgetBridge;
        private WindowsWidgetRenderer _windowsWidgetRenderer;
        private Dictionary<string, List<WindowsWidgetPage>> _widgetPages;
        private SystemSnapshot _lastSystemSnapshot;
        // The devices the performance cards were last built for.
        private SystemHistoryMetrics _performanceDevices;
        private DateTime _lastWidgetPublishUtc;
        // Not a clock time: setting the clock back must not stop the checks.
        private readonly System.Diagnostics.Stopwatch _widgetCheck = new System.Diagnostics.Stopwatch();
        private bool _editingLayout;
        internal bool StartInTray, StartMaximized, StartFull;
        private bool _windowInitialized;
        private const string WarningColor = "#FCD34D";
        private const string PendingText = "연결 확인 중…";
        private readonly TextBlock _footerStatus;
        private readonly System.Windows.Shapes.Ellipse _footerStatusDot;
        private readonly System.Windows.Shapes.Ellipse _compactFooterStatusDot;
        private readonly UniformGrid _performanceItemsPanel;
        private readonly TextBlock _performanceCountText;
        private readonly TextBlock _systemStatus;
        private readonly TextBlock _compactAccount1Identity;
        private readonly TextBlock _compactAccount1PrimaryValue;
        private readonly TextBlock _compactAccount1SecondaryValue;
        private readonly TextBlock _compactAccount1ResetValue;
        private readonly TextBlock _compactAccount2Identity;
        private readonly TextBlock _compactAccount2PrimaryValue;
        private readonly TextBlock _compactAccount2SecondaryValue;
        private readonly TextBlock _compactAccount2ResetValue;
        private readonly TextBlock _compactCpuValue;
        private readonly TextBlock _compactGpuLabel;
        private readonly TextBlock _compactGpuValue;
        private readonly TextBlock _compactMemoryValue;
        private readonly TextBlock _compactDiskLabel;
        private readonly TextBlock _compactDiskValue;
        private readonly TextBlock _compactFooterStatus;
        private readonly TextBlock _compactAccountSummaryText;
        private readonly TextBlock _accountCountBadgeText;
        private readonly TextBlock _accountSummaryText;
        private readonly Grid _modalOverlay;
        private readonly ScrollViewer _modalScrollViewer;
        private readonly TextBlock _modalTitle;
        private readonly TextBlock _modalMessage;
        private readonly Border _modalCodePanel;
        private readonly Grid _modalInputPanel;
        private readonly TextBox _modalInput;
        private readonly ComboBox _modalChoice;
        private readonly Button _modalInputLinkButton;
        private Action _modalInputLinkAction;
        private readonly TextBlock _modalCode;
        private readonly Button _modalPrimaryButton;
        private readonly Button _modalSecondaryButton;
        private readonly Grid _settingsOverlay;
        private readonly Button _settingsCloseButton;
        private readonly Button _settingsDoneButton;
        private readonly Button _fontDecreaseButton;
        private readonly Button _fontResetButton;
        private readonly Button _fontIncreaseButton;
        private readonly TextBlock _fontScaleValue;
        private readonly Button _updateCheckButton;
        private readonly TextBlock _updateStatusText;
        private readonly TextBlock _appVersionValue;
        private readonly Button _accountCountDecreaseButton;
        private readonly Button _accountCountIncreaseButton;
        private readonly TextBlock _accountCountValue;
        private readonly Button _accountPagePreviousButton;
        private readonly Button _accountPageNextButton;
        private readonly TextBlock _accountPageText;
        private readonly Button _compactAccountPageButton;
        private readonly TextBlock _modalBadgeText;
        private readonly System.Windows.Shapes.Path _windowResizeGrip;
        private readonly Forms.NotifyIcon _trayIcon;
        private readonly Dictionary<string, PerformanceCardView> _performanceCards;
        private readonly Dictionary<string, Queue<double>> _performanceHistory;
        private readonly List<FontTarget> _fontTargets;
        private readonly HashSet<DependencyObject> _fontTargetElements;
        private bool _sampling;
        private bool _refreshing;
        private readonly SemaphoreSlim _accountOperationGate = new SemaphoreSlim(1, 1);
        private bool _settingAutostart;
        private bool _updateChecking;
        private Button _updateAvailableButton, _compactUpdateAvailableButton;
        private DispatcherTimer _updateTimer;
        private bool _automaticUpdateCheck;
        private UpdateCheckResult _pendingAutoInstall;
        private string _stagedAutoInstallPath, _stagedAutoInstallVersion;
        private int _externalLoginsPending;
        private string _updateIdleStatus = "자동 확인 대기 중";
        private bool _notificationRefreshPending;
        private bool _switchingAccount;
        private bool _disposed;
        private bool _compactMode;
        private bool _displayModeInitialized;
        internal const double DefaultCompactWidth = 476.0, DefaultCompactHeight = 1032.0;
        private double _compactWidth = DefaultCompactWidth;
        private double _compactHeight = DefaultCompactHeight;
        // The widget on its side. Its window takes the monitor's width up to this default.
        internal const double DefaultLandscapeWidth = 1920.0, DefaultLandscapeHeight = 420.0;
        private bool _widgetLandscape;
        private double _landscapeWidth, _landscapeHeight;
        private Rect? _landscapeBounds;
        private double _expandedWidth;
        private double _expandedHeight;
        private Rect? _compactBounds, _expandedBounds;
        private DispatcherTimer _boundsSaveTimer;
        private double _fontScale = 1.5;
        private string _performanceSignature;
        private double _performanceTitleSize;
        private int _accountCount = 2;
        private int _accountPage;
        private int? _activeCodexAccountNumber;
        private int? _activeClaudeAccountNumber;
        private readonly ClaudeCodeSwitcher _claudeCodeSwitcher;
        private bool _customMaximized;
        private bool _handlingNativeMaximize;
        private Rect _restoreBounds;
        private HwndSource _windowSource;
        private Action _modalPrimaryAction;
        private Action _modalSecondaryAction;
        private LayoutSettings _layouts;
        private int[] _accountOrder;
        private StackPanel _accountOrderList;
        private DashboardLayoutView _layoutView;
        private readonly UsageHistoryStore _usageHistory;

        public DashboardController(Window window)
        {
            _window = window;
            ChromeSubscriptionBridge.Changed += ChromeSubscriptionChanged;
            string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _accountsRoot = Path.Combine(localData, "CodexUsageMeter", "accounts");
            _usageHistory = new UsageHistoryStore(Path.Combine(localData, "CodexUsageMeter", "usage-history"));
            string defaultCodexHome = CodexLocator.DefaultHome;
            _accounts = new List<AccountState>();
            IAccountSwitchJournal switchJournal = new FileAccountSwitchJournal();
            _accountSwitcher = new AccountSwitcher(defaultCodexHome, _accountsRoot,
                new CodexDesktopLifecycle(switchJournal), switchJournal,
                number => _accounts.Any(state => state.Number == number && state.Client.Provider.Id == "codex"));
            _claudeCodeSwitcher = new ClaudeCodeSwitcher(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), switchJournal);

            _account1 = CreateAccountView(1, "계정 1", null);
            _account2 = CreateAccountView(2, "계정 2", null);

            _refreshButton = Find<Button>("RefreshButton");
            _hideButton = Find<Button>("HideButton");
            _topmostButton = Find<Button>("TopmostButton");
            _settingsButton = Find<Button>("SettingsButton");
            _maximizeButton = Find<Button>("MaximizeButton");
            _closeButton = Find<Button>("CloseButton");
            _titleBar = Find<Border>("TitleBar");
            _expandedShell = Find<Border>("ExpandedShell");
            _expandedLayout = Find<Grid>("ExpandedLayout");
            _compactLayout = Find<Grid>("CompactLayout");
            _compactModeButton = Find<Button>("CompactModeButton");
            _expandedModeButton = Find<Button>("ExpandedModeButton");
            _compactRefreshButton = Find<Button>("CompactRefreshButton");
            _compactHideButton = Find<Button>("CompactHideButton");
            _compactTopmostButton = Find<Button>("CompactTopmostButton");
            _compactSettingsButton = Find<Button>("CompactSettingsButton");
            _compactMaximizeButton = Find<Button>("CompactMaximizeButton");
            _compactCloseButton = Find<Button>("CompactCloseButton");
            _compactTitleBar = Find<Border>("CompactTitleBar");
            _compactShell = Find<Border>("CompactShell");
            _autostartCheckBox = Find<CheckBox>("AutostartCheckBox");
            _startInTrayCheckBox = Find<CheckBox>("StartInTrayCheckBox");
            _trayUsageCheckBox = Find<CheckBox>("TrayUsageCheckBox");
            _trayAccountComboBox = Find<ComboBox>("TrayAccountComboBox");
            _trayLimitComboBox = Find<ComboBox>("TrayLimitComboBox");
            _trayUsageOptions = Find<StackPanel>("TrayUsageOptions");
            _footerStatus = Find<TextBlock>("FooterStatus");
            _footerStatusDot = Find<System.Windows.Shapes.Ellipse>("FooterStatusDot");
            _compactFooterStatusDot = Find<System.Windows.Shapes.Ellipse>("CompactFooterStatusDot");
            _performanceItemsPanel = Find<UniformGrid>("PerformanceItemsPanel");
            _performanceCountText = Find<TextBlock>("PerformanceCountText");
            _systemStatus = Find<TextBlock>("SystemStatus");
            _compactAccount1Identity = Find<TextBlock>("CompactAccount1Identity");
            _compactAccount1PrimaryValue = Find<TextBlock>("CompactAccount1PrimaryValue");
            _compactAccount1SecondaryValue = Find<TextBlock>("CompactAccount1SecondaryValue");
            _compactAccount1ResetValue = Find<TextBlock>("CompactAccount1ResetValue");
            _compactAccount2Identity = Find<TextBlock>("CompactAccount2Identity");
            _compactAccount2PrimaryValue = Find<TextBlock>("CompactAccount2PrimaryValue");
            _compactAccount2SecondaryValue = Find<TextBlock>("CompactAccount2SecondaryValue");
            _compactAccount2ResetValue = Find<TextBlock>("CompactAccount2ResetValue");
            _compactCpuValue = Find<TextBlock>("CompactCpuValue");
            _compactGpuLabel = Find<TextBlock>("CompactGpuLabel");
            _compactGpuValue = Find<TextBlock>("CompactGpuValue");
            _compactMemoryValue = Find<TextBlock>("CompactMemoryValue");
            _compactDiskLabel = Find<TextBlock>("CompactDiskLabel");
            _compactDiskValue = Find<TextBlock>("CompactDiskValue");
            _compactFooterStatus = Find<TextBlock>("CompactFooterStatus");
            _compactAccountSummaryText = Find<TextBlock>("CompactAccountSummaryText");
            _accountCountBadgeText = Find<TextBlock>("AccountCountBadgeText");
            _accountSummaryText = Find<TextBlock>("AccountSummaryText");
            _modalOverlay = Find<Grid>("ModalOverlay");
            _modalScrollViewer = Find<ScrollViewer>("ModalScrollViewer");
            _modalTitle = Find<TextBlock>("ModalTitle");
            _modalBadgeText = Find<TextBlock>("ModalBadgeText");
            _modalMessage = Find<TextBlock>("ModalMessage");
            _modalCodePanel = Find<Border>("ModalCodePanel");
            _modalInputPanel = Find<Grid>("ModalInputPanel");
            _modalInput = Find<TextBox>("ModalInput");
            _modalChoice = Find<ComboBox>("ModalChoice");
            _modalInputLinkButton = Find<Button>("ModalInputLinkButton");
            _modalInputLinkButton.Click += delegate { if (_modalInputLinkAction != null) _modalInputLinkAction(); };
            _modalCode = Find<TextBlock>("ModalCode");
            _modalPrimaryButton = Find<Button>("ModalPrimaryButton");
            _modalSecondaryButton = Find<Button>("ModalSecondaryButton");
            _settingsOverlay = Find<Grid>("SettingsOverlay");
            _settingsCloseButton = Find<Button>("SettingsCloseButton");
            _settingsDoneButton = Find<Button>("SettingsDoneButton");
            _fontDecreaseButton = Find<Button>("FontDecreaseButton");
            _fontResetButton = Find<Button>("FontResetButton");
            _fontIncreaseButton = Find<Button>("FontIncreaseButton");
            _fontScaleValue = Find<TextBlock>("FontScaleValue");
            _updateCheckButton = Find<Button>("UpdateCheckButton");
            _updateAvailableButton = Find<Button>("UpdateAvailableButton");
            _compactUpdateAvailableButton = Find<Button>("CompactUpdateAvailableButton");
            _updateStatusText = Find<TextBlock>("UpdateStatusText");
            _appVersionValue = Find<TextBlock>("AppVersionValue");
            _accountCountDecreaseButton = Find<Button>("AccountCountDecreaseButton");
            _accountCountIncreaseButton = Find<Button>("AccountCountIncreaseButton");
            _accountCountValue = Find<TextBlock>("AccountCountValue");
            _accountOrderList = Find<StackPanel>("AccountOrderList");
            _accountPagePreviousButton = Find<Button>("AccountPagePreviousButton");
            _accountPageNextButton = Find<Button>("AccountPageNextButton");
            _accountPageText = Find<TextBlock>("AccountPageText");
            _compactAccountPageButton = Find<Button>("CompactAccountPageButton");
            _windowResizeGrip = Find<System.Windows.Shapes.Path>("WindowResizeGrip");

            _performanceCards = new Dictionary<string, PerformanceCardView>(StringComparer.OrdinalIgnoreCase);
            _performanceHistory = new Dictionary<string, Queue<double>>(StringComparer.OrdinalIgnoreCase);
            _fontTargets = new List<FontTarget>();
            _fontTargetElements = new HashSet<DependencyObject>();

            _systemMonitor = new SystemMonitor();
            ConnectSystemHistory();
            _systemTimer = new DispatcherTimer();
            _systemTimer.Interval = TimeSpan.FromSeconds(1);
            _systemTimer.Tick += SystemTimerTick;
            _accountTimer = new DispatcherTimer();
            _accountTimer.Interval = TimeSpan.FromSeconds(60);
            _accountTimer.Tick += AccountTimerTick;

            _refreshButton.Click += RefreshButtonClick;
            _hideButton.Click += HideButtonClick;
            _topmostButton.Click += TopmostButtonClick;
            _settingsButton.Click += SettingsButtonClick;
            _maximizeButton.Click += MaximizeButtonClick;
            _closeButton.Click += CloseButtonClick;
            _titleBar.MouseLeftButtonDown += TitleBarMouseLeftButtonDown;
            _compactModeButton.Click += delegate { SetDisplayMode(true); };
            _expandedModeButton.Click += delegate { SetDisplayMode(false); };
            _compactRefreshButton.Click += RefreshButtonClick;
            _compactHideButton.Click += HideButtonClick;
            _compactTopmostButton.Click += TopmostButtonClick;
            _compactSettingsButton.Click += SettingsButtonClick;
            _compactMaximizeButton.Click += MaximizeButtonClick;
            _compactCloseButton.Click += CloseButtonClick;
            _compactTitleBar.MouseLeftButtonDown += TitleBarMouseLeftButtonDown;
            _autostartCheckBox.Checked += AutostartChanged;
            _autostartCheckBox.Unchecked += AutostartChanged;
            _startInTrayCheckBox.Checked += StartInTrayChanged;
            _startInTrayCheckBox.Unchecked += StartInTrayChanged;
            _trayUsageCheckBox.Checked += TrayUsageChanged;
            _trayUsageCheckBox.Unchecked += TrayUsageChanged;
            _trayAccountComboBox.SelectionChanged += TrayUsageChanged;
            _trayLimitComboBox.SelectionChanged += TrayUsageChanged;
            _settingsCloseButton.Click += SettingsCloseButtonClick;
            _settingsDoneButton.Click += SettingsCloseButtonClick;
            // Only the dimmed backdrop itself closes the settings; clicks inside the panel carry another source.
            _settingsOverlay.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (!Object.ReferenceEquals(e.OriginalSource, _settingsOverlay)) return;
                _settingsOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            };
            _fontDecreaseButton.Click += FontDecreaseButtonClick;
            _fontResetButton.Click += FontResetButtonClick;
            _fontIncreaseButton.Click += FontIncreaseButtonClick;
            _updateCheckButton.Click += UpdateCheckButtonClick;
            _updateAvailableButton.Click += UpdateCheckButtonClick;
            _compactUpdateAvailableButton.Click += UpdateCheckButtonClick;
            Find<Button>("WindowsWidgetInstallButton").Click += WindowsWidgetInstallClick;
            _accountCountDecreaseButton.Click += AccountCountDecreaseButtonClick;
            _accountCountIncreaseButton.Click += AccountCountIncreaseButtonClick;
            _accountPagePreviousButton.Click += AccountPagePreviousButtonClick;
            _accountPageNextButton.Click += AccountPageNextButtonClick;
            _compactAccountPageButton.Click += CompactAccountPageButtonClick;
            _account1.LoginButton.Click += Account1LoginClick;
            _account2.LoginButton.Click += Account2LoginClick;
            _account1.CompactLoginButton.Click += Account1LoginClick;
            _account2.CompactLoginButton.Click += Account2LoginClick;
            _account1.CodexLoginButton.Click += Account1CodexLoginClick;
            _account2.CodexLoginButton.Click += Account2CodexLoginClick;
            _account1.CompactCodexLoginButton.Click += Account1CodexLoginClick;
            _account2.CompactCodexLoginButton.Click += Account2CodexLoginClick;
            _account1.LogoutButton.Click += Account1LogoutClick;
            _account2.LogoutButton.Click += Account2LogoutClick;
            _account1.CalendarPreviousButton.Click += delegate { ChangeCalendarMonth(_account1, -1); };
            _account1.CalendarNextButton.Click += delegate { ChangeCalendarMonth(_account1, 1); };
            _account2.CalendarPreviousButton.Click += delegate { ChangeCalendarMonth(_account2, -1); };
            _account2.CalendarNextButton.Click += delegate { ChangeCalendarMonth(_account2, 1); };
            _window.Loaded += WindowLoaded;
            _window.SourceInitialized += WindowSourceInitialized;
            _window.StateChanged += WindowStateChanged;
            _window.SizeChanged += WindowSizeChanged;
            _window.Closing += WindowClosing;
            _window.KeyDown += WindowKeyDown;
            _modalPrimaryButton.Click += ModalPrimaryClick;
            _modalSecondaryButton.Click += ModalSecondaryClick;
            Find<Button>("ModalCloseButton").Click += delegate { HideModal(); };
            PowerHoldButton.ScreenOff(Find<Button>("ScreenOffButton"), Find<TextBlock>("ScreenOffLabel"), Find<TextBlock>("ScreenOffHint"), true, TurnOffScreen);
            PowerHoldButton.ScreenOff(Find<Button>("CompactScreenOffButton"), Find<TextBlock>("CompactScreenOffLabel"), Find<TextBlock>("CompactScreenOffHint"), false, TurnOffScreen);
            PowerHoldButton.Sleep(Find<Button>("SleepButton"), Find<TextBlock>("SleepLabel"), Find<TextBlock>("SleepHint"), true, StartSleep);
            PowerHoldButton.Sleep(Find<Button>("CompactSleepButton"), Find<TextBlock>("CompactSleepLabel"), Find<TextBlock>("CompactSleepHint"), false, StartSleep);
            _phoneRemote = new PhoneRemoteSettings(_window, PhoneRemoteStore.User(), SetFooterText, TurnOffScreen, StartSleep, PowerActions.TurnOnScreen,
                () => StartPower(PowerActions.Restart, "다시 시작"), () => StartPower(PowerActions.ShutDown, "컴퓨터 종료"));

            _layouts = LayoutSettingsStore.Load();
            _layoutView = new DashboardLayoutView(_window);
            _widgetLandscape = UserSettings.LoadWidgetLandscape();
            CheckBox landscapeCheckBox = Find<CheckBox>("WidgetLandscapeCheckBox");
            landscapeCheckBox.IsChecked = _widgetLandscape;
            landscapeCheckBox.Click += delegate { SetWidgetLandscape(landscapeCheckBox.IsChecked == true); };
            Find<Button>("LayoutEditButton").Click += delegate { EditLayout(); };
            foreach (Border bar in new[] { _titleBar, _compactTitleBar })
            {
                ContextMenu menu = new ContextMenu();
                MenuItem edit = new MenuItem { Header = "배치 편집" };
                edit.Click += delegate { EditLayout(); };
                menu.Items.Add(edit); bar.ContextMenu = menu;
            }
            _trayUsageSettings = UserSettings.LoadTrayUsage();
            _trayUsageCheckBox.IsChecked = _trayUsageSettings.Enabled;
            _trayLimitComboBox.SelectedIndex = _trayUsageSettings.Secondary ? 1 : 0;
            _trayUsageOptions.IsEnabled = _trayUsageSettings.Enabled;
            _accountOrder = AccountOrder.Parse(UserSettings.LoadAccountOrder());
            ApplyAccountCount(UserSettings.LoadAccountCount(), false);

            _trayIcon = CreateTrayIcon();
            _trayUsageIcon = new TrayUsageIcon(_trayIcon, delegate { _window.Dispatcher.BeginInvoke(new Action(ShowWindow)); });
            UpdateTrayUsage();
            _trayIcon.Visible = true;
            _resumeRefresh = new ResumeRefreshScheduler(_window.Dispatcher,
                delegate { return _refreshing || _switchingAccount; },
                delegate { return RefreshAccountsAsync(); }, TimeSpan.FromSeconds(5));
        }

        public static Window LoadWindow()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            using (Stream stream = assembly.GetManifestResourceStream("CodexUsageMeter.Dashboard.xaml"))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("내장 UI 리소스를 찾지 못했습니다.");
                }
                Window window = XamlReader.Load(stream) as Window;
                if (window == null)
                {
                    throw new InvalidOperationException("UI 리소스를 읽지 못했습니다.");
                }
                DarkTheme.Apply(window);
                AddTextOutline((TextBlock)window.FindName("CompactNetworkDownValue"));
                AddTextOutline((TextBlock)window.FindName("CompactNetworkUpValue"));
                AddHistoryTargets(window);
                WindowChrome.SetWindowChrome(window, new WindowChrome {
                    CaptionHeight = 0.0,
                    ResizeBorderThickness = new Thickness(0.0),
                    GlassFrameThickness = new Thickness(0.0),
                    CornerRadius = new CornerRadius(0.0),
                    UseAeroCaptionButtons = false
                });
                using (Stream iconStream = assembly.GetManifestResourceStream("CodexUsageMeter.AppIcon.png"))
                {
                    if (iconStream == null)
                    {
                        throw new InvalidOperationException("내장 앱 아이콘을 찾지 못했습니다.");
                    }
                    BitmapFrame iconFrame = BitmapFrame.Create(iconStream, BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad);
                    iconFrame.Freeze();
                    window.Icon = iconFrame;
                }
                return window;
            }
        }

        private AccountView CreateAccountView(int number, string label, IUsageAccount client)
        {
            string prefix = "Account" + number.ToString();
            AccountView view = new AccountView();
            view.Label = label;
            view.Client = client;
            view.Container = Find<Border>(prefix + "Card");
            view.CompactContainer = Find<Border>("Compact" + prefix + "Card");
            view.TitleText = Find<TextBlock>(prefix + "TitleText");
            view.CompactTitleText = Find<TextBlock>("Compact" + prefix + "TitleText");
            view.BadgeText = Find<TextBlock>(prefix + "BadgeText");
            view.CompactBadgeText = Find<TextBlock>("Compact" + prefix + "BadgeText");
            view.Identity = Find<TextBlock>(prefix + "Identity");
            view.LoginButton = Find<Button>(prefix + "LoginButton");
            view.CodexLoginButton = Find<Button>(prefix + "CodexLoginButton");
            view.CompactCodexLoginButton = Find<Button>("Compact" + prefix + "CodexLoginButton");
            view.LogoutButton = Find<Button>(prefix + "LogoutButton");
            Find<Button>(prefix + "HistoryButton").Click += delegate { ShowUsageHistory(view, false); };
            Find<Button>("Compact" + prefix + "HistoryButton").Click += delegate { ShowUsageHistory(view, true); };
            foreach (string bar in new[] { prefix, "Compact" + prefix })
            {
                Find<Button>(bar + "QuotaGroupPrevious").Click += delegate { ShiftQuotaGroup(view, -1); };
                Find<Button>(bar + "QuotaGroupNext").Click += delegate { ShiftQuotaGroup(view, 1); };
            }
            view.PrimaryName = Find<TextBlock>(prefix + "PrimaryName");
            view.PrimaryValue = Find<TextBlock>(prefix + "PrimaryValue");
            view.CompactLoginButton = Find<Button>("Compact" + prefix + "LoginButton");
            view.PrimaryBar = Find<ProgressBar>(prefix + "PrimaryBar");
            view.PrimaryPaceBar = Find<ProgressBar>(prefix + "PrimaryPaceBar");
            view.PrimaryPace = Find<TextBlock>(prefix + "PrimaryPace");
            view.PrimaryTimeBar = Find<ProgressBar>(prefix + "PrimaryTimeBar");
            view.PrimaryReset = Find<TextBlock>(prefix + "PrimaryReset");
            view.PrimaryRemaining = Find<TextBlock>(prefix + "PrimaryRemaining");
            view.SecondaryName = Find<TextBlock>(prefix + "SecondaryName");
            view.SecondaryValue = Find<TextBlock>(prefix + "SecondaryValue");
            view.SecondaryBar = Find<ProgressBar>(prefix + "SecondaryBar");
            view.SecondaryPaceBar = Find<ProgressBar>(prefix + "SecondaryPaceBar");
            view.SecondaryPace = Find<TextBlock>(prefix + "SecondaryPace");
            view.SecondaryTimeBar = Find<ProgressBar>(prefix + "SecondaryTimeBar");
            view.SecondaryReset = Find<TextBlock>(prefix + "SecondaryReset");
            view.SecondaryRemaining = Find<TextBlock>(prefix + "SecondaryRemaining");
            view.ResetCreditsValue = Find<TextBlock>(prefix + "ResetCreditsValue");
            view.ResetCreditsDetail = Find<TextBlock>(prefix + "ResetCreditsDetail");
            view.SubscriptionValue = Find<TextBlock>(prefix + "SubscriptionValue");
            view.CompactSubscriptionValue = Find<TextBlock>("Compact" + prefix + "SubscriptionValue");
            view.LifetimeValue = Find<TextBlock>(prefix + "LifetimeValue");
            view.PeakValue = Find<TextBlock>(prefix + "PeakValue");
            view.StreakValue = Find<TextBlock>(prefix + "StreakValue");
            view.LongestTurnValue = Find<TextBlock>(prefix + "LongestTurnValue");
            view.CalendarTitle = Find<TextBlock>(prefix + "CalendarTitle");
            view.CalendarPreviousButton = Find<Button>(prefix + "CalendarPreviousButton");
            view.CalendarNextButton = Find<Button>(prefix + "CalendarNextButton");
            view.WeeklyUsageValue = Find<TextBlock>(prefix + "WeeklyUsageValue");
            view.WeeklyUsageGrid = Find<UniformGrid>(prefix + "WeeklyUsageGrid");
            view.UsageGrid = Find<UniformGrid>(prefix + "UsageGrid");
            view.UsageGrid.SizeChanged += delegate { RefreshCalendarDetailIfNeeded(view); };
            view.UsageEmpty = Find<TextBlock>(prefix + "UsageEmpty");
            view.Status = Find<TextBlock>(prefix + "Status");
            string compactPrefix = "Compact" + prefix;
            view.CompactPrimaryRing = Find<System.Windows.Shapes.Path>(compactPrefix + "PrimaryRing");
            view.CompactPrimaryTimeBar = Find<ProgressBar>(compactPrefix + "PrimaryTimeBar");
            view.CompactPrimaryTimeValue = Find<TextBlock>(compactPrefix + "PrimaryTimeValue");
            view.CompactPrimaryRecommendationRing = Find<System.Windows.Shapes.Path>(compactPrefix + "PrimaryRecommendationRing");
            view.CompactSecondaryRing = Find<System.Windows.Shapes.Path>(compactPrefix + "SecondaryRing");
            view.CompactSecondaryTimeBar = Find<ProgressBar>(compactPrefix + "SecondaryTimeBar");
            view.CompactSecondaryTimeValue = Find<TextBlock>(compactPrefix + "SecondaryTimeValue");
            view.CompactSecondaryRecommendationRing = Find<System.Windows.Shapes.Path>(compactPrefix + "SecondaryRecommendationRing");
            view.CompactPaceValue = Find<TextBlock>(compactPrefix + "PaceValue");
            view.LifetimeLabel = (TextBlock)((Panel)view.LifetimeValue.Parent).Children[0];
            view.PeakLabel = (TextBlock)((Panel)view.PeakValue.Parent).Children[0];
            view.StreakLabel = (TextBlock)((Panel)view.StreakValue.Parent).Children[0];
            view.UsageExtras = new FrameworkElement[] {
                AccountExtraBorder(view.ResetCreditsValue), AccountExtraBorder(view.LifetimeValue),
                AccountExtraBorder(view.PeakValue), AccountExtraBorder(view.StreakValue),
                (FrameworkElement)LogicalTreeHelper.GetParent(LogicalTreeHelper.GetParent(view.CalendarTitle))
            };
            foreach (TextBlock link in new[] { view.SubscriptionValue, view.CompactSubscriptionValue })
            {
                link.Cursor = Cursors.Hand; link.Focusable = true; link.TextDecorations = TextDecorations.Underline;
                link.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) { e.Handled = true; ConnectWebSubscription(view); };
                link.KeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.Key == Key.Enter || e.Key == Key.Space) { e.Handled = true; ConnectWebSubscription(view); }
                };
                System.Windows.Automation.AutomationProperties.SetHelpText(link, "웹 계정에 연결하여 구독 날짜를 자동 확인합니다.");
            }
            return view;
        }

        private static FrameworkElement AccountExtraBorder(DependencyObject child)
        {
            DependencyObject parent = LogicalTreeHelper.GetParent(child);
            while (parent != null && !(parent is Border)) parent = LogicalTreeHelper.GetParent(parent);
            return (FrameworkElement)parent;
        }

        private T Find<T>(string name) where T : FrameworkElement
        {
            T element = _window.FindName(name) as T;
            if (element == null)
            {
                throw new InvalidOperationException("UI 요소를 찾지 못했습니다: " + name);
            }
            return element;
        }

        private Forms.NotifyIcon CreateTrayIcon()
        {
            Forms.NotifyIcon icon = new Forms.NotifyIcon();
            using (Stream iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CodexUsageMeter.AppIcon.ico"))
            {
                if (iconStream == null)
                {
                    throw new InvalidOperationException("내장 트레이 아이콘을 찾지 못했습니다.");
                }
                icon.Icon = new System.Drawing.Icon(iconStream);
            }
            icon.Text = "Codex 사용량 미터기";
            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            Forms.ToolStripMenuItem openItem = new Forms.ToolStripMenuItem("열기");
            Forms.ToolStripMenuItem exitItem = new Forms.ToolStripMenuItem("종료");
            openItem.Click += delegate { _window.Dispatcher.BeginInvoke(new Action(ShowWindow)); };
            exitItem.Click += delegate { _window.Dispatcher.BeginInvoke(new Action(ExitApplication)); };
            menu.Items.Add(openItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(exitItem);
            icon.ContextMenuStrip = menu;
            return icon;
        }

        private async void WindowLoaded(object sender, RoutedEventArgs e)
        {
            if (_windowInitialized) return;
            _windowInitialized = true;
            CaptureFontTargets(_window.Content as DependencyObject);
            ApplyFontScale(UserSettings.LoadFontScale(), false);
            _settingAutostart = true;
            try
            {
                bool autostartEnabled = AutoStartManager.IsEnabled();
                _autostartCheckBox.IsChecked = autostartEnabled;
                _startInTrayCheckBox.IsChecked = UserSettings.LoadStartInTray();
                if (autostartEnabled)
                {
                    AutoStartManager.SetEnabled(true);
                }
            }
            finally
            {
                _settingAutostart = false;
            }
            ApplyTopmostState(UserSettings.LoadTopmost(), false);
            SetDisplayMode(!StartFull);
            if (StartMaximized && _window.WindowState != WindowState.Minimized) ApplyCustomMaximize();
            _systemTimer.Start();
            _accountTimer.Start();
            if (_automaticUpdateCheck)
            {
                _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
                _updateTimer.Tick += delegate { AutomaticUpdateCheckAsync(); };
                _updateTimer.Start();
                AutomaticUpdateCheckAsync();
            }
            await RefreshSystemAsync();
            await RefreshAccountsAsync();
        }

        internal void InitializeInTray() { WindowLoaded(null, null); }

        private void SetWidgetLandscape(bool landscape)
        {
            if (_compactMode) SetDisplayMode(true, landscape);
            else { _widgetLandscape = landscape; _layoutView.SetLandscape(landscape); }
            try { UserSettings.SaveWidgetLandscape(landscape); }
            catch (Exception ex) { SetFooterText("위젯 가로 배치 저장 실패: " + ex.Message); }
        }

        private void SetDisplayMode(bool compact) { SetDisplayMode(compact, _widgetLandscape); }

        private void SetDisplayMode(bool compact, bool landscape)
        {
            SaveVisibleCalendarOffsets();
            bool restoreMaximized = _customMaximized;
            if (restoreMaximized)
            {
                RestoreCustomMaximize();
                _window.UpdateLayout();
            }

            if (_displayModeInitialized)
            {
                if (_compactMode && _widgetLandscape)
                {
                    _landscapeWidth = _window.ActualWidth > 0.0 ? _window.ActualWidth : _window.Width;
                    _landscapeHeight = _window.ActualHeight > 0.0 ? _window.ActualHeight : _window.Height;
                }
                else if (_compactMode)
                {
                    _compactWidth = _window.ActualWidth > 0.0 ? _window.ActualWidth : _window.Width;
                    _compactHeight = _window.ActualHeight > 0.0 ? _window.ActualHeight : _window.Height;
                }
                else
                {
                    _expandedWidth = _window.ActualWidth > 0.0 ? _window.ActualWidth : _window.Width;
                    _expandedHeight = _window.ActualHeight > 0.0 ? _window.ActualHeight : _window.Height;
                }
                SaveWindowBounds();
            }

            _compactMode = compact;
            _widgetLandscape = landscape;
            _layoutView.SetLandscape(landscape);
            _accountPage = 0;
            BindAccountPage();
            _displayModeInitialized = true;
            _compactLayout.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            _expandedLayout.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

            Rect workArea = SystemParameters.WorkArea;
            if (compact && landscape)
            {
                // The monitor the meter is on, which need not be the primary one.
                Rect area = CurrentWorkArea();
                _window.MinWidth = 0.0;
                _window.MinHeight = 0.0;
                _window.Width = Math.Max(1.0, _landscapeWidth > 0.0 ? _landscapeWidth : Math.Min(DefaultLandscapeWidth, area.Width));
                _window.Height = Math.Max(1.0, _landscapeHeight > 0.0 ? _landscapeHeight : Math.Min(DefaultLandscapeHeight, area.Height));
                _window.Left = area.Left;
                _window.Top = area.Top;
            }
            else if (compact)
            {
                _window.MinWidth = 0.0;
                _window.MinHeight = 0.0;
                _window.Width = Math.Min(Math.Max(1.0, _compactWidth), Math.Max(1.0, workArea.Width - 10.0));
                _window.Height = Math.Min(Math.Max(1.0, _compactHeight), Math.Max(1.0, workArea.Height - 10.0));
                _window.Left = Math.Max(workArea.Left, workArea.Right - _window.Width - 14.0);
                _window.Top = workArea.Top + 14.0;
            }
            else
            {
                double availableWidth = Math.Max(640.0, workArea.Width - 24.0);
                double availableHeight = Math.Max(440.0, workArea.Height - 24.0);
                double scale = Math.Min(1.0, Math.Min(availableWidth / 1280.0, availableHeight / 820.0));
                double defaultWidth = Math.Round(1280.0 * scale);
                double defaultHeight = Math.Round(820.0 * scale);
                _window.MinWidth = 0.0;
                _window.MinHeight = 0.0;
                _window.Width = Math.Max(1.0, _expandedWidth > 0.0 ? _expandedWidth : defaultWidth);
                _window.Height = Math.Max(1.0, _expandedHeight > 0.0 ? _expandedHeight : defaultHeight);
                _window.Left = workArea.Left + Math.Max(0.0, (workArea.Width - _window.Width) / 2.0);
                _window.Top = workArea.Top + Math.Max(0.0, (workArea.Height - _window.Height) / 2.0);
            }
            Rect? saved = !compact ? _expandedBounds : landscape ? _landscapeBounds : _compactBounds;
            // A saved spot on a monitor that is no longer attached falls back to the default placement.
            Rect screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (saved.HasValue && screens.IntersectsWith(new Rect(saved.Value.Left + 40.0, saved.Value.Top, Math.Max(1.0, saved.Value.Width - 80.0), 30.0)))
            {
                _window.Left = saved.Value.Left;
                _window.Top = saved.Value.Top;
            }
            _window.UpdateLayout();
            if (restoreMaximized)
            {
                ApplyCustomMaximize();
            }
        }

        private Rect CurrentWorkArea()
        {
            Rect pixels = WindowPlacement.WorkArea(_window);
            Matrix units = HwndSource.FromHwnd(new WindowInteropHelper(_window).Handle).CompositionTarget.TransformFromDevice;
            return new Rect(units.Transform(pixels.TopLeft), units.Transform(pixels.BottomRight));
        }

        private void WindowSourceInitialized(object sender, EventArgs e)
        {
            _windowSource = PresentationSource.FromVisual(_window) as HwndSource;
            if (_windowSource != null)
            {
                _windowSource.AddHook(WindowMessageHook);
            }
        }

        private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WmNcHitTest = 0x0084;
            const int WmSizing = 0x0214;
            const int WmPowerBroadcast = 0x0218;
            const int PbtApmResumeAutomatic = 0x0012;
            // Automatic resume also covers unattended wake; later user-resume messages are duplicates.
            if (message == WmPowerBroadcast && wParam == new IntPtr(PbtApmResumeAutomatic))
            {
                _resumeRefresh.Request();
                handled = true;
                return new IntPtr(1);
            }
            if (_window.WindowState != WindowState.Normal || _customMaximized)
            {
                return IntPtr.Zero;
            }

            if (message == WmSizing)
            {
                if ((Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)) && lParam != IntPtr.Zero)
                {
                    NativeRect rectangle = (NativeRect)Marshal.PtrToStructure(lParam, typeof(NativeRect));
                    double ratio = !_compactMode ? 1280.0 / 820.0 : _widgetLandscape ? DefaultLandscapeWidth / DefaultLandscapeHeight : 460.0 / 780.0;
                    ConstrainResizeToAspect(ref rectangle, wParam.ToInt32(), ratio);
                    Marshal.StructureToPtr(rectangle, lParam, false);
                    handled = true;
                    return new IntPtr(1);
                }
                return IntPtr.Zero;
            }

            if (message != WmNcHitTest)
            {
                return IntPtr.Zero;
            }

            long packed = lParam.ToInt64();
            Point screenPoint = new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
            Point point = _window.PointFromScreen(screenPoint);
            int hit = GetResizeHitTest(point.X, point.Y, _window.ActualWidth, _window.ActualHeight, 12.0, 30.0);
            if (hit != 1)
            {
                handled = true;
                return new IntPtr(hit);
            }
            return IntPtr.Zero;
        }

        internal static void ConstrainResizeToAspect(ref NativeRect rectangle, int sizingEdge, double ratio)
        {
            int width = Math.Max(1, rectangle.Right - rectangle.Left);
            int height = Math.Max(1, rectangle.Bottom - rectangle.Top);
            bool fromLeft = sizingEdge == 1 || sizingEdge == 4 || sizingEdge == 7;
            bool fromTop = sizingEdge == 3 || sizingEdge == 4 || sizingEdge == 5;

            if (sizingEdge == 1 || sizingEdge == 2)
            {
                int desiredHeight = Math.Max(1, (int)Math.Round(width / ratio));
                rectangle.Bottom = rectangle.Top + desiredHeight;
                return;
            }
            if (sizingEdge == 3 || sizingEdge == 6)
            {
                int desiredWidth = Math.Max(1, (int)Math.Round(height * ratio));
                rectangle.Right = rectangle.Left + desiredWidth;
                return;
            }

            int heightFromWidth = Math.Max(1, (int)Math.Round(width / ratio));
            int widthFromHeight = Math.Max(1, (int)Math.Round(height * ratio));
            if (Math.Abs(heightFromWidth - height) <= Math.Abs(widthFromHeight - width))
            {
                if (fromTop)
                {
                    rectangle.Top = rectangle.Bottom - heightFromWidth;
                }
                else
                {
                    rectangle.Bottom = rectangle.Top + heightFromWidth;
                }
            }
            else
            {
                if (fromLeft)
                {
                    rectangle.Left = rectangle.Right - widthFromHeight;
                }
                else
                {
                    rectangle.Right = rectangle.Left + widthFromHeight;
                }
            }
        }

        internal static int GetResizeHitTest(double x, double y, double width, double height,
            double edgeSize, double cornerSize)
        {
            bool cornerLeft = x >= 0.0 && x <= cornerSize;
            bool cornerRight = x <= width && x >= width - cornerSize;
            bool cornerTop = y >= 0.0 && y <= cornerSize;
            bool cornerBottom = y <= height && y >= height - cornerSize;
            if (cornerLeft && cornerTop) return 13;
            // The close button sits in the top-right corner, so only a thin rim there resizes.
            if (cornerRight && cornerTop)
            {
                bool rimRight = x >= width - 4.0, rimTop = y <= 4.0;
                if (x >= width - 6.0 && y <= 6.0) return 14;
                if (rimTop) return 12;
                if (rimRight) return 11;
                return 1;
            }
            if (cornerLeft && cornerBottom) return 16;
            if (cornerRight && cornerBottom) return 17;

            bool left = x >= 0.0 && x <= edgeSize;
            bool right = x <= width && x >= width - edgeSize;
            bool top = y >= 0.0 && y <= edgeSize;
            bool bottom = y <= height && y >= height - edgeSize;
            if (left) return 10;
            if (right) return 11;
            if (top) return 12;
            if (bottom) return 15;
            return 1;
        }

        public void SetDisplayModeForPreview(bool compact)
        {
            SetDisplayMode(compact);
        }

        public void SetWindowSizeForPreview(double width, double height)
        {
            _window.Width = width;
            _window.Height = height;
            _window.UpdateLayout();
        }

        public void SetMaximizedForPreview()
        {
            if (!_customMaximized)
            {
                _maximizeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            _window.UpdateLayout();
            if (!_customMaximized || Convert.ToString(_maximizeButton.Content) != "❐" || !IsInsideCurrentWorkArea())
            {
                throw new InvalidOperationException("최대화 버튼 동작을 확인하지 못했습니다.");
            }
        }

        public void RestoreFromMaximizedForPreview()
        {
            if (_customMaximized)
            {
                _compactMaximizeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            _window.UpdateLayout();
            if (_customMaximized || _window.WindowState != WindowState.Normal || Convert.ToString(_compactMaximizeButton.Content) != "□")
            {
                throw new InvalidOperationException("최대화 복원 버튼 동작을 확인하지 못했습니다.");
            }
        }

        public void ShowSettingsForPreview()
        {
            ApplyFontScale(1.5, false);
            _appVersionValue.Text = "v" + UpdateClient.CurrentVersionText;
            RefreshAccountOrderList();
            _updateStatusText.Text = _updateIdleStatus;
            _settingsOverlay.Visibility = Visibility.Visible;
            _window.UpdateLayout();
        }

        public void HideSettingsForPreview()
        {
            _settingsOverlay.Visibility = Visibility.Collapsed;
            ApplyFontScale(1.5, false);
            _window.UpdateLayout();
        }

        public void ShowUpdateModalForPreview()
        {
            ApplyFontScale(1.5, false);
            _settingsOverlay.Visibility = Visibility.Visible;
            _updateStatusText.Text = "새 버전 v1.0.2 사용 가능";
            ShowModal("새 버전 사용 가능",
                "현재 v1.0.1 → 최신 v1.0.2\n\n다운로드 후 프로그램을 종료하고 새 버전으로 다시 시작합니다.",
                null, "다운로드 및 재시작", "나중에", null, null, ModalBadgeUpdate);
            _window.UpdateLayout();
        }

        internal void EnableWindowBoundsMemory()
        {
            _compactBounds = UserSettings.LoadWindowBounds(true);
            _expandedBounds = UserSettings.LoadWindowBounds(false);
            _landscapeBounds = UserSettings.LoadWindowBounds(true, true);
            if (_landscapeBounds.HasValue) { _landscapeWidth = _landscapeBounds.Value.Width; _landscapeHeight = _landscapeBounds.Value.Height; }
            if (_compactBounds.HasValue) { _compactWidth = _compactBounds.Value.Width; _compactHeight = _compactBounds.Value.Height; }
            if (_expandedBounds.HasValue) { _expandedWidth = _expandedBounds.Value.Width; _expandedHeight = _expandedBounds.Value.Height; }
            _boundsSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _boundsSaveTimer.Tick += delegate { _boundsSaveTimer.Stop(); SaveWindowBounds(); };
            _window.LocationChanged += delegate { ScheduleWindowBoundsSave(); };
            _window.SizeChanged += delegate { ScheduleWindowBoundsSave(); };
        }

        private void ScheduleWindowBoundsSave()
        {
            if (_boundsSaveTimer == null) return;
            _boundsSaveTimer.Stop();
            _boundsSaveTimer.Start();
        }

        private void SaveWindowBounds()
        {
            if (_boundsSaveTimer == null || !_displayModeInitialized || _customMaximized || _editingLayout ||
                _window.WindowState != WindowState.Normal || _window.ActualWidth <= 0.0 || _window.ActualHeight <= 0.0) return;
            Rect bounds = new Rect(_window.Left, _window.Top, _window.ActualWidth, _window.ActualHeight);
            if (!_compactMode) _expandedBounds = bounds; else if (_widgetLandscape) _landscapeBounds = bounds; else _compactBounds = bounds;
            try { UserSettings.SaveWindowBounds(_compactMode, bounds, _widgetLandscape); }
            catch (Exception) { }
        }

        private void WindowClosing(object sender, CancelEventArgs e)
        {
            if (_switchingAccount)
            {
                e.Cancel = true;
                SetFooterText("계정 전환을 마친 뒤 미터기를 닫을 수 있습니다.");
                return;
            }
            SaveWindowBounds();
            _systemTimer.Stop();
            _accountTimer.Stop();
            if (_updateTimer != null) _updateTimer.Stop();
            _trayIcon.Visible = false;
        }

        private async void SystemTimerTick(object sender, EventArgs e)
        {
            UpdateCountdowns();
            if (_layoutView != null && _layoutView.RenderDate != DateTime.Today) ApplyLayout();
            await RefreshSystemAsync();
            if (_windowsWidgetBridge == null || DateTime.UtcNow - _lastWidgetPublishUtc < TimeSpan.FromSeconds(15) ||
                (_widgetCheck.IsRunning && _widgetCheck.Elapsed < TimeSpan.FromSeconds(15))) return;
            _widgetCheck.Restart();
            // Without a shown widget the account refresh alone keeps the images at most a minute old for the next one.
            if (WindowsWidgetBridge.ProviderRunning()) PublishWindowsWidget(true);
        }

        private void HideButtonClick(object sender, RoutedEventArgs e)
        {
            _window.Hide();
        }

        private void MaximizeButtonClick(object sender, RoutedEventArgs e)
        {
            ToggleMaximize();
        }

        private void ToggleMaximize()
        {
            if (_customMaximized) RestoreCustomMaximize();
            else ApplyCustomMaximize();
        }

        private void WindowStateChanged(object sender, EventArgs e)
        {
            if (_window.WindowState == WindowState.Maximized && !_handlingNativeMaximize)
            {
                _handlingNativeMaximize = true;
                _window.WindowState = WindowState.Normal;
                _handlingNativeMaximize = false;
                ApplyCustomMaximize();
                return;
            }
            UpdateMaximizedChrome();
        }

        private void WindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_compactMode) return;
            RefreshCalendarDetailIfNeeded(_account1);
            RefreshCalendarDetailIfNeeded(_account2);
        }

        private static void RefreshCalendarDetailIfNeeded(AccountView view)
        {
            if (view == null || view.State == null || view.LastSnapshot == null) return;
            int expected = GetCalendarDetailLevel(view.UsageGrid.ActualHeight);
            if (expected != view.CalendarDetailLevel)
            {
                RenderUsageGrid(view, view.LastSnapshot.DailyUsage, view.LastSnapshot.UsageUnit);
            }
        }

        private void ApplyCustomMaximize()
        {
            if (_customMaximized) return;
            _window.WindowState = WindowState.Normal;
            _restoreBounds = WindowPlacement.Bounds(_window);
            _customMaximized = true;
            WindowPlacement.Maximize(_window);
            UpdateMaximizedChrome();
            _window.UpdateLayout();
        }

        private void RestoreCustomMaximize()
        {
            if (!_customMaximized) return;
            _customMaximized = false;
            if (_restoreBounds.Width > 0.0 && _restoreBounds.Height > 0.0)
            {
                WindowPlacement.SetBounds(_window, _restoreBounds);
            }
            UpdateMaximizedChrome();
            _window.UpdateLayout();
        }

        private void UpdateMaximizedChrome()
        {
            bool maximized = _customMaximized;
            string glyph = maximized ? "❐" : "□";
            string tooltip = maximized ? "이전 크기로 복원" : "최대화";
            _maximizeButton.Content = glyph;
            _compactMaximizeButton.Content = glyph;
            _maximizeButton.ToolTip = tooltip;
            _compactMaximizeButton.ToolTip = tooltip;
            _expandedShell.Margin = new Thickness(0.0);
            _compactShell.Margin = new Thickness(0.0);
            _expandedShell.CornerRadius = new CornerRadius(0.0);
            _compactShell.CornerRadius = new CornerRadius(0.0);
            _windowResizeGrip.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        }

        private bool IsInsideCurrentWorkArea()
        {
            return WindowPlacement.Bounds(_window) == WindowPlacement.WorkArea(_window);
        }

        private void CloseButtonClick(object sender, RoutedEventArgs e)
        {
            _window.Close();
        }

        private void TitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                e.Handled = true;
                return;
            }
            if (e.LeftButton == MouseButtonState.Pressed && _window.WindowState == WindowState.Normal && !_customMaximized)
            {
                try { _window.DragMove(); } catch { }
            }
        }

        private void WindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _modalOverlay.Visibility == Visibility.Visible)
            {
                HideModal();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _settingsOverlay.Visibility == Visibility.Visible)
            {
                _settingsOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        }

        private async void AccountTimerTick(object sender, EventArgs e)
        {
            TryAutoInstallUpdate();
            await RefreshAccountsAsync();
        }

        private async void RefreshButtonClick(object sender, RoutedEventArgs e)
        {
            foreach (AccountState state in _accounts)
            {
                ClaudeUsageAccount claude = state.Client as ClaudeUsageAccount;
                if (claude != null) claude.ExpireCachedReading();
                AntigravityUsageAccount antigravity = state.Client as AntigravityUsageAccount;
                if (antigravity != null) antigravity.ExpireCachedReading();
            }
            await RefreshAccountsAsync();
        }

        private async void Account1LoginClick(object sender, RoutedEventArgs e)
        {
            await BeginLoginAsync(_account1);
        }

        private async void Account2LoginClick(object sender, RoutedEventArgs e)
        {
            await BeginLoginAsync(_account2);
        }

        private void Account1CodexLoginClick(object sender, RoutedEventArgs e)
        {
            ConfirmCodexLoginChange(_account1);
        }

        private void Account2CodexLoginClick(object sender, RoutedEventArgs e)
        {
            ConfirmCodexLoginChange(_account2);
        }

        private void Account1LogoutClick(object sender, RoutedEventArgs e)
        {
            ConfirmLogout(_account1);
        }

        private void Account2LogoutClick(object sender, RoutedEventArgs e)
        {
            ConfirmLogout(_account2);
        }

        private void AccountClientChanged(object sender, EventArgs e)
        {
            if (_disposed || _window.Dispatcher.HasShutdownStarted) return;
            _window.Dispatcher.BeginInvoke(new Action(RefreshAccountsFromNotification));
        }

        private async void RefreshAccountsFromNotification()
        {
            if (_disposed || _notificationRefreshPending) return;
            _notificationRefreshPending = true;
            try
            {
                await Task.Delay(500);
                if (!_disposed) await RefreshAccountsAsync();
            }
            finally { _notificationRefreshPending = false; }
        }

        private void TopmostButtonClick(object sender, RoutedEventArgs e)
        {
            ApplyTopmostState(!_window.Topmost, true);
        }

        private void ApplyTopmostState(bool enabled, bool persist)
        {
            _window.Topmost = enabled;
            Brush background = BrushFromHex(enabled ? "#1F6F5C" : "#232323");
            Brush border = BrushFromHex(enabled ? "#2F9E7E" : "#424242");
            _topmostButton.Background = background;
            _compactTopmostButton.Background = background;
            _topmostButton.BorderBrush = border;
            _compactTopmostButton.BorderBrush = border;
            _topmostButton.ToolTip = enabled ? "항상 위 끄기" : "항상 위 켜기";
            _compactTopmostButton.ToolTip = enabled ? "항상 위 끄기" : "항상 위 켜기";
            if (persist)
            {
                try
                {
                    UserSettings.SaveTopmost(enabled);
                }
                catch (Exception ex)
                {
                    SetFooterText("항상 위 설정 저장 실패: " + ex.Message);
                }
            }
        }

        private void AutostartChanged(object sender, RoutedEventArgs e)
        {
            if (_settingAutostart)
            {
                return;
            }

            try
            {
                AutoStartManager.SetEnabled(_autostartCheckBox.IsChecked == true);
                SetFooterText(_autostartCheckBox.IsChecked == true
                    ? "Windows 자동 시작을 켰습니다."
                    : "Windows 자동 시작을 껐습니다.");
            }
            catch (Exception ex)
            {
                _settingAutostart = true;
                _autostartCheckBox.IsChecked = AutoStartManager.IsEnabled();
                _settingAutostart = false;
                ShowModal("자동 시작 설정 실패", ex.Message, null, "확인", null, null, null);
            }
        }

        private void StartInTrayChanged(object sender, RoutedEventArgs e)
        {
            if (_settingAutostart) return;
            try
            {
                UserSettings.SaveStartInTray(_startInTrayCheckBox.IsChecked == true);
                if (AutoStartManager.IsEnabled()) AutoStartManager.SetEnabled(true);
            }
            catch (Exception ex) { ShowModal("트레이 시작 설정 실패", ex.Message, null, "확인", null, null, null); }
        }

        private void TrayUsageChanged(object sender, RoutedEventArgs e)
        {
            if (_settingTrayUsage) return;
            _trayUsageSettings.Enabled = _trayUsageCheckBox.IsChecked == true;
            AccountState[] ordered = OrderedAccounts();
            if (_trayAccountComboBox.SelectedIndex >= 0 && _trayAccountComboBox.SelectedIndex < ordered.Length)
                _trayUsageSettings.AccountNumber = ordered[_trayAccountComboBox.SelectedIndex].Number;
            _trayUsageSettings.Secondary = _trayLimitComboBox.SelectedIndex == 1;
            _trayUsageOptions.IsEnabled = _trayUsageSettings.Enabled;
            UpdateTrayUsage();
            try { UserSettings.SaveTrayUsage(_trayUsageSettings); }
            catch (Exception ex) { ShowModal("트레이 표시 설정 저장 실패", ex.Message, null, "확인", null, null, null); }
        }

        private void RefreshTrayAccounts()
        {
            _settingTrayUsage = true;
            if (StateOf(_trayUsageSettings.AccountNumber) == null) _trayUsageSettings.AccountNumber = OrderedAccounts()[0].Number;
            _trayAccountComboBox.Items.Clear();
            AccountState[] ordered = OrderedAccounts();
            foreach (AccountState account in ordered) _trayAccountComboBox.Items.Add(account.Label);
            _trayAccountComboBox.SelectedIndex = Array.FindIndex(ordered, account => account.Number == _trayUsageSettings.AccountNumber);
            _settingTrayUsage = false;
            UpdateTrayUsage();
        }

        private void UpdateTrayUsage()
        {
            if (_trayUsageIcon == null || _disposed) return;
            _trayUsageIcon.Update(TrayUsageDisplay.Build(_accounts, _trayUsageSettings, DateTime.UtcNow), _trayUsageSettings.Enabled);
        }

        // Only the real app checks GitHub on its own; test and smoke surfaces stay offline.
        internal void EnableAutomaticUpdateCheck() { _automaticUpdateCheck = true; }

        internal void EnableWindowsWidgetPublishing()
        {
            _windowsWidgetBridge = new WindowsWidgetBridge(WindowsWidgetBridge.DefaultRoot);
            try { _windowsWidgetBridge.SetApplicationPath(Assembly.GetExecutingAssembly().Location); }
            catch (Exception) { SetFooterText("Windows 위젯에 프로그램 경로를 저장하지 못했습니다."); }
            PublishWindowsWidget(true);
            SynchronizeWindowsWidget();
        }

        private async void SynchronizeWindowsWidget()
        {
            Button button = Find<Button>("WindowsWidgetInstallButton");
            TextBlock status = Find<TextBlock>("WindowsWidgetStatusText");
            string previous = status.Text;
            button.IsEnabled = false;
            status.Text = "Windows 위젯 버전 확인 중…";
            try
            {
                WindowsWidgetInstallResult updated = await WindowsWidgetInstaller.UpdateRegisteredAsync();
                if (_disposed) return;
                if (updated != null)
                {
                    PublishWindowsWidget(true);
                    status.Text = updated.Status;
                }
                else status.Text = previous;
            }
            catch (Exception)
            {
                if (!_disposed) status.Text = "Windows 위젯 자동 업데이트를 완료하지 못했습니다. 위 버튼으로 다시 시도해 주세요.";
            }
            finally { if (!_disposed) button.IsEnabled = true; }
        }

        private void PublishWindowsWidget(bool running)
        {
            if (_windowsWidgetBridge == null || _editingLayout) return;
            try
            {
                AccountState[] accounts = OrderedAccounts();
                if (running)
                {
                    if (_windowsWidgetRenderer == null) _windowsWidgetRenderer = new WindowsWidgetRenderer();
                    _widgetPages = _windowsWidgetRenderer.Render(accounts, _layouts, _lastSystemSnapshot, _fontScale, DateTime.UtcNow);
                }
                _windowsWidgetBridge.Publish(accounts, running, _widgetPages);
                _lastWidgetPublishUtc = DateTime.UtcNow;
            }
            catch (Exception) { SetFooterText("Windows 위젯 자료 저장 실패 · 기존 계정 자료는 유지됩니다."); }
        }

        internal async void RefreshFromWindowsWidget()
        {
            await RefreshAccountsAsync();
        }

        private async void WindowsWidgetInstallClick(object sender, RoutedEventArgs e)
        {
            if (!WindowsWidgetInstaller.SupportedWindows())
            {
                ShowModal("Windows 위젯", "Windows 11 64비트에서 사용할 수 있습니다.", null, "확인", null, null, null);
                return;
            }
            if (!WindowsWidgetInstaller.DeveloperModeEnabled())
            {
                ShowModal("Windows 위젯 등록 준비", "이 GitHub 버전의 Windows 위젯은 Windows 개발자 모드를 켜야 등록할 수 있습니다.\n\nWindows 설정에서 개발자 모드를 켠 뒤 이 버튼을 다시 눌러 주세요. 미터기는 이 보안 설정을 자동으로 바꾸지 않습니다.",
                    null, "Windows 설정 열기", "나중에", delegate { Process.Start(new ProcessStartInfo("ms-settings:developers") { UseShellExecute = true }); }, null);
                return;
            }
            Button button = Find<Button>("WindowsWidgetInstallButton");
            TextBlock status = Find<TextBlock>("WindowsWidgetStatusText");
            button.IsEnabled = false; status.Text = "정식 위젯 구성요소를 다운로드·검증·등록하는 중…";
            try
            {
                WindowsWidgetInstallResult result = await WindowsWidgetInstaller.InstallAsync();
                PublishWindowsWidget(true);
                status.Text = result.Status;
                ShowModal("Windows 위젯 확인 결과", result.Message, null, "확인", "진단 복사", null,
                    delegate { if (!TrySetClipboardText(result.Diagnostics)) SetFooterText("진단을 복사하지 못했습니다. 다시 시도해 주세요."); });
            }
            catch (Exception ex) { status.Text = "등록/업데이트를 완료하지 못했습니다. 다시 시도해 주세요."; ShowModal("Windows 위젯 등록 실패", ex.Message, null, "확인", null, null, null); }
            finally { button.IsEnabled = true; }
        }

        private void SettingsButtonClick(object sender, RoutedEventArgs e)
        {
            _settingsOverlay.Visibility = Visibility.Visible;
            _fontScaleValue.Text = Math.Round(_fontScale * 100.0).ToString("0") + "%";
            _appVersionValue.Text = "v" + UpdateClient.CurrentVersionText;
            RefreshAccountOrderList();
            if (!_updateChecking)
            {
                _updateStatusText.Text = _updateIdleStatus;
            }
        }

        private void SettingsCloseButtonClick(object sender, RoutedEventArgs e)
        {
            _settingsOverlay.Visibility = Visibility.Collapsed;
        }

        private void EditLayout()
        {
            if (_switchingAccount || _updateChecking) return;
            _settingsOverlay.Visibility = Visibility.Collapsed;
            LayoutSettings before = _layouts.Copy();
            int beforePage = _accountPage;
            bool beforeMode = _compactMode;
            SaveVisibleCalendarOffsets();
            LayoutEditor editor = null;
            _editingLayout = true;
            try
            {
                editor = new LayoutEditor(_layouts, _compactMode, _accountCount, _window, _layoutView,
                delegate(LayoutSettings draft, bool compact, string selected) {
                    SaveVisibleCalendarOffsets(); _layouts = draft; _compactMode = compact;
                    if (selected != null && selected.StartsWith("account"))
                    {
                        int index = Array.IndexOf(draft.Mode(compact).VisibleAccounts(_accounts.Select(state => state.Number)), Int32.Parse(selected.Substring(7)));
                        if (index >= 0) _accountPage = index / 2;
                    }
                    _compactLayout.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
                    _expandedLayout.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                    BindAccountPage();
                },
                delegate(LayoutSettings saved) { LayoutSettingsStore.Save(saved); _layouts = saved; });
                editor.AccountLabel = slot => "계정 " + AccountOrder.Position(_accountOrder, slot);
                editor.ShownAccounts = _accounts.Select(state => state.Number).ToArray();
                editor.Owner = _window; editor.ShowDialog();
            }
            catch (Exception ex) { SetFooterText("배치 편집을 열지 못했습니다: " + ex.Message); }
            finally
            {
                if (editor != null) editor.RestoreDashboard();
                if (editor == null || !editor.Saved) { _layouts = before; _accountPage = beforePage; }
                _compactMode = beforeMode;
                _compactLayout.Visibility = beforeMode ? Visibility.Visible : Visibility.Collapsed;
                _expandedLayout.Visibility = beforeMode ? Visibility.Collapsed : Visibility.Visible;
                BindAccountPage();
                _editingLayout = false;
                if (editor != null && editor.Saved) PublishWindowsWidget(true);
            }
        }

        private int[] VisibleLayoutAccounts()
        {
            int[] shown = OrderedAccounts().Select(state => state.Number).ToArray();
            return _layouts == null ? shown : _layouts.Mode(_compactMode).VisibleAccounts(shown);
        }

        private void ApplyLayout()
        {
            if (_layoutView != null) _layoutView.Apply(_layouts, new[] { _account1, _account2 }, _fontScale);
        }

        private void FontDecreaseButtonClick(object sender, RoutedEventArgs e)
        {
            ApplyFontScale(_fontScale - 0.1, true);
        }

        private void FontResetButtonClick(object sender, RoutedEventArgs e)
        {
            ApplyFontScale(1.5, true);
        }

        private void FontIncreaseButtonClick(object sender, RoutedEventArgs e)
        {
            ApplyFontScale(_fontScale + 0.1, true);
        }

        private async void UpdateCheckButtonClick(object sender, RoutedEventArgs e)
        {
            if (_updateChecking) return;
            _updateChecking = true;
            _updateCheckButton.IsEnabled = false;
            _updateCheckButton.Content = "확인 중…";
            _updateStatusText.Text = "GitHub 정식 릴리스 확인 중…";
            try
            {
                UpdateCheckResult result = await UpdateClient.CheckLatestAsync();
                SetAvailableUpdate(result.UpdateAvailable ? result : null);
                if (!result.UpdateAvailable)
                {
                    _updateIdleStatus = _updateStatusText.Text = "최신 버전 v" + result.CurrentVersionText;
                    ShowModal("업데이트 확인", "현재 v" + result.CurrentVersionText + "이 최신 버전입니다.",
                        null, "확인", null, null, null, ModalBadgeUpdate);
                    return;
                }

                _updateIdleStatus = _updateStatusText.Text = "새 버전 v" + result.LatestVersionText + " 사용 가능";
                string notes = CompactReleaseNotes(result.Release == null ? null : result.Release.Notes);
                string message = "현재 v" + result.CurrentVersionText + " → 최신 v" + result.LatestVersionText +
                    "\n\n다운로드 후 프로그램을 종료하고 새 버전으로 다시 시작합니다." +
                    (String.IsNullOrWhiteSpace(notes) ? String.Empty : "\n\n" + notes);
                // Declining here, by any way of closing, defers the automatic install to the next background check.
                _pendingAutoInstall = null;
                ShowModal("새 버전 사용 가능", message, null, "다운로드 및 재시작", "나중에",
                    delegate { DownloadAndInstallUpdateAsync(result.Release); }, null, ModalBadgeUpdate);
            }
            catch (Exception ex)
            {
                _updateStatusText.Text = "확인 실패";
                ShowModal("업데이트 확인 실패", ex.Message, null, "확인", null, null, null);
            }
            finally
            {
                _updateChecking = false;
                _updateCheckButton.IsEnabled = true;
                _updateCheckButton.Content = "업데이트 확인";
            }
        }

        // Background check: the title-bar update button appears only while a newer release exists.
        private async void AutomaticUpdateCheckAsync()
        {
            if (_updateChecking || _disposed) return;
            try
            {
                UpdateCheckResult result = await UpdateClient.CheckLatestAsync();
                if (_updateChecking || _disposed) return;
                SetAvailableUpdate(result.UpdateAvailable ? result : null);
                if (!result.UpdateAvailable)
                    SetUpdateIdleStatus("최신 버전 v" + result.CurrentVersionText + " · " + DateTime.Now.ToString("HH:mm") + " 자동 확인");
                _pendingAutoInstall = result.UpdateAvailable ? result : null;
                TryAutoInstallUpdate();
            }
            catch (Exception)
            {
                // A failed background check keeps the last known state, including a known update; the next check tries again.
                if (!_disposed && _updateAvailableButton.Visibility != Visibility.Visible)
                    SetUpdateIdleStatus("자동 확인 실패 · " + DateTime.Now.ToString("HH:mm") + " · 다음 확인 때 다시 시도");
            }
        }

        // Requested through `--install-update`: installs a newer release without dialogs and restarts where it was,
        // in the tray when the window was hidden. Busy states skip the request.
        internal void InstallUpdateQuietly() { InstallUpdateQuietlyAsync(null); }

        // An update found by the background check installs on its own (checked again every account refresh)
        // once nothing in progress would be cut off; a failed attempt waits for the next background check.
        private void TryAutoInstallUpdate()
        {
            UpdateCheckResult pending = _pendingAutoInstall;
            if (pending == null || _disposed || _updateChecking || _switchingAccount || _editingLayout || UserMidInteraction()) return;
            _pendingAutoInstall = null;
            InstallUpdateQuietlyAsync(pending);
        }

        // Settings text boxes save on focus loss, which closing the window skips; a browser login's
        // loopback listener dies with the process; a refresh may be writing renewed sign-ins.
        private bool UserMidInteraction()
        {
            return _modalOverlay.Visibility == Visibility.Visible || _settingsOverlay.Visibility == Visibility.Visible ||
                Mouse.Captured != null || _externalLoginsPending > 0 || _refreshing;
        }

        private async void InstallUpdateQuietlyAsync(UpdateCheckResult known)
        {
            if (_disposed || _updateChecking || _switchingAccount || _editingLayout) return;
            _updateChecking = true;
            try
            {
                UpdateCheckResult result = known ?? await UpdateClient.CheckLatestAsync();
                if (known == null) SetAvailableUpdate(result.UpdateAvailable ? result : null);
                if (!result.UpdateAvailable || _disposed || _switchingAccount || _editingLayout) return;
                _updateStatusText.Text = "v" + result.LatestVersionText + " 자동 설치 중…";
                bool staged = known != null && _stagedAutoInstallVersion == result.LatestVersionText && File.Exists(_stagedAutoInstallPath);
                string stagedPath = staged ? _stagedAutoInstallPath : await UpdateClient.DownloadAndVerifyAsync(result.Release);
                if (_disposed || _switchingAccount) return;
                if (known != null && (_editingLayout || UserMidInteraction()))
                {
                    _stagedAutoInstallPath = stagedPath;
                    _stagedAutoInstallVersion = result.LatestVersionText;
                    _pendingAutoInstall = known;
                    return;
                }
                List<string> restart = new List<string>();
                if (!_window.IsVisible) restart.Add("--tray");
                else if (_window.WindowState == WindowState.Minimized) restart.Add("--minimized");
                else if (_customMaximized) restart.Add("--maximized");
                if (!_compactMode) restart.Add("--full");
                UpdateClient.StartUpdater(stagedPath, result.Release, String.Join(" ", restart), true);
                ExitApplication();
            }
            catch (Exception ex)
            {
                _updateIdleStatus = "자동 설치 실패 · " + DateTime.Now.ToString("HH:mm");
                SetFooterText("업데이트를 자동으로 설치하지 못했습니다: " + ex.Message);
            }
            finally
            {
                _updateChecking = false;
                if (!_disposed) _updateStatusText.Text = _updateIdleStatus;
            }
        }

        private void SetAvailableUpdate(UpdateCheckResult result)
        {
            Visibility shown = result == null ? Visibility.Collapsed : Visibility.Visible;
            _updateAvailableButton.Visibility = shown;
            _compactUpdateAvailableButton.Visibility = shown;
            if (result == null) return;
            string tip = "새 버전 v" + result.LatestVersionText + " 업데이트";
            _updateAvailableButton.ToolTip = tip;
            _compactUpdateAvailableButton.ToolTip = tip;
            SetUpdateIdleStatus("새 버전 v" + result.LatestVersionText + " 사용 가능");
        }

        private void SetUpdateIdleStatus(string text)
        {
            _updateIdleStatus = text;
            if (!_updateChecking) _updateStatusText.Text = text;
        }

        private async void DownloadAndInstallUpdateAsync(UpdateReleaseInfo release)
        {
            if (_switchingAccount || _disposed)
            {
                SetFooterText("계정 전환이 끝난 뒤 업데이트를 실행해 주세요.");
                return;
            }
            if (release == null)
            {
                ShowModal("업데이트 실패", "새 버전 정보를 찾지 못했습니다.", null, "확인", null, null, null);
                return;
            }
            if (_updateChecking)
            {
                SetFooterText("다른 업데이트 작업이 진행 중입니다. 끝난 뒤 다시 시도해 주세요.");
                return;
            }
            _updateChecking = true;
            _updateCheckButton.IsEnabled = false;
            _updateCheckButton.Content = "다운로드 중…";
            _updateStatusText.Text = "v" + release.VersionText + " 다운로드 및 검증 중…";
            try
            {
                string stagedPath = await UpdateClient.DownloadAndVerifyAsync(release);
                _updateStatusText.Text = "검증 완료 · 재시작 중…";
                UpdateClient.StartUpdater(stagedPath, release);
                ExitApplication();
            }
            catch (Exception ex)
            {
                _updateStatusText.Text = "업데이트 실패";
                ShowModal("업데이트 실패", ex.Message, null, "확인", null, null, null);
                _updateChecking = false;
                _updateCheckButton.IsEnabled = true;
                _updateCheckButton.Content = "업데이트 확인";
            }
        }

        private static string CompactReleaseNotes(string notes)
        {
            if (String.IsNullOrWhiteSpace(notes)) return String.Empty;
            string compact = notes.Replace("\r", String.Empty).Trim();
            if (compact.Length > 420) compact = compact.Substring(0, 420).TrimEnd() + "…";
            return compact;
        }

        private async void AccountCountDecreaseButtonClick(object sender, RoutedEventArgs e)
        {
            ApplyAccountCount(_accountCount - 1, true);
            await RefreshAccountsAsync();
        }

        private async void AccountCountIncreaseButtonClick(object sender, RoutedEventArgs e)
        {
            ApplyAccountCount(_accountCount + 1, true);
            await RefreshAccountsAsync();
        }

        private void AccountPagePreviousButtonClick(object sender, RoutedEventArgs e)
        {
            SetAccountPage(_accountPage - 1);
        }

        private void AccountPageNextButtonClick(object sender, RoutedEventArgs e)
        {
            SetAccountPage(_accountPage + 1);
        }

        private void CompactAccountPageButtonClick(object sender, RoutedEventArgs e)
        {
            int pageCount = Math.Max(1, (VisibleLayoutAccounts().Length + 1) / 2);
            SetAccountPage((_accountPage + 1) % pageCount);
        }

        private void ApplyAccountCount(int requestedCount, bool persist)
        {
            int count = Math.Max(1, Math.Min(4, requestedCount));
            if (_accountOrder == null) _accountOrder = AccountOrder.Parse(null);
            int[] shown = AccountOrder.Shown(_accountOrder, count);
            foreach (AccountState state in _accounts.Where(state => !shown.Contains(state.Number)).ToArray())
            {
                state.Client.AccountChanged -= AccountClientChanged;
                state.Client.Dispose();
                _accounts.Remove(state);
            }
            foreach (int number in shown.Where(number => !_accounts.Any(state => state.Number == number)))
            {
                AccountState state = new AccountState();
                state.Number = number;
                state.Client = AccountProviders.Create(UserSettings.LoadAccountProvider(number), _accountsRoot, number);
                state.Client.AccountChanged += AccountClientChanged;
                _accounts.Add(state);
            }
            _accounts.Sort((left, right) => Array.IndexOf(_accountOrder, left.Number).CompareTo(Array.IndexOf(_accountOrder, right.Number)));
            _accountCount = count;
            ApplyAccountPositions();
            int pageCount = Math.Max(1, (_accountCount + 1) / 2);
            _accountPage = Math.Max(0, Math.Min(pageCount - 1, _accountPage));
            BindAccountPage();
            _accountCountValue.Text = _accountCount.ToString() + "개";
            _accountCountBadgeText.Text = _accountCount.ToString() + " ACC";
            _accountCountDecreaseButton.IsEnabled = _accountCount > 1;
            _accountCountIncreaseButton.IsEnabled = _accountCount < 4;
            RefreshTrayAccounts();
            if (persist)
            {
                try { UserSettings.SaveAccountCount(_accountCount); UserSettings.SaveTrayUsage(_trayUsageSettings); }
                catch (Exception ex) { SetFooterText("계정 칸 수 저장 실패: " + ex.Message); }
            }
        }

        private void ApplyAccountPositions()
        {
            foreach (AccountState state in _accounts)
            {
                state.Position = AccountOrder.Position(_accountOrder, state.Number);
                state.Label = "계정 " + state.Position.ToString();
            }
            RefreshAccountOrderList();
        }

        private AccountState[] OrderedAccounts()
        {
            return _accounts.OrderBy(account => account.Position).ToArray();
        }

        private AccountState StateOf(int slot)
        {
            return _accounts.FirstOrDefault(state => state.Number == slot);
        }

        // Slots beyond the account count have no live client; only the saved Codex sign-in names them.
        private string SavedEmail(int slot)
        {
            try
            {
                if (UserSettings.LoadAccountProvider(slot) != "codex") return null;
                string path = Path.Combine(_accountsRoot, "account-" + slot, "auth.json");
                if (!File.Exists(path)) return null;
                Dictionary<string, object> tokens = AccountSubscription.Map(AccountSubscription.Get(AccountSubscription.ParseJson(File.ReadAllText(path)), "tokens"));
                return AccountSubscription.Text(AccountSubscription.TokenPayload(AccountSubscription.Text(tokens, "id_token")), "email");
            }
            catch (Exception) { return null; }
        }

        private void RefreshAccountOrderList()
        {
            if (_accountOrderList == null || _accountOrder == null) return;
            _accountOrderList.Children.Clear();
            for (int i = 0; i < _accountOrder.Length; i++)
            {
                int slot = _accountOrder[i];
                AccountState state = StateOf(slot);
                string email = state == null ? SavedEmail(slot) : state.LastSnapshot == null ? null : state.LastSnapshot.Email;
                string providerId = state == null ? UserSettings.LoadAccountProvider(slot) : state.Client.Provider.Id;
                AccountProvider provider = AccountProviders.Registered.FirstOrDefault(value => value.Id == providerId) ?? AccountProviders.Codex;
                Grid row = new Grid { Margin = new Thickness(0, i == 0 ? 0 : 6, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                TextBlock text = new TextBlock { Text = "계정 " + (i + 1) + " · " + provider.DisplayName +
                    (String.IsNullOrWhiteSpace(email) ? (state == null ? "" : " · 미연결") : " · " + email) + (state == null ? " · 표시 안 함" : ""),
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0),
                    Opacity = state == null ? 0.6 : 1 };
                row.Children.Add(text);
                Button up = new Button { Content = "▲", Width = 34, Height = 30, Padding = new Thickness(0), IsEnabled = i > 0, ToolTip = "위로 이동" };
                Button down = new Button { Content = "▼", Width = 34, Height = 30, Padding = new Thickness(0), IsEnabled = i < _accountOrder.Length - 1, ToolTip = "아래로 이동" };
                up.Click += delegate { MoveAccount(slot, -1); };
                down.Click += delegate { MoveAccount(slot, 1); };
                Grid.SetColumn(up, 1); Grid.SetColumn(down, 3);
                row.Children.Add(up); row.Children.Add(down);
                _accountOrderList.Children.Add(row);
            }
        }

        internal async void MoveAccount(int slot, int offset)
        {
            int[] next = AccountOrder.Move(_accountOrder, slot, offset);
            if (next.SequenceEqual(_accountOrder)) return;
            bool shownChanged = !AccountOrder.Shown(next, _accountCount).OrderBy(n => n).SequenceEqual(AccountOrder.Shown(_accountOrder, _accountCount).OrderBy(n => n));
            if (shownChanged && (_refreshing || _switchingAccount))
            {
                SetFooterText("계정 확인·전환이 끝난 뒤 다시 옮겨 주세요.");
                return;
            }
            _accountOrder = next;
            try { UserSettings.SaveAccountOrder(AccountOrder.Format(next)); }
            catch (Exception ex) { SetFooterText("계정 순서 저장 실패: " + ex.Message); }
            if (_layouts != null)
            {
                _layouts.Expanded.ArrangeAccounts(next);
                _layouts.Widget.ArrangeAccounts(next);
                try { LayoutSettingsStore.Save(_layouts); }
                catch (Exception ex) { SetFooterText("계정 순서 배치 저장 실패: " + ex.Message); }
            }
            SaveVisibleCalendarOffsets();
            ApplyAccountCount(_accountCount, false);
            PublishWindowsWidget(true);
            if (shownChanged) await RefreshAccountsAsync();
        }

        private void SetAccountPage(int page)
        {
            SaveVisibleCalendarOffsets();
            int pageCount = Math.Max(1, (VisibleLayoutAccounts().Length + 1) / 2);
            _accountPage = Math.Max(0, Math.Min(pageCount - 1, page));
            BindAccountPage();
        }

        private void SaveVisibleCalendarOffsets()
        {
            if (_account1.State != null) _account1.State.CalendarMonthOffset = _account1.CalendarMonthOffset;
            if (_account2.State != null) _account2.State.CalendarMonthOffset = _account2.CalendarMonthOffset;
        }

        private void BindAccountPage()
        {
            int[] visible = VisibleLayoutAccounts();
            int pageCount = Math.Max(1, (visible.Length + 1) / 2);
            _accountPage = Math.Max(0, Math.Min(pageCount - 1, _accountPage));
            int start = _accountPage * 2;
            BindAccountView(_account1, start < visible.Length ? StateOf(visible[start]) : null);
            BindAccountView(_account2, start + 1 < visible.Length ? StateOf(visible[start + 1]) : null);
            string pageText = visible.Length == 0 ? "계정 숨김" : "계정 " + StateOf(visible[start]).Position.ToString() +
                (start + 1 < visible.Length ? ", " + StateOf(visible[start + 1]).Position.ToString() : String.Empty) + " · " + (_accountPage + 1) + "/" + pageCount;
            _accountPageText.Text = pageText;
            _compactAccountPageButton.Content = pageText.Replace("계정 ", String.Empty);
            _accountPagePreviousButton.IsEnabled = _accountPage > 0;
            _accountPageNextButton.IsEnabled = _accountPage < pageCount - 1;
            _compactAccountPageButton.IsEnabled = pageCount > 1;
            if (_compactAccountSummaryText != null) _compactAccountSummaryText.Text = "계정 " + visible.Length + "개 표시" +
                (_layouts == null || _layouts.Mode(_compactMode).Card("pc").Visible ? " · PC 상태" : "");
            if (_accountSummaryText != null) _accountSummaryText.Text = "표시 계정 " + visible.Length + "개 · 연결 칸 " + _accountCount + "개 · 내 배치";
            ApplyLayout();
        }

        private void BindAccountView(AccountView view, AccountState state)
        {
            if (!Object.ReferenceEquals(view.State, state)) HideUsageHistory(view);
            view.State = state;
            view.Client = state == null ? null : state.Client;
            view.Container.Visibility = state == null ? Visibility.Collapsed : Visibility.Visible;
            view.CompactContainer.Visibility = state == null ? Visibility.Collapsed : Visibility.Visible;
            if (state == null)
            {
                view.LastSnapshot = null;
                AlignScopedLimits();
                return;
            }
            view.Label = state.Label;
            view.TitleText.Text = state.Client.Provider.CardTitle(state.Label);
            view.CompactTitleText.Text = state.Client.Provider.CardTitle(state.Label);
            view.BadgeText.Text = state.Position.ToString();
            view.CompactBadgeText.Text = state.Position.ToString();
            view.CalendarMonthOffset = state.CalendarMonthOffset;
            AccountSnapshot snapshot = state.LastSnapshot;
            if (snapshot == null)
            {
                snapshot = new AccountSnapshot { ProviderId = state.Client.Provider.Id, Pending = true,
                    ResetCredits = new List<ResetCreditInfo>(), DailyUsage = new List<DailyUsageBucket>() };
            }
            UpdateAccount(view, snapshot);
        }

        private void ApplyFontScale(double scale, bool persist)
        {
            _fontScale = Math.Round(Math.Max(1.0, Math.Min(2.0, scale)) * 10.0) / 10.0;
            ScaleFontTargets(_fontTargets, _fontScale);
            _fontScaleValue.Text = Math.Round(_fontScale * 100.0).ToString("0") + "%";
            _fontDecreaseButton.IsEnabled = _fontScale > 1.0;
            _fontIncreaseButton.IsEnabled = _fontScale < 2.0;
            ApplyLayout();
            _window.UpdateLayout();
            if (persist)
            {
                try { UserSettings.SaveFontScale(_fontScale); }
                catch (Exception ex) { SetFooterText("글자 크기 설정 저장 실패: " + ex.Message); }
            }
        }

        private void CaptureFontTargets(DependencyObject root)
        { CollectFontTargets(root, _window, _fontTargets, _fontTargetElements); }

        internal static void ScaleFontTargets(IEnumerable<FontTarget> targets, double scale)
        {
            foreach (FontTarget target in targets)
            {
                TextBlock text = target.Element as TextBlock;
                if (text != null) text.FontSize = target.BaseSize * scale;
                else ((Control)target.Element).FontSize = target.BaseSize * scale;
            }
        }

        internal static void CollectFontTargets(DependencyObject root, Window window, List<FontTarget> targets, HashSet<DependencyObject> elements)
        {
            if (root == null)
            {
                return;
            }
            if (!elements.Contains(root))
            {
                TextBlock text = root as TextBlock;
                Control control = root as Control;
                if (text != null)
                {
                    elements.Add(root);
                    targets.Add(new FontTarget { Element = root, BaseSize = text.FontSize });
                }
                else if (control != null && !Object.ReferenceEquals(control.Style, window.Resources["IconButton"] as Style))
                {
                    elements.Add(root);
                    targets.Add(new FontTarget { Element = root, BaseSize = control.FontSize });
                }
            }
            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                DependencyObject dependencyChild = child as DependencyObject;
                if (dependencyChild != null)
                {
                    CollectFontTargets(dependencyChild, window, targets, elements);
                }
            }
        }

        private async Task RefreshAccountsAsync(bool allowDuringSwitch = false)
        {
            if (_disposed || _refreshing || (_switchingAccount && !allowDuringSwitch))
            {
                return;
            }
            _refreshing = true;
            await _accountOperationGate.WaitAsync();
            try
            {
                if (_disposed) return;
                _refreshButton.IsEnabled = false;
                _compactRefreshButton.IsEnabled = false;
                _accountCountDecreaseButton.IsEnabled = false;
                _accountCountIncreaseButton.IsEnabled = false;
                SetFooterText("계정 사용량을 확인하는 중…");
                AccountState[] states = _accounts.ToArray();
                List<KeyValuePair<int, string>> claudeSlots = ClaudeSlots();
                ClaudeCodeSwitcher.PollShare share = await Task.Run(delegate { return _claudeCodeSwitcher.BeforePoll(claudeSlots); });
                Task<AccountSnapshot>[] refreshes = states.Select(delegate(AccountState state)
                {
                    return AccountProviders.RefreshSafelyAsync(state.Client);
                }).ToArray();
                AccountSnapshot[] snapshots = await Task.WhenAll(refreshes);
                await Task.Run(delegate {
                    _claudeCodeSwitcher.AfterPoll(share, claudeSlots);
                    foreach (AccountSnapshot snapshot in snapshots)
                    {
                        try { _usageHistory.Record(snapshot); }
                        catch (Exception) { snapshot.HistoryError = "사용량 이력 저장 실패 · 기존 기록은 보존했습니다. 이력에서 확인해 주세요."; }
                    }
                    for (int index = 0; index < states.Length; index++)
                        ApplyProviderExtras(snapshots[index], states[index].Client);
                });
                for (int index = 0; index < states.Length; index++)
                {
                    states[index].LastSnapshot = snapshots[index];
                }
                UpdateTrayUsage();
                PublishWindowsWidget(true);
                _activeCodexAccountNumber = _accountSwitcher.DetectActiveAccountNumber(4);
                _activeClaudeAccountNumber = _claudeCodeSwitcher.DetectActiveAccountNumber(ClaudeSlots());
                BindAccountPage();
                _layoutView.ReloadHistory();
                UpdateFooter();
            }
            catch (Exception ex)
            {
                // Without a first result these slots would stay on the pending text with no connect button.
                AccountState[] pending = _accounts.Where(state => state.LastSnapshot == null).ToArray();
                foreach (AccountState state in pending)
                    state.LastSnapshot = new AccountSnapshot { ProviderId = state.Client.Provider.Id, UpdatedAt = DateTime.Now, Error = ex.Message };
                if (pending.Length > 0) BindAccountPage();
                SetFooterWarning(true);
                SetFooterText("계정 갱신 실패: " + ex.Message);
            }
            finally
            {
                _refreshing = false;
                _accountOperationGate.Release();
                if (!_disposed)
                {
                    _refreshButton.IsEnabled = !_switchingAccount;
                    _compactRefreshButton.IsEnabled = !_switchingAccount;
                    _accountCountDecreaseButton.IsEnabled = !_switchingAccount && _accountCount > 1;
                    _accountCountIncreaseButton.IsEnabled = !_switchingAccount && _accountCount < 4;
                    _resumeRefresh.TryRunPending();
                }
            }
        }

        private List<KeyValuePair<int, string>> ClaudeSlots()
        {
            return _accounts.Where(state => state.Client is ClaudeUsageAccount)
                .Select(state => new KeyValuePair<int, string>(state.Number, state.Client.ProfileRoot)).ToList();
        }

        // Claude: the subscription date and reset list the person's Chrome delivered for this slot's verified owner (same bridge as ChatGPT).
        // Claude and Antigravity: statistics from this meter's own weekly-limit history. Neither sends an OAuth request.
        private void ApplyProviderExtras(AccountSnapshot snapshot, IUsageAccount client)
        {
            if (snapshot == null || !(client is ClaudeUsageAccount || client is AntigravityUsageAccount)) return;
            if (client is ClaudeUsageAccount)
            {
                if (!snapshot.IsAuthenticated) { ChromeSubscriptionBridge.RegisterClaude(client.ProfileRoot, null, null, null); return; }
                ChromeSubscriptionBridge.RegisterClaude(client.ProfileRoot, snapshot.RemoteAccountId, snapshot.RemoteOrganizationId, snapshot.Email);
                snapshot.Subscription = ClaudeSubscriptionStore.Read(client.ProfileRoot, snapshot.RemoteAccountId, snapshot.RemoteOrganizationId, DateTime.UtcNow) ??
                    AccountSubscription.Unavailable("크롬에서 claude.ai를 열면 구독 날짜가 자동으로 반영됩니다.", DateTime.UtcNow);
                snapshot.ChromeResets = ClaudeResetStore.Read(client.ProfileRoot, snapshot.RemoteAccountId, snapshot.RemoteOrganizationId, DateTime.UtcNow);
            }
            else if (!snapshot.IsAuthenticated) return;
            snapshot.UsageUnit = UsageHistoryStats.WeeklyPercentUnit;
            snapshot.DailyUsage = new List<DailyUsageBucket>(); snapshot.Usage = null;
            string key = snapshot.HistoryKey ?? UsageHistoryStore.ProviderAccountKey(snapshot.ProviderId, snapshot.RemoteAccountId, snapshot.RemoteOrganizationId);
            if (key == null) return;
            try { UsageHistoryStats.ApplyWeeklyPercent(snapshot, _usageHistory.WeeklyPercentByDay(key), DateTime.Today); }
            catch (Exception) { snapshot.DailyUsage = new List<DailyUsageBucket>(); snapshot.Usage = null; }
        }

        private void ConnectSystemHistory()
        {
            foreach (bool compact in new[] { false, true })
            {
                Find<Button>(compact ? "CompactPcHistoryButton" : "PcHistoryButton").Click += delegate { ShowSystemHistory(compact, null); };
                Grid layout = Find<Grid>(compact ? "CompactLayout" : "ExpandedLayout");
                // A layout that was hidden takes over the latest values before it is drawn.
                layout.IsVisibleChanged += delegate
                {
                    if (!layout.IsVisible || _lastSystemSnapshot == null) return;
                    if (compact) RenderCompactSystem(_window, _lastSystemSnapshot);
                    else ShowPerformanceCards(BuildPerformanceItems(_lastSystemSnapshot));
                };
                // Bubbling reaches the cards that device changes add later as well.
                layout.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(delegate(object sender, RoutedEventArgs e) {
                    HistoryTarget reading = e.OriginalSource as HistoryTarget;
                    if (reading != null) ShowSystemHistory(compact, reading.Requested);
                }));
            }
        }

        private void ShowSystemHistory(bool compact, string metric)
        {
            SystemHistoryView history = _layoutView.Tiles(compact).Select(tile => tile.History).OfType<SystemHistoryView>().FirstOrDefault();
            if (history == null)
            {
                history = new SystemHistoryView(_systemHistory, delegate { _layoutView.HideHistory(2, compact); });
                _layoutView.ShowHistory(2, compact, history);
            }
            if (metric != null) history.Select(metric);
        }

        private async Task RefreshSystemAsync()
        {
            if (_sampling)
            {
                return;
            }
            _sampling = true;
            try
            {
                SystemSnapshot snapshot = await _systemMonitor.SampleAsync();
                _systemHistory.Add(DateTime.UtcNow, snapshot);
                foreach (var tile in _layoutView.Tiles(false).Concat(_layoutView.Tiles(true)))
                    if (tile.History is SystemHistoryView) tile.History.Reload();
                _lastSystemSnapshot = snapshot;
                // Cards that nobody sees only follow the devices.
                if (_expandedLayout.IsVisible || _performanceDevices != snapshot.Metrics) UpdatePerformanceCards(BuildPerformanceItems(snapshot));
                else RecordPerformance(snapshot);
                _performanceDevices = snapshot.Metrics;
                _performanceCountText.Text = "CPU · RAM · GPU " + snapshot.Gpus.Count.ToString() +
                    " · 디스크 " + snapshot.Disks.Count.ToString() + " · 네트워크 " + snapshot.Networks.Count.ToString();
                if (_compactLayout.IsVisible) RenderCompactSystem(_window, snapshot);
                if (!String.IsNullOrWhiteSpace(snapshot.Warning))
                {
                    _systemStatus.Text = snapshot.Warning;
                }
                else
                {
                    _systemStatus.Text = "감지된 성능 항목 " + (2 + snapshot.Gpus.Count + snapshot.Disks.Count + snapshot.Networks.Count).ToString() + "개를 개별 측정 중";
                }
            }
            catch (Exception ex)
            {
                _systemStatus.Text = "PC 자원 갱신 실패: " + ex.Message;
                _systemHistory.Add(DateTime.UtcNow, null);
                foreach (var tile in _layoutView.Tiles(false).Concat(_layoutView.Tiles(true)))
                    if (tile.History is SystemHistoryView) tile.History.Reload();
            }
            finally
            {
                _sampling = false;
            }
        }

        internal static void RenderCompactSystem(Window window, SystemSnapshot snapshot)
        {
            GpuSnapshot gpu = snapshot.Gpus.OrderByDescending(item => item.Percent).ThenBy(item => item.Index).FirstOrDefault();
            DiskSnapshot disk = snapshot.Disks.OrderByDescending(item => item.Percent)
                .ThenByDescending(item => item.ReadBytesPerSecond + item.WriteBytesPerSecond).ThenBy(item => item.Index).FirstOrDefault();
            string[] names = { "Cpu", "Gpu", "Memory", "Disk" };
            double[] values = { snapshot.CpuPercent, gpu == null ? 0 : gpu.Percent, snapshot.MemoryPercent, disk == null ? 0 : disk.Percent };
            for (int index = 0; index < names.Length; index++)
            {
                ((TextBlock)window.FindName("Compact" + names[index] + "Value")).Text =
                    (index == 1 && gpu == null) || (index == 3 && disk == null) ? "N/A" : Percent(values[index]);
                Border bar = (Border)window.FindName("Compact" + names[index] + "Bar");
                bar.Height = ((FrameworkElement)bar.Parent).Height * Math.Max(0, Math.Min(100, values[index])) / 100;
            }
            TextBlock gpuLabel = (TextBlock)window.FindName("CompactGpuLabel"), diskLabel = (TextBlock)window.FindName("CompactDiskLabel");
            gpuLabel.Text = gpu == null ? "GPU" : "GPU " + gpu.Index;
            gpuLabel.ToolTip = gpu == null ? null : gpu.Name;
            ((TextBlock)window.FindName("CompactGpuValue")).ToolTip = gpuLabel.ToolTip;
            diskLabel.Text = disk == null ? "디스크" : disk.Name;
            diskLabel.ToolTip = disk == null ? null : disk.Name + " · " + disk.Detail;
            ((TextBlock)window.FindName("CompactDiskValue")).ToolTip = disk == null ? null :
                "읽기 " + FormatRate(disk.ReadBytesPerSecond) + " · 쓰기 " + FormatRate(disk.WriteBytesPerSecond);
            RenderNetworkGauge(window, "Down", "↓ ", snapshot.NetworkReceiveBytesPerSecond);
            RenderNetworkGauge(window, "Up", "↑ ", snapshot.NetworkSendBytesPerSecond);
            // The gauges sum every adapter; their history is that of the adapter carrying most of it now.
            NetworkSnapshot down = BusiestAdapter(snapshot, item => item.ReceiveBytesPerSecond), up = BusiestAdapter(snapshot, item => item.SendBytesPerSecond);
            SystemHistorySample metrics = SystemHistory.Sample(DateTime.UtcNow, snapshot);
            ShowReading(window, "Cpu", metrics.Metric("cpu"));
            ShowReading(window, "Gpu", gpu == null ? null : metrics.Metric("gpu:" + gpu.Key));
            ShowReading(window, "Memory", metrics.Metric("memory"));
            ShowReading(window, "Disk", disk == null ? null : metrics.Metric("disk:" + disk.Key));
            ShowReading(window, "NetworkDown", down == null ? null : metrics.Metric("network:" + down.Key + ":receive"));
            ShowReading(window, "NetworkUp", up == null ? null : metrics.Metric("network:" + up.Key + ":send"));
        }

        private static NetworkSnapshot BusiestAdapter(SystemSnapshot snapshot, Func<NetworkSnapshot, double> rate)
        {
            return snapshot.Networks.OrderByDescending(rate).ThenByDescending(item => item.Connected).FirstOrDefault();
        }

        private static void ShowReading(Window window, string name, SystemHistoryMetric metric)
        {
            ((HistoryTarget)window.FindName("Compact" + name + "History")).Show(metric);
        }

        // The loose XAML cannot name types of this assembly, whose name follows the output file.
        private static void AddHistoryTargets(Window window)
        {
            Style style = (Style)window.Resources["HistoryTarget"];
            int tab = 0;
            foreach (string name in new[] { "Cpu", "Gpu", "Memory", "Disk" })
            {
                StackPanel reading = (StackPanel)((FrameworkElement)((FrameworkElement)window.FindName("Compact" + name + "Track")).Parent).Parent;
                Panel items = (Panel)reading.Parent;
                int index = items.Children.IndexOf(reading);
                items.Children.RemoveAt(index);
                HistoryTarget target = new HistoryTarget(style, 8.0) { Content = reading, TabIndex = tab++,
                    HorizontalAlignment = reading.HorizontalAlignment, VerticalAlignment = reading.VerticalAlignment };
                items.Children.Insert(index, target);
                window.RegisterName("Compact" + name + "History", target);
            }
            foreach (string name in new[] { "NetworkDown", "NetworkUp" })
            {
                HistoryTarget target = new HistoryTarget(style, 6.0) { TabIndex = tab++ };
                ((Grid)window.FindName("Compact" + name + "Gauge")).Children.Add(target);
                window.RegisterName("Compact" + name + "History", target);
            }
        }

        // Gauges follow common internet plans, not adapter link speed: green fills at 100 Mbps,
        // and above that the gigabit layer repaints the same bar from the left until 1 Gbps.
        private const double NetworkBaseBitsPerSecond = 100000000.0;
        private const double NetworkGigaBitsPerSecond = 1000000000.0;

        private static void RenderNetworkGauge(Window window, string name, string arrow, double bytesPerSecond)
        {
            double bits = Math.Max(0.0, bytesPerSecond) * 8.0;
            ((TextBlock)window.FindName("CompactNetwork" + name + "Value")).Text = arrow + FormatRate(bytesPerSecond);
            SetGaugeFill((Grid)window.FindName("CompactNetwork" + name + "Fill"), bits / NetworkBaseBitsPerSecond);
            SetGaugeFill((Grid)window.FindName("CompactNetwork" + name + "GigaFill"), bits > NetworkBaseBitsPerSecond ? bits / NetworkGigaBitsPerSecond : 0.0);
        }

        // WPF text has no stroke, so dark copies shifted one pixel in eight directions form the outline.
        // They are added before font targets are captured, so font scaling resizes them with the text.
        private static void AddTextOutline(TextBlock text)
        {
            Panel host = (Panel)text.Parent;
            for (int n = 0; n < 8; n++)
            {
                double angle = n * Math.PI / 4.0;
                TextBlock copy = new TextBlock { Style = text.Style, Foreground = Brushes.Black,
                    RenderTransform = new TranslateTransform(Math.Round(Math.Cos(angle)), Math.Round(Math.Sin(angle))) };
                copy.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text") { Source = text });
                host.Children.Insert(0, copy);
            }
        }

        private static void SetGaugeFill(Grid fill, double fraction)
        {
            fraction = Math.Max(0.0, Math.Min(1.0, fraction));
            fill.ColumnDefinitions[0].Width = new GridLength(fraction, GridUnitType.Star);
            fill.ColumnDefinitions[1].Width = new GridLength(1.0 - fraction, GridUnitType.Star);
        }

        private static List<PerformanceDisplayItem> BuildPerformanceItems(SystemSnapshot snapshot)
        {
            List<PerformanceDisplayItem> items = new List<PerformanceDisplayItem>();
            SystemHistorySample metrics = SystemHistory.Sample(DateTime.UtcNow, snapshot);
            items.Add(new PerformanceDisplayItem {
                Key = "cpu", Name = "CPU", Value = Percent(snapshot.CpuPercent), Detail = new ReadingText().Add("전체 프로세서"),
                Percent = snapshot.CpuPercent, Accent = "#38BDF8", Metric = metrics.Metric("cpu")
            });
            items.Add(new PerformanceDisplayItem {
                Key = "memory", Name = "RAM", Value = Percent(snapshot.MemoryPercent),
                Detail = new ReadingText().Add(snapshot.MemoryUsedGb.ToString("0.0") + " / " + snapshot.MemoryTotalGb.ToString("0.0") + " GB", metrics.Metric("memory:used")),
                Percent = snapshot.MemoryPercent, Accent = "#FBBF24", Metric = metrics.Metric("memory")
            });
            foreach (GpuSnapshot gpu in snapshot.Gpus)
            {
                items.Add(new PerformanceDisplayItem {
                    Key = gpu.Key, Name = "GPU " + gpu.Index.ToString(), Value = Percent(gpu.Percent),
                    Detail = new ReadingText().Add(gpu.Name ?? String.Empty), Percent = gpu.Percent, Accent = "#A78BFA", Metric = metrics.Metric("gpu:" + gpu.Key)
                });
            }
            foreach (DiskSnapshot disk in snapshot.Disks)
            {
                string key = "disk:" + disk.Key;
                items.Add(new PerformanceDisplayItem {
                    Key = disk.Key, Name = disk.Name, Value = Percent(disk.Percent),
                    Detail = new ReadingText().Add(disk.Detail + " · ").Add("R " + FormatRate(disk.ReadBytesPerSecond), metrics.Metric(key + ":read"))
                        .Add(" / ").Add("W " + FormatRate(disk.WriteBytesPerSecond), metrics.Metric(key + ":write")),
                    Percent = disk.Percent, Accent = "#F472B6", Metric = metrics.Metric(key)
                });
            }
            foreach (NetworkSnapshot network in snapshot.Networks)
            {
                string key = "network:" + network.Key;
                ReadingText detail = new ReadingText();
                if (network.Connected)
                    detail.Add("↓ " + FormatRate(network.ReceiveBytesPerSecond), metrics.Metric(key + ":receive")).Add("  ")
                        .Add("↑ " + FormatRate(network.SendBytesPerSecond), metrics.Metric(key + ":send"))
                        .Add(network.LinkSpeedBitsPerSecond > 0 ? " · " + FormatLinkSpeed(network.LinkSpeedBitsPerSecond) : String.Empty);
                else detail.Add("연결 끊김");
                if (!String.IsNullOrWhiteSpace(network.Detail)) detail.Add(" · " + network.Detail);
                items.Add(new PerformanceDisplayItem {
                    Key = network.Key, Name = network.Name, Value = network.Connected ? Percent(network.Percent) : "OFF",
                    Detail = detail, Percent = network.Percent, Accent = "#34D399", Metric = metrics.Metric(key)
                });
            }
            return items;
        }

        private void RecordPerformance(SystemSnapshot snapshot)
        {
            RecordPerformance("cpu", snapshot.CpuPercent);
            RecordPerformance("memory", snapshot.MemoryPercent);
            foreach (GpuSnapshot gpu in snapshot.Gpus) RecordPerformance(gpu.Key, gpu.Percent);
            foreach (DiskSnapshot disk in snapshot.Disks) RecordPerformance(disk.Key, disk.Percent);
            foreach (NetworkSnapshot network in snapshot.Networks) RecordPerformance(network.Key, network.Percent);
        }

        private void RecordPerformance(string key, double percent)
        {
            Queue<double> history;
            if (!_performanceHistory.TryGetValue(key, out history))
            {
                history = new Queue<double>();
                _performanceHistory[key] = history;
            }
            history.Enqueue(Math.Max(0.0, Math.Min(100.0, percent)));
            while (history.Count > 60) history.Dequeue();
        }

        private void UpdatePerformanceCards(List<PerformanceDisplayItem> items)
        {
            foreach (PerformanceDisplayItem item in items) RecordPerformance(item.Key, item.Percent);
            ShowPerformanceCards(items);
        }

        private void ShowPerformanceCards(List<PerformanceDisplayItem> items)
        {
            StringBuilder signature = new StringBuilder();
            foreach (PerformanceDisplayItem item in items) signature.Append(item.Key).Append('|');
            string currentSignature = signature.ToString();
            if (!String.Equals(currentSignature, _performanceSignature, StringComparison.Ordinal))
            {
                _performanceSignature = currentSignature;
                _performanceItemsPanel.Columns = items.Count >= 6 ? 2 : 1;
                List<UIElement> cards = new List<UIElement>();
                List<Border> added = new List<Border>();
                foreach (PerformanceDisplayItem item in items)
                {
                    PerformanceCardView view;
                    if (!_performanceCards.TryGetValue(item.Key, out view))
                    {
                        view = CreatePerformanceCard(item);
                        _performanceCards[item.Key] = view;
                        added.Add(view.Card);
                    }
                    if (!cards.Contains(view.Card)) cards.Add(view.Card);
                }
                foreach (string gone in _performanceCards.Where(entry => !cards.Contains(entry.Value.Card)).Select(entry => entry.Key).ToArray())
                    _performanceCards.Remove(gone);
                PlaceCards(_performanceItemsPanel.Children, cards);
                foreach (Border card in added) CaptureFontTargets(card);
                ApplyFontScale(_fontScale, false);
            }

            foreach (PerformanceDisplayItem item in items)
            {
                PerformanceCardView view;
                if (!_performanceCards.TryGetValue(item.Key, out view)) continue;
                view.Name.Text = item.Name;
                view.Value.Text = item.Value;
                view.Detail.Show(item.Detail);
                view.Target.Show(item.Metric);
                view.Bar.Value = item.Percent;
                Queue<double> history;
                if (_performanceHistory.TryGetValue(item.Key, out history))
                {
                    RenderPerformanceGraph(view, history);
                }
            }
        }

        // Taking a card out of the panel drops its press, hover and focus, so cards of devices that stay are kept
        // and the pressed or focused one never leaves the panel; the others are placed around it.
        private static void PlaceCards(UIElementCollection shown, List<UIElement> cards)
        {
            for (int n = shown.Count - 1; n >= 0; n--)
                if (!cards.Contains(shown[n])) shown.RemoveAt(n);
            UIElement held = cards.FirstOrDefault(card => card.IsMouseCaptureWithin) ?? cards.FirstOrDefault(card => card.IsKeyboardFocusWithin);
            for (int n = 0; n < cards.Count; n++)
            {
                if (n < shown.Count && shown[n] == cards[n]) continue;
                if (cards[n] == held)
                {
                    while (shown[n] != held)
                    {
                        UIElement passed = shown[n];
                        shown.RemoveAt(n); shown.Add(passed);
                    }
                }
                else
                {
                    if (shown.Contains(cards[n])) shown.Remove(cards[n]);
                    shown.Insert(n, cards[n]);
                }
            }
        }

        private PerformanceCardView CreatePerformanceCard(PerformanceDisplayItem item)
        {
            Brush accent = BrushFromHex(item.Accent);
            Border card = new Border();
            card.Tag = item.Key;
            card.Style = _window.Resources["SubCard"] as Style;
            card.Padding = new Thickness(0.0);
            card.Margin = new Thickness(4, 4, 4, 4);
            Style targetStyle = (Style)_window.Resources["HistoryTarget"];
            HistoryTarget target = new HistoryTarget(targetStyle, 9.0);
            StackPanel body = new StackPanel();
            body.VerticalAlignment = VerticalAlignment.Center;
            body.Margin = new Thickness(9.0, 7.0, 9.0, 7.0);
            Grid heading = new Grid();
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel namePanel = new StackPanel { Orientation = Orientation.Horizontal };
            Border accentLine = new Border { Width = 4.0, Height = 14.0, CornerRadius = new CornerRadius(2.0), Background = accent, Margin = new Thickness(0.0, 0.0, 7.0, 0.0) };
            // The inherited size already carries the font scale, so a card added after a scale change would not match the others.
            if (_performanceTitleSize == 0.0) _performanceTitleSize = System.Windows.Documents.TextElement.GetFontSize(_performanceItemsPanel);
            TextBlock name = new TextBlock { Text = item.Name, FontSize = _performanceTitleSize, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            card.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, new System.Windows.Data.Binding("Text") { Source = name });
            namePanel.Children.Add(accentLine);
            namePanel.Children.Add(name);
            TextBlock value = new TextBlock { Text = item.Value, FontSize = _performanceTitleSize, FontWeight = FontWeights.Bold, Margin = new Thickness(8.0, 0.0, 0.0, 0.0) };
            System.Windows.Documents.Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
            Grid.SetColumn(value, 1);
            heading.Children.Add(namePanel);
            heading.Children.Add(value);
            TextBlock detail = new TextBlock { Foreground = BrushFromHex("#A1A1AA"), FontSize = 9.0, TextTrimming = TextTrimming.CharacterEllipsis };
            ReadingLine detailLine = new ReadingLine(detail, targetStyle) { Margin = new Thickness(11.0, 3.0, 0.0, 0.0) };
            Canvas graphCanvas = new Canvas { Height = 16.0, ClipToBounds = true };
            Border graphFrame = new Border { Margin = new Thickness(0.0, 4.0, 0.0, 0.0), Background = BrushFromHex("#161619"), CornerRadius = new CornerRadius(4.0), ClipToBounds = true, Child = graphCanvas };
            System.Windows.Shapes.Path graph = new System.Windows.Shapes.Path { Stroke = accent, StrokeThickness = 1.5 };
            graphCanvas.Children.Add(graph);
            ProgressBar bar = new ProgressBar { Style = _window.Resources["QuotaBar"] as Style, Foreground = accent, Height = 5.0, Margin = new Thickness(0.0, 5.0, 0.0, 0.0), Value = item.Percent };
            body.Children.Add(heading);
            body.Children.Add(detailLine);
            body.Children.Add(graphFrame);
            body.Children.Add(bar);
            // The target lies under the card's content; only the readings in the detail line are clicked on their own.
            heading.IsHitTestVisible = graphFrame.IsHitTestVisible = bar.IsHitTestVisible = false;
            Grid layers = new Grid();
            layers.Children.Add(target);
            layers.Children.Add(body);
            card.Child = layers;
            PerformanceCardView created = new PerformanceCardView { Card = card, Target = target, Name = name, Value = value, Detail = detailLine, Bar = bar, GraphCanvas = graphCanvas, Graph = graph };
            string key = item.Key;
            graphCanvas.SizeChanged += delegate
            {
                // The frame clips to its rectangle; the line must also stay inside its rounded corners.
                RectangleGeometry corners = new RectangleGeometry(new Rect(graphCanvas.RenderSize), 4.0, 4.0);
                corners.Freeze();
                graphCanvas.Clip = corners;
                Queue<double> history;
                if (_performanceHistory.TryGetValue(key, out history)) RenderPerformanceGraph(created, history);
            };
            return created;
        }

        private void RenderPerformanceGraph(PerformanceCardView view, Queue<double> history)
        {
            double panelWidth = view.GraphCanvas.ActualWidth;
            double[] samples = history.ToArray();
            // The graph of an idle device stays as it is.
            if (view.Drawn != null && view.DrawnWidth == panelWidth && view.Drawn.SequenceEqual(samples)) return;
            view.Drawn = samples;
            view.DrawnWidth = panelWidth;
            double height = Math.Max(10.0, view.GraphCanvas.Height);
            double step = samples.Length <= 1 ? 0.0 : panelWidth / (samples.Length - 1.0);
            // Redrawn every second in every card; a polyline builds several geometries for each drawing.
            StreamGeometry line = new StreamGeometry();
            if (panelWidth > 0.0)
            {
                using (StreamGeometryContext context = line.Open())
                {
                    for (int index = 0; index < samples.Length; index++)
                    {
                        Point point = new Point(index * step, height - height * samples[index] / 100.0);
                        if (index == 0) context.BeginFigure(point, false, false);
                        else context.LineTo(point, true, false);
                    }
                }
            }
            line.Freeze();
            view.Graph.Data = line;
        }

        private static string FormatLinkSpeed(long bitsPerSecond)
        {
            if (bitsPerSecond >= 1000000000L) return (bitsPerSecond / 1000000000.0).ToString("0.#") + " Gbps";
            if (bitsPerSecond >= 1000000L) return (bitsPerSecond / 1000000.0).ToString("0") + " Mbps";
            return (bitsPerSecond / 1000.0).ToString("0") + " Kbps";
        }

        private static Brush BrushFromHex(string value)
        {
            SolidColorBrush brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            return brush;
        }

        private async Task BeginLoginAsync(AccountView view)
        {
            ContextMenu menu = CreateLoginMenu(view);
            if (menu == null) return;
            menu.PlacementTarget = _compactMode ? view.CompactLoginButton : view.LoginButton;
            menu.IsOpen = true;
            await Task.FromResult(0);
        }

        // Null when no connection choice applies. The widget offers only the first connection;
        // reconnecting a working account stays in the full dashboard.
        private ContextMenu CreateLoginMenu(AccountView view)
        {
            if (view == null || view.Client == null || _switchingAccount) return null;
            AccountState state = view.State;
            if (state == null) return null;
            bool connected = view.LastSnapshot != null && view.LastSnapshot.IsAuthenticated;
            if (_compactMode && connected) return null;
            ContextMenu menu = new ContextMenu();
            // An account that was never connected has nothing to sign in "again"; its own provider entry does the same.
            if (connected && view.Client.Provider.Create != null)
            {
                MenuItem reconnect = new MenuItem { Header = view.Client.Provider.DisplayName + " 다시 로그인" };
                reconnect.Click += async delegate { await StartAccountLoginAsync(view, state.Client, state.Label); };
                menu.Items.Add(reconnect);
                menu.Items.Add(new Separator());
            }
            foreach (AccountProvider provider in AccountProviders.Registered)
            {
                AccountProvider selected = provider;
                MenuItem item = new MenuItem { Header = provider.Symbol + " " + provider.DisplayName + " 연결" };
                item.Click += async delegate {
                    if (state.Client.Provider.Id == selected.Id) await StartAccountLoginAsync(view, state.Client, state.Label);
                    else ShowModal(state.Label + " 공급자 변경",
                        selected.DisplayName + "에 연결하시겠습니까? 다른 공급자의 기존 인증과 이력은 삭제하거나 덮어쓰지 않습니다.",
                        null, "변경", "취소", async delegate { await ChangeAccountProviderAsync(state, selected, view); }, null, selected.Symbol);
                };
                menu.Items.Add(item);
            }
            return menu;
        }

        private async Task ChangeAccountProviderAsync(AccountState state, AccountProvider provider, AccountView origin)
        {
            if (_switchingAccount || !_accounts.Contains(state)) return;
            bool startLogin = false;
            await _accountOperationGate.WaitAsync();
            try
            {
                IUsageAccount next = AccountProviders.Create(provider.Id, _accountsRoot, state.Number);
                try { UserSettings.SaveAccountProvider(state.Number, provider.Id); }
                catch { next.Dispose(); throw; }
                state.Client.AccountChanged -= AccountClientChanged;
                state.Client.Dispose();
                state.Client = next;
                next.AccountChanged += AccountClientChanged;
                state.LastSnapshot = await AccountProviders.RefreshSafelyAsync(next);
                // Reuse retained credentials rather than launching another login over them.
                startLogin = !AccountProviders.HasRetainedCredentials(next);
                state.CalendarMonthOffset = 0;
                BindAccountPage();
                RefreshTrayAccounts();
            }
            catch (Exception)
            { ShowModal("공급자 변경 실패", "계정 설정을 저장하지 못했습니다. 기존 인증 파일은 보존했습니다.", null, "확인", null, null, null); }
            finally { _accountOperationGate.Release(); }
            if (startLogin) await StartAccountLoginAsync(origin, state.Client, state.Label);
            else await RefreshAccountsAsync();
        }

        private async Task StartAccountLoginAsync(AccountView view, IUsageAccount capturedClient = null, string capturedLabel = null)
        {
            if (view == null || view.Client == null || _switchingAccount) return;
            IUsageAccount targetClient = capturedClient ?? view.Client;
            string targetLabel = capturedLabel ?? view.Label;
            view.LoginButton.IsEnabled = false;
            view.Status.Text = "계정 로그인을 준비하는 중…";
            view.Status.Visibility = Visibility.Visible;
            await _accountOperationGate.WaitAsync();
            try
            {
                AccountLoginPrompt login = await targetClient.StartLoginAsync();
                // The person's default browser signs in; a loopback address receives the result.
                bool opened = false;
                try { Process.Start(new ProcessStartInfo(login.VerificationUrl) { UseShellExecute = true }); opened = true; }
                catch { }
                if (Object.ReferenceEquals(view.Client, targetClient))
                    view.Status.Text = opened ? "브라우저에서 인증을 마치면 자동으로 갱신됩니다." : "아래 주소를 사용해 브라우저에서 인증해 주세요.";
                ShowModal(targetLabel + " 연결", opened ? login.Message :
                    "브라우저를 자동으로 열지 못했습니다. 아래 주소를 브라우저에서 열어 로그인해 주세요.\n\n" + login.VerificationUrl,
                    null, "확인", "로그인 취소", null, login.Cancel, targetClient.Provider.Symbol);
                ObserveExternalLoginAsync(view, targetClient, login.Completion);
            }
            catch (Exception ex)
            {
                if (Object.ReferenceEquals(view.Client, targetClient))
                    view.Status.Text = "로그인 시작 실패: " + ex.Message;
            }
            finally
            {
                _accountOperationGate.Release();
                view.LoginButton.IsEnabled = !_switchingAccount;
            }
        }

        private async void ObserveExternalLoginAsync(AccountView view, IUsageAccount client, Task completion)
        {
            _externalLoginsPending++;
            try { await completion; }
            catch (Exception error)
            {
                if (_disposed) return;
                AccountProviderException safe = error as AccountProviderException;
                if (Object.ReferenceEquals(view.Client, client))
                {
                    view.Status.Text = safe == null ? "로그인을 마치지 못했습니다. 다시 연결해 주세요." : safe.Message;
                    view.Status.Visibility = Visibility.Visible;
                    ShowModal("계정 연결", view.Status.Text, null, "확인", null, null, null);
                }
            }
            finally { _externalLoginsPending--; }
            if (!_disposed) await RefreshAccountsAsync();
        }

        private void ConfirmCodexLoginChange(AccountView view)
        {
            if (view == null || view.State == null || _switchingAccount || _updateChecking) return;
            if (view.Client == null || !view.Client.Provider.Supports(AccountCapabilities.AppSwitch)) return;
            if (view.LastSnapshot == null || !view.LastSnapshot.IsAuthenticated)
            {
                ShowModal("계정 전환 불가", "먼저 이 계정을 미터기에 연결해 주세요.", null,
                    "확인", null, null, null);
                return;
            }
            BeginCodexLoginChange(view);
        }

        // Codex and Claude cards share this flow; only the app being switched (Codex / Claude Code) differs.
        private async void BeginCodexLoginChange(AccountView view)
        {
            if (view == null || view.State == null || _switchingAccount || _updateChecking) return;
            CodexUsageAccount codex = view.Client as CodexUsageAccount;
            ClaudeUsageAccount claude = view.Client as ClaudeUsageAccount;
            if (codex == null && claude == null) return;
            if (claude != null) { BeginClaudeCodeSwitch(view, claude); return; }
            _switchingAccount = true;
            _accountTimer.Stop();
            SetCodexLoginButtonsEnabled(false);
            _refreshButton.IsEnabled = false;
            _compactRefreshButton.IsEnabled = false;
            _accountCountDecreaseButton.IsEnabled = false;
            _accountCountIncreaseButton.IsEnabled = false;
            int targetNumber = view.State.Number;
            CodexRpcClient targetClient = codex.Rpc;
            SetFooterText(view.Label + "의 인증을 확인하는 중…");
            AccountSwitchResult result;
            IAccountSwitchJournal journal = new FileAccountSwitchJournal();
            journal.Write("preflight-start", "target-account=" + targetNumber);
            await _accountOperationGate.WaitAsync();
            try
            {
                if (IndependentProcess.NeedsIsolation)
                    throw new InvalidOperationException("미터기를 종료한 뒤 실행파일을 직접 열어 주세요. Codex와 분리된 실행 상태가 필요합니다.");
                int? currentNumber = _activeCodexAccountNumber;
                AccountState[] states = _accounts.ToArray();
                await Task.Run(delegate
                {
                    foreach (CodexUsageAccount client in states.Select(state => state.Client).OfType<CodexUsageAccount>()) client.Rpc.Suspend();
                    _accountSwitcher.SynchronizeCurrentCredentials(4);
                });
                await Task.Run(delegate
                {
                    try { targetClient.PrepareForSwitchAsync().GetAwaiter().GetResult(); }
                    finally { targetClient.Suspend(); }
                });
                SetFooterText(view.Label + "로 전환하기 위해 Codex만 완전히 다시 여는 중…");
                journal.Write("preflight-complete", "target-account=" + targetNumber);
                result = await Task.Run(delegate { return _accountSwitcher.SwitchTo(targetNumber, currentNumber); });
            }
            catch (InvalidOperationException ex)
            {
                journal.Write("preflight-or-switch-failed", "error-type=" + ex.GetType().Name);
                result = AccountSwitchResult.Failed(false, ex.Message);
            }
            catch
            {
                journal.Write("preflight-or-switch-failed", "unexpected-error");
                result = AccountSwitchResult.Failed(false,
                    "계정 전환 중 예상하지 못한 오류가 발생했습니다. 인증정보 내용은 표시하지 않았습니다.");
            }
            finally { _accountOperationGate.Release(); }
            try { await RefreshAccountsAsync(true); }
            finally
            {
                _switchingAccount = false;
                if (!_disposed)
                {
                    _accountTimer.Start();
                    SetCodexLoginButtonsEnabled(true);
                    _refreshButton.IsEnabled = true;
                    _compactRefreshButton.IsEnabled = true;
                    _accountCountDecreaseButton.IsEnabled = _accountCount > 1;
                    _accountCountIncreaseButton.IsEnabled = _accountCount < 4;
                    _resumeRefresh.TryRunPending();
                }
            }
            if (_disposed) return;
            BindAccountPage();
            if (result.Success)
            {
                SetFooterText(result.Message);
            }
            else
            {
                SetFooterText(result.Message);
                ShowModal("Codex 계정 전환 실패", result.Message, null, "확인", null, null, null);
            }
            if (_disposed)
            {
                _accountTimer.Stop();
            }
        }

        private async void BeginClaudeCodeSwitch(AccountView view, ClaudeUsageAccount claude)
        {
            _switchingAccount = true;
            _accountTimer.Stop();
            SetCodexLoginButtonsEnabled(false);
            _refreshButton.IsEnabled = false;
            _compactRefreshButton.IsEnabled = false;
            _accountCountDecreaseButton.IsEnabled = false;
            _accountCountIncreaseButton.IsEnabled = false;
            int targetNumber = view.State.Number;
            SetFooterText(view.Label + "의 인증을 확인하는 중…");
            AccountSwitchResult result;
            await _accountOperationGate.WaitAsync();
            try
            {
                // Like Codex's preflight: the slot's own sign-in is renewed/verified before Claude Code's store changes.
                AccountSnapshot check = await AccountProviders.RefreshSafelyAsync(claude);
                if (!check.IsAuthenticated || String.IsNullOrEmpty(check.RemoteAccountId) ||
                    (check.ErrorKind != AccountErrorKind.None && check.ErrorKind != AccountErrorKind.RateLimited))
                    throw new InvalidOperationException("선택 계정의 인증을 갱신·확인하지 못해 Claude Code 로그인을 바꾸지 않았습니다. 연결 상태를 확인해 주세요.");
                SetFooterText(view.Label + "로 Claude Code 로그인을 바꾸는 중…");
                List<KeyValuePair<int, string>> slots = ClaudeSlots();
                result = await Task.Run(delegate { return _claudeCodeSwitcher.SwitchTo(targetNumber, slots); });
            }
            catch (InvalidOperationException ex) { result = AccountSwitchResult.Failed(false, ex.Message); }
            catch
            {
                result = AccountSwitchResult.Failed(false, "계정 전환 중 예상하지 못한 오류가 발생했습니다. 인증정보 내용은 표시하지 않았습니다.");
            }
            finally { _accountOperationGate.Release(); }
            try { await RefreshAccountsAsync(true); }
            finally
            {
                _switchingAccount = false;
                if (!_disposed)
                {
                    _accountTimer.Start();
                    SetCodexLoginButtonsEnabled(true);
                    _refreshButton.IsEnabled = true;
                    _compactRefreshButton.IsEnabled = true;
                    _accountCountDecreaseButton.IsEnabled = _accountCount > 1;
                    _accountCountIncreaseButton.IsEnabled = _accountCount < 4;
                    _resumeRefresh.TryRunPending();
                }
            }
            if (_disposed) return;
            BindAccountPage();
            SetFooterText(result.Message);
            if (!result.Success) ShowModal("Claude Code 계정 전환 실패", result.Message, null, "확인", null, null, null);
        }

        private void SetCodexLoginButtonsEnabled(bool enabled)
        {
            foreach (AccountView account in new AccountView[] { _account1, _account2 })
            {
                UpdateCodexLoginButton(account, enabled);
                account.LoginButton.IsEnabled = enabled;
                account.LogoutButton.IsEnabled = enabled;
            }
        }

        private void UpdateCodexLoginButton(AccountView view, bool enabled = true)
        {
            if (view == null || view.State == null) return;
            if (view.Client == null || !view.Client.Provider.Supports(AccountCapabilities.AppSwitch))
            {
                view.CodexLoginButton.Visibility = Visibility.Collapsed;
                view.CompactCodexLoginButton.Visibility = Visibility.Collapsed;
                return;
            }
            int? activeNumber = view.Client.Provider.Id == AccountProviders.Claude.Id ? _activeClaudeAccountNumber : _activeCodexAccountNumber;
            bool active = activeNumber.HasValue && activeNumber.Value == view.State.Number;
            string app = view.Client.Provider.AppName;
            // Switching only changes Claude Code's sign-in; without Claude Code there is nothing to switch, and usage never needs it.
            bool available = view.Client.Provider.Id != AccountProviders.Claude.Id || _claudeCodeSwitcher == null || _claudeCodeSwitcher.IsInstalled;
            string tip = available ? null : "Claude Code를 쓰는 경우에만 필요한 기능입니다. 사용량·초기화권·구독 날짜 표시에는 Claude Code가 필요 없습니다.";
            view.CodexLoginButton.Content = active ? app + " 다시 연결" : app + "로 전환";
            view.CodexLoginButton.IsEnabled = enabled && !_switchingAccount && available;
            view.CompactCodexLoginButton.Content = active ? "재연결" : "전환";
            view.CompactCodexLoginButton.IsEnabled = enabled && !_switchingAccount && available;
            foreach (Button button in new[] { view.CodexLoginButton, view.CompactCodexLoginButton })
            { button.ToolTip = tip; ToolTipService.SetShowOnDisabled(button, true); }
            string prefix = "현재 " + app + " · ";
            if (active && !view.Identity.Text.StartsWith(prefix, StringComparison.Ordinal))
            {
                view.Identity.Text = prefix + view.Identity.Text;
            }
        }

        private static bool TrySetClipboardText(string text)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    return true;
                }
                catch
                {
                    if (attempt < 5)
                    {
                        Thread.Sleep(70);
                    }
                }
            }
            return false;
        }

        private void ConfirmLogout(AccountView view)
        {
            ShowModal(view.Label + " 연결 해제",
                "이 미터기 전용 프로필에서만 로그아웃합니다. 다른 앱과 다른 공급자의 로그인에는 영향을 주지 않습니다.",
                null, "연결 해제", "취소", delegate { LogoutConfirmed(view); }, null,
                view.Client == null ? ModalBadgeNotice : view.Client.Provider.Symbol);
        }

        private async void LogoutConfirmed(AccountView view)
        {
            if (view == null || view.Client == null || _switchingAccount) return;
            IUsageAccount targetClient = view.Client;
            view.LogoutButton.IsEnabled = false;
            await _accountOperationGate.WaitAsync();
            try
            {
                await targetClient.LogoutAsync();
            }
            catch (Exception ex)
            {
                if (Object.ReferenceEquals(view.Client, targetClient))
                    view.Status.Text = "로그아웃 실패: " + ex.Message;
            }
            finally
            {
                _accountOperationGate.Release();
                view.LogoutButton.IsEnabled = !_switchingAccount;
            }
            await RefreshAccountsAsync();
        }

        internal const string ModalBadgeUpdate = "⬆", ModalBadgeNotice = "!";

        // badge: the provider symbol (Codex ◎, Claude ✳) for account flows, ModalBadgeUpdate for updates, otherwise a notice.
        private void ShowModal(string title, string message, string code, string primaryText,
            string secondaryText, Action primaryAction, Action secondaryAction, string badge = ModalBadgeNotice)
        {
            _modalBadgeText.Text = badge;
            _modalTitle.Text = title;
            _modalMessage.Text = message;
            _modalCode.Text = code ?? String.Empty;
            _modalCodePanel.Visibility = String.IsNullOrWhiteSpace(code) ? Visibility.Collapsed : Visibility.Visible;
            _modalPrimaryButton.Content = String.IsNullOrWhiteSpace(primaryText) ? "확인" : primaryText;
            _modalSecondaryButton.Content = secondaryText ?? String.Empty;
            _modalSecondaryButton.Visibility = String.IsNullOrWhiteSpace(secondaryText) ? Visibility.Collapsed : Visibility.Visible;
            _modalPrimaryAction = primaryAction;
            _modalSecondaryAction = secondaryAction;
            _modalInputPanel.Visibility = Visibility.Collapsed;
            _modalOverlay.Visibility = Visibility.Visible;
            _modalScrollViewer.ScrollToHome();
            _modalPrimaryButton.Focus();
        }

        // A modal with one text field and a choice; ShowModal (and closing) hides them again.
        private void ShowInputModal(string title, string message, string input, string[] choices, int choice, string linkText, Action link,
            string primaryText, Action primaryAction, string badge)
        {
            ShowModal(title, message, null, primaryText, "취소", primaryAction, null, badge);
            _modalInput.Text = input ?? String.Empty;
            _modalChoice.ItemsSource = choices;
            _modalChoice.SelectedIndex = choice;
            _modalInputLinkButton.Content = linkText;
            _modalInputLinkAction = link;
            _modalInputPanel.Visibility = Visibility.Visible;
            _modalInput.Focus();
            _modalInput.SelectAll();
        }

        private void HideModal()
        {
            _modalInputPanel.Visibility = Visibility.Collapsed;
            _modalInputLinkAction = null;
            _modalOverlay.Visibility = Visibility.Collapsed;
            _modalPrimaryAction = null;
            _modalSecondaryAction = null;
        }

        private void ModalPrimaryClick(object sender, RoutedEventArgs e)
        {
            Action action = _modalPrimaryAction;
            HideModal();
            if (action != null)
            {
                action();
            }
        }

        private void ModalSecondaryClick(object sender, RoutedEventArgs e)
        {
            Action action = _modalSecondaryAction;
            HideModal();
            if (action != null)
            {
                action();
            }
        }

        private void UpdateAccount(AccountView view, AccountSnapshot snapshot)
        {
            if (view.HistoryAccountKey != null && view.HistoryAccountKey != snapshot.HistoryKey)
                HideUsageHistory(view);
            if (view.State != null) snapshot = SelectQuotaGroup(snapshot, view.State.QuotaGroupIndex);
            view.LastSnapshot = snapshot;
            RenderQuotaGroupBar(_window, Object.ReferenceEquals(view, _account1) ? "Account1" : "Account2", snapshot);
            RenderScopedLimits(_window, Object.ReferenceEquals(view, _account1) ? "Account1" : "Account2", snapshot, false);
            AlignScopedLimits();
            AccountProvider provider = AccountProviders.For(snapshot);
            view.TitleText.Text = provider.CardTitle(view.Label);
            view.CompactTitleText.Text = provider.CardTitle(view.Label);
            bool extras = provider.Supports(AccountCapabilities.UsageExtras);
            foreach (FrameworkElement element in view.UsageExtras) element.Visibility = extras ? Visibility.Visible : Visibility.Collapsed;
            view.LoginButton.Content = snapshot.IsAuthenticated ? "연결 ▾" : "연결";
            view.LoginButton.Visibility = Visibility.Visible;
            if (!snapshot.IsAuthenticated)
            {
                view.Identity.Text = snapshot.Pending ? PendingText : "연결되지 않음";
                view.LoginButton.Visibility = snapshot.Pending ? Visibility.Collapsed : Visibility.Visible;
                view.CodexLoginButton.Visibility = Visibility.Collapsed;
                view.CompactCodexLoginButton.Visibility = Visibility.Collapsed;
                view.LogoutButton.Visibility = Visibility.Collapsed;
                ClearWindow(view.PrimaryName, view.PrimaryValue, view.PrimaryBar, view.PrimaryPaceBar, view.PrimaryPace, view.PrimaryTimeBar, view.PrimaryReset, view.PrimaryRemaining, "단기 한도", false);
                ClearWindow(view.SecondaryName, view.SecondaryValue, view.SecondaryBar, view.SecondaryPaceBar, view.SecondaryPace, view.SecondaryTimeBar, view.SecondaryReset, view.SecondaryRemaining, "장기 한도", true);
                ClearAccountExtras(view, provider);
                view.Status.Text = snapshot.Pending ? String.Empty : String.IsNullOrWhiteSpace(snapshot.Error)
                    ? "연결 버튼으로 이 칸 전용 계정을 등록하세요."
                    : snapshot.Error;
                view.Status.Visibility = snapshot.Pending ? Visibility.Hidden : Visibility.Visible;
                UpdateCompactAccount(view, snapshot);
                return;
            }

            string identity = String.IsNullOrWhiteSpace(snapshot.Email) ? provider.DisplayName + " 계정" : snapshot.Email;
            if (!String.IsNullOrWhiteSpace(snapshot.PlanType))
            {
                identity += "  ·  " + PlanLabel(snapshot);
            }
            view.Identity.Text = identity;
            view.CodexLoginButton.Visibility = provider.Supports(AccountCapabilities.AppSwitch) ? Visibility.Visible : Visibility.Collapsed;
            view.CompactCodexLoginButton.Visibility = view.CodexLoginButton.Visibility;
            view.LogoutButton.Visibility = Visibility.Visible;
            UpdateCodexLoginButton(view);
            bool firstUse = StartsOnFirstUse(provider);
            UpdateWindow(view.PrimaryName, view.PrimaryValue, view.PrimaryBar, view.PrimaryPaceBar, view.PrimaryPace, view.PrimaryTimeBar, view.PrimaryReset, view.PrimaryRemaining, snapshot.Primary, "단기 한도", false, firstUse);
            UpdateWindow(view.SecondaryName, view.SecondaryValue, view.SecondaryBar, view.SecondaryPaceBar, view.SecondaryPace, view.SecondaryTimeBar, view.SecondaryReset, view.SecondaryRemaining, snapshot.Secondary, "장기 한도", true, firstUse);
            if (snapshot.Primary == null && snapshot.Secondary != null && String.IsNullOrEmpty(snapshot.Error))
            {
                view.PrimaryName.Text = "5시간 한도";
                view.PrimaryValue.Text = "미제공";
                view.PrimaryReset.Text = "현재 계정 응답에 없는 한도";
            }
            if (extras)
            {
                UpdateResetCredits(view, snapshot, DateTime.Now);
                UpdateUsage(view, snapshot);
            }
            if (!String.IsNullOrWhiteSpace(snapshot.Error))
            {
                view.Status.Text = snapshot.Error;
                view.Status.Visibility = Visibility.Visible;
            }
            else if (!String.IsNullOrWhiteSpace(snapshot.HistoryError))
            {
                view.Status.Text = snapshot.HistoryError;
                view.Status.Visibility = Visibility.Visible;
            }
            else if (!String.IsNullOrWhiteSpace(snapshot.UsageError))
            {
                view.Status.Text = snapshot.UpdatedAt.ToString("HH:mm:ss") + " · 사용 기록 미제공";
                view.Status.Visibility = Visibility.Visible;
            }
            else
            {
                view.Status.Text = snapshot.UpdatedAt.ToString("HH:mm:ss") + " · 모든 데이터 갱신";
                view.Status.Visibility = Visibility.Hidden;
            }
            UpdateCompactAccount(view, snapshot);
            Find<Button>("CompactAccount" + (Object.ReferenceEquals(view, _account1) ? "1" : "2") + "HistoryButton").ToolTip =
                String.IsNullOrEmpty(snapshot.HistoryError) ? "계정별 사용량 이력 · 초기화 전 잔여량" : snapshot.HistoryError;
        }

        private void ShowUsageHistory(AccountView view, bool compact)
        {
            string key = view.LastSnapshot == null ? null : view.LastSnapshot.HistoryKey;
            int slot = Object.ReferenceEquals(view, _account1) ? 0 : 1;
            view.HistoryAccountKey = key;
            _layoutView.ShowHistory(slot, compact, new UsageHistoryView(_usageHistory, key,
                delegate { _layoutView.HideHistory(slot, compact); }));
        }

        private void HideUsageHistory(AccountView view)
        {
            if (_layoutView == null) return;
            int slot = Object.ReferenceEquals(view, _account1) ? 0 : 1;
            _layoutView.HideHistory(slot, false); _layoutView.HideHistory(slot, true);
            view.HistoryAccountKey = null;
        }

        private static void ClearAccountExtras(AccountView view, AccountProvider provider)
        {
            bool percent = provider.Id != AccountProviders.Codex.Id;
            SetUsageLabels(view, percent, null);
            view.ResetCreditsValue.Text = "초기화권 --";
            view.ResetCreditsValue.ToolTip = null;
            view.ResetCreditsDetail.Text = "연결 후 보유 여부와 만료일을 표시합니다.";
            view.ResetCreditsDetail.ToolTip = null;
            view.LifetimeValue.Text = "--";
            view.PeakValue.Text = "--";
            view.StreakValue.Text = "--";
            view.LongestTurnValue.Text = percent ? "모델별 7일 --" : "최장 작업 --";
            view.LongestTurnValue.ToolTip = null;
            string unit = percent ? UsageHistoryStats.WeeklyPercentUnit : null;
            RenderUsageGrid(view, new List<DailyUsageBucket>(), unit);
            RenderWeeklyUsage(view, new List<DailyUsageBucket>(), unit);
            view.UsageEmpty.Text = "계정 연결 후 이번 달 사용량이 표시됩니다.";
        }

        private void UpdateCompactAccount(AccountView view, AccountSnapshot snapshot)
        { RenderCompactAccount(_window, view, snapshot, Object.ReferenceEquals(view, _account1) ? 1 : 2); }

        internal static void RenderCompactAccount(Window window, AccountView view, AccountSnapshot snapshot, int slot)
        {
            UpdateSubscription(view, snapshot);
            string prefix = "CompactAccount" + slot;
            RenderQuotaGroupBar(window, prefix, snapshot);
            RenderScopedLimits(window, prefix, snapshot, true);
            TextBlock identity = (TextBlock)window.FindName(prefix + "Identity");
            TextBlock primaryValue = (TextBlock)window.FindName(prefix + "PrimaryValue");
            TextBlock secondaryValue = (TextBlock)window.FindName(prefix + "SecondaryValue");
            TextBlock resetValue = (TextBlock)window.FindName(prefix + "ResetValue");
            AccountProvider provider = AccountProviders.For(snapshot);
            ((TextBlock)window.FindName(prefix + "TitleText")).Text = provider.CardTitle(view.Label ?? "계정 " + slot);
            resetValue.Visibility = provider.Supports(AccountCapabilities.UsageExtras) ? Visibility.Visible : Visibility.Collapsed;
            ((Button)window.FindName(prefix + "CodexLoginButton")).Visibility =
                snapshot != null && snapshot.IsAuthenticated && provider.Supports(AccountCapabilities.AppSwitch) ? Visibility.Visible : Visibility.Collapsed;
            ((Button)window.FindName(prefix + "LoginButton")).Visibility =
                snapshot != null && !snapshot.IsAuthenticated && !snapshot.Pending ? Visibility.Visible : Visibility.Collapsed;
            string primaryLabel = snapshot == null || snapshot.Primary == null ? "5시간" : snapshot.Primary.Name.Replace(" 한도", "");
            string secondaryLabel = snapshot == null || snapshot.Secondary == null ? "주간" : snapshot.Secondary.Name.Replace(" 한도", "");
            ((TextBlock)window.FindName(prefix + "PrimaryName")).Text = primaryLabel;
            ((TextBlock)window.FindName(prefix + "PrimaryTimeName")).Text = primaryLabel;
            ((TextBlock)window.FindName(prefix + "SecondaryName")).Text = secondaryLabel;
            ((TextBlock)window.FindName(prefix + "SecondaryTimeName")).Text = secondaryLabel;

            bool failed = AccountProviders.RefreshFailed(snapshot);
            if (failed) identity.Foreground = BrushFromHex(WarningColor);
            else identity.ClearValue(TextBlock.ForegroundProperty);
            if (snapshot == null || !snapshot.IsAuthenticated)
            {
                string error = snapshot == null || String.IsNullOrEmpty(snapshot.Error) ? null : snapshot.Error;
                identity.Text = failed ? AccountProviders.FailureText(snapshot) :
                    snapshot != null && snapshot.Pending ? PendingText : error ?? "오른쪽 위 '연결 ▾'을 눌러 계정을 등록하세요.";
                identity.ToolTip = error;
                primaryValue.Text = "--";
                secondaryValue.Text = "--";
                view.CompactPrimaryRing.Data = Geometry.Empty;
                view.CompactPrimaryTimeBar.Value = 0.0;
                view.CompactPrimaryTimeValue.Text = "--";
                view.CompactPrimaryRecommendationRing.Data = Geometry.Empty;
                view.CompactSecondaryRing.Data = Geometry.Empty;
                view.CompactSecondaryTimeBar.Value = 0.0;
                view.CompactSecondaryTimeValue.Text = "--";
                view.CompactSecondaryRecommendationRing.Data = Geometry.Empty;
                CardLine.Show(resetValue, "초기화권 --");
                resetValue.ToolTip = null;
                return;
            }

            string accountName = String.IsNullOrWhiteSpace(snapshot.Email) ? provider.DisplayName + " 계정" : snapshot.Email;
            if (!String.IsNullOrWhiteSpace(snapshot.PlanType))
            {
                accountName += " · " + PlanLabel(snapshot);
            }
            identity.Text = accountName;
            identity.ToolTip = String.IsNullOrEmpty(snapshot.Error) ? accountName : snapshot.Error;
            if (failed) identity.Text = AccountProviders.FailureText(snapshot);
            if (snapshot.ErrorKind == AccountErrorKind.RateLimited)
                identity.Text = snapshot.RetryAfterUtc.HasValue
                    ? "요청 제한 대기 · " + snapshot.RetryAfterUtc.Value.ToLocalTime().ToString("HH:mm") + " 이후 재확인"
                    : "요청 제한 대기 중";
            UpdateCompactWindow(primaryValue, view.CompactPrimaryRing, view.CompactPrimaryTimeBar,
                view.CompactPrimaryTimeValue, view.CompactPrimaryRecommendationRing,
                snapshot.Primary, 35.0, new Point(48.0, 48.0), false, StartsOnFirstUse(provider));
            UpdateCompactWindow(secondaryValue, view.CompactSecondaryRing, view.CompactSecondaryTimeBar,
                view.CompactSecondaryTimeValue, view.CompactSecondaryRecommendationRing,
                snapshot.Secondary, 46.0, new Point(60.0, 60.0), true, StartsOnFirstUse(provider));
            if (snapshot.Primary == null && snapshot.Secondary != null && String.IsNullOrEmpty(snapshot.Error))
            {
                primaryValue.Text = "없음";
                view.CompactPrimaryTimeValue.Text = "미제공";
            }

            RenderCompactResets(resetValue, snapshot, DateTime.Now);
        }

        internal static void RenderCompactResets(TextBlock value, AccountSnapshot snapshot, DateTime now)
        {
            ResetCreditsText text = ResetCreditsText.For(snapshot, now);
            CardLine.Show(value, text.CompactWordings);
            SetToolTip(value, text.ToolTip);
        }

        // Runs every second with the countdown; an unchanged text keeps an open tooltip open.
        private static void SetToolTip(FrameworkElement element, string text)
        { if (!Object.Equals(element.ToolTip, text)) element.ToolTip = text; }

        private void ChromeSubscriptionChanged()
        {
            if (_disposed || _window.Dispatcher.HasShutdownStarted) return;
            _window.Dispatcher.BeginInvoke(new Action(async delegate { if (!_disposed) await RefreshAccountsAsync(); }));
        }

        private void ConnectWebSubscription(AccountView view)
        {
            if (_switchingAccount || view.Client == null || view.LastSnapshot == null || !view.LastSnapshot.IsAuthenticated) return;
            if (view.Client.Provider.Supports(AccountCapabilities.ManualSubscription)) { ShowManualSubscriptionModal(view, view.Client, view.LastSnapshot.RemoteAccountId, null); return; }
            if (!view.Client.Provider.Supports(AccountCapabilities.ChromeSubscription)) return;
            ShowChromeSubscriptionModal(view, view.Client, view.LastSnapshot, null);
        }

        private static readonly string[] ManualCycles = { "monthly", "yearly" };

        private void ShowManualSubscriptionModal(AccountView view, IUsageAccount client, string account, string warning)
        {
            AccountProvider provider = client.Provider;
            string anchor, cycle;
            if (!AntigravityUsageAccount.ReadManualInput(client.ProfileRoot, account, out anchor, out cycle)) { anchor = null; cycle = "monthly"; }
            ShowInputModal("구독 갱신일 입력", (warning ?? String.Empty) +
                provider.WebName + " 구독 갱신일은 앱에서 조회할 수 없어 직접 입력합니다. 결제한 날짜나 다음 결제일을 2026-08-15처럼 입력하고 반복 주기를 고르세요. " +
                "이후 날짜는 미터기가 매월·매년 자동으로 넘깁니다.\n\n비우고 저장하면 입력한 갱신일을 지웁니다.",
                warning == null ? anchor : _modalInput.Text, new[] { "매월", "매년" }, warning == null ? Math.Max(0, Array.IndexOf(ManualCycles, cycle)) : Math.Max(0, _modalChoice.SelectedIndex),
                provider.WebName + " 결제일 확인 ↗", delegate {
                    try { Process.Start(new ProcessStartInfo(provider.BillingUrl) { UseShellExecute = true }); }
                    catch (Exception) { }
                }, "저장", delegate { SaveManualSubscription(view, client, account); }, provider.Symbol);
        }

        private void SaveManualSubscription(AccountView view, IUsageAccount client, string account)
        {
            string text = (_modalInput.Text ?? String.Empty).Trim().Replace('.', '-').Replace('/', '-');
            DateTime date;
            if (text.Length > 0 && !DateTime.TryParseExact(text, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            { ShowManualSubscriptionModal(view, client, account, "⚠ 날짜를 2026-08-15 형식으로 입력해 주세요.\n\n"); return; }
            try
            {
                AntigravityUsageAccount.SaveManualSubscription(client.ProfileRoot, account,
                    text.Length == 0 ? null : DateTime.ParseExact(text, "yyyy-M-d", CultureInfo.InvariantCulture).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ManualCycles[Math.Max(0, _modalChoice.SelectedIndex)]);
            }
            catch (Exception error) { ShowModal("구독 갱신일", "갱신일을 저장하지 못했습니다. " + error.Message, null, "확인", null, null, null); return; }
            AccountState state = _accounts.FirstOrDefault(item => Object.ReferenceEquals(item.Client, client));
            if (state == null || state.LastSnapshot == null) return;
            state.LastSnapshot.Subscription = AntigravityUsageAccount.ReadManualSubscription(client.ProfileRoot, account, DateTime.Now);
            if (Object.ReferenceEquals(view.State, state)) UpdateAccount(view, state.LastSnapshot);
            PublishWindowsWidget(true);
        }

        internal const string ChromeScriptOpenedNotice = "✓ 크롬에서 스크립트 설치 페이지를 열었습니다. 탬퍼몽키 창에서 ‘설치’를 누른 뒤, 이 창의 ‘크롬 열기’를 눌러 연결을 마치세요.\n\n";

        private void ShowChromeSubscriptionModal(AccountView view, IUsageAccount client, AccountSnapshot snapshot, string notice)
        {
            AccountProvider provider = client.Provider;
            ShowModal("크롬 구독 연결", (notice ?? String.Empty) +
                "평소 쓰시는 크롬의 로그인과 저장된 비밀번호를 그대로 이용합니다.\n\n처음 한 번 ‘스크립트 설치’를 눌러 탬퍼몽키에 추가하세요. 설치 후 미터기의 구독 날짜를 다시 눌러 ‘크롬 열기’를 선택하면 연결됩니다. 이후에는 크롬의 " +
                provider.WebName + " 구독 페이지를 열면 자동으로 반영됩니다.\n\n확인할 계정: " + snapshot.Email,
                null, "크롬 열기", "스크립트 설치",
                delegate {
                    try
                    {
                        // Each card registers its own verified owner; the page data is routed only to a matching slot.
                        if (client is ClaudeUsageAccount)
                            ChromeSubscriptionBridge.RegisterClaude(client.ProfileRoot, snapshot.RemoteAccountId, snapshot.RemoteOrganizationId, snapshot.Email);
                        else ChromeSubscriptionBridge.Register(client.ProfileRoot, snapshot.Email, snapshot.PlanType);
                        ChromeSubscriptionBridge.OpenConnection(provider.BillingUrl);
                    }
                    catch (Exception error) { ShowModal("크롬 연결", error.Message, null, "확인", null, null, null); } },
                delegate {
                    try { ChromeSubscriptionBridge.OpenChrome(ChromeSubscriptionBridge.ScriptUrl); }
                    catch (Exception error) { ShowModal("스크립트 설치", error.Message, null, "확인", null, null, null); return; }
                    // Installing is only the first step, so the connection dialog comes straight back with its next step.
                    ShowChromeSubscriptionModal(view, client, snapshot, ChromeScriptOpenedNotice);
                }, provider.Symbol);
        }

        private static bool HasScopedLimits(AccountSnapshot snapshot)
        { return snapshot != null && snapshot.IsAuthenticated && snapshot.ScopedLimits != null && snapshot.ScopedLimits.Count > 0; }

        // The full-mode cards stand side by side with aligned rows, so a card without a model limit keeps the line's
        // height empty while the other card shows one.
        private void AlignScopedLimits()
        {
            bool any = HasScopedLimits(_account1.LastSnapshot) || HasScopedLimits(_account2.LastSnapshot);
            foreach (AccountView view in new[] { _account1, _account2 })
                if (!HasScopedLimits(view.LastSnapshot))
                    ((FrameworkElement)_window.FindName((Object.ReferenceEquals(view, _account1) ? "Account1" : "Account2") + "ScopedLimit")).Visibility =
                        any ? Visibility.Hidden : Visibility.Collapsed;
        }

        private const string WeeklyGaugeToolTip = "주간: 진한 보라는 현재 값, 아래의 연한 보라는 권장량";

        // Model-scoped weekly limits (Claude Max's Fable): a small remaining-% label directly under the weekly ring
        // in widget mode and under the weekly display in full mode, sharing the weekly reset time; hidden when absent.
        internal static void RenderScopedLimits(Window window, string prefix, AccountSnapshot snapshot, bool compact)
        {
            FrameworkElement host = (FrameworkElement)window.FindName(prefix + "ScopedLimit");
            TextBlock value = (TextBlock)window.FindName(prefix + "ScopedLimitValue");
            List<RateWindow> limits = HasScopedLimits(snapshot) ? snapshot.ScopedLimits : new List<RateWindow>();
            host.Visibility = limits.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            string detail = limits.Count == 0 ? null : String.Join("\n", limits.Select(limit => limit.Name + " 주간 한도 " +
                RemainingPercentText(limit) + " 남음 · " + (limit.ResetsAt.HasValue
                    ? "초기화 " + FormatReset(limit.ResetsAt.Value) + " (" + FormatRemaining(limit.ResetsAt.Value) + ")" : "초기화 정보 없음")));
            RateWindow first = limits.FirstOrDefault();
            value.Text = first == null ? String.Empty : first.Name + " " + RemainingPercentText(first);
            host.ToolTip = detail;
            if (compact)
            {
                FrameworkElement gauge = (FrameworkElement)window.FindName(prefix + "SecondaryGauge");
                gauge.ToolTip = detail == null ? WeeklyGaugeToolTip : WeeklyGaugeToolTip + "\n" + detail;
            }
        }

        private static string RemainingPercentText(RateWindow limit)
        { return Math.Round(Math.Max(0.0, Math.Min(100.0, limit.RemainingPercent))).ToString("0") + "%"; }

        private static void UpdateSubscription(AccountView view, AccountSnapshot snapshot)
        {
            AccountProvider provider = AccountProviders.For(snapshot);
            bool supported = provider.Supports(AccountCapabilities.SubscriptionDate);
            foreach (TextBlock label in new[] { view.SubscriptionValue, view.CompactSubscriptionValue })
            {
                label.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
                label.IsHitTestVisible = supported;
                label.Focusable = supported;
            }
            if (!supported) return;
            AccountSubscriptionInfo subscription = snapshot == null ? null : snapshot.Subscription;
            bool authenticated = snapshot != null && snapshot.IsAuthenticated;
            // A connected account without a date invites the Chrome connection instead of reporting a dead end.
            bool manual = provider.Supports(AccountCapabilities.ManualSubscription);
            bool chip = authenticated && (manual || provider.Supports(AccountCapabilities.ChromeSubscription)) && AccountSubscription.IsMissing(subscription, DateTime.Today);
            string[] wordings = !authenticated ? new[] { "구독 날짜 --" } : chip ? new[] { manual ? ManualSubscriptionChipText : SubscriptionChipText } : AccountSubscription.Wordings(subscription, DateTime.Today);
            string detail = subscription == null ? (manual ? "구독 갱신일을 직접 입력하면 남은 날짜를 표시합니다." : "계정의 구독 정보를 확인한 뒤 표시합니다.") : subscription.Error;
            if (subscription != null && subscription.Date.HasValue)
                detail = subscription.Date.Value.ToString(manual ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm") + " · " + (manual ? "직접 입력한 갱신일입니다." :
                    subscription.Kind == "period" ? "확인된 이용 기간이며 자동 갱신 여부는 미확인입니다." : "계정의 결제 정보에서 확인한 날짜입니다.") +
                    (String.IsNullOrWhiteSpace(subscription.Error) ? "" : "\n" + subscription.Error);
            foreach (TextBlock label in new[] { view.SubscriptionValue, view.CompactSubscriptionValue })
            {
                CardLine.Show(label, wordings);
                label.ToolTip = (detail ?? "") + (manual ? "\n클릭하여 갱신일 입력·변경" : "\n클릭하여 크롬 열기 · 탬퍼몽키 연결 스크립트 최초 1회 설치");
                // Runs every second with the countdown; the look changes only when the chip state does.
                if (Object.ReferenceEquals(label.Tag, SubscriptionChipTag) == chip) continue;
                label.Tag = chip ? SubscriptionChipTag : null;
                label.TextDecorations = chip ? null : TextDecorations.Underline;
                label.Foreground = chip ? SubscriptionChipForeground : SubscriptionDateForeground;
                label.FontWeight = chip ? FontWeights.SemiBold : FontWeights.Normal;
                label.Padding = chip ? new Thickness(7.0, 0.0, 7.0, 0.0) : new Thickness(0.0);
                // The pill needs the laid-out size; hooked here so the Win+W renderer's own labels get it too.
                label.SizeChanged -= RepaintSubscriptionChip;
                label.SizeChanged += RepaintSubscriptionChip;
                PaintSubscriptionChip(label);
            }
        }

        private static void RepaintSubscriptionChip(object sender, SizeChangedEventArgs e) { PaintSubscriptionChip((TextBlock)sender); }

        internal const string SubscriptionChipText = "구독 날짜 연결 ↗", ManualSubscriptionChipText = "갱신일 입력 ↗";
        private static readonly object SubscriptionChipTag = new object();
        private static readonly Brush SubscriptionChipForeground = BrushFromHex("#8DE0C4"), SubscriptionDateForeground = BrushFromHex("#B8C8D7");

        // A pill behind the text; TextBlock has no corner radius, so the brush is redrawn at the rendered size.
        private static void PaintSubscriptionChip(TextBlock label)
        {
            double width = label.ActualWidth, height = label.ActualHeight;
            if (!Object.ReferenceEquals(label.Tag, SubscriptionChipTag) || width <= 1.0 || height <= 1.0) { label.Background = null; return; }
            Rect bounds = new Rect(0.0, 0.0, width, height);
            double radius = (height - 1.0) / 2.0;
            DrawingBrush brush = new DrawingBrush(new GeometryDrawing(BrushFromHex("#203B33"), new Pen(BrushFromHex("#2F9E7E"), 1.0),
                new RectangleGeometry(new Rect(0.5, 0.5, width - 1.0, height - 1.0), radius, radius)))
            { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds, ViewportUnits = BrushMappingMode.Absolute, Viewport = bounds };
            brush.Freeze();
            label.Background = brush;
        }

        private static void UpdateCompactWindow(TextBlock value, System.Windows.Shapes.Path usageRing,
            ProgressBar timeBar, TextBlock timeValue, System.Windows.Shapes.Path recommendationRing,
            RateWindow window, double usageRadius, Point center, bool weekly, bool startsOnFirstUse)
        {
            Brush brush = GetLimitBrush(weekly);
            value.Foreground = BrushFromHex("#F4F4F5");
            usageRing.Stroke = brush;
            if (window == null)
            {
                value.Text = "--";
                usageRing.Data = Geometry.Empty;
                timeBar.Value = 0.0;
                timeValue.Text = "--";
                recommendationRing.Data = Geometry.Empty;
                return;
            }
            value.Text = Math.Round(window.RemainingPercent).ToString("0") + "%";
            double elapsed = GetElapsedPercent(window);
            double recommendedRemaining = 100.0 - elapsed;
            Geometry recommendation = CreateArcGeometry(recommendedRemaining, usageRadius, center);
            recommendationRing.Data = recommendation;
            usageRing.Data = CreateArcGeometry(window.RemainingPercent, usageRadius, center);
            if (window.ResetsAt.HasValue && window.DurationMinutes > 0)
            {
                timeBar.Value = 100.0 - elapsed;
                timeValue.Text = FormatCompactRemaining(window.ResetsAt.Value);
            }
            else
            {
                timeBar.Value = 0.0;
                timeValue.Text = startsOnFirstUse && Unused(window) ? "사용 전" : "정보 없음";
            }
        }

        // Antigravity starts a limit's cycle at first use, so a full limit without a reset instant has not started yet.
        // Other providers keep their missing-reset wording.
        internal const string UnusedResetText = "사용 전 · 첫 사용 시 시작";
        internal static bool StartsOnFirstUse(AccountProvider provider) { return provider.Id == AccountProviders.Antigravity.Id; }
        internal static bool Unused(RateWindow window)
        { return window != null && !window.ResetsAt.HasValue && window.RemainingPercent >= 100.0; }

        // The card shows one model family at a time; history, tray and the Windows widget keep the default family.
        internal static AccountSnapshot SelectQuotaGroup(AccountSnapshot snapshot, int index)
        {
            List<QuotaGroup> groups = snapshot == null ? null : snapshot.QuotaGroups;
            if (groups == null || groups.Count < 2) return snapshot;
            index = ((index % groups.Count) + groups.Count) % groups.Count;
            if (index == snapshot.QuotaGroupIndex) return snapshot;
            AccountSnapshot copy = snapshot.ShallowCopy();
            copy.QuotaGroupIndex = index; copy.Primary = groups[index].Primary; copy.Secondary = groups[index].Secondary;
            return copy;
        }

        // prefix "Account1" (full card) or "CompactAccount1" (widget card). Hidden unless there are families to page through.
        internal static void RenderQuotaGroupBar(Window window, string prefix, AccountSnapshot snapshot)
        {
            FrameworkElement bar = window.FindName(prefix + "QuotaGroupBar") as FrameworkElement;
            if (bar == null) return;
            List<QuotaGroup> groups = snapshot == null || !snapshot.IsAuthenticated ? null : snapshot.QuotaGroups;
            bar.Visibility = groups != null && groups.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            // The arrows follow the bar themselves, so header layout and its checks never count hidden buttons.
            foreach (UIElement child in ((Panel)bar).Children) child.Visibility = bar.Visibility;
            if (bar.Visibility != Visibility.Visible) return;
            int index = Math.Max(0, Math.Min(groups.Count - 1, snapshot.QuotaGroupIndex));
            TextBlock name = (TextBlock)window.FindName(prefix + "QuotaGroupName");
            name.Text = groups[index].Name + " " + (index + 1) + "/" + groups.Count;
            bar.ToolTip = "모델군별 한도 · " + String.Join(", ", groups.Select(group => group.Name)) + "\n화살표로 넘겨 봅니다. 기본은 " + groups[0].Name + "입니다.";
        }

        private void ShiftQuotaGroup(AccountView view, int step)
        {
            AccountState state = view.State;
            List<QuotaGroup> groups = state == null || state.LastSnapshot == null ? null : state.LastSnapshot.QuotaGroups;
            if (groups == null || groups.Count < 2) return;
            state.QuotaGroupIndex = ((state.QuotaGroupIndex + step) % groups.Count + groups.Count) % groups.Count;
            UpdateAccount(view, state.LastSnapshot);
        }

        private static void UpdateUsage(AccountView view, AccountSnapshot snapshot)
        {
            UsageSummary usage = snapshot.Usage;
            bool percent = snapshot.UsageUnit == UsageHistoryStats.WeeklyPercentUnit;
            SetUsageLabels(view, percent, usage == null ? null : usage.RecordedSince);
            view.LifetimeValue.Text = usage == null ? "--" : percent ? FormatUsagePercent(usage.LifetimePercent) : FormatTokenCount(usage.LifetimeTokens);
            view.PeakValue.Text = usage == null ? "--" : percent ? FormatUsagePercent(usage.PeakDailyPercent) : FormatTokenCount(usage.PeakDailyTokens);
            view.StreakValue.Text = usage == null || !usage.CurrentStreakDays.HasValue
                ? "--"
                : usage.CurrentStreakDays.Value.ToString() + "일" +
                  (usage.LongestStreakDays.HasValue ? " / " + usage.LongestStreakDays.Value.ToString() + "일" : String.Empty);
            if (percent)
            {
                // Per-model share of the 7-day usage replaces the Codex-only longest-turn text in the same slot.
                List<ModelUsageShare> shares = snapshot.ModelShares ?? new List<ModelUsageShare>();
                view.LongestTurnValue.Text = shares.Count == 0 ? "모델별 7일 --" :
                    "7일 " + String.Join(" · ", shares.Take(2).Select(share => share.Name + " " + FormatUsagePercent(share.Percent)));
                view.LongestTurnValue.ToolTip = shares.Count == 0 ? AccountProviders.For(snapshot).DisplayName + "가 모델별 7일 사용 비중을 제공하지 않았습니다." :
                    "최근 7일 모델별 사용 비중\n" + String.Join("\n", shares.Select(share => share.Name + " " + FormatUsagePercent(share.Percent)));
            }
            else
            {
                view.LongestTurnValue.ToolTip = null;
                view.LongestTurnValue.Text = usage == null || !usage.LongestRunningTurnSeconds.HasValue
                    ? "최장 작업 --"
                    : "최장 작업 " + FormatDuration(usage.LongestRunningTurnSeconds.Value);
            }
            RenderUsageGrid(view, snapshot.DailyUsage, snapshot.UsageUnit);
            RenderWeeklyUsage(view, snapshot.DailyUsage, snapshot.UsageUnit);
        }

        // Claude statistics are % of the weekly limit from the meter's own records, never tokens.
        private static void SetUsageLabels(AccountView view, bool percent, DateTime? since)
        {
            view.LifetimeLabel.Text = !percent ? "누적 토큰" : since.HasValue ? "누적 % · " + since.Value.ToString("M/d") + "~" : "누적 % (주간 한도)";
            view.PeakLabel.Text = percent ? "최고 일간 %" : "최고 일간";
            view.StreakLabel.Text = "연속 사용";
            string help = percent ? "토큰이 아닌 주간 한도 대비 사용 %입니다. 미터기가 기록을 시작한 " +
                (since.HasValue ? since.Value.ToString("yyyy-MM-dd") + " " : "") + "이후의 기록만 포함합니다." : null;
            view.LifetimeValue.ToolTip = help; view.PeakValue.ToolTip = help; view.StreakValue.ToolTip = help;
        }

        private static string FormatUsagePercent(double? value)
        {
            if (!value.HasValue) return "--";
            return (value.Value >= 10 || value.Value == 0 ? value.Value.ToString("0") : value.Value.ToString("0.#")) + "%";
        }

        private static double BucketValue(DailyUsageBucket bucket, bool percent) { return percent ? bucket.Percent : bucket.Tokens; }
        private static string FormatAmount(double value, bool percent) { return percent ? FormatUsagePercent(value) : FormatTokenCount((long)value); }

        private static void RenderUsageGrid(AccountView view, List<DailyUsageBucket> buckets, string unit)
        {
            bool percent = unit == UsageHistoryStats.WeeklyPercentUnit;
            view.UsageGrid.Children.Clear();
            view.CalendarDetailLevel = GetCalendarDetailLevel(view.UsageGrid.ActualHeight);
            DateTime currentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            DateTime monthStart = currentMonth.AddMonths(Math.Max(-1, Math.Min(1, view.CalendarMonthOffset)));
            DateTime nextMonth = monthStart.AddMonths(1);
            int daysInMonth = DateTime.DaysInMonth(monthStart.Year, monthStart.Month);
            int leadingCells = (int)monthStart.DayOfWeek;
            Dictionary<DateTime, double> byDate = new Dictionary<DateTime, double>();
            if (buckets != null)
            {
                foreach (DailyUsageBucket bucket in buckets)
                {
                    DateTime date = bucket.Date.Date;
                    if (date >= monthStart && date < nextMonth)
                    {
                        byDate[date] = BucketValue(bucket, percent);
                    }
                }
            }
            double monthTotal = byDate.Values.Sum();
            double maximum = byDate.Count == 0 ? 1.0 : Math.Max(percent ? 0.01 : 1.0, byDate.Values.Max());
            view.CalendarTitle.Text = monthStart.ToString("yyyy년 M월") + " · " + FormatAmount(monthTotal, percent);
            view.CalendarTitle.ToolTip = percent ? "날짜별 주간 한도 사용 % (미터기 기록 기준, 토큰 아님)" : null;
            view.CalendarPreviousButton.IsEnabled = view.CalendarMonthOffset > -1;
            view.CalendarNextButton.IsEnabled = view.CalendarMonthOffset < 1;
            view.UsageEmpty.Visibility = byDate.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            view.UsageEmpty.Text = percent ? monthStart.ToString("M월") + " 미터기 기록이 없습니다. 기록은 미터기 실행 중에만 쌓입니다."
                : monthStart.ToString("M월") + " 사용 기록이 없습니다.";

            for (int slot = 0; slot < 42; slot++)
            {
                int dayNumber = slot - leadingCells + 1;
                if (dayNumber < 1 || dayNumber > daysInMonth)
                {
                    Border blank = new Border();
                    blank.Margin = new Thickness(2);
                    blank.CornerRadius = new CornerRadius(5);
                    blank.Background = new SolidColorBrush(Color.FromRgb(25, 25, 25));
                    blank.Opacity = 0.42;
                    view.UsageGrid.Children.Add(blank);
                    continue;
                }

                DateTime date = monthStart.AddDays(dayNumber - 1);
                double tokens;
                byDate.TryGetValue(date, out tokens);
                double intensity = Math.Sqrt(Math.Max(0.0, Math.Min(1.0, tokens / maximum)));
                byte red = (byte)Math.Round(36.0 + 4.0 * intensity);
                byte green = (byte)Math.Round(36.0 + 77.0 * intensity);
                byte blue = (byte)Math.Round(36.0 + 55.0 * intensity);

                Border cell = new Border();
                cell.Margin = new Thickness(2);
                cell.CornerRadius = new CornerRadius(5);
                cell.Background = new SolidColorBrush(Color.FromRgb(red, green, blue));
                cell.BorderThickness = date == DateTime.Today ? new Thickness(1) : new Thickness(0);
                cell.BorderBrush = new SolidColorBrush(Color.FromRgb(114, 212, 181));
                cell.Opacity = date > DateTime.Today ? 0.46 : 1.0;
                cell.ToolTip = date.ToString("M월 d일") + " · " + (percent ? "주간 한도 " + FormatUsagePercent(tokens) + " 사용" : FormatTokenCount((long)tokens) + " 토큰");

                StackPanel content = new StackPanel();
                content.HorizontalAlignment = HorizontalAlignment.Center;
                content.VerticalAlignment = VerticalAlignment.Center;
                TextBlock day = new TextBlock();
                day.Text = date.Day.ToString();
                day.FontSize = 9;
                day.Foreground = date.DayOfWeek == DayOfWeek.Sunday
                    ? new SolidColorBrush(Color.FromRgb(214, 154, 154))
                    : date.DayOfWeek == DayOfWeek.Saturday
                        ? new SolidColorBrush(Color.FromRgb(140, 180, 216))
                        : new SolidColorBrush(Color.FromRgb(183, 183, 190));
                day.HorizontalAlignment = HorizontalAlignment.Center;
                TextBlock amount = new TextBlock();
                amount.Text = tokens == 0.0 || view.CalendarDetailLevel <= 0
                    ? "·"
                    : FormatAmount(tokens, percent);
                amount.FontSize = 8;
                amount.FontWeight = FontWeights.SemiBold;
                amount.Foreground = new SolidColorBrush(Color.FromRgb(239, 253, 250));
                amount.HorizontalAlignment = HorizontalAlignment.Center;
                content.Children.Add(day);
                content.Children.Add(amount);
                cell.Child = content;
                view.UsageGrid.Children.Add(cell);
            }
        }

        private static int GetCalendarDetailLevel(double height)
        {
            if (height >= 210.0) return 2;
            if (height >= 130.0) return 1;
            return 0;
        }

        private static void RenderWeeklyUsage(AccountView view, List<DailyUsageBucket> buckets, string unit)
        {
            bool percent = unit == UsageHistoryStats.WeeklyPercentUnit;
            view.WeeklyUsageGrid.Children.Clear();
            Dictionary<DateTime, double> byDate = new Dictionary<DateTime, double>();
            if (buckets != null)
            {
                foreach (DailyUsageBucket bucket in buckets)
                {
                    byDate[bucket.Date.Date] = Math.Max(0.0, BucketValue(bucket, percent));
                }
            }
            DateTime start = DateTime.Today.AddDays(-6);
            double weeklyTotal = 0.0;
            double maximum = percent ? 0.01 : 1.0;
            for (int day = 0; day < 7; day++)
            {
                double tokens;
                byDate.TryGetValue(start.AddDays(day), out tokens);
                weeklyTotal += tokens;
                maximum = Math.Max(maximum, tokens);
            }
            view.WeeklyUsageValue.Text = "최근 7일 · " + FormatAmount(weeklyTotal, percent);
            view.WeeklyUsageValue.ToolTip = percent ? "주간 한도 대비 사용 % 합계 (미터기 기록 기준)" : null;

            for (int day = 0; day < 7; day++)
            {
                DateTime date = start.AddDays(day);
                double tokens;
                byDate.TryGetValue(date, out tokens);
                Grid slot = new Grid { Margin = new Thickness(1.5, 0.0, 1.5, 0.0), ToolTip = date.ToString("MM'/'dd") + " · " + FormatAmount(tokens, percent) };
                slot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26.0) });
                slot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid barArea = new Grid { Margin = new Thickness(0.0, 0.0, 0.0, 2.0) };
                Border track = new Border { Background = BrushFromHex("#303030"), CornerRadius = new CornerRadius(3.0), VerticalAlignment = VerticalAlignment.Stretch };
                Border fill = new Border {
                    Background = BrushFromHex("#2F9E7E"), CornerRadius = new CornerRadius(3.0), VerticalAlignment = VerticalAlignment.Bottom,
                    Height = tokens <= 0 ? 2.0 : 4.0 + 19.0 * tokens / maximum
                };
                TextBlock dateLabel = new TextBlock {
                    Text = day == 6 ? "오늘" : date.ToString("dd"),
                    FontSize = 8.0,
                    FontWeight = day == 6 ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = day == 6 ? BrushFromHex("#8DE0C4") : BrushFromHex("#A1A1AA"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                barArea.Children.Add(track);
                barArea.Children.Add(fill);
                slot.Children.Add(barArea);
                Grid.SetRow(dateLabel, 1);
                slot.Children.Add(dateLabel);
                view.WeeklyUsageGrid.Children.Add(slot);
            }
        }

        private static void ChangeCalendarMonth(AccountView view, int delta)
        {
            view.CalendarMonthOffset = Math.Max(-1, Math.Min(1, view.CalendarMonthOffset + delta));
            if (view.State != null)
            {
                view.State.CalendarMonthOffset = view.CalendarMonthOffset;
            }
            RenderUsageGrid(view, view.LastSnapshot == null ? null : view.LastSnapshot.DailyUsage, view.LastSnapshot == null ? null : view.LastSnapshot.UsageUnit);
        }

        internal static void UpdateResetCredits(AccountView view, AccountSnapshot snapshot, DateTime now)
        {
            ResetCreditsText text = ResetCreditsText.For(snapshot, now);
            view.ResetCreditsValue.Text = text.Value;
            view.ResetCreditsValue.Foreground = new SolidColorBrush(text.Count > 0 ? Color.FromRgb(141, 224, 196) : Color.FromRgb(161, 161, 170));
            view.ResetCreditsDetail.Text = text.Detail;
            SetToolTip(view.ResetCreditsValue, text.ToolTip);
            SetToolTip(view.ResetCreditsDetail, text.ToolTip);
        }

        private void UpdateFooter()
        {
            string duplicatedIdentity = _accounts
                .Where(delegate(AccountState state)
                {
                    return AccountProviders.DuplicateKey(state.LastSnapshot) != null;
                })
                .GroupBy(delegate(AccountState state) { return AccountProviders.DuplicateKey(state.LastSnapshot); }, StringComparer.Ordinal)
                .Where(delegate(IGrouping<string, AccountState> group) { return group.Count() > 1; })
                .Select(delegate(IGrouping<string, AccountState> group) { return group.Key; })
                .FirstOrDefault();
            string[] failed = _accounts.Where(state => AccountProviders.RefreshFailed(state.LastSnapshot))
                .Select(state => WindowsWidgetBridge.Shown(state).ToString()).ToArray();
            SetFooterWarning(failed.Length > 0);
            if (!String.IsNullOrWhiteSpace(duplicatedIdentity))
            {
                SetFooterText("주의: 여러 칸에 같은 계정이 연결되어 있습니다.");
            }
            else if (failed.Length > 0)
            {
                SetFooterText("계정 " + String.Join(", ", failed) + " 조회 실패 · " + DateTime.Now.ToString("HH:mm") + " 시도");
            }
            else
            {
                SetFooterText("계정 사용량 " + DateTime.Now.ToString("HH:mm:ss") + " 갱신");
            }
        }

        // The dot keeps the last refresh's outcome while other messages pass through the footer text.
        private void SetFooterWarning(bool warning)
        {
            Brush fill = BrushFromHex(warning ? WarningColor : "#2F9E7E");
            _footerStatusDot.Fill = fill;
            _compactFooterStatusDot.Fill = fill;
        }

        private void SetFooterText(string text)
        {
            _footerStatus.Text = text;
            _compactFooterStatus.Text = text;
        }

        private void TurnOffScreen() { PowerActions.TurnOffScreen(_window); }

        public void EnablePhoneRemote() { _phoneRemote.Enable(); }

        private void StartSleep() { StartPower(PowerActions.Sleep, "절전"); }

        private void StartPower(Action action, string name)
        {
            Task.Run(action).ContinueWith(task => _window.Dispatcher.BeginInvoke(new Action(() =>
                SetFooterText(name + " 실패: " + task.Exception.GetBaseException().Message))), TaskContinuationOptions.OnlyOnFaulted);
        }

        private static void UpdateWindow(TextBlock name, TextBlock value, ProgressBar bar, ProgressBar paceBar, TextBlock pace,
            ProgressBar timeBar, TextBlock reset, TextBlock remaining, RateWindow window, string fallbackName, bool weekly, bool startsOnFirstUse)
        {
            if (window == null)
            {
                ClearWindow(name, value, bar, paceBar, pace, timeBar, reset, remaining, fallbackName, weekly);
                return;
            }
            name.Text = window.Name;
            value.Text = Math.Round(window.RemainingPercent).ToString("0") + "%";
            bar.Value = window.RemainingPercent;
            Brush limitBrush = GetLimitBrush(weekly);
            value.Foreground = limitBrush;
            bar.Foreground = limitBrush;
            if (window.ResetsAt.HasValue && window.DurationMinutes > 0)
            {
                timeBar.Value = 100.0 - GetElapsedPercent(window);
                UpdatePace(paceBar, pace, window);
                reset.Text = "초기화 " + FormatReset(window.ResetsAt.Value);
                remaining.Text = FormatRemaining(window.ResetsAt.Value);
            }
            else
            {
                timeBar.Value = 0.0;
                paceBar.Value = 0.0;
                pace.Text = String.Empty;
                pace.Visibility = Visibility.Collapsed;
                reset.Text = startsOnFirstUse && Unused(window) ? UnusedResetText : "초기화 정보 없음";
                remaining.Text = "--";
            }
        }

        // The recommended layer moves with the cycle clock every second, like the time bar under it.
        private static void UpdatePace(ProgressBar paceBar, TextBlock pace, RateWindow window)
        {
            if (!window.ResetsAt.HasValue || window.DurationMinutes <= 0) return;
            double recommended = 100.0 - GetElapsedPercent(window);
            paceBar.Value = recommended;
            SetPaceText(pace, window.RemainingPercent, recommended);
        }

        // Compared on the rounded values the card shows, so the text never contradicts the displayed percentages.
        internal static void SetPaceText(TextBlock pace, double remainingPercent, double recommendedPercent)
        {
            int actual = (int)Math.Round(remainingPercent), recommended = (int)Math.Round(recommendedPercent);
            bool over = actual < recommended;
            pace.Text = "권장 " + recommended.ToString("0") + "% · " + (over ? "-" + (recommended - actual).ToString("0") + "%p 과속" : "여유");
            pace.Foreground = BrushFromHex(over ? WarningColor : "#8DE0C4");
            pace.Visibility = Visibility.Visible;
        }

        private static Brush GetLimitBrush(bool weekly)
        {
            return weekly ? BrushFromHex("#A78BFA") : BrushFromHex("#72D4B5");
        }

        private static void ClearWindow(TextBlock name, TextBlock value, ProgressBar bar, ProgressBar paceBar, TextBlock pace,
            ProgressBar timeBar, TextBlock reset, TextBlock remaining, string fallbackName, bool weekly)
        {
            name.Text = fallbackName;
            value.Text = "--";
            bar.Value = 0;
            paceBar.Value = 0;
            pace.Text = String.Empty;
            pace.Visibility = Visibility.Collapsed;
            Brush limitBrush = GetLimitBrush(weekly);
            value.Foreground = limitBrush;
            bar.Foreground = limitBrush;
            timeBar.Value = 0.0;
            reset.Text = "초기화 --";
            remaining.Text = "--";
        }

        private static double GetElapsedPercent(RateWindow window)
        {
            if (window == null || !window.ResetsAt.HasValue || window.DurationMinutes <= 0) return 0.0;
            DateTime start = window.ResetsAt.Value.AddMinutes(-window.DurationMinutes);
            double elapsedMinutes = (DateTime.Now - start).TotalMinutes;
            return Math.Max(0.0, Math.Min(100.0, 100.0 * elapsedMinutes / window.DurationMinutes));
        }

        private static Geometry CreateArcGeometry(double percent, double radius, Point center)
        {
            double clamped = Math.Max(0.0, Math.Min(100.0, percent));
            if (clamped <= 0.01) return Geometry.Empty;
            if (clamped >= 99.99) return new EllipseGeometry(center, radius, radius);
            double startAngle = -90.0;
            double endAngle = startAngle + clamped * 3.6;
            Point start = new Point(center.X + radius * Math.Cos(startAngle * Math.PI / 180.0),
                center.Y + radius * Math.Sin(startAngle * Math.PI / 180.0));
            Point end = new Point(center.X + radius * Math.Cos(endAngle * Math.PI / 180.0),
                center.Y + radius * Math.Sin(endAngle * Math.PI / 180.0));
            PathFigure figure = new PathFigure();
            figure.StartPoint = start;
            figure.IsClosed = false;
            figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0.0, clamped > 50.0,
                SweepDirection.Clockwise, true));
            PathGeometry geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            return geometry;
        }

        private static string FormatReset(DateTime value)
        {
            return value.ToString("MM'/'dd HH:mm");
        }

        private void UpdateCountdowns()
        {
            UpdateAccountCountdown(_account1);
            UpdateAccountCountdown(_account2);
            UpdateTrayUsage();
        }

        private void UpdateAccountCountdown(AccountView view)
        {
            AccountSnapshot snapshot = view.LastSnapshot;
            if (snapshot == null || !snapshot.IsAuthenticated)
            {
                return;
            }
            if (snapshot.Primary != null && snapshot.Primary.ResetsAt.HasValue)
            {
                view.PrimaryTimeBar.Value = 100.0 - GetElapsedPercent(snapshot.Primary);
                view.PrimaryReset.Text = "초기화 " + FormatReset(snapshot.Primary.ResetsAt.Value);
                view.PrimaryRemaining.Text = FormatRemaining(snapshot.Primary.ResetsAt.Value);
                UpdatePace(view.PrimaryPaceBar, view.PrimaryPace, snapshot.Primary);
            }
            if (snapshot.Secondary != null && snapshot.Secondary.ResetsAt.HasValue)
            {
                view.SecondaryTimeBar.Value = 100.0 - GetElapsedPercent(snapshot.Secondary);
                view.SecondaryReset.Text = "초기화 " + FormatReset(snapshot.Secondary.ResetsAt.Value);
                view.SecondaryRemaining.Text = FormatRemaining(snapshot.Secondary.ResetsAt.Value);
                UpdatePace(view.SecondaryPaceBar, view.SecondaryPace, snapshot.Secondary);
            }
            if (HasScopedLimits(snapshot))
                RenderScopedLimits(_window, Object.ReferenceEquals(view, _account1) ? "Account1" : "Account2", snapshot, false);
            UpdateResetCredits(view, snapshot, DateTime.Now);
            UpdateCompactAccount(view, snapshot);
        }

        private static string FormatRemaining(DateTime target) { return FormatRemaining(target, DateTime.Now); }

        internal static string FormatRemaining(DateTime target, DateTime now)
        {
            TimeSpan remaining = target - now;
            if (remaining.TotalSeconds <= 0.0)
            {
                return "초기화 확인 중";
            }
            if (remaining.TotalDays >= 1.0)
            {
                return ((int)remaining.TotalDays).ToString() + "일 " + remaining.Hours.ToString() + "시간 남음";
            }
            if (remaining.TotalHours >= 1.0)
            {
                return ((int)remaining.TotalHours).ToString() + "시간 " + remaining.Minutes.ToString() + "분 남음";
            }
            if (remaining.TotalMinutes >= 1.0)
            {
                return Math.Max(1, remaining.Minutes).ToString() + "분 남음";
            }
            return Math.Max(1, remaining.Seconds).ToString() + "초 남음";
        }

        private static string FormatCompactRemaining(DateTime target)
        {
            TimeSpan remaining = target - DateTime.Now;
            if (remaining.TotalSeconds <= 0.0)
            {
                return "확인 중";
            }
            if (remaining.TotalDays >= 1.0)
            {
                return ((int)remaining.TotalDays).ToString() + "일 " + remaining.Hours.ToString() + "시간";
            }
            if (remaining.TotalHours >= 1.0)
            {
                return ((int)remaining.TotalHours).ToString() + "시간 " + remaining.Minutes.ToString() + "분";
            }
            if (remaining.TotalMinutes >= 1.0)
            {
                return Math.Max(1, remaining.Minutes).ToString() + "분";
            }
            return Math.Max(1, remaining.Seconds).ToString() + "초";
        }

        private static string FormatTokenCount(long? value)
        {
            if (!value.HasValue)
            {
                return "--";
            }
            return FormatTokenCount(value.Value);
        }

        private static string FormatTokenCount(long value)
        {
            if (value >= 1000000000L) return (value / 1000000000.0).ToString("0.0") + "B";
            if (value >= 1000000L) return (value / 1000000.0).ToString("0.0") + "M";
            if (value >= 1000L) return (value / 1000.0).ToString("0.#") + "K";
            return value.ToString("N0");
        }

        private static string FormatDuration(long totalSeconds)
        {
            if (totalSeconds >= 3600L) return (totalSeconds / 3600L).ToString() + "시간 " + ((totalSeconds % 3600L) / 60L).ToString() + "분";
            if (totalSeconds >= 60L) return (totalSeconds / 60L).ToString() + "분 " + (totalSeconds % 60L).ToString() + "초";
            return totalSeconds.ToString() + "초";
        }

        private static string Percent(double value)
        {
            return Math.Round(value).ToString("0") + "%";
        }

        private static string FormatRate(double bytesPerSecond)
        {
            if (bytesPerSecond >= 1073741824.0)
            {
                return (bytesPerSecond / 1073741824.0).ToString("0.0") + " GB/s";
            }
            if (bytesPerSecond >= 1048576.0)
            {
                return (bytesPerSecond / 1048576.0).ToString("0.0") + " MB/s";
            }
            if (bytesPerSecond >= 1024.0)
            {
                return (bytesPerSecond / 1024.0).ToString("0") + " KB/s";
            }
            return Math.Max(0.0, bytesPerSecond).ToString("0") + " B/s";
        }

        private static string PlanLabel(AccountSnapshot snapshot)
        { return PlanName(snapshot.PlanType) + (String.IsNullOrWhiteSpace(snapshot.PlanTier) ? "" : " " + snapshot.PlanTier); }

        private static string PlanName(string plan)
        {
            if (String.Equals(plan, "prolite", StringComparison.OrdinalIgnoreCase)) return "Pro Lite";
            if (String.IsNullOrWhiteSpace(plan))
            {
                return String.Empty;
            }
            if (plan.Length == 1)
            {
                return plan.ToUpperInvariant();
            }
            return Char.ToUpperInvariant(plan[0]) + plan.Substring(1);
        }

        internal void ShowWindow()
        {
            SingleInstanceActivation.Restore(_window, true);
        }

        private void ExitApplication()
        {
            if (_switchingAccount)
            {
                SetFooterText("계정 전환을 마친 뒤 미터기를 닫을 수 있습니다.");
                return;
            }
            _systemTimer.Stop();
            _accountTimer.Stop();
            if (_updateTimer != null) _updateTimer.Stop();
            _trayIcon.Visible = false;
            _window.Close();
            Application.Current.Shutdown();
        }

        public void RequestCloseForSmoke()
        {
            _window.Close();
        }

        public void CapturePreview(string path)
        {
            _window.UpdateLayout();
            int width = Math.Max(1, (int)Math.Ceiling(_window.ActualWidth));
            int height = Math.Max(1, (int)Math.Ceiling(_window.ActualHeight));
            RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96.0, 96.0, PixelFormats.Pbgra32);
            bitmap.Render(_window);
            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string directory = Path.GetDirectoryName(path);
            if (!String.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }
            using (FileStream output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(output);
            }
        }

        public void ApplyDesignPreview()
        {
            ApplyAccountCount(4, false);
            SetAccountPage(1);
            if (_account1.State == null || _account1.State.Number != 3 || _account2.State == null || _account2.State.Number != 4 ||
                _account1.BadgeText.Text != "3" || _account2.CompactBadgeText.Text != "4")
            {
                throw new InvalidOperationException("추가 계정 페이지 전환에 실패했습니다.");
            }
            ApplyAccountCount(2, false);
            SetAccountPage(0);
            ApplyTopmostState(false, false);
            if (_window.Topmost || Convert.ToString(_topmostButton.ToolTip) != "항상 위 켜기")
            {
                throw new InvalidOperationException("위젯 항상 위 토글 동기화에 실패했습니다.");
            }
            ApplyTopmostState(true, false);
            if (!_window.Topmost || Convert.ToString(_compactTopmostButton.ToolTip) != "항상 위 끄기")
            {
                throw new InvalidOperationException("전체 화면 항상 위 토글 동기화에 실패했습니다.");
            }
            ApplyTopmostState(false, false);
            ApplyFontScale(1.5, false);
            _accounts[0].LastSnapshot = CreatePreviewSnapshot("account.one@example.com", "plus", 72.0, 44.0, 2, 0);
            _accounts[1].LastSnapshot = CreatePreviewSnapshot("account.two@example.com", "pro", 31.0, 81.0, 1, 3);
            BindAccountPage();
            SystemSnapshot previewSystem = new SystemSnapshot();
            previewSystem.CpuPercent = 28.0;
            previewSystem.MemoryPercent = 63.0;
            previewSystem.MemoryUsedGb = 20.2;
            previewSystem.MemoryTotalGb = 32.0;
            previewSystem.GpuAvailable = true;
            previewSystem.GpuPercent = 41.0;
            previewSystem.Gpus.Add(new GpuSnapshot { Index = 0, Key = "gpu:preview0", Name = "Intel Arc Graphics", Percent = 41.0 });
            previewSystem.Gpus.Add(new GpuSnapshot { Index = 1, Key = "gpu:preview1", Name = "NVIDIA GeForce", Percent = 17.0 });
            previewSystem.DiskAvailable = true;
            previewSystem.DiskPercent = 34.0;
            previewSystem.Disks.Add(new DiskSnapshot { Index = 0, Key = "disk:0", Name = "C:", Detail = "SSD · 512 GB · System NVMe", Percent = 12.0, ReadBytesPerSecond = 48000000.0, WriteBytesPerSecond = 6200000.0 });
            previewSystem.Disks.Add(new DiskSnapshot { Index = 1, Key = "disk:1", Name = "D:", Detail = "SSD · 2.0 TB · Data NVMe", Percent = 34.0, ReadBytesPerSecond = 8400000.0, WriteBytesPerSecond = 1200000.0 });
            previewSystem.Networks.Add(new NetworkSnapshot { Key = "network:wifi", Name = "Wi-Fi", Detail = "Intel Wi-Fi 7", Connected = true, LinkSpeedBitsPerSecond = 2400000000L, Percent = 4.0, ReceiveBytesPerSecond = 11300000.0, SendBytesPerSecond = 684000.0 });
            previewSystem.Networks.Add(new NetworkSnapshot { Key = "network:ethernet", Name = "Ethernet", Detail = "2.5GbE Controller", Connected = false, LinkSpeedBitsPerSecond = 2500000000L, Percent = 0.0 });
            for (int sample = 0; sample < 24; sample++)
            {
                previewSystem.CpuPercent = 21.0 + (sample * 17 % 38);
                previewSystem.MemoryPercent = 55.0 + (sample % 6) * 1.6;
                previewSystem.Gpus[0].Percent = 28.0 + (sample * 11 % 42);
                previewSystem.Gpus[1].Percent = 10.0 + (sample * 7 % 24);
                previewSystem.Disks[0].Percent = 5.0 + (sample * 19 % 43);
                previewSystem.Disks[1].Percent = 18.0 + (sample * 13 % 37);
                previewSystem.Networks[0].Percent = 2.0 + (sample * 5 % 15);
                UpdatePerformanceCards(BuildPerformanceItems(previewSystem));
            }
            previewSystem.CpuPercent = 28.0;
            previewSystem.MemoryPercent = 63.0;
            previewSystem.Gpus[0].Percent = 41.0;
            previewSystem.Gpus[1].Percent = 17.0;
            previewSystem.Disks[0].Percent = 12.0;
            previewSystem.Disks[1].Percent = 34.0;
            previewSystem.Networks[0].Percent = 4.0;
            List<PerformanceDisplayItem> previewItems = BuildPerformanceItems(previewSystem);
            UpdatePerformanceCards(previewItems);
            _performanceCountText.Text = "CPU · RAM · GPU 2 · 디스크 2 · 네트워크 2";
            _systemStatus.Text = "감지된 성능 항목 " + previewItems.Count.ToString() + "개를 개별 측정 중";
            _compactCpuValue.Text = "28%";
            _compactGpuLabel.Text = "GPU 0";
            _compactGpuLabel.ToolTip = previewSystem.Gpus[0].Name;
            _compactGpuValue.Text = "41%";
            _compactGpuValue.ToolTip = _compactGpuLabel.ToolTip;
            _compactMemoryValue.Text = "63%";
            _compactDiskLabel.Text = previewSystem.Disks[1].Name;
            _compactDiskLabel.ToolTip = previewSystem.Disks[1].Name + " · " + previewSystem.Disks[1].Detail;
            _compactDiskValue.Text = "34%";
            _compactDiskValue.ToolTip = "읽기 " + FormatRate(previewSystem.Disks[1].ReadBytesPerSecond) +
                " · 쓰기 " + FormatRate(previewSystem.Disks[1].WriteBytesPerSecond);
            RenderCompactSystem(_window, previewSystem);
            UpdateFooter();
        }

        private static AccountSnapshot CreatePreviewSnapshot(string email, string plan, double primaryRemaining,
            double secondaryRemaining, int resetCount, int dateOffset)
        {
            AccountSnapshot snapshot = new AccountSnapshot();
            snapshot.IsAuthenticated = true;
            snapshot.Email = email;
            snapshot.PlanType = plan;
            snapshot.UpdatedAt = DateTime.Now;
            snapshot.Primary = new RateWindow {
                Name = "5시간 한도", RemainingPercent = primaryRemaining, UsedPercent = 100.0 - primaryRemaining,
                DurationMinutes = 300, ResetsAt = DateTime.Now.AddHours(2).AddMinutes(34)
            };
            snapshot.Secondary = new RateWindow {
                Name = "주간 한도", RemainingPercent = secondaryRemaining, UsedPercent = 100.0 - secondaryRemaining,
                DurationMinutes = 10080, ResetsAt = DateTime.Now.AddDays(3).AddHours(7)
            };
            snapshot.ResetCreditCount = resetCount;
            snapshot.ResetCredits = new List<ResetCreditInfo>();
            if (resetCount > 0)
            {
                snapshot.ResetCredits.Add(new ResetCreditInfo { Status = "available", Title = "Rate-limit reset", ExpiresAt = DateTime.Now.AddDays(9 - dateOffset) });
            }
            snapshot.Usage = new UsageSummary {
                LifetimeTokens = 2483500L + dateOffset * 140000L,
                PeakDailyTokens = 186400L + dateOffset * 8000L,
                CurrentStreakDays = 8L - dateOffset,
                LongestStreakDays = 19L,
                LongestRunningTurnSeconds = 742L + dateOffset * 35L
            };
            snapshot.DailyUsage = new List<DailyUsageBucket>();
            for (int day = 1; day <= DateTime.Today.Day; day++)
            {
                long tokens = (long)(day * 4100 + ((day + dateOffset) % 4) * 13800);
                if ((day + dateOffset) % 6 == 0) tokens = 0L;
                snapshot.DailyUsage.Add(new DailyUsageBucket {
                    Date = new DateTime(DateTime.Today.Year, DateTime.Today.Month, day), Tokens = tokens
                });
            }
            return snapshot;
        }

        public void Dispose()
        {
            ChromeSubscriptionBridge.Changed -= ChromeSubscriptionChanged;
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _resumeRefresh.Dispose();
            _phoneRemote.Dispose();
            PublishWindowsWidget(false);
            if (_windowsWidgetRenderer != null) _windowsWidgetRenderer.Dispose();
            _systemTimer.Stop();
            _accountTimer.Stop();
            if (_updateTimer != null) _updateTimer.Stop();
            foreach (AccountState state in _accounts)
            {
                state.Client.AccountChanged -= AccountClientChanged;
                state.Client.Dispose();
            }
            if (_windowSource != null)
            {
                try { _windowSource.RemoveHook(WindowMessageHook); } catch { }
                _windowSource = null;
            }
            _trayIcon.Visible = false;
            _trayUsageIcon.Dispose();
            System.Drawing.Icon drawingIcon = _trayIcon.Icon;
            _trayIcon.Dispose();
            if (drawingIcon != null)
            {
                drawingIcon.Dispose();
            }
        }
    }

    // All request state and account work stay on the dashboard dispatcher.
    internal sealed class ResumeRefreshScheduler : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly DispatcherTimer _delay;
        private readonly Func<bool> _isBusy;
        private readonly Func<Task> _refresh;
        private bool _pending;
        private bool _running;
        private volatile bool _disposed;

        internal ResumeRefreshScheduler(Dispatcher dispatcher, Func<bool> isBusy, Func<Task> refresh, TimeSpan delay)
        {
            _dispatcher = dispatcher;
            _isBusy = isBusy;
            _refresh = refresh;
            _delay = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
            _delay.Interval = delay;
            _delay.Tick += DelayElapsed;
        }

        internal void Request()
        {
            if (_disposed || _dispatcher.HasShutdownStarted) return;
            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                // A queued notification may outlive the controller's native window hook.
                if (_disposed || _pending || _running) return;
                _pending = true;
                _delay.Start();
            }));
        }

        private void DelayElapsed(object sender, EventArgs e)
        {
            _delay.Stop();
            TryRunPending();
        }

        internal async void TryRunPending()
        {
            if (_disposed || !_pending || _delay.IsEnabled || _running || _isBusy()) return;
            _pending = false;
            _running = true;
            try { await _refresh(); }
            finally { _running = false; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _pending = false;
            _delay.Stop();
            _delay.Tick -= DelayElapsed;
        }
    }

    // No dashboard, account profiles, network calls or actual power transitions are used.
    internal static class ResumeRefreshRegressionTests
    {
        internal static void Run(Action<string> report)
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext previous = SynchronizationContext.Current;
            DispatcherTimer timeout = new DispatcherTimer();
            DispatcherFrame frame = new DispatcherFrame();
            Stopwatch elapsed = Stopwatch.StartNew();
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                Task tests = RunAsync(dispatcher, report);
                timeout.Interval = TimeSpan.FromMilliseconds(10);
                timeout.Tick += delegate
                {
                    if (tests.IsCompleted || elapsed.Elapsed > TimeSpan.FromSeconds(10)) frame.Continue = false;
                };
                timeout.Start();
                Dispatcher.PushFrame(frame);
                Require(tests.IsCompleted, "Resume refresh tests timed out.");
                tests.GetAwaiter().GetResult();
            }
            finally
            {
                timeout.Stop();
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        private static async Task RunAsync(Dispatcher dispatcher, Action<string> report)
        {
            TimeSpan delay = TimeSpan.FromMilliseconds(100);
            BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            int calls = 0;
            Stopwatch sinceResume = new Stopwatch();
            TaskCompletionSource<int> started = new TaskCompletionSource<int>();
            TaskCompletionSource<int> finished = new TaskCompletionSource<int>();
            using (ResumeRefreshScheduler scheduler = new ResumeRefreshScheduler(dispatcher,
                delegate { Require(dispatcher.CheckAccess(), "Busy checks must stay on the dispatcher."); return false; },
                delegate
                {
                    Require(dispatcher.CheckAccess(), "Resume refresh must stay on the dispatcher.");
                    calls++;
                    started.TrySetResult(0);
                    return finished.Task;
                }, delay))
            {
                sinceResume.Start();
                // Block only the test dispatcher until the background notifications are queued.
                Task.Run(delegate
                {
                    for (int index = 0; index < 3; index++)
                        scheduler.Request();
                }).GetAwaiter().GetResult();
                Require(calls == 0, "A background power event must not refresh inline.");
                await started.Task;
                Require(sinceResume.ElapsedMilliseconds >= 80, "Resume refresh must wait for its delay.");
                Require(calls == 1, "Duplicate queued resume events must coalesce.");
                scheduler.Request();
                await Task.Delay(200);
                Require(calls == 1, "Duplicate events during the resume refresh must not overlap or repeat it.");
                finished.SetResult(0);
                await Task.Yield();
            }
            report("PASS resume: background dispatch, delayed refresh and duplicate coalescing");

            WindowState[] windowStates = { WindowState.Normal, WindowState.Minimized, WindowState.Maximized,
                WindowState.Normal, WindowState.Normal };
            for (int scenario = 0; scenario < windowStates.Length; scenario++)
            {
                calls = 0;
                Window window = new Window { WindowState = windowStates[scenario], ShowInTaskbar = false };
                using (ResumeRefreshScheduler scheduler = new ResumeRefreshScheduler(dispatcher,
                    delegate { return false; }, delegate { calls++; return Task.FromResult(0); }, delay))
                {
                    try
                    {
                        DashboardController hiddenController = (DashboardController)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(
                            typeof(DashboardController));
                        typeof(DashboardController).GetField("_window", flags).SetValue(hiddenController, window);
                        typeof(DashboardController).GetField("_resumeRefresh", flags).SetValue(hiddenController, scheduler);
                        typeof(DashboardController).GetField("_customMaximized", flags).SetValue(hiddenController, scenario == 3);
                        // Tray startup creates this handle without showing or activating the window.
                        if (scenario == 4) new WindowInteropHelper(window).EnsureHandle();
                        MethodInfo hook = typeof(DashboardController).GetMethod("WindowMessageHook", flags);
                        foreach (int powerEvent in new[] { 0x0004, 0x000A, 0x0007 })
                            hook.Invoke(hiddenController, new object[] { IntPtr.Zero, 0x0218, new IntPtr(powerEvent), IntPtr.Zero, false });
                        hook.Invoke(hiddenController, new object[] { IntPtr.Zero, 0, new IntPtr(0x0012), IntPtr.Zero, false });
                        await Task.Delay(200);
                        Require(calls == 0, "Suspend, status, user-resume and unrelated messages must not refresh.");
                        object[] message = { IntPtr.Zero, 0x0218, new IntPtr(0x0012), IntPtr.Zero, false };
                        IntPtr result = (IntPtr)hook.Invoke(hiddenController, message);
                        Require((bool)message[4] && result == new IntPtr(1), "Automatic resume must be processed in every window state.");
                        await Task.Delay(200);
                        Require(calls == 1, "Normal, minimized, maximized, custom-maximized and tray states must refresh.");
                        hook.Invoke(hiddenController, new object[] { IntPtr.Zero, 0x0218, new IntPtr(0x0007), IntPtr.Zero, false });
                        await Task.Delay(200);
                        Require(calls == 1, "A later user-resume message must not repeat the automatic resume refresh.");
                        Require(!window.IsVisible && !window.IsActive && window.WindowState == windowStates[scenario],
                            "Resume must not show, activate, restore or maximize the window.");
                    }
                    finally { window.Close(); }
                }
            }
            report("PASS resume: native hook in all window states including hidden tray; unrelated and later user-resume messages ignored");

            for (int scenario = 0; scenario < 3; scenario++)
            {
                bool refreshing = scenario != 1;
                bool switching = scenario != 0;
                calls = 0;
                using (ResumeRefreshScheduler scheduler = new ResumeRefreshScheduler(dispatcher,
                    delegate { return refreshing || switching; },
                    delegate
                    {
                        Require(!refreshing && !switching, "Resume refresh must not overlap a refresh or account switch.");
                        calls++;
                        return Task.FromResult(0);
                    }, delay))
                {
                    scheduler.Request();
                    await Task.Delay(200);
                    Require(calls == 0, "A busy operation must retain, not run, the resume request.");
                    scheduler.Request();
                    await dispatcher.InvokeAsync(new Action(delegate { }), DispatcherPriority.ApplicationIdle).Task;
                    scheduler.TryRunPending();
                    Require(calls == 0, "An idle notification cannot bypass the remaining busy operation.");
                    refreshing = false;
                    scheduler.TryRunPending();
                    if (switching) Require(calls == 0, "Refresh completion must still wait for switch completion.");
                    switching = false;
                    scheduler.TryRunPending();
                    Require(calls == 1, "Completion must run the retained request exactly once.");
                    scheduler.TryRunPending();
                    await Task.Delay(200);
                    Require(calls == 1, "A completed resume request must not repeat.");
                    scheduler.Request();
                    await Task.Delay(200);
                    Require(calls == 2, "A later resume must be able to schedule a new refresh.");
                }
            }
            report("PASS resume: pending request survives refresh/switch/both and drains once after busy completion");

            for (int scenario = 0; scenario < 3; scenario++)
            {
                bool busy = scenario == 2;
                calls = 0;
                using (ResumeRefreshScheduler scheduler = new ResumeRefreshScheduler(dispatcher,
                    delegate { return busy; }, delegate { calls++; return Task.FromResult(0); }, delay))
                {
                    scheduler.Request();
                    if (scenario == 1)
                        await dispatcher.InvokeAsync(new Action(delegate { }), DispatcherPriority.ApplicationIdle).Task;
                    if (scenario == 2) await Task.Delay(200);
                    scheduler.Dispose();
                    busy = false;
                    scheduler.TryRunPending();
                    scheduler.Request();
                    await Task.Delay(200);
                    Require(calls == 0, "Disposal must cancel queued, delayed and busy-pending resume requests.");
                }
            }
            report("PASS resume: disposal cancels queued dispatch, active delay and busy-pending work");

            // Exercise the real refresh gate without constructing a dashboard or opening profiles.
            DashboardController controller = (DashboardController)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(
                typeof(DashboardController));
            using (SemaphoreSlim gate = new SemaphoreSlim(0, 1))
            {
                typeof(DashboardController).GetField("_accountOperationGate", flags).SetValue(controller, gate);
                Task refresh = (Task)typeof(DashboardController).GetMethod("RefreshAccountsAsync", flags).Invoke(
                    controller, new object[] { false });
                Require(!refresh.IsCompleted, "Refresh must wait for the existing account operation.");
                typeof(DashboardController).GetField("_disposed", flags).SetValue(controller, true);
                gate.Release();
                await refresh;
                Require(gate.CurrentCount == 1 && !(bool)typeof(DashboardController).GetField("_refreshing", flags).GetValue(controller),
                    "Disposal while waiting must release the gate without starting account or UI work.");
            }
            report("PASS resume: refresh queued behind another account operation stops safely after disposal");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    internal static class UserSettings
    {
        private const string SettingsKey = "Software\\CodexUsageMeter";
        private const string TopmostValue = "Topmost";
        private const string FontScaleValue = "FontScalePercent";
        private const string AccountCountValue = "AccountCount";
        internal const int DefaultAccountCount = 4;

        internal static string LoadAccountProvider(int number)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                return AccountProviders.LoadSlot(key, number);
        }

        internal static void SaveAccountProvider(int number, string providerId)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                AccountProviders.SaveSlot(key, number, providerId);
        }

        internal static TrayUsageSettings LoadTrayUsage()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                return TrayUsageSettings.Load(key);
        }

        internal static void SaveTrayUsage(TrayUsageSettings settings)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                settings.Save(key);
        }

        internal static bool LoadStartInTray()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                return key != null && Convert.ToString(key.GetValue("StartInTray")) == "1";
        }

        internal static void SaveStartInTray(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                key.SetValue("StartInTray", enabled ? 1 : 0, RegistryValueKind.DWord);
        }

        internal static bool LoadPhoneRemoteEnabled()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                return key != null && Convert.ToString(key.GetValue("PhoneRemote")) == "1";
        }

        internal static void SavePhoneRemoteEnabled(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                key.SetValue("PhoneRemote", enabled ? 1 : 0, RegistryValueKind.DWord);
        }

        // PhoneRemoteToken, PhoneRemoteId and PhoneRemoteName.
        internal static string LoadPhoneRemoteValue(string name)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                return key == null ? null : key.GetValue(name) as string;
        }

        internal static void SavePhoneRemoteValue(string name, string value)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                key.SetValue(name, value, RegistryValueKind.String);
        }

        public static bool LoadTopmost()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
            {
                if (key == null)
                {
                    return false;
                }
                object raw = key.GetValue(TopmostValue);
                if (raw is int)
                {
                    return (int)raw != 0;
                }
                bool parsed;
                return Boolean.TryParse(Convert.ToString(raw), out parsed) && parsed;
            }
        }

        public static void SaveTopmost(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
            {
                if (key == null)
                {
                    throw new InvalidOperationException("사용자 설정 레지스트리를 열지 못했습니다.");
                }
                key.SetValue(TopmostValue, enabled ? 1 : 0, RegistryValueKind.DWord);
            }
        }

        public static double LoadFontScale()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
            {
                if (key == null) return 1.5;
                int percent;
                if (!Int32.TryParse(Convert.ToString(key.GetValue(FontScaleValue)), out percent)) return 1.5;
                return Math.Max(1.0, Math.Min(2.0, percent / 100.0));
            }
        }

        public static void SaveFontScale(double scale)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
            {
                if (key == null) throw new InvalidOperationException("사용자 설정 레지스트리를 열지 못했습니다.");
                int percent = (int)Math.Round(Math.Max(1.0, Math.Min(2.0, scale)) * 100.0);
                key.SetValue(FontScaleValue, percent, RegistryValueKind.DWord);
            }
        }

        internal static bool LoadWidgetLandscape()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                return key != null && Convert.ToString(key.GetValue("WidgetLandscape")) == "1";
        }

        internal static void SaveWidgetLandscape(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                key.SetValue("WidgetLandscape", enabled ? 1 : 0, RegistryValueKind.DWord);
        }

        private static string WindowBoundsValue(bool compact, bool landscape)
        { return !compact ? "WindowExpandedBounds" : landscape ? "WindowLandscapeBounds" : "WindowCompactBounds"; }

        internal static Rect? LoadWindowBounds(bool compact, bool landscape = false)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                return key == null ? null : ParseWindowBounds(Convert.ToString(key.GetValue(WindowBoundsValue(compact, landscape))));
        }

        internal static Rect? ParseWindowBounds(string text)
        {
            {
                string[] parts = (text ?? String.Empty).Split(',');
                double[] values = new double[4];
                if (parts.Length != 4) return null;
                for (int i = 0; i < 4; i++)
                    if (!Double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || Double.IsNaN(values[i]) || Double.IsInfinity(values[i])) return null;
                if (values[2] < 80.0 || values[3] < 60.0 || values[2] > 20000.0 || values[3] > 20000.0) return null;
                return new Rect(values[0], values[1], values[2], values[3]);
            }
        }

        internal static void SaveWindowBounds(bool compact, Rect bounds, bool landscape = false)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                key.SetValue(WindowBoundsValue(compact, landscape), String.Join(",",
                    new[] { bounds.Left, bounds.Top, bounds.Width, bounds.Height }.Select(value => Math.Round(value, 1).ToString(CultureInfo.InvariantCulture))), RegistryValueKind.String);
        }

        internal static string LoadAccountOrder()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                return key == null ? null : Convert.ToString(key.GetValue("AccountOrder"));
        }

        internal static void SaveAccountOrder(string order)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                key.SetValue("AccountOrder", order, RegistryValueKind.String);
        }

        public static int LoadAccountCount()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
            {
                if (key == null) return DefaultAccountCount;
                int count;
                if (!Int32.TryParse(Convert.ToString(key.GetValue(AccountCountValue)), out count)) return DefaultAccountCount;
                return Math.Max(1, Math.Min(4, count));
            }
        }

        public static void SaveAccountCount(int count)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
            {
                if (key == null) throw new InvalidOperationException("사용자 설정 레지스트리를 열지 못했습니다.");
                key.SetValue(AccountCountValue, Math.Max(1, Math.Min(4, count)), RegistryValueKind.DWord);
            }
        }
    }

    internal static class AutoStartManager
    {
        private const string RunKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        private const string ValueName = "CodexUsageMeter";

        public static bool IsEnabled()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, false))
            {
                if (key == null)
                {
                    return false;
                }
                string value = key.GetValue(ValueName) as string;
                return !String.IsNullOrWhiteSpace(value);
            }
        }

        public static void SetEnabled(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key == null)
                {
                    throw new InvalidOperationException("Windows 시작 프로그램 레지스트리를 열지 못했습니다.");
                }
                if (enabled)
                {
                    string executable = Assembly.GetExecutingAssembly().Location;
                    key.SetValue(ValueName, "\"" + executable + "\"" + (UserSettings.LoadStartInTray() ? " --tray" : String.Empty), RegistryValueKind.String);
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                }
            }
        }
    }

    internal static class SelfTest
    {
        public static int Run(string resultPath)
        {
            List<string> lines = new List<string>();
            string temporaryProfile = Path.Combine(Path.GetTempPath(),
                "codex-meter-self-test-" + Guid.NewGuid().ToString("N"));
            CodexRpcClient client = null;
            try
            {
                string codex = CodexLocator.Find();
                lines.Add("PASS codex: " + codex);

                Window window = DashboardController.LoadWindow();
                window.Measure(new Size(1040, 720));
                window.Arrange(new Rect(0, 0, 1040, 720));
                if (window.Icon == null)
                {
                    throw new InvalidOperationException("내장 앱 아이콘이 적용되지 않았습니다.");
                }
                string[] requiredNames = new string[] {
                    "ExpandedLayout", "CompactLayout", "ExpandedShell", "CompactShell", "AccountCountBadgeText", "AccountSummaryText", "CompactModeButton", "ExpandedModeButton",
                    "RefreshButton", "TopmostButton", "SettingsButton", "HideButton", "MaximizeButton", "CloseButton", "TitleBar", "AutostartCheckBox", "FooterStatus",
                    "CompactRefreshButton", "CompactTopmostButton", "CompactSettingsButton", "CompactHideButton", "CompactMaximizeButton", "CompactCloseButton", "CompactTitleBar", "CompactFooterStatus",
                    "Account1Identity", "Account1LoginButton", "Account1CodexLoginButton", "Account1LogoutButton",
                    "Account1Card", "Account1TitleText", "Account1BadgeText", "Account1PrimaryName", "Account1PrimaryValue", "Account1PrimaryBar", "Account1PrimaryTimeBar", "Account1PrimaryReset", "Account1PrimaryRemaining",
                    "Account1SecondaryName", "Account1SecondaryValue", "Account1SecondaryBar", "Account1SecondaryTimeBar", "Account1SecondaryReset", "Account1SecondaryRemaining",
                    "Account1ResetCreditsValue", "Account1ResetCreditsDetail", "Account1SubscriptionValue", "CompactAccount1SubscriptionValue", "Account1LifetimeValue", "Account1PeakValue",
                    "Account1ScopedLimit", "Account1ScopedLimitValue", "CompactAccount1SecondaryGauge", "CompactAccount1ScopedLimit", "CompactAccount1ScopedLimitValue",
                    "Account1StreakValue", "Account1LongestTurnValue", "Account1CalendarTitle", "Account1CalendarPreviousButton", "Account1CalendarNextButton", "Account1WeeklyUsageValue", "Account1WeeklyUsageGrid", "Account1WeekdayHeader", "Account1UsageGrid", "Account1UsageEmpty", "Account1Status",
                    "Account2Identity", "Account2LoginButton", "Account2CodexLoginButton", "Account2LogoutButton",
                    "Account2Card", "Account2TitleText", "Account2BadgeText", "Account2PrimaryName", "Account2PrimaryValue", "Account2PrimaryBar", "Account2PrimaryTimeBar", "Account2PrimaryReset", "Account2PrimaryRemaining",
                    "Account2SecondaryName", "Account2SecondaryValue", "Account2SecondaryBar", "Account2SecondaryTimeBar", "Account2SecondaryReset", "Account2SecondaryRemaining",
                    "Account2ResetCreditsValue", "Account2ResetCreditsDetail", "Account2SubscriptionValue", "CompactAccount2SubscriptionValue", "Account2LifetimeValue", "Account2PeakValue",
                    "Account2ScopedLimit", "Account2ScopedLimitValue", "CompactAccount2SecondaryGauge", "CompactAccount2ScopedLimit", "CompactAccount2ScopedLimitValue",
                    "Account2StreakValue", "Account2LongestTurnValue", "Account2CalendarTitle", "Account2CalendarPreviousButton", "Account2CalendarNextButton", "Account2WeeklyUsageValue", "Account2WeeklyUsageGrid", "Account2WeekdayHeader", "Account2UsageGrid", "Account2UsageEmpty", "Account2Status",
                    "PerformanceItemsPanel", "PerformanceCountText", "SystemStatus",
                    "CompactAccountSummaryText", "CompactAccountPageButton", "CompactAccount1Card", "CompactAccount1TitleText", "CompactAccount1BadgeText", "CompactAccount1Identity", "CompactAccount1CodexLoginButton", "CompactAccount1PrimaryValue",
                    "CompactAccount1PrimaryTrack", "CompactAccount1PrimaryRing", "CompactAccount1PrimaryTimeBar", "CompactAccount1PrimaryTimeValue", "CompactAccount1PrimaryRecommendationRing", "CompactAccount1SecondaryTrack", "CompactAccount1SecondaryValue", "CompactAccount1SecondaryRing", "CompactAccount1SecondaryTimeBar", "CompactAccount1SecondaryTimeValue", "CompactAccount1SecondaryRecommendationRing", "CompactAccount1PaceValue", "CompactAccount1ResetValue",
                    "CompactAccount2Card", "CompactAccount2TitleText", "CompactAccount2BadgeText", "CompactAccount2Identity", "CompactAccount2CodexLoginButton", "CompactAccount2PrimaryValue",
                    "CompactAccount2PrimaryTrack", "CompactAccount2PrimaryRing", "CompactAccount2PrimaryTimeBar", "CompactAccount2PrimaryTimeValue", "CompactAccount2PrimaryRecommendationRing", "CompactAccount2SecondaryTrack", "CompactAccount2SecondaryValue", "CompactAccount2SecondaryRing", "CompactAccount2SecondaryTimeBar", "CompactAccount2SecondaryTimeValue", "CompactAccount2SecondaryRecommendationRing", "CompactAccount2PaceValue", "CompactAccount2ResetValue",
                    "CompactCpuValue", "CompactCpuTrack", "CompactCpuBar", "CompactGpuLabel", "CompactGpuValue", "CompactGpuTrack", "CompactGpuBar", "CompactMemoryValue", "CompactMemoryTrack", "CompactMemoryBar", "CompactDiskLabel", "CompactDiskValue", "CompactDiskTrack", "CompactDiskBar", "CompactNetworkPanel", "CompactNetworkDownValue", "CompactNetworkDownFill", "CompactNetworkDownGigaFill", "CompactNetworkUpValue", "CompactNetworkUpFill", "CompactNetworkUpGigaFill",
                    "ModalOverlay", "ModalScrollViewer", "ModalTitle", "ModalMessage", "ModalCodePanel", "ModalCode", "ModalPrimaryButton", "ModalSecondaryButton", "ModalCloseButton",
                    "SettingsOverlay", "SettingsCloseButton", "SettingsDoneButton", "AccountCountDecreaseButton", "AccountCountValue", "AccountCountIncreaseButton", "FontDecreaseButton", "FontResetButton", "FontIncreaseButton", "FontScaleValue", "AppVersionValue", "UpdateStatusText", "UpdateCheckButton",
                    "AccountPagePreviousButton", "AccountPageText", "AccountPageNextButton"
                };
                foreach (string requiredName in requiredNames)
                {
                    if (window.FindName(requiredName) == null)
                    {
                        throw new InvalidOperationException("UI 요소를 찾지 못했습니다: " + requiredName);
                    }
                }
                Grid modalOverlay = window.FindName("ModalOverlay") as Grid;
                Grid settingsOverlay = window.FindName("SettingsOverlay") as Grid;
                if (modalOverlay.Parent == null || modalOverlay.Parent != settingsOverlay.Parent ||
                    Panel.GetZIndex(modalOverlay) <= Panel.GetZIndex(settingsOverlay))
                {
                    throw new InvalidOperationException("알림창이 위젯·전체 공용 최상단 레이어가 아닙니다.");
                }
                Button account1CodexLoginButton = window.FindName("Account1CodexLoginButton") as Button;
                Button compactAccount1CodexLoginButton = window.FindName("CompactAccount1CodexLoginButton") as Button;
                if (account1CodexLoginButton == null || compactAccount1CodexLoginButton == null ||
                    Convert.ToString(account1CodexLoginButton.Content) != "Codex로 전환" ||
                    Convert.ToString(compactAccount1CodexLoginButton.Content) != "전환")
                {
                    throw new InvalidOperationException("Codex 로그인 변경 버튼 구성이 올바르지 않습니다.");
                }
                UniformGrid account1WeekdayHeader = window.FindName("Account1WeekdayHeader") as UniformGrid;
                UniformGrid account2WeekdayHeader = window.FindName("Account2WeekdayHeader") as UniformGrid;
                string account1WeekdayOrder = String.Concat(account1WeekdayHeader.Children.OfType<TextBlock>().Select(label => label.Text));
                string account2WeekdayOrder = String.Concat(account2WeekdayHeader.Children.OfType<TextBlock>().Select(label => label.Text));
                if (account1WeekdayOrder != "일월화수목금토" || account2WeekdayOrder != "일월화수목금토")
                {
                    throw new InvalidOperationException("달력 요일이 일요일부터 토요일 순서가 아닙니다.");
                }
                WindowChrome chrome = WindowChrome.GetWindowChrome(window);
                Border expandedShell = window.FindName("ExpandedShell") as Border;
                Border compactShell = window.FindName("CompactShell") as Border;
                if (chrome == null || chrome.CaptionHeight != 0.0 ||
                    chrome.ResizeBorderThickness.Left != 0.0 || chrome.ResizeBorderThickness.Top != 0.0 ||
                    chrome.ResizeBorderThickness.Right != 0.0 || chrome.ResizeBorderThickness.Bottom != 0.0 ||
                    chrome.GlassFrameThickness.Left != 0.0 || chrome.GlassFrameThickness.Top != 0.0 ||
                    chrome.GlassFrameThickness.Right != 0.0 || chrome.GlassFrameThickness.Bottom != 0.0 ||
                    expandedShell == null || compactShell == null ||
                    expandedShell.BorderThickness.Left != 0.0 || compactShell.BorderThickness.Left != 0.0 ||
                    expandedShell.CornerRadius.TopLeft != 0.0 || compactShell.CornerRadius.TopLeft != 0.0)
                {
                    throw new InvalidOperationException("창 콘텐츠가 네이티브 프레임 없이 전체 영역을 채우지 않습니다.");
                }
                System.Windows.Shapes.Ellipse primaryTrack = window.FindName("CompactAccount1PrimaryTrack") as System.Windows.Shapes.Ellipse;
                System.Windows.Shapes.Path primaryRing = window.FindName("CompactAccount1PrimaryRing") as System.Windows.Shapes.Path;
                System.Windows.Shapes.Path primaryRecommendation = window.FindName("CompactAccount1PrimaryRecommendationRing") as System.Windows.Shapes.Path;
                System.Windows.Shapes.Ellipse weeklyTrack = window.FindName("CompactAccount1SecondaryTrack") as System.Windows.Shapes.Ellipse;
                System.Windows.Shapes.Path weeklyRing = window.FindName("CompactAccount1SecondaryRing") as System.Windows.Shapes.Path;
                System.Windows.Shapes.Path weeklyRecommendation = window.FindName("CompactAccount1SecondaryRecommendationRing") as System.Windows.Shapes.Path;
                ProgressBar compactPrimaryTimeBar = window.FindName("CompactAccount1PrimaryTimeBar") as ProgressBar;
                ProgressBar compactWeeklyTimeBar = window.FindName("CompactAccount1SecondaryTimeBar") as ProgressBar;
                if (primaryTrack.StrokeThickness != primaryRing.StrokeThickness || primaryRing.StrokeThickness != primaryRecommendation.StrokeThickness ||
                    primaryTrack.Width != 70.0 || weeklyTrack.StrokeThickness != weeklyRing.StrokeThickness ||
                    weeklyRing.StrokeThickness != weeklyRecommendation.StrokeThickness || weeklyTrack.Width != 92.0)
                {
                    throw new InvalidOperationException("원형 게이지의 빈 트랙과 채움 호 크기가 일치하지 않습니다.");
                }
                if (compactPrimaryTimeBar == null || compactWeeklyTimeBar == null ||
                    compactPrimaryTimeBar.Parent is Canvas || compactWeeklyTimeBar.Parent is Canvas ||
                    compactPrimaryTimeBar.Maximum != 100.0 || compactWeeklyTimeBar.Maximum != 100.0)
                {
                    throw new InvalidOperationException("위젯 갱신 시간 게이지가 사용량 원형 게이지와 분리되지 않았습니다.");
                }
                if (window.ResizeMode != ResizeMode.CanResize || window.AllowsTransparency || window.MinWidth != 0.0 || window.MinHeight != 0.0 ||
                    DashboardController.GetResizeHitTest(25.0, 25.0, 800.0, 600.0, 12.0, 30.0) != 13 ||
                    DashboardController.GetResizeHitTest(775.0, 575.0, 800.0, 600.0, 12.0, 30.0) != 17 ||
                    DashboardController.GetResizeHitTest(6.0, 300.0, 800.0, 600.0, 12.0, 30.0) != 10 ||
                    DashboardController.GetResizeHitTest(20.0, 300.0, 800.0, 600.0, 12.0, 30.0) != 1 ||
                    DashboardController.GetResizeHitTest(400.0, 300.0, 800.0, 600.0, 12.0, 30.0) != 1 ||
                    DashboardController.GetResizeHitTest(780.0, 10.0, 800.0, 600.0, 12.0, 30.0) != 1 ||
                    DashboardController.GetResizeHitTest(797.0, 3.0, 800.0, 600.0, 12.0, 30.0) != 14 ||
                    DashboardController.GetResizeHitTest(798.0, 20.0, 800.0, 600.0, 12.0, 30.0) != 11)
                {
                    throw new InvalidOperationException("창 크기 조절 히트 테스트가 올바르지 않습니다.");
                }
                Button defaultTopmost = window.FindName("TopmostButton") as Button;
                Button defaultCompactTopmost = window.FindName("CompactTopmostButton") as Button;
                if (defaultTopmost == null || defaultCompactTopmost == null || window.Topmost)
                {
                    throw new InvalidOperationException("항상 위 기본값이 꺼짐 상태가 아닙니다.");
                }
                Button maximizeButton = window.FindName("MaximizeButton") as Button;
                Button compactMaximizeButton = window.FindName("CompactMaximizeButton") as Button;
                if (maximizeButton == null || compactMaximizeButton == null ||
                    Convert.ToString(maximizeButton.Content) != "□" || Convert.ToString(compactMaximizeButton.Content) != "□")
                {
                    throw new InvalidOperationException("최대화 버튼의 기본 상태가 올바르지 않습니다.");
                }
                DashboardController.NativeRect aspectRectangle = new DashboardController.NativeRect {
                    Left = 0, Top = 0, Right = 1200, Bottom = 700
                };
                DashboardController.ConstrainResizeToAspect(ref aspectRectangle, 8, 1280.0 / 820.0);
                double constrainedRatio = (aspectRectangle.Right - aspectRectangle.Left) /
                    (double)(aspectRectangle.Bottom - aspectRectangle.Top);
                if (Math.Abs(constrainedRatio - (1280.0 / 820.0)) > 0.01)
                {
                    throw new InvalidOperationException("Shift 비율 고정 계산이 올바르지 않습니다.");
                }
                window.Close();
                lines.Add("PASS ui: Codex relogin buttons, shared modal, responsive layout, saved settings, and app icon enabled");
                SingleInstanceRegressionTests.Run(lines.Add);
                TrayUsageRegressionTests.Run(lines.Add, Path.GetDirectoryName(Path.GetFullPath(resultPath)));
                WindowsWidgetRegressionTests.Run(lines.Add, Path.GetDirectoryName(Path.GetFullPath(resultPath)));
                UpdateUiRegressionTests.Run(lines.Add, null);
                RateLimitRegressionTests.Run(lines.Add);
                UsageHistoryRegressionTests.Run(lines.Add, Path.GetDirectoryName(Path.GetFullPath(resultPath)));
                PhoneRemoteTests.Run(lines.Add, Path.GetDirectoryName(Path.GetFullPath(resultPath)));
                string layoutEvidence = Path.GetDirectoryName(Path.GetFullPath(resultPath));
                Directory.CreateDirectory(layoutEvidence);
                LayoutRegressionTests.Run(lines.Add, null, layoutEvidence);

                UpdateClient.RunUpdaterSelfTest();
                lines.Add("PASS updater: embedded helper replacement, SHA-256 verification, and rollback path enabled; current v" + UpdateClient.CurrentVersionText);

                AccountSwitcherSelfTest.Run();
                lines.Add("PASS account switcher: Codex-only targeting, stop-before-auth, and restart-after-auth checks enabled");

                SystemMonitorRegressionTests.Run(lines.Add);
                SystemMonitor monitor = new SystemMonitor();
                monitor.SampleAsync().GetAwaiter().GetResult();
                Thread.Sleep(1100);
                SystemSnapshot system = monitor.SampleAsync().GetAwaiter().GetResult();
                lines.Add("PASS sensors: CPU 1, RAM 1, GPU " + system.Gpus.Count.ToString() +
                    ", physical disks " + system.Disks.Count.ToString() + ", network adapters " + system.Networks.Count.ToString());

                Directory.CreateDirectory(temporaryProfile);
                string oldPathDirectory = Path.Combine(temporaryProfile, "old-path");
                string bundledRoot = Path.Combine(temporaryProfile, "bundled");
                string oldPathCodex = Path.Combine(oldPathDirectory, "codex.exe");
                string newBundledDirectory = Path.Combine(bundledRoot, "new-build");
                string newBundledCodex = Path.Combine(newBundledDirectory, "codex.exe");
                Directory.CreateDirectory(oldPathDirectory);
                Directory.CreateDirectory(newBundledDirectory);
                File.WriteAllText(oldPathCodex, "old", Encoding.UTF8);
                File.WriteAllText(newBundledCodex, "new", Encoding.UTF8);
                File.SetLastWriteTimeUtc(oldPathCodex, DateTime.UtcNow.AddMinutes(-10));
                File.SetLastWriteTimeUtc(newBundledCodex, DateTime.UtcNow);
                string selectedAfterUpdate = CodexLocator.FindFrom(oldPathDirectory, bundledRoot);
                if (!String.Equals(selectedAfterUpdate, Path.GetFullPath(newBundledCodex), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Codex 업데이트 후 최신 번들 실행파일을 선택하지 않았습니다.");
                }
                lines.Add("PASS Codex locator: newest desktop bundle wins over stale process PATH");

                int codexResolveCount = 0;
                client = new CodexRpcClient(delegate
                {
                    codexResolveCount++;
                    return CodexLocator.Find();
                }, temporaryProfile);
                client.ProbeAsync().GetAwaiter().GetResult();
                AccountSnapshot account = client.RefreshAsync().GetAwaiter().GetResult();
                lines.Add("PASS app-server: initialized; isolated profile authenticated=" + account.IsAuthenticated.ToString());
                client.Suspend();
                client.ProbeAsync().GetAwaiter().GetResult();
                if (codexResolveCount < 2)
                {
                    throw new InvalidOperationException("Codex 업데이트 후 재연결할 때 최신 실행파일을 다시 찾지 않았습니다.");
                }
                lines.Add("PASS app-server suspend: isolated meter connection stops and reconnects independently");
                client.Dispose();
                client = null;
                TestSharedCodexLogin(temporaryProfile);
                lines.Add("PASS shared login: the slot of Codex's signed-in account reads Codex's sign-in; sign-in stays in the slot and Codex's file is untouched");
                lines.Add("PASS self-test completed " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                WriteResult(resultPath, lines);
                return 0;
            }
            catch (Exception ex)
            {
                lines.Add("FAIL " + ex.GetType().Name + ": " + ex.Message);
                try { WriteResult(resultPath, lines); } catch { }
                return 1;
            }
            finally
            {
                if (client != null)
                {
                    client.Dispose();
                }
                SafeDeleteTemporaryProfile(temporaryProfile);
            }
        }

        private static void TestSharedCodexLogin(string root)
        {
            string codexHome = Path.Combine(root, "shared-codex-home"), slot = Path.Combine(root, "shared-slot");
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(codexHome).FullName, "auth.json"), FixtureAuth("codex-home@example.invalid"));
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(slot).FullName, "auth.json"), FixtureAuth("stale-slot@example.invalid"));
            byte[] codexAuth = File.ReadAllBytes(Path.Combine(codexHome, "auth.json"));
            using (CodexRpcClient shared = new CodexRpcClient(CodexLocator.Find, slot, () => CodexAuthFileStore.SharedHomeFor(slot, codexHome)))
            {
                Func<string, bool> servedFrom = delegate(string expected) {
                    shared.ProbeAsync().GetAwaiter().GetResult();
                    return String.Equals(Path.GetFullPath(shared.ServerHome ?? "?").TrimEnd('\\'), Path.GetFullPath(expected).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                };
                if (!servedFrom(codexHome)) throw new InvalidOperationException("Codex의 현재 계정 칸이 칸의 낡은 사본을 읽었습니다.");
                BrowserLoginInfo login = shared.StartBrowserLoginAsync().GetAwaiter().GetResult();
                if (!servedFrom(slot)) throw new InvalidOperationException("로그인이 칸이 아닌 Codex 쪽에서 진행됐습니다.");
                shared.CancelLoginAsync(login.LoginId).GetAwaiter().GetResult();
                try { if (!login.Completion.Wait(10000)) throw new InvalidOperationException("취소한 로그인이 끝나지 않았습니다."); }
                catch (AggregateException) { }
                if (!servedFrom(codexHome)) throw new InvalidOperationException("로그인 취소 후 Codex의 로그인으로 돌아가지 않았습니다.");
                File.Delete(Path.Combine(slot, "auth.json"));
                if (!servedFrom(slot)) throw new InvalidOperationException("다른 계정 칸이 Codex의 로그인을 읽었습니다.");
            }
            if (!File.ReadAllBytes(Path.Combine(codexHome, "auth.json")).SequenceEqual(codexAuth))
                throw new InvalidOperationException("미터기가 Codex의 로그인 파일을 바꿨습니다.");
        }

        private static string FixtureAuth(string email)
        {
            Func<string, string> part = text => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string token = part("{\"alg\":\"none\",\"typ\":\"JWT\"}") + "." + part("{\"email\":\"" + email + "\",\"exp\":4102444800," +
                "\"https://api.openai.com/auth\":{\"chatgpt_account_id\":\"fixture-shared\",\"chatgpt_plan_type\":\"plus\",\"chatgpt_user_id\":\"user-fixture\"}}") + ".fixture";
            return "{\"auth_mode\":\"chatgpt\",\"last_refresh\":\"2099-01-01T00:00:00Z\",\"tokens\":{\"account_id\":\"fixture-shared\",\"id_token\":\"" + token +
                "\",\"access_token\":\"" + token + "\",\"refresh_token\":\"fixture-refresh\"}}";
        }

        private static void WriteResult(string resultPath, List<string> lines)
        {
            string directory = Path.GetDirectoryName(resultPath);
            if (!String.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllLines(resultPath, lines.ToArray(), new UTF8Encoding(false));
        }

        private static void SafeDeleteTemporaryProfile(string path)
        {
            try
            {
                string fullPath = Path.GetFullPath(path);
                string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string leaf = Path.GetFileName(fullPath);
                if (fullPath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) &&
                    leaf.StartsWith("codex-meter-self-test-", StringComparison.Ordinal) && Directory.Exists(fullPath))
                {
                    Directory.Delete(fullPath, true);
                }
            }
            catch
            {
            }
        }
    }
}
