using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private sealed record OcrCase(string Id, string Language, string Sender, string Displayed, string Body,
        ChatChannel Channel, ChatDirection? Direction = null, bool Small = false);
    private sealed record OcrObservation(string Id, string Language, int CharacterErrors, int Characters,
        int WordErrors, int Words, bool Detected, bool ExactSender, bool ExactBody, bool ExactChannel, bool ExactDirection,
        double Milliseconds, string Displayed, string Recognized, string? ParsedSender, string? ParsedBody, string? ParsedChannel);

    private static readonly OcrCase[] GameplayCases =
    [
        new("EN01", "English", "Moss17", "[Room] [Moss17] gg, nice drift!", "gg, nice drift!", ChatChannel.Room),
        new("EN02", "English", "Reed#2050", "[Tribe] [Reed#2050] meet at 8:45?", "meet at 8:45?", ChatChannel.Tribe, Small: true),
        new("EN03", "English", "Quill#3041", "[Quill#3041] brb, lag again", "brb, lag again", ChatChannel.Room, Small: true),
        new("EN04", "English", "Sable", "[Room] [Sable] If we wait at the bridge, I can bring the supplies.\n    Then we can try the shortcut before the next round.",
            "If we wait at the bridge, I can bring the supplies.\nThen we can try the shortcut before the next round.", ChatChannel.Room),
        new("TR01", "Turkish", "Işık#4750", "[Room] [Işık#4750] bugün görüşürüz", "bugün görüşürüz", ChatChannel.Room),
        new("TR02", "Turkish", "Çağrı", "[Tribe] [Çağrı] köprü çok küçük :)", "köprü çok küçük :)", ChatChannel.Tribe, Small: true),
        new("TR03", "Turkish", "Şule01", "> [Şule01] [Moss17] iyi şanslar!", "iyi şanslar!", ChatChannel.Whisper, ChatDirection.Incoming),
        new("PT01", "Portuguese", "João#5182", "[Room] [João#5182] valeu! não foi fácil", "valeu! não foi fácil", ChatChannel.Room),
        new("PT02", "Portuguese", "Lúcia", "[Tribe] [Lúcia] coração, ação e queijo", "coração, ação e queijo", ChatChannel.Tribe, Small: true),
        new("PT03", "Portuguese", "Moss17", "< [Moss17] amanhã às 19h?", "amanhã às 19h?", ChatChannel.Whisper, ChatDirection.Outgoing),
        new("FR01", "French", "Maëlle#4150", "[Room] [Maëlle#4150] ça marche, à bientôt !", "ça marche, à bientôt !", ChatChannel.Room),
        new("FR02", "French", "Rémi", "[Tribe] [Rémi] où est l’équipe ?", "où est l’équipe ?", ChatChannel.Tribe, Small: true),
        new("FR03", "French", "Zoë#0102", "> [Zoë#0102] [Moss17] déjà prêt ?", "déjà prêt ?", ChatChannel.Whisper, ChatDirection.Incoming),
        new("SP01", "Symbols", "Ace_42-7", "[Room] [Ace_42-7] 1+2=3, 50% & #tag / [ok]", "1+2=3, 50% & #tag / [ok]", ChatChannel.Room, Small: true)
    ];

    private static async Task MeasureGameplayFixturesAsync(string ocrFolder, string outputPath)
    {
        var engine = new TesseractOcrEngine(ocrFolder);
        var parser = new ChatMessageParser();
        var results = new List<OcrObservation>();
        var watch = Stopwatch.StartNew();
        using var harness = Process.GetCurrentProcess();
        var firstCpu = harness.TotalProcessorTime.TotalMilliseconds;
        foreach (var fixture in GameplayCases)
        {
            var png = RenderGameplayText(fixture.Displayed, fixture.Small);
            var clock = Stopwatch.StartNew();
            var output = await engine.RecognizeAsync(png, CancellationToken.None);
            var elapsedMs = clock.Elapsed.TotalMilliseconds;
            var parsed = parser.Parse(output, DateTimeOffset.UtcNow, allowUnverifiedContinuation: true).Messages
                .FirstOrDefault(message => message.Status == ParsingStatus.Parsed);
            var expected = NormalizeGameplay(fixture.Displayed);
            var observed = NormalizeGameplay(output);
            var expectedWords = expected.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var observedWords = observed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var expectedRunes = expected.EnumerateRunes().ToArray();
            results.Add(new(fixture.Id, fixture.Language, EditDistance(expectedRunes, observed.EnumerateRunes().ToArray()),
                expectedRunes.Length, EditDistance(expectedWords, observedWords), expectedWords.Length, parsed is not null,
                parsed?.Username == fixture.Sender, parsed is not null && NormalizeGameplay(parsed.Message) == NormalizeGameplay(fixture.Body),
                parsed?.Channel == fixture.Channel, parsed is not null && parsed.Direction == fixture.Direction, elapsedMs,
                fixture.Displayed, output, parsed?.Username, parsed?.Message, parsed?.Channel?.ToString()));
        }

        var warm = new List<double>();
        var warmPng = RenderGameplayText(GameplayCases[0].Displayed, false);
        for (var i = 0; i < 12; i++)
        {
            var clock = Stopwatch.StartNew();
            var output = await engine.RecognizeAsync(warmPng, CancellationToken.None);
            if (string.IsNullOrWhiteSpace(output)) throw new InvalidDataException("Warm fixture returned empty OCR.");
            warm.Add(clock.Elapsed.TotalMilliseconds);
        }
        var corpusElapsed = watch.Elapsed.TotalMilliseconds;
        harness.Refresh();
        var corpusCpu = harness.TotalProcessorTime.TotalMilliseconds - firstCpu;
        var marker = MeasurePrivacyFixture();
        var compatibility = MeasureIdentity();
        var recovery = await MeasureRecoveryAsync(engine, warmPng);
        var journal = await MeasureJournalAsync(engine, results);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(new
        {
            cases = results, coldMs = results[0].Milliseconds, warmMs = warm, corpusElapsedMs = corpusElapsed,
            harnessCpuMs = corpusCpu, harnessPeakBytes = harness.PeakWorkingSet64, marker, compatibility, recovery, journal
        }, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var group in results.GroupBy(row => row.Language))
        {
            var rows = group.ToArray();
            Console.WriteLine($"{group.Key}: {rows.Count(r => r.Detected)}/{rows.Length} detected, " +
                $"{rows.Sum(r => r.CharacterErrors)}/{rows.Sum(r => r.Characters)} character edits, " +
                $"{rows.Sum(r => r.WordErrors)}/{rows.Sum(r => r.Words)} word edits");
        }
        Console.WriteLine($"Cold {results[0].Milliseconds:F1} ms. Warm mean {warm.Average():F1} ms. Warm max {warm.Max():F1} ms.");
    }

    private static string NormalizeGameplay(string value) =>
        Regex.Replace(value.Normalize(NormalizationForm.FormC).Trim(), @"\s+", " ");

    private static int EditDistance<T>(T[] expected, T[] observed)
    {
        var previous = Enumerable.Range(0, observed.Length + 1).ToArray();
        var current = new int[previous.Length];
        for (var i = 1; i <= expected.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= observed.Length; j++)
            {
                var cost = EqualityComparer<T>.Default.Equals(expected[i - 1], observed[j - 1]) ? 0 : 1;
                current[j] = Math.Min(previous[j - 1] + cost, Math.Min(previous[j] + 1, current[j - 1] + 1));
            }
            (previous, current) = (current, previous);
        }
        return previous[^1];
    }

    private static byte[] RenderGameplayText(string text, bool small)
    {
        using var bitmap = new Bitmap(680, 85, PixelFormat.Format32bppRgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.FromArgb(60, 43, 31));
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Tahoma", small ? 11 : 16, FontStyle.Regular, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(Color.FromArgb(238, 234, 222));
        graphics.DrawString(text, font, ink, 5, 5);
        using var bytes = new MemoryStream();
        bitmap.Save(bytes, ImageFormat.Png);
        return bytes.ToArray();
    }

    private static object MeasurePrivacyFixture()
    {
        using var image = new Bitmap(1280, 720);
        using var g = Graphics.FromImage(image);
        g.Clear(Color.FromArgb(106, 116, 149));
        using var sky = new SolidBrush(Color.FromArgb(101, 178, 221));
        using var wood = new SolidBrush(Color.FromArgb(62, 42, 29));
        using var lip = new SolidBrush(Color.FromArgb(91, 61, 40));
        using var composer = new SolidBrush(Color.FromArgb(40, 27, 18));
        using var ink = new Pen(Color.FromArgb(0, 154, 154));
        g.FillRectangle(sky, 160, 0, 960, 720);
        g.FillRectangle(wood, 160, 480, 580, 240);
        g.FillRectangle(lip, 160, 480, 576, 5);
        g.FillRectangle(composer, 246, 694, 379, 25);
        g.FillRectangle(Brushes.Orange, 632, 703, 9, 9);
        g.FillRectangle(Brushes.YellowGreen, 689, 703, 9, 9);
        g.FillRectangle(Brushes.YellowGreen, 715, 703, 9, 9);
        for (var line = 0; line < 4; line++)
        {
            var y = 490 + line * 19;
            g.DrawLines(ink, [new System.Drawing.Point(174, y), new(169, y), new(169, y + 13), new(174, y + 13)]);
            g.FillRectangle(Brushes.White, 177, y + 2, 90, 9);
        }
        var marker = new System.Drawing.Point(270, 705);
        g.FillRectangle(Brushes.Magenta, marker.X, marker.Y, 4, 4);
        g.Flush();
        var crop = ChatPanelLocator.Find(image);
        using var login = new Bitmap(1280, 720);
        using var loginGraphics = Graphics.FromImage(login);
        loginGraphics.Clear(Color.LightSteelBlue);
        using var font = new Font("Tahoma", 18);
        loginGraphics.DrawString("FICTIONAL_LOGIN_MARKER_03", font, Brushes.Black, 220, 600);
        loginGraphics.Flush();
        return new
        {
            fullClient = new { image.Width, image.Height },
            crop = crop is { } rectangle ? new { rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height } : null,
            composerMarkerInClient = image.GetPixel(marker.X, marker.Y).ToArgb() == Color.Magenta.ToArgb(),
            composerMarkerInCrop = crop?.Contains(marker),
            mockLoginRejected = ChatPanelLocator.Find(login) is null,
            unsafeManualRectangleRejected = !GameChatCapture.IsInsideChat(crop, new Rectangle(255, 692, 40, 24))
        };
    }

    private static object MeasureIdentity()
    {
        var observed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam",
            "steamapps", "common", "Transformice", "Transformice.exe");
        var directory = Directory.CreateTempSubdirectory("tfm-identity-fixture-");
        try
        {
            var alternate = Path.Combine(directory.FullName, "Transformice.exe");
            File.WriteAllText(alternate, "fictional different distribution");
            var standard = Directory.CreateDirectory(Path.Combine(directory.FullName, "steamapps", "common", "Transformice"));
            var changed = Path.Combine(standard.FullName, "Transformice.exe");
            File.WriteAllText(changed, "fictional replacement at an expected path");
            return new
            {
                installedCandidatePresent = File.Exists(observed),
                installedCandidateApproved = File.Exists(observed) && GameChatCapture.IsApprovedSteamImage(observed),
                changedImageAtExpectedPathApproved = GameChatCapture.IsApprovedSteamImage(changed),
                alternatePathApproved = GameChatCapture.IsApprovedSteamImage(alternate)
            };
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task<object> MeasureJournalAsync(IOcrEngine engine, IReadOnlyList<OcrObservation> observations)
    {
        var dir = Directory.CreateTempSubdirectory("tfm-journal-fixture-");
        try
        {
            using var db = new SqliteDatabase(Path.Combine(dir.FullName, "controlled.db"));
            var store = new SqliteJournalStore(db);
            var settings = new FakeSettings { Value = AuthorizedSettings() with { RecordPrivate = true } };
            var sessions = new GameSessionService(new SqliteGameSessionStore(db));
            sessions.StartSession();
            var recognition = new JournalRecognitionFake();
            var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, new FakeCapture(), recognition, store);
            var at = DateTimeOffset.UtcNow;
            await recorder.StartAsync();
            try
            {
                foreach (var observation in observations)
                {
                    recognition.Emit(observation.Recognized, at);
                    recognition.Emit(observation.Recognized, at.AddMilliseconds(100));
                    at = at.AddSeconds(1);
                }
                var corpusRows = store.GetAll().Count;
                var corpusDuplicates = recorder.Diagnostics.DuplicateCount;
                await recorder.StopAsync();
                sessions.EndSession();
                var secondSession = sessions.StartSession();
                const string repeated = "[Room] [Reed] same again";
                var one = await engine.RecognizeAsync(RenderGameplayText(repeated, false), CancellationToken.None);
                var two = await engine.RecognizeAsync(RenderGameplayText(repeated + "\n" + repeated, false), CancellationToken.None);
                await recorder.StartAsync();
                recognition.Emit(one, at);
                recognition.Emit(one, at.AddSeconds(1));
                recognition.Emit(two, at.AddSeconds(2));
                recognition.Emit(two, at.AddSeconds(3));
                var repeatedRows = store.GetAll().Where(row => row.SessionId == secondSession.Id).ToArray();
                await recorder.StopAsync();
                sessions.EndSession();
                var privateOffSession = sessions.StartSession();
                settings.Value = settings.Value with { RecordPrivate = false };
                await recorder.StartAsync();
                var knownWhisper = observations.Single(row => row.Id == "PT03");
                recognition.Emit(knownWhisper.Recognized, at.AddSeconds(4));
                recognition.Emit(one, at.AddSeconds(5));
                var restrictedRows = store.GetAll().Where(row => row.SessionId == privateOffSession.Id).ToArray();
                return new
                {
                    expectedCorpusMessages = observations.Count, corpusRows, corpusDuplicateFramesSuppressed = corpusDuplicates,
                    intentionalRepeatsExpected = 2, intentionalRepeatsSaved = repeatedRows.Length,
                    repeatBodies = repeatedRows.Select(row => row.Message),
                    privateOffWhispersSaved = restrictedRows.Count(row => row.Channel == ChatChannel.Whisper),
                    privateOffRoomRows = restrictedRows.Count(row => row.Channel == ChatChannel.Room)
                };
            }
            finally { await recorder.StopAsync(); }
        }
        finally { SqliteConnection.ClearAllPools(); dir.Delete(recursive: true); }
    }

    private sealed class RecoveringFixtureOcr(IOcrEngine available, IOcrEngine missing) : IOcrEngine
    {
        internal int Attempts;
        public string Status => "Controlled synthetic engine recovery";
        public Task<string> RecognizeAsync(byte[] png, CancellationToken token) =>
            Interlocked.Increment(ref Attempts) <= 3 ? missing.RecognizeAsync(png, token) : available.RecognizeAsync(png, token);
    }

    private static async Task<object> MeasureRecoveryAsync(IOcrEngine available, byte[] image)
    {
        var dir = Directory.CreateTempSubdirectory("tfm-recovery-fixture-");
        try
        {
            using var db = new SqliteDatabase(Path.Combine(dir.FullName, "disposable.db"));
            var store = new SqliteJournalStore(db);
            var engine = new RecoveringFixtureOcr(available, new TesseractOcrEngine(Path.Combine(dir.FullName, "missing")));
            var settings = new FakeSettings { Value = AuthorizedSettings() };
            var monitor = new JournalMonitor();
            var sessions = new GameSessionService(new SqliteGameSessionStore(db));
            sessions.StartSession();
            var capture = new FakeCapture { Image = image };
            var recognition = new ChatRecognitionService(settings, capture, engine);
            var committed = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            var observations = new List<string>();
            var journal = new JournalRecorder(settings, monitor, sessions, capture, recognition, store,
                (_, _, ms) => committed.TrySetResult(ms));
            journal.StateChanged += (_, _) => { lock (observations) observations.Add(journal.State.ToString()); };
            var elapsed = Stopwatch.StartNew();
            double saveMs;
            try
            {
                await journal.StartAsync();
                saveMs = await committed.Task.WaitAsync(TimeSpan.FromSeconds(25));
                monitor.SetRunning(false);
            }
            finally { await journal.StopAsync(); }

            var lockedRecognition = new JournalRecognitionFake();
            var lockedMonitor = new JournalMonitor();
            var locked = new JournalRecorder(settings, lockedMonitor, sessions, capture, lockedRecognition, store);
            using var owner = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db.Path, Pooling = false }.ToString());
            owner.Open();
            await locked.StartAsync();
            try
            {
                using var transaction = owner.BeginTransaction();
                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                locked.StateChanged += (_, _) =>
                {
                    if (locked.Diagnostics.SuccessfulOcrCount > 0) reached.TrySetResult();
                };
                var write = Task.Run(() => lockedRecognition.Emit("[Room] [FixtureWriter] DATABASE_LOCK_MARKER", DateTimeOffset.UtcNow));
                var wait = Stopwatch.StartNew();
                await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(1200);
                var waitingOnLock = !write.IsCompleted;
                var stateUnderLock = locked.State.ToString();
                transaction.Rollback();
                await write.WaitAsync(TimeSpan.FromSeconds(12));
                return new
                {
                    ocrAttempts = engine.Attempts,
                    ocrFailureStates = observations.Count(state => state == "OcrFailure"),
                    states = observations,
                    recoveryWallMsIncludingLockTest = elapsed.Elapsed.TotalMilliseconds,
                    recoveredCaptureToSaveMs = saveMs,
                    stoppedOnGameClose = !journal.IsRecording,
                    waitingOnLock,
                    stateUnderLock,
                    databaseWriteElapsedMs = wait.Elapsed.TotalMilliseconds,
                    blockedMessageSaved = store.GetAll().Any(row => row.Message == "DATABASE_LOCK_MARKER")
                };
            }
            finally { await locked.StopAsync(); }
        }
        finally { SqliteConnection.ClearAllPools(); dir.Delete(recursive: true); }
    }
}
