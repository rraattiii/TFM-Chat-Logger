using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using Controls = System.Windows.Controls;
using Forms = System.Windows.Forms;
using Wpf = System.Windows;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static async Task PrivateBetaRecoveryAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tfm-private-beta-checks-{Guid.NewGuid():N}.db");
        using var db = new SqliteDatabase(path);
        var persisted = new SqliteSettingsStore(db);
        Check(persisted.Load() is { HasAcceptedConsent: false, JournalConsent: false, RecordingEnabled: false,
                RecordInBackground: false, StartWithWindows: false, RecordPrivate: false },
            "a new database leaves capture, saving and startup off before first-run consent");
        using (var command = db.Connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO ApplicationSettings VALUES ('consent','True'), ('recording-enabled','False')";
            command.ExecuteNonQuery();
        }
        Check(persisted.Load() is { HasAcceptedConsent: true, RecordingEnabled: false, RecordInBackground: false },
            "an existing profile with no background preference retains foreground-only and disabled automatic recording");
        persisted.Save(AuthorizedSettings() with { RecordInBackground = true });
        Check(new SqliteSettingsStore(db).Load() is { RecordInBackground: true, RecordPrivate: false },
            "background preference survives reload and does not enable private recording");
        Check(persisted.Load().ShowPatreonLink, "the support link defaults to visible for existing profiles");
        persisted.Save(persisted.Load() with { ShowPatreonLink = false });
        Check(!new SqliteSettingsStore(db).Load().ShowPatreonLink, "the retired support preference is preserved in storage");

        var store = new SqliteJournalStore(db);
        var sessions = new GameSessionService(new SqliteGameSessionStore(db));
        var settings = new FakeSettings { Value = AuthorizedSettings() };
        var capture = new FakeCapture();
        var recognition = new JournalRecognitionFake();
        sessions.StartSession();
        var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, capture, recognition, store,
            (_, _, _) => capture.IsGameAvailable = false);
        await recorder.StartAsync();
        const string snapshot = "[Room] [Tester] FIRST\n[Room] [Tester] SECOND";
        recognition.Emit(snapshot, DateTimeOffset.UtcNow, captureStartTick: System.Diagnostics.Stopwatch.GetTimestamp());
        await WaitForOfflineAsync(() => recorder.State == JournalRunState.WaitingForGame && !recognition.IsRecording,
            TimeSpan.FromSeconds(5));
        Check(store.GetAll() is [{ Message: "FIRST" }] && recorder.State == JournalRunState.WaitingForGame,
            "loss of game availability between commits stops the run and keeps already written rows");
        capture.IsGameAvailable = true;
        await recorder.StartAsync();
        recognition.Emit(snapshot, DateTimeOffset.UtcNow);
        Check(store.GetAll().Select(row => row.Message).ToHashSet().SetEquals(["FIRST", "SECOND"]) && store.GetAll().Count == 2,
            "same visible snapshot saves the interrupted row exactly once after restart");
        await recorder.StopAsync();
    }

    private static async Task ExercisePrivateBetaWindowAsync(string ocrFolder, string output, bool controlledLiveTest)
    {
        using var db = new SqliteDatabase(Path.Combine(output, "beta-fixture.db"));
        var settings = new SqliteSettingsStore(db);
        var store = new SqliteJournalStore(db);
        var sessions = new GameSessionService(new SqliteGameSessionStore(db));
        var monitor = new JournalMonitor();
        using var fixture = new OfflineChatWindow();
        using var cover = new OfflineChatWindow { Text = "Private Beta Test · unrelated foreground window", TopMost = true };
        fixture.Show();
        fixture.Enabled = false;
        Paint("Anchor first", "Anchor second");
        cover.StartPosition = Forms.FormStartPosition.Manual;
        cover.Bounds = Rectangle.Inflate(fixture.Bounds, 24, 24);
        cover.Show();
        cover.Bounds = Rectangle.Inflate(fixture.Bounds, 24, 24);
        cover.SetScene("[Room] [Fixture] UNRELATED WINDOW");
        cover.Activate();
        var admittedWindow = fixture.Handle;
        var coverWindow = cover.Handle;
        var frames = 0;
        var behindFrames = 0;
        var crops = 0;
        var draftCrops = 0;
        var times = new ConcurrentQueue<double>();
        var contents = new ConcurrentQueue<string>();
        var checks = new List<OfflineCheck>();
        var approval = controlledLiveTest ? new ControlledGameplayApproval(() => { }) : null;
        var capture = new GameChatCapture(approval is null ? null : () => approval.CaptureAllowed, (stage, client, crop) =>
        {
            if (stage == "client-in-memory")
            {
                Interlocked.Increment(ref frames);
                if (GetBetaForegroundWindow() != admittedWindow) Interlocked.Increment(ref behindFrames);
            }
            if (stage == "automatic-ocr-crop" && crop is { } accepted)
            {
                Interlocked.Increment(ref crops);
                if (accepted.Contains(OfflineChatWindow.DraftPoint(client.Size))) Interlocked.Increment(ref draftCrops);
            }
        }, (window, pid) => pid == Environment.ProcessId && window == admittedWindow);
        var engine = new TesseractOcrEngine(ocrFolder, (elapsed, success) => { if (success) times.Enqueue(elapsed); });
        var recognition = new ChatRecognitionService(settings, capture, engine);
        recognition.DiagnosticUpdated += (_, diagnostic) =>
        {
            if (diagnostic.RecognitionPerformed && diagnostic.Error is null) contents.Enqueue(diagnostic.Text);
        };
        var recorder = new JournalRecorder(settings, monitor, sessions, capture, recognition, store);
        var controller = new AutomaticJournalController(settings, monitor, sessions, capture, recognition, recorder);
        var browser = new ConversationBrowserViewModel(store);
        var vm = new MainViewModel(settings, monitor, sessions, new FakeStartup(), recognition, recorder, store, browser,
            db.Path, engine.Status, capture, canChangeStartup: false);
        MainWindow? shell = null;
        if (approval is not null)
        {
            vm.ConfigureLiveTest(approval);
            var ocr = new OcrTestViewModel(settings, monitor, sessions, capture, engine, recognition, recorder);
            shell = new MainWindow(vm, ocr, new JournalViewModel(store, loadImmediately: false), recorder);
        }
        Console.WriteLine("BETA_FIXTURE_READY: only the two fictional test windows are eligible for interaction.");
        await WaitForOfflineAsync(() => GetBetaForegroundWindow() != admittedWindow, TimeSpan.FromSeconds(10));
        Require("Fictional window fully covered", fixture.WindowState == Forms.FormWindowState.Normal &&
            cover.Visible && cover.Bounds.Contains(fixture.Bounds) && GetBetaForegroundWindow() != admittedWindow);
        controller.Start();
        try
        {
            await Task.Delay(1200);
            Require("No capture before consent", frames == 0 && store.GetAll().Count == 0);
            Authorize();
            if (approval is null)
            {
                Require("First-run acceptance defaults to automatic background recording",
                    settings.Load() is { JournalConsent: true, RecordingEnabled: true, RecordInBackground: true, RecordPrivate: false });
                vm.RecordInBackground = false;
                await WaitForOfflineAsync(() => vm.CanChangeCaptureConsent && !recorder.IsRecording, TimeSpan.FromSeconds(5));
            }
            var beforeForegroundOnly = Volatile.Read(ref frames);
            await Task.Delay(1300);
            Require("Foreground-only mode suspends covered capture",
                !settings.Load().RecordInBackground && frames == beforeForegroundOnly);

            vm.RecordInBackground = true;
            if (approval is not null && shell is not null)
            {
                await Task.Delay(1300);
                Require("Disarmed test blocks native capture despite ordinary recording settings",
                    !approval.CaptureAllowed && frames == 0 && times.IsEmpty && !recorder.IsRecording);
                var start = (Controls.Button)shell.FindName("StartLiveTest");
                var pause = (Controls.Button)shell.FindName("RecordingPause");
                Require("Disarmed journal and tray explain how to start without offering Pause",
                    vm.RecordingStatus.Contains("Start live test") && shell.Title.Contains("Disarmed") &&
                    shell.TrayStatusText.Contains("Capture disarmed") && start.Visibility == Wpf.Visibility.Visible &&
                    start.IsEnabled && pause.Visibility == Wpf.Visibility.Collapsed);
                // Invoke the same action that the window uses after affirmative confirmation.
                vm.AuthorizeLiveTest();
                Require("Authorized UI switches to the controlled test and restores Pause",
                    approval.CaptureAllowed && shell.Title.Contains("Controlled Gameplay") &&
                    start.Visibility == Wpf.Visibility.Collapsed && pause.Visibility == Wpf.Visibility.Visible);
            }
            await WaitForOfflineAsync(() => recorder.Diagnostics.SuccessfulOcrCount >= 1 && recorder.State == JournalRunState.Recording, TimeSpan.FromSeconds(9));
            Require("Existing viewport is baselined before saving", store.GetAll().Count == 0);
            Paint("Anchor first", "Anchor second", "ALPHA hello");
            await WaitForOfflineAsync(() => Found("ALPHA hello"), TimeSpan.FromSeconds(9));
            Require("Covered native chat saves with opt-in without activating the fixture",
                Found("ALPHA hello") && behindFrames > 0 && GetBetaForegroundWindow() != admittedWindow);
            Require("No unrelated window or draft reached OCR", contents.All(text =>
                !text.Contains("UNRELATED WINDOW", StringComparison.OrdinalIgnoreCase) &&
                !text.Contains("DRAFT_ONLY", StringComparison.OrdinalIgnoreCase)) && draftCrops == 0);
            var manualDenied = false;
            try { await capture.CaptureLayoutAsync(CancellationToken.None); }
            catch (InvalidOperationException) { manualDenied = true; }
            Require("Manual calibration remains foreground only", manualDenied && !capture.IsGameAvailable);

            var initialCrops = Volatile.Read(ref crops);
            var initialOcr = times.Count;
            await WaitForOfflineAsync(() => Volatile.Read(ref crops) >= initialCrops + 2, TimeSpan.FromSeconds(6));
            Require("Repeated covered frames bypass OCR", Volatile.Read(ref crops) >= initialCrops + 2 && times.Count == initialOcr &&
                store.GetAll().Count(row => row.Message.Contains("ALPHA hello", StringComparison.OrdinalIgnoreCase)) == 1);

            Paint("Closed archive", "Anchor first", "Anchor second");
            await WaitForOfflineAsync(() => recorder.NeedsLatestChat, TimeSpan.FromSeconds(9));
            Require("Covered reverse scroll pauses ingestion", recorder.NeedsLatestChat && !Found("Closed archive"));
            Paint("Anchor first", "Anchor second", "ALPHA hello");
            await WaitForOfflineAsync(() => recorder.State == JournalRunState.Recording, TimeSpan.FromSeconds(9));
            Require("An exact return from covered history avoids re-saving rows", store.GetAll().Count == 1);

            var blank = new Bitmap(fixture.ClientSize.Width, fixture.ClientSize.Height);
            using (var graphics = Graphics.FromImage(blank)) graphics.Clear(Color.Black);
            var beforeInvalid = times.Count;
            fixture.SetFrame(blank);
            await WaitForOfflineAsync(() => recorder.Diagnostics.CaptureOutcome == ChatCaptureOutcome.BlankFrame, TimeSpan.FromSeconds(9));
            Require("A successful native paint can return a blank game frame", times.Count == beforeInvalid && recorder.IsSuspended);

            fixture.SetNoChatScene();
            await WaitForOfflineAsync(() => recorder.Diagnostics.CaptureOutcome == ChatCaptureOutcome.RegionUnverified, TimeSpan.FromSeconds(9));
            Require("A nonblank client can lack a verified chat region", times.Count == beforeInvalid && recorder.IsSuspended);

            Paint("Anchor first", "Anchor second", "ALPHA hello", "BRAVO covered");
            await WaitForOfflineAsync(() => Found("BRAVO covered"), TimeSpan.FromSeconds(9));
            Require("Covered updates save, private text stays out of storage",
                Found("BRAVO covered") && contents.Any(text => text.Contains("PRIVATE_ONLY")) && !Found("PRIVATE"));

            fixture.WindowState = Forms.FormWindowState.Minimized;
            await WaitForOfflineAsync(() => recorder.IsSuspended && !capture.IsJournalGameAvailable, TimeSpan.FromSeconds(5));
            var beforeMinimize = Volatile.Read(ref frames);
            await Task.Delay(1300);
            Require("Minimized game suspends capture", !capture.IsJournalGameAvailable && frames == beforeMinimize);
            fixture.WindowState = Forms.FormWindowState.Normal;
            cover.Activate();
            Paint("Anchor first", "Anchor second", "ALPHA hello", "BRAVO covered", "CHARLIE restored");
            await WaitForOfflineAsync(() => Found("CHARLIE restored"), TimeSpan.FromSeconds(9));
            Require("Restored game resumes without focus", Found("CHARLIE restored") && GetBetaForegroundWindow() != admittedWindow);

            vm.TogglePauseCommand.Execute(null);
            await WaitForOfflineAsync(() => vm.IsPaused && !recognition.IsRecording, TimeSpan.FromSeconds(5));
            var beforePause = Volatile.Read(ref frames);
            Paint("Anchor first", "Anchor second", "ALPHA hello", "BRAVO covered", "CHARLIE restored", "PAUSE ONLY");
            await Task.Delay(1300);
            Require("Pause drains background capture", vm.IsPaused && frames == beforePause && !Found("PAUSE ONLY"));
            vm.TogglePauseCommand.Execute(null);
            await WaitForOfflineAsync(() => recorder.Diagnostics.ParsedMessageCount > 0 &&
                recorder.State == JournalRunState.Recording, TimeSpan.FromSeconds(9));
            Paint("Anchor first", "Anchor second", "ALPHA hello", "BRAVO covered", "CHARLIE restored", "PAUSE ONLY", "DELTA resumed");
            await WaitForOfflineAsync(() => Found("DELTA resumed"), TimeSpan.FromSeconds(9));
            Require("Authorized background resume saves fresh chat", Found("DELTA resumed") && !Found("PAUSE ONLY"));

            vm.RecordInBackground = false;
            await WaitForOfflineAsync(() => !recognition.IsRecording && vm.CanPause, TimeSpan.FromSeconds(5));
            var beforeSwitch = Volatile.Read(ref frames);
            Paint("ECHO foreground");
            await Task.Delay(1200);
            Require("Switching mode drains capture behind the cover", !settings.Load().RecordInBackground &&
                frames == beforeSwitch && !Found("ECHO foreground"));

            vm.RecordInBackground = true;
            vm.ChangeCaptureConsentCommand.Execute(null);
            await WaitForOfflineAsync(() => !vm.HasAcceptedConsent && !recognition.IsRecording && vm.CanChangeCaptureConsent,
                TimeSpan.FromSeconds(5));
            var beforeWithdrawal = Volatile.Read(ref frames);
            Paint("WITHDRAWN ONLY");
            await Task.Delay(1200);
            Require("Withdrawal drains capture and clears background opt-in", !settings.Load().RecordInBackground &&
                !vm.HasAcceptedConsent && frames == beforeWithdrawal && !Found("WITHDRAWN ONLY"));
            vm.ChangeCaptureConsentCommand.Execute(null);
            vm.ConsentChecked = true;
            vm.AcceptConsentCommand.Execute(null);
            Require("Capture consent renewal does not re-enable recording", settings.Load() is
                { HasAcceptedConsent: true, RecordingEnabled: false, JournalConsent: false, RecordInBackground: false });
            Paint("Anchor first", "Anchor second", "ALPHA hello", "BRAVO covered", "CHARLIE restored", "DELTA resumed");
            vm.JournalConsent = true;
            vm.RecordingEnabled = true;
            vm.RecordInBackground = true;
            await WaitForOfflineAsync(() => recorder.State == JournalRunState.Recording && recorder.Diagnostics.SuccessfulOcrCount > 0,
                TimeSpan.FromSeconds(9));
            Paint("Anchor first", "Anchor second", "ALPHA hello", "BRAVO covered", "CHARLIE restored", "DELTA resumed", "FOXTROT renewed");
            await WaitForOfflineAsync(() => Found("FOXTROT renewed"), TimeSpan.FromSeconds(9));
            Require("Renewed authorizations resume covered recording", Found("FOXTROT renewed"));

            fixture.Close();
            monitor.SetRunning(false);
            await WaitForOfflineAsync(() => !recognition.IsRecording && sessions.CurrentSession is null, TimeSpan.FromSeconds(5));
            var closedFrames = Volatile.Read(ref frames);
            await Task.Delay(1150);
            Require("Closed game suspends rather than using the foreground window", !capture.IsJournalGameAvailable &&
                frames == closedFrames && !Found("UNRELATED WINDOW"));

            await File.WriteAllTextAsync(Path.Combine(output, "private-beta-window-results.json"), JsonSerializer.Serialize(new
            {
                checks, frames, behindFrames, crops, draftCrops, ocr = Latency(times.ToArray()), saved = store.GetAll().Count
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { await controller.StopAsync(); await recorder.StopAsync(); }

        void Authorize()
        {
            vm.ConsentChecked = true;
            vm.AcceptConsentCommand.Execute(null);
            if (approval is null) return;
            vm.JournalConsent = true;
            vm.RecordingEnabled = true;
        }
        void Paint(params string[] rows)
        {
            fixture.SetFrame(PaintRoomBatch(rows, fixture.ClientSize));
            if (cover.Visible) cover.Activate();
        }
        bool Found(string value) => store.GetAll().Any(row => row.Message.Contains(value, StringComparison.OrdinalIgnoreCase));
        void Require(string name, bool pass)
        {
            checks.Add(new(name, pass, recorder.LastError ?? ""));
            if (!pass) throw new InvalidOperationException(
                $"{name}: {recorder.LastError}; state={recorder.State}; native={frames}; crops={crops}; " +
                $"focusedFixture={GetBetaForegroundWindow() == admittedWindow}; focusedCover={GetBetaForegroundWindow() == coverWindow}; " +
                $"liveApproval={approval?.CaptureAllowed}; gameAvailable={capture.IsJournalGameAvailable}; fixtureVisible={fixture.Visible}");
            Console.WriteLine("PASS " + name);
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern nint GetBetaForegroundWindow();
}
