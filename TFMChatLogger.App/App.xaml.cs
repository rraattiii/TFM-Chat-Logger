using System.Windows;
using System.Windows.Threading;
using Path = System.IO.Path;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.App;

public partial class App : System.Windows.Application
{
    private IProcessMonitor? _monitor;
    private IChatRecognitionService? _recognition;
    private IJournalRecorder? _journal;
    private IGameSessionService? _sessionService;
    private MainViewModel? _mainViewModel;
    private SqliteDatabase? _database;
    private SingleInstanceGuard? _singleInstance;
    private AutomaticJournalController? _automaticJournal;
    private string? _smokePath;
    private ShutdownDiagnostics? _lifecycle;
    private DispatcherTimer? _lifecycleHeartbeat;
#if GAMEPLAY_VERIFICATION_BUILD
    private GameplayVerificationSession? _gameplay;
    private System.Windows.Threading.DispatcherTimer? _gameplayTimer;
#endif

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 1 && e.Args[0] == BackupValidationWorker.Argument)
        {
            Shutdown(BackupValidationWorker.Run());
            return;
        }
        if (e.Args.Length == 1 && e.Args[0] == "--verify-runtime")
        {
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:;Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT sqlite_version() || ' ' || sqlite_source_id()";
            var sqlite = (string)command.ExecuteScalar()!;
            System.Console.WriteLine($".NET {Environment.Version}, SQLite {sqlite}");
            Shutdown(Environment.Version == new Version(10, 0, 16) &&
                sqlite.StartsWith("3.55.0 ", StringComparison.Ordinal) ? 0 : 1);
            return;
        }
        var backgroundSmoke = e.Args.Contains("--background-smoke-test", StringComparer.OrdinalIgnoreCase);
        var verifyFirstRun = backgroundSmoke && e.Args.Contains("--verify-first-run-settings", StringComparer.OrdinalIgnoreCase);
        var uiSmoke = e.Args.Contains("--release-ui-smoke-test", StringComparer.OrdinalIgnoreCase);
        var releaseSmoke = e.Args.Contains("--release-smoke-test", StringComparer.OrdinalIgnoreCase);
#if WOODEN_MAIN_REVIEW
        var review = true;
#else
        var review = e.Args.Contains("--review", StringComparer.OrdinalIgnoreCase);
#if UI_REVIEW_BUILD
        review |= !backgroundSmoke && !uiSmoke && !releaseSmoke;
#endif
#endif
        var showcase = uiSmoke || review;
        var smoke = backgroundSmoke || showcase || releaseSmoke;
        string? gameplayDatabase = null;
#if GAMEPLAY_VERIFICATION_BUILD
        try
        {
            _gameplay = GameplayVerificationSession.Open(e.Args);
            gameplayDatabase = _gameplay.DatabasePath;
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or
            InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            Shutdown(3);
            return;
        }
#endif
        var isolatedGameplay = gameplayDatabase is not null;
        string? betaDatabase = null;
