using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Rectangle = System.Drawing.Rectangle;

namespace TFMChatLogger.App;

/// <summary>Finds the wood chat panel in a verified Transformice client frame.</summary>
public static class ChatPanelLocator
{
    public static Rectangle? Find(Bitmap frame)
    {
        if (frame.Width < 320 || frame.Height < 240) return null;
        using var pixels = new Pixels(frame);
        var stage = FindStage(pixels);
        if (stage.Width < 320) return null;
        int X(double fraction) => stage.Left + (int)Math.Round(stage.Width * fraction);
        int Y(double fraction) => stage.Top + (int)Math.Round(stage.Height * fraction);

        // The dark text box and the orange/green controls are visible even when chat is empty.
        if (RowFraction(pixels, X(.19), X(.47), Y(.986), IsInputBackground) < .75 ||
            !ContainsColor(pixels, X(.486), X(.512), Y(.969), Y(.995), IsOrange) ||
            !ContainsColor(pixels, X(.543), X(.567), Y(.969), Y(.995), IsGreen) ||
            !ContainsColor(pixels, X(.57), X(.594), Y(.969), Y(.995), IsGreen))
            return null;

        var bottom = Y(.961);
        var top = FindPanelTop(pixels, stage, X(.18), X(.58), bottom);
        if (top is null) return null;

        // Chat tabs can occupy the left side. Look for the left bracket of a player
        // line or a consistent indentation beyond a blank gutter before cropping.
        var left = FindMessageLeft(pixels, stage, top.Value, bottom);
        return left is null ? null : Rectangle.FromLTRB(left.Value, top.Value, X(.595), bottom);
    }

    private static Rectangle FindStage(Pixels pixels)
    {
        int top = 0, bottom = pixels.Height;
        bool IsMatteRow(int y) => RowFraction(pixels, pixels.Width * 3 / 8, pixels.Width * 5 / 8, y, IsMatte) >= .97;
        while (top < bottom && IsMatteRow(top)) top++;
        while (bottom > top && IsMatteRow(bottom - 1)) bottom--;
        var height = Math.Min(bottom - top, pixels.Width * 3 / 4);
        var width = height * 4 / 3;
        return new Rectangle((pixels.Width - width) / 2, top + (bottom - top - height) / 2, width, height);
    }

    private static int? FindPanelTop(Pixels pixels, Rectangle stage, int left, int right, int bottom)
    {
        int step = Math.Max(2, (int)Math.Round(stage.Height * .003));
        for (int y = bottom - 5 * step; y > stage.Top + stage.Height * .14; y--)
        {
            if (RowFraction(pixels, left, right, y, IsPanelWood) < .78 ||
                RowFraction(pixels, left, right, y + step, IsPanelWood) < .70)
                continue;

            // A horizontal wooden lip separates the message list from the map.
            // Reject isolated stripes in the wood grain and transitions through text.
            double lip = RowFraction(pixels, left, right, y, c => IsPanelWood(c) && c.R >= 72);
            double contrast = 0;
            for (int i = 0; i < 48; i++)
            {
                int x = left + (right - left) * i / 48;
                var upper = pixels.At(x, y - step);
                var lower = pixels.At(x, y);
                if (IsPanelWood(lower) && lower.R - upper.R >= 18) contrast++;
                else if (IsPanelWood(lower) && !IsPanelWood(upper)) contrast++;
            }
            if (lip >= .60 && contrast >= 32 &&
                HasWoodBelow(pixels, left, right, y, bottom, step))
                return y + 1;
        }
        return null;
    }

    private static bool HasWoodBelow(Pixels pixels, int left, int right, int top, int bottom, int step)
    {
        int consistent = 0, total = 0;
        for (int y = top + 2 * step; y < bottom; y += step)
        {
            total++;
            if (RowFraction(pixels, left, right, y, IsPanelWood) >= .64) consistent++;
        }
        return total >= 4 && consistent >= .88 * total;
    }

    private static int? FindMessageLeft(Pixels pixels, Rectangle stage, int top, int bottom)
    {
        int X(double f) => stage.Left + (int)Math.Round(stage.Width * f);
        int glyphHeight = Math.Max(5, stage.Height / 85);
        if (HasChatPrefix(pixels, X(.007), X(.018), top, bottom, glyphHeight))
            return X(.008);

        // Require several text rows with a common start after the tabs column.
        // If the left edge is ambiguous, wait for a clearer frame.
        int stride = Math.Max(1, stage.Width / 750);
        for (int x = X(.086); x <= X(.143); x += stride)
        {
            int lines = 0, last = top - glyphHeight;
            for (int y = top + glyphHeight / 2; y < bottom; y++)
            {
                if (y - last < glyphHeight ||
                    RowFraction(pixels, x - glyphHeight, x - stride, y, IsText) > .07 ||
                    RowFraction(pixels, x, x + glyphHeight, y, IsText) < .24)
                    continue;
                last = y;
                lines++;
            }
            if (lines >= 3 && HasChatPrefix(pixels, x, x + 2 * stride, top, bottom, glyphHeight))
                return x - stride;
        }
        return null;
    }

