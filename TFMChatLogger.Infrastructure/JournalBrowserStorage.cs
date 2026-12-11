using System.Globalization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;
using TFMChatLogger.Core;

namespace TFMChatLogger.Infrastructure;

public sealed partial class SqliteJournalStore
{
    public string DatabasePath => _path;
    private static string SenderSql(string alias) => $"COALESCE({alias}CorrectedSender,{alias}Sender)";
    private static string ConversationUsernameSql(string alias) => $"""
        CASE WHEN {alias}Channel=2 AND {alias}Direction=0 AND {alias}Sender={alias}ConversationUsername
             THEN {SenderSql(alias)} ELSE {alias}ConversationUsername END
        """;
    private static string ConversationKeySql(string alias) => $"""
        CASE
          WHEN {alias}Channel=2 AND {alias}ConversationUsername IS NULL THEN 'unresolved:private'
          WHEN {alias}Channel=2 THEN 'private:' || ({ConversationUsernameSql(alias)})
          WHEN {alias}Channel=4 THEN 'room:' || COALESCE({SenderSql(alias)},'Unknown')
          WHEN {alias}Channel=3 THEN 'tribe:' || COALESCE({SenderSql(alias)},'Unknown')
          ELSE 'other:' || COALESCE({SenderSql(alias)},'Unknown')
        END
        """;

