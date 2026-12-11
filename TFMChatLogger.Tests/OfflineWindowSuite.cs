using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Wpf = System.Windows;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private sealed record OfflineCheck(string Name, bool Passed, string Detail);

    private static Task RunOfflineWindowSuiteAsync(string ocrFolder, string evidenceParent, bool reviewUi, bool privateBeta = false,
        bool controlledLiveTest = false, bool endurance = false)
    {
        Directory.CreateDirectory(evidenceParent);
        if (File.GetAttributes(evidenceParent).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The evidence directory cannot be a link.");
        var output = Path.Combine(evidenceParent, $"offline-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(output);
        Console.WriteLine($"Offline evidence: {output}");
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Wpf.Application { ShutdownMode = Wpf.ShutdownMode.OnExplicitShutdown };
                if (endurance)
                {
                    void LogLifecycle(string stage) => File.AppendAllText(Path.Combine(output, "lifecycle.log"),
                        $"{DateTimeOffset.UtcNow:O} {stage}{Environment.NewLine}");
                    app.SessionEnding += (_, args) => LogLifecycle($"session ending: {args.ReasonSessionEnding}");
                    app.Dispatcher.ShutdownStarted += (_, _) => LogLifecycle("dispatcher shutdown started");
                    app.Exit += (_, args) => LogLifecycle($"application exit: {args.ApplicationExitCode}");
                }
                foreach (var dictionary in new[] { "WoodenPalette", "Controls" })
                    app.Resources.MergedDictionaries.Add(new Wpf.ResourceDictionary
                    {
                        Source = new Uri($"/TFMChatLogger.App;component/Themes/{dictionary}.xaml", UriKind.Relative)
                    });
                JournalTheme.Apply();
                app.Dispatcher.BeginInvoke(async () =>
                {
                    try
                    {
                        if (endurance) await MeasureGameplayEnduranceAsync(ocrFolder, output);
                        else if (privateBeta) await ExercisePrivateBetaWindowAsync(ocrFolder, output, controlledLiveTest);
                        else await ExerciseOfflineWindowAsync(ocrFolder, output, reviewUi, app);
                        completed.TrySetResult();
                        app.Shutdown();
                    }
                    catch (Exception ex)
                    {
                        completed.TrySetException(ex);
                        app.Shutdown(1);
                    }
                });
                app.Run();
                completed.TrySetException(new InvalidOperationException("The offline dispatcher exited before the suite completed."));
            }
            catch (Exception ex) { completed.TrySetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task;
    }

    private static async Task ExerciseOfflineWindowAsync(string ocrFolder, string output, bool reviewUi, Wpf.Application app)
    {
        var checks = new List<OfflineCheck>();
        void Report(string name, bool passed, string detail)
        {
            checks.Add(new(name, passed, detail));
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}: {detail}");
        }

        // This database is new for each execution. Only the fixture can authorize synthetic capture.
        using var db = new SqliteDatabase(Path.Combine(output, "offline-journal.db"));
        var store = new SqliteJournalStore(db);
        var settings = new SqliteSettingsStore(db);
        var sessions = new GameSessionService(new SqliteGameSessionStore(db));
        var monitor = new FakeMonitor();
        var capture = new OfflineWindowCapture();
        var ocrTimes = new ConcurrentQueue<double>();
        var commitTimes = new ConcurrentQueue<double>();
        var raw = new ConcurrentQueue<string>();
        var stage = new Stopwatch();
        var cpuSamples = new List<OfflineResourceSample>();
        using var self = Process.GetCurrentProcess();
        var engine = new TesseractOcrEngine(ocrFolder, (elapsed, success) =>
        {
            if (success) ocrTimes.Enqueue(elapsed);
        });
        var recognition = new ChatRecognitionService(settings, capture, engine);
        recognition.DiagnosticUpdated += (_, d) => { if (!string.IsNullOrWhiteSpace(d.Text)) raw.Enqueue(d.Text); };
        var journal = new JournalRecorder(settings, monitor, sessions, capture, recognition, store,
            (_, _, elapsed) => commitTimes.Enqueue(elapsed));
        var browser = new ConversationBrowserViewModel(store);
        var main = new MainViewModel(settings, monitor, sessions, new FakeStartup(), recognition,
            journal, store, browser, db.Path, engine.Status, capture, canChangeStartup: false);
        var diagnostic = new OcrTestViewModel(settings, monitor, sessions, capture, engine, recognition, journal);
        main.StopDiagnosticAsync = diagnostic.StopAsync;
        var details = new JournalViewModel(store, loadImmediately: false);
        var automatic = new AutomaticJournalController(settings, monitor, sessions, capture, recognition, journal, store);
        var shell = new MainWindow(main, diagnostic, details, journal, automatic)
        {
            Title = "TFM Chat Logger · Offline Verification"
        };
        app.MainWindow = shell;
        shell.Show();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            self.Refresh();
            var bytes = new FileInfo(db.Path).Length;
            cpuSamples.Add(new(stage.Elapsed.TotalMilliseconds, self.TotalProcessorTime.TotalMilliseconds,
                self.WorkingSet64, self.PeakWorkingSet64, bytes));
        };

        OfflineChatWindow? fixture = null;
        void ShowFixture()
        {
            fixture = new OfflineChatWindow();
            fixture.Show();
            fixture.SetFrame(PaintRoomBatch(["ALPHA hello"], fixture.ClientSize));
            capture.BindFixture(fixture);
            fixture.Activate();
        }

        bool Found(string text) => store.GetAll().Any(row => row.Message.Contains(text, StringComparison.OrdinalIgnoreCase));
        int Count(string text) => store.GetAll().Count(row => row.Message.Contains(text, StringComparison.OrdinalIgnoreCase));

        try
        {
            ShowFixture();
            Console.WriteLine("OFFLINE_FIXTURE_READY: bring the fictional chat window to the foreground if necessary.");
            monitor.SetGameRunning(true);
            automatic.Start();
            stage.Start();
            timer.Start();
            await WaitForOfflineAsync(() => capture.IsGameAvailable, TimeSpan.FromSeconds(35));
            if (!capture.IsGameAvailable)
                throw new InvalidOperationException("The fictional chat window must be foreground. Activate the offline fixture window and retry.");

            await Task.Delay(1700);
            Report("Disarmed baseline", capture.NativeFrames == 0 && store.GetAll().Count == 0,
                "Synthetic chat was visible without producing a capture or row.");

            // Exercise the ordinary WPF commands only for this offline, process-owned fixture.
            main.ConsentChecked = true;
            main.AcceptConsentCommand.Execute(null);
            main.JournalConsent = true;
            main.RecordingEnabled = true;
            await WaitForOfflineAsync(() => Found("ALPHA hello"), TimeSpan.FromSeconds(6));
            Report("Synthetic chat to journal", Found("ALPHA hello"),
                "PrintWindow, chat locator, pinned OCR and real SQLite persistence.");
            await WaitForOfflineAsync(() => capture.AcceptedCrops >= 3, TimeSpan.FromSeconds(5));
            Report("Identical frame suppression", Count("ALPHA hello") == 1 &&
                capture.AcceptedCrops > ocrTimes.Count, $"rows={Count("ALPHA hello")}, crops={capture.AcceptedCrops}, OCR calls={ocrTimes.Count}");

            fixture!.SetFrame(PaintRoomBatch(["ALPHA hello", "ALPHA hello"], fixture.ClientSize));
            await WaitForOfflineAsync(() => Count("ALPHA hello") >= 2, TimeSpan.FromSeconds(5));
            Report("Intentional duplicate", Count("ALPHA hello") == 2, $"Expected two visible copies, got {Count("ALPHA hello")} journal rows.");

            fixture.SetScene("[Room] [Fixture] BRAVO control", "[Fixture] UNKNOWN ROOM",
                "Whisper from [Peer]: PRIVATE ONLY", "[Tribe] [Fixture] ECHO TRIBE");
            await WaitForOfflineAsync(() => Found("BRAVO control") && Found("ECHO TRIBE"), TimeSpan.FromSeconds(5));
            await Task.Delay(450);
            var channelRead = raw.Any(text => text.Contains("PRIVATE ONLY", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("UNKNOWN ROOM", StringComparison.OrdinalIgnoreCase));
            Report("Channel gates", channelRead && Found("BRAVO control") && Found("ECHO TRIBE") &&
                !Found("UNKNOWN ROOM") && !Found("PRIVATE ONLY"),
                $"unclassified and private present in OCR={channelRead}, room saved={Found("BRAVO control")}, tribe saved={Found("ECHO TRIBE")}, unknown saved={Found("UNKNOWN ROOM")}, private saved={Found("PRIVATE ONLY")}");
            main.RecordPrivate = true;
            fixture.SetScene("Whisper from [Peer]: PRIVATE IN", "Whisper to [Peer]: PRIVATE OUT",
                "[Room] [Fixture] PRIVATE CONTROL");
            await WaitForOfflineAsync(() => Found("PRIVATE IN") && Found("PRIVATE OUT"), TimeSpan.FromSeconds(5));
            var privateRows = store.GetAll();
            Report("Fictional whispers with explicit opt-in",
                privateRows.Any(row => row is {Channel: ChatChannel.Whisper, Direction: ChatDirection.Incoming, Message: "PRIVATE IN", Sender: "Peer"}) &&
                privateRows.Any(row => row is {Channel: ChatChannel.Whisper, Direction: ChatDirection.Outgoing, Message: "PRIVATE OUT", Recipient: "Peer"}),
                $"incoming saved={Found("PRIVATE IN")}, outgoing saved={Found("PRIVATE OUT")}");
            Report("Composer exclusion", capture.DraftInClient > 0 && capture.DraftInCrop == 0 &&
                !raw.Any(text => text.Contains("DRAFT_ONLY_02", StringComparison.OrdinalIgnoreCase)) && !Found("DRAFT_ONLY_02"),
                $"draft pixels in {capture.DraftInClient} fixture frames, {capture.DraftInCrop} accepted crops.");
            var rejectedManual = false;
            try { await capture.CaptureAsync(new ChatRegion(.12, .968, .25, .026), CancellationToken.None); }
            catch (InvalidOperationException) { rejectedManual = true; }
            Report("Composer-only manual region rejected", rejectedManual,
                "Manual selection crossing into the fictional composer cannot produce an OCR input crop.");

            fixture.SetNoChatScene();
            var beforeNoChat = capture.NativeFrames;
            var cropsBeforeNoChat = capture.AcceptedCrops;
            await WaitForOfflineAsync(() => capture.NativeFrames >= beforeNoChat + 2, TimeSpan.FromSeconds(5));
            Report("Fictional login excluded from OCR",
                capture.NativeFrames > beforeNoChat && capture.AcceptedCrops == cropsBeforeNoChat &&
                !raw.Any(text => text.Contains("LOGIN MARKER", StringComparison.OrdinalIgnoreCase)),
                "The fixture frame was acquired, but the real locator returned no eligible chat crop.");

            shell.Activate();
            await WaitForOfflineAsync(() => !capture.IsGameAvailable, TimeSpan.FromSeconds(3));
            var beforeOther = capture.NativeFrames;
            fixture.SetScene("[Room] [Fixture] HIDDEN WINDOW");
            await Task.Delay(1600);
            Report("Other foreground window", !capture.IsGameAvailable && capture.NativeFrames == beforeOther && !Found("HIDDEN WINDOW"),
                "The simulated chat was behind the journal window.");

            fixture.WindowState = Forms.FormWindowState.Minimized;
            var beforeMinimize = capture.NativeFrames;
            await Task.Delay(1450);
            Report("Minimize", !capture.IsGameAvailable && capture.NativeFrames == beforeMinimize,
                "No frame was acquired while the simulated chat was minimized.");
            fixture.WindowState = Forms.FormWindowState.Normal;
            fixture.ClientSize = new Size(1100, 650);
            fixture.SetScene("[Room] [Fixture] CHARLIE resize");
            fixture.Activate();
            await WaitForOfflineAsync(() => Found("CHARLIE resize"), TimeSpan.FromSeconds(6));
            Report("Restore and resize", Found("CHARLIE resize"),
                "A labelled room message was tested at a second native client size.");

            main.TogglePauseCommand.Execute(null);
            await WaitForOfflineAsync(() => main.IsPaused && !journal.IsRecording, TimeSpan.FromSeconds(5));
            var beforePause = capture.NativeFrames;
            fixture.SetScene("[Room] [Fixture] PAUSED ONLY");
            await Task.Delay(1550);
            Report("Pause", main.IsPaused && capture.NativeFrames == beforePause && !Found("PAUSED ONLY"),
                "Checked the interval after Pause acknowledgement.");
            main.TogglePauseCommand.Execute(null);
            await WaitForOfflineAsync(() => journal.Diagnostics.ParsedMessageCount > 0 &&
                journal.State == JournalRunState.Recording, TimeSpan.FromSeconds(6));
            fixture.SetScene("[Room] [Fixture] PAUSED ONLY", "[Room] [Fixture] DELTA resume");
            await WaitForOfflineAsync(() => Found("DELTA resume"), TimeSpan.FromSeconds(6));
            Report("Resume", Found("DELTA resume") && !Found("PAUSED ONLY"),
                "A fresh post-resume line saved while the visible paused-period baseline stayed out of the journal.");

            capture.BindFixture(null);
            fixture.Close();
            fixture.Dispose();
            fixture = null;
            monitor.SetGameRunning(false);
            await WaitForOfflineAsync(() => !journal.IsRecording && sessions.CurrentSession is null, TimeSpan.FromSeconds(5));
            var previousSessions = new SqliteGameSessionStore(db).GetAll().Count;
            Report("Game close", !journal.IsRecording && sessions.CurrentSession is null && !capture.IsGameAvailable,
                $"Persisted session records={previousSessions}; monitor inactive.");
            ShowFixture();
            fixture!.SetScene("[Room] [Fixture] FOXTROT restart");
            monitor.SetGameRunning(true);
            await WaitForOfflineAsync(() => Found("FOXTROT restart"), TimeSpan.FromSeconds(6));
            var newSessions = new SqliteGameSessionStore(db).GetAll().Count;
            Report("Game restart", Found("FOXTROT restart") && newSessions == previousSessions + 1,
                $"Persisted sessions before={previousSessions}, after={newSessions}.");
            var deleted = store.GetAll().SingleOrDefault(row => row.Message.Contains("FOXTROT restart", StringComparison.OrdinalIgnoreCase));
            if (deleted is not null)
            {
                await automatic.RunMaintenanceAsync(() => browser.DeleteMessageAsync(deleted.Id));
                var beforeRebaseline = capture.AcceptedCrops;
                await WaitForOfflineAsync(() => capture.AcceptedCrops >= beforeRebaseline + 2, TimeSpan.FromSeconds(5));
                var stillVisibleStayedDeleted = capture.AcceptedCrops > beforeRebaseline && !Found("FOXTROT restart");
                fixture.SetScene("[Room] [Fixture] FOXTROT restart", "[Room] [Fixture] GOLF after delete");
                await WaitForOfflineAsync(() => Found("GOLF after delete"), TimeSpan.FromSeconds(6));
                Report("Deletion and visible baseline", stillVisibleStayedDeleted && !Found("FOXTROT restart") && Found("GOLF after delete"),
                    $"deleted stayed out={!Found("FOXTROT restart")}, later message saved={Found("GOLF after delete")}");
            }
            else Report("Deletion and visible baseline", false, "The expected fixture row was unavailable to delete.");

            shell.Activate();
            await browser.RefreshAsync();
            Report("Journal UI population", browser.Conversations.Any(row => row.Count > 0),
                $"Rendered journal view model contains {browser.Conversations.Count} conversation groups.");
            var previews = raw.ToArray();
            var rowCount = store.GetAll().Count;
            if (reviewUi)
            {
                Console.WriteLine("OFFLINE_UI_READY: journal is available for computer-use inspection for 90 seconds.");
                await Task.Delay(TimeSpan.FromSeconds(90));
            }

            await InvokeConsentButtonAsync(shell, "SettingsNav");
            await InvokeConsentButtonAsync(shell, "CaptureConsentButton");
            await WaitForOfflineAsync(() => !main.HasAcceptedConsent && !journal.IsRecording &&
                main.CanChangeCaptureConsent, TimeSpan.FromSeconds(5));
            var beforeWithdrawal = capture.NativeFrames;
            fixture.Activate();
            await WaitForOfflineAsync(() => capture.IsGameAvailable, TimeSpan.FromSeconds(3));
            await Task.Delay(1400);
            Report("Withdrawal stops capture", !main.HasAcceptedConsent && !journal.IsRecording &&
                capture.IsGameAvailable && capture.NativeFrames == beforeWithdrawal,
                $"capture frames after withdrawal={capture.NativeFrames - beforeWithdrawal}");

            shell.Activate();
            await InvokeConsentButtonAsync(shell, "CaptureConsentButton");
            var explicitRenewal = main.ConsentVisibility == Wpf.Visibility.Visible && !main.ConsentChecked &&
                !settings.Load().HasAcceptedConsent;
            SetChecked(shell, "CaptureConsentCheck");
            await InvokeConsentButtonAsync(shell, "ContinueConsentButton");
            fixture.Activate();
            await WaitForOfflineAsync(() => capture.IsGameAvailable, TimeSpan.FromSeconds(3));
            await Task.Delay(1400);
            Report("Consent can be renewed after withdrawal", explicitRenewal && capture.IsGameAvailable &&
                settings.Load() is { HasAcceptedConsent: true, JournalConsent: false, RecordingEnabled: false, RecordPrivate: false } &&
                !journal.IsRecording && capture.NativeFrames == beforeWithdrawal && store.GetAll().Count == rowCount,
                "Renewed capture consent through Settings; zero new frames or rows without separate journal authorization.");

            timer.Stop();
            var contents = new
            {
                scenario = "fictional HWND only; no live game executable is selected",
                checks,
                frames = capture.NativeFrames, crops = capture.AcceptedCrops,
                draftInClient = capture.DraftInClient, draftInCrop = capture.DraftInCrop,
                rowsBeforeWithdrawal = rowCount, ocrLatency = Latency(ocrTimes.ToArray()),
                captureToSaveLatency = Latency(commitTimes.ToArray()), resourceSamples = cpuSamples,
                fictionalOcrText = previews, fixtureRows = store.GetAll().Select(row => new { row.Sender, row.Channel, row.Message })
            };
            await File.WriteAllTextAsync(Path.Combine(output, "offline-window-results.json"),
                JsonSerializer.Serialize(contents, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            timer.Stop();
            capture.BindFixture(null);
            await automatic.StopAsync();
            await journal.StopAsync();
            if (fixture is not null)
            {
                fixture.Close();
                fixture.Dispose();
            }
        }
    }

    private static async Task WaitForOfflineAsync(Func<bool> condition, TimeSpan duration)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < duration) await Task.Delay(80);
    }

    private sealed record OfflineResourceSample(double ElapsedMs, double ProcessCpuMs, long WorkingSetBytes,
        long PeakWorkingSetBytes, long DatabaseBytes);
}