    private static bool HasChatPrefix(Pixels pixels, int left, int right, int top, int bottom, int glyphHeight) =>
        HasBracket(pixels, left, right, top, bottom, glyphHeight, IsTeal) ||
        HasWhisperPrefix(pixels, left, right, top, bottom, glyphHeight);

    private static bool HasWhisperPrefix(Pixels pixels, int left, int right, int top, int bottom, int glyphHeight)
    {
        // Whispers have a warm-colored angle marker, a space, and a bracketed name.
        // Require ink in the marker and a separate bracket on the same line.
        for (int x = left; x <= right; x++)
        {
            for (int y = top + glyphHeight; y + glyphHeight * 2 < bottom; y++)
            {
                if (!IsWhisperInk(pixels.At(x, y))) continue;
                if (HasBracket(pixels, x + glyphHeight / 2, x + glyphHeight * 2, y - glyphHeight,
                    y + glyphHeight * 2, glyphHeight, IsWhisperInk))
                    return true;
            }
        }
        return false;
    }

    private static bool HasBracket(Pixels pixels, int left, int right, int top, int bottom, int glyphHeight, Func<Rgb, bool> isInk)
    {
        int arm = Math.Max(2, glyphHeight / 4);
        for (int x = left; x <= right; x++)
        {
            for (int y = top; y < bottom - glyphHeight; y++)
            {
                if (!isInk(pixels.At(x, y))) continue;
                int start = y;
                while (y < bottom && isInk(pixels.At(x, y))) y++;
                int length = y - start;
                if (length < glyphHeight || length > glyphHeight * 2.45) continue;
                if (isInk(pixels.At(x + arm, start)) && isInk(pixels.At(x + arm, y - 1)) &&
                    !isInk(pixels.At(x + arm, start + length / 2)))
                    return true;
            }
        }
        return false;
    }

    private static double RowFraction(Pixels pixels, int left, int right, int y, Func<Rgb, bool> test)
    {
        int hits = 0, samples = Math.Min(48, right - left);
        if (samples < 1) return 0;
        for (int i = 0; i < samples; i++)
            if (test(pixels.At(left + (right - left) * i / samples, y))) hits++;
        return (double)hits / samples;
    }

    private static bool ContainsColor(Pixels pixels, int left, int right, int top, int bottom, Func<Rgb, bool> test)
    {
        int hits = 0;
        for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
                if (test(pixels.At(x, y))) hits++;
        return hits >= (right - left) * (bottom - top) * .045;
    }

    private static bool IsMatte(Rgb c) => c.R is >= 91 and <= 125 && c.G - c.R is >= 6 and <= 13 && c.B - c.G is >= 25 and <= 38;
    private static bool IsPanelWood(Rgb c) => c.R is >= 38 and <= 110 && c.R - c.G is >= 10 and <= 39 && c.G - c.B is >= 5 and <= 27;
    private static bool IsInputBackground(Rgb c) => c.R is >= 31 and <= 47 && c.G is >= 19 and <= 31 && c.B is >= 12 and <= 24;
    private static bool IsOrange(Rgb c) => c.R >= 155 && c.G >= 72 && c.R - c.G >= 20 && c.G - c.B >= 25;
    private static bool IsGreen(Rgb c) => c.G >= 105 && c.G - c.R >= 15 && c.G - c.B >= 45;
    private static bool IsTeal(Rgb c) => c.G >= 90 && c.G - c.R >= 50 && Math.Abs(c.B - c.G) < 30;
    private static bool IsWhisperInk(Rgb c) => c.R >= 145 && c.G >= 95 && c.B >= 65 &&
        c.R - c.G is >= 14 and <= 86 && c.G - c.B is >= 8 and <= 70;
    private static bool IsText(Rgb c) => IsTeal(c) || (c.R >= 112 && c.G >= 92 && c.B >= 80);

    private readonly record struct Rgb(byte R, byte G, byte B);

    private sealed class Pixels : IDisposable
    {
        private readonly byte[] _data;
        public int Width { get; }
        public int Height { get; }

        public Pixels(Bitmap frame)
        {
            Width = frame.Width;
            Height = frame.Height;
            int length = checked(Width * Height * 4);
            _data = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                var bits = frame.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    if (bits.Stride == Width * 4) Marshal.Copy(bits.Scan0, _data, 0, length);
                    else
                        for (int y = 0; y < Height; y++)
                            Marshal.Copy(bits.Scan0 + y * bits.Stride, _data, y * Width * 4, Width * 4);
                }
                finally { frame.UnlockBits(bits); }
            }
            catch { Dispose(); throw; }
        }

        public Rgb At(int x, int y)
        {
            int offset = (y * Width + x) * 4;
            return new Rgb(_data[offset + 2], _data[offset + 1], _data[offset]);
        }

        public void Dispose() => ArrayPool<byte>.Shared.Return(_data, clearArray: true);
    }
}
