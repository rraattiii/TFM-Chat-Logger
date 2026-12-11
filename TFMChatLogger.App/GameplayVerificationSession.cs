#if GAMEPLAY_VERIFICATION_BUILD
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.App;

internal sealed class GameplayVerificationSession : IDisposable
{
    internal const string PermitFileName = "controlled-capture.approved";
    private readonly StreamWriter _trace;
    private readonly object _sync = new();
    private readonly Process _self = Process.GetCurrentProcess();
    private bool _disposed;

    private GameplayVerificationSession(string directory, DateTimeOffset? expires)
    {
        Directory.CreateDirectory(directory);
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The gameplay evidence directory cannot be a link.");
        var run = Path.Combine(directory, $"run-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(run);
        DatabasePath = Path.Combine(run, "controlled-journal.db");
        _trace = new StreamWriter(new FileStream(Path.Combine(run, "measurements.jsonl"), FileMode.CreateNew,
            FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        Approval = new(EnsureOtherLoggerIsClosed, expires,
            approvedUntil => Write("armed", new { mode = "in-app", expires = approvedUntil }));
        Write("begin", new { mode = Armed ? "approved" : "disarmed", pid = _self.Id, expires });
    }

    internal string DatabasePath { get; }
    internal ControlledGameplayApproval Approval { get; }
    internal bool Armed => Approval.Armed;
    internal bool CaptureAllowed => Approval.CaptureAllowed;

    internal static GameplayVerificationSession Open(string[] args)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "gameplay-evidence");
        if (args.Length == 0 || args is ["--disarmed-baseline"]) return new(directory, null);
        if (args is not ["--approved-gameplay"])
            throw new InvalidOperationException("Unsupported argument for the isolated gameplay build.");

        var permit = Path.Combine(AppContext.BaseDirectory, PermitFileName);
        if (!File.Exists(permit)) throw new InvalidOperationException("Live capture requires an explicit, one-time approval file.");
        EnsureOtherLoggerIsClosed();
        var consumed = permit + "." + Guid.NewGuid().ToString("N") + ".used";
        File.Move(permit, consumed, overwrite: false);
        try
        {
            if (new FileInfo(consumed).Length > 80 || File.GetAttributes(consumed).HasFlag(FileAttributes.ReparsePoint) ||
                !DateTimeOffset.TryParseExact(File.ReadAllText(consumed).Trim(), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var expires) ||
                expires <= DateTimeOffset.UtcNow || expires > DateTimeOffset.UtcNow.AddMinutes(40))
                throw new InvalidDataException("Approval must have a valid UTC expiry within the next 40 minutes.");
            return new(directory, expires);
        }
        finally { File.Delete(consumed); }
    }

    private static void EnsureOtherLoggerIsClosed()
    {
        var selfPath = Environment.ProcessPath;
        foreach (var process in Process.GetProcessesByName("TFMChatLogger.App"))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId || process.HasExited) continue;
                string? path;
                try { path = process.MainModule?.FileName; }
                catch (System.ComponentModel.Win32Exception)
                {
                    throw new InvalidOperationException("Exit the other logger instance before starting controlled capture.");
                }
                if (!string.Equals(selfPath, path, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Exit the installed logger from its tray before starting controlled capture.");
            }
        }
    }

    internal void CaptureFrame(string stage, Rectangle client, Rectangle? selected) => Write(stage, new
    {
        client.Width,
        client.Height,
        crop = selected is { } bounds ? new { bounds.X, bounds.Y, bounds.Width, bounds.Height } : null
    });

    internal void OcrCompleted(double durationMs, bool success) => Write("ocr", new { durationMs, success });

    internal void Recognized(RecognitionDiagnostic diagnostic) => Write("recognition", new
    {
        diagnostic.CaptureStartTick,
        diagnostic.CaptureAvailable,
        diagnostic.CapturePerformed,
        diagnostic.RecognitionPerformed,
        durationMs = diagnostic.Duration.TotalMilliseconds,
        hasError = diagnostic.Error is not null,
        outcome = diagnostic.Error is not null ? "error" : string.IsNullOrWhiteSpace(diagnostic.Text) ? "empty" : "text",
        roomBatchMarkers = diagnostic.RecognitionPerformed && diagnostic.Error is null ? ObserveRoomBatch(diagnostic) : null
    });

    // The controlled room trace retains marker counts only, with the O/0
    // substitution observed in the fictional batch counted separately.
    private static readonly Regex RoomBatchMarker = new(@"(?<![\p{L}\p{N}])GV[0O][1-4](?![\p{L}\p{N}])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static object[] ObserveRoomBatch(RecognitionDiagnostic diagnostic)
    {
        var raw = RoomBatchMarker.Matches(diagnostic.Text).Cast<Match>().ToArray();
        if (raw.Length == 0) return [];
        var parsed = new ChatMessageParser().Parse(diagnostic.Text, diagnostic.Timestamp, false, diagnostic.RoomRows);
        return raw.GroupBy(m => m.Value[^1]).Select(group => (object)new
        {
            marker = $"GV0{group.Key}", rawSeen = group.Count(),
            exactSeen = group.Count(match => match.Value[2] == '0'),
            classifiedRoom = parsed.Messages.Count(m => m.Channel == ChatChannel.Room &&
                RoomBatchMarker.Match(m.Message) is { Success: true } match && match.Index == 0 && match.Value[^1] == group.Key)
        }).ToArray();
    }

    internal void Saved(long captureTick, long id, double elapsedMs) =>
        Write("commit", new { captureTick, id, elapsedMs });

    internal void Expired() => Write("authorization-expired", new { });

    internal void State(IJournalRecorder journal)
    {
        var d = journal.Diagnostics;
        Write("journal", new
        {
            state = journal.State.ToString(), resumePending = journal.IsResumingLatestChat, historyHeld = journal.NeedsLatestChat,
            d.CaptureCount, d.SuccessfulOcrCount, d.ParsedMessageCount,
            d.RejectedMessageCount, d.DuplicateCount, d.SavedMessageCount, d.RecoveredMessageCount, d.RecoveryStorageFailed,
            d.HistoryHoldKind,
            hasError = d.LastRecordingError is not null
        });
    }

    internal void Sample()
    {
        _self.Refresh();
        Write("resources", new
        {
            cpuMs = _self.TotalProcessorTime.TotalMilliseconds,
            ramBytes = _self.WorkingSet64,
            peakRamBytes = _self.PeakWorkingSet64,
            privateBytes = _self.PrivateMemorySize64,
            databaseBytes = Size(DatabasePath) + Size(DatabasePath + "-wal") +
                Size(DatabasePath + "-shm") + Size(DatabasePath + "-journal")
        });
    }

    private static long Size(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.Length : 0;
    }

    private void Write(string kind, object data)
    {
        lock (_sync)
        {
            if (_disposed) return;
            try { _trace.WriteLine(JsonSerializer.Serialize(new { kind, utc = DateTimeOffset.UtcNow, data })); }
            catch (IOException) { /* Measurement I/O cannot change production capture and persistence decisions. */ }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            Write("end", new { });
            _disposed = true;
            _trace.Dispose();
            _self.Dispose();
        }
    }
}
#endif
