using Microsoft.Data.Sqlite;
using TFMChatLogger.Core;

namespace TFMChatLogger.Infrastructure;

public sealed partial class SqliteJournalStore
{
    private const int RecoverySessionLimit = 256;

    private void InitializeRoomRecovery()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        var version = (long)command.ExecuteScalar()!;
        if (version == JournalSchema.CurrentVersion) return;
        if (version != 3) throw new InvalidOperationException("Unsupported recovery journal format.");
        command.CommandText = """
            ALTER TABLE JournalMessages ADD COLUMN RecoveryAfterId INTEGER;
            ALTER TABLE JournalMessages ADD COLUMN RecoveryOrdinal INTEGER;
            ALTER TABLE JournalMessages ADD COLUMN RecoveryAnchorAt TEXT;
            ALTER TABLE JournalMessages ADD COLUMN RecoveryEstimate TEXT;
            ALTER TABLE JournalMessages ADD COLUMN RecoveredAt TEXT;
            CREATE UNIQUE INDEX IX_JournalMessages_RecoveryGap
                ON JournalMessages(SessionId, RecoveryAfterId, RecoveryOrdinal) WHERE RecoveryAfterId IS NOT NULL;
            PRAGMA user_version=4;
            """;
        command.ExecuteNonQuery();
        AdvanceRoomRecoveryBoundary(connection, transaction);
        transaction.Commit();
    }

    private static void AdvanceRoomRecoveryBoundary(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO ApplicationSettings(Key,Value)
            VALUES('recovery-deleted-through',COALESCE((SELECT seq FROM sqlite_sequence WHERE name='JournalMessages'),0))
            ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value
            """;
        command.ExecuteNonQuery();
    }

    private string MessageOrderSql(string alias, bool descending)
    {
        var direction = descending ? " DESC" : "";
        if (!_recoveryEnabled) return $"julianday({alias}ObservedAt){direction},{alias}Id{direction}";
        return $"julianday(COALESCE({alias}RecoveryAnchorAt,{alias}ObservedAt)){direction}," +
            $"COALESCE({alias}RecoveryAfterId,{alias}Id){direction},COALESCE({alias}RecoveryOrdinal,0){direction},{alias}Id{direction}";
    }

    public RoomRecoveryWindow? LoadRoomRecoveryWindow(long sessionId)
    {
        if (!_recoveryEnabled) return null;
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT CAST(Value AS INTEGER) FROM ApplicationSettings WHERE Key='recovery-deleted-through'";
        var boundary = (long)command.ExecuteScalar()!;
        command.CommandText = "SELECT * FROM JournalMessages WHERE SessionId=$session AND RecoveredAt IS NULL ORDER BY Id LIMIT $limit";
        command.Parameters.AddWithValue("$session", sessionId);
        command.Parameters.AddWithValue("$limit", RecoverySessionLimit + 1);
        var rows = Read(command);
        return rows.Count <= RecoverySessionLimit ? new(boundary, rows) : null;
    }

    public int SaveRoomRecoveryGap(RoomRecoveryGap gap, long deletedThrough, Func<bool> captureStillAllowed)
    {
        var (older, newer, rows, snapshotAt) = gap;
        if (!_recoveryEnabled || older.Id <= deletedThrough || newer.Id <= older.Id || newer.SessionId != older.SessionId ||
            older.Channel != ChatChannel.Room || newer.Channel != ChatChannel.Room || newer.ObservedAt < older.ObservedAt ||
            rows.Count is < 1 or > 78 || rows.Any(row => row.Channel != ChatChannel.Room || row.Status != ParsingStatus.Parsed ||
            row.Direction is not null || row.Recipient is not null || row.Visual is null || row.HasUnverifiedContinuation ||
            string.IsNullOrWhiteSpace(row.Username) || string.IsNullOrWhiteSpace(row.Message)) || !captureStillAllowed()) return 0;

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$session", older.SessionId);
        command.Parameters.AddWithValue("$older", older.Id);
        command.Parameters.AddWithValue("$newer", newer.Id);
        command.CommandText = """
            SELECT CAST(Value AS INTEGER) FROM ApplicationSettings WHERE Key='recovery-deleted-through'
                AND EXISTS(SELECT 1 FROM GameSessions WHERE Id=$session AND EndedAt IS NULL)
                AND (SELECT COUNT(*) FROM ApplicationSettings WHERE Key IN
                     ('consent','journal-consent','recording-enabled','record-room') AND upper(Value)='TRUE')=4
                AND NOT EXISTS(SELECT 1 FROM ApplicationSettings WHERE Key='paused' AND upper(Value)='TRUE')
                AND NOT EXISTS(SELECT 1 FROM ApplicationSettings WHERE Key='capture-consent-withdrawn' AND upper(Value)='TRUE')
                AND NOT EXISTS(SELECT 1 FROM JournalMessages WHERE SessionId=$session AND RecoveryAfterId=$older)
            """;
        if (command.ExecuteScalar() is not long current || current != deletedThrough) return 0;
        command.CommandText = """
            SELECT * FROM JournalMessages WHERE SessionId=$session AND RecoveredAt IS NULL
                AND Id BETWEEN $older AND $newer ORDER BY Id LIMIT 3
            """;
        if (Read(command) is not [var first, var second] || first != older || second != newer) return 0;

        var now = DateTimeOffset.UtcNow;
        command.CommandText = "SELECT Value FROM ApplicationSettings WHERE Key='retention-days'";
        if (int.TryParse(command.ExecuteScalar() as string, out var days) && days > 0 &&
            (now - older.ObservedAt).TotalDays >= days) return 0;

        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM JournalMessages
                WHERE SessionId=$session AND Channel=4 AND Sender=$sender
                  AND COALESCE(OriginalRecognizedText,Message)=$body)
            """;
        var sender = command.Parameters.Add("$sender", SqliteType.Text);
        var body = command.Parameters.Add("$body", SqliteType.Text);
        foreach (var row in rows)
        {
            sender.Value = row.Username!;
            body.Value = row.Message;
            if ((long)command.ExecuteScalar()! != 0) return 0;
        }

        command.CommandText = """
            INSERT INTO JournalMessages(SessionId,Sender,Message,ObservedAt,Channel,RecognitionStatus,
                EvidenceKey,OriginalRecognizedText,RecoveryAfterId,RecoveryOrdinal,RecoveryAnchorAt,RecoveryEstimate,RecoveredAt)
            VALUES ($session,$sender,$body,$snapshot,4,0,$evidence,$body,$older,$ordinal,$anchor,$estimate,$recovered)
            """;
        command.Parameters.AddWithValue("$snapshot", snapshotAt.ToString("O"));
        command.Parameters.AddWithValue("$recovered", now.ToString("O"));
        command.Parameters.AddWithValue("$anchor", older.ObservedAt.ToString("O"));
        var evidence = command.Parameters.Add("$evidence", SqliteType.Text);
        var ordinal = command.Parameters.Add("$ordinal", SqliteType.Integer);
        var estimate = command.Parameters.Add("$estimate", SqliteType.Text);
        var span = newer.ObservedAt - older.ObservedAt;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            sender.Value = row.Username!;
            body.Value = row.Message;
            evidence.Value = $"recovery:{older.Id}:{newer.Id}:{index + 1}";
            ordinal.Value = index + 1;
            estimate.Value = span > TimeSpan.Zero && span <= TimeSpan.FromSeconds(30)
                ? older.ObservedAt.AddTicks(span.Ticks * (index + 1) / (rows.Count + 1)).ToString("O")
                : DBNull.Value;
            command.ExecuteNonQuery();
        }
        if (!captureStillAllowed()) return 0;
        transaction.Commit();
        return rows.Count;
    }
}
