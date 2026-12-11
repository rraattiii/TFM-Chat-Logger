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
            .Append(BurstCase(100, dropout: false)).Concat(BoundaryCases());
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
        await VerifyHistoryResumeRecoveryAsync();

        void AddAnchor(string body, DateTimeOffset time) =>
            storage.AddIfNew(new JournalMessage(0, active.Id, "Fiction", null, body, time, ChatChannel.Room, null,
                ParsingStatus.Parsed, null, RecipientSource.Unknown, body));
    }

    private static async Task VerifyHistoryResumeRecoveryAsync()
    {
        using var folder = new RecoveryFixtureDirectory();
        using var db = new SqliteDatabase(folder.File("history.db"));
        var settings = new SqliteSettingsStore(db);
        var authorized = AuthorizedSettings();
        settings.Save(authorized);
        var journal = new SqliteJournalStore(db, enableRoomRecovery: true);
        var sessions = new GameSessionService(new SqliteGameSessionStore(db));
        sessions.StartSession();
        var recognition = new JournalRecognitionFake();
        var capture = new ResumeFixtureCapture();
        var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, capture,
            recognition, journal, roomRecoveryStore: journal);
        int timeMs = 0;
        await recorder.StartAsync();
        try
        {
            RecoveryLine a = new("Fiction", "initial A"), b = new("North", "initial B"),
                left = new("Fiction", "saved left"), gap = new("Mira", "OCR dropout"),
                right = new("North", "saved right"), anchor = new("Fiction", "last trusted"),
                repeat = new("North", "legitimate repeat"), incoming = new("Mira", "rapid neighbour"),
                hidden = new("Mira", "private fixture", Private: true);
            RecoveryLine[] trusted = [a, b, left, gap, right, anchor];
            Emit([a, b]);
            Emit([a, b, left, gap, right], [3]);
            Emit(trusted);
            Check(Saved(left, right, anchor), "the first eligible crop leaves a pending Room OCR gap");

            RecoveryLine[] live = [..trusted, repeat, repeat, hidden, incoming];
            Emit(live, [0, 1, 2, 3, 4, 5]); // The new tail has no OCR overlap on this read.
            Check(recorder.NeedsLatestChat && recorder.Diagnostics.HistoryHoldKind == "Uncertain" &&
                Saved(left, right, anchor), "OCR dropout creates a false hold without overwriting the trusted view");
            recorder.ConfirmLatestChat();
            Emit(live, captureTick: 1);
            Check(recorder.IsResumingLatestChat && Saved(left, right, anchor),
                "an earlier capture cannot satisfy manual Resume or corroborate a pending gap");
            Emit(live, [0, 1, 2, 3, 4, 5]);
            Check(recorder.IsResumingLatestChat && Saved(left, right, anchor),
                "a readable but disjoint post-click frame cannot overwrite the last live viewport");
            capture.Available = false;
            Emit(live);
            await WaitForOfflineAsync(() => !recognition.IsRecording && recorder.State == JournalRunState.WaitingForGame,
                TimeSpan.FromSeconds(5));
            Check(recorder.IsResumingLatestChat && Saved(left, right, anchor),
                "foreground focus loss keeps Resume queued without accepting an ineligible crop");
            capture.Available = true;
            await recorder.StartAsync();
            Emit(live);
            Check(!recorder.NeedsLatestChat && !recorder.IsResumingLatestChat &&
                Saved(left, gap, right, anchor, repeat, repeat, incoming),
                "connected Resume saves the authorized burst, both repeats and the earlier gap in order");
            Check(journal.GetAll().Single(row => row.Message == gap.Body).Recovery is not null,
                "a pending recovery survives a transient hold and uses distinct corroborating images");

            RecoveryLine historical = new("Mira", "older archive");
            Emit([historical, ..live]);
            Check(recorder.Diagnostics.HistoryHoldKind == "ReverseScroll", "matching old rows moving down prove genuine scrolling");
            recorder.ConfirmLatestChat();
            Emit([historical, ..live], [5]);
            Check(recorder.NeedsLatestChat && recorder.IsResumingLatestChat &&
                Saved(left, gap, right, anchor, repeat, repeat, incoming), "Resume cannot make a still-scrolled frame live");
            RecoveryLine browsing = new("Fiction", "from during browsing"), later = new("North", "after returning live");
            RecoveryLine[] returned = [..live, browsing];
            Emit(returned);
            Check(!recorder.IsResumingLatestChat && !recorder.NeedsLatestChat &&
                Saved(left, gap, right, anchor, repeat, repeat, incoming),
                "a linked return from genuine scrolling establishes a baseline without backfilling");
            Emit([..returned, later]);
            Check(Saved(left, gap, right, anchor, repeat, repeat, incoming, later), "normal recording resumes after real scrolling");

            RecoveryLine paused = new("Mira", "during deliberate pause"), afterPause = new("North", "after pause");
            settings.Save(authorized with { IsPaused = true });
            await recorder.StopAsync();
            settings.Save(authorized);
            await recorder.StartAsync();
            RecoveryLine[] afterPauseBaseline = [..returned, later, paused];
            Emit(afterPauseBaseline);
            Emit([..afterPauseBaseline, afterPause]);
            Check(Saved(left, gap, right, anchor, repeat, repeat, incoming, later, afterPause),
                "a new baseline after deliberate Pause prevents replay even with convincing old anchors");

            RecoveryLine revoked = new("Fiction", "during withdrawn consent"), final = new("North", "after renewal");
            settings.Save(authorized with { HasAcceptedConsent = false, CaptureConsentWithdrawn = true });
            Emit([..afterPauseBaseline, afterPause, revoked]);
            settings.Save(authorized);
            Emit([..afterPauseBaseline, afterPause, revoked]);
            Emit([..afterPauseBaseline, afterPause, revoked, final]);
            Check(Saved(left, gap, right, anchor, repeat, repeat, incoming, later, afterPause, final),
                "withdrawn consent invalidates live continuity and never backfills the unapproved period");

            await recorder.StopAsync();
            await recorder.StartAsync();
            RecoveryLine noticeA = new("", "Cheese result for the round"),
                noticeB = new("", "Shaman announcement for the room"), next = new("Fiction", "after repeated notices");
            Emit([noticeA, noticeB, a, b]);
            Emit([a, b, noticeA, noticeB, next]);
            Check(!recorder.NeedsLatestChat && Saved(left, gap, right, anchor, repeat, repeat, incoming, later, afterPause, final, next),
                "recurring notices do not turn supported forward player motion into a false reverse-scroll hold");
        }
        finally { await recorder.StopAsync(); }

        void Emit(RecoveryLine[] rows, int[]? omitted = null, long? captureTick = null)
        {
            timeMs += 750;
            var diagnostic = Diagnostic(new(timeMs, rows, omitted ?? []));
            var text = string.Join('\n', diagnostic.Text.Split('\n').Select(line =>
                line.StartsWith("[] ", StringComparison.Ordinal) ? line[3..] : line));
            recognition.Emit(diagnostic with
            {
                Text = text,
                CaptureStartTick = captureTick ?? System.Diagnostics.Stopwatch.GetTimestamp()
            });
        }
        bool Saved(params RecoveryLine[] expected) => journal.GetAll().Select(row => row.Message)
            .SequenceEqual(expected.Select(row => row.Body));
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
