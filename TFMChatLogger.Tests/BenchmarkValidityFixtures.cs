using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text.Json;
using TFMChatLogger.App;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static async Task ExportValidityFixturesAsync(string? annotation, string output)
    {
        Directory.CreateDirectory(output);
        var frames = new List<ValidityFrame>();
        foreach (var sequence in SpatialValidationSequences())
        {
            for (var i = 0; i < sequence.Shots.Length; i++)
            {
                var shot = sequence.Shots[i];
                using var image = PaintBenchmark(sequence.Name, sequence.Layout, shot.Rows, sequence.Border, shot.Inset);
                var rows = shot.Rows.Select((row, index) =>
                {
                    var expected = row.Expected;
                    var center = image.PlantedTops![index] + sequence.Layout.FontSize * .55;
                    return new ValidityRow(expected.Id, expected.Marker, expected.Username, expected.Body, center,
                        sequence.ExpectedIds.Contains(expected.Id), expected.Private, expected.System);
                }).ToArray();
                Add(sequence.Name, i, shot.Kind.ToString(), image.Client, image.TrustedCrop!.Value,
                    image.Composer!.Value, rows, shot.Drop, false, true);
            }
        }

        string[] bodies = ["Anchor first", "Anchor second", "ORBIT hello", "COPPER same again", "COPPER same again", "MAPLE end"];
        foreach (var size in new[] { new Size(1000, 590), new Size(1280, 720) })
        for (var i = 0; i < bodies.Length - 1; i++)
        {
            using var client = PaintRoomBatch(bodies.Take(i + 2), size);
            var crop = ChatPanelLocator.Find(client) ?? throw new InvalidOperationException("No native-style fixture crop.");
            var draft = OfflineChatWindow.DraftPoint(client.Size);
            var composer = Rectangle.FromLTRB(0, draft.Y - 2, client.Width, client.Height);
            var rows = bodies.Take(i + 2).Select((body, index) => new ValidityRow($"native-{index}", body.Split(' ')[0],
                "Fixture", body, (int)(client.Height * .64) + 12 + 23 * (index + 2) + 10 - crop.Top,
                index >= 2, false, false)).ToArray();
            Add($"native-style-room-{size.Width}", i, "Live", client, crop, composer, rows, null, false, true);
            if (size.Width == 1000 && i <= 3)
            {
                // The omitted footer contains a stray OCR token. The first
                // three submitted rows remain inside this diagnostic crop.
                var trimmed = new Rectangle(crop.X, crop.Y, crop.Width, crop.Height - 18);
                Add("native-style-room-1000-footer-control", i, "Live", client, trimmed, composer, rows, null, false, true);
            }
        }

        // Change a single fixture property at a time. The baseline variant is
        // the exact first repeat frame, re-encoded from the same renderer.
        var control = SpatialValidationSequences().First();
        var sample = control.Shots[1];
        foreach (var (name, layout) in new[]
        {
            ("original", control.Layout), ("smaller-font", control.Layout with { FontSize = 18 }),
            ("wider-word-gap", control.Layout with { WordPadding = 8 }),
            ("smaller-and-wider", control.Layout with { FontSize = 18, WordPadding = 8 })
        })
        {
            using var image = PaintBenchmark(name, layout, sample.Rows, control.Border, sample.Inset);
            var rows = sample.Rows.Select((row, index) => new ValidityRow(row.Expected.Id, row.Expected.Marker,
                row.Expected.Username, row.Expected.Body, image.PlantedTops![index] + layout.FontSize * .55,
                false, false, false)).ToArray();
            Add("renderer-control-" + name, 0, "Static", image.Client, image.TrustedCrop!.Value, image.Composer!.Value,
                rows, null, false, false);
        }

        if (annotation is not null)
        {
            // Other entries in this file can be layout references with real chat.
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
            var manifest = JsonSerializer.Deserialize<ScreenshotAnnotation[]>(await File.ReadAllTextAsync(annotation), options) ?? [];
            var known = manifest.Single(row => row.Id == "authentic-shaman-border" && row.Fictional);
            if (known.Expected.Length != 4 || known.Chat is not { } chat)
                throw new InvalidDataException("Expected the previously annotated fictional shaman panel.");
            var resolved = Path.GetFullPath(known.File, Path.GetDirectoryName(annotation)!);
            using var screenshot = new Bitmap(resolved);
            using var game = screenshot.Clone(known.Client, PixelFormat.Format32bppRgb);
            var targets = known.Expected.Select(row => new ValidityRow(row.Id, row.Marker, row.Username, row.Body,
                null, false, row.Private, row.System)).ToArray();
            Add("authentic-fictional-shaman", 0, "Static", game, chat, known.Composer, targets, null, true, false);
        }

        await File.WriteAllTextAsync(Path.Combine(output, "manifest.json"),
            JsonSerializer.Serialize(frames, new JsonSerializerOptions { WriteIndented = true }));

        void Add(string sequence, int number, string kind, Bitmap client, Rectangle crop, Rectangle composer,
            ValidityRow[] rows, string[]? drop, bool authentic, bool replay)
        {
            if (!new Rectangle(Point.Empty, client.Size).Contains(crop) || crop.IntersectsWith(composer))
                throw new InvalidDataException($"The message crop for {sequence} exceeds the known message bounds.");
            // The authorized screenshot stays local. Redact all non-chat client
            // pixels in the exported material by writing only its annotated crop.
            var clientFile = $"{sequence}-{number}-client.png";
            Rectangle? nativeCrop = ChatPanelLocator.Find(client);
            if (!authentic) File.WriteAllBytes(Path.Combine(output, clientFile), Png(client));
            using var cropped = client.Clone(crop, PixelFormat.Format32bppRgb);
            var name = $"{sequence}-{number}-crop.png";
            var png = Png(cropped);
            File.WriteAllBytes(Path.Combine(output, name), png);
            frames.Add(new(sequence, number, kind, replay, authentic, name, Convert.ToHexString(SHA256.HashData(png)),
                authentic ? null : clientFile, nativeCrop, crop, composer, rows, drop));
        }
    }
}
