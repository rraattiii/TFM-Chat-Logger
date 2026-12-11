using System.Diagnostics;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static async Task HistoryResumeAsync()
    {
        var folder = Directory.CreateTempSubdirectory("tfm-history-resume-");
        try
        {
            using var database = new SqliteDatabase(Path.Combine(folder.FullName, "fixture.db"));
            var journal = new SqliteJournalStore(database);
            var settings = new FakeSettings { Value = AuthorizedSettings() };
            var monitor = new JournalMonitor();
            var sessions = new GameSessionService(new SqliteGameSessionStore(database));
            sessions.StartSession();
            var capture = new ResumeFixtureCapture();
            var recognition = new JournalRecognitionFake();
            var recorder = new JournalRecorder(settings, monitor, sessions, capture, recognition, journal);
            var vm = new MainViewModel(settings, monitor, sessions, new FakeStartup(), recognition, recorder, journal,
                new ConversationBrowserViewModel(journal), capture: capture);
            var clock = DateTimeOffset.UnixEpoch;
            await recorder.StartAsync();
            try
            {
                Emit([("anchor A", 40), ("anchor B", 60)]);
                Emit([("anchor A", 40), ("anchor B", 60), ("new message", 80)]);
                Check(Saved("new message"), "the focus fixture has already saved a legitimate message");

                Emit([("unrelated archive A", 30), ("unrelated archive B", 50)]);
                Check(recorder.NeedsLatestChat, "a disjoint read holds the last trusted viewport");
                vm.ConfirmLatestChatCommand.Execute(null);
                Check(vm.CompactRecordingStatus == "Resuming..." && !vm.CanConfirmLatestChat &&
                    vm.LatestChatInstruction.Contains("Switch back to Transformice", StringComparison.Ordinal),
                    "Resume shows immediate feedback and the foreground requirement");
                recorder.ConfirmLatestChat();
                Check(recognition.Invalidations == 1, "repeat clicks do not invalidate a queued request again");

                // This pre-click frame would otherwise clear the uncertain hold and save its tail.
                Emit([("anchor A", 20), ("anchor B", 40), ("new message", 60), ("stale tail", 80)], tick: 1);
                Check(recorder.IsResumingLatestChat && Saved("new message"),
                    "an in-flight pre-click result cannot clear the hold or write while Resume is pending");

                capture.Available = false;
                Emit([("lost focus", 30)]);
                await WaitForOfflineAsync(() => !recognition.IsRecording && recorder.State == JournalRunState.WaitingForGame,
                    TimeSpan.FromSeconds(5));
                Check(recorder.IsResumingLatestChat && !recognition.IsRecording,
                    "foreground loss can restart the worker without losing the game session's queued Resume");
                capture.Available = true;
                await recorder.StartAsync();
                Emit([]);
                Emit([]);
                Check(recorder.IsResumingLatestChat && recognition.Invalidations == 2 && Saved("new message"),
                    "an unreadable post-click frame permits one retry without unbounded unchanged-frame OCR");

                Emit([("visible during Resume", 75), ("anchor C", 35), ("anchor D", 55)]);
                Check(!recorder.IsResumingLatestChat && !recorder.NeedsLatestChat && Saved("new message"),
                    "the first readable post-click frame is a baseline, even if TSV block order differs");
                Emit([("new after Resume", 75), ("anchor D", 35), ("unpositioned noise", null), ("visible during Resume", 55)]);
                Check(!recorder.NeedsLatestChat && Saved("new message", "new after Resume"),
                    "the next eligible frame saves its true append despite reordered and unpositioned OCR output");
                Emit([("archive", 15), ("anchor D", 55), ("visible during Resume", 75)]);
                Check(recorder.NeedsLatestChat && Saved("new message", "new after Resume"),
                    "genuine reverse scrolling still holds and writes no historical rows");
                recorder.ConfirmLatestChat();
                Emit([("latest visible after old anchors left", 35)]);
                Check(!recorder.IsResumingLatestChat && !recorder.NeedsLatestChat &&
                    recorder.State == JournalRunState.Recording && Saved("new message", "new after Resume"),
                    "a readable live view without any old anchors completes Resume without saving its baseline rows");
                Emit([("latest visible after old anchors left", 35)]);
                Check(Saved("new message", "new after Resume"), "repeating the new baseline does not import it");
                Emit([("latest visible after old anchors left", 35), ("rapid repeat", 55), ("rapid repeat", 75)]);
                Check(Saved("new message", "new after Resume", "rapid repeat", "rapid repeat"),
                    "recording saves both rapid submissions after the fresh baseline");
                Emit([("older history", 35), ("latest visible after old anchors left", 55), ("rapid repeat", 75)]);
                Check(recorder.NeedsLatestChat && Saved("new message", "new after Resume", "rapid repeat", "rapid repeat"),
                    "fresh-baseline Resume keeps reverse-scroll protection for later browsing");
                recorder.ConfirmLatestChat();
                await recorder.StopAsync();
                Check(!recorder.IsResumingLatestChat, "an explicit stop cancels an outstanding resume authorization");
            }
            finally { await recorder.StopAsync(); }

            bool Saved(params string[] messages) => journal.GetAll().Select(row => row.Message).SequenceEqual(messages);
            void Emit((string Body, int? Top)[] lines, long? tick = null)
            {
                clock = clock.AddSeconds(1);
                var positions = lines.Select((line, index) => (line, index)).Where(item => item.line.Top.HasValue)
                    .ToDictionary(item => item.index, item => new ChatRowPosition(item.line.Top!.Value, 14, 450, 180));
                recognition.Emit(string.Join('\n', lines.Select(line => "[Room] [Fixture] " + line.Body)), clock,
                    captureStartTick: tick ?? Stopwatch.GetTimestamp(),
                    roomRows: new RoomRowEvidence(new HashSet<int>(), new HashSet<int>(), Positions: positions));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    private static async Task ResumeFrameInvalidationAsync()
    {
        var capture = new ResumeFixtureCapture();
        var engine = new FixedResumeOcr();
        var recognition = new ChatRecognitionService(new FakeSettings { Value = AuthorizedSettings() }, capture, engine);
        var firstSkipped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondSkipped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recognition.DiagnosticUpdated += (_, result) =>
        {
            if (result.CaptureOutcome != ChatCaptureOutcome.Unchanged) return;
            if (Volatile.Read(ref engine.Calls) == 1) firstSkipped.TrySetResult();
            if (Volatile.Read(ref engine.Calls) == 2) secondSkipped.TrySetResult();
        };
        var run = recognition.StartJournalAsync(1);
        try
        {
            await firstSkipped.Task.WaitAsync(TimeSpan.FromSeconds(6));
            recognition.InvalidateFrame();
            await secondSkipped.Task.WaitAsync(TimeSpan.FromSeconds(6));
            Check(engine.Calls == 2, "Resume invalidation rereads the identical crop once, then normal skipping resumes");
        }
        finally { await recognition.StopAsync(); await run; }
    }

    private sealed class ResumeFixtureCapture : IAutomaticChatRegionCapture
    {
        internal bool Available { get; set; } = true;
        public bool IsGameAvailable => Available;
        public bool HasViewportEvidence => true;
        public Task<byte[]?> CaptureChatAsync(CancellationToken cancellationToken) => Task.FromResult<byte[]?>([17, 23]);
        public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FixedResumeOcr : IOcrEngine
    {
        internal int Calls;
        public string Status => "Fictional fixture";
        public Task<string> RecognizeAsync(byte[] png, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult("[Room] [Fixture] anchor");
        }
    }
}
