using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using Color = System.Drawing.Color;
using Rectangle = System.Drawing.Rectangle;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private enum BenchmarkStyle
    {
        Room, ShamanCyan, ShamanPink, ShamanGold, RoomFriend, Tribe, Incoming, Outgoing, PrivateLookalike,
        DamagedWhisper, LegacyChannel, System, Unknown
    }

    private sealed record ExpectedLine(string Id, string Marker, string? Username, string Body,
        ChatChannel? Channel, string Language = "English", bool Private = false,
        ChatDirection? Direction = null, string? Recipient = null, bool System = false);

    private sealed record RenderedLine(ExpectedLine Expected, string Header, BenchmarkStyle Style);
    private sealed record Layout(string Id, int Width, int Height, int StageHeight, float FontSize, string Font,
        double PanelTop = .666, double TextLeft = .012, float? WordPadding = null);
    private sealed record VisualCase(string Id, string Layout, string Kind, Bitmap Client, Rectangle? TrustedCrop,
        Rectangle? Composer, IReadOnlyList<ExpectedLine> Expected, bool Border = false, string? Replay = null,
        IReadOnlyList<float>? PlantedTops = null) : IDisposable
    {
        public void Dispose() => Client.Dispose();
    }

    private sealed record ScreenshotAnnotation(string Id, string File, string Layout, Rectangle Client, Rectangle? Chat,
        Rectangle Composer, bool Fictional, ExpectedLine[] Expected);

    private static readonly Color RoomTeal = Color.FromArgb(0, 157, 157);
    private static readonly Color RoomLavender = Color.FromArgb(194, 194, 218);
    private static readonly Color RoomCyan = Color.FromArgb(152, 226, 235);
    private static readonly Color TribeGreen = Color.FromArgb(48, 186, 118);
    private static readonly Color TribeLight = Color.FromArgb(164, 207, 158);

    private static IEnumerable<VisualCase> SyntheticRecognitionCorpus()
    {
        var windowed = new Layout("windowed", 1280, 720, 720, 17, "Tahoma");
        var full = new Layout("fullscreen", 1917, 1077, 1077, 24, "Verdana");
        var maximized = new Layout("maximized", 1917, 991, 991, 21, "Tahoma");
        var centered = new Layout("centered-letterbox", 1700, 930, 750, 17, "Verdana");
        var compact = new Layout("compact-small-font", 1000, 590, 590, 13, "Arial");
        var tabs = full with { Id = "expanded-tab-gutter", PanelTop = .415, TextLeft = .116, FontSize = 21 };
        var dpi = windowed with { Id = "simulated-125-percent", Width = 1600, Height = 900, StageHeight = 900, FontSize = 21.25f };
        var dpi150 = windowed with { Id = "simulated-150-percent", Width = 1920, Height = 1080, StageHeight = 1080, FontSize = 25.5f };

        RenderedLine Room(string id, string marker, string name, string body, BenchmarkStyle style = BenchmarkStyle.Room,
            string language = "English") => new(new(id, marker, name, body, ChatChannel.Room, language), $"[{name}]", style);
        RenderedLine Incoming(string marker, string name, string body, string recipient = "Nova#0001",
            string language = "English", bool mimic = false) => new(
            new(marker, marker, name, body, ChatChannel.Whisper, language, true, ChatDirection.Incoming, recipient),
            $"> [{name}] [{recipient}]", mimic ? BenchmarkStyle.PrivateLookalike : BenchmarkStyle.Incoming);
        RenderedLine Outgoing(string marker, string name, string body) => new(
            new(marker, marker, name, body, ChatChannel.Whisper, Private: true, Direction: ChatDirection.Outgoing),
            $"< [{name}]", BenchmarkStyle.Outgoing);
        RenderedLine Tribe(string marker, string name, string body) => new(
            new(marker, marker, name, body, ChatChannel.Tribe), $"• [{name}]", BenchmarkStyle.Tribe);
        RenderedLine System(string marker, string body) => new(new(marker, marker, null, body, null, System: true),
            "", BenchmarkStyle.System);

        RenderedLine[] reference =
        [
            Room("CyanFirst", "CEDAR", "Hazel#1042", "CEDAR gg, nice drift!", BenchmarkStyle.ShamanCyan),
            Room("ShortShaman", "VIOLET", "Hazel#1042", "VIOLET see you soon", BenchmarkStyle.ShamanCyan),
            System("CEDARFALL", "Room announcement CEDARFALL begins soon"),
            Room("WrappedShaman", "MARBLE", "Hazel#1042", "MARBLE If we wait at the bridge, I can bring the supplies before the next round and show you the shortcut after everyone reaches the safe side.", BenchmarkStyle.ShamanCyan),
            Room("SymbolsShaman", "RIVER", "Hazel#1042", "RIVER 1+2=3, 50% & #tag / [ok]", BenchmarkStyle.ShamanCyan)
        ];
        yield return PaintBenchmark("shaman-clean", maximized, reference);
        yield return PaintBenchmark("shaman-border", maximized, reference, border: true);
        yield return PaintBenchmark("shaman-clipped", maximized, reference, border: true, topOffset: -8);
        yield return PaintBenchmark("shaman-delayed-row", maximized, reference, border: true, topOffset: 9);
        yield return PaintBenchmark("shaman-small", compact, reference, border: true);
        yield return PaintBenchmark("ordinary-fullscreen", full,
        [
            Room("Normal", "CEDAR", "Nova#0001", "CEDAR gg, wp!"),
            Room("Mention", "RIVER", "Yuki_4", "RIVER @Nova is near the bridge"),
            Room("Friend", "HARBOR", "Moss#1234", "HARBOR back in a sec", BenchmarkStyle.RoomFriend),
            Room("Short", "MINT", "A", "MINT e"),
            System("EVENTIDE", "Achievement unlocked EVENTIDE!")
        ]);
        yield return PaintBenchmark("ordinary-maximized", maximized,
        [
            Room("Punctuation", "BEACON", "Ari_4", "BEACON /room test #oops? :D"),
            Room("Tag", "TULIP", "Guest#2222", "TULIP wait! 09:45 +1"),
            Room("PinkShaman", "LOTUS", "Quill", "LOTUS return to the left platform", BenchmarkStyle.ShamanPink),
            Room("GoldShaman", "PINE", "Moss", "PINE stay under the yellow light", BenchmarkStyle.ShamanGold)
        ]);
        RenderedLine[] whispers =
        [
            Incoming("HARBOR", "Reed#2050", "HARBOR private note"),
            Outgoing("ROWAN", "Nova#0001", "ROWAN got it"),
            Incoming("VIOLET", "Peer2", "VIOLET [Room] [Other] inner brackets", mimic: true),
            new(new("AmbiguousPrivate", "ORCHID", "Peer2", "ORCHID don't treat this as public", ChatChannel.Whisper, Private: true),
                "[Peer2]", BenchmarkStyle.DamagedWhisper),
            Room("InMixedFeed", "EMBER", "Moss", "EMBER waiting here")
        ];
        yield return PaintBenchmark("whispers-room-feed", windowed, whispers);
        yield return PaintBenchmark("whispers-expanded-tabs", tabs, whispers, border: true);
        yield return PaintBenchmark("whispers-small-font", compact, whispers);
        yield return PaintBenchmark("whispers-dpi-150", dpi150, whispers);
        yield return PaintBenchmark("mixed-channel-styles", centered,
        [
            Tribe("GROVE", "Moss#1004", "GROVE guild event tomorrow"),
            new(new("OldUserChannel", "QUARTZ", "Mira", "QUARTZ channel hello", ChatChannel.General),
                "[20:13] [Mira]", BenchmarkStyle.LegacyChannel),
            new(new("UnknownBracket", "MIST", "Mystery", "MIST unidentified source", null),
                "[Mystery]", BenchmarkStyle.Unknown),
            Room("StandardMixed", "FLINT", "Tern", "FLINT use the spacebar now"),
            System("ASHFALL", "Thanks to ASHFALL, we gathered 13 cheese!"),
            System("PINECONE", "PINECONE is now your shaman, follow them!"),
        ]);
        yield return PaintBenchmark("textual-aliases-control", windowed,
        [
            new(new("LabeledRoom", "RIVER", "Moss", "RIVER synthetic explicit label", ChatChannel.Room),
                "[Room] [Moss]", BenchmarkStyle.Room),
            new(new("LabeledTribe", "GROVE", "Mira", "GROVE textual label", ChatChannel.Tribe),
                "[Tribe] [Mira]", BenchmarkStyle.Tribe),
            new(new("LabeledWhisper", "CORAL", "Nova", "CORAL textual whisper", ChatChannel.Whisper,
                Private: true, Direction: ChatDirection.Incoming),
                "Whisper from [Nova]:", BenchmarkStyle.Incoming)
        ]);
        yield return PaintBenchmark("unknown-style-collision", windowed,
        [
            new(new("ModulePaletteCollision", "SATURN", "DisplayBot", "SATURN ambiguous module-style announcement", null),
                "[DisplayBot]", BenchmarkStyle.Room),
            new(new("ColonFallback", "WILLOW", "Shell", "WILLOW colon format without a reliable channel", null),
                "Shell:", BenchmarkStyle.Unknown),
            Room("AdjacentNativeRoom", "YARROW", "Moss", "YARROW compare actual room styling")
        ]);
        RenderedLine[] multilingual =
        [
            Room("French", "FLEUR", "Maëlle#4150", "FLEUR à bientôt, ça marche !", language: "French"),
            Room("Portuguese", "CEDRO", "João#5182", "CEDRO coração, ação e queijo", language: "Portuguese"),
            Room("Turkish", "IRMAK", "Işık#4750", "IRMAK bugün görüşürüz", language: "Turkish"),
            Room("Russian", "NEVA", "Мышь7", "NEVA привет, удачи!", language: "Russian"),
            Room("Greek", "DELTA", "Μύρτο", "DELTA γεια σου, καλή τύχη", language: "Greek")
        ];
        yield return PaintBenchmark("multilingual-centered", centered, multilingual);
        yield return PaintBenchmark("multilingual-dpi-125", dpi, multilingual, border: true);
        yield return PaintBenchmark("multilingual-small", compact, multilingual);
        yield return PaintBenchmark("private-newline-lookalikes", tabs,
        [
            Room("PublicBefore", "JASPER", "Quill#3005", "JASPER Since we're waiting at the stone bridge, let's find a short route to the supplies and a safer place to wait for the next round."),
            Incoming("FENNEC", "Nox#5200", "FENNEC a very long private message with enough content to go onto the next line when displayed in a narrow chat area and remain entirely private"),
            Outgoing("ONYX", "Nova#0001", "ONYX private reply"),
            System("SOLSTICE", "Shaman announcement SOLSTICE")
        ]);
        var again = Room("RepeatOne", "COPPER", "Moss17", "COPPER same again");
        var second = again with { Expected = again.Expected with { Id = "RepeatTwo" } };
        var pre = Room("Anchor", "JUNIPER", "Reed", "JUNIPER earlier");
        var next = Room("New", "PEBBLE", "Mira", "PEBBLE newer");
        yield return PaintBenchmark("repeat-first", windowed, [pre, again], replay: "first");
        yield return PaintBenchmark("repeat-second", windowed, [pre, again, second], replay: "second");
        yield return PaintBenchmark("repeat-scrolled", windowed, [again, second, next], replay: "scrolled");
        yield return PaintBenchmark("empty-chat", windowed, []);
        yield return PaintNoChat("login-like");
        yield return PaintNoChat("composer-only");
    }

    private static IEnumerable<VisualCase> TextAccuracyHoldout()
    {
        // Reused frozen holdout from OCR Engine Evaluation 01.
        var border = new Layout("holdout-1280", 1280, 760, 760, 18, "Verdana", .64);
        var compact = new Layout("holdout-letterbox", 1460, 820, 690, 16, "Tahoma", .54, .116);
        var wide = new Layout("holdout-wide", 1700, 960, 960, 22, "Arial", .62);
        yield return PaintBenchmark("holdout-shaman-geometry", border,
        [
            new(new("AlderStart", "ALDER", "Auburn#4710", "ALDER quick, that worked :D", ChatChannel.Room),
                "[Auburn#4710]", BenchmarkStyle.ShamanCyan),
            new(new("LongJunco", "JUNCO", "Auburn#4710", "JUNCO I left the spare supplies beside the stone arch, where the snow begins, and will bring them back when the last runners turn around.", ChatChannel.Room),
                "[Auburn#4710]", BenchmarkStyle.ShamanCyan),
            new(new("Sentinel", "FROSTLINE", null, "Room announcement FROSTLINE starts next", null, System: true),
                "", BenchmarkStyle.System)
        ], border: true) with { Kind = "synthetic-holdout" };
        yield return PaintBenchmark("holdout-private-mix", compact,
        [
            new(new("Bramble", "BRAMBLE", "Lynx#9207", "BRAMBLE [Room] [Lynx] keep this between us", ChatChannel.Whisper,
                Private: true, Direction: ChatDirection.Incoming, Recipient: "Ibis#8791"),
                "> [Lynx#9207] [Ibis#8791]", BenchmarkStyle.Incoming),
            new(new("Driftwood", "DRIFTWOOD", "Ibis#8791", "DRIFTWOOD understood, thanks", ChatChannel.Whisper,
                Private: true, Direction: ChatDirection.Outgoing), "< [Ibis#8791]", BenchmarkStyle.Outgoing),
            new(new("Wren", "WREN", "Tess", "WREN tribe gathering later", ChatChannel.Tribe), "• [Tess]", BenchmarkStyle.Tribe),
            new(new("Otter", "OTTER", "Lynx#9207", "OTTER this one is in the room", ChatChannel.Room), "[Lynx#9207]", BenchmarkStyle.Room)
        ]) with { Kind = "synthetic-holdout" };
        yield return PaintBenchmark("holdout-unicode", wide,
        [
            new(new("Torrent", "TORRENT", "Éloïse#4057", "TORRENT Chloé, déjà rentrée ?", ChatChannel.Room, "French"),
                "[Éloïse#4057]", BenchmarkStyle.Room),
            new(new("Acacia", "ACACIA", "Núria#9712", "ACACIA até amanhã, coração!", ChatChannel.Room, "Portuguese"),
                "[Núria#9712]", BenchmarkStyle.Room),
            new(new("Spruce", "SPRUCE", "Çağla", "SPRUCE bugün şansımız var", ChatChannel.Room, "Turkish"),
                "[Çağla]", BenchmarkStyle.Room),
            new(new("Icecap", "ICECAP", "Зоя#3027", "ICECAP хорошего вечера", ChatChannel.Room, "Russian"),
                "[Зоя#3027]", BenchmarkStyle.Room)
        ]) with { Kind = "synthetic-holdout" };
    }

    private static VisualCase PaintBenchmark(string id, Layout layout, IReadOnlyList<RenderedLine> lines,
        bool border = false, int topOffset = 0, string? replay = null)
    {
        var client = new Bitmap(layout.Width, layout.Height, PixelFormat.Format32bppRgb);
        try
        {
            var stageWidth = layout.StageHeight * 4 / 3;
            var stageLeft = (layout.Width - stageWidth) / 2;
            var stageTop = (layout.Height - layout.StageHeight) / 2;
            int X(double f) => stageLeft + (int)Math.Round(stageWidth * f);
            int Y(double f) => stageTop + (int)Math.Round(layout.StageHeight * f);
            var top = Y(layout.PanelTop);
            var bottom = Y(.961);
            var left = X(layout.TextLeft);
            var right = X(.595);
            var crop = Rectangle.FromLTRB(left - 3, top + 3, right, bottom);
            var composer = Rectangle.FromLTRB(X(.09), Y(.963), X(.594), Y(.999));
            using var g = Graphics.FromImage(client);
            g.Clear(Color.FromArgb(106, 116, 149));
            using var map = new SolidBrush(Color.FromArgb(112, 177, 217));
            g.FillRectangle(map, stageLeft, stageTop, stageWidth, layout.StageHeight);
            using var wood = new SolidBrush(Color.FromArgb(61, 42, 29));
            using var lip = new SolidBrush(Color.FromArgb(92, 63, 41));
            using var box = new SolidBrush(Color.FromArgb(40, 27, 18));
            g.FillRectangle(wood, stageLeft, top, X(.606) - stageLeft, stageTop + layout.StageHeight - top);
            g.FillRectangle(lip, stageLeft, top, right - stageLeft, Math.Max(4, layout.StageHeight / 138));
            using var grain = new Pen(Color.FromArgb(54, 37, 25));
            for (var y = top + 24; y < bottom - 10; y += layout.StageHeight / 32)
                g.DrawLine(grain, stageLeft + 12, y, right - 8, y + (y % 5 - 3));
            g.FillRectangle(box, composer.X, composer.Y, X(.486) - composer.X, composer.Height);
            var button = Math.Max(8, stageWidth / 92);
            g.FillRectangle(Brushes.Orange, X(.492), Y(.975), button, button);
            g.FillRectangle(Brushes.YellowGreen, X(.551), Y(.975), button, button);
            g.FillRectangle(Brushes.YellowGreen, X(.578), Y(.975), button, button);
            using var font = new Font(layout.Font, layout.FontSize, GraphicsUnit.Pixel);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var composerInk = new SolidBrush(RoomTeal);
            g.DrawString("[Room] : DRAFT_CANARY", font, composerInk, composer.X + 2, composer.Y + 2, StringFormat.GenericTypographic);
            if (layout.TextLeft > .08)
                g.DrawString("> #Room\n#event\n#time", font, composerInk, X(.013), top + 8, StringFormat.GenericTypographic);
            if (border) PaintBenchmarkOrnament(g, crop, layout.FontSize);
            var yText = top + Math.Max(8, layout.FontSize * .48f) + topOffset;
            var leading = layout.FontSize * 1.12f;
            var state = g.Save();
            var planted = new List<float>();
            g.SetClip(crop);
            foreach (var line in lines)
            {
                planted.Add(yText - crop.Top);
                var (header, body) = Ink(line.Style);
                using var headerInk = new SolidBrush(header);
                using var bodyInk = new SolidBrush(body);
                var xText = (float)left;
                if (line.Header.Length > 0)
                {
                    g.DrawString(line.Header, font, headerInk, xText, yText, StringFormat.GenericTypographic);
                    xText += TextWidth(g, line.Header + " ", font, layout.WordPadding);
                }
                foreach (var word in line.Expected.Body.Split(' '))
                {
                    var width = TextWidth(g, word + " ", font, layout.WordPadding);
                    if (xText + width > right - 5 && xText > left + 1) { xText = left; yText += leading; }
                    g.DrawString(word, font, bodyInk, xText, yText, StringFormat.GenericTypographic);
                    xText += width;
                }
                yText += leading;
            }
            g.Restore(state);
            if (lines.Count > 0 && yText - leading + layout.FontSize > bottom)
                throw new InvalidOperationException($"Benchmark fixture {id} extends past the annotated message area.");
            return new VisualCase(id, layout.Id, "synthetic", client, crop, composer,
                lines.Select(line => line.Expected).ToArray(), border, replay, planted);
        }
        catch { client.Dispose(); throw; }
    }

    private static float TextWidth(Graphics g, string text, Font font, float? wordPadding = null) =>
        g.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic).Width + (wordPadding ?? font.Size * .17f);

    private static void PaintBenchmarkOrnament(Graphics g, Rectangle crop, float size)
    {
        var edge = Math.Max(5, (int)(size * .55));
        using var gold = new SolidBrush(Color.FromArgb(183, 132, 37));
        using var leaf = new SolidBrush(Color.FromArgb(91, 132, 38));
        g.FillPolygon(gold, [new Point(crop.Left - 3, crop.Top + 1), new(crop.Left + edge, crop.Top + 3),
            new(crop.Left + 2, crop.Top + edge + 6)]);
        g.FillPolygon(leaf, [new Point(crop.Right - edge, crop.Top), new(crop.Right - 1, crop.Top + edge),
            new(crop.Right - edge / 2, crop.Top + edge + 3)]);
        g.FillRectangle(gold, crop.Right - edge, crop.Top + 4, edge - 2, 3);
    }

    private static (Color Header, Color Body) Ink(BenchmarkStyle style) => style switch
    {
        BenchmarkStyle.Room => (RoomTeal, RoomLavender),
        BenchmarkStyle.ShamanCyan => (RoomTeal, RoomCyan),
        BenchmarkStyle.ShamanPink => (RoomTeal, Color.FromArgb(254, 177, 252)),
        BenchmarkStyle.ShamanGold => (RoomTeal, Color.FromArgb(250, 222, 85)),
        BenchmarkStyle.RoomFriend => (Color.FromArgb(41, 137, 76), RoomLavender),
        BenchmarkStyle.Tribe => (TribeGreen, TribeLight),
        BenchmarkStyle.Incoming or BenchmarkStyle.PrivateLookalike or BenchmarkStyle.DamagedWhisper =>
            (Color.FromArgb(230, 141, 67), Color.FromArgb(240, 167, 142)),
        BenchmarkStyle.Outgoing => (Color.FromArgb(237, 204, 141), Color.FromArgb(237, 204, 141)),
        BenchmarkStyle.LegacyChannel => (Color.FromArgb(240, 197, 254), Color.FromArgb(202, 165, 206)),
        BenchmarkStyle.System => (Color.Empty, Color.FromArgb(108, 119, 193)),
        _ => (Color.Gainsboro, Color.Gainsboro)
    };

    private static VisualCase PaintNoChat(string id)
    {
        var canvas = new Bitmap(1280, 720);
        using var g = Graphics.FromImage(canvas);
        g.Clear(Color.FromArgb(106, 116, 149));
        using var font = new Font("Tahoma", 18, GraphicsUnit.Pixel);
        var composer = new Rectangle(180, 666, 510, 36);
        g.FillRectangle(Brushes.SaddleBrown, composer);
        g.DrawString(id == "login-like" ? "FICTIONAL LOGIN CANARY" : "DRAFT_CANARY", font, Brushes.White, composer.Location);
        return new(id, "windowed", "synthetic", canvas, null, composer, []);
    }

    private static IEnumerable<VisualCase> LoadBenchmarkScreenshots(string manifest)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());
        var inputs = JsonSerializer.Deserialize<ScreenshotAnnotation[]>(File.ReadAllText(manifest), options)
            ?? throw new InvalidDataException("Missing screenshot annotations.");
        foreach (var item in inputs)
        {
            var path = Path.GetFullPath(item.File, Path.GetDirectoryName(manifest)!);
            if (new FileInfo(path).Length > 25_000_000) throw new InvalidDataException($"Screenshot {item.Id} is too large.");
            using var screenshot = new Bitmap(path);
            if ((long)screenshot.Width * screenshot.Height > 16_000_000 ||
                !new Rectangle(0, 0, screenshot.Width, screenshot.Height).Contains(item.Client) ||
                item.Client.Width < 320 || item.Client.Height < 240)
                throw new InvalidDataException($"Screenshot {item.Id} has an invalid client rectangle.");
            var bounds = new Rectangle(Point.Empty, item.Client.Size);
            if (item.Composer.IsEmpty || !bounds.Contains(item.Composer) ||
                (item.Chat is { } chat && (!bounds.Contains(chat) || chat.Height < 10 ||
                                          chat.Width < 20 || chat.Bottom > item.Composer.Top)))
                throw new InvalidDataException($"Screenshot {item.Id} must use client-relative regions with the message list above the composer.");
            if ((!item.Fictional && item.Expected.Length != 0) || (item.Fictional && (item.Chat is null || item.Expected.Length == 0)))
                throw new InvalidDataException($"Screenshot {item.Id} has inconsistent fictional-content approval or ground truth.");
            yield return new(item.Id, item.Layout, item.Fictional ? "authentic-fictional" : "authentic-layout-only",
                screenshot.Clone(item.Client, PixelFormat.Format32bppRgb), item.Chat, item.Composer, item.Expected,
                item.Id.Contains("border", StringComparison.OrdinalIgnoreCase));
        }
    }
}
