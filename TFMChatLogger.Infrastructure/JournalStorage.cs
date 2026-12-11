using System.Globalization;
using Microsoft.Data.Sqlite;
using TFMChatLogger.Core;

namespace TFMChatLogger.Infrastructure;

internal static class JournalSchema
{
    internal const int CurrentVersion = 4;
    private const int StableVersion = 3;
    public static void Migrate(SqliteConnection connection)
    {
        using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(versionCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (version >= StableVersion) return;
        if (version < 1)
        {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS JournalMessages(
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SessionId INTEGER NOT NULL REFERENCES GameSessions(Id),
                Sender TEXT NULL,
                Recipient TEXT NULL,
                Message TEXT NOT NULL,
                ObservedAt TEXT NOT NULL,
                Channel INTEGER NULL,
                Direction INTEGER NULL,
                RecognitionStatus INTEGER NOT NULL,
                ConversationUsername TEXT NULL,
                RecipientSource INTEGER NOT NULL DEFAULT 0,
                EvidenceKey TEXT NOT NULL,
                UNIQUE(SessionId, EvidenceKey));
            CREATE INDEX IF NOT EXISTS IX_JournalMessages_SessionTime ON JournalMessages(SessionId, ObservedAt);
            CREATE INDEX IF NOT EXISTS IX_JournalMessages_Conversation ON JournalMessages(ConversationUsername, ObservedAt);
            INSERT OR IGNORE INTO JournalMessages(Id, SessionId, Sender, Message, ObservedAt, Channel,
                Direction, RecognitionStatus, RecipientSource, EvidenceKey)
                SELECT Id, SessionId, Username, Message, Timestamp, Channel, Direction, 0, 0,
                    'legacy:' || Id FROM ChatMessages;
            PRAGMA user_version=1;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        }
        if (version < 2)
        {
            using var upgrade = connection.BeginTransaction();
            using var upgradeCommand = connection.CreateCommand();
            upgradeCommand.Transaction = upgrade;
            upgradeCommand.CommandText = """
            ALTER TABLE JournalMessages ADD COLUMN OriginalRecognizedText TEXT NULL;
            ALTER TABLE JournalMessages ADD COLUMN IsBookmarked INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE JournalMessages ADD COLUMN IsCorrected INTEGER NOT NULL DEFAULT 0;
            UPDATE JournalMessages SET OriginalRecognizedText=Message WHERE OriginalRecognizedText IS NULL;
            CREATE TABLE IF NOT EXISTS ConversationFavorites(
                ConversationKey TEXT PRIMARY KEY,
                IsFavorite INTEGER NOT NULL CHECK(IsFavorite IN (0,1)));
            CREATE INDEX IF NOT EXISTS IX_JournalMessages_Bookmarked ON JournalMessages(IsBookmarked);
            PRAGMA user_version=2;
            """;
            upgradeCommand.ExecuteNonQuery();
            upgrade.Commit();
        }
        using var senderUpgrade = connection.BeginTransaction();
        using var senderCommand = connection.CreateCommand();
        senderCommand.Transaction = senderUpgrade;
        senderCommand.CommandText = """
            ALTER TABLE JournalMessages ADD COLUMN CorrectedSender TEXT NULL;
            PRAGMA user_version=3;
            """;
        senderCommand.ExecuteNonQuery();
        senderUpgrade.Commit();
    }
}

public sealed partial class SqliteJournalStore : IJournalBrowserStore, IRoomRecoveryStore
{
    private readonly string _path;
    private readonly Action<byte[]>? _validateBackup;
    private readonly bool _recoveryEnabled;
    public bool RoomRecoveryEnabled => _recoveryEnabled;
    public SqliteJournalStore(SqliteDatabase database, Action<byte[]>? validateBackup = null, bool enableRoomRecovery = false)
    {
        _path = database.Path;
        _validateBackup = validateBackup;
        _recoveryEnabled = enableRoomRecovery;
        if (_recoveryEnabled) InitializeRoomRecovery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path }.ToString());
        connection.Open();
        connection.CreateFunction<string?, string?, bool>("unicode_contains", (haystack, needle) =>
            !string.IsNullOrEmpty(haystack) && !string.IsNullOrEmpty(needle) &&
            haystack.Contains(needle, StringComparison.OrdinalIgnoreCase));
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys=ON; PRAGMA secure_delete=ON; PRAGMA trusted_schema=OFF; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    public long AddIfNew(JournalMessage message) => AddWithOutcome(message).Id;

