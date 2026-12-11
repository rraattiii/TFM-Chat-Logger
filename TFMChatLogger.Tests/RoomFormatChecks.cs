using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;
using Color = System.Drawing.Color;
using Rectangle = System.Drawing.Rectangle;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private const string WordLayoutHeader = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext";
    private static readonly Color RoomNameColor = Color.FromArgb(0, 157, 157);
    private static readonly Color RoomBodyColor = Color.FromArgb(194, 194, 218);
    private static readonly Color ShamanBodyColor = Color.FromArgb(152, 226, 235);
    private static readonly Color WhisperColor = Color.FromArgb(240, 167, 142);
    private static readonly Color TribeColor = Color.FromArgb(48, 186, 118);

    private static void RoomLayoutPrivacy()
    {
        using var pixels = new Bitmap(320, 350);
        using var graphics = Graphics.FromImage(pixels);
        graphics.Clear(Color.FromArgb(62, 42, 29));
        var tsv = new List<string> { WordLayoutHeader };
        void Word(int row, int x, int width, string label, Color ink, bool paint = true)
        {
            var y = row * 21;
            if (paint)
            {
                using var brush = new SolidBrush(ink);
                graphics.FillRectangle(brush, x, y, width, 14);
            }
            tsv.Add(FormattableString.Invariant($"5\t1\t1\t1\t{row}\t1\t{x}\t{y}\t{width}\t14\t95\t{label}"));
        }

        Word(0, 3, 48, "[Moss17]", RoomNameColor);
        Word(0, 56, 256, "near-edge", RoomBodyColor);
        Word(1, 3, 90, "room wrap", RoomBodyColor);
        Word(2, 3, 48, "[Peer]", WhisperColor);
        Word(2, 56, 90, "damaged whisper", WhisperColor);
        Word(3, 3, 48, "[Peer]", TribeColor);
        Word(3, 56, 90, "unlabelled tribe", RoomBodyColor);
        Word(4, 3, 48, "[Peer]", RoomNameColor);
        Word(4, 56, 250, "private-color body", WhisperColor);
        Word(5, 3, 90, "stray payload", RoomBodyColor);
        Word(6, 3, 48, "[Moss17]", Color.White);
        Word(6, 56, 90, "plain text", Color.White);
        Word(7, 3, 48, "[Moss17]", RoomNameColor);
        Word(7, 56, 256, "second near-edge", RoomBodyColor);
        Word(8, 5, 2, "<", WhisperColor);
        Word(8, 10, 90, "cropped angle", RoomBodyColor);
        Word(9, 3, 48, "[Fixture]", RoomNameColor);
        Word(9, 56, 256, "shaman near-edge", ShamanBodyColor);
        Word(10, 3, 90, "cyan wrap", ShamanBodyColor);
        Word(11, 3, 60, "Announcement", ShamanBodyColor);
        Word(11, 69, 90, "has no header", ShamanBodyColor);
        Word(12, 3, 48, "[Peer]", WhisperColor);
        Word(12, 56, 90, "damaged whisper", ShamanBodyColor);
        Word(13, 3, 48, "|Unconfirmed|", RoomNameColor);
        Word(13, 56, 110, "has no brackets", ShamanBodyColor);
        Word(14, 3, 48, "|Fixture|", RoomNameColor, paint: false);
        Word(14, 56, 110, "verified bracket repair", ShamanBodyColor);
        using var tealPen = new Pen(RoomNameColor);
        graphics.DrawLines(tealPen, [new Point(7, 294), new(3, 294), new(3, 307), new(7, 307)]);
        graphics.DrawLines(tealPen, [new Point(46, 294), new(50, 294), new(50, 307), new(46, 307)]);
        graphics.Flush();
        var ocr = RoomOcrLayout.Read(string.Join('\n', tsv), pixels, CancellationToken.None);
        var parsed = new ChatMessageParser().Parse(ocr.Text, DateTimeOffset.UtcNow, false, ocr.RoomRows);
        Check(ocr.RoomRows.Headers.SetEquals([0, 7, 9, 14]), "ordinary and shaman room lines require corroborating bracket and body pixels");
        Check(ocr.RoomRows.Continuations.SetEquals([1, 10]), "only an aligned wrap of the same room palette can continue a verified room line");
        Check(parsed.Messages.Any(row => row is { Channel: ChatChannel.Room, Message: "near-edge\nroom wrap" }),
            "verified wrapping survives restrictive channel preferences");
        Check(parsed.Messages.Any(row => row is { Channel: ChatChannel.Room, Message: "shaman near-edge\ncyan wrap" }),
            "the shaman's verified cyan wrap survives restrictive settings");
        Check(parsed.Messages.Any(row => row is { Channel: ChatChannel.Room, Username: "Fixture", Message: "verified bracket repair" }) &&
            parsed.Messages.All(row => row.Username != "Unconfirmed"),
            "cyan bracket repair preserves the OCR username and requires square bracket strokes in the original crop");
        Check(parsed.Messages.All(row => row.Channel != ChatChannel.Room ||
            row.Message is "near-edge\nroom wrap" or "second near-edge" or "shaman near-edge\ncyan wrap" or "verified bracket repair"),
            "whisper, tribe, uncolored and orphaned text cannot borrow room authorization");
        Check(new ChatMessageParser().Parse("[Moss17] near-edge", DateTimeOffset.UtcNow, false).Messages[0].Channel is null,
            "plain OCR without independent visual evidence stays unclassified");
    }

    private static async Task VerifyRoomBatchAsync(string ocrFolder, string evidencePath, bool shaman)
    {
        var directory = Directory.CreateTempSubdirectory("tfm-room-batch-");
        var evidence = new List<object>();
        try
        {
            using var db = new SqliteDatabase(Path.Combine(directory.FullName, "journal.db"));
            var store = new SqliteJournalStore(db);
            var settings = new FakeSettings { Value = AuthorizedSettings() with { RecordPrivate = false, RecordTribe = false } };
            var sessions = new GameSessionService(new SqliteGameSessionStore(db));
            sessions.StartSession();
            var worker = new JournalRecognitionFake();
            var recorder = new JournalRecorder(settings, new JournalMonitor(), sessions, new FakeCapture(), worker, store);
            var engine = new TesseractOcrEngine(ocrFolder);
            const string wrap = "GV03 If we wait at the bridge, I can bring the supplies before the next round and show you the shortcut after everyone reaches the safe side.";
            string[] batch = ["GV01 gg, nice drift!", "GV02 same again", "GV02 same again", wrap, "GV04 1+2=3, 50% & #tag / [ok]"];
            var observed = DateTimeOffset.UtcNow;
            var composerExcluded = true;
            await recorder.StartAsync();
            try
            {
                for (var i = 1; i <= batch.Length; i++)
                {
                    using var client = PaintRoomBatch(batch.Take(i), shaman: shaman);
                    var cropBounds = ChatPanelLocator.Find(client) ?? throw new InvalidOperationException("Fixture chat region was unavailable.");
                    var draft = OfflineChatWindow.DraftPoint(client.Size);
                    composerExcluded &= client.GetPixel(draft.X, draft.Y).ToArgb() == Color.Magenta.ToArgb() &&
                        !cropBounds.Contains(draft);
                    using var crop = client.Clone(cropBounds, PixelFormat.Format32bppRgb);
                    using var image = new MemoryStream();
                    crop.Save(image, ImageFormat.Png);
                    var result = await engine.RecognizeJournalAsync(image.ToArray(), CancellationToken.None);
                    // The text-only baseline is intentionally evaluated with the same OCR rows.
                    var before = new ChatMessageParser().Parse(result.Text, observed, false);
                    worker.Emit(result.Text, observed, roomRows: result.RoomRows);
                    worker.Emit(result.Text, observed.AddMilliseconds(400), roomRows: result.RoomRows);
                    observed = observed.AddSeconds(2);
                    evidence.Add(new
                    {
                        submitted = i, crop = cropBounds.ToString(), result.Text,
                        beforeRoomCount = before.Messages.Count(row => row.Channel == ChatChannel.Room),
                        visualRoomRows = result.RoomRows.Headers, wrappedRows = result.RoomRows.Continuations,
                        saved = store.GetAll().Select(row => row.Message).ToArray()
                    });
                }
            }
            finally { await recorder.StopAsync(); }

            await File.WriteAllTextAsync(evidencePath,
                JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
            var rows = store.GetAll();
            Check(rows.Count == 5 && rows.All(row => row.Channel == ChatChannel.Room),
                $"exactly five displayed room submissions saved, actual count={rows.Count}");
            Check(rows.Count(row => Marker(row.Message) == "GV02" && row.Message.EndsWith(" same again", StringComparison.Ordinal)) == 2,
                "two legitimate identical submissions are saved");
            Check(rows.Select(row => Marker(row.Message)).SequenceEqual(batch.Select(Marker)),
                "all five fixture markers are represented in order");
            Check(rows.Single(row => Marker(row.Message) == "GV03").Message.EndsWith("everyone reaches the safe side.", StringComparison.Ordinal),
                "verified wrapped text survives restrictive channel settings");
            Check(composerExcluded && evidence.All(entry => !JsonSerializer.Serialize(entry).Contains("DRAFT_ONLY", StringComparison.OrdinalIgnoreCase)),
                "draft marker does not enter recognition or the journal");
        }
        finally { SqliteConnection.ClearAllPools(); directory.Delete(recursive: true); }

        static string Marker(string content) => content.Split(' ', 2)[0].Replace('O', '0');
    }

    private static Bitmap PaintRoomBatch(IEnumerable<string> messages, Size? size = null, bool shaman = false,
        float textScale = 1)
    {
        var dimensions = size ?? new Size(1536, 793);
        var image = new Bitmap(dimensions.Width, dimensions.Height, PixelFormat.Format32bppRgb);
        using var graphics = Graphics.FromImage(image);
        OfflineChatWindow.PaintScene(graphics, image.Size, []);
        var stageWidth = image.Height * 4 / 3;
        var stageLeft = (image.Width - stageWidth) / 2;
        var left = stageLeft + (int)Math.Round(10 * textScale);
        var maxRight = stageLeft + (int)(stageWidth * .595) - 4;
        var y = (int)(image.Height * .64) + (int)Math.Round(12 * textScale);
        var lineStep = (int)Math.Round(23 * textScale);
        using var font = new Font("Tahoma", 18 * textScale, GraphicsUnit.Pixel);
        using var teal = new SolidBrush(RoomNameColor);
        using var body = new SolidBrush(shaman ? ShamanBodyColor : RoomBodyColor);
        using var warm = new SolidBrush(WhisperColor);
        using var cool = new SolidBrush(Color.FromArgb(108, 119, 193));
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var style = StringFormat.GenericTypographic;
        graphics.DrawString("Room announcement automated fixture", font, cool, left, y, style);
        y += lineStep;
        graphics.DrawString("[Peer] PRIVATE_ONLY", font, warm, left, y, style);
        y += lineStep;
        foreach (var message in messages)
        {
            const string name = "[Fixture]";
            graphics.DrawString(name, font, teal, left, y, style);
            var x = left + graphics.MeasureString(name + " ", font, int.MaxValue, style).Width + 4 * textScale;
            foreach (var word in message.Split(' '))
            {
                var width = graphics.MeasureString(word + " ", font, int.MaxValue, style).Width + 4 * textScale;
                if (x + width > maxRight) { x = left; y += lineStep; }
                graphics.DrawString(word, font, body, x, y, style);
                x += width;
            }
            y += lineStep;
        }
        return image;
    }
}