    public IReadOnlyList<ConversationSummary> GetConversations()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var latestTime = _recoveryEnabled ? "COALESCE(RecoveryEstimate,RecoveryAnchorAt,ObservedAt)" : "ObservedAt";
        command.CommandText = $"""
            WITH ranked AS (
              SELECT {ConversationKeySql("")} AS ConversationKey, Channel, {SenderSql("")} AS Sender,
                {ConversationUsernameSql("")} AS ConversationUsername,
                Message, {latestTime} AS ObservedAt,
                COUNT(*) OVER (PARTITION BY {ConversationKeySql("")}) AS MessageCount,
                SUM(IsBookmarked) OVER (PARTITION BY {ConversationKeySql("")}) AS BookmarkedCount,
                ROW_NUMBER() OVER (PARTITION BY {ConversationKeySql("")} ORDER BY {MessageOrderSql("", true)}) AS RowNumber
              FROM JournalMessages)
            SELECT r.ConversationKey,r.Channel,r.Sender,r.ConversationUsername,r.Message,r.ObservedAt,
              r.MessageCount,COALESCE(f.IsFavorite,0),r.BookmarkedCount
            FROM ranked r LEFT JOIN ConversationFavorites f ON f.ConversationKey=r.ConversationKey
            WHERE r.RowNumber=1 ORDER BY COALESCE(f.IsFavorite,0) DESC,julianday(r.ObservedAt) DESC
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<ConversationSummary>();
        while (reader.Read())
        {
            var key = reader.GetString(0);
            var channel = reader.IsDBNull(1) ? (ChatChannel?)null : (ChatChannel)reader.GetInt32(1);
            var name = key == "unresolved:private" ? "Unknown recipient" :
                channel == ChatChannel.Whisper ? reader.IsDBNull(3) ? "Unknown" : reader.GetString(3) :
                reader.IsDBNull(2) ? "Unknown" : reader.GetString(2);
            var label = channel switch
            {
                ChatChannel.Whisper => "Private · " + name,
                ChatChannel.Room => "Room · " + name,
                ChatChannel.Tribe => "Tribe · " + name,
                _ => "Other · " + name
            };
            rows.Add(new(key, label, channel, reader.GetInt32(6), reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture), reader.GetInt32(7) != 0,
                reader.GetInt32(8)));
        }
        return rows;
    }

    public JournalSearchResult Search(JournalSearch query)
    {
        var page = Math.Max(0, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 500);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var searchableTime = _recoveryEnabled
            ? "(CASE WHEN m.RecoveredAt IS NULL THEN m.ObservedAt ELSE m.RecoveryEstimate END)" : "m.ObservedAt";
        var where = $"""
            WHERE ($key IS NULL OR {ConversationKeySql("m.")}=$key)
              AND ($text='' OR unicode_contains(m.Sender,$text)
                OR unicode_contains(m.CorrectedSender,$text)
                OR unicode_contains(m.Recipient,$text)
                OR unicode_contains(m.ConversationUsername,$text)
                OR unicode_contains(m.Message,$text)
                OR unicode_contains(m.OriginalRecognizedText,$text))
              AND ($from IS NULL OR julianday({searchableTime})>=julianday($from))
              AND ($to IS NULL OR julianday({searchableTime})<julianday($to))
              AND ($channel IS NULL OR m.Channel=$channel)
              AND ($direction IS NULL OR m.Direction=$direction)
              AND ($bookmarked=0 OR m.IsBookmarked=1)
            """;
        using var count = connection.CreateCommand();
        count.Transaction = transaction;
        count.CommandText = "SELECT COUNT(*) FROM JournalMessages m " + where;
        Bind(count, query);
        var total = Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
        using var rows = connection.CreateCommand();
        rows.Transaction = transaction;
        rows.CommandText = "SELECT m.* FROM JournalMessages m " + where +
            $" ORDER BY {MessageOrderSql("m.", true)} LIMIT $size OFFSET $offset";
        Bind(rows, query);
        rows.Parameters.AddWithValue("$size", size);
        rows.Parameters.AddWithValue("$offset", checked(page * size));
        return new(Read(rows).Reverse().ToArray(), total);
    }

    private static void Bind(SqliteCommand command, JournalSearch query)
    {
        command.Parameters.AddWithValue("$key", (object?)query.ConversationKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$text", query.Text?.Trim() ?? "");
        command.Parameters.AddWithValue("$from", query.From is { } from ? from.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("$to", query.ToExclusive is { } to ? to.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("$channel", query.Channel is { } channel ? (int)channel : DBNull.Value);
        command.Parameters.AddWithValue("$direction", query.Direction is { } direction ? (int)direction : DBNull.Value);
        command.Parameters.AddWithValue("$bookmarked", query.BookmarkedOnly ? 1 : 0);
    }

    public void SetFavorite(string conversationKey, bool favorite)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO ConversationFavorites(ConversationKey,IsFavorite) VALUES($key,$value) ON CONFLICT(ConversationKey) DO UPDATE SET IsFavorite=$value";
        command.Parameters.AddWithValue("$key", conversationKey);
        command.Parameters.AddWithValue("$value", favorite ? 1 : 0);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void SetBookmarked(long messageId, bool bookmarked)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE JournalMessages SET IsBookmarked=$value WHERE Id=$id";
        command.Parameters.AddWithValue("$id", messageId);
        command.Parameters.AddWithValue("$value", bookmarked ? 1 : 0);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Message no longer exists.");
    }

    public void CorrectMessage(long messageId, string correctedText)
    {
        correctedText = correctedText.Trim();
        if (correctedText.Length is < 1 or > 5000) throw new ArgumentException("Correction must contain 1–5000 characters.", nameof(correctedText));
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE JournalMessages SET OriginalRecognizedText=COALESCE(OriginalRecognizedText,Message),
              Message=$message,IsCorrected=1 WHERE Id=$id
            """;
        command.Parameters.AddWithValue("$message", correctedText);
        command.Parameters.AddWithValue("$id", messageId);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Message no longer exists.");
        transaction.Commit();
    }

    public void CorrectSender(long messageId, string? correctedSender)
    {
        correctedSender = correctedSender?.Trim();
        if (correctedSender is not null && (correctedSender.Length is < 1 or > 40 ||
            correctedSender.Any(character => char.IsControl(character) || character is '[' or ']')))
            throw new ArgumentException("Enter a username of 1–40 visible characters.", nameof(correctedSender));
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE JournalMessages SET CorrectedSender=NULLIF($sender, Sender) WHERE Id=$id";
        command.Parameters.AddWithValue("$sender", (object?)correctedSender ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", messageId);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Message no longer exists.");
    }

    public int DeleteMessage(long messageId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var legacy = connection.CreateCommand();
        legacy.Transaction = transaction;
        legacy.CommandText = "DELETE FROM ChatMessages WHERE Id IN (SELECT CAST(substr(EvidenceKey,8) AS INTEGER) FROM JournalMessages WHERE Id=$id AND EvidenceKey LIKE 'legacy:%')";
        legacy.Parameters.AddWithValue("$id", messageId);
        legacy.ExecuteNonQuery();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM JournalMessages WHERE Id=$id";
        command.Parameters.AddWithValue("$id", messageId);
        var count = command.ExecuteNonQuery();
        RemoveOrphanedFavorites(connection, transaction);
        if (_recoveryEnabled && count > 0) AdvanceRoomRecoveryBoundary(connection, transaction);
        if (count > 0) RequireFreshCaptureBaseline(connection, transaction);
        transaction.Commit();
        return count;
    }

    private static void RemoveOrphanedFavorites(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"DELETE FROM ConversationFavorites WHERE ConversationKey NOT IN (SELECT {ConversationKeySql("")} FROM JournalMessages)";
        command.ExecuteNonQuery();
    }

    public int DeleteConversation(string conversationKey)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var predicate = ConversationKeySql("") + "=$key";
        using var legacy = connection.CreateCommand();
        legacy.Transaction = transaction;
        legacy.CommandText = $"DELETE FROM ChatMessages WHERE Id IN (SELECT CAST(substr(EvidenceKey,8) AS INTEGER) FROM JournalMessages WHERE {predicate} AND EvidenceKey LIKE 'legacy:%')";
        legacy.Parameters.AddWithValue("$key", conversationKey);
        legacy.ExecuteNonQuery();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM JournalMessages WHERE " + predicate;
        command.Parameters.AddWithValue("$key", conversationKey);
        var count = command.ExecuteNonQuery();
        using var favorite = connection.CreateCommand();
        favorite.Transaction = transaction;
        favorite.CommandText = "DELETE FROM ConversationFavorites WHERE ConversationKey=$key";
        favorite.Parameters.AddWithValue("$key", conversationKey);
        favorite.ExecuteNonQuery();
        if (_recoveryEnabled && count > 0) AdvanceRoomRecoveryBoundary(connection, transaction);
        if (count > 0) RequireFreshCaptureBaseline(connection, transaction);
        transaction.Commit();
        return count;
    }

    public const int MaximumBackupDatabaseBytes = 200_000_000;
    private const int BackupHeaderSize = 50;

    public void CreateEncryptedBackup(string destinationPath, string password)
    {
        if (password.Length < 12) throw new ArgumentException("Use a backup password of at least 12 characters.", nameof(password));
        var destination = JournalFileOutput.NewDestination(destinationPath, _path);
        using var source = Open();
        using var read = source.BeginTransaction(deferred: true);
        CheckSnapshotSize(source, read);
        using var backup = new SqliteConnection("Data Source=:memory:;Pooling=False");
        backup.Open();
        source.BackupDatabase(backup);
        CheckSnapshotSize(backup, null);
        var plain = SerializeDatabase(backup);
        try
        {
            read.Commit();
            var salt = RandomNumberGenerator.GetBytes(16);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 300_000, HashAlgorithmName.SHA256, 32);
            try
            {
                var cipher = new byte[plain.Length];
                var tag = new byte[16];
                using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
                JournalFileOutput.WriteNew(destination, output =>
                {
                    output.Write("TFMCJ5"u8);
                    output.Write(salt);
                    output.Write(nonce);
                    output.Write(tag);
                    output.Write(cipher);
                });
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private static void CheckSnapshotSize(SqliteConnection database, SqliteTransaction? transaction)
    {
        using var query = database.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = "SELECT (SELECT page_count FROM pragma_page_count) * (SELECT page_size FROM pragma_page_size)";
        if ((long)query.ExecuteScalar()! > MaximumBackupDatabaseBytes)
            throw new InvalidOperationException("Database exceeds the 200 MB encrypted backup limit.");
    }

    public void DecryptBackupToFile(string backupPath, string destinationPath, string password)
    {
        var destination = JournalFileOutput.NewDestination(destinationPath, _path);
        var validate = _validateBackup ?? throw new InvalidOperationException("An isolated backup validator is required for recovery.");
        using var input = new FileStream(Path.GetFullPath(backupPath), FileMode.Open, FileAccess.Read, FileShare.Read);
        const int minimumDatabase = 512;
        if (input.Length is < BackupHeaderSize + minimumDatabase or > BackupHeaderSize + MaximumBackupDatabaseBytes)
            throw new InvalidDataException("The backup is truncated or exceeds the 200 MB recovery limit.");

        Span<byte> header = stackalloc byte[BackupHeaderSize];
        input.ReadExactly(header);
        if (!header[..6].SequenceEqual("TFMCJ5"u8)) throw new InvalidDataException("This is not a supported TFM encrypted backup.");
        var encrypted = new byte[checked((int)(input.Length - BackupHeaderSize))];
        input.ReadExactly(encrypted);
        if (input.ReadByte() != -1) throw new InvalidDataException("The backup changed while it was being read.");
        var key = Rfc2898DeriveBytes.Pbkdf2(password, header.Slice(6, 16), 300_000, HashAlgorithmName.SHA256, 32);
        var plain = new byte[encrypted.Length];
        try
        {
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(header.Slice(22, 12), encrypted, header.Slice(34, 16), plain);
            }
            catch (CryptographicException ex) { throw new InvalidDataException("Backup password is incorrect or the file is damaged.", ex); }
            CheckSqliteHeader(plain);
            validate(plain);
            JournalFileOutput.WriteNew(destination, output => output.Write(plain));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static void CheckSqliteHeader(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 512 or > MaximumBackupDatabaseBytes || !bytes[..16].SequenceEqual("SQLite format 3\0"u8))
            throw new InvalidDataException("Backup decrypted, but it is not a supported SQLite database.");
        int pageSize = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(16, 2));
        if (pageSize == 1) pageSize = 65_536;
        if (pageSize < 512 || (pageSize & (pageSize - 1)) != 0 || bytes.Length % pageSize != 0 ||
            bytes[18] is not (1 or 2) || bytes[19] is not (1 or 2))
            throw new InvalidDataException("The backup SQLite header has invalid geometry.");
    }


    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_serialize(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string schema, out long size, uint flags);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern void sqlite3_free(IntPtr value);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_deserialize(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string schema,
        IntPtr bytes, long size, long bufferSize, uint flags);

    private static byte[] SerializeDatabase(SqliteConnection database)
    {
        var pointer = sqlite3_serialize(database.Handle?.DangerousGetHandle() ?? throw new InvalidOperationException("SQLite is closed."), "main", out var size, 0);
        if (pointer == IntPtr.Zero) throw new InvalidOperationException("SQLite could not create an in-memory backup snapshot.");
        try
        {
            if (size > 200_000_000) throw new InvalidOperationException("Database exceeds the 200 MB encrypted-backup limit.");
            var bytes = new byte[checked((int)size)];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { sqlite3_free(pointer); }
    }

    public static void VerifyBackupSnapshot(byte[] bytes)
    {
        CheckSqliteHeader(bytes);
        using var database = new SqliteConnection("Data Source=:memory:;Pooling=False");
        database.Open();
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            const uint readOnly = 4;
            if (sqlite3_deserialize(database.Handle?.DangerousGetHandle() ?? throw new InvalidOperationException("SQLite is closed."), "main", pinned.AddrOfPinnedObject(), bytes.Length, bytes.Length, readOnly) != 0)
                throw new InvalidDataException("Backup database could not be opened in memory.");
            using var command = database.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; PRAGMA cell_size_check=ON;";
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version";
            if ((long)command.ExecuteScalar()! is < 0 or > JournalSchema.CurrentVersion)
                throw new InvalidDataException("The backup uses an unsupported journal version.");
            command.CommandText = """
                SELECT COUNT(*) FROM sqlite_schema WHERE
                    NOT (
                        (type='table' AND rootpage > 0 AND name IN
                         ('GameSessions','ChatMessages','ApplicationSettings','JournalMessages','ConversationFavorites','sqlite_sequence'))
                        OR (type='index' AND rootpage > 0 AND tbl_name IN
                         ('GameSessions','ChatMessages','ApplicationSettings','JournalMessages','ConversationFavorites'))
                    )
                """;
            if ((long)command.ExecuteScalar()! != 0)
                throw new InvalidDataException("Backup contains unsupported database objects.");
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name IN ('GameSessions','ApplicationSettings','ChatMessages')";
            if ((long)command.ExecuteScalar()! != 3)
                throw new InvalidDataException("Backup is missing journal tables.");
            command.CommandText = "PRAGMA integrity_check(1)";
            if ((string?)command.ExecuteScalar() != "ok") throw new InvalidDataException("Backup database failed integrity check.");
        }
        finally { database.Close(); pinned.Free(); }
    }
}
