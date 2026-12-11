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
    private sealed class SustainedFixture(byte[][] frames, Stopwatch clock) : IAutomaticChatRegionCapture
    {
        public bool IsGameAvailable => true;
        public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(frames[Math.Min(frames.Length - 1, (int)(clock.Elapsed.TotalSeconds / 2))]);
        }
        public async Task<byte[]?> CaptureChatAsync(CancellationToken token) =>
            await CaptureAsync(new ChatRegion(0, 0, 1, 1), token);
    }

    private static async Task MeasureSustainedFixtureAsync(string ocrFolder, string outputPath)
    {
        const int seconds = 60;
        var frames = Enumerable.Range(0, seconds / 2)
            .Select(number => RenderGameplayText($"[Room] [Fixture] round {number:D2}", false)).ToArray();
        var dir = Directory.CreateTempSubdirectory("tfm-sustained-fixture-");
        try
        {
            using var database = new SqliteDatabase(Path.Combine(dir.FullName, "disposable.db"));
            var store = new SqliteJournalStore(database);
            var settings = new FakeSettings { Value = AuthorizedSettings() };
            var sessions = new GameSessionService(new SqliteGameSessionStore(database));
            sessions.StartSession();
            var clock = new Stopwatch();
            var capture = new SustainedFixture(frames, clock);
            var ocrLatencies = new System.Collections.Concurrent.ConcurrentQueue<double>();
            var engine = new TesseractOcrEngine(ocrFolder, (ms, success) => { if (success) ocrLatencies.Enqueue(ms); });
            var recognition = new ChatRecognitionService(settings, capture, engine);
            var commitLatencies = new System.Collections.Concurrent.ConcurrentQueue<double>();
            var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, capture, recognition, store,
                (_, _, ms) => commitLatencies.Enqueue(ms));
            var samples = new List<(double Elapsed, double Cpu, long Rams, long Peak, long Disk)>();
            using var process = Process.GetCurrentProcess();
            clock.Start();
            await recorder.StartAsync();
            try
            {
                do
                {
                    process.Refresh();
                    samples.Add((clock.Elapsed.TotalMilliseconds, process.TotalProcessorTime.TotalMilliseconds,
                        process.WorkingSet64, process.PeakWorkingSet64, new FileInfo(database.Path).Length));
                    await Task.Delay(1000);
                } while (clock.Elapsed.TotalSeconds < seconds);
            }
            finally { await recorder.StopAsync(); }
            var rows = store.GetAll();
            var rounds = rows.Select(row => Regex.Match(row.Message, @"^round (\d\d)$").Groups[1].Value)
                .Where(value => value.Length != 0).ToArray();
            var cpu = samples.Zip(samples.Skip(1),
                (first, second) => 100 * (second.Cpu - first.Cpu) / (second.Elapsed - first.Elapsed) / Environment.ProcessorCount).ToArray();
            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(new
            {
                expected = frames.Length, durationMs = clock.Elapsed.TotalMilliseconds, samples = samples.Count,
                machineCpuMeanPercent = 100 * (samples[^1].Cpu - samples[0].Cpu) /
                    (samples[^1].Elapsed - samples[0].Elapsed) / Environment.ProcessorCount,
                machineCpuSamplePeakPercent = cpu.Max(), meanWorkingSetBytes = samples.Average(s => s.Rams),
                peakWorkingSetBytes = samples.Max(s => s.Peak), maximumDbBytes = samples.Max(s => s.Disk),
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