    public JournalInsertResult AddWithOutcome(JournalMessage message)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO JournalMessages(SessionId,Sender,Recipient,Message,ObservedAt,Channel,Direction,
                RecognitionStatus,ConversationUsername,RecipientSource,EvidenceKey,OriginalRecognizedText,IsBookmarked,IsCorrected,CorrectedSender)
            VALUES($session,$sender,$recipient,$message,$observed,$channel,$direction,$status,$conversation,$source,$evidence,$original,$bookmarked,$corrected,$correctedSender)
            ON CONFLICT(SessionId,EvidenceKey) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$session", message.SessionId);
        command.Parameters.AddWithValue("$sender", (object?)message.Sender ?? DBNull.Value);
        command.Parameters.AddWithValue("$recipient", (object?)message.Recipient ?? DBNull.Value);
        command.Parameters.AddWithValue("$message", message.Message);
        command.Parameters.AddWithValue("$observed", message.ObservedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$channel", message.Channel is { } channel ? (int)channel : DBNull.Value);
        command.Parameters.AddWithValue("$direction", message.Direction is { } direction ? (int)direction : DBNull.Value);
        command.Parameters.AddWithValue("$status", (int)message.RecognitionStatus);
        command.Parameters.AddWithValue("$conversation", (object?)message.ConversationUsername ?? DBNull.Value);
        command.Parameters.AddWithValue("$source", (int)message.RecipientSource);
        command.Parameters.AddWithValue("$evidence", message.EvidenceKey);
        command.Parameters.AddWithValue("$original", (object?)message.OriginalRecognizedText ?? message.Message);
        command.Parameters.AddWithValue("$bookmarked", message.IsBookmarked ? 1 : 0);
        command.Parameters.AddWithValue("$corrected", message.IsCorrected ? 1 : 0);
        command.Parameters.AddWithValue("$correctedSender", (object?)message.CorrectedSender ?? DBNull.Value);
        var inserted=command.ExecuteNonQuery()>0;
        command.CommandText="SELECT Id FROM JournalMessages WHERE SessionId=$session AND EvidenceKey=$evidence";
        var id = (long)command.ExecuteScalar()!;
        transaction.Commit();
        return new(id,inserted);
    }

