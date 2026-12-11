#define VALIDITY_SPATIAL
using System.Drawing;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private sealed record ValidityRow(string Id, string Marker, string? Sender, string Body, double? Center,
        bool Submitted, bool Private, bool System);
    private sealed record ValidityFrame(string Sequence, int Index, string Kind, bool Replay, bool Authentic,
        string Image, string Sha256, string? Client, Rectangle? NativeCrop, Rectangle Crop, Rectangle Composer,
        ValidityRow[] Rows, string[]? Drop);
    private sealed record ValidityLine(int Index, string Text, int Top, int Bottom);
    private sealed record ValidityFinding(string Id, bool Submitted, bool Private, bool System,
        bool RawMarker, bool Dropped, int? Top, string? Raw, string? Classified, bool VerifiedRoomHeader,
        string? Channel, bool? SenderExact,
        bool? BodyExact, string Stage);

    private static async Task AuditValidityAsync(string directory, string ocr, string output, string variant)
    {
        var frames = JsonSerializer.Deserialize<ValidityFrame[]>(await File.ReadAllTextAsync(Path.Combine(directory, "manifest.json")))
            ?? throw new InvalidDataException("The audit requires the locally exported fixture manifest.");
        var outputRows = new List<object>();
        foreach (var sequence in frames.GroupBy(frame => frame.Sequence))
        {
            var folder = Directory.CreateTempSubdirectory("tfm-benchmark-validity-");
            try
            {
                using var database = new SqliteDatabase(Path.Combine(folder.FullName, "fixture.db"));
                var journal = new AuditedStore(new SqliteJournalStore(database));
                var sessions = new GameSessionService(new SqliteGameSessionStore(database));
                sessions.StartSession();
                var recognition = new JournalRecognitionFake();
                var settings = new FakeSettings
                {
                    Value = new AppSettings(HasAcceptedConsent: true, JournalConsent: true, RecordingEnabled: true,
                        RecordPrivate: false, RecordRoom: true, RecordTribe: true, RecordingRegionConfirmed: true)
                };
                var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, new ValidityCapture(), recognition, journal
#if VALIDITY_SPATIAL
                    , spatialExperiment: variant == "spatial"
#endif
                );
                recorder.IgnoreNextVisibleSnapshot();
                await recorder.StartAsync();
                try
                {
                    string? previous = null;
                    var attributedInserts = new HashSet<string>();
                    foreach (var frame in sequence)
                    {
                        var input = await File.ReadAllBytesAsync(Path.Combine(directory, frame.Image));
                        if (Convert.ToHexString(SHA256.HashData(input)) != frame.Sha256 || frame.Crop.IntersectsWith(frame.Composer))
                            throw new InvalidDataException("Fixture bytes differ from the verified message-only input.");
                        if (frame.Sha256 == previous && frame.Replay) continue;
                        previous = frame.Sha256;
                        using var stream = new MemoryStream(input, writable: false);
                        using var crop = new Bitmap(stream);
                        var tsv = await ReadBenchmarkTsvAsync(input, ocr, 6);
                        var raw = ReadValidityLines(tsv);
                        var read = RoomOcrLayout.Read(tsv, crop, CancellationToken.None
#if VALIDITY_SPATIAL
                            , spatialExperiment: variant == "spatial"
#endif
                        );
                        if (ContainsPossibleDraft(read.Text))
                            throw new InvalidOperationException("An offline draft marker unexpectedly reached OCR.");
                        var removed = raw.Where(line => frame.Drop?.Any(marker => marker == "*" ||
                            HasMarker(line.Text, marker)) == true).Select(line => line.Index).ToHashSet();
                        var text = read.Text.Split('\n');
                        var replayLines = text.Select((line, index) => removed.Contains(index) ? "" : line);
                        var evidence = read.RoomRows;
#if !VALIDITY_BETA
                        evidence = evidence with { Positions = evidence.Positions?.Where(pair => !removed.Contains(pair.Key))
                            .ToDictionary(pair => pair.Key, pair => pair.Value) };
#endif
                        var at = DateTimeOffset.UnixEpoch.AddSeconds(frame.Index);
                        var diagnosticsBefore = recorder.Diagnostics;
                        var attemptsBefore = journal.Attempts.Count;
                        var storedBefore = journal.GetAll().Count;
                        if (frame.Replay)
                            recognition.Emit(string.Join('\n', replayLines), at, roomRows: evidence);
                        var attempts = journal.Attempts.Skip(attemptsBefore).ToArray();
                        var findings = AttributeValidityRows(frame, raw, text, evidence, removed, attempts,
                            recorder.State, recorder.Diagnostics.DuplicateCount - diagnosticsBefore.DuplicateCount,
                            attributedInserts, at);
                        outputRows.Add(new
                        {
                            frame.Sequence, frame.Index, frame.Kind, frame.Authentic, frame.Sha256,
                            TsvSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tsv))),
                            frame.NativeCrop, frame.Crop, frame.Composer, State = recorder.State.ToString(),
                            AttemptCount = attempts.Length, Inserts = attempts.Count(attempt => attempt.Inserted),
                            VerifiedStored = journal.GetAll().Count - storedBefore, RawLineCount = raw.Length,
                            Layout = frame.Authentic ? [] : raw,
#if !VALIDITY_BETA
                            PositionTail = evidence.Positions?.Values.MaxBy(position => position.Top)?.Top,
#endif
#if VALIDITY_SPATIAL
                            InkTail = evidence.InkFrame?.TailTop,
#endif
                            DuplicateCount = recorder.Diagnostics.DuplicateCount - diagnosticsBefore.DuplicateCount,
                            Rows = findings
                        });
                    }
                }
                finally { await recorder.StopAsync(); }
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                folder.Delete(recursive: true);
            }
        }
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { Variant = variant, Frames = outputRows },
            new JsonSerializerOptions { WriteIndented = true }));
    }

    private static ValidityFinding[] AttributeValidityRows(ValidityFrame frame, ValidityLine[] raw, string[] classified,
        RoomRowEvidence evidence, HashSet<int> removed, WriteAttempt[] attempts, JournalRunState state,
        long suppressed, HashSet<string> attributedInserts, DateTimeOffset observed)
    {
        var findings = new List<ValidityFinding>();
        var usedLines = new HashSet<int>();
        var usedWrites = new HashSet<int>();
        var parser = new ChatMessageParser();
        for (var i = 0; i < frame.Rows.Length; i++)
        {
            var row = frame.Rows[i];
            // Ground truth boxes distinguish two literal repeats. For the
            // authorized static panel, use its unique fictional marker instead.
            var line = row.Center is { } center
                ? raw.Where(line => !usedLines.Contains(line.Index) && Math.Abs((line.Top + line.Bottom) / 2d - center) <= 11)
                    .MinBy(line => Math.Abs((line.Top + line.Bottom) / 2d - center))
                : raw.FirstOrDefault(line => !usedLines.Contains(line.Index) && HasMarker(line.Text, row.Marker));
            if (line is not null) usedLines.Add(line.Index);
            var drop = line is not null && removed.Contains(line.Index);
            var start = line?.Index ?? 0;
            var end = start + 1;
            if (line is not null)
            {
                // Audit ownership of wrapped lines with the production parser.
                while (end < classified.Length && evidence.Continuations.Contains(end) && !removed.Contains(end)) end++;
            }
            var body = line is null || drop ? null : parser.Parse(string.Join('\n', classified[start..end]), observed,
                allowUnverifiedContinuation: false, roomRows: new RoomRowEvidence(
                    evidence.Headers.Contains(start) ? new HashSet<int> { 0 } : new HashSet<int>(),
                    Enumerable.Range(1, end - start - 1).ToHashSet()))
                .Messages.FirstOrDefault();

            var write = body is null || attributedInserts.Contains(row.Id) ? -1 : Enumerable.Range(0, attempts.Length).FirstOrDefault(index =>
                !usedWrites.Contains(index) && attempts[index].Message.Channel == body.Channel &&
                attempts[index].Message.Sender == body.Username &&
                NormalizeGameplay(attempts[index].Message.Message) == NormalizeGameplay(body.Message), -1);
            if (write >= 0)
            {
                usedWrites.Add(write);
                if (attempts[write].Inserted) attributedInserts.Add(row.Id);
            }
            var marker = line is not null && HasMarker(line.Text, row.Marker);
            var stage = line is null ? "Tesseract: no attributable line" :
                drop ? "Injected dropout" :
                body is null ? marker ? "Parsing: no header parsed" : "Tesseract: damaged or missing text" :
                body.Status != ParsingStatus.Parsed ? "System notice" :
                body.Channel is not (ChatChannel.Room or ChatChannel.Tribe) ? "Channel gate: excluded" :
                write >= 0 ? attempts[write].Inserted ? "Saved" : "Persistence: not inserted" :
                !frame.Replay ? "Eligible in static probe" :
                state.ToString() == "HistorySuspended" ? "Viewport: held" :
                suppressed > 0 ? "Viewport or deduplication: suppressed" : "No write requested";
            findings.Add(new(row.Id, row.Submitted, row.Private, row.System, marker, drop, line?.Top,
                frame.Authentic ? null : line?.Text, frame.Authentic || line is null ? null : classified[start],
                line is not null && evidence.Headers.Contains(start),
                body?.Channel?.ToString(), body is null ? null : row.Sender == body.Username,
                body is null ? null : NormalizeGameplay(row.Body) == NormalizeGameplay(body.Message), stage));
        }
        return findings.ToArray();
    }

    private static ValidityLine[] ReadValidityLines(string tsv) =>
        BenchmarkWordFields(tsv).GroupBy(word => string.Join("/", word[1..5])).Select((line, index) =>
        {
            var words = line.ToArray();
            int Number(string[] word, int column) => int.Parse(word[column], CultureInfo.InvariantCulture);
            return new ValidityLine(index, string.Join(' ', words.Select(word => word[11].Trim())),
                words.Min(word => Number(word, 7)), words.Max(word => Number(word, 7) + Number(word, 9)));
        }).ToArray();

    private sealed class ValidityCapture : IAutomaticChatRegionCapture
    {
        public bool IsGameAvailable => true;
        public bool HasViewportEvidence => true;
        public Task<byte[]?> CaptureChatAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed record WriteAttempt(JournalMessage Message, bool Inserted);
    private sealed class AuditedStore(IJournalStore inner) : IJournalStore
    {
        public List<WriteAttempt> Attempts { get; } = [];
        public JournalInsertResult AddWithOutcome(JournalMessage message)
        {
            var result = inner.AddWithOutcome(message);
            Attempts.Add(new(message, result.Inserted));
            return result;
        }
        public long AddIfNew(JournalMessage message) => AddWithOutcome(message).Id;
        public IReadOnlyList<JournalMessage> GetAll() => inner.GetAll();
        public IReadOnlyList<JournalMessage> GetRecentForSession(long sessionId, int limit) => inner.GetRecentForSession(sessionId, limit);
        public void AssociateRecipient(long id, string recipient) => inner.AssociateRecipient(id, recipient);
        public int DeleteBefore(DateTimeOffset cutoff) => inner.DeleteBefore(cutoff);
        public int DeleteAll() => inner.DeleteAll();
        public bool NeedsFreshCaptureBaseline() => inner.NeedsFreshCaptureBaseline();
    }
}
