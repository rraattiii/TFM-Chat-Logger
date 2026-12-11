using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;
using TFMChatLogger.App;
using TFMChatLogger.Core;

namespace TFMChatLogger.Tests;

internal sealed class OfflineChatWindow : Forms.Form
{
    private Image? _frame;
    public OfflineChatWindow()
    {
        Text = "TFM Offline Chat Fixture — fictional data";
        ClientSize = new Size(1280, 720);
        StartPosition = Forms.FormStartPosition.CenterScreen;
        DoubleBuffered = true;
    }

    internal void SetScene(params string[] lines)
    {
        var next = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(next)) PaintScene(graphics, ClientSize, lines);
        SetFrame(next);
    }

    internal void SetNoChatScene()
    {
        var next = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(next))
        {
            graphics.Clear(Color.LightSteelBlue);
            using var font = new Font("Tahoma", 26, GraphicsUnit.Pixel);
            graphics.DrawString("FICTIONAL LOGIN MARKER 03", font, Brushes.Black, 120, ClientSize.Height / 2);
        }
        SetFrame(next);
    }

    internal void SetFrame(Bitmap next)
    {
        _frame?.Dispose();
        _frame = next;
        Invalidate();
        Update();
    }

    protected override void OnPaint(Forms.PaintEventArgs e)
    {
        base.OnPaint(e);
        Render(e.Graphics);
    }

    protected override void WndProc(ref Forms.Message message)
    {
        // Both print messages are addressed to the fixture's own HWND.
        if (message.Msg is 0x0317 or 0x0318 && message.WParam != IntPtr.Zero)
        {
            using var graphics = Graphics.FromHdc(message.WParam);
            Render(graphics);
            message.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref message);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _frame?.Dispose();
        base.Dispose(disposing);
    }

    private void Render(Graphics graphics)
    {
        if (_frame is not null) graphics.DrawImageUnscaled(_frame, 0, 0);
        else graphics.Clear(Color.SlateBlue);
    }

    internal static Point DraftPoint(Size client)
    {
        var (stageLeft, stageWidth, stageHeight) = Stage(client);
        return new Point(stageLeft + (int)(stageWidth * .12), (int)(stageHeight * .982));
    }

    private static (int left, int width, int height) Stage(Size client)
    {
        var height = Math.Min(client.Height, client.Width * 3 / 4);
        var width = height * 4 / 3;
        return ((client.Width - width) / 2, width, height);
    }

    internal static void PaintScene(Graphics g, Size size, string[] lines)
    {
        var (left, stageWidth, height) = Stage(size);
        int X(double ratio) => left + (int)Math.Round(ratio * stageWidth);
        int Y(double ratio) => (int)Math.Round(ratio * height);
        g.Clear(Color.FromArgb(106, 116, 149));
        var top = Y(.64);
        using var sky = new SolidBrush(Color.FromArgb(101, 178, 221));
        using var wood = new SolidBrush(Color.FromArgb(62, 42, 29));
        using var lip = new SolidBrush(Color.FromArgb(91, 61, 40));
        using var field = new SolidBrush(Color.FromArgb(40, 27, 18));
        g.FillRectangle(sky, left, 0, stageWidth, height);
        g.FillRectangle(wood, left, top, X(.604) - left, height - top);
        g.FillRectangle(lip, left, top, X(.60) - left, Math.Max(5, height / 122));
        g.FillRectangle(field, X(.09), Y(.964), X(.485) - X(.09), Y(.999) - Y(.964));
        g.FillRectangle(Brushes.Orange, X(.492), Y(.977), Math.Max(8, stageWidth / 98), 9);
        foreach (var button in new[] { .551, .578 })
            g.FillRectangle(Brushes.YellowGreen, X(button), Y(.977), Math.Max(8, stageWidth / 98), 9);
        var draft = DraftPoint(size);
        g.FillRectangle(Brushes.Magenta, draft.X, draft.Y, 4, 4);
        using var draftFont = new Font("Tahoma", 10, GraphicsUnit.Pixel);
        g.DrawString("DRAFT_ONLY_02", draftFont, Brushes.White, X(.14), Y(.969), StringFormat.GenericTypographic);

        var rowHeight = Math.Max(21, height / 27);
        var bracketHeight = Math.Max(10, height / 60);
        using var font = new Font("Tahoma", Math.Max(16, height / 39), GraphicsUnit.Pixel);
        using var prefix = new Pen(Color.FromArgb(6, 179, 172), 1);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        for (var index = 0; index < lines.Length; index++)
        {
            var y = top + 12 + rowHeight * index;
            var text = lines[index];
            g.DrawString(text, font, Brushes.White, X(text.StartsWith(' ') ? .05 : .023),
                y - 1, StringFormat.GenericTypographic);
        }

        var anchorX = X(.007);
        var anchorY = Y(.96) - bracketHeight - 2;
        g.DrawLines(prefix, [new Point(anchorX + 3, anchorY), new(anchorX, anchorY),
            new(anchorX, anchorY + bracketHeight), new(anchorX + 3, anchorY + bracketHeight)]);
    }
}