    public IReadOnlyList<JournalMessage> GetAll()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM JournalMessages ORDER BY {MessageOrderSql("", false)}";
        return Read(command);
    }

    public IReadOnlyList<JournalMessage> GetRecentForSession(long sessionId, int limit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var liveFilter = _recoveryEnabled ? " AND RecoveredAt IS NULL" : "";
        command.CommandText = $"SELECT * FROM (SELECT * FROM JournalMessages WHERE SessionId=$session{liveFilter} ORDER BY Id DESC LIMIT $limit) ORDER BY Id";
        command.Parameters.AddWithValue("$session", sessionId);
        command.Parameters.AddWithValue("$limit", Math.Max(0, limit));
        return Read(command);
    }

    public void AssociateRecipient(long id, string recipient)
    {
        recipient = recipient.Trim();
        if (recipient.Length is < 1 or > 40 || recipient.Any(char.IsControl))
            throw new ArgumentException("Enter a conversation partner name of 1–40 visible characters.", nameof(recipient));
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE JournalMessages SET Recipient=$recipient, ConversationUsername=$recipient, RecipientSource=$manual
            WHERE Id=$id AND Channel=$whisper AND Direction=$outgoing
              AND (Recipient IS NULL OR RecipientSource=$manual)
            """;
        command.Parameters.AddWithValue("$recipient", recipient);
        command.Parameters.AddWithValue("$manual", (int)RecipientSource.ManuallyAssociated);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$whisper", (int)ChatChannel.Whisper);
        command.Parameters.AddWithValue("$outgoing", (int)ChatDirection.Outgoing);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Only unresolved outgoing whispers can be associated manually.");
        transaction.Commit();
    }

    public int DeleteBefore(DateTimeOffset cutoff)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var retentionTime = _recoveryEnabled ? "COALESCE(RecoveryAnchorAt,ObservedAt)" : "ObservedAt";
        command.CommandText = $"DELETE FROM JournalMessages WHERE julianday({retentionTime}) < julianday($cutoff)";
        command.Parameters.AddWithValue("$cutoff", cutoff.ToString("O", CultureInfo.InvariantCulture));
        var count = command.ExecuteNonQuery();
        using var legacy = connection.CreateCommand();
        legacy.Transaction = transaction;
        legacy.CommandText = "DELETE FROM ChatMessages WHERE julianday(Timestamp) < julianday($cutoff)";
        legacy.Parameters.AddWithValue("$cutoff", cutoff.ToString("O", CultureInfo.InvariantCulture));
        var legacyCount = legacy.ExecuteNonQuery();
        RemoveOrphanedFavorites(connection, transaction);
        if (_recoveryEnabled && count > 0) AdvanceRoomRecoveryBoundary(connection, transaction);
        if (count + legacyCount > 0) RequireFreshCaptureBaseline(connection, transaction);
        transaction.Commit();
        return count;
    }

    public int DeleteAll() => DeleteAllWithResult().MessagesDeleted;

    public JournalDeletionResult DeleteAllWithResult()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM JournalMessages";
        var count = command.ExecuteNonQuery();
        using var favorites = connection.CreateCommand();
        favorites.Transaction = transaction;
        favorites.CommandText = "DELETE FROM ConversationFavorites";
        favorites.ExecuteNonQuery();
        using var legacy = connection.CreateCommand();
        legacy.Transaction = transaction;
        legacy.CommandText = "DELETE FROM ChatMessages";
        var legacyCount = legacy.ExecuteNonQuery();
        if (_recoveryEnabled && count > 0) AdvanceRoomRecoveryBoundary(connection, transaction);
        if (count + legacyCount > 0) RequireFreshCaptureBaseline(connection, transaction);
        transaction.Commit();
        try
        {
            using var compact = connection.CreateCommand();
            compact.CommandText = "VACUUM";
            compact.CommandTimeout = 5;
            compact.ExecuteNonQuery();
            return new(count);
        }
        catch (SqliteException ex) { return new(count, ex.Message); }
    }

    public bool NeedsFreshCaptureBaseline()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM ApplicationSettings WHERE Key='fresh-baseline-after-deletion')";
        return (long)command.ExecuteScalar()! != 0;
    }

    private static void RequireFreshCaptureBaseline(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT OR IGNORE INTO ApplicationSettings(Key,Value) VALUES('fresh-baseline-after-deletion','True')";
        command.ExecuteNonQuery();
    }

    private IReadOnlyList<JournalMessage> Read(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var result = new List<JournalMessage>();
        while (reader.Read())
        {
            result.Add(new JournalMessage(
                reader.GetInt64(reader.GetOrdinal("Id")), reader.GetInt64(reader.GetOrdinal("SessionId")),
                GetNullable("Sender"), GetNullable("Recipient"), reader.GetString(reader.GetOrdinal("Message")),
                DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("ObservedAt")), CultureInfo.InvariantCulture),
                GetEnum<ChatChannel>("Channel"), GetEnum<ChatDirection>("Direction"),
                (ParsingStatus)reader.GetInt32(reader.GetOrdinal("RecognitionStatus")),
                GetNullable("ConversationUsername"), (RecipientSource)reader.GetInt32(reader.GetOrdinal("RecipientSource")),
                reader.GetString(reader.GetOrdinal("EvidenceKey")),
                GetNullable("OriginalRecognizedText"), reader.GetInt32(reader.GetOrdinal("IsBookmarked")) != 0,
                reader.GetInt32(reader.GetOrdinal("IsCorrected")) != 0, GetNullable("CorrectedSender"),
                _recoveryEnabled && GetNullable("RecoveredAt") is { } recoveredAt
                    ? new(ParseTime(recoveredAt), GetNullable("RecoveryEstimate") is { } estimate ? ParseTime(estimate) : null,
                        ParseTime(GetNullable("RecoveryAnchorAt")!))
                    : null));
        }
        return result;

        string? GetNullable(string name) { var index = reader.GetOrdinal(name); return reader.IsDBNull(index) ? null : reader.GetString(index); }
        static DateTimeOffset ParseTime(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
        T? GetEnum<T>(string name) where T : struct, Enum
        { var index = reader.GetOrdinal(name); return reader.IsDBNull(index) ? null : (T)Enum.ToObject(typeof(T), reader.GetInt32(index)); }
    }
}
