using System.ComponentModel;
using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using TFMChatLogger.Core;

namespace TFMChatLogger.App;

public sealed class OcrTestViewModel : INotifyPropertyChanged
{
    private readonly ISettingsStore _settings;
    private readonly IProcessMonitor _monitor;
    private readonly IGameSessionService _sessions;
    private readonly IChatRegionCapture _capture;
    private readonly IOcrEngine _engine;
    private readonly IChatRecognitionService _recognition;
    private readonly IJournalRecorder? _journal;
    private readonly Func<TimeSpan,CancellationToken,Task> _delay;
    private readonly ChatMessageParser _parser = new();
    private readonly ChatSnapshotTracker _tracker = new();
    private readonly List<ParsedChatMessage> _allMessages = [];
    private bool _filterSystemMessages;
    private int _unrecognizedLineCount;
    private string _text = "", _error = "";
    private DateTimeOffset? _lastSuccessTimestamp;
    private TimeSpan? _lastSuccessDuration;
    private bool _suspended;
    private BitmapImage? _preview;
    private BitmapImage? _calibrationPreview;
    private ChatRegion? _previewedRegion;
    private double _x, _y, _width, _height;
    private CancellationTokenSource? _pendingStart;
    private CancellationTokenSource? _pendingPreview;
    private long _clearTick;
    private volatile bool _acceptTestResults;
    public event PropertyChangedEventHandler? PropertyChanged;
    public OcrTestViewModel(ISettingsStore settings, IProcessMonitor monitor, IGameSessionService sessions, IChatRegionCapture capture, IOcrEngine engine, IChatRecognitionService recognition, IJournalRecorder? journal = null, Func<TimeSpan,CancellationToken,Task>? delay = null)
    {
        _settings=settings; _monitor=monitor; _sessions=sessions; _capture=capture; _engine=engine; _recognition=recognition; _journal=journal;
        _delay=delay ?? Task.Delay;
        var region=settings.Load().Region ?? new ChatRegion(.02,.58,.55,.25);
        _x=Math.Round(region.X*100,2); _y=Math.Round(region.Y*100,2); _width=Math.Round(region.Width*100,2); _height=Math.Round(region.Height*100,2);
        _recognition.DiagnosticUpdated+=OnDiagnostic;
        _monitor.GameRunningChanged+=OnGameChanged;
        if(_journal is not null) _journal.StateChanged+=(_,_)=>System.Windows.Application.Current.Dispatcher.BeginInvoke(NotifyCaptureState);
    }
    public string GameStatus => _monitor.IsGameRunning ? "Transformice detected" : "Transformice not running";
    public string EngineStatus => _engine.Status;
    public Visibility ManualConfirmationVisibility => _capture is IAutomaticChatRegionCapture
        ? Visibility.Collapsed : Visibility.Visible;
    public bool IsTestRunning => _recognition.IsRecording && _journal?.IsRecording != true;
    public string RecordingStatus => !IsTestRunning ? "○ OCR TEST STOPPED" : IsCaptureSuspended ? "● Test suspended" : "● OCR TEST ACTIVE";
    public string CaptureStatus => !IsTestRunning ? "Capture stopped" : IsCaptureSuspended ? "Capture unavailable or paused" : "Capturing selected chat region";
    internal bool IsCaptureSuspended => _suspended || !_capture.IsGameAvailable || _settings.Load() is { HasAcceptedConsent: false } or { IsPaused: true } or { Region: not { IsValid: true } };
    public string Text { get=>_text; private set { _text=value; Changed(); } }
    public string Error { get=>_error; private set { _error=value; Changed(); } }
    public DateTimeOffset? LastSuccessTimestamp { get=>_lastSuccessTimestamp; private set { _lastSuccessTimestamp=value; Changed(); Changed(nameof(Timing)); } }
    public TimeSpan? LastSuccessDuration { get=>_lastSuccessDuration; private set { _lastSuccessDuration=value; Changed(); Changed(nameof(Timing)); } }
    public string Timing => LastSuccessTimestamp is { } at && LastSuccessDuration is { } duration ? $"Last successful OCR: {duration.TotalMilliseconds:F0} ms at {at.ToLocalTime():T}" : "No successful recognition yet";
    public ObservableCollection<ParsedChatMessage> StructuredMessages { get; } = [];
    public bool FilterSystemMessages { get => _filterSystemMessages; set { _filterSystemMessages=value; Changed(); RefreshStructuredMessages(); } }
    public int DuplicateCount => _tracker.DuplicateCount;
    public int UnrecognizedLineCount { get => _unrecognizedLineCount; private set { _unrecognizedLineCount=value; Changed(); } }
    public BitmapImage? Preview { get=>_preview; private set { _preview=value; Changed(); } }
    public BitmapImage? CalibrationPreview { get=>_calibrationPreview; private set { _calibrationPreview=value; Changed(); } }
    public double X { get=>_x; set { _x=Math.Round(value,2); InvalidateSelectedPreview(); Changed(); } }
    public double Y { get=>_y; set { _y=Math.Round(value,2); InvalidateSelectedPreview(); Changed(); } }
    public double Width { get=>_width; set { _width=Math.Round(value,2); InvalidateSelectedPreview(); Changed(); } }
    public double Height { get=>_height; set { _height=Math.Round(value,2); InvalidateSelectedPreview(); Changed(); } }
    public ICommand SaveRegionCommand => new RelayCommand(_=>SaveRegion());
    public ICommand ConfirmRegionCommand => new RelayCommand(_=>ConfirmRegion());
    public ICommand CaptureLayoutCommand => new RelayCommand(_=>_ = CaptureLayoutAsync());
    public ICommand PreviewCommand => new RelayCommand(_=>_ = PreviewSelectedRegionAsync());
    public ICommand PreviewAutomaticCommand => new RelayCommand(_ => _ = PreviewRegionAsync(automatic: true));
    public ICommand StartCommand => new RelayCommand(_=>_ = StartAsync());
    public ICommand StopCommand => new RelayCommand(_=>_ = StopAsync());
    public ICommand ClearResultsCommand => new RelayCommand(_=>ClearResults());
    private ChatRegion Region => new(X/100,Y/100,Width/100,Height/100);
    public void SetRegionFromSelection(ChatRegion selected)
    {
        if (!selected.IsValid) { Error="Select an area inside the game window."; return; }
        X=selected.X*100; Y=selected.Y*100; Width=selected.Width*100; Height=selected.Height*100;
        Error="Area selected. Save and preview it to check that the crop excludes the input bar, room list, and gameplay.";
    }
    private async Task CaptureLayoutAsync()
    {
        if (_pendingPreview is not null) return;
        using var pending=new CancellationTokenSource();
        _pendingPreview=pending;
        try
        {
            if (!_settings.Load().HasAcceptedConsent)
                throw new InvalidOperationException("Accept the consent screen before capturing a calibration preview.");
            if (_settings.Load().IsPaused)
                throw new InvalidOperationException("Recording is paused. Choose Resume in the main window or tray, then capture the game layout.");
            if (_journal?.IsRecording == true) throw new InvalidOperationException("Stop journal recording before recalibrating.");
            Error="Switch to the visible Transformice window now; a temporary calibration view appears in 3 seconds.";
            await _delay(TimeSpan.FromSeconds(3),pending.Token);
            if (_settings.Load() is not { HasAcceptedConsent: true, IsPaused: false }) return;
            var png = _capture is GameChatCapture game
                ? await game.CaptureLayoutAsync(pending.Token)
                : await _capture.CaptureAsync(new ChatRegion(0,0,1,1),pending.Token);
            if (!PreviewStillAuthorized(pending)) return;
            CalibrationPreview=Decode(png);
            Error="Select an area inside the detected message list. Other areas of the layout are masked.";
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) { if (ReferenceEquals(_pendingPreview, pending)) Error=ex.Message; }
        finally { if(ReferenceEquals(_pendingPreview,pending)) _pendingPreview=null; }
    }
    private void SaveRegion()
    {
        if (!Region.IsValid) { Error="Region percentages must be inside the game client area."; return; }
        _settings.Save(_settings.Load() with { Region=Region, RecordingRegionConfirmed=false });
        InvalidateSelectedPreview();
        Error = _capture is IAutomaticChatRegionCapture
            ? "Manual test region saved. Preview it before running OCR Test."
            : "Region saved but journal recording is blocked until you preview and confirm that only chat messages appear.";
    }
    private void ConfirmRegion()
    {
        var settings=_settings.Load();
        if (!settings.HasAcceptedConsent || settings.IsPaused || !Region.IsValid ||
            _previewedRegion is null || !SameRegion(_previewedRegion,Region) ||
            settings.Region is null || !SameRegion(settings.Region,Region) || Preview is null)
        {
            Error="Save the region, preview it, and check that it contains only visible chat messages before confirming.";
            return;
        }
        _settings.Save(settings with { RecordingRegionConfirmed=true });
        Error="Chat-only region confirmed. Automatic journal recording can run when the game is visible and your recording setting is enabled.";
    }
    private static bool SameRegion(ChatRegion a,ChatRegion b) =>
        Math.Abs(a.X-b.X)<.00005 && Math.Abs(a.Y-b.Y)<.00005 &&
        Math.Abs(a.Width-b.Width)<.00005 && Math.Abs(a.Height-b.Height)<.00005;
    private void InvalidateSelectedPreview() { _previewedRegion=null; Preview=null; }
    public Task PreviewSelectedRegionAsync() => PreviewRegionAsync(automatic: false);
    private bool PreviewStillAuthorized(CancellationTokenSource pending) =>
        ReferenceEquals(_pendingPreview, pending) && !pending.IsCancellationRequested &&
        _settings.Load() is { HasAcceptedConsent: true, IsPaused: false };

