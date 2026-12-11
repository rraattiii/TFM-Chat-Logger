using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using TFMChatLogger.Core;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    // Runs only in the offline harness. The production recorder never sees the overlay.
    private sealed class RecoveryExperiment(SqliteConnection connection)
    {
        private readonly ChatMessageParser _parser = new();
        private Dictionary<Gap, Observation> _pending = [];
        private HashSet<long> _previousLiveIds = [];
        private long _deletedThrough;
        private readonly HashSet<(Gap Gap, string Reason)> _review = [];

        private readonly record struct Gap(long OlderId, long NewerId);
        private sealed record Observation(string CropHash, ParsedChatMessage[] Rows);
        internal int ReviewCount => _review.Count;
        internal int RecoveredCount { get; private set; }

        internal void Initialize(IReadOnlyList<JournalMessage> existing)
        {
            _previousLiveIds = existing.Select(row => row.Id).ToHashSet();
            _deletedThrough = existing.Select(row => row.Id).DefaultIfEmpty().Max();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS ExperimentalRecovery (
                    SessionId INTEGER NOT NULL, OlderId INTEGER NOT NULL, NewerId INTEGER NOT NULL,
                    Ordinal INTEGER NOT NULL, Sender TEXT, Body TEXT NOT NULL,
                    SnapshotObservedAt TEXT NOT NULL, EstimatedAt TEXT, RecoveredAt TEXT NOT NULL,
                    PRIMARY KEY(SessionId, OlderId, NewerId, Ordinal)
                );
                """;
            command.ExecuteNonQuery();
        }

        internal void Observe(RecognitionDiagnostic diagnostic, AppSettings settings, long sessionId,
            IReadOnlyList<JournalMessage> journal, bool appendedLiveTail)
        {
            var currentIds = journal.Select(row => row.Id).ToHashSet();
            if (!_previousLiveIds.IsSubsetOf(currentIds))
            {
                _deletedThrough = Math.Max(_deletedThrough, _previousLiveIds.Concat(currentIds).DefaultIfEmpty().Max());
                _pending.Clear();
                _review.Clear();
            }
            _previousLiveIds = currentIds;

            var previous = _pending;
            _pending = [];
            if (!appendedLiveTail || !settings.HasAcceptedConsent || !settings.JournalConsent ||
                !settings.RecordingEnabled || settings.IsPaused || !settings.RecordRoom ||
                !diagnostic.CaptureAvailable || !diagnostic.RecognitionPerformed || diagnostic.Error is not null ||
                diagnostic.PreviewPng is not { Length: > 0 } crop || diagnostic.RoomRows is null) return;

            var rows = _parser.Parse(diagnostic.Text, diagnostic.Timestamp, false, diagnostic.RoomRows).Messages
                .Where(row => row.Position is not null).OrderBy(row => row.Position!.Top).ToArray();
            var matchingRows = journal.Where(row => row.SessionId == sessionId).ToArray();
            if (rows.Length is < 3 or > 80 || matchingRows is not [.., { } last] ||
                !Matches(rows[^1], last) || rows.Zip(rows.Skip(1)).Any(pair => pair.First.Position!.Top >= pair.Second.Position!.Top) ||
                rows.Any(row => row.Status == ParsingStatus.SystemNotification)) return;

            var hits = rows.Select(row => matchingRows.Select((entry, index) => (entry, index))
                .Where(item => Matches(row, item.entry)).Take(2).ToArray()).ToArray();
            var anchors = Enumerable.Range(0, rows.Length).Where(index => hits[index].Length == 1 &&
                rows.Count(other => Matches(other, hits[index][0].entry)) == 1).ToArray();
            if (anchors.Zip(anchors.Skip(1)).Any(pair => hits[pair.First][0].index >= hits[pair.Second][0].index)) return;

            var cropHash = Convert.ToHexString(SHA256.HashData(crop));
            foreach (var (left, right) in anchors.Zip(anchors.Skip(1)))
            {
                if (right - left < 2) continue;
                var older = hits[left][0];
                var newer = hits[right][0];
                if (older.entry.Id <= _deletedThrough || newer.entry.Id <= _deletedThrough) continue;
                var gap = new Gap(older.entry.Id, newer.entry.Id);
                var candidates = rows[(left + 1)..right];
                if (!candidates.All(VerifiedRoom)) continue;
                if (matchingRows[(older.index + 1)..newer.index] is { Length: > 0 } existing)
                {
                    if (existing.Length != candidates.Length ||
                        !existing.Zip(candidates).All(pair => Matches(pair.Second, pair.First)))
                        _review.Add((gap, "existing rows between anchors"));
                    continue;
                }
                if (candidates.Any(candidate => matchingRows.Any(entry => Matches(candidate, entry))))
                {
                    _review.Add((gap, "another matching occurrence"));
                    continue;
                }
                if (_review.Any(item => item.Gap == gap)) continue;
                if (previous.TryGetValue(gap, out var first) && first.CropHash != cropHash)
                {
                    if (first.Rows.Length != candidates.Length ||
                        !first.Rows.Zip(candidates).All(pair => SameReading(pair.First, pair.Second)))
                    {
                        _review.Add((gap, "OCR readings disagree"));
                        continue;
                    }
                    if (!Insert(sessionId, gap, candidates, older.entry.ObservedAt, newer.entry.ObservedAt, diagnostic.Timestamp))
                        _review.Add((gap, "recovered gap differs from new OCR"));
                    continue;
                }
                _pending[gap] = new(cropHash, candidates);
            }
        }

        private static bool VerifiedRoom(ParsedChatMessage row) => row is
            { Channel: ChatChannel.Room, Status: ParsingStatus.Parsed, Visual: not null, HasUnverifiedContinuation: false };

        private static bool Matches(ParsedChatMessage row, JournalMessage entry) =>
            VerifiedRoom(row) && entry.Channel == row.Channel && entry.Sender == row.Username &&
            entry.Direction == row.Direction && entry.Recipient == row.Recipient &&
            (entry.OriginalRecognizedText ?? entry.Message) == row.Message;

        private static bool SameReading(ParsedChatMessage a, ParsedChatMessage b) =>
            a.Channel == b.Channel && a.Username == b.Username && a.Message == b.Message &&
            a.Direction == b.Direction && a.Recipient == b.Recipient;

        private bool Insert(long sessionId, Gap gap, ParsedChatMessage[] rows, DateTimeOffset older,
            DateTimeOffset newer, DateTimeOffset observed)
        {
            var span = newer - older;
            var recoveredAt = DateTimeOffset.UtcNow;
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$session", sessionId);
            command.Parameters.AddWithValue("$older", gap.OlderId);
            command.Parameters.AddWithValue("$newer", gap.NewerId);
            command.CommandText = """
                SELECT Sender, Body FROM ExperimentalRecovery
                WHERE SessionId=$session AND OlderId=$older AND NewerId=$newer ORDER BY Ordinal
                """;
            var accepted = new List<(string Sender, string Body)>();
            using (var reader = command.ExecuteReader())
                while (reader.Read()) accepted.Add((reader.GetString(0), reader.GetString(1)));
            if (accepted.Count > 0)
                return accepted.SequenceEqual(rows.Select(row => (row.Username!, row.Message)));

            command.CommandText = """
                INSERT INTO ExperimentalRecovery
                    (SessionId, OlderId, NewerId, Ordinal, Sender, Body, SnapshotObservedAt, EstimatedAt, RecoveredAt)
                VALUES ($session, $older, $newer, $ordinal, $sender, $body, $observed, $estimated, $recovered)
                """;
            command.Parameters.AddWithValue("$observed", observed.ToString("O"));
            command.Parameters.AddWithValue("$recovered", recoveredAt.ToString("O"));
            var ordinal = command.Parameters.Add("$ordinal", SqliteType.Integer);
            var sender = command.Parameters.Add("$sender", SqliteType.Text);
            var body = command.Parameters.Add("$body", SqliteType.Text);
            var estimated = command.Parameters.Add("$estimated", SqliteType.Text);
            var inserted = 0;
            for (var index = 0; index < rows.Length; index++)
            {
                ordinal.Value = index + 1;
                sender.Value = (object?)rows[index].Username ?? DBNull.Value;
                body.Value = rows[index].Message;
                estimated.Value = span > TimeSpan.Zero && span <= TimeSpan.FromSeconds(30)
                    ? older.AddTicks(span.Ticks * (index + 1) / (rows.Length + 1)).ToString("O")
                    : DBNull.Value;
                inserted += command.ExecuteNonQuery();
            }
            transaction.Commit();
            RecoveredCount += inserted;
            return true;
        }
    }
}
