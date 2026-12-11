using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private sealed record RecoveryLine(string Sender, string Body, bool Private = false);
    private sealed record RecoveryFrame(int TimeMs, RecoveryLine[] Visible, int[] Omitted,
        string? DeleteBody = null, bool Browsing = false, bool Paused = false);
    private sealed record RecoveryCase(string Name, RecoveryFrame[] Frames, RecoveryLine[] Expected, int Recoverable,
        int MinimumReviews = 0);
    private sealed record RecoveryResult(string Case, bool Experiment, int Expected, int Matched,
        int Recovered, int FalseRecoveries, int Duplicates, int Reviews, int Frames, int TimedEstimates);
    private sealed record RecoveryProfile(string Mode, double Seconds, double CpuMs, long PeakWorkingSetBytes,
        long PeakPrivateBytes, RecoveryResult[] Results);

    private static async Task MeasureAutomaticRecoveryAsync(string output, string? mode)
    {
        Directory.CreateDirectory(output);
        var cases = new[] { 100, 250, 500, 1000 }.Select(interval => BurstCase(interval, dropout: true))
            .Append(BurstCase(100, dropout: false)).Concat(BoundaryCases()).ToArray();
        if (mode is not null)
        {
            if (mode is not ("baseline" or "experiment")) throw new ArgumentException("Choose baseline or experiment.");
            var profile = await ProfileAsync(mode == "experiment");
            await File.WriteAllTextAsync(Path.Combine(output, mode + "-resources.json"),
                JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        var baseline = await ProfileAsync(false);
        var experiment = await ProfileAsync(true);
        await File.WriteAllTextAsync(Path.Combine(output, "automatic-recovery.json"),
            JsonSerializer.Serialize(new { Baseline = baseline, Experiment = experiment }, new JsonSerializerOptions { WriteIndented = true }));

        for (var index = 0; index < cases.Length; index++)
        {
            var spec = cases[index];
            var before = baseline.Results[index];
            var after = experiment.Results[index];
            Console.WriteLine($"{spec.Name}: saved {before.Matched}/{before.Expected} -> {after.Matched}/{after.Expected}, " +
                $"recovered {after.Recovered}, false {after.FalseRecoveries}, duplicates {after.Duplicates}, review {after.Reviews}");
            Check(after.Recovered == spec.Recoverable && after.Matched == before.Matched + spec.Recoverable &&
                after.FalseRecoveries == 0 && after.Duplicates == 0 && after.Reviews >= spec.MinimumReviews,
                spec.Name + " preserves order, privacy, and occurrence counts");
        }
        Check(experiment.Results.Any(result => result.Recovered > 0 && result.TimedEstimates == 0),
            "same-time anchors can preserve order without claiming an estimated time");
        Check(experiment.Results.Any(result => result.TimedEstimates > 0),
            "distinct close anchor observations can support a separately labeled estimate");

        async Task<RecoveryProfile> ProfileAsync(bool enabled)
        {
            const int repeats = 6;
            await ReplayRecoveryAsync(cases[0], enabled);
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            var timer = Stopwatch.StartNew();
            var peakWorking = process.WorkingSet64;
            var peakPrivate = process.PrivateMemorySize64;
            var results = new RecoveryResult[cases.Length];
            for (var pass = 0; pass < repeats; pass++)
            {
                for (var index = 0; index < cases.Length; index++)
                {
                    results[index] = await ReplayRecoveryAsync(cases[index], enabled);
                    process.Refresh();
                    peakWorking = Math.Max(peakWorking, process.WorkingSet64);
                    peakPrivate = Math.Max(peakPrivate, process.PrivateMemorySize64);
                }
            }
            process.Refresh();
            var profile = new RecoveryProfile(enabled ? "reconciliation" : "current recorder",
                timer.Elapsed.TotalSeconds, (process.TotalProcessorTime - cpu).TotalMilliseconds, peakWorking, peakPrivate, results);
            Console.WriteLine($"{profile.Mode}, {repeats} passes: {profile.Seconds:F3}s wall, {profile.CpuMs:F0}ms process CPU, " +
                $"{profile.PeakWorkingSetBytes / 1048576d:F1} MiB working set, {profile.PeakPrivateBytes / 1048576d:F1} MiB private");
            return profile;
        }
    }

    private static RecoveryCase BurstCase(int interval, bool dropout)
    {
        RecoveryLine[] initial = [new("Fiction", "initial view"), new("North", "gate opened")];
        RecoveryLine[] burst =
        [
            new("Fiction", "left anchor"), new("Fiction", "same again"), new("Fiction", "same again"),
            new("Tess", "right anchor"), new("North", "third player"), new("Tess", "end of burst")
        ];
        RecoveryLine[] tail = [new("Tess", "first live confirmation"), new("North", "second live confirmation")];
        const int captureInterval = 750;
        var lastSubmission = 50 + (burst.Length - 1) * interval;
        var endOfBurst = (lastSubmission + captureInterval - 1) / captureInterval * captureInterval;
        var frames = new List<RecoveryFrame> { new(0, initial, []) };
        for (var time = captureInterval; time <= endOfBurst; time += captureInterval)
        {
            var count = Math.Min(burst.Length, (time - 50) / interval + 1);
            var omissions = dropout ? new[] { 3, 4 }.Where(index => index < initial.Length + count).ToArray() : [];
            frames.Add(new(time, [.. initial, .. burst.Take(count)], omissions));
        }
        frames.Add(new(endOfBurst + captureInterval, [.. initial, .. burst, tail[0]], []));
        frames.Add(new(endOfBurst + 2 * captureInterval, [.. initial, .. burst, .. tail], []));
        frames.Add(new(endOfBurst + 3 * captureInterval, [.. initial, .. burst, .. tail], []));
        return new($"{interval} ms, {(dropout ? "two identical OCR dropouts" : "no dropout")}",
            frames.ToArray(), [.. burst, .. tail], dropout ? 2 : 0);
    }

    private static IEnumerable<RecoveryCase> BoundaryCases()
    {
        RecoveryLine a = new("Fiction", "initial marker");
        RecoveryLine b = new("Tess", "initial gate");
        RecoveryLine left = new("Fiction", "left anchor");
        RecoveryLine right = new("Tess", "right anchor");
        RecoveryLine gap = new("Fiction", "candidate");
        RecoveryLine tail = new("Tess", "first live tail");
        RecoveryLine end = new("North", "second live tail");
        RecoveryLine historical = new("North", "earlier scrollback");
        RecoveryLine whisper = new("Fiction", "private only", Private: true);
        RecoveryLine alternate = new("Fiction", "alternate OCR");
        RecoveryLine extra = new("North", "later live marker");
        RecoveryLine final = new("North", "last live marker");
        yield return new("Deliberate deletion remains deleted",
            [new(0, [a,b], []), new(750, [a,b,left,gap,right], []),
             new(1500,[a,b,left,gap,right,tail], [], DeleteBody: gap.Body), new(2250,[a,b,left,gap,right,tail,end], [])],
            [left,right,tail,end], 0);
        yield return new("Matching occurrence outside the gap requires review",
            [new(0, [a,b], []), new(750, [a,b,gap,left,gap,right], [4]),
             new(1500,[a,b,gap,left,gap,right,tail], []), new(2250,[a,b,gap,left,gap,right,tail,end], [])],
            [gap,left,gap,right,tail,end], 0, MinimumReviews: 1);
        yield return new("Reverse scrolling stays out of storage",
            [new(0, [a,b], []), new(750,[a,b,left,right], []),
             new(1500,[historical,a,b,left,gap,right], [], Browsing: true),
             new(2250,[historical,a,b,left,gap,right,end], [], Browsing: true)],
            [left,right], 0);
        yield return new("Disabled private channel stays out of storage",
            [new(0,[a,b], []), new(750,[a,b,left,whisper,right], [3]),
             new(1500,[a,b,left,whisper,right,tail], []), new(2250,[a,b,left,whisper,right,tail,end], [])],
            [left,right,tail,end], 0);
        yield return new("Pause invalidates pending recovery",
            [new(0,[a,b], []), new(750,[a,b,left,gap,right], [3]),
             new(1500,[a,b,left,gap,right,tail], []),
             new(2250,[a,b,left,gap,right,tail,end], [], Paused: true)],
            [left,right,tail], 0);
        yield return new("OCR disagreement requires review",
            [new(0,[a,b], []), new(750,[a,b,left,gap,right], [3]),
             new(1500,[a,b,left,alternate,right,tail], []), new(2250,[a,b,left,gap,right,tail,end], [])],
            [left,gap,right,tail,end], 0, MinimumReviews: 1);
        yield return new("Later disagreement cannot partially rewrite an accepted gap",
            [new(0,[a,b], []), new(750,[a,b,left,alternate,gap,right], [3,4]),
             new(1500,[a,b,left,alternate,gap,right,tail], [3]), new(2250,[a,b,left,alternate,gap,right,tail,end], [3]),
             new(3000,[a,b,left,alternate,gap,right,tail,end,extra], []),
             new(3750,[a,b,left,alternate,gap,right,tail,end,extra,final], [])],
            [left,gap,right,tail,end,extra,final], 1, MinimumReviews: 1);
        yield return new("Message outside every sampled viewport cannot be recovered",
            [new(0,[a,b], []), new(750,[a,b,left,right], []),
             new(1500,[a,b,left,right,tail], []), new(2250,[a,b,left,right,tail,end], [])],
            [left,gap,right,tail,end], 0);
    }

    private static async Task<RecoveryResult> ReplayRecoveryAsync(RecoveryCase spec, bool enabled)
    {
        var folder = Directory.CreateTempSubdirectory("tfm-recovery-fixture-");
        try
        {
            using var database = new SqliteDatabase(Path.Combine(folder.FullName, "fictional.db"));
            var store = new SqliteJournalStore(database);
            var sessions = new GameSessionService(new SqliteGameSessionStore(database));
            var session = sessions.StartSession(DateTimeOffset.UnixEpoch);
            var recognition = new JournalRecognitionFake();
            var settings = new FakeSettings { Value = AuthorizedSettings() };
            var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, new PositionedCapture(), recognition, store);
            var experiment = enabled ? new RecoveryExperiment(database.Connection) : null;
            experiment?.Initialize([]);
            await recorder.StartAsync();
            var seen = new HashSet<long>();
            try
            {
                foreach (var frame in spec.Frames)
                {
                    if (frame.DeleteBody is { } body) store.DeleteMessage(store.GetAll().Single(row => row.Message == body).Id);
                    settings.Value = settings.Value with { IsPaused = frame.Paused };
                    var diagnostic = Diagnostic(frame);
                    recognition.Emit(diagnostic);
                    var journal = store.GetAll();
                    var appendedLiveTail = recorder.State == JournalRunState.Recording &&
                        journal.Any(row => !seen.Contains(row.Id)) && !frame.Browsing;
                    experiment?.Observe(diagnostic, settings.Value, session.Id, journal, appendedLiveTail);
                    seen = journal.Select(row => row.Id).ToHashSet();
                }
            }
            finally { await recorder.StopAsync(); }

            var used = new bool[spec.Expected.Length];
            var actual = new List<RecoveryLine>();
            var falseRecoveries = 0;
            var duplicates = 0;
            var estimates = 0;
            using var command = database.Connection.CreateCommand();
            command.CommandText = enabled ? """
                SELECT Sender, Body, Recovered, EstimatedAt FROM (
                  SELECT Id AS Anchor, 0 AS Ordinal, Sender, Message AS Body, 0 AS Recovered, NULL AS EstimatedAt FROM JournalMessages
                  UNION ALL
                  SELECT OlderId, Ordinal, Sender, Body, 1, EstimatedAt FROM ExperimentalRecovery
                ) ORDER BY Anchor, Ordinal
                """ : "SELECT Sender,Message,0,NULL FROM JournalMessages ORDER BY Id";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var identity = new RecoveryLine(reader.IsDBNull(0) ? "" : reader.GetString(0), reader.GetString(1));
                actual.Add(identity);
                var match = Enumerable.Range(0, spec.Expected.Length).FirstOrDefault(index => !used[index] && spec.Expected[index] == identity, -1);
                if (match >= 0) used[match] = true;
                else
                {
                    if (reader.GetInt32(2) != 0) falseRecoveries++;
                    if (spec.Expected.Contains(identity)) duplicates++;
                }
                if (!reader.IsDBNull(3)) estimates++;
            }
            if (enabled && (actual.Count != used.Count(value => value) || !actual.SequenceEqual(spec.Expected.Where((_, index) => used[index]))))
                throw new InvalidOperationException("Unexpected journal ordering or unauthorized rows in " + spec.Name);
            return new(spec.Name, enabled, spec.Expected.Length, used.Count(value => value),
                experiment?.RecoveredCount ?? 0, falseRecoveries, duplicates, experiment?.ReviewCount ?? 0, spec.Frames.Length, estimates);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    private static RecognitionDiagnostic Diagnostic(RecoveryFrame frame)
    {
        var lines = new List<string>();
        var headers = new HashSet<int>();
        var positions = new Dictionary<int, ChatRowPosition>();
        var visual = new Dictionary<int, RoomRowVisual>();
        var textPositions = new List<ChatRowPosition>();
        for (var index = 0; index < frame.Visible.Length; index++)
        {
            var position = new ChatRowPosition(8 + 20 * index, 14, 450, 270);
            textPositions.Add(position);
            if (frame.Omitted.Contains(index)) continue;
            var row = frame.Visible[index];
            positions.Add(lines.Count, position);
            if (!row.Private)
            {
                headers.Add(lines.Count);
                visual.Add(lines.Count, new(position.Top, 14, 450, (ulong)row.Body.Length));
            }
            lines.Add(row.Private ? $"> [{row.Sender}] [OwnAccount] {row.Body}" : $"[{row.Sender}] {row.Body}");
        }
        // The fixture supplies an immutable stand-in for crop identity. Identical visible rows have identical bytes.
        var crop = Encoding.UTF8.GetBytes(string.Join('\n', frame.Visible.Select(row => $"{row.Sender}|{row.Body}|{row.Private}")));
        return new(string.Join('\n', lines), TimeSpan.Zero, null, crop, DateTimeOffset.UnixEpoch.AddMilliseconds(frame.TimeMs),
            CapturePerformed: true, RecognitionPerformed: true, RoomRows: new(headers, new HashSet<int>(), visual, positions, textPositions));
    }
}
