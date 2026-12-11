using System.Drawing;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private const int LabelAuditRounds = 900;
    private static string SustainedLabel(int round) => $"round {round:D2}";

    private sealed record LabelReading(int SourceIndex, string Expected, string PngHash, string RawOcr,
        string Recognized, string? Parsed, DateTimeOffset ObservedAt);
    private sealed record LabelResult(LabelReading Source, string[] StoredBodies);

    private static async Task AuditSustainedLabelsAsync(string ocrFolder, string outputPath)
    {
        var directory = Directory.CreateTempSubdirectory("tfm-label-audit-");
        try
        {
            using var database = new SqliteDatabase(Path.Combine(directory.FullName, "fixture.db"));
            var store = new SqliteJournalStore(database);
            var sessions = new GameSessionService(new SqliteGameSessionStore(database));
            sessions.StartSession();
            var settings = new FakeSettings { Value = AuthorizedSettings() };
            var recognition = new JournalRecognitionFake();
            var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, new SustainedFixture(LabelAuditRounds,
                System.Diagnostics.Stopwatch.StartNew()), recognition, store);
            var parser = new ChatMessageParser();
            var readings = new List<LabelReading>(LabelAuditRounds);
            await recorder.StartAsync();
            try
            {
                for (var index = 0; index < LabelAuditRounds; index++)
                {
                    var expected = SustainedLabel(index);
                    var png = RenderGameplayText($"[Room] [Fixture] {expected}", false);
                    // Use the original bytes and the production TSV configuration.
                    var tsv = await ReadBenchmarkTsvAsync(png, ocrFolder, 6);
                    using var stream = new MemoryStream(png, writable: false);
                    using var image = new Bitmap(stream);
                    var result = RoomOcrLayout.Read(tsv, image, CancellationToken.None);
                    var at = DateTimeOffset.UnixEpoch.AddSeconds(index * 2);
                    var parsed = parser.Parse(result.Text, at, allowUnverifiedContinuation: true, roomRows: result.RoomRows)
                        .Messages.SingleOrDefault(row => row.Status == ParsingStatus.Parsed);
                    readings.Add(new(index, expected, Convert.ToHexString(SHA256.HashData(png)),
                        RawTsvTranscript(tsv), result.Text, parsed?.Message, at));
                    recognition.Emit(new RecognitionDiagnostic(result.Text, TimeSpan.Zero, null, png, at,
                        CapturePerformed: true, RecognitionPerformed: true, RoomRows: result.RoomRows));
                    if ((index + 1) % 150 == 0) Console.WriteLine($"Traced {index + 1}/{LabelAuditRounds} distinct source labels.");
                }
            }
            finally { await recorder.StopAsync(); }

            var stored = store.GetAll();
            var savedBySource = stored.ToLookup(row => row.ObservedAt);
            var results = readings.Select(item => new LabelResult(item,
                savedBySource[item.ObservedAt].Select(row => row.Message).ToArray())).ToArray();
            var mismatches = results.Where(result => result.StoredBodies is not [var body] || body != result.Source.Expected).ToArray();
            var repeated = results.SelectMany(result => result.StoredBodies.Select(body => (result.Source.SourceIndex, Body: body)))
                .GroupBy(item => item.Body).Where(group => group.Count() > 1)
                .Select(group => new { Body = group.Key, SourceIndexes = group.Select(item => item.SourceIndex).ToArray() }).ToArray();
            using var command = database.Connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check";
            var integrity = (string?)command.ExecuteScalar();
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            var validNumericLabels = stored.Select(row => Regex.Match(row.Message, @"^round (\d+)$").Groups[1].Value)
                .Where(value => int.TryParse(value, out var index) && index >= 0 && index < LabelAuditRounds).ToArray();
            var storageMismatches = results.Count(result => result.StoredBodies is not [var body] || body != result.Source.Parsed);
            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(new
            {
                expected = LabelAuditRounds, distinctImages = readings.Select(item => item.PngHash).Distinct().Count(),
                saved = stored.Count, exactSourceMatches = results.Length - mismatches.Length,
                distinctNumericLabels = validNumericLabels.Distinct().Count(),
                repeatedNumericLabels = validNumericLabels.Length - validNumericLabels.Distinct().Count(),
                outsideLabelFormat = stored.Count - validNumericLabels.Length, integrity, storageMismatches,
                unmatchedSourceTimestamps = stored.Count - results.Sum(result => result.StoredBodies.Length),
                repeated, mismatches, readings = results
            }, new JsonSerializerOptions { WriteIndented = true }));
            Check(integrity == "ok" && storageMismatches == 0 && stored.Count == LabelAuditRounds,
                "Every fictional source crop has one persisted row with the exact parser body; SQLite integrity passes");
            Console.WriteLine($"Trace: {stored.Count} rows, {mismatches.Length} source-label mismatches, {storageMismatches} storage mismatches.");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }
}
