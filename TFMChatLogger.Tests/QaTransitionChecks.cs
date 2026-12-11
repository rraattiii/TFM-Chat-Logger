using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private sealed record QaTransitionResult(string Id, string Scenario, string Expected, string Actual, bool Passed);
    private enum ResumeFault { None, StaleCapture, EmptyAndUnchanged, LostForeground, OcrFailure, Unpositioned }

    private static async Task<int> RunQaTransitionsAsync(string output)
    {
        var results = new List<QaTransitionResult>();
        var scenarioNumber = 0;
        foreach (var reverse in new[] { false, true })
        foreach (var fault in Enum.GetValues<ResumeFault>())
        foreach (var replace in new[] { false, true })
        foreach (var repeat in new[] { false, true })
        {
            var id = $"RES-{++scenarioNumber:D3}";
            var label = $"{(reverse ? "Reverse scroll" : "Uncertain OCR overlap")}, {fault}, " +
                $"{(replace ? "replaced live viewport" : "old anchors retained")}, {(repeat ? "rapid identical submissions" : "single submission")}";
            await Execute(id, label, "One eligible Resume frame clears the hold, leaves the baseline unsaved and preserves new occurrences.",
                fixture => ReplayResumeAsync(fixture, reverse, fault, replace, repeat));
        }
        await Execute("PRV-021", "Pause and resume with private-period Room text still visible",
            "The paused submission stays out of storage before and after Resume.",
            fixture => ReplayRestrictionAsync(fixture, withdraw: false));
        await Execute("PRV-022", "Withdraw consent and renew with unapproved Room text still visible",
            "Renewal starts a new session and leaves the unapproved submission unsaved.",
            fixture => ReplayRestrictionAsync(fixture, withdraw: true));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"QA transitions: {results.Count(result => result.Passed)}/{results.Count} scenarios passed.");
        return results.All(result => result.Passed) ? 0 : 1;

        async Task Execute(string id, string scenario, string expected, Func<QaRecorderFixture, Task<string>> test)
        {
            try
            {
                await using var fixture = new QaRecorderFixture();
                await fixture.Recorder.StartAsync();
                var actual = await test(fixture);
                results.Add(new(id, scenario, expected, actual, true));
            }
            catch (Exception ex)
            {
                results.Add(new(id, scenario, expected, ex.Message, false));
                Console.WriteLine($"FAIL {id}: {ex.Message}");
            }
        }
    }

    private static async Task<string> ReplayResumeAsync(QaRecorderFixture fixture, bool reverse, ResumeFault fault,
        bool replace, bool repeat)
    {
        fixture.Emit("anchor one", "anchor two");
        fixture.Emit("anchor one", "anchor two", "before hold");
        fixture.Emit(reverse ? ["older history", "anchor one", "anchor two"] : ["disjoint old A", "disjoint old B"]);
        Require(fixture.Recorder.NeedsLatestChat && fixture.Saved("before hold"), "Hold did not protect existing history.");
        fixture.Recorder.ConfirmLatestChat();
        fixture.Recorder.ConfirmLatestChat();
        Require(fixture.Recognition.Invalidations == 1, "Repeat Resume click queued a second request.");
        string[] baseline = replace ? ["fresh first", "fresh second"] : ["anchor one", "anchor two", "before hold"];
        switch (fault)
        {
            case ResumeFault.StaleCapture:
                fixture.Emit(baseline, captureTick: 1);
                break;
            case ResumeFault.EmptyAndUnchanged:
                fixture.Emit([]);
                fixture.Recognition.Emit(new("", TimeSpan.Zero, null, null, fixture.At,
                    CapturePerformed: true, CaptureOutcome: ChatCaptureOutcome.Unchanged));
                Require(fixture.Recognition.Invalidations == 2, "Unreadable OCR requested more than one override of unchanged suppression.");
                break;
            case ResumeFault.LostForeground:
                fixture.Capture.Available = false;
                fixture.Emit(baseline);
                await WaitForOfflineAsync(() => !fixture.Recognition.IsRecording, TimeSpan.FromSeconds(3));
                fixture.Capture.Available = true;
                await fixture.Recorder.StartAsync();
                break;
            case ResumeFault.OcrFailure:
                fixture.Recognition.Emit("", fixture.At, error: "fictional OCR failure", captureStartTick: Stopwatch.GetTimestamp());
                break;
            case ResumeFault.Unpositioned:
                fixture.Emit(baseline, positioned: false);
                break;
        }
        Require(fixture.Recorder.IsResumingLatestChat && fixture.Saved("before hold"),
            "The queued Resume accepted an ineligible frame or imported history.");
        fixture.Emit(baseline);
        Require(!fixture.Recorder.IsResumingLatestChat && !fixture.Recorder.NeedsLatestChat && fixture.Saved("before hold"),
            "Resume did not accept the new baseline, or replayed its contents.");
        string[] fresh = repeat ? ["new response", "new response"] : ["new response"];
        fixture.Emit([..baseline, ..fresh]);
        fixture.Emit([..baseline, ..fresh]);
        Require(fixture.Saved(["before hold", ..fresh]), "The first new append was dropped or duplicated.");
        return $"Hold cleared on first eligible frame; zero baseline saves; {fresh.Length}/{fresh.Length} expected new occurrences.";
    }

    private static async Task<string> ReplayRestrictionAsync(QaRecorderFixture fixture, bool withdraw)
    {
        var authorized = fixture.Settings.Load();
        fixture.Emit("anchor one", "anchor two");
        fixture.Emit("anchor one", "anchor two", "before restriction");
        var original = fixture.Sessions.CurrentSession!.Id;
        var viewModel = new MainViewModel(fixture.Settings, fixture.Monitor, fixture.Sessions, new FakeStartup(),
            fixture.Recognition, fixture.Recorder, fixture.Store, new ConversationBrowserViewModel(fixture.Store),
            capture: fixture.Capture);
        if (withdraw)
        {
            fixture.Settings.Save(authorized with
                { HasAcceptedConsent = false, JournalConsent = false, RecordingEnabled = false, CaptureConsentWithdrawn = true });
            fixture.Sessions.EndSession();
            await fixture.Recorder.StopAsync();
        }
        else
        {
            viewModel.TogglePauseCommand.Execute(null);
            await WaitForOfflineAsync(() => viewModel.IsPaused && !fixture.Recorder.IsRecording, TimeSpan.FromSeconds(3));
            Require(viewModel.IsPaused, "The Pause control did not acknowledge the restriction.");
        }
        string[] baseline = ["anchor one", "anchor two", "before restriction", "restricted marker"];
        fixture.Emit(baseline);
        Require(fixture.Saved("before restriction"), "While restricted, an unexpected callback persisted a row.");
        if (withdraw)
        {
            fixture.Settings.Save(authorized);
            fixture.Sessions.StartSession();
        }
        else
        {
            viewModel.TogglePauseCommand.Execute(null);
            Require(!fixture.Settings.Load().IsPaused, "The Resume control did not release Pause.");
        }
        await fixture.Recorder.StartAsync();
        fixture.Emit(baseline);
        fixture.Emit([..baseline, "authorized after"]);
        Require(fixture.Saved("before restriction", "authorized after"),
            "Actual persisted rows: " + string.Join(" | ", fixture.Store.GetAll().Select(row => row.Message)));
        Require((fixture.Sessions.CurrentSession!.Id != original) == withdraw, "Recording used the wrong game session.");
        return "Only the authorized before/after messages were saved and the expected session boundary was respected.";
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }

    private sealed class QaRecorderFixture : IAsyncDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("tfm-qa-replay-");
        private readonly SqliteDatabase _database;
        internal SqliteJournalStore Store { get; }
        internal SqliteSettingsStore Settings { get; }
        internal GameSessionService Sessions { get; }
        internal JournalRecognitionFake Recognition { get; } = new();
        internal ResumeFixtureCapture Capture { get; } = new();
        internal JournalMonitor Monitor { get; } = new();
        internal JournalRecorder Recorder { get; }
        internal DateTimeOffset At { get; private set; } = DateTimeOffset.UnixEpoch;

        internal QaRecorderFixture()
        {
            _database = new SqliteDatabase(Path.Combine(_directory.FullName, "fictional.db"));
            Store = new SqliteJournalStore(_database);
            Settings = new SqliteSettingsStore(_database);
            Settings.Save(AuthorizedSettings());
            Sessions = new GameSessionService(new SqliteGameSessionStore(_database));
            Sessions.StartSession();
            Recorder = new JournalRecorder(Settings, Monitor, Sessions, Capture, Recognition, Store);
        }

        internal void Emit(params string[] rows) => Emit(rows, positioned: true);

        internal void Emit(string[] rows, bool positioned = true, long? captureTick = null)
        {
            At = At.AddSeconds(1);
            var positions = positioned ? Enumerable.Range(0, rows.Length).ToDictionary(index => index,
                index => new ChatRowPosition(20 + index * 20, 14, 450, 230)) : null;
            Recognition.Emit(string.Join('\n', rows.Select(row => "[Room] [Fiction] " + row)), At,
                captureStartTick: captureTick ?? Stopwatch.GetTimestamp(),
                roomRows: new RoomRowEvidence(new HashSet<int>(), new HashSet<int>(), Positions: positions));
        }

        internal bool Saved(params string[] messages) => Store.GetAll().Select(row => row.Message).SequenceEqual(messages);

        public async ValueTask DisposeAsync()
        {
            await Recorder.StopAsync();
            _database.Dispose();
            SqliteConnection.ClearAllPools();
            _directory.Delete(recursive: true);
        }
    }
}
