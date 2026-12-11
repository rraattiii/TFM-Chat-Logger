using System.Diagnostics;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TFMChatLogger.Core;

namespace TFMChatLogger.App;

public sealed class GameChatCapture : IAutomaticChatRegionCapture
{
    private const string ApprovedSteamImage = "09C24B04A45FEEA84B16D60AE0A799420D9D00910A19B488F08ABF9C3D5021BD";
    private static readonly object IdentityGate = new();
    private static (int Id, DateTime Start, bool Approved)? _knownProcess;
    private readonly SemaphoreSlim _nativeFrame = new(1, 1);
    private readonly Func<bool>? _captureAllowed;
    private readonly Action<string, Rectangle, Rectangle?>? _observeFrame;
    private readonly Func<nint, int, bool> _verifyWindow;
    private AppSettings? _settings;
    private nint _lastGameWindow;
    public GameChatCapture() : this(null, null) { }
    internal GameChatCapture(Func<bool>? captureAllowed, Action<string, Rectangle, Rectangle?>? observeFrame,
        Func<nint, int, bool>? verifyFixtureWindow = null)
    {
        _captureAllowed = captureAllowed;
        _observeFrame = observeFrame;
        _verifyWindow = verifyFixtureWindow ?? VerifyGameWindow;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    private readonly record struct GameClient(nint Handle, uint ProcessId, uint ThreadId, int Width, int Height);
    private sealed class WindowChangedException(string message) : InvalidOperationException(message);
    private sealed class PrintWindowException() : InvalidOperationException("Game window did not provide a capturable client image.");
    private delegate bool EnumWindowCallback(nint hwnd, nint context);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback, nint context);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint id);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    private volatile bool _blocked;
    private bool CanCapture(bool journal)
    {
        var settings = Volatile.Read(ref _settings);
        return !_blocked && (_captureAllowed?.Invoke() ?? true) &&
            (settings is null || settings is { HasAcceptedConsent: true, IsPaused: false } &&
                (!journal || settings is { JournalConsent: true, RecordingEnabled: true }));
    }
    private bool UseBackground(bool journal) => journal && Volatile.Read(ref _settings) is { RecordInBackground: true };
    public bool IsGameAvailable => CanCapture(false) && FindGameClient(false) is not null;
    public bool IsJournalGameAvailable => CanCapture(true) && FindGameClient(true) is not null;
    internal void ApplySettings(AppSettings settings) => Volatile.Write(ref _settings, settings);
    internal void BlockUntilExit() => _blocked = true;

    private GameClient? FindGameClient(bool journal)
    {
        var foreground = GetForegroundWindow();
        if (!UseBackground(journal)) return ReadGameClient(foreground);

        var cached = Volatile.Read(ref _lastGameWindow);
        if (ReadGameClient(cached) is { } existing) return existing;
        if (ReadGameClient(foreground) is { } active)
        {
            Volatile.Write(ref _lastGameWindow, active.Handle);
            return active;
        }

        GameClient? match = null;
        var completed = EnumWindows((window, _) =>
        {
            if (window == foreground || window == cached || ReadGameClient(window) is not { } candidate) return true;
            if (match.HasValue) return false;
            match = candidate;
            return true;
        }, nint.Zero);
        if (!completed || match is not { } selected) return null;
        Volatile.Write(ref _lastGameWindow, selected.Handle);
        return selected;
    }

    private GameClient? ReadGameClient(nint hwnd)
    {
        const uint owner = 4, cloakedAttribute = 14;
        if (hwnd == nint.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd) || GetWindow(hwnd, owner) != nint.Zero)
            return null;
        var thread = GetWindowThreadProcessId(hwnd, out var pid);
        if (thread == 0 || pid == 0 || !_verifyWindow(hwnd, (int)pid) ||
            DwmGetWindowAttribute(hwnd, cloakedAttribute, out var cloaked, sizeof(int)) != 0 || cloaked != 0 ||
            !GetClientRect(hwnd, out var rect)) return null;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        return width > 0 && height > 0 ? new(hwnd, pid, thread, width, height) : null;
    }

    private bool IsCurrent(GameClient client, bool journal) => CanCapture(journal) &&
        (UseBackground(journal) || GetForegroundWindow() == client.Handle) && ReadGameClient(client.Handle) == client;

    private static bool VerifyGameWindow(nint _, int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName.Equals("Transformice", StringComparison.OrdinalIgnoreCase) && IsApprovedGame(process);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { return false; }
    }
    private static bool IsApprovedGame(Process process)
    {
        var started = process.StartTime;
        lock (IdentityGate)
        {
            if (_knownProcess is { } known && known.Id == process.Id && known.Start == started)
                return known.Approved;
            var path = process.MainModule?.FileName;
            var approved = path is not null && IsApprovedSteamImage(path);
            _knownProcess = (process.Id, started, approved);
            return approved;
        }
    }

    internal static bool IsApprovedSteamImage(string path)
    {
        const string suffix = @"\steamapps\common\Transformice\Transformice.exe";
        if (!Path.IsPathFullyQualified(path) || !Path.GetFullPath(path).EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return false;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return file.Length <= 64_000_000 &&
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)) == ApprovedSteamImage;
    }

    public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken cancellationToken) =>
        RunCaptureAsync(false, token => InGameDpi(false, client => CaptureRegion(client, region, token)), cancellationToken);

    internal Task<byte[]> CaptureLayoutAsync(CancellationToken cancellationToken) =>
        RunCaptureAsync(false, token => InGameDpi(false, client =>
        {
            using var frame = CaptureClient(client, false, token);
            var bounds = ChatPanelLocator.Find(frame)
                ?? throw new InvalidOperationException("The game chat area could not be verified.");
            using var preview = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppRgb);
            using var graphics = Graphics.FromImage(preview);
            graphics.DrawImage(frame, bounds, bounds, GraphicsUnit.Pixel);
            token.ThrowIfCancellationRequested();
            if (!IsCurrent(client, false)) throw new InvalidOperationException("The game window changed during calibration.");
            _observeFrame?.Invoke("calibration-mask", new Rectangle(0, 0, client.Width, client.Height), bounds);
            return Encode(preview);
        }), cancellationToken);

    private byte[] CaptureRegion(GameClient client, ChatRegion region,
        CancellationToken cancellationToken)
    {
        if (!region.IsValid) throw new ArgumentOutOfRangeException(nameof(region));
        var x = (int)Math.Round(region.X * client.Width);
        var y = (int)Math.Round(region.Y * client.Height);
        var width = (int)Math.Round(region.Width * client.Width);
        var height = (int)Math.Round(region.Height * client.Height);
        if (width < 2 || height < 2 || x + width > client.Width || y + height > client.Height)
            throw new InvalidOperationException("Selected chat area is unavailable at this game window size.");
        using var frame = CaptureClient(client, false, cancellationToken);
        var selection = new Rectangle(x, y, width, height);
        if (!IsInsideChat(ChatPanelLocator.Find(frame), selection) || !IsCurrent(client, false))
            throw new InvalidOperationException("The selection extends outside the detected message list.");
        cancellationToken.ThrowIfCancellationRequested();
        _observeFrame?.Invoke("manual-ocr-crop", new Rectangle(0, 0, client.Width, client.Height), selection);
        using var bitmap = frame.Clone(selection, PixelFormat.Format32bppRgb);
        return Encode(bitmap);
    }

    internal static bool IsInsideChat(Rectangle? bounds, Rectangle selection) =>
        bounds is { } chat && selection.Width > 0 && selection.Height > 0 && chat.Contains(selection);

    public bool HasViewportEvidence => true;

    public async Task<byte[]?> CaptureChatAsync(CancellationToken cancellationToken) =>
        (await CaptureJournalFrameAsync(cancellationToken).ConfigureAwait(false)).Image;

    public async Task<JournalCaptureFrame> CaptureJournalFrameAsync(CancellationToken cancellationToken)
    {
        try { return await RunCaptureAsync(true, token => InGameDpi(true, client => CaptureChat(client, token)), cancellationToken).ConfigureAwait(false); }
        catch (WindowChangedException) { return new(null, ChatCaptureOutcome.WindowUnavailable); }
        catch (PrintWindowException) { return new(null, ChatCaptureOutcome.PrintWindowFailed); }
        catch (TimeoutException) { return new(null, ChatCaptureOutcome.TimedOut); }
    }

    private async Task<T> RunCaptureAsync<T>(bool journal, Func<CancellationToken, T> capture, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanCapture(journal)) throw new InvalidOperationException("Capture authorization is unavailable.");
        var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!_nativeFrame.Wait(0))
        {
            limit.Dispose();
            throw new TimeoutException("Waiting for a previous window capture to finish.");
        }
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        var token = limit.Token;
        var worker = Task.Run(() =>
        {
            try { return capture(token); }
            finally { _nativeFrame.Release(); }
        });
        // PrintWindow cannot be cancelled once native code has started. The slot
        // stays owned until native code returns, even after the caller abandons it.
        _ = worker.ContinueWith(task =>
        {
            _ = task.Exception;
            limit.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            var result = await worker.WaitAsync(token).ConfigureAwait(false);
            if (!CanCapture(journal)) throw new InvalidOperationException("Capture authorization expired.");
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Transformice did not finish drawing the chat frame.");
        }
    }

    private JournalCaptureFrame CaptureChat(GameClient client, CancellationToken cancellationToken)
    {
        using var frame = CaptureClient(client, true, cancellationToken);
        var bounds = ChatPanelLocator.Find(frame);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent(client, true)) return new(null, ChatCaptureOutcome.WindowUnavailable);
        if (bounds is not { } crop)
        {
            _observeFrame?.Invoke("no-ocr-crop", new Rectangle(0, 0, client.Width, client.Height), null);
            return new(null, IsUniformFrame(frame, cancellationToken) ? ChatCaptureOutcome.BlankFrame : ChatCaptureOutcome.RegionUnverified);
        }
        _observeFrame?.Invoke("automatic-ocr-crop", new Rectangle(0, 0, client.Width, client.Height), crop);
        using var chat = frame.Clone(crop, PixelFormat.Format32bppRgb);
        return new(Encode(chat), ChatCaptureOutcome.Accepted);
    }

    private static bool IsUniformFrame(Bitmap frame, CancellationToken cancellationToken)
    {
        var first = frame.GetPixel(frame.Width / 2, frame.Height / 2);
        for (var row = 1; row < 12; row++)
        for (var column = 1; column < 12; column++)
            if (frame.GetPixel(column * frame.Width / 12, row * frame.Height / 12) != first) return false;

        // Sparse samples reject typical painted frames quickly. Confirm the
        // whole image before labeling narrow text or artwork as blank.
        var expected = first.ToArgb() & 0x00ffffff;
        var data = frame.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var pixels = new int[frame.Width];
            for (var y = 0; y < frame.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, 0, pixels.Length);
                foreach (var pixel in pixels)
                    if ((pixel & 0x00ffffff) != expected) return false;
            }
            return true;
        }
        finally { frame.UnlockBits(data); }
    }

    private T InGameDpi<T>(bool journal, Func<GameClient, T> capture)
    {
        var game = FindGameClient(journal) ?? throw new WindowChangedException("Transformice is unavailable in the selected capture mode.");
        var gameContext = GetWindowDpiAwarenessContext(game.Handle);
        if (gameContext == IntPtr.Zero) throw new WindowChangedException("Transformice closed before capture.");
        // Measure and paint in the same DPI context so Windows' scaled client
        // dimensions do not introduce blank padding around the game's pixels.
        var previousContext = SetThreadDpiAwarenessContext(gameContext);
        if (previousContext == IntPtr.Zero) throw new InvalidOperationException("Could not match Transformice display scaling.");
        try
        {
            if (ReadGameClient(game.Handle) is not { } current || current.ProcessId != game.ProcessId ||
                current.ThreadId != game.ThreadId || !IsCurrent(current, journal))
                throw new WindowChangedException("Recognition suspended: Transformice changed before capture.");
            return capture(current);
        }
        finally { SetThreadDpiAwarenessContext(previousContext); }
    }

    private Bitmap CaptureClient(GameClient client, bool journal, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bounds = new Rectangle(0, 0, client.Width, client.Height);
        if ((long)bounds.Width * bounds.Height > 35_400_000)
            throw new InvalidOperationException("The game window exceeds the supported capture size.");
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        try
        {
            if (!IsCurrent(client, journal))
                throw new WindowChangedException("Recognition suspended: the window or capture permission changed.");
            PaintClient(client.Handle, bitmap);
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent(client, journal))
                throw new WindowChangedException("Recognition suspended: the window or capture permission changed.");
            _observeFrame?.Invoke("client-in-memory", bounds, null);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static void PaintClient(IntPtr handle, Bitmap bitmap)
    {
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var hdc=graphics.GetHdc();
            try
            {
                const uint clientOnly = 1;
                if (!PrintWindow(handle, hdc, clientOnly))
                    throw new PrintWindowException();
            }
            finally { graphics.ReleaseHdc(hdc); }
        }
    }

    private static byte[] Encode(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}