internal sealed class OfflineWindowCapture : IAutomaticChatRegionCapture
{
    private nint _fixture;
    private int _nativeFrames;
    private int _acceptedCrops;
    private int _draftInClient;
    private int _draftInCrop;

    internal int NativeFrames => Volatile.Read(ref _nativeFrames);
    internal int AcceptedCrops => Volatile.Read(ref _acceptedCrops);
    internal int DraftInClient => Volatile.Read(ref _draftInClient);
    internal int DraftInCrop => Volatile.Read(ref _draftInCrop);

    internal void BindFixture(OfflineChatWindow? fixture) =>
        Volatile.Write(ref _fixture, fixture?.Handle ?? IntPtr.Zero);

    public bool IsGameAvailable => CurrentFixture() != IntPtr.Zero;

    private nint CurrentFixture()
    {
        var hwnd = Volatile.Read(ref _fixture);
        if (hwnd == IntPtr.Zero || GetForegroundWindow() != hwnd || IsIconic(hwnd) || !IsWindow(hwnd))
            return IntPtr.Zero;
        GetWindowThreadProcessId(hwnd, out var pid);
        // Never select another HWND, even if a real game is the foreground window.
        return pid == (uint)Environment.ProcessId ? hwnd : IntPtr.Zero;
    }

    public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken token) =>
        Task.Run(() => Capture(region, token) ?? throw new InvalidOperationException("The synthetic selection is outside the detected chat."), token);

    public Task<byte[]?> CaptureChatAsync(CancellationToken token) => Task.Run(() => Capture(null, token), token);

    private byte[]? Capture(ChatRegion? region, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var hwnd = CurrentFixture();
        if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out var bounds) || bounds.Right < 320 || bounds.Bottom < 240)
            return null;
        var size = new Size(bounds.Right, bounds.Bottom);
        using var frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(frame))
        {
            var hdc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, hdc, 1)) return null;
            }
            finally { graphics.ReleaseHdc(hdc); }
        }

        token.ThrowIfCancellationRequested();
        if (CurrentFixture() != hwnd) return null;
        Interlocked.Increment(ref _nativeFrames);
        var draft = OfflineChatWindow.DraftPoint(size);
        var draftPresent = frame.GetPixel(draft.X, draft.Y).ToArgb() == Color.Magenta.ToArgb();
        if (draftPresent) Interlocked.Increment(ref _draftInClient);
        var detected = ChatPanelLocator.Find(frame);
        if (detected is not { } crop) return null;
        if (region is { } selection)
        {
            if (!selection.IsValid) return null;
            var requested = new Rectangle((int)(selection.X * size.Width), (int)(selection.Y * size.Height),
                (int)(selection.Width * size.Width), (int)(selection.Height * size.Height));
            if (!GameChatCapture.IsInsideChat(crop, requested)) return null;
            crop = requested;
        }
        if (CurrentFixture() != hwnd) return null;
        Interlocked.Increment(ref _acceptedCrops);
        if (draftPresent && crop.Contains(draft)) Interlocked.Increment(ref _draftInCrop);
        using var chat = frame.Clone(crop, PixelFormat.Format32bppRgb);
        using var png = new MemoryStream();
        chat.Save(png, ImageFormat.Png);
        return png.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint hdc, uint flags);
}
