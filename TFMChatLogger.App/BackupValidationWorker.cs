using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.App;

internal static class BackupValidationWorker
{
    internal const string Argument = "--validate-backup-snapshot";

    internal static void Verify(byte[] snapshot) => VerifyWithExecutable(snapshot,
        Environment.ProcessPath ?? throw new InvalidOperationException("The validation worker is unavailable."));

    internal static void VerifyWithExecutable(byte[] snapshot, string executable)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["PATH"] = Environment.SystemDirectory;
        // The self-contained host needs a writable directory to extract its native libraries.
        var temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");
        start.Environment["TEMP"] = temp;
        start.Environment["TMP"] = temp;
        start.ArgumentList.Add(Argument);
        try
        {
            BoundedChildProcess.RunAsync(start, snapshot, 128, TimeSpan.FromSeconds(20),
                CancellationToken.None, lengthPrefixed: true).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("Backup validation failed. No recovered database was written.", ex);
        }
    }

    internal static int Run()
    {
        try
        {
            using var input = Console.OpenStandardInput();
            Span<byte> length = stackalloc byte[4];
            input.ReadExactly(length);
            var size = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (size is < 512 or > SqliteJournalStore.MaximumBackupDatabaseBytes) return 2;
            var snapshot = new byte[size];
            try
            {
                input.ReadExactly(snapshot);
                if (input.ReadByte() != -1) return 2;
                SqliteJournalStore.VerifyBackupSnapshot(snapshot);
                return 0;
            }
            finally { CryptographicOperations.ZeroMemory(snapshot); }
        }
        catch { return 2; }
    }
}
