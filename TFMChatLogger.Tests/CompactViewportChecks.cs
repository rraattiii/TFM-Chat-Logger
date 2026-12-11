using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private sealed record CompactFixture(Size Client, float TextScale);
    private sealed record CompactSubmission(string Body, int Occurrence, string Result);
    private sealed record CompactResult(string Client, float TextScale, bool FooterInBaseline, bool FooterEligibleForBoundary,
        IReadOnlyList<CompactSubmission> Submissions, IReadOnlyList<string> Stored);

    private static async Task VerifyCompactNativeViewportsAsync(string ocrFolder, string output)
    {
        CompactFixture[] configurations =
        [
            new(new(1000, 590), 1),
            new(new(1280, 720), 1),
            new(new(1250, 738), 1.25f),
            new(new(1500, 885), 1.5f)
        ];
        var results = new List<CompactResult>();
        foreach (var configuration in configurations)
            results.Add(await ReplayCompactRoomAsync(configuration, ocrFolder));

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        Check(results[0].FooterInBaseline && !results[0].FooterEligibleForBoundary,
            "The native 1000×590 frame still contains the OCR footer and excludes it from the occupied chat");
        foreach (var result in results)
        {
            var counts = string.Join(", ", result.Submissions.GroupBy(item => item.Result)
                .Select(group => $"{group.Key}={group.Count()}"));
            Console.WriteLine($"{result.Client}, {result.TextScale:P0} text scale: {counts}");
            Check(result.Submissions.All(item => item.Result is not ("Tracking failure" or "Persistence failure")),
                $"{result.Client} records every eligible new row");
            Check(result.Stored.All(message => !message.Contains("PRIVATE_ONLY", StringComparison.OrdinalIgnoreCase) &&
                !message.Contains("DRAFT", StringComparison.OrdinalIgnoreCase) &&
                !message.Contains("Anchor", StringComparison.OrdinalIgnoreCase)),
                $"{result.Client} excludes private text, drafts and the original baseline");
        }
        Check(results[0].Stored.Count(message => message == "COPPER same again") == 2,
            "The compact footer does not block either identical submission");
        Check(results[1].Submissions.All(item => item.Result == "Saved"), "The standard native-style control stores all four submissions");
    }

    private static async Task<CompactResult> ReplayCompactRoomAsync(CompactFixture fixture, string ocrFolder)
    {
        string[] lines = ["Anchor first", "Anchor second", "ORBIT hello", "COPPER same again", "COPPER same again", "MAPLE end"];
        var observed = new List<CompactSubmission>();
        var folder = Directory.CreateTempSubdirectory("tfm-compact-viewport-");
        var sawFooter = false;
        var footerEligibleForBoundary = false;
        try
        {
            using var database = new SqliteDatabase(Path.Combine(folder.FullName, "fixture.db"));
            var journal = new SqliteJournalStore(database);
            var writer = new CompactFixtureWriter(journal);
            var session = new GameSessionService(new SqliteGameSessionStore(database));
            session.StartSession();
            var recognition = new JournalRecognitionFake();
            var recorder = new JournalRecorder(new FakeSettings { Value = AuthorizedSettings() with { RecordPrivate = false } },
                new JournalMonitor(), session, new PositionedCapture(), recognition, writer);
            await recorder.StartAsync();
            try
            {
                for (var i = 1; i < lines.Length; i++)
                {
                    using var client = PaintRoomBatch(lines.Take(i + 1), fixture.Client, textScale: fixture.TextScale);
                    var bounds = ChatPanelLocator.Find(client) ?? throw new InvalidOperationException("Native-style chat region missing.");
                    if (bounds.Contains(OfflineChatWindow.DraftPoint(client.Size)))
                        throw new InvalidOperationException("The verified crop reached the planted composer marker.");
                    using var crop = client.Clone(bounds, PixelFormat.Format32bppRgb);
                    var tsv = await ReadBenchmarkTsvAsync(Png(crop), ocrFolder, 6);
                    var reading = RoomOcrLayout.Read(tsv, crop, CancellationToken.None);
                    var at = DateTimeOffset.UnixEpoch.AddSeconds(i);
                    var parsed = new ChatMessageParser().Parse(reading.Text, at, false, reading.RoomRows);
                    if (i == 1)
                    {
                        var rawLines = reading.Text.Split('\n');
                        var footer = Array.FindLastIndex(rawLines, line => line.Trim() == "-");
                        if (footer >= 0 && reading.RoomRows.Positions?.GetValueOrDefault(footer) is { } position)
                        {
                            sawFooter = true;
                            footerEligibleForBoundary = reading.RoomRows.ChatTextPositions?.Contains(position) == true;
                        }
                    }
                    writer.Attempts.Clear();
                    recognition.Emit(reading.Text, at, roomRows: reading.RoomRows);
                    if (i == 1) continue;

                    var marker = lines[i].Split(' ', 2)[0];
                    var occurrence = lines.Take(i + 1).Count(line => line == lines[i]);
                    var rawCount = RawTsvTranscript(tsv).Split('\n').Count(row => HasMarker(row, marker));
                    var roomCount = parsed.Messages.Count(row => row.Channel == ChatChannel.Room && StartsWithMarker(row.Message, marker));
                    var writtenThisFrame = journal.GetAll().Any(row => row.ObservedAt == at && StartsWithMarker(row.Message, marker));
                    var attempted = writer.Attempts.Any(row => StartsWithMarker(row.Message, marker));
                    var result = writtenThisFrame ? "Saved" :
                        rawCount < occurrence ? "OCR omission" :
                        roomCount < occurrence ? "Parsing or channel rejection" :
                        attempted || recorder.State == JournalRunState.StorageFailure ? "Persistence failure" : "Tracking failure";
                    observed.Add(new(lines[i], occurrence, result));
                }
                var stored = journal.GetAll().Select(row => row.Message).ToArray();
                Check(stored.Length == recorder.Diagnostics.SavedMessageCount &&
                    stored.Length == observed.Count(item => item.Result == "Saved"),
                    $"{fixture.Client} SQLite readback agrees with the recorder save counter");
                return new($"{fixture.Client.Width}×{fixture.Client.Height}", fixture.TextScale, sawFooter, footerEligibleForBoundary,
                    observed, stored);
            }
            finally { await recorder.StopAsync(); }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    private sealed class CompactFixtureWriter(IJournalStore store) : IJournalStore
    {
        internal List<JournalMessage> Attempts { get; } = [];
        public JournalInsertResult AddWithOutcome(JournalMessage message)
        {
            Attempts.Add(message);
            return store.AddWithOutcome(message);
        }
        public long AddIfNew(JournalMessage message) => AddWithOutcome(message).Id;
        public IReadOnlyList<JournalMessage> GetAll() => store.GetAll();
        public IReadOnlyList<JournalMessage> GetRecentForSession(long sessionId, int limit) => store.GetRecentForSession(sessionId, limit);
        public void AssociateRecipient(long id, string recipient) => store.AssociateRecipient(id, recipient);
        public int DeleteBefore(DateTimeOffset cutoff) => store.DeleteBefore(cutoff);
        public int DeleteAll() => store.DeleteAll();
        public bool NeedsFreshCaptureBaseline() => store.NeedsFreshCaptureBaseline();
    }
}