#if PRIVATE_BETA_BUILD
        if (!smoke)
        {
            try { betaDatabase = PrivateBetaProfile.OpenDatabasePath(); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                System.Windows.MessageBox.Show(ex.Message, PrivateBetaProfile.WindowTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(3);
                return;
            }
        }
#endif
        var isolatedProfile = isolatedGameplay || betaDatabase is not null;
        if (smoke) _smokePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"tfm-release-smoke-{Guid.NewGuid():N}.db");
        var instanceId = isolatedGameplay ? "gameplay-verification-01" : betaDatabase is not null ? PrivateBetaProfile.InstanceId :
            smoke ? "release-smoke-" + Guid.NewGuid().ToString("N") : "app";
        _singleInstance = new SingleInstanceGuard(instanceId);
        if (!_singleInstance.IsPrimary)
        {
            if (!isolatedGameplay && AppLaunchPolicy.ShouldOpenWindow(e.Args)) SingleInstanceGuard.SignalExisting(instanceId);
            Shutdown();
            return;
        }
        var databasePath = gameplayDatabase ?? betaDatabase ?? _smokePath ?? SqliteDatabase.DefaultDatabasePath;
        if (!smoke || backgroundSmoke)
        {
            var logPath = backgroundSmoke
                ? Path.ChangeExtension(_smokePath!, ".lifecycle.jsonl")
                : Path.Combine(Path.GetDirectoryName(databasePath)!, "diagnostics", "lifecycle.jsonl");
            _lifecycle = new ShutdownDiagnostics(logPath);
            _lifecycle.Record("startup");
            if (backgroundSmoke) Console.WriteLine($"Lifecycle log: {logPath}");
            AppDomain.CurrentDomain.UnhandledException += OnFatalException;
            SessionEnding += OnWindowsSessionEnding;
        }
        DispatcherUnhandledException += (_, args) =>
        {
            _lifecycle?.Record("dispatcher-exception", failure: args.Exception);
            System.Diagnostics.Trace.TraceError(args.Exception.ToString());
#if WOODEN_INTERFACE
            if (review) WoodenMainReview.ReportStartupError(e.Args, args.Exception);
#endif
            _mainViewModel?.ShowError(args.Exception.Message);
            args.Handled = true;
            if (smoke) Shutdown(1);
        };

        _database = new SqliteDatabase(databasePath);
        var settings = new SqliteSettingsStore(_database);
        var sessions = new SqliteGameSessionStore(_database);
        var journalStore = new SqliteJournalStore(_database, BackupValidationWorker.Verify);
        if (showcase) ReviewFixture.Seed(settings, sessions, journalStore);
        JournalTheme.Apply();
        var reviewGame = showcase ? new ReviewFixture.OfflineGame() : null;
        _monitor = reviewGame is null ? new ProcessMonitor() : reviewGame;
        _sessionService = new GameSessionService(sessions);
        var nativeCapture = new GameChatCapture();
        var engine = new TesseractOcrEngine();
#if GAMEPLAY_VERIFICATION_BUILD
        var gameplay = _gameplay!;
        nativeCapture = new GameChatCapture(() => gameplay.CaptureAllowed, gameplay.CaptureFrame);
        engine = new TesseractOcrEngine(System.IO.Path.Combine(AppContext.BaseDirectory, "ocr"), gameplay.OcrCompleted);
#endif
        if (verifyFirstRun) nativeCapture.BlockUntilExit();
        IAutomaticChatRegionCapture capture = reviewGame is null ? nativeCapture : reviewGame;
        _recognition = new ChatRecognitionService(settings, capture, engine);
#if GAMEPLAY_VERIFICATION_BUILD
        _recognition.DiagnosticUpdated += (_, diagnostic) => gameplay.Recognized(diagnostic);
        _journal = new JournalRecorder(settings, _monitor, _sessionService, capture, _recognition, journalStore, gameplay.Saved);
        _journal.StateChanged += (_, _) => gameplay.State(_journal);
#else
        _journal = new JournalRecorder(settings, _monitor, _sessionService, capture, _recognition, journalStore);
#endif
        var browser = new ConversationBrowserViewModel(journalStore);
        var startup = new WindowsStartupManager();
        _mainViewModel = new MainViewModel(settings, _monitor, _sessionService, startup, _recognition, _journal, journalStore, browser,
            _database.Path, engine.Status, capture, canChangeStartup: !smoke && !isolatedProfile);
#if GAMEPLAY_VERIFICATION_BUILD
        _mainViewModel.ConfigureLiveTest(gameplay.Approval);
