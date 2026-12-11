using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using TFMChatLogger.Core;
using Rectangle = System.Drawing.Rectangle;

namespace TFMChatLogger.App;

/// <summary>Corroborates ordinary room rows against the original message-list pixels, using OCR word bounds.</summary>
internal static partial class RoomOcrLayout
{
    private const string TsvHeader = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext";

    [GeneratedRegex(@"^\[[\p{L}\p{M}\p{N}_*+-]{1,35}(?:#[0-9]{4})?\]$", RegexOptions.CultureInvariant)]
    private static partial Regex BracketedName();

    [GeneratedRegex(@"^(?:\||\{\[?|\*~)(?<name>[\p{L}\p{M}\p{N}_*+-]{1,35}(?:#[0-9]{4})?)(?:\]|\|)$", RegexOptions.CultureInvariant)]
    private static partial Regex DamagedBrackets();

    internal static JournalOcrResult Read(string tsv, Bitmap crop, CancellationToken cancellationToken)
    {
        var source = tsv.Split('\n');
        if (source.Length == 0 || source[0].TrimEnd('\r') != TsvHeader)
            throw new InvalidOperationException("Tesseract did not return a word layout for the chat crop.");

        var words = new List<(LineKey Key, Word Word)>();
        foreach (var row in source.Skip(1))
        {
            var fields = row.TrimEnd('\r').Split('\t', 12);
            if (fields.Length != 12 || fields[0] != "5" ||
                !int.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out var lineNumber)) continue;
            var text = fields[11].Replace('\t', ' ').Trim();
            if (text.Length == 0) continue;
            var box = ReadBox(fields, crop.Size);
            words.Add((new LineKey(fields[1], string.Join("/", fields[2..4]), lineNumber), new Word(text, box)));
        }

        var transcript = new List<string>();
        var headers = new HashSet<int>();
        var continuations = new HashSet<int>();
        var positions = new Dictionary<int, ChatRowPosition>();
        var chatTextPositions = new List<ChatRowPosition>();
        var visual = new List<(int Index, Rectangle Bounds, RoomPalette Palette)>();
        (Rectangle Bounds, LineKey Key, RoomPalette Palette)? wrapFrom = null;
        foreach (var group in words.GroupBy(row => row.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = group.Select(row => row.Word).ToArray();
            var index = transcript.Count;
            transcript.Add(string.Join(" ", line.Select(word => word.Text)));
            if (line.Any(word => word.Bounds.IsEmpty) ||
                line.Zip(line.Skip(1)).Any(pair => pair.First.Bounds.Left >= pair.Second.Bounds.Left))
            {
                wrapFrom = null;
                continue;
            }

            var first = line[0].Bounds;
            var bounds = line.Select(word => word.Bounds).Aggregate(Rectangle.Union);
            var position = new ChatRowPosition(bounds.Top, bounds.Height, crop.Width, crop.Height);
            positions.Add(index, position);
            var inks = Rectangle.FromLTRB(0, bounds.Top, bounds.Right, bounds.Bottom);
            var atMargin = first.Left <= Math.Max(8, first.Height);
            // An OCR box can also describe a divider, button, or trim.
            // Keep it in the transcript, but require text and chat ink before
            // allowing it to extend the occupied portion of the message list.
            if (atMargin && line.Any(word => word.Text.EnumerateRunes().Any(Rune.IsLetterOrDigit) &&
                HasInk(crop, word.Bounds, IsChatTextInk, 2)))
                chatTextPositions.Add(position);
            RoomPalette? palette = null;
            if (atMargin && line.Length > 1 && !HasInk(crop, inks, IsNonRoomInk, 2))
            {
                if (BracketedName().IsMatch(line[0].Text) && HasTealBrackets(crop, first))
                {
                    if (HasRoomBody(crop, line.Skip(1), RoomPalette.Lavender)) palette = RoomPalette.Lavender;
                    else if (HasRoomBody(crop, line.Skip(1), RoomPalette.ShamanCyan)) palette = RoomPalette.ShamanCyan;
                }
                else
                {
                    // Repair the observed OCR punctuation substitutions only when
                    // both square brackets are independently visible in the cyan row.
                    var damaged = DamagedBrackets().Match(line[0].Text);
                    if (damaged.Success && HasRoomBody(crop, line.Skip(1), RoomPalette.ShamanCyan) &&
                        HasSquareBracketPair(crop, first))
                    {
                        transcript[index] = $"[{damaged.Groups["name"].Value}] {string.Join(" ", line.Skip(1).Select(word => word.Text))}";
                        palette = RoomPalette.ShamanCyan;
                    }
                }
            }
            if (palette.HasValue) headers.Add(index);

            // A wrap must start at the left margin, on the next display line after
            // a visually verified room row that ran to the right edge.
            if (palette is null && atMargin && wrapFrom is { } prior &&
                AdjacentLine(prior.Key, prior.Bounds, group.Key, bounds) &&
                first.Left <= prior.Bounds.Left + first.Height / 2 &&
                bounds.Top - prior.Bounds.Top >= prior.Bounds.Height * .8 && bounds.Top - prior.Bounds.Top <= prior.Bounds.Height * 1.85 &&
                char.IsLetterOrDigit(line[0].Text[0]) &&
                HasRoomBody(crop, line, prior.Palette) && !HasInk(crop, inks, IsOtherText, 2))
            {
                continuations.Add(index);
                palette = prior.Palette;
            }
            if (palette is { } rowPalette) visual.Add((index, inks, rowPalette));
            wrapFrom = palette is { } verified && crop.Width - bounds.Right <= bounds.Height * 3
                ? (bounds, group.Key, verified) : null;
        }
        return new(string.Join("\n", transcript),
            new(headers, continuations, ReadVisualRows(crop, visual, cancellationToken), positions, chatTextPositions));
    }

