using System.Drawing;
using Microsoft.Data.Sqlite;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static readonly TimeSpan FixtureDeadline = TimeSpan.FromSeconds(10);

    private static async Task RunHardeningChecksAsync(bool diagnosticPrivacy)
    {
        Check(diagnosticPrivacy, "Clear Results drops queued and in-flight OCR while closing clears the last result");
        await RecognitionOwnershipAsync();
        await CommitBoundaryAsync(revokeConsent: false);
        await CommitBoundaryAsync(revokeConsent: true);
        ConsentProvenanceAndSessionGate();
        await PrivacyAndDeletedSnapshotAsync();
        await RetentionWhileIdleAsync();
        SafeOutputAndBackupInputs();
        await OcrBoundsAndProvenanceAsync();
        await LocalWorkerCancellationAsync();
    }

    private static bool VerifyDiagnosticClearAndClose()
    {
        var settings = new FakeSettings { Value = AuthorizedSettings() };
        var recognition = new JournalRecognitionFake();
        var diagnostic = new OcrTestViewModel(settings, new FakeMonitor(), new GameSessionService(new FakeSessionStore()),
            new FakeCapture(), new FakeOcr(), recognition, delay: (_, _) => Task.CompletedTask);
        var window = new OcrTestWindow(diagnostic);
        window.Show();
        diagnostic.StartCommand.Execute(null);
        var old = System.Diagnostics.Stopwatch.GetTimestamp();
        recognition.Emit("[Fixture] QUEUED_BEFORE_CLEAR", DateTimeOffset.UtcNow, captureStartTick: old);
        diagnostic.ClearResultsCommand.Execute(null);
        recognition.Emit("[Fixture] CAPTURED_BEFORE_CLEAR", DateTimeOffset.UtcNow, captureStartTick: old);
        PumpDispatcher(Task.Delay(25));
        var oldDrops = diagnostic.Text == "" && diagnostic.StructuredMessages.Count == 0;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        recognition.Emit("[Fixture] NEW_AFTER_CLEAR", DateTimeOffset.UtcNow, captureStartTick: now);
        PumpDispatcher(Task.Delay(25));
        var newAppears = diagnostic.Text.Contains("NEW_AFTER_CLEAR", StringComparison.Ordinal);
        window.Close();
        return oldDrops && newAppears && diagnostic.Text == "" && diagnostic.StructuredMessages.Count == 0 && diagnostic.Preview is null;
    }

    private sealed class DelayedOcr : IOcrEngine
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<string> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Status => "fixture engine";
        public Task<string> RecognizeAsync(byte[] png, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            return Release.Task;
        }
    }

    private static async Task RecognitionOwnershipAsync()
    {
        var settings = new FakeSettings { Value = AuthorizedSettings() };
        var engine = new DelayedOcr();
        var recognition = new ChatRecognitionService(settings, new FakeCapture(), engine);
        var callbacks = 0;
        recognition.DiagnosticUpdated += (_, diagnostic) =>
        {
            if (!string.IsNullOrWhiteSpace(diagnostic.Text)) Interlocked.Increment(ref callbacks);
        };
        var run = recognition.StartJournalAsync(1);
        await engine.Entered.Task.WaitAsync(FixtureDeadline);
        var stop = recognition.StopAsync();
        Check(!stop.IsCompleted && recognition.IsRecording, "stopping retains ownership while a delayed OCR response is outstanding");
        try { await recognition.StartJournalAsync(2); throw new Exception("competing recognition unexpectedly started"); }
        catch (InvalidOperationException) { Check(true, "one OCR run owns capture while stopping"); }
        engine.Release.SetResult("[Room] [FixtureUser] STALE_RESPONSE");
        await Task.WhenAll(run, stop).WaitAsync(FixtureDeadline);
        Check(callbacks == 0 && !recognition.IsRecording, "cancelled OCR results are discarded before any diagnostic callback");
        await recognition.StopAsync();
        Check(!recognition.IsRecording, "repeated shutdown after stopping is safe");
    }

    private sealed class BlockingStore : IJournalStore
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ManualResetEventSlim Release = new();
        internal readonly List<JournalMessage> Rows = [];
        public long AddIfNew(JournalMessage message)
        {
            Entered.TrySetResult();
            if (!Release.Wait(FixtureDeadline)) throw new TimeoutException("blocked-write fixture timed out");
            Rows.Add(message);
            return Rows.Count;
        }
        public IReadOnlyList<JournalMessage> GetAll() => Rows;
        public IReadOnlyList<JournalMessage> GetRecentForSession(long id, int limit) => [];
        public void AssociateRecipient(long id, string name) => throw new NotSupportedException();
        public int DeleteBefore(DateTimeOffset cutoff) => throw new IOException("simulated retention I/O failure");
        public int DeleteAll() => throw new NotSupportedException();
    }

    private static async Task CommitBoundaryAsync(bool revokeConsent)
    {
        var settings = new FakeSettings { Value = AuthorizedSettings() };
        var monitor = new JournalMonitor();
        var sessions = new GameSessionService(new FakeSessionStore());
        sessions.StartSession();
        var recognition = new JournalRecognitionFake();
        var store = new BlockingStore();
        var recorder = new JournalRecorder(settings, monitor, sessions, new FakeCapture(), recognition, store);
        await recorder.StartAsync();
        var emit = Task.Run(() => recognition.Emit("[Room] [FixtureUser] FIRST\n[Room] [FixtureUser] SECOND", DateTimeOffset.UtcNow));
        try
        {
            await store.Entered.Task.WaitAsync(FixtureDeadline);
            settings.Value = revokeConsent ? settings.Value with { JournalConsent = false } : settings.Value with { IsPaused = true };
            var stop = recorder.StopAsync();
            Check(!stop.IsCompleted && recorder.State == JournalRunState.Stopping,
                $"stop is not acknowledged during a commit (withdraw={revokeConsent})");
            store.Release.Set();
            await Task.WhenAll(emit, stop).WaitAsync(FixtureDeadline);
            recognition.Emit("[Room] [FixtureUser] TOO_LATE", DateTimeOffset.UtcNow);
            Check(store.Rows.Count == 1 && store.Rows[0].Message == "FIRST" && recorder.State == JournalRunState.Stopped,
                $"only the admitted transaction finishes before acknowledgement (withdraw={revokeConsent})");
        }
        finally { store.Release.Set(); await recorder.StopAsync(); store.Release.Dispose(); }
    }

    private static void ConsentProvenanceAndSessionGate()
    {
        var dir = Directory.CreateTempSubdirectory("tfm-consent-fixture-");
        try
        {
            using var db = new SqliteDatabase(Path.Combine(dir.FullName, "fixture.db"));
            var settings = new SqliteSettingsStore(db);
            using (var command = db.Connection.CreateCommand())
            {
                command.CommandText = "INSERT INTO ApplicationSettings VALUES('record-private','True')";
                command.ExecuteNonQuery();
            }
            Check(!settings.Load().RecordPrivate, "a saved legacy true without provenance requires fresh private opt-in");
            var store = new SqliteJournalStore(db);
            var sessions = new GameSessionService(new SqliteGameSessionStore(db));
            var monitor = new FakeMonitor();
            var vm = new MainViewModel(settings, monitor, sessions, new FakeStartup(), new FakeRecognition(),
                new AutoJournalFake(), store, new ConversationBrowserViewModel(store));
            monitor.SetGameRunning(true);
            Check(sessions.CurrentSession is null, "game startup does not persist a session before capture and journal consent");
            vm.ConsentChecked = true;
            vm.AcceptConsentCommand.Execute(null);
            Check(settings.Load() is
                { CaptureConsentAt: not null, JournalConsentAt: not null, RecordPrivate: false, PrivateConsentAt: null } &&
                sessions.CurrentSession is not null, "first-run consent records capture and journal provenance without opting in to private saving");
            vm.RecordPrivate = true;
            Check(settings.Load() is { JournalConsentAt: not null, RecordPrivate: true, PrivateConsentAt: not null } &&
                sessions.CurrentSession is not null, "a new explicit choice records journal/private provenance and enables sessions");
            vm.ChangeCaptureConsentCommand.Execute(null);
            Check(settings.Load() is { HasAcceptedConsent: false, CaptureConsentWithdrawn: true, RecordPrivate: false,
                    JournalConsent: false, RecordingEnabled: false } && sessions.CurrentSession is null,
                "withdrawal persists and closes the session while preserving existing history");
            Check(vm.ConsentVisibility == System.Windows.Visibility.Collapsed, "withdrawing consent leaves the local journal accessible");
        }
        finally { SqliteConnection.ClearAllPools(); dir.Delete(recursive: true); }
    }

    private static async Task PrivacyAndDeletedSnapshotAsync()
    {
        var dir = Directory.CreateTempSubdirectory("tfm-deletion-fixture-");
        try
        {
            using var db = new SqliteDatabase(Path.Combine(dir.FullName, "fixture.db"));
            var sessions = new GameSessionService(new SqliteGameSessionStore(db));
            sessions.StartSession();
            var store = new SqliteJournalStore(db);
            var settings = new FakeSettings { Value = AuthorizedSettings() };
            var monitor = new JournalMonitor();
            var recognition = new JournalRecognitionFake();
            var recorder = new JournalRecorder(settings, monitor, sessions, new FakeCapture(), recognition, store);
            var at = DateTimeOffset.UtcNow;
            const string room = "[Room] [FixtureUser] VISIBLE_BEFORE_DELETION";
            try
            {
                await recorder.StartAsync();
                recognition.Emit(room + "\n  PRIVATE_BODY_ONLY\n> [FixtureOther] [FixtureSelf] WHISPER_ONLY", at);
                Check(store.GetAll().Select(row => row.Message).SequenceEqual(["VISIBLE_BEFORE_DELETION"]),
                    "a restrictive channel configuration drops indented ambiguous text and recognized whispers");
                await recorder.StopAsync();
                store.SetFavorite("room:FixtureUser", true);
                var removed = store.DeleteMessage(store.GetAll().Single().Id);
                using var query = db.Connection.CreateCommand();
                query.CommandText = "SELECT count(*) FROM ConversationFavorites";
                Check(removed == 1 && (long)query.ExecuteScalar()! == 0 && store.NeedsFreshCaptureBaseline(),
                    "message deletion clears orphaned favorites and persists the fresh-snapshot policy");
                var reopenedRecorder = new JournalRecorder(settings, monitor, sessions, new FakeCapture(), recognition, new SqliteJournalStore(db));
                try
                {
                    await reopenedRecorder.StartAsync();
                    recognition.Emit(room, at.AddSeconds(1));
                    Check(store.GetAll().Count == 0, "first snapshot of a new recorder does not reinsert deleted visible text");
                    recognition.Emit(room + "\n[Room] [FixtureUser] NEW_AFTER_DELETION", at.AddSeconds(2));
                    Check(store.GetAll().Single().Message == "NEW_AFTER_DELETION", "later newly visible text still saves");
                }
                finally { await reopenedRecorder.StopAsync(); }
                var result = store.DeleteAllWithResult();
                Check(result is { MessagesDeleted: 1, CompactionError: null } && new SqliteGameSessionStore(db).GetAll().Count == 1,
                    "logical journal deletion and compaction report separately and preserve session metadata");
            }
            finally { await recorder.StopAsync(); }
        }
        finally { SqliteConnection.ClearAllPools(); dir.Delete(recursive: true); }
    }

    private sealed class FixtureClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset Now = initial;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task RetentionWhileIdleAsync()
    {
        var dir = Directory.CreateTempSubdirectory("tfm-retention-fixture-");
        try
        {
            using var db = new SqliteDatabase(Path.Combine(dir.FullName, "fixture.db"));
            var settings = new FakeSettings { Value = new AppSettings(RetentionDays: 1) };
            var journal = new SqliteJournalStore(db);
            var monitor = new FakeMonitor();
            var sessions = new GameSessionService(new SqliteGameSessionStore(db));
            var session = sessions.StartSession();
            var recorder = new AutoJournalFake();
            var when = DateTimeOffset.UtcNow;
            var clock = new FixtureClock(when);
            var capture = new FakeCapture();
            var recognition = new FakeRecognition();
            var scheduler = new AutomaticJournalController(settings, monitor, sessions, capture, recognition, recorder, journal, clock);
            var pruned = 0;
            scheduler.RetentionStatusChanged += (_, count) => pruned += count;
            journal.AddIfNew(new JournalMessage(0, session.Id, "FixtureUser", null, "TIME_LIMIT", when.AddDays(-1).AddMinutes(1),
                ChatChannel.Room, null, ParsingStatus.Parsed, null, RecipientSource.Unknown, "retention-fixture"));
            await scheduler.CheckOnceAsync();
            Check(journal.GetAll().Count == 1 && pruned == 0, "retention preserves data within its age limit");
            clock.Now = when.AddMinutes(5);
            await scheduler.CheckOnceAsync();
            Check(journal.GetAll().Count == 0 && pruned == 1 && recorder.Starts == 0,
                "scheduled retention expires messages while capture is off");
            var failingStore = new BlockingStore();
            using var release = failingStore.Release;
            var errors = new AutomaticJournalController(settings, monitor, sessions, capture, recognition, recorder, failingStore, clock);
            string? lastError = null;
            errors.RetentionStatusChanged += (message, _) => lastError = message;
            await errors.CheckOnceAsync();
            Check(lastError?.Contains("simulated retention I/O failure", StringComparison.Ordinal) == true,
                "scheduled expiration failures are reported");
        }
        finally { SqliteConnection.ClearAllPools(); dir.Delete(recursive: true); }
    }

    private static void SafeOutputAndBackupInputs()
    {
        var dir = Directory.CreateTempSubdirectory("tfm-safe-file-fixture-");
        try
        {
            var database = Path.Combine(dir.FullName, "fixture.db");
            using var db = new SqliteDatabase(database);
            var validated = 0;
            var store = new SqliteJournalStore(db, _ => validated++);
            var result = Path.Combine(dir.FullName, "new-output.db");
            try { JournalFileOutput.WriteNew(result, output => { output.WriteByte(7); throw new IOException("interrupted fixture write"); }); }
            catch (IOException) { Check(!File.Exists(result) && !Directory.EnumerateFiles(dir.FullName, "*.tmp").Any(),
                "failed output does not publish a partial destination or retain staging"); }
            File.WriteAllText(result, "existing fixture");
            try { JournalFileOutput.NewDestination(result, database); throw new Exception("overwrite guard did not engage"); }
            catch (InvalidOperationException) { Check(File.ReadAllText(result) == "existing fixture", "existing destinations stay unchanged"); }
            try { JournalFileOutput.NewDestination(database + "-wal", database); throw new Exception("sidecar guard did not engage"); }
            catch (InvalidOperationException) { Check(true, "database transaction paths are reserved even while absent"); }
            var tooLarge = Path.Combine(dir.FullName, "oversize.tfmbackup");
            using (var output = File.Create(tooLarge)) output.SetLength(SqliteJournalStore.MaximumBackupDatabaseBytes + 51);
            try { store.DecryptBackupToFile(tooLarge, result + ".new", "fixture-password"); throw new Exception("size guard did not engage"); }
            catch (InvalidDataException) { Check(validated == 0 && !File.Exists(result + ".new"), "oversized backup is rejected before validation and output"); }
            var backup = Path.Combine(dir.FullName, "clean.tfmbackup");
            store.CreateEncryptedBackup(backup, "fixture-password");
            var damaged = File.ReadAllBytes(backup);
            damaged[^1] ^= 1;
            var bad = Path.Combine(dir.FullName, "damaged.tfmbackup");
            File.WriteAllBytes(bad, damaged);
            try { store.DecryptBackupToFile(bad, result + ".new", "fixture-password"); throw new Exception("authentication did not engage"); }
            catch (InvalidDataException) { Check(validated == 0 && !File.Exists(result + ".new"), "damaged authentication tag never reaches SQLite or output"); }
        }
        finally { SqliteConnection.ClearAllPools(); dir.Delete(recursive: true); }
    }

    private static async Task OcrBoundsAndProvenanceAsync()
    {
        var dir = Directory.CreateTempSubdirectory("tfm-ocr-path-fixture-");
        try
        {
            Check(GameChatCapture.IsInsideChat(new Rectangle(4, 20, 300, 100), new Rectangle(5, 25, 100, 20)) &&
                !GameChatCapture.IsInsideChat(new Rectangle(4, 20, 300, 100), new Rectangle(5, 105, 100, 20)),
                "manual selection must fit inside the current detected chat region");
            var game = Directory.CreateDirectory(Path.Combine(dir.FullName, "steamapps", "common", "Transformice"));
            var fakeClient = Path.Combine(game.FullName, "Transformice.exe");
            File.WriteAllText(fakeClient, "fictional non-executable client");
            Check(!GameChatCapture.IsApprovedSteamImage(fakeClient), "a same-name executable with the expected path shape fails the hash gate");
            var executable = Path.Combine(dir.FullName, "tesseract.exe");
            File.WriteAllText(executable, "fictional non-executable OCR substitute");
            var engine = new TesseractOcrEngine(dir.FullName);
            try { await engine.RecognizeAsync([1, 2, 3], CancellationToken.None); throw new Exception("PNG check did not engage"); }
            catch (InvalidDataException) { Check(true, "invalid PNG is rejected before executable verification or execution"); }
            try { await engine.RecognizeAsync(FixtureImage("FIXTURE", Color.White), CancellationToken.None); throw new Exception("provenance check did not engage"); }
            catch (InvalidDataException) { Check(true, "a substituted OCR executable never launches"); }
        }
        finally { dir.Delete(recursive: true); }
    }

    private static AppSettings AuthorizedSettings() =>
        new(HasAcceptedConsent: true, RecordingEnabled: true, JournalConsent: true,
            Region: new ChatRegion(0, 0, .5, .5), RecordingRegionConfirmed: true);

    private static async Task LocalWorkerCancellationAsync()
    {
        var dir = Directory.CreateTempSubdirectory("tfm-worker-fixture-");
        using var stop = new CancellationTokenSource(FixtureDeadline);
        Task<byte[]>? work = null;
        var pidPath = Path.Combine(dir.FullName, "worker.pid");
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
                "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in new[]
            {
                "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                "[IO.File]::WriteAllText($env:TFM_WORKER_FIXTURE_PID,[string]$PID); [Threading.Thread]::Sleep(60000)"
            })
                start.ArgumentList.Add(argument);
            start.Environment["TFM_WORKER_FIXTURE_PID"] = pidPath;
            work = BoundedChildProcess.RunAsync(start, [], 1024, FixtureDeadline, stop.Token);
            var ready = false;
            var pid = 0;
            while (!ready && !work.IsCompleted)
            {
                try
                {
                    if (File.Exists(pidPath)) ready = int.TryParse(await File.ReadAllTextAsync(pidPath), out pid);
                }
                catch (IOException) { /* Wait until the fixture closes its PID file. */ }
                if (!ready) await Task.Delay(20);
            }
            if (!ready)
            {
                await work;
                throw new InvalidOperationException("The local worker did not enter the cancellation fixture.");
            }
            stop.Cancel();
            try { await work.WaitAsync(FixtureDeadline); throw new Exception("worker ignored cancellation"); }
            catch (OperationCanceledException) { }
            bool exited;
            try
            {
                using var child = System.Diagnostics.Process.GetProcessById(pid);
                exited = child.HasExited;
            }
            catch (ArgumentException) { exited = true; }
            Check(exited, "cancelling the real bounded worker waits for process exit");
        }
        finally
        {
            stop.Cancel();
            if (work is not null)
            {
                try { await work; }
                catch { /* The test above reports the primary failure. */ }
            }
            File.Delete(pidPath);
            dir.Delete();
        }
    }
}