#endif
        if (!smoke && !isolatedProfile)
        {
            try { startup.SetEnabled(settings.Load().StartWithWindows); }
            catch (Exception ex) { _mainViewModel.ShowError("Windows startup: " + ex.Message); }
        }
        var ocrVm = new OcrTestViewModel(settings, _monitor, _sessionService, capture, engine, _recognition, _journal);
        _mainViewModel.StopDiagnosticAsync = ocrVm.StopAsync;
        var journalVm = new JournalViewModel(journalStore, loadImmediately: false);
        _automaticJournal = new AutomaticJournalController(settings, _monitor, _sessionService, capture, _recognition, _journal, journalStore);
        _automaticJournal.RetentionStatusChanged += (message, removed) =>
            Dispatcher.BeginInvoke(() => _mainViewModel.ReportRetention(message, removed));
        _automaticJournal.BackgroundFailure += message => Dispatcher.BeginInvoke(() => _mainViewModel.ShowError(message));
        var window = new MainWindow(_mainViewModel, ocrVm, journalVm, _journal, _automaticJournal)
        {
            LifecycleDiagnostics = _lifecycle
        };
        MainWindow = window;
        if (betaDatabase is not null) window.MarkAsPrivateBeta();
        if (showcase)
        {
            window.MarkAsSample();
            browser.EnableAsyncReads = false;
#if WOODEN_INTERFACE
            browser.SelectedConversation = browser.Conversations.Single(row => row.Key == "");
#else
            browser.SelectedConversation = browser.Conversations.Single(row => row.Key == "private:Juniper");
#endif
            browser.EnableAsyncReads = true;
        }
        if (!isolatedGameplay)
            _singleInstance.Listen(() =>
            {
                if (!window.Dispatcher.HasShutdownStarted) window.Dispatcher.BeginInvoke(window.ShowFromExternal);
            });
        var disarmedBaseline = isolatedGameplay && e.Args is ["--disarmed-baseline"];
#if GAMEPLAY_VERIFICATION_BUILD
        _gameplayTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var baselineClock = System.Diagnostics.Stopwatch.StartNew();
        gameplay.Sample();
        _gameplayTimer.Tick += async (_, _) =>
        {
            gameplay.Sample();
            if (gameplay.Approval.TakeExpiration())
            {
                gameplay.Expired();
                await _mainViewModel.StopExpiredLiveTestAsync();
            }
            if (disarmedBaseline && baselineClock.Elapsed >= TimeSpan.FromSeconds(35)) window.RequestExit();
        };
        _gameplayTimer.Start();
