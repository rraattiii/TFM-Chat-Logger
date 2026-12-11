using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private sealed class SustainedFixture(int rounds, Stopwatch clock) : IAutomaticChatRegionCapture
    {
        private int _last = -1;
        private byte[]? _frame;
        public bool IsGameAvailable => true;
        public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var index = Math.Min(rounds - 1, (int)(clock.Elapsed.TotalSeconds / 2));
            if (_last != index)
            {
                _frame = RenderGameplayText($"[Room] [Fixture] {SustainedLabel(index)}", false);
                _last = index;
            }
            return Task.FromResult(_frame!);
        }
        public async Task<byte[]?> CaptureChatAsync(CancellationToken token) =>
            await CaptureAsync(new ChatRegion(0, 0, 1, 1), token);
    }

    private static async Task MeasureSustainedFixtureAsync(string ocrFolder, string outputPath, int seconds = 60)
    {
        var roundsExpected = (seconds + 1) / 2;
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var dir = Directory.CreateTempSubdirectory("tfm-sustained-fixture-");
        try
        {
            using var database = new SqliteDatabase(Path.Combine(dir.FullName, "disposable.db"));
            var store = new SqliteJournalStore(database);
            var settings = new FakeSettings { Value = AuthorizedSettings() };
            var sessions = new GameSessionService(new SqliteGameSessionStore(database));
            sessions.StartSession();
            var clock = new Stopwatch();
            var capture = new SustainedFixture(roundsExpected, clock);
            var ocrLatencies = new System.Collections.Concurrent.ConcurrentQueue<double>();
            var failures = 0;
            var engine = new TesseractOcrEngine(ocrFolder, (ms, success) =>
            {
                if (success) ocrLatencies.Enqueue(ms);
                else Interlocked.Increment(ref failures);
            });
            var recognition = new ChatRecognitionService(settings, capture, engine);
            var commitLatencies = new System.Collections.Concurrent.ConcurrentQueue<double>();
            var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, capture, recognition, store,
                (_, _, ms) => commitLatencies.Enqueue(ms));
            var samples = new List<(double Elapsed, double Cpu, long Rams, long Peak, long PrivateBytes, int Handles, int Threads, long Disk)>();
            using var process = Process.GetCurrentProcess();
            using var progress = new StreamWriter(Path.ChangeExtension(outputPath, ".samples.jsonl")) { AutoFlush = true };
            var minute = -1;
            clock.Start();
            await recorder.StartAsync();
            try
            {
                do
                {
                    process.Refresh();
                    var sample = (Elapsed: clock.Elapsed.TotalMilliseconds, Cpu: process.TotalProcessorTime.TotalMilliseconds,
                        Rams: process.WorkingSet64, Peak: process.PeakWorkingSet64, PrivateBytes: process.PrivateMemorySize64,
                        Handles: process.HandleCount, Threads: process.Threads.Count, Disk: new FileInfo(database.Path).Length);
                    samples.Add(sample);
                    await progress.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        sample.Elapsed, sample.Cpu, sample.Rams, sample.Peak, sample.PrivateBytes, sample.Handles,
                        sample.Threads, sample.Disk, recorder.Diagnostics.CaptureCount, recorder.Diagnostics.SavedMessageCount,
                        ocr = ocrLatencies.Count, failures = Volatile.Read(ref failures)
                    }));
                    var elapsedMinute = (int)clock.Elapsed.TotalMinutes;
                    if (elapsedMinute != minute)
                    {
                        minute = elapsedMinute;
                        Console.WriteLine($"Minute {minute}: {ocrLatencies.Count} OCR calls, {recorder.Diagnostics.SavedMessageCount} saves");
                    }
                    await Task.Delay(1000);
                } while (clock.Elapsed.TotalSeconds < seconds);
            }
            finally { await recorder.StopAsync(); }
            var rows = store.GetAll();
            var rounds = rows.Select(row => Regex.Match(row.Message, @"^round (\d+)$").Groups[1].Value)
                .Where(value => int.TryParse(value, out var index) && index >= 0 && index < roundsExpected).ToArray();
            using var command = database.Connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check";
            var integrity = (string?)command.ExecuteScalar();
            command.CommandText = "SELECT COUNT(*) FROM pragma_foreign_key_check";
            var foreignKeyErrors = (long)command.ExecuteScalar()!;
            var cpu = samples.Zip(samples.Skip(1),
                (first, second) => 100 * (second.Cpu - first.Cpu) / (second.Elapsed - first.Elapsed) / Environment.ProcessorCount).ToArray();
            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(new
            {
                expected = roundsExpected, targetSeconds = seconds, durationMs = clock.Elapsed.TotalMilliseconds, samples = samples.Count,
                machineCpuMeanPercent = 100 * (samples[^1].Cpu - samples[0].Cpu) /
                    (samples[^1].Elapsed - samples[0].Elapsed) / Environment.ProcessorCount,
                machineCpuSamplePeakPercent = cpu.Max(), meanWorkingSetBytes = samples.Average(s => s.Rams),
                peakWorkingSetBytes = samples.Max(s => s.Peak), finalWorkingSetBytes = samples[^1].Rams,
                warmedPrivateBytes = samples.First(s => s.Elapsed >= Math.Min(90000, seconds * 500)).PrivateBytes,
                peakPrivateBytes = samples.Max(s => s.PrivateBytes), finalPrivateBytes = samples[^1].PrivateBytes,
                peakHandles = samples.Max(s => s.Handles), peakThreads = samples.Max(s => s.Threads),
                maximumDbBytes = samples.Max(s => s.Disk), integrity, foreignKeyErrors, ocrFailures = failures,
                saved = rows.Count, exactUniqueRounds = rounds.Distinct().Count(), extraExactDuplicates = rounds.Length - rounds.Distinct().Count(),
                diagnostics = recorder.Diagnostics,
                ocrLatency = Latency(ocrLatencies.ToArray()), captureToSaveLatency = Latency(commitLatencies.ToArray())
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { SqliteConnection.ClearAllPools(); dir.Delete(recursive: true); }
    }

    private static object Latency(double[] values) => new
    {
        samples = values.Length, meanMs = values.Length == 0 ? (double?)null : values.Average(),
        maxMs = values.Length == 0 ? (double?)null : values.Max(),
        firstMs = values.Length == 0 ? (double?)null : values[0]
    };
}
