using System.Diagnostics;
using System.Drawing;
using System.Security.Cryptography;
using TFMChatLogger.App;
using TFMChatLogger.Infrastructure;
using Microsoft.Data.Sqlite;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static async Task VerifyReviewAsync(string executable)
    {
        var version = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        version.ArgumentList.Add("--verify-runtime");
        using (var process = Process.Start(version) ?? throw new InvalidOperationException("Could not start review build."))
        {
            var read = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(FixtureDeadline);
            var output = await read;
            Console.Write(output);
            Check(process.ExitCode == 0 && output.Contains(".NET 10.0.16, SQLite 3.55.0", StringComparison.Ordinal) &&
                output.Contains("c63252be05c68d55", StringComparison.Ordinal), "published binary uses pinned runtime and native SQLite source ID");
        }

        var ocr = new TesseractOcrEngine(Path.Combine(Path.GetDirectoryName(executable)!, "ocr"));
        var image = FixtureImage("[Room] [Fixture] local journal", Color.White);
        var timing = Stopwatch.StartNew();
        var recognized = await ocr.RecognizeAsync(image, CancellationToken.None);
        Check(recognized.Contains("local journal", StringComparison.OrdinalIgnoreCase), "qualified real OCR reads a fictional small-font fixture");
        Console.WriteLine($"Pinned Tesseract fictional frame completed in {timing.ElapsedMilliseconds} ms including validation and startup.");

        var dir = Directory.CreateTempSubdirectory("tfm-published-check-");
        try
        {
            using var db = new SqliteDatabase(Path.Combine(dir.FullName, "fictional.db"));
            var journal = new SqliteJournalStore(db, bytes => BackupValidationWorker.VerifyWithExecutable(bytes, executable));
            var encrypted = Path.Combine(dir.FullName, "fictional.tfmbackup");
            var restored = Path.Combine(dir.FullName, "restored.db");
            journal.CreateEncryptedBackup(encrypted, "fictional-backup-password");
            journal.DecryptBackupToFile(encrypted, restored, "fictional-backup-password");
            using (var copy = new SqliteDatabase(restored))
                Check(new SqliteJournalStore(copy).GetAll().Count == 0, "published validator accepts and restores a disposable journal");

            var legacy = Path.Combine(dir.FullName, "legacy-format.tfmbackup");
            WriteLegacyBackupFixture(dir.FullName, legacy);
            var migrated = Path.Combine(dir.FullName, "legacy-recovered.db");
            journal.DecryptBackupToFile(legacy, migrated, "fictional-backup-password");
            using (var copy = new SqliteDatabase(migrated))
                Check(new SqliteJournalStore(copy).GetAll().Single().Message == "LEGACY_FIXTURE",
                    "published restore and migrations preserve a fictional message in the legacy TFMCJ5 container");

            using (var command = db.Connection.CreateCommand())
            {
                command.CommandText = "CREATE TABLE FictionalUnsupported(Notes TEXT)";
                command.ExecuteNonQuery();
            }
            var unsupported = Path.Combine(dir.FullName, "unsupported.tfmbackup");
            journal.CreateEncryptedBackup(unsupported, "fictional-backup-password");
            try
            {
                journal.DecryptBackupToFile(unsupported, restored + ".invalid", "fictional-backup-password");
                throw new Exception("unexpected schema passed isolated validation");
            }
            catch (InvalidDataException)
            {
                Check(!File.Exists(restored + ".invalid"), "published validator rejects unsupported schema before any output");
            }
        }
        finally { SqliteConnection.ClearAllPools(); dir.Delete(recursive: true); }
    }

    private static void WriteLegacyBackupFixture(string directory, string outputPath)
    {
        var legacyPath = Path.Combine(directory, "legacy-source.db");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = legacyPath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE GameSessions(Id INTEGER PRIMARY KEY, StartedAt TEXT NOT NULL, EndedAt TEXT NULL);
                CREATE TABLE ChatMessages(Id INTEGER PRIMARY KEY AUTOINCREMENT,SessionId INTEGER NOT NULL,
                    Username TEXT NOT NULL,Message TEXT NOT NULL,Timestamp TEXT NOT NULL,
                    Channel INTEGER NOT NULL,Direction INTEGER NOT NULL,FOREIGN KEY(SessionId) REFERENCES GameSessions(Id));
                CREATE TABLE ApplicationSettings(Key TEXT PRIMARY KEY,Value TEXT NOT NULL);
                INSERT INTO GameSessions VALUES(1,'2026-01-01T00:00:00Z','2026-01-01T00:01:00Z');
                INSERT INTO ChatMessages VALUES(1,1,'FixtureUser','LEGACY_FIXTURE','2026-01-01T00:00:30Z',4,0);
                """;
            command.ExecuteNonQuery();
        }

        // Encode the historical on-disk layout independently of the current writer.
        var data = File.ReadAllBytes(legacyPath);
        var encoded = new byte[50 + data.Length];
        "TFMCJ5"u8.CopyTo(encoded);
        RandomNumberGenerator.Fill(encoded.AsSpan(6, 28));
        var key = Rfc2898DeriveBytes.Pbkdf2("fictional-backup-password", encoded.AsSpan(6, 16), 300_000,
            HashAlgorithmName.SHA256, 32);
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(encoded.AsSpan(22, 12), data, encoded.AsSpan(50), encoded.AsSpan(34, 16));
            File.WriteAllBytes(outputPath, encoded);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(data);
        }
    }
}
