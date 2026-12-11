using Microsoft.Data.Sqlite;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static async Task VerifyRoomRecoveryGameplayAsync()
    {
        var cases = new[] { 100, 250, 500, 1000 }.Select(interval => BurstCase(interval, dropout: true))
            .Append(BurstCase(100, dropout: false)).Concat(BoundaryCases()).Append(RecoveryAcrossPause());
        foreach (var spec in cases)
        {
            using var folder = new RecoveryFixtureDirectory();
            using var database = new SqliteDatabase(folder.File("fixture.db"));
            var settings = new SqliteSettingsStore(database);
            settings.Save(AuthorizedSettings());
            var store = new SqliteJournalStore(database, enableRoomRecovery: true);
            var sessions = new GameSessionService(new SqliteGameSessionStore(database));
            sessions.StartSession(DateTimeOffset.UnixEpoch);
            var recognition = new JournalRecognitionFake();
            var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, new PositionedCapture(),
                recognition, store, roomRecoveryStore: store);
            await recorder.StartAsync();
            foreach (var frame in spec.Frames)
            {
                if (frame.DeleteBody is { } body) store.DeleteMessage(store.GetAll().Single(row => row.Message == body).Id);
                settings.Save(settings.Load() with { IsPaused = frame.Paused });
                recognition.Emit(Diagnostic(frame));
                // Real unchanged-crop checks do not count as OCR or break corroboration.
                if (!frame.Paused)
                    recognition.Emit(new("", TimeSpan.Zero, null, null, DateTimeOffset.UnixEpoch.AddMilliseconds(frame.TimeMs + 1),
                        CapturePerformed: true, CaptureOutcome: ChatCaptureOutcome.Unchanged));
            }
            await recorder.StopAsync();
            var rows = store.Search(new JournalSearch(Channel: ChatChannel.Room)).Messages;
            var recovered = rows.Count(row => row.Recovery is not null);
            var before = await ReplayRecoveryAsync(spec, enabled: false);
            var expectedCount = before.Matched + spec.Recoverable;
            Console.WriteLine($"{spec.Name}: {before.Matched}/{spec.Expected.Length} → {rows.Count}/{spec.Expected.Length}, {recovered} recovered");
            Check(recovered == spec.Recoverable && recorder.Diagnostics.RecoveredMessageCount == recovered &&
                !recorder.Diagnostics.RecoveryStorageFailed && rows.Count == expectedCount && rows.Count == store.GetAll().Count,
                spec.Name + " matches expected recovery and allowed journal count");
            var known = spec.Expected.ToList();
            foreach (var row in rows)
            {
                var index = known.FindIndex(line => line.Sender == row.Sender && line.Body == row.Message);
                Check(index >= 0, spec.Name + " has no unexpected or repeated journal entry");
                known.RemoveRange(0, index + 1);
            }
            if (recovered > 0)
            {
                var reopened = new SqliteJournalStore(database, enableRoomRecovery: true);
                Check(reopened.GetAll().SequenceEqual(rows), "recovery sequence and timestamps survive reopening");
                Check(rows.Where(row => row.Recovery is not null).All(row => row.Recovery!.RecoveredAt > row.ObservedAt),
                    "recovery time and OCR observation are stored separately");
            }
        }

        using var directory = new RecoveryFixtureDirectory();
        using var db = new SqliteDatabase(directory.File("storage.db"));
        var persisted = new SqliteSettingsStore(db);
        var authorized = AuthorizedSettings();
        persisted.Save(authorized);
        var storage = new SqliteJournalStore(db, enableRoomRecovery: true);
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        var active = new GameSessionService(new SqliteGameSessionStore(db)).StartSession(at);
        AddAnchor("before", at);
        AddAnchor("after", at.AddSeconds(6));
        var anchors = storage.GetAll();
        var line = new ParsedChatMessage("Fiction", "recovered fixture", at.AddSeconds(9), ChatChannel.Room,
            null, ParsingStatus.Parsed, Visual: new(28, 14, 450, 1));
        var gap = new RoomRecoveryGap(anchors[0], anchors[1], [line], line.ObservedAt);
        var boundary = storage.LoadRoomRecoveryWindow(active.Id)!.DeletedThrough;
        persisted.Save(authorized with { RecordRoom = false });
        Check(storage.SaveRoomRecoveryGap(gap, boundary, () => true) == 0, "Room preference blocks recovery storage");
        persisted.Save(authorized with { HasAcceptedConsent = false });
        Check(storage.SaveRoomRecoveryGap(gap, boundary, () => true) == 0, "withdrawn consent blocks recovery storage");
        persisted.Save(authorized with { JournalConsent = false });
        Check(storage.SaveRoomRecoveryGap(gap, boundary, () => true) == 0, "withdrawn journal consent blocks recovery storage");
        persisted.Save(authorized with { IsPaused = true });
        Check(storage.SaveRoomRecoveryGap(gap, boundary, () => true) == 0, "Pause blocks recovery storage");
        persisted.Save(authorized);
        var reads = 0;
        Check(storage.SaveRoomRecoveryGap(gap, boundary, () => ++reads == 1) == 0 && storage.GetAll().Count == 2,
            "authorization ending before commit rolls back the experimental write");
        Check(storage.SaveRoomRecoveryGap(gap, boundary, () => true) == 1 &&
            storage.SaveRoomRecoveryGap(gap, boundary, () => true) == 0, "replaying a committed gap does not create a second save");
        var result = storage.Search(new(ConversationKey: "room:Fiction", Text: "fixture",
            From: at.AddSeconds(2), ToExclusive: at.AddSeconds(4), Channel: ChatChannel.Room));
        Check(result.Messages is [{ Recovery.EstimatedAt: { } estimated }] && estimated == at.AddSeconds(3),
            "date and conversation search use the estimated time and preserve its indicator");

        foreach (var format in new[] { "TXT", "CSV", "JSON" })
        {
            var file = directory.File("fixture." + format.ToLowerInvariant());
            Check(JournalExportService.Export(storage, "room:Fiction", file, format) == 3,
                format + " includes recovered Room row");
            var exported = System.IO.File.ReadAllText(file);
            Check(exported.IndexOf("before", StringComparison.Ordinal) < exported.IndexOf(line.Message, StringComparison.Ordinal) &&
                exported.IndexOf(line.Message, StringComparison.Ordinal) < exported.IndexOf("after", StringComparison.Ordinal),
                format + " uses chronological placement");
        }
        storage.DeleteMessage(result.Messages[0].Id);
        Check(storage.SaveRoomRecoveryGap(gap, boundary, () => true) == 0 &&
            storage.GetAll().All(row => row.Message != line.Message), "deleting a recovered message prevents reinsertion");

        void AddAnchor(string body, DateTimeOffset time) =>
            storage.AddIfNew(new JournalMessage(0, active.Id, "Fiction", null, body, time, ChatChannel.Room, null,
                ParsingStatus.Parsed, null, RecipientSource.Unknown, body));
    }

    private static RecoveryCase RecoveryAcrossPause()
    {
        RecoveryLine initial = new("Fiction", "initial marker");
        RecoveryLine gate = new("North", "initial gate");
        RecoveryLine left = new("Fiction", "before pause");
        RecoveryLine gap = new("Mira", "during pause");
        RecoveryLine right = new("North", "after pause");
        RecoveryLine tail = new("Fiction", "after resume");
        RecoveryLine end = new("North", "end after resume");
        return new("A gap spanning Pause remains unsaved after Resume",
            [new(0, [initial, gate], []),
             new(750, [initial, gate, left], []),
             new(1500, [initial, gate, left, gap], [], Paused: true),
             new(2250, [initial, gate, left, gap, right], [3]),
             new(3000, [initial, gate, left, gap, right, tail], []),
             new(3750, [initial, gate, left, gap, right, tail, end], [])],
            [left, right, tail, end], 0);
    }

    private sealed class RecoveryFixtureDirectory : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("tfm-room-recovery-");
        internal string File(string name) => Path.Combine(_folder.FullName, name);
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            _folder.Delete(recursive: true);
        }
    }
}