    private async Task PreviewRegionAsync(bool automatic)
    {
        if (_pendingPreview is not null) return;
        using var pending=new CancellationTokenSource();
        _pendingPreview=pending;
        try
        {
            if (!_settings.Load().HasAcceptedConsent) throw new InvalidOperationException("Accept the consent screen first.");
            if (_settings.Load().IsPaused) throw new InvalidOperationException("Recording is paused. Choose Resume in the main window or tray, then preview the selected area.");
            if (!automatic && !Region.IsValid) throw new InvalidOperationException("Save a valid region first.");
            Error="Switch to Transformice now; preview in 3 seconds.";
            await _delay(TimeSpan.FromSeconds(3),pending.Token);
            if (_settings.Load() is not { HasAcceptedConsent: true, IsPaused: false })
                throw new InvalidOperationException("Resume and enable capture consent before previewing chat.");
            if (automatic)
            {
                InvalidateSelectedPreview();
                var png = _capture is IAutomaticChatRegionCapture detector
                    ? await detector.CaptureChatAsync(pending.Token)
                    : null;
                if (!PreviewStillAuthorized(pending)) return;
                if (png is null) throw new InvalidOperationException("Could not locate chat. Keep the game and chat open with visible message lines.");
                Preview = Decode(png);
                Error = "Automatic chat preview. Close OCR Test to let the journal resume when you return to the game.";
                return;
            }
            var region = Region;
            var selected = await _capture.CaptureAsync(region,pending.Token);
            if (!PreviewStillAuthorized(pending) || !SameRegion(region, Region)) return;
            Preview=Decode(selected); _previewedRegion=region;
            Error = _capture is IAutomaticChatRegionCapture
                ? "Check that the manual preview contains only visible chat messages before starting the test."
                : "Inspect the preview. If it contains only visible chat messages, choose Confirm chat-only region.";
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) { if (ReferenceEquals(_pendingPreview, pending)) Error=ex.Message; }
        finally { if(ReferenceEquals(_pendingPreview,pending)) _pendingPreview=null; }
    }
    private async Task StartAsync()
    {
        if (_journal?.IsRecording == true) { Error="Stop journal recording before starting an OCR test."; return; }
        if (_pendingStart is not null || _recognition.IsRecording) return;
        try
        {
            if (_settings.Load() is not { HasAcceptedConsent: true, IsPaused: false })
                throw new InvalidOperationException("Allow capture and resume before starting the OCR test.");
            if (_engine.Status.Contains("unavailable",StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(_engine.Status);
            if (_capture is GameChatCapture && (_previewedRegion is null || !SameRegion(_previewedRegion, Region)))
                throw new InvalidOperationException("Save and preview the selected message area before starting the OCR test.");
            if (_settings.Load().Region is not { } saved || !SameRegion(saved,Region)) SaveRegion();
            if (!Region.IsValid) return;
            using var pending=new CancellationTokenSource(); _pendingStart=pending;
            try
            {
                Error="Switch to Transformice now; OCR starts in 3 seconds.";
                await _delay(TimeSpan.FromSeconds(3),pending.Token);
                pending.Token.ThrowIfCancellationRequested();
                _acceptTestResults = true;
                var work=_recognition.StartAsync(_sessions.CurrentSession?.Id ?? 0,pending.Token);
                NotifyCaptureState();
                await work;
            }
            finally
            {
                if (ReferenceEquals(_pendingStart, pending)) _pendingStart = null;
                _acceptTestResults = false;
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) { Error=ex.Message; }
        finally { NotifyCaptureState(); }
    }
    internal void CancelPendingCapture()
    {
        _pendingStart?.Cancel();
        _pendingStart = null;
        _pendingPreview?.Cancel();
        _pendingPreview = null;
        NotifyCaptureState();
    }

    internal async Task StopAsync()
    {
        _acceptTestResults = false;
        CancelPendingCapture();
        ClearResults();
        if (IsTestRunning) await _recognition.StopAsync();
        _suspended = false;
        NotifyCaptureState();
    }
    private void OnDiagnostic(object? sender, RecognitionDiagnostic d)
    {
        if (!_acceptTestResults || _journal?.IsRecording == true) return;
        var clearTick = Volatile.Read(ref _clearTick);
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_acceptTestResults && clearTick == Volatile.Read(ref _clearTick) &&
                (d.CaptureStartTick == 0 || d.CaptureStartTick > clearTick))
                ApplyDiagnostic(d);
        });
    }
    public void ApplyDiagnostic(RecognitionDiagnostic d)
    {
        _suspended=!d.CaptureAvailable;
        Error=d.Error ?? "";
        if(d.Error is null && d.CaptureAvailable && !string.IsNullOrWhiteSpace(d.Text) &&
           _recognition.IsRecording && _capture.IsGameAvailable &&
           _settings.Load() is { HasAcceptedConsent: true, IsPaused: false, Region: { IsValid: true } })
        {
            Text=d.Text;
            LastSuccessTimestamp=d.Timestamp;
            LastSuccessDuration=d.Duration;
            if(d.PreviewPng is not null) Preview=Decode(d.PreviewPng);
            var parsed=_parser.Parse(d.Text,d.Timestamp);
            UnrecognizedLineCount=parsed.UnrecognizedLineCount;
            _allMessages.AddRange(_tracker.Accept(parsed));
            Changed(nameof(DuplicateCount));
            RefreshStructuredMessages();
        }
        NotifyCaptureState();
    }
    private void ClearResults()
    {
        Volatile.Write(ref _clearTick, System.Diagnostics.Stopwatch.GetTimestamp());
        _pendingPreview?.Cancel();
        _pendingPreview = null;
        CalibrationPreview = null;
        InvalidateSelectedPreview();
        Text = "";
        LastSuccessTimestamp = null;
        LastSuccessDuration = null;
        Error = "";
        _allMessages.Clear();
        _tracker.Clear();
        UnrecognizedLineCount = 0;
        Changed(nameof(DuplicateCount));
        RefreshStructuredMessages();
    }
    private void RefreshStructuredMessages()
    {
        StructuredMessages.Clear();
        foreach(var message in _allMessages.Where(x=>!FilterSystemMessages || x.Status!=ParsingStatus.SystemNotification)) StructuredMessages.Add(message);
    }
    private void NotifyCaptureState() { Changed(nameof(RecordingStatus)); Changed(nameof(CaptureStatus)); Changed(nameof(IsTestRunning)); }
    private void OnGameChanged(object? sender,bool running)=>System.Windows.Application.Current.Dispatcher.BeginInvoke(async () =>
    {
        if (!running) await StopAsync();
        Changed(nameof(GameStatus));
        NotifyCaptureState();
    });
    private static BitmapImage Decode(byte[] bytes) { var image=new BitmapImage(); using var stream=new MemoryStream(bytes); image.BeginInit(); image.CacheOption=BitmapCacheOption.OnLoad; image.StreamSource=stream; image.EndInit(); image.Freeze(); return image; }
    private void Changed([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}
