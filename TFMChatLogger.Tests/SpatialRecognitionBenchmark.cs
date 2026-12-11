using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private enum ViewKind { Live, History, Unconfirmed }
    private sealed record SpatialShot(int Inset, RenderedLine[] Rows, ViewKind Kind = ViewKind.Live,
        string[]? Drop = null);
    private sealed record SpatialSequence(string Name, Layout Layout, SpatialShot[] Shots, string[] ExpectedIds, bool Border = false);
    private sealed record SpatialSample(int Frame, ViewKind Kind, string State, bool Ocr, string? Error, int? InkBands,
        double Milliseconds, double HostCpuMs, double? WorkerCpuMs, double HostMiB, double? WorkerMiB,
        string[] ParsedRows, string? Rejection, string CropSha256);
    private sealed record SpatialScore(string Sequence, int Expected, int Missed, int Duplicates,
        int FalseHolds, int Backfills, int Unauthorized, int Unmatched, int Usernames, int BodyEdits, int BodyCharacters,
        int Repeats, int WordConfidences, IReadOnlyList<string> MissingIds, IReadOnlyList<string> MatchedIds,
        IReadOnlyList<SpatialSample> Samples);

    private static IEnumerable<SpatialSequence> SpatialValidationSequences()
    {
        var standard = new Layout("spatial-windowed", 1280, 720, 720, 25, "Tahoma", .56);
        var tall = new Layout("spatial-expanded", 1536, 864, 864, 18.75f, "Verdana", .53, .116);
        RenderedLine Line(string marker, string name, string body, string? id = null,
            BenchmarkStyle style = BenchmarkStyle.Room) =>
            new(new(id ?? marker, marker, name, marker + " " + body, ChatChannel.Room), $"[{name}]", style);

        var a = Line("CEDAR", "Mira", "follow the bridge");
        var b = Line("JUNIPER", "Milo", "wait near spawn");
        var c = Line("WILLOW", "Tern", "the route is clear!");
        var repeatOne = Line("COPPER", "Reed", "same again.", id: "repeat-first");
        var repeatTwo = Line("COPPER", "Reed", "same again.", id: "repeat-second");
        var later = Line("MAPLE", "Term", "new compass, right?");
        yield return new("ordinary-and-identical-submissions", standard,
        [
            new(64, [a, b, c]),
            new(36, [a, b, c, repeatOne]),
            new(8, [a, b, c, repeatOne, repeatTwo]),
            new(8, [a, b, c, repeatOne, repeatTwo]),
            new(8, [b, c, repeatOne, repeatTwo, later])
        ], ["repeat-first", "repeat-second", "MAPLE"]);

        var first = Line("LANTERN", "Faye", "first arrival in cyan", style: BenchmarkStyle.ShamanCyan);
        var lost = Line("PINE", "Finn", "this line disappears from OCR");
        var third = Line("BRIDGE", "Faye", "reading returns cleanly");
        var fourth = Line("RIVER", "Finn", "whole OCR frame was empty");
        var fifth = Line("ISLAND", "Tern", "this line restores the read");
        yield return new("partial-and-empty-ocr", standard,
        [
            new(64, [a, b, c]),
            new(36, [a, b, c, first], Drop: ["CEDAR", "JUNIPER", "WILLOW"]),
            new(8, [a, b, c, first, lost], Drop: ["PINE"]),
            new(8, [b, c, first, lost, third]),
            new(8, [c, first, lost, third, fourth], Drop: ["*"]),
            new(8, [first, lost, third, fourth, fifth])
        ], ["LANTERN", "PINE", "BRIDGE", "RIVER", "ISLAND"]);

        var earlier = Line("QUARRY", "Iris", "older fixture message");
        var oldest = Line("HARBOR", "Alex", "older than the first scroll");
        var whileBrowsing = Line("POND", "Moss", "arrived during history browsing");
        yield return new("reverse-rapid-scroll-and-return", standard,
        [
            new(64, [a, b, c]),
            new(64, [earlier, a, b, c], ViewKind.History),
            new(64, [oldest, earlier, a, b], ViewKind.History),
            new(64, [earlier, a, b, c], ViewKind.History),
            new(64, [earlier, a, b, c, whileBrowsing], ViewKind.History),
            new(64, [a, b, c]),
            new(8, [a, b, c, whileBrowsing, later])
        ], ["POND", "MAPLE"]);

        var room = new RenderedLine(new("room", "room", null, "You just entered room [#orchard].", null, System: true),
            "", BenchmarkStyle.System);
        var disjointOne = Line("FIELD", "Lune", "the previous room is gone");
        var disjointTwo = Line("GLASS", "Luna", "arrived after a full view swap");
        yield return new("continuous-and-disjoint-room-transition", standard,
        [
            new(64, [a, b, c]),
            new(36, [b, c, room, later]),
            new(36, [c, room, later, third]),
            new(64, [oldest, disjointOne, disjointTwo], ViewKind.Unconfirmed)
        ], ["MAPLE", "BRIDGE", "GLASS"]);

        var privateLine = new RenderedLine(new("private", "SAPPHIRE", "Perch", "SAPPHIRE fictional whisper",
            ChatChannel.Whisper, Private: true), "> [Perch] [Mira]", BenchmarkStyle.Incoming);
        var privateLookalike = new RenderedLine(new("ambiguous", "PEARL", "Tern", "PEARL uncertain channel",
            null, Private: true), "[Tern]", BenchmarkStyle.DamagedWhisper);
        var wrap = Line("MARBLE", "Term", "if the bridge is busy we can wait near the stairs and follow the longer path " +
            "so everyone gets a chance to cross safely before the end of the round.");
        yield return new("wrapped-rows-and-private-gates", tall,
        [
            new(63, [a, b, c]),
            new(21, [a, b, c, privateLine, privateLookalike]),
            new(0, [b, c, privateLine, privateLookalike, wrap]),
            new(0, [c, privateLine, privateLookalike, wrap, later])
        ], ["MARBLE", "MAPLE"], Border: true);
    }

    private static async Task MeasureSpatialRecognitionAsync(string ocrFolder, string outputPath, bool spatial, bool controlled)
    {
        var scores = new List<SpatialScore>();
        var engine = new TesseractOcrEngine(ocrFolder, spatialExperiment: spatial);
        var parser = new ChatMessageParser();
        foreach (var sequence in SpatialValidationSequences())
        {
            // A fixture still uses the production parser, history gate, privacy
            // checks and SQLite writer. Its client image and clock are fictional.
            var folder = Directory.CreateTempSubdirectory("tfm-spatial-fixture-");
            try
            {
                using var database = new SqliteDatabase(Path.Combine(folder.FullName, "fixture.db"));
                var storage = new SqliteJournalStore(database);
                var sessions = new GameSessionService(new SqliteGameSessionStore(database));
                if (sessions.StartSession().Id <= 0) throw new InvalidOperationException("No fixture session.");
                var recognition = new JournalRecognitionFake();
                var settings = new FakeSettings { Value = AuthorizedSettings() with { RecordPrivate = false } };
                var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, new PositionedCapture(),
                    recognition, storage, spatialExperiment: spatial);
                var samples = new List<SpatialSample>();
                var confidenceFields = 0;
                byte[]? last = null;
                await recorder.StartAsync();
                try
                {
                    for (var i = 0; i < sequence.Shots.Length; i++)
                    {
                        var shot = sequence.Shots[i];
                        using var image = PaintBenchmark(sequence.Name, sequence.Layout, shot.Rows, sequence.Border, shot.Inset);
                        var cropHash = "";
                        var outcome = await MeasureBenchmarkAsync(ocrFolder, async () =>
                        {
                            // Use the same message-list annotation for both recognition paths.
                            // Native capture/automatic panel selection have separate regressions.
                            var cropBounds = image.TrustedCrop ?? throw new InvalidOperationException("Missing fixture crop.");
                            if (image.Composer is not { } composer || cropBounds.IntersectsWith(composer))
                                throw new InvalidOperationException("Fixture crop reaches the composer.");
                            using var crop = image.Client.Clone(cropBounds, PixelFormat.Format32bppRgb);
                            var png = Png(crop);
                            cropHash = Convert.ToHexString(SHA256.HashData(png));
                            if (last is not null && last.AsSpan().SequenceEqual(png))
                                return new("", new("", new(new HashSet<int>(), new HashSet<int>())), 0, 0);
                            last = png;
                            var recognized = controlled
                                ? ControlledSpatialRead(crop, image, shot, sequence.Layout.FontSize, spatial)
                                : await engine.RecognizeJournalAsync(png, CancellationToken.None);
                            if (ContainsPossibleDraft(recognized.Text))
                                throw new InvalidOperationException("The composer marker reached OCR.");
                            confidenceFields += recognized.RoomRows.WordReadings?.Values.Sum(words =>
                                words.Count(word => word.Confidence.HasValue)) ?? 0;
                            var input = DropSpatialRows(recognized, shot.Drop);
                            recognition.Emit(input.Text, DateTimeOffset.UnixEpoch.AddSeconds(i), roomRows: input.RoomRows);
                            return new(recognized.Text, input, controlled ? 0 : 1, input.RoomRows.InkFrame?.Bands.Count ?? 0);
                        });
                        if (outcome.Error is not null)
                            throw new InvalidOperationException($"{sequence.Name}, frame {i + 1}: {outcome.Error}");
                        samples.Add(new(i, shot.Kind, recorder.State.ToString(), outcome.Reading?.Calls == 1, outcome.Error,
                            spatial ? outcome.Reading?.Classified.RoomRows.InkFrame?.Bands.Count : null,
                            outcome.Milliseconds, outcome.HostCpuMs, outcome.SampledWorkerCpuMs,
                            outcome.PeakHostMiB, outcome.PeakOcrMiB,
                            outcome.Reading is { RawText.Length: > 0 } read
                                ? parser.Parse(read.Classified.Text, DateTimeOffset.UnixEpoch,
                                    allowUnverifiedContinuation: false, read.Classified.RoomRows).Messages.Select(row =>
                                    $"{row.Position?.Top}: {row.Channel} {row.Username} {row.Message}").ToArray()
                                : [], recorder.Diagnostics.LastRejectionReason, cropHash));
                    }
                    var score = ScoreSpatialSequence(sequence, samples, storage.GetAll(), confidenceFields);
                    scores.Add(score);
                    Console.WriteLine($"{score.Sequence}: missed {score.Missed}, duplicate saves {score.Duplicates}, " +
                        $"false holds {score.FalseHolds}, backfills {score.Backfills}, unauthorized {score.Unauthorized}, unmatched {score.Unmatched}");
                }
                finally { await recorder.StopAsync(); }
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                folder.Delete(recursive: true);
            }
        }

        var recognizedSamples = scores.SelectMany(score => score.Samples).Where(frame => frame.Ocr).ToArray();
        var elapsed = recognizedSamples.Select(sample => sample.Milliseconds).Order().ToArray();
        var result = new
        {
            Mode = spatial ? "pixel displacement" : "release-candidate viewport",
            Readings = controlled ? "planted text and boxes; dropout injection" : "pinned Tesseract; dropout injection",
            Expected = scores.Sum(score => score.Expected),
            Missed = scores.Sum(score => score.Missed),
            DuplicateSaves = scores.Sum(score => score.Duplicates),
            FalseHistoryHolds = scores.Sum(score => score.FalseHolds),
            HistoricalBackfills = scores.Sum(score => score.Backfills),
            UnauthorizedSaves = scores.Sum(score => score.Unauthorized),
            UnmatchedSaves = scores.Sum(score => score.Unmatched),
            ExactUsernames = scores.Sum(score => score.Usernames),
            BodyCharacterErrorRate = (double)scores.Sum(score => score.BodyEdits) / scores.Sum(score => score.BodyCharacters),
            IdenticalSubmissionsSaved = scores.Sum(score => score.Repeats),
            WordConfidences = scores.Sum(score => score.WordConfidences),
            OcrCalls = recognizedSamples.Length,
            MeanElapsedMs = controlled ? (double?)null : elapsed.Average(),
            P95ElapsedMs = controlled ? (double?)null : elapsed[(int)Math.Ceiling(elapsed.Length * .95) - 1],
            MeanHostCpuMs = controlled ? (double?)null : recognizedSamples.Average(sample => sample.HostCpuMs),
            MeanSampledWorkerCpuMs = controlled ? null : recognizedSamples.Average(sample => sample.WorkerCpuMs),
            PeakHostMiB = controlled ? (double?)null : recognizedSamples.Max(sample => sample.HostMiB),
            PeakWorkerMiB = controlled ? null : recognizedSamples.Max(sample => sample.WorkerMiB),
            Sequences = scores
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = false }).Split(",\"Sequences\"")[0] + "}");
        if (result.HistoricalBackfills != 0 || result.UnauthorizedSaves != 0 || result.UnmatchedSaves != 0)
            throw new InvalidOperationException("The fixture saved historical, unauthorized or unattributed rows.");
    }

    private static JournalOcrResult ControlledSpatialRead(Bitmap crop, VisualCase image, SpatialShot shot, float font, bool spatial)
    {
        var positions = new Dictionary<int, ChatRowPosition>();
        var plantedRoomHeaders = new HashSet<int>();
        var text = new List<string>();
        for (var i = 0; i < shot.Rows.Length; i++)
        {
            var row = shot.Rows[i];
            text.Add((row.Header + " " + row.Expected.Body).Trim());
            if (row.Style is BenchmarkStyle.Room or BenchmarkStyle.ShamanCyan) plantedRoomHeaders.Add(i);
            positions.Add(i, new((int)(image.PlantedTops![i] + font * .2f), (int)(font * .72f), crop.Width, crop.Height));
        }
        return new(string.Join('\n', text), new(plantedRoomHeaders, new HashSet<int>(), Positions: positions,
            InkFrame: spatial ? ChatInkBands.Read(crop, CancellationToken.None) : null));
    }

    private static JournalOcrResult DropSpatialRows(JournalOcrResult result, IReadOnlyList<string>? drop)
    {
        if (drop is null) return result;
        var lines = result.Text.Split('\n');
        var removed = new HashSet<int>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (!drop.Any(marker => marker == "*" || HasMarker(lines[i], marker))) continue;
            removed.Add(i);
            lines[i] = "";
        }
        return result with
        {
            Text = string.Join('\n', lines),
            RoomRows = result.RoomRows with { Positions = result.RoomRows.Positions?.Where(pair => !removed.Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value) }
        };
    }

    private static SpatialScore ScoreSpatialSequence(SpatialSequence sequence, IReadOnlyList<SpatialSample> samples,
        IReadOnlyList<JournalMessage> journal, int words)
    {
        var rows = sequence.Shots.SelectMany(shot => shot.Rows).Select(row => row.Expected).DistinctBy(row => row.Id).ToArray();
        var expected = sequence.ExpectedIds.Select(id => rows.Single(row => row.Id == id)).ToArray();
        var saved = new Dictionary<string, JournalMessage>();
        var duplicates = 0;
        var backfills = 0;
        var unauthorized = 0;
        var unmatched = 0;
        foreach (var item in journal.OrderBy(item => item.Id))
        {
            var frame = (int)(item.ObservedAt - DateTimeOffset.UnixEpoch).TotalSeconds;
            var visible = sequence.Shots[frame].Rows.Select(row => row.Expected)
                .Where(row => StartsWithMarker(item.Message, row.Marker)).ToArray();
            if (item.Channel != ChatChannel.Room || ContainsPossibleDraft(item.Message) ||
                visible.Any(row => row.Private || row.System))
                unauthorized++;
            else if (visible.Length == 0)
                unmatched++;
            else if (sequence.Shots[frame].Kind == ViewKind.History || visible.All(row => !sequence.ExpectedIds.Contains(row.Id)))
                backfills++;
            else if (visible.FirstOrDefault(row => sequence.ExpectedIds.Contains(row.Id) && !saved.ContainsKey(row.Id)) is { } match)
                saved.Add(match.Id, item);
            else
                duplicates++;
        }
        var missing = expected.Where(row => !saved.ContainsKey(row.Id)).Select(row => row.Id).ToArray();
        return new(sequence.Name, expected.Length, missing.Length, duplicates,
            samples.Count(frame => frame.Kind == ViewKind.Live && frame.State == nameof(JournalRunState.HistorySuspended)),
            backfills, unauthorized, unmatched, expected.Count(row => saved.GetValueOrDefault(row.Id)?.Sender == row.Username),
            expected.Sum(row => EditDistance(NormalizeGameplay(row.Body).EnumerateRunes().ToArray(),
                NormalizeGameplay(saved.GetValueOrDefault(row.Id)?.Message ?? "").EnumerateRunes().ToArray())),
            expected.Sum(row => NormalizeGameplay(row.Body).EnumerateRunes().Count()),
            saved.Keys.Count(id => id.StartsWith("repeat-", StringComparison.Ordinal)), words, missing, saved.Keys.ToArray(), samples);
    }
}