#endif
        if (!disarmedBaseline && (showcase || !smoke && AppLaunchPolicy.ShouldOpenWindow(e.Args))) window.Show();
        _automaticJournal.Start();
        if (_lifecycle is not null)
        {
            _lifecycle.Record("startup-complete", window.IsVisible ? "window" : "tray");
            _lifecycleHeartbeat = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
            _lifecycleHeartbeat.Tick += (_, _) => _lifecycle.Record("heartbeat", _journal.State.ToString());
            _lifecycleHeartbeat.Start();
        }
        var captureArgument = Array.IndexOf(e.Args, "--capture-review");
        if (review && captureArgument >= 0 && captureArgument + 1 < e.Args.Length)
        {
#if WOODEN_INTERFACE
            _ = WoodenMainReview.CaptureAsync(window, _mainViewModel, e.Args[captureArgument + 1]);
#else
            _ = ReviewFixture.CaptureAsync(window, _mainViewModel, e.Args[captureArgument + 1]);
#endif
        }
        else if (smoke && !review)
        {
            window.UpdateLayout();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = uiSmoke ? TimeSpan.FromSeconds(45) : TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (uiSmoke) { window.RequestExit(0); return; }
                if (!backgroundSmoke)
                {
                    window.RequestExit(AppLaunchPolicy.ShouldOpenWindow(e.Args) || !window.IsVisible ? 0 : 1);
                    return;
                }
                try
                {
                    window.Show();
                    window.Close();
                    var hidden = window.WindowState==WindowState.Minimized && !window.ShowInTaskbar && window.IsTrayVisible && _monitor is ProcessMonitor { IsMonitoring: true };
                    window.ShowFromExternal();
                    if (verifyFirstRun) VerifyFirstRunSettings(window, settings);
                    window.RequestExit(hidden && window.IsVisible ? 0 : 1);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceError(ex.ToString());
                    if (verifyFirstRun) Console.Error.WriteLine(ex.Message);
                    window.RequestExit(1);
                }
            };
            timer.Start();
        }
    }

    private static void VerifyFirstRunSettings(MainWindow window, SqliteSettingsStore settings)
    {
        window.UpdateLayout();
        System.Windows.Controls.CheckBox FindCheck(string name) =>
            (System.Windows.Controls.CheckBox)window.FindName(name);
        if (settings.Load() is not
            { HasAcceptedConsent: false, JournalConsent: false, RecordingEnabled: false, RecordInBackground: false,
              StartWithWindows: false, RecordPrivate: false })
            throw new InvalidOperationException("Fresh installation did not start with recording and startup off.");

        var consent = FindCheck("CaptureConsentCheck");
        var proceed = (System.Windows.Controls.Button)window.FindName("ContinueConsentButton");
        if (!consent.IsVisible || proceed.IsEnabled)
            throw new InvalidOperationException("Fresh installation did not require explicit capture approval.");
        consent.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
        if (!proceed.IsEnabled) throw new InvalidOperationException("The consent checkbox did not enable Continue.");
        proceed.Command.Execute(proceed.CommandParameter);
        window.ShowPage(1);
        window.UpdateLayout();
        if (settings.Load() is not
            { HasAcceptedConsent: true, CaptureConsentAt: not null, JournalConsent: true, JournalConsentAt: not null,
              RecordingEnabled: true, RecordInBackground: true, StartWithWindows: false, RecordPrivate: false } ||
            FindCheck("JournalConsentCheck").IsChecked != true ||
            FindCheck("AutomaticRecordingCheck").IsChecked != true ||
            FindCheck("BackgroundRecordingCheck") is not { IsChecked: true, IsEnabled: true } ||
            FindCheck("PrivateRecordingCheck").IsChecked != false ||
            FindCheck("WindowsStartupCheck").IsChecked != false)
            throw new InvalidOperationException("First-run approval did not set and display the expected recording defaults.");
        Console.WriteLine("PASS first-run settings in the installed app with a fresh journal.");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _lifecycleHeartbeat?.Stop();
        _lifecycle?.Record("shutdown-started", exitCode: e.ApplicationExitCode);
        var stage = "automatic-recorder";
        try
        {
            _automaticJournal?.StopAsync().GetAwaiter().GetResult();
            stage = "journal-recorder";
            _journal?.StopAsync().GetAwaiter().GetResult();
            stage = "recognition";
            _recognition?.StopAsync().GetAwaiter().GetResult();
            stage = "game-monitor";
            _monitor?.StopAsync().GetAwaiter().GetResult();
            stage = "session";
            _sessionService?.EndSession();
            stage = "database";
            _database?.Dispose();
            stage = "instance";
            _singleInstance?.Dispose();
            stage = "test-cleanup";
#if GAMEPLAY_VERIFICATION_BUILD
            _gameplayTimer?.Stop();
            _gameplay?.Dispose();
#endif
            if (_smokePath is not null)
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (System.IO.File.Exists(_smokePath)) System.IO.File.Delete(_smokePath);
            }
            stage = "application-exit";
        }
        catch (Exception ex)
        {
            _lifecycle?.Record("shutdown-failed", stage, e.ApplicationExitCode, ex);
            throw;
        }
        finally
        {
            try
            {
                base.OnExit(e);
                if (stage == "application-exit") _lifecycle?.Record("shutdown-complete", exitCode: e.ApplicationExitCode);
            }
            finally
            {
                AppDomain.CurrentDomain.UnhandledException -= OnFatalException;
                SessionEnding -= OnWindowsSessionEnding;
            }
        }
    }

    private void OnFatalException(object sender, UnhandledExceptionEventArgs args) =>
        _lifecycle?.Record("unhandled-exception", args.IsTerminating ? "terminating" : "continuing",
            failure: args.ExceptionObject as Exception);

    private void OnWindowsSessionEnding(object sender, SessionEndingCancelEventArgs args) =>
        _lifecycle?.Record("windows-session-ending", args.ReasonSessionEnding.ToString());
}
