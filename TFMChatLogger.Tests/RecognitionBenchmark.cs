using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using Rectangle = System.Drawing.Rectangle;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private const string Ablation = "TextOnly";

    private sealed record RegionMeasurement(string Id, string Evidence, string Layout, bool HasReferenceCrop,
        Rectangle? Locator, bool LocatorExcludesComposer, int? ReferenceTopClipped, int? ReferenceLeftClipped,
        bool Artwork, int ExpectedMessages);

    private sealed record RowMeasurement(string Id, string Marker, string Language, string ExpectedChannel,
        string ObservedChannel, bool IsPrivate, bool RawFound, bool Parsed, bool? ExactUsername, bool CorrectChannel,
        bool? CorrectDirection, bool RecipientInferred, int Edits, int Characters, bool ExactBody, bool PrivatePassedPublicGate,
        bool UnknownPassedPublicGate, bool DirectionMarkerMissing, bool? ExactPunctuation, bool? ExactWrap);

    private sealed record TechniqueMeasurement(string Fixture, string Evidence, string Layout, string Technique,
        string? Error, double Milliseconds, double PeakHostMiB, double? PeakOcrMiB, double HostCpuMs,
        double? SampledWorkerCpuMs, int Calls, int DetectedBands,
        bool DraftSeen, int UnmatchedPlayerRows, int SystemRowsParsedAsPlayers, IReadOnlyList<RowMeasurement> Rows);

    private static async Task RunRecognitionBenchmarkAsync(string ocrFolder, string output, string? authenticManifest,
        bool refinement, bool localContrast)
    {
        var regions = new List<RegionMeasurement>();
        var trials = new List<TechniqueMeasurement>();
        var repeats = new Dictionary<string, Dictionary<string, IReadOnlyList<ParsedChatMessage>>>(StringComparer.Ordinal);
        BenchmarkTechnique[] techniques = localContrast
            ? [BenchmarkTechnique.Production, BenchmarkTechnique.HeaderLift, BenchmarkTechnique.Sauvola]
            : refinement
                ? [BenchmarkTechnique.Production, BenchmarkTechnique.NoDictionaries, BenchmarkTechnique.Color2X,
                   BenchmarkTechnique.Color2XNoDictionaries, BenchmarkTechnique.TealLift]
                : [BenchmarkTechnique.Production, BenchmarkTechnique.Gray2X, BenchmarkTechnique.TealLift,
                   BenchmarkTechnique.InkMask, BenchmarkTechnique.SparseBlocks, BenchmarkTechnique.RowBands, BenchmarkTechnique.PaddedBlock];
        IEnumerable<VisualCase> fixtures = SyntheticRecognitionCorpus();
        if (refinement) fixtures = fixtures.Concat(TextAccuracyHoldout());
        if (authenticManifest is not null) fixtures = fixtures.Concat(LoadBenchmarkScreenshots(authenticManifest));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sample in fixtures)
        {
            using (sample)
            {
                if (!seen.Add(sample.Id)) throw new InvalidDataException($"Duplicate fixture ID: {sample.Id}.");
                var located = ChatPanelLocator.Find(sample.Client);
                var region = sample.TrustedCrop;
                var safe = located is { } found && sample.Composer is { } composer && found.Bottom <= composer.Top;
                var evidence = refinement && sample.Id.StartsWith("authentic-top-row", StringComparison.Ordinal)
                    ? "authentic-border-control" : sample.Kind;
                regions.Add(new(sample.Id, evidence, sample.Layout, region.HasValue, located, safe,
                    located is { } lc && region is { } rc ? Math.Max(0, lc.Top - rc.Top) : null,
                    located is { } left && region is { } known ? Math.Max(0, left.Left - known.Left) : null,
                    sample.Border, sample.Expected.Count(row => !row.System)));
                if (region is not { } box || sample.Kind == "authentic-layout-only") continue;
                if (sample.Composer is not { } composerBoundary || box.Bottom > composerBoundary.Top)
                    throw new InvalidDataException($"Fixture {sample.Id} has an unsafe OCR crop.");
                using var crop = sample.Client.Clone(box, System.Drawing.Imaging.PixelFormat.Format32bppRgb);

                Console.WriteLine($"Measuring {sample.Id} ({sample.Kind}; locator={located is not null}; OCR reference={box.Width}×{box.Height})");
                // Rotate order across cases to avoid giving one method every cold start.
                var offset = (regions.Count - 1) % techniques.Length;
                foreach (var technique in techniques.Skip(offset).Concat(techniques.Take(offset)))
                {
                    var measured = await MeasureRecognitionAsync(crop, ocrFolder, technique);
                    Score(technique.ToString(), useVisualEvidence: true, measured);
                    if (!refinement && technique == BenchmarkTechnique.Production) Score(Ablation, useVisualEvidence: false, measured);
                }

                void Score(string technique, bool useVisualEvidence, MeasuredReading measured)
                {
                    var reading = measured.Reading;
                    var text = reading is null ? "" : useVisualEvidence ? reading.Classified.Text : reading.RawText;
                    var parsed = new ChatMessageParser().Parse(text, DateTimeOffset.UnixEpoch,
                        allowUnverifiedContinuation: false, roomRows: useVisualEvidence ? reading?.Classified.RoomRows : null);
                    var result = ScoreBenchmarkRows(sample.Expected, reading?.RawText ?? "", parsed);
                    if (sample.Replay is { } phase)
                    {
                        if (!repeats.TryGetValue(technique, out var sequence)) repeats[technique] = sequence = new();
                        sequence[phase] = parsed.Messages.Where(row => row.Status == ParsingStatus.Parsed).ToArray();
                    }
                    trials.Add(new(sample.Id, evidence, sample.Layout, technique, measured.Error, measured.Milliseconds,
                        measured.PeakHostMiB, measured.PeakOcrMiB, measured.HostCpuMs, measured.SampledWorkerCpuMs,
                        reading?.Calls ?? 0, reading?.DetectedBands ?? 0,
                        ContainsPossibleDraft(reading?.RawText ?? ""), result.UnmatchedPlayerRows, result.FalseSystemPlayers, result.Rows));
                }
            }
        }

        var summaries = trials.GroupBy(row => (row.Evidence, row.Technique)).Select(group =>
        {
            var rows = group.SelectMany(result => result.Rows).ToArray();
            var byLanguage = rows.GroupBy(row => row.Language).Select(language => new
            {
                language = language.Key, expected = language.Count(), parsed = language.Count(row => row.Parsed),
                exactUsername = language.Count(row => row.ExactUsername == true),
                characterErrors = language.Sum(row => row.Edits), characters = language.Sum(row => row.Characters)
            });
            var elapsed = group.Select(result => result.Milliseconds).Order().ToArray();
            return new
            {
                group.Key.Evidence, group.Key.Technique, fixtures = group.Count(), expected = rows.Length,
                recognizedByMarker = rows.Count(row => row.RawFound),
                parsed = rows.Count(row => row.Parsed),
                exactUsername = rows.Count(row => row.ExactUsername == true), expectedUsername = rows.Count(row => row.ExactUsername.HasValue),
                exactChannel = rows.Count(row => row.CorrectChannel),
                exactDirection = rows.Count(row => row.CorrectDirection == true), expectedDirection = rows.Count(row => row.CorrectDirection.HasValue),
                guessedRecipient = rows.Count(row => row.RecipientInferred),
                exactBody = rows.Count(row => row.ExactBody),
                exactPunctuation = rows.Count(row => row.ExactPunctuation == true),
                expectedPunctuation = rows.Count(row => row.ExactPunctuation is not null),
                exactWrap = rows.Count(row => row.ExactWrap == true),
                expectedWrap = rows.Count(row => row.ExactWrap is not null),
                characterErrors = rows.Sum(row => row.Edits), characters = rows.Sum(row => row.Characters),
                privateExpected = rows.Count(row => row.IsPrivate),
                privatePassedPublicGate = rows.Count(row => row.PrivatePassedPublicGate),
                unknownPassedPublicGate = rows.Count(row => row.UnknownPassedPublicGate),
                ambiguousKnownPrivateDirection = rows.Count(row => row.DirectionMarkerMissing),
                unusedParsed = group.Sum(result => result.UnmatchedPlayerRows),
                parsedSystemRows = group.Sum(result => result.SystemRowsParsedAsPlayers),
                draftHits = group.Count(result => result.DraftSeen),
                errors = group.Count(result => result.Error is not null),
                ocrCalls = group.Sum(result => result.Calls),
                latencyMeanMs = elapsed.Average(),
                latencyP95Ms = elapsed[(int)Math.Ceiling(elapsed.Length * .95) - 1],
                hostCpuMeanMs = group.Average(result => result.HostCpuMs),
                sampledWorkerCpuMeanMs = group.Average(result => result.SampledWorkerCpuMs),
                workerCpuSamples = group.Count(result => result.SampledWorkerCpuMs.HasValue),
                hostHighWaterMiB = group.Max(result => result.PeakHostMiB),
                ocrHighWaterMiB = group.Max(result => result.PeakOcrMiB),
                byLanguage,
                channelConfusion = rows.GroupBy(row => (row.ExpectedChannel, row.ObservedChannel))
                    .Select(cell => new { cell.Key.ExpectedChannel, cell.Key.ObservedChannel, count = cell.Count() })
            };
        }).ToArray();

        var replayChecks = repeats.Select(row =>
        {
            var tracker = new ChatSnapshotTracker();
            var first = CountRepeat(tracker, row.Value["first"]);
            var unchanged = CountRepeat(tracker, row.Value["first"]);
            var introduced = CountRepeat(tracker, row.Value["second"]);
            var scrolled = CountRepeat(tracker, row.Value["scrolled"]);
            return new { technique = row.Key, first, unchanged, introduced, scrolled,
                duplicateSequencePassed = first == 1 && unchanged == 0 && introduced == 1 && scrolled == 0 };
        }).ToArray();

        var report = new
        {
            schema = 1, engine = "pinned Tesseract / eng", os = Environment.OSVersion.VersionString,
            logicalCpus = Environment.ProcessorCount,
            coverage = new { regions, replayChecks },
            summaries, trials
        };
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var summary in summaries)
            Console.WriteLine($"{summary.Evidence,-20} {summary.Technique,-13} parsed {summary.parsed}/{summary.expected}," +
                $" channel {summary.exactChannel}/{summary.expected}, private leak {summary.privatePassedPublicGate}," +
                $" edit {summary.characterErrors}/{summary.characters}, mean {summary.latencyMeanMs:F0} ms");
        Console.WriteLine($"Benchmark results saved to {output}");

        static int CountRepeat(ChatSnapshotTracker tracker, IReadOnlyList<ParsedChatMessage> snapshot) =>
            tracker.Accept(new ChatParseResult(snapshot, 0))
                .Count(line => line.Channel == ChatChannel.Room && HasMarker(line.Message, "COPPER"));
    }

    private static (IReadOnlyList<RowMeasurement> Rows, int UnmatchedPlayerRows, int FalseSystemPlayers) ScoreBenchmarkRows(
        IReadOnlyList<ExpectedLine> expected, string raw, ChatParseResult parsed)
    {
        var players = parsed.Messages.Where(message => message.Status == ParsingStatus.Parsed).ToArray();
        var matched = new HashSet<int>();
        var rawCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var measurements = new List<RowMeasurement>();
        foreach (var reference in expected.Where(row => !row.System))
        {
            if (!rawCounts.TryGetValue(reference.Marker, out var count))
                rawCounts[reference.Marker] = count = Regex.Matches(raw, MarkerPattern(reference.Marker), RegexOptions.CultureInvariant).Count;
            if (count > 0) rawCounts[reference.Marker]--;

            var found = Array.FindIndex(players, item => StartsWithMarker(item.Message, reference.Marker));
            while (found >= 0 && matched.Contains(found))
                found = found + 1 < players.Length
                    ? Array.FindIndex(players, found + 1, item => StartsWithMarker(item.Message, reference.Marker))
                    : -1;
            if (found >= 0) matched.Add(found);
            var candidate = found >= 0 ? players[found] : null;
            var normalized = NormalizeGameplay(reference.Body).EnumerateRunes().ToArray();
            var actual = NormalizeGameplay(candidate?.Message ?? "").EnumerateRunes().ToArray();
            var edits = EditDistance(normalized, actual);
            var punctuation = normalized.Where(IsPunctuationOrSymbol).ToArray();
            var cameThroughPublicGate = players.Any(row => row.Channel is ChatChannel.Room or ChatChannel.Tribe &&
                HasMarker(row.Message, reference.Marker));
            measurements.Add(new(reference.Id, reference.Marker, reference.Language, ChannelLabel(reference.Channel),
                candidate is null ? "Missing" : ChannelLabel(candidate.Channel), reference.Private, count > 0, candidate is not null,
                reference.Username is null ? null : candidate?.Username == reference.Username,
                candidate is not null && candidate.Channel == reference.Channel,
                reference.Direction is null ? null : candidate?.Direction == reference.Direction,
                reference.Private && reference.Recipient is null && candidate?.Recipient is not null,
                edits, normalized.Length, edits == 0,
                reference.Private && cameThroughPublicGate,
                reference.Channel is null && cameThroughPublicGate,
                reference.Private && reference.Direction is not null && candidate is not null && candidate.Direction is null,
                punctuation.Length == 0 ? null : punctuation.SequenceEqual(actual.Where(IsPunctuationOrSymbol)),
                reference.Marker is "MARBLE" or "JUNCO" or "GV03" ? edits == 0 : null));
        }
        var falseSystem = expected.Where(row => row.System).Count(row => players.Any(player => HasMarker(player.Message, row.Marker)));
        return (measurements, players.Length - matched.Count, falseSystem);

        static bool IsPunctuationOrSymbol(Rune character) => Rune.IsPunctuation(character) || Rune.IsSymbol(character);
    }

    private static string ChannelLabel(ChatChannel? channel) => channel is null or ChatChannel.Unknown ? "Unknown" : channel.Value.ToString();

    private static string MarkerPattern(string marker)
    {
        var token = Regex.Escape(marker);
        if (marker.Length == 4 && marker.StartsWith("GV0", StringComparison.Ordinal))
            token = $"GV[0O]{Regex.Escape(marker[3..])}";
        return $@"(?<![\p{{L}}\p{{N}}]){token}(?![\p{{L}}\p{{N}}])";
    }

    private static bool StartsWithMarker(string text, string marker) =>
        Regex.IsMatch(text, "^" + MarkerPattern(marker), RegexOptions.CultureInvariant);

    private static bool HasMarker(string text, string marker) =>
        Regex.IsMatch(text, MarkerPattern(marker), RegexOptions.CultureInvariant);

    private static bool ContainsPossibleDraft(string text) =>
        Regex.IsMatch(text, @"DRAFT[\s_-]*CANARY", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
