using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static async Task LiveViewportRecoveryAsync()
    {
        string Player(string body) => "[Room] [Fiction] " + body;
        const string cheese = "Thanks to Fiction, we gathered 9 cheese!";
        const string shaman = "North is now your shaman, follow them!";
        const string entered = "You just entered room [#fixture]. Type /room RoomName to";
        const string wrapped = "create or join an existing room.";
        (int Y, string Text)[][] normal =
        [
            [(50, Player("north gate")), (70, Player("old anchor"))],
            [(30, Player("north gate")), (50, Player("old anchor")), (70, Player("first arrival"))],
            [(10, Player("north gate")), (50, Player("first arrival")), (70, Player("second arrival"))],
            [(10, Player("first arrival")), (30, Player("second arrival")), (70, Player("second arrival"))]
        ];
        (int Y, string Text)[][] room =
        [
            [(50, cheese), (70, shaman), (110, Player("previous room"))],
            [(10, cheese), (30, shaman), (70, entered), (90, wrapped), (110, Player("new room arrival"))],
            [(70, entered), (90, wrapped), (110, Player("new room arrival")), (130, Player("next arrival"))]
        ];
        var legacy = await Replay("legacy-snapshot", normal, positioned: false);
        var current = await Replay("incoming-chat", normal);
        var switched = await Replay("room-transition", room);
        Check(legacy.State == JournalRunState.Recording && legacy.Saved.Contains("second arrival"),
            "the legacy snapshot path continues without the viewport hold");
        Check(current.State == JournalRunState.Recording &&
            current.Saved.SequenceEqual(["first arrival", "second arrival", "second arrival"]),
            "a missed OCR row cannot latch a history hold or drop a deliberate repeat");
        Check(switched.State == JournalRunState.Recording &&
            switched.Saved.SequenceEqual(["new room arrival", "next arrival"]),
            "positioned system rows bridge a room transition without storing notices or older chat");

        var quietRoom = await Replay("quiet-room-first-arrival",
        [
            [(50, entered), (70, wrapped)],
            [(30, entered), (50, wrapped), (70, Player("first in quiet room"))]
        ]);
        Check(quietRoom.State == JournalRunState.Recording && quietRoom.Saved.SequenceEqual(["first in quiet room"]),
            "an existing room-entry notice can anchor the first arrival in a quiet room");

        var recovered = await Replay("recover-from-uncertain-read",
        [
            [(50, Player("anchor one")), (70, Player("anchor two")), (90, Player("anchor three"))],
            [(70, Player("ambiguous first")), (90, Player("ambiguous second"))],
            [(30, Player("anchor one")), (50, Player("anchor two")), (70, Player("anchor three")), (90, Player("new tail"))]
        ]);
        Check(recovered.State == JournalRunState.Recording && recovered.Saved.SequenceEqual(["new tail"]),
            "multiple aligned anchors can end an inconclusive hold without backfilling its observed rows");

        var history = await Replay("reverse-scroll-stays-held",
        [
            [(50, Player("anchor one")), (70, Player("anchor two")), (90, Player("anchor three"))],
            [(50, Player("older history")), (70, Player("anchor one")), (90, Player("anchor two"))],
            [(30, Player("anchor one")), (50, Player("anchor two")), (70, Player("anchor three")), (90, Player("ambiguous tail"))]
        ]);
        Check(history.State == JournalRunState.HistorySuspended && history.Saved.Length == 0,
            "a forward-looking snapshot after confirmed reverse scrolling cannot bypass the history hold");

        var movedCrop = await Replay("crop-depth-change",
        [
            [(40, Player("anchor one")), (60, Player("anchor two"))],
            [(60, Player("anchor one")), (80, Player("anchor two")), (100, Player("after crop change"))]
        ], heights: [200, 240]);
        Check(movedCrop.State == JournalRunState.Recording && movedCrop.Saved.SequenceEqual(["after crop change"]),
            "alignment uses the composer-side edge when the crop starts at a different height");

        var physicalTail = await Replay("previously-unparsed-tail",
        [
            [(40, Player("anchor one")), (60, Player("anchor two")), (80, "Unrecognized fixture text")],
            [(20, Player("anchor one")), (40, Player("anchor two")), (60, Player("new read of old text")),
             (80, Player("after old text")), (100, "> [PrivateFixture] [Fiction] do not store")]
        ]);
        Check(physicalTail.Saved.SequenceEqual(["after old text"]),
            "previously visible pixels and disabled private chat cannot be saved as new messages");

        var footer = await Replay("compact-interface-footer",
        [
            [(40, Player("anchor one")), (60, Player("anchor two")), (148, "Options: open"), (174, "-")],
            [(40, Player("anchor one")), (60, Player("anchor two")), (80, Player("after footer")),
             (148, "Options: open"), (174, "-")],
            [(20, Player("historical line")), (60, Player("anchor one")), (80, Player("anchor two")),
             (148, "Options: open"), (174, "-")],
            [(40, Player("anchor one")), (60, Player("anchor two")), (80, Player("after footer")),
             (148, "Options: open"), (174, "-")],
            [(40, Player("anchor one")), (60, Player("anchor two")), (80, Player("after footer")),
             (100, Player("after footer")), (148, "Options: open"), (174, "-")]
        ]);
        Check(footer.State == JournalRunState.Recording && footer.Saved.SequenceEqual(["after footer", "after footer"]),
            "detached labels and punctuation cannot block live appends, relax history protection, or erase repeats");

        var unreadableStartup = await Replay("unpositioned-first-read",
        [
            [(-1, Player("unpositioned"))],
            [(50, Player("anchor one")), (70, Player("anchor two"))],
            [(30, Player("anchor one")), (50, Player("anchor two")), (70, Player("after baseline"))]
        ]);
        Check(unreadableStartup.State == JournalRunState.Recording && unreadableStartup.Saved.SequenceEqual(["after baseline"]),
            "an unpositioned first read cannot require manual confirmation before a valid baseline");

        static async Task<(JournalRunState State, string[] Saved)> Replay(string scenario,
            (int Y, string Text)[][] frames, bool positioned = true, int[]? heights = null)
        {
            var folder = Directory.CreateTempSubdirectory("tfm-live-viewport-");
            try
            {
                using var db = new SqliteDatabase(Path.Combine(folder.FullName, "fixture.db"));
                var store = new SqliteJournalStore(db);
                var sessions = new GameSessionService(new SqliteGameSessionStore(db));
                sessions.StartSession();
                var recognition = new JournalRecognitionFake();
                var settings = new FakeSettings { Value = AuthorizedSettings() };
                var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions,
                    new PositionedCapture(positioned), recognition, store);
                await recorder.StartAsync();
                try
                {
                    for (int index = 0; index < frames.Length; index++)
                    {
                        var rows = frames[index];
                        var positions = rows.Select((row, order) => (row, order)).Where(pair => pair.row.Y >= 0).ToDictionary(
                            pair => pair.order, pair => new ChatRowPosition(pair.row.Y, 14, 450, heights?[index] ?? 200));
                        recognition.Emit(string.Join('\n', rows.Select(row => row.Text)), DateTimeOffset.UnixEpoch.AddSeconds(index),
                            roomRows: new RoomRowEvidence(new HashSet<int>(), new HashSet<int>(), Positions: positions,
                                ChatTextPositions: positions.Where(pair => rows[pair.Key].Text.Any(char.IsLetterOrDigit))
                                    .Select(pair => pair.Value).ToArray()));
                        var d = recorder.Diagnostics;
                        Console.WriteLine($"{scenario} frame {index + 1}: state={recorder.State} OCR={d.SuccessfulOcrCount} " +
                            $"parsed={d.ParsedMessageCount} rejected={d.RejectedMessageCount} duplicates={d.DuplicateCount} " +
                            $"saved={d.SavedMessageCount} error={d.LastRecordingError ?? "none"} " +
                            $"last-rejection={d.LastRejectionReason ?? "none"}");
                    }
                    return (recorder.State, store.GetAll().Select(row => row.Message).ToArray());
                }
                finally { await recorder.StopAsync(); }
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                folder.Delete(recursive: true);
            }
        }
    }
}
