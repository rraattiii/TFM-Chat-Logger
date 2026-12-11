using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;
using Wpf = System.Windows;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private const int EnduranceSeconds = 780;
    private const int FixtureCadenceSeconds = 3;

    private sealed class EnduranceCapture(byte[][] frames, Stopwatch clock, Func<bool> authorized) : IAutomaticChatRegionCapture
    {
        private int _visible = 1;
        internal bool Visible { set => Volatile.Write(ref _visible, value ? 1 : 0); }
        public bool IsGameAvailable => authorized() && Volatile.Read(ref _visible) != 0;

        public Task<byte[]?> CaptureChatAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsGameAvailable) return Task.FromResult<byte[]?>(null);
            var second = (int)clock.Elapsed.TotalSeconds;
            if (second is >= 60 and < 75) second = 60;
            return Task.FromResult<byte[]?>(frames[Math.Min(second / FixtureCadenceSeconds, frames.Length - 1)]);
        }

        public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed record EnduranceSample(double Seconds, double CpuMs, long WorkingSet, long PrivateBytes, long ManagedBytes,
        int Handles, long OcrCalls, long Saves, long OcrFailures, bool CaptureAllowed, string Phase);

    private static async Task MeasureGameplayEnduranceAsync(string ocrFolder, string output)
    {
        var frames = Enumerable.Range(0, EnduranceSeconds / FixtureCadenceSeconds)
            .Select(index => RenderGameplayText($"[Room] [Fixture] round {index:D3}", false)).ToArray();
        var path = Path.Combine(output, "endurance-fixture.db");
        var samples = new List<EnduranceSample>();
        var expirySeconds = 0d;
        var capturesAtExpiry = 0L;
        var saves = 0L;
        var sessionsBeforeExpiry = 0;
        bool trayStayedAvailable;
        using (var database = new SqliteDatabase(path))
        {
            var store = new SqliteJournalStore(database);
            var sessionStore = new SqliteGameSessionStore(database);
            var sessions = new GameSessionService(sessionStore);
            var settings = new FakeSettings { Value = AuthorizedSettings() with { JournalConsent = false, RecordingEnabled = false } };
            var monitor = new JournalMonitor();
            var approval = new ControlledGameplayApproval(() => { });
            var watch = new Stopwatch();
            var capture = new EnduranceCapture(frames, watch, () => approval.CaptureAllowed);
            var ocrCalls = 0L;
            var failures = 0L;
            var engine = new TesseractOcrEngine(ocrFolder, (_, success) =>
            {
                Interlocked.Increment(ref ocrCalls);
                if (!success) Interlocked.Increment(ref failures);
            });
            var recognition = new ChatRecognitionService(settings, capture, engine);
            var recorder = new JournalRecorder(settings, monitor, sessions, capture, recognition, store,
                (_, _, _) => Interlocked.Increment(ref saves));
            var controller = new AutomaticJournalController(settings, monitor, sessions, capture, recognition, recorder, store);
            var vm = new MainViewModel(settings, monitor, sessions, new FakeStartup(), recognition, recorder, store,
                new ConversationBrowserViewModel(store), database.Path, engine.Status, capture, canChangeStartup: false);
            vm.ConfigureLiveTest(approval);
            var ocrVm = new OcrTestViewModel(settings, monitor, sessions, capture, engine, recognition, recorder);
            vm.StopDiagnosticAsync = ocrVm.StopAsync;
            var window = new MainWindow(vm, ocrVm, new JournalViewModel(store, loadImmediately: false), recorder, controller)
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowState = Wpf.WindowState.Minimized
            };
            Wpf.Application.Current.MainWindow = window;
            window.Closing += (_, args) => File.AppendAllText(Path.Combine(output, "lifecycle.log"),
                $"{DateTimeOffset.UtcNow:O} fixture window closing, cancelled={args.Cancel}{Environment.NewLine}");
            window.Show();
            window.Close();
            Check(window.IsTrayVisible && !window.ShowInTaskbar, "closing the endurance window retains the tray process");

            using var process = Process.GetCurrentProcess();
            using var stream = new StreamWriter(Path.Combine(output, "samples.jsonl")) { AutoFlush = true };
            var lastPhase = "";
            var reportedMinute = -1;
            var testedExpiredReconnect = false;
            watch.Start();
            vm.AuthorizeLiveTest();
            Check(approval.CaptureAllowed, "the fictional endurance run starts with an explicit bounded approval");
            controller.Start();
            try
            {
                while (watch.Elapsed.TotalSeconds < EnduranceSeconds)
                {
                    var second = (int)watch.Elapsed.TotalSeconds;
                    var phase = approval.CaptureAllowed ? second switch
                    {
                        >= 60 and < 75 => "unchanged",
                        >= 120 and < 135 => "window-unavailable",
                        >= 240 and < 255 => "game-disconnected",
                        _ => "recording"
                    } : "expired";
                    if (phase != lastPhase)
                    {
                        capture.Visible = phase is not ("window-unavailable" or "game-disconnected");
                        var running = phase != "game-disconnected";
                        if (monitor.IsGameRunning != running) monitor.SetRunning(running);
                        lastPhase = phase;
                    }
                    if (approval.TakeExpiration())
                    {
                        await vm.StopExpiredLiveTestAsync();
                        expirySeconds = watch.Elapsed.TotalSeconds;
                        capturesAtExpiry = Interlocked.Read(ref ocrCalls);
                    }
                    if (expirySeconds > 0 && second >= 750 && !testedExpiredReconnect)
                    {
                        monitor.SetRunning(false);
                        monitor.SetRunning(true);
                        testedExpiredReconnect = true;
                    }
                    process.Refresh();
                    var sample = new EnduranceSample(watch.Elapsed.TotalSeconds, process.TotalProcessorTime.TotalMilliseconds,
                        process.WorkingSet64, process.PrivateMemorySize64, GC.GetTotalMemory(false), process.HandleCount,
                        Interlocked.Read(ref ocrCalls), Interlocked.Read(ref saves), Interlocked.Read(ref failures),
                        approval.CaptureAllowed, phase);
                    samples.Add(sample);
                    await stream.WriteLineAsync(JsonSerializer.Serialize(sample));
                    if (second / 60 > reportedMinute)
                    {
                        reportedMinute = second / 60;
                        Console.WriteLine($"Minute {reportedMinute}, {phase}, {sample.OcrCalls} OCR calls, {sample.Saves} saves.");
                    }
                    await Task.Delay(1000);
                }
                trayStayedAvailable = window.IsTrayVisible && !window.ShowInTaskbar;
                sessionsBeforeExpiry = sessionStore.GetAll().Count;
                Check(expirySeconds >= 719 && watch.Elapsed.TotalSeconds - expirySeconds >= 50,
                    "the process remained alive at least 50 seconds beyond a real 12-minute approval");
                Check(trayStayedAvailable && vm.CompactRecordingStatus == "Live test expired" &&
                    !recorder.IsRecording && !recognition.IsRecording && sessions.CurrentSession is null &&
                    testedExpiredReconnect && sessionStore.GetAll().All(session => session.EndedAt.HasValue),
                    "expiry drains capture and session metadata, with the tray and its expired status still available");
                Check(samples[^1].OcrCalls == capturesAtExpiry &&
                    samples.Where(sample => sample.Seconds >= expirySeconds).Select(sample => sample.Saves).Distinct().Count() == 1,
                    "no OCR or journal writes occur after expiry");
                Check(samples.Any(sample => sample.Phase == "game-disconnected") && sessionsBeforeExpiry >= 2 &&
                    samples.Any(sample => sample.Seconds > 260 && sample.Saves > samples.First(before => before.Seconds >= 240).Saves),
                    "the recorder survived a simulated game exit and saved new rows after the game returned");
                Check(samples.Any(sample => sample.Phase == "window-unavailable") &&
                    samples.Any(sample => sample.Seconds > 140 && sample.Saves > samples.First(before => before.Seconds >= 120).Saves),
                    "capture recovered when the fictional game window became available");
                var idle = samples.Where(sample => sample.Seconds is >= 64 and < 74).ToArray();
                Check(idle.Length >= 5 && idle.Select(sample => sample.OcrCalls).Distinct().Count() == 1 &&
                    idle.Select(sample => sample.Saves).Distinct().Count() == 1,
                    "identical crops stay idle without repeated OCR or saving");
            }
            finally
            {
                await controller.StopAsync();
                await ocrVm.StopAsync();
                await recorder.StopAsync();
                sessions.EndSession();
            }
        }

        SqliteConnection.ClearAllPools();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        var integrity = (string?)command.ExecuteScalar();
        command.CommandText = "SELECT COUNT(*) FROM pragma_foreign_key_check";
        var foreignKeyErrors = (long)command.ExecuteScalar()!;
        command.CommandText = "SELECT COUNT(*) FROM JournalMessages";
        var rows = (long)command.ExecuteScalar()!;
        command.CommandText = "SELECT COUNT(*) FROM (SELECT SessionId,EvidenceKey FROM JournalMessages GROUP BY SessionId,EvidenceKey HAVING COUNT(*) > 1)";
        var duplicates = (long)command.ExecuteScalar()!;
        Check(integrity == "ok" && foreignKeyErrors == 0 && rows == saves && rows > 100 && duplicates == 0,
            "the reopened journal passes integrity and foreign key checks and matches save events");

        var counts = Environment.ProcessorCount;
        var elapsed = samples[^1].Seconds - samples[0].Seconds;
        var cpu = samples.Zip(samples.Skip(1), (before, after) =>
            (after.CpuMs - before.CpuMs) / ((after.Seconds - before.Seconds) * 10 * counts)).ToArray();
        var report = new
        {
            durationSeconds = samples[^1].Seconds, expirySeconds, trayStayedAvailable, samples = samples.Count,
            machineCpuMeanPercent = (samples[^1].CpuMs - samples[0].CpuMs) / (elapsed * 10 * counts),
            machineCpuSamplePeakPercent = cpu.Max(), warmWorkingSetBytes = samples.First(sample => sample.Seconds >= 90).WorkingSet,
            peakWorkingSetBytes = samples.Max(sample => sample.WorkingSet), finalWorkingSetBytes = samples[^1].WorkingSet,
            warmPrivateBytes = samples.First(sample => sample.Seconds >= 90).PrivateBytes,
            peakPrivateBytes = samples.Max(sample => sample.PrivateBytes), finalPrivateBytes = samples[^1].PrivateBytes,
            finalManagedBytes = samples[^1].ManagedBytes, peakHandles = samples.Max(sample => sample.Handles),
            ocrCalls = samples[^1].OcrCalls, ocrFailures = samples[^1].OcrFailures, rows, duplicates, integrity, foreignKeyErrors,
            sessionsBeforeExpiry, databaseBytes = new FileInfo(path).Length
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(output, "endurance-results.json"), json);
        Console.WriteLine(json);
    }
}