    private static bool AdjacentLine(LineKey previous, Rectangle before, LineKey current, Rectangle after)
    {
        if (current.Page != previous.Page) return false;
        if (current.Paragraph == previous.Paragraph) return current.Number == previous.Number + 1;
        // The layout engine can start a new paragraph at a visual continuation.
        // Require a plausible physical line gap in addition to the normal color and margin checks.
        var gap = after.Top - before.Bottom;
        return current.Number == 1 && gap >= -1 && gap <= Math.Max(3, before.Height / 2);
    }

    private static Dictionary<int, RoomRowVisual> ReadVisualRows(Bitmap crop,
        List<(int Index, Rectangle Bounds, RoomPalette Palette)> rows, CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, RoomRowVisual>();
        if (rows.Count == 0) return result;
        var data = crop.LockBits(new Rectangle(0, 0, crop.Width, crop.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var line = new byte[crop.Width * 4];
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var top = -1;
                var bottom = -1;
                var count = 0;
                var digest = 14695981039346656037UL;
                for (var y = row.Bounds.Top; y < row.Bounds.Bottom; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, line, 0, line.Length);
                    for (var x = row.Bounds.Left; x < row.Bounds.Right; x++)
                    {
                        var offset = x * 4;
                        var color = Color.FromArgb(line[offset + 2], line[offset + 1], line[offset]);
                        var nameInk = IsRoomName(color);
                        if (!nameInk && !(row.Palette == RoomPalette.Lavender ? IsLavender(color) : IsShamanCyan(color)))
                            continue;
                        if (top == -1) top = y;
                        bottom = y;
                        count++;
                        var point = ((ulong)(y - top) * (uint)crop.Width + (uint)x) * 2 + (nameInk ? 1UL : 0UL);
                        digest = unchecked((digest ^ point) * 1099511628211UL);
                    }
                }
                if (count >= 12) result.Add(row.Index, new(top, bottom - top + 1, crop.Width, digest));
            }
        }
        finally { crop.UnlockBits(data); }
        return result;
    }

    private static Rectangle ReadBox(string[] fields, Size size)
    {
        if (!TryNumber(6, out var x) || !TryNumber(7, out var y) || !TryNumber(8, out var width) ||
            !TryNumber(9, out var height) || width <= 0 || height <= 0 || width > size.Width - x || height > size.Height - y)
            return Rectangle.Empty;
        return new Rectangle(x, y, width, height);

        bool TryNumber(int index, out int value) =>
            int.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool HasTealBrackets(Bitmap crop, Rectangle name)
    {
        if (name.Width < 4) return false;
        var edge = Math.Clamp(name.Height / 3, 2, Math.Min(name.Width, 8));
        return HasInk(crop, new Rectangle(name.Left, name.Top, edge, name.Height), IsRoomName, 3) &&
            HasInk(crop, new Rectangle(name.Right - edge, name.Top, edge, name.Height), IsRoomName, 3);
    }

    private static bool HasSquareBracketPair(Bitmap crop, Rectangle name)
    {
        if (name.Width < 12 || name.Height < 9) return false;
        var left = FindBracketStrokes(crop, name, opening: true);
        var right = FindBracketStrokes(crop, name, opening: false);
        return left.Any(a => right.Any(b => a.X + 6 < b.X && Math.Abs(a.Top - b.Top) <= 2 &&
            Math.Abs(a.Bottom - b.Bottom) <= 2));
    }

    private static List<BracketStroke> FindBracketStrokes(Bitmap crop, Rectangle name, bool opening)
    {
        var margin = Math.Max(5, name.Height / 2);
        var first = opening ? Math.Max(0, name.Left - 2) : Math.Max(name.Left + 4, name.Right - margin);
        var last = opening ? Math.Min(name.Right - 4, name.Left + margin + 2) : Math.Min(crop.Width - 1, name.Right + 1);
        var top = Math.Max(0, name.Top - 2);
        var bottom = Math.Min(crop.Height, name.Bottom + 2);
        var armOffset = opening ? 2 : -2;
        var result = new List<BracketStroke>();
        for (var x = first; x <= last; x++)
        {
            var arm = x + armOffset;
            if ((uint)arm >= (uint)crop.Width) continue;
            for (var y = top; y < bottom;)
            {
                if (!IsRoomName(crop.GetPixel(x, y))) { y++; continue; }
                var start = y;
                while (y < bottom && IsRoomName(crop.GetPixel(x, y))) y++;
                if (y - start < Math.Max(7, name.Height * .65)) continue;
                var middle = start + (y - start) / 2;
                if ((IsRoomName(crop.GetPixel(arm, start)) || IsRoomName(crop.GetPixel(arm, start + 1))) &&
                    (IsRoomName(crop.GetPixel(arm, y - 1)) || IsRoomName(crop.GetPixel(arm, y - 2))) &&
                    !IsRoomName(crop.GetPixel(arm, middle)) && !IsRoomName(crop.GetPixel(arm, middle + 1)))
                    result.Add(new(x, start, y));
            }
        }
        return result;
    }

    private static bool HasInk(Bitmap crop, Rectangle region, Func<Color, bool> predicate, int minimum)
    {
        for (var y = region.Top; y < region.Bottom; y++)
            for (var x = region.Left; x < region.Right; x++)
                if (predicate(crop.GetPixel(x, y)) && --minimum == 0) return true;
        return false;
    }

    private static bool HasRoomBody(Bitmap crop, IEnumerable<Word> words, RoomPalette palette)
    {
        Func<Color, bool> ink = palette == RoomPalette.Lavender ? IsLavender : IsShamanCyan;
        return words.All(word => HasInk(crop, word.Bounds, ink, 2));
    }

    // Use the native teal brackets together with the body ink observed in the
    // supplied room screenshots, including the shaman's distinct #98E2EB.
    private static bool IsRoomName(Color c) => c.R <= 32 && c.G is >= 112 and <= 170 && Math.Abs(c.G - c.B) <= 9;
    private static bool IsLavender(Color c) => c.R is >= 133 and <= 203 && Math.Abs(c.R - c.G) <= 16 &&
        c.B - c.G is >= 12 and <= 33;
    private static bool IsShamanCyan(Color c) => c.R is >= 110 and <= 166 && c.G is >= 151 and <= 235 &&
        c.G - c.R is >= 38 and <= 80 && c.B - c.G is >= 1 and <= 14;
    private static bool IsNonRoomInk(Color c) =>
        c.R >= 136 && c.G >= 100 && c.R - c.G >= 21 ||
        c.G >= 118 && c.G - c.R >= 24 && c.G - c.B >= 17;
    private static bool IsOtherText(Color c) => IsNonRoomInk(c) || IsRoomName(c) ||
        c.G >= 100 && c.B - c.R >= 29 && c.B - c.G >= 31;
    private static bool IsChatTextInk(Color c) => IsLavender(c) || IsShamanCyan(c) || IsOtherText(c);

    private readonly record struct Word(string Text, Rectangle Bounds);
    private readonly record struct LineKey(string Page, string Paragraph, int Number);
    private readonly record struct BracketStroke(int X, int Top, int Bottom);
    private enum RoomPalette { Lavender, ShamanCyan }
}