public sealed class TesseractOcrEngine : IJournalOcrEngine
{
    private readonly string _directory;
    private readonly Action<double, bool>? _observeOcr;
    private readonly bool _spatialExperiment;
    public TesseractOcrEngine() : this(Path.Combine(AppContext.BaseDirectory, "ocr")) { }
    internal TesseractOcrEngine(string directory, Action<double, bool>? observeOcr = null, bool spatialExperiment = false)
    {
        _directory = Path.GetFullPath(directory);
        _observeOcr = observeOcr;
        _spatialExperiment = spatialExperiment;
    }

    public string Status => File.Exists(Path.Combine(_directory, "tesseract.exe"))
        ? "Local Tesseract 5.5.5 package present. Integrity checked before use."
        : "Tesseract unavailable. The pinned OCR package is missing.";

    public Task<string> RecognizeAsync(byte[] png, CancellationToken cancellationToken) =>
        ReadAsync(png, locateWords: false, cancellationToken);

    public async Task<JournalOcrResult> RecognizeJournalAsync(byte[] png, CancellationToken cancellationToken)
    {
        var layout = await ReadAsync(png, locateWords: true, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(png, writable: false);
        using var crop = new Bitmap(stream);
        return RoomOcrLayout.Read(layout, crop, cancellationToken, _spatialExperiment);
    }

    private async Task<string> ReadAsync(byte[] png, bool locateWords, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        var success = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidatePng(png);
            if (!Directory.Exists(_directory)) throw new InvalidOperationException(Status);
            using var package = TrustedOcrPackage.Verify(_directory);
            var startInfo = TrustedOcrPackage.CreateStartInfo(_directory);
            if (locateWords)
            {
                startInfo.ArgumentList.Add("-c");
                startInfo.ArgumentList.Add("tessedit_create_tsv=1");
            }
            var output = await BoundedChildProcess.RunAsync(startInfo,
                png, 64 * 1024, TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false);
            success = true;
            return System.Text.Encoding.UTF8.GetString(output).Trim();
        }
        finally { _observeOcr?.Invoke(Stopwatch.GetElapsedTime(start).TotalMilliseconds, success); }
    }

    private static void ValidatePng(byte[] png)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        if (png.Length is < 33 or > 12_000_000 || !png.AsSpan().StartsWith(signature))
            throw new InvalidDataException("OCR requires a bounded PNG chat image.");
        var width = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        var height = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        if (width is 0 or > 4096 || height is 0 or > 3072 || (ulong)width * height > 8_500_000)
            throw new InvalidDataException("The OCR image exceeds the supported dimensions.");
    }
    public static byte[] Preprocess(byte[] png)
    {
        using var stream = new MemoryStream(png);
        using var source = new Bitmap(stream);
        using var scaled = new Bitmap(source.Width * 2, source.Height * 2);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, 0, 0, scaled.Width, scaled.Height);
        }
        for (var y = 0; y < scaled.Height; y++)
        for (var x = 0; x < scaled.Width; x++)
        {
            var c = scaled.GetPixel(x, y);
            var gray = Math.Clamp((int)((0.299*c.R + 0.587*c.G + 0.114*c.B - 128)*1.35 + 128), 0, 255);
            scaled.SetPixel(x, y, Color.FromArgb(gray, gray, gray));
        }
        using var output = new MemoryStream();
        scaled.Save(output, ImageFormat.Png);
        return output.ToArray();
    }
}
