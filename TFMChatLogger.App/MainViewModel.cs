using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using TFMChatLogger.Core;

namespace TFMChatLogger.App;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly ISettingsStore _settings;
    private readonly IProcessMonitor _monitor;
    private readonly IGameSessionService _sessions;
    private readonly IStartupManager _startup;
    private readonly IChatRecognitionService _recognition;
    private readonly IJournalRecorder _journal;
    private readonly IJournalStore _journalStore;
    private readonly IChatRegionCapture? _capture;
    private readonly System.Windows.Threading.Dispatcher _dispatcher;
    private AppSettings _state;
    private bool _consentChecked;
    private string _journalError = "";
    private bool _ocrTestRunning;
    private bool _ocrTestSuspended;
    private RecordingDisplay _recording;
    private long _displayedSavedCount;
    private string _retentionDraft;
    private string _retentionStatus = "";
    private string? _restriction;
    private ControlledGameplayApproval? _liveTest;
    private bool _requestConsent;
    private readonly object _sessionGate = new();
    internal Func<Task>? StopDiagnosticAsync { private get; set; }
    public ConversationBrowserViewModel Browser { get; }
    public string DatabasePath { get; }
    public string OcrEngineStatus { get; }
    public bool CanChangeStartup { get; }
    public bool IsJournalVisible { get; set; } = true;

    public MainViewModel(ISettingsStore settings, IProcessMonitor monitor, IGameSessionService sessions,
        IStartupManager startup, IChatRecognitionService recognition, IJournalRecorder journal, IJournalStore journalStore,
        ConversationBrowserViewModel browser,string databasePath="(test database)",string ocrEngineStatus="(test OCR engine)",IChatRegionCapture? capture=null,
        bool canChangeStartup = true)
    {
        _settings = settings; _monitor = monitor; _sessions = sessions; _startup = startup;
        _recognition = recognition; _journal = journal; _journalStore = journalStore; _state = settings.Load();
        _retentionDraft = _state.RetentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Browser = browser;
        _dispatcher=System.Windows.Application.Current?.Dispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;
        DatabasePath=databasePath;
        OcrEngineStatus=ocrEngineStatus;
        _capture=capture;
        if (_capture is GameChatCapture native) native.ApplySettings(_state);
        CanChangeStartup = canChangeStartup;
        _recording = GetRecordingDisplay();
        _monitor.GameRunningChanged += OnGameStateChanged;
        _journal.StateChanged += (_, _) => _dispatcher.BeginInvoke(() =>
        {
            RefreshRecordingStatus();
            Changed(nameof(RecordingDiagnostics));
            Changed(nameof(CalibrationSummary));
            Changed(nameof(LastRecordingErrorText));
            Changed(nameof(LastRejectionReasonText));
            Changed(nameof(LastCaptureStatus));
            NotifyLatestChatAction();
            JournalError = _journal.LastError is { } error && !error.StartsWith("Recognition suspended:",StringComparison.OrdinalIgnoreCase) ? error : "";
            var saved=_journal.Diagnostics.SavedMessageCount;
            if(saved<_displayedSavedCount) _displayedSavedCount=0;
            if (IsJournalVisible && (!_journal.IsRecording || saved>_displayedSavedCount))
            {
                _displayedSavedCount=saved;
                Browser.Refresh();
            }
        });
        _ = _monitor.StartAsync();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string GameStatus => _monitor.IsGameRunning ? "Transformice is running" : "Waiting for Transformice";
    public string SessionDetails => _sessions.CurrentSession is { } s
        ? $"Started {s.StartedAt.ToLocalTime():g} • elapsed {DateTimeOffset.UtcNow - s.StartedAt}"
        : "No active game session";
    public string RecordingStatus => _recording.Detail;
    public string CompactRecordingStatus => _recording.Label;
    public bool IsCaptureActive => _recording.Active;
    public bool IsLiveTestBlocked => _liveTest is { CaptureAllowed: false };
    public Visibility StartLiveTestVisibility => _liveTest is { Armed: false } ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LiveTestHelpVisibility => IsLiveTestBlocked ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PauseActionVisibility => IsLiveTestBlocked ? Visibility.Collapsed : Visibility.Visible;
    public bool CanStartLiveTest => _liveTest is { Armed: false } && _state.HasAcceptedConsent &&
        !_state.IsPaused && _restriction is null && _monitor.IsGameRunning;
    public string LiveTestWindowTitle => _liveTest switch
    {
        null => "",
        { CaptureAllowed: true } => "TFM Chat Logger · Controlled Gameplay",
        { Armed: true } => "TFM Chat Logger · Live Test Expired",
        _ => "TFM Chat Logger · Gameplay Capture Disarmed"
    };

    internal void ConfigureLiveTest(ControlledGameplayApproval approval)
    {
        _liveTest = approval;
        RefreshLiveTest();
        NotifyConsentPrompt();
    }

    internal void AuthorizeLiveTest()
    {
        if (!CanStartLiveTest || _liveTest is not { } approval) return;
        var current = _settings.Load();
        if (!current.HasAcceptedConsent || current.IsPaused) return;
        try
        {
            approval.Authorize(() => Save(current with
            {
                JournalConsent = true,
                JournalConsentAt = current.JournalConsent && current.JournalConsentAt.HasValue
                    ? current.JournalConsentAt : DateTimeOffset.UtcNow,
                RecordingEnabled = true
            }));
            JournalError = "";
            UpdateGameSession(_monitor.IsGameRunning);
            RefreshLiveTest();
        }
        catch (Exception ex) { JournalError = ex.Message; }
    }

    internal void RefreshLiveTest()
    {
        NotifyPauseState();
        Changed(nameof(StartLiveTestVisibility));
        Changed(nameof(LiveTestHelpVisibility));
        Changed(nameof(PauseActionVisibility));
        Changed(nameof(LiveTestWindowTitle));
        Changed(nameof(LastCaptureStatus));
        NotifyLatestChatAction();
    }

    internal async Task StopExpiredLiveTestAsync()
    {
        RefreshLiveTest();
        try
        {
            await _journal.StopAsync();
            if (StopDiagnosticAsync is not null) await StopDiagnosticAsync();
            await _recognition.StopAsync();
        }
        catch (Exception ex) { ShowError("Live test expired while stopping capture. " + ex.Message); }
        finally { UpdateGameSession(_monitor.IsGameRunning); }
    }

    private readonly record struct RecordingDisplay(string Label, string Detail, bool Active = false);

    private RecordingDisplay GetRecordingDisplay()
    {
        if (IsLiveTestBlocked)
        {
            if (_liveTest!.Armed) return new("Live test expired", "Open the logger again to authorize a new test.");
            if (!_state.HasAcceptedConsent) return new("Capture disarmed", "Allow visible chat capture, then choose Start live test.");
            return _monitor.IsGameRunning
                ? new("Capture disarmed", "In a private room with fictional chat, choose Start live test.")
                : new("Capture disarmed", "Open Transformice and enter a private room, then choose Start live test.");
        }
        if (_restriction is { } transition) return new(transition, "Waiting for capture and journal writes to finish.");
        if (_state.IsPaused) return new("Paused", "Paused — choose Resume to calibrate or record");
        if (!_state.HasAcceptedConsent) return new("Recording off", "Accept screen capture consent to use OCR.");
        if (_ocrTestRunning) return _ocrTestSuspended
            ? new("OCR test suspended", "OCR test suspended")
            : new("OCR test running", "OCR test active", Active: true);
        if (!_state.JournalConsent || !_state.RecordingEnabled)
            return new("Recording off", "Enable chat recording in Settings to save visible chat.");
        if (_journal.IsResumingLatestChat) return new("Resuming...", LatestChatInstruction);
        if (_journal.State is JournalRunState.Starting) return new("Starting", "Preparing the local journal.");
        if (_journal.State is JournalRunState.Stopping) return new("Stopping", "Finishing the current recording run.");
        if (_journal.State is JournalRunState.OcrFailure) return new("OCR failure", _journal.LastError ?? "Local OCR failed.");
        if (_journal.State is JournalRunState.StorageFailure) return new("Storage failure", _journal.LastError ?? "Local storage failed.");
        if (_journal.NeedsLatestChat) return new("Chat history paused",
            "Return to the newest messages. If recording stays paused, use Resume from latest chat in Advanced settings.");
        if (_journal.IsRecording) return !_journal.IsSuspended
            ? new("Recording", _state.RecordInBackground
                ? "Saving chat · background enabled"
                : "Saving visible chat", Active: true)
            : _journal.Diagnostics.CaptureOutcome is ChatCaptureOutcome.RegionUnverified or ChatCaptureOutcome.BlankFrame
                or ChatCaptureOutcome.PrintWindowFailed or ChatCaptureOutcome.TimedOut
                ? new("Capture suspended", LastCaptureStatus)
                : new("Recording suspended", _state.RecordInBackground
                    ? "Restore Transformice and keep its chat open to resume recording."
                    : "Recording resumes when the selected game chat is visible.");
        if (_capture is not IAutomaticChatRegionCapture &&
            (!_state.RecordingRegionConfirmed || _state.Region is not { IsValid: true }))
            return new("Chat setup needed", "Preview and confirm the chat-only region.");
        if (_liveTest is { CaptureAllowed: true } && _monitor.IsGameRunning && !_state.RecordInBackground)
            return new("Live test authorized", "Switch back to Transformice with its chat open to begin recording.");
        return _monitor.IsGameRunning
            ? new("Waiting for visible chat", _state.RecordInBackground
                ? "Restore Transformice and keep its chat open."
                : "Switch to Transformice and keep its chat open.")
            : new("Waiting for game", "Recording starts when Transformice is available in the selected mode.");
    }
    public string JournalError { get => _journalError; private set { _journalError = value; Changed(); } }
    public JournalRecordingDiagnostics RecordingDiagnostics => _journal.Diagnostics;
    public string LastRecordingErrorText => _journal.Diagnostics.LastRecordingError ?? "None";
    public string LastRejectionReasonText => _journal.Diagnostics.LastRejectionReason ?? "None";
    public string LastCaptureStatus => IsLiveTestBlocked ? RecordingStatus : _journal.Diagnostics.CaptureOutcome switch
    {
        ChatCaptureOutcome.Accepted => "Chat area verified",
        ChatCaptureOutcome.Unchanged => "Chat image unchanged",
        ChatCaptureOutcome.WindowUnavailable => "Game window unavailable in the selected mode",
        ChatCaptureOutcome.PrintWindowFailed => "Windows did not return a game frame",
        ChatCaptureOutcome.TimedOut => "Game frame capture timed out",
        ChatCaptureOutcome.BlankFrame => "Windows returned a blank game frame",
        ChatCaptureOutcome.RegionUnverified => "Game frame returned. The chat area could not be verified.",
        _ => "Waiting for a capture attempt"
    };
    public Visibility LatestChatActionVisibility => !IsLiveTestBlocked && _restriction is null &&
        _state is { HasAcceptedConsent: true, JournalConsent: true, RecordingEnabled: true, IsPaused: false } &&
        (_journal.NeedsLatestChat || _journal.IsResumingLatestChat) ? Visibility.Visible : Visibility.Collapsed;
    public bool CanConfirmLatestChat => LatestChatActionVisibility == Visibility.Visible && !_journal.IsResumingLatestChat;
    public string LatestChatActionLabel => _journal.IsResumingLatestChat ? "Resuming..." : "Resume from latest chat";
    public string LatestChatInstruction => !_journal.IsResumingLatestChat
        ? "Return to the newest messages in Transformice before resuming."
        : _state.RecordInBackground
            ? "Resuming... Keep Transformice restored with its newest messages visible."
            : "Resuming... Switch back to Transformice and keep its newest messages visible.";
    public ICommand ConfirmLatestChatCommand => new RelayCommand(_ =>
    {
        if (!CanConfirmLatestChat) return;
        _journal.ConfirmLatestChat();
        RefreshRecordingStatus();
        NotifyLatestChatAction();
    });

    private void NotifyLatestChatAction()
    {
        Changed(nameof(LatestChatActionVisibility));
        Changed(nameof(CanConfirmLatestChat));
        Changed(nameof(LatestChatActionLabel));
        Changed(nameof(LatestChatInstruction));
    }
    public string CalibrationSummary => _capture is IAutomaticChatRegionCapture
        ? "Automatic. Locates the visible message area as the game layout changes."
        : _settings.Load().Region is { IsValid: true } region
        ? $"Valid saved region ({(_settings.Load().RecordingRegionConfirmed ? "confirmed for journal" : "NOT confirmed for journal")}): left {region.X:P2}, top {region.Y:P2}, width {region.Width:P2}, height {region.Height:P2}"
        : "No valid saved chat region";
    public string CalibrationAdvice => _state.IsPaused
        ? "Recording is paused. Choose Resume to let the logger find chat while you play."
        : _capture is IAutomaticChatRegionCapture
            ? "The logger finds chat automatically when Transformice is active. Keep the message list open."
            : "Calibrate, preview, and confirm a crop containing only the message list.";
    public string PauseButtonLabel => _restriction ?? (_state.IsPaused ? "Resume" : "Pause");
    public string PauseButtonHint => IsPaused ? "Resume chat capture and OCR tests" : "Pause chat capture and OCR tests";
    public bool IsPaused => _state.IsPaused && _restriction is null;
    public bool CanPause => !IsLiveTestBlocked && _state.HasAcceptedConsent && _restriction is null;
    public void RefreshCalibrationStatus()
    {
        _state = _settings.Load();
        if (_capture is GameChatCapture native) native.ApplySettings(_state);
        Changed(nameof(CalibrationSummary));
        Changed(nameof(CalibrationAdvice));
        NotifyPauseState();
    }
    public void ShowError(string message) => JournalError = message;
    internal void UpdateOcrTestStatus(bool running, bool suspended)
    {
        _ocrTestRunning = running;
        _ocrTestSuspended = suspended;
        RefreshRecordingStatus();
    }
    private void RefreshRecordingStatus()
    {
        var current = GetRecordingDisplay();
        if (_recording == current) return;
        _recording = current;
        Changed(nameof(RecordingStatus));
        Changed(nameof(CompactRecordingStatus));
        Changed(nameof(IsCaptureActive));
    }
    private void NotifyPauseState()
    {
        RefreshRecordingStatus();
        Changed(nameof(PauseButtonLabel));
        Changed(nameof(PauseButtonHint));
        Changed(nameof(IsPaused));
        Changed(nameof(CanPause));
        Changed(nameof(CanStartLiveTest));
        Changed(nameof(CanChangeCaptureConsent));
        NotifyLatestChatAction();
    }
    public Visibility ConsentVisibility => !_state.HasAcceptedConsent && (_requestConsent || !_state.CaptureConsentWithdrawn)
        ? Visibility.Visible : Visibility.Collapsed;
    public bool CanUseMainInterface => ConsentVisibility == Visibility.Collapsed;
    public bool HasAcceptedConsent => _state.HasAcceptedConsent;
    public bool CanChangeCaptureConsent => _restriction is null;
    public string CaptureConsentAction => _state.HasAcceptedConsent ? "Withdraw capture consent" : "Allow capture";
    public Visibility CancelConsentVisibility => _requestConsent ? Visibility.Visible : Visibility.Collapsed;
    public bool ConsentChecked { get => _consentChecked; set { _consentChecked = value; Changed(); } }
    public string ConsentDescription => OffersRecordingDefaults(_state)
        ? "TFM Chat Logger uses local OCR to read the visible Transformice message list. While the logger is running, " +
          "it automatically saves chat and game session times on this PC, even when Transformice is behind other windows. " +
          "Capture pauses when the game is minimized. Local OCR may read visible private messages. " +
          "Saving them requires separate permission. You can change automatic and background recording in Settings."
        : "TFM Chat Logger examines an in-memory image of the Transformice window to find the visible message list. " +
          "Local OCR may read visible private messages. Chat and game session times are saved only when you separately allow journal recording.";
    public string ConsentAgreement => OffersRecordingDefaults(_state)
        ? "I allow visible chat capture, local OCR, and automatic local saving, including while Transformice is in the background."
        : "I consent to visible chat capture and local OCR.";

    private bool OffersRecordingDefaults(AppSettings settings) =>
        _liveTest is null && !settings.CaptureConsentWithdrawn;

    public bool StartWithWindows { get => _state.StartWithWindows; set
    {
        if (!CanChangeStartup) return;
        try { _startup.SetEnabled(value); Save(_settings.Load() with { StartWithWindows = value }); JournalError = ""; }
        catch (Exception ex) { JournalError = "Windows startup: " + ex.Message; Changed(); }
    } }
    public bool RecordingEnabled { get => _state.RecordingEnabled; set
    {
        if (_restriction is not null || value && !_state.HasAcceptedConsent) { Changed(nameof(RecordingEnabled)); return; }
        if (value) Save(_settings.Load() with { RecordingEnabled = true });
        else _ = ApplyRestrictionAsync("Stopping", settings => settings with { RecordingEnabled = false }, stopDiagnostic: false);
    } }
    public bool RecordInBackground
    {
        get => _state.RecordInBackground;
        set
        {
            if (_state.RecordInBackground == value) return;
            if (_restriction is not null || value && !_state.HasAcceptedConsent) { Changed(); return; }
            if (value) Save(_settings.Load() with { RecordInBackground = true });
            else _ = ApplyRestrictionAsync("Stopping", settings => settings with { RecordInBackground = false }, stopDiagnostic: false);
        }
    }
    public bool JournalConsent { get => _state.JournalConsent; set
    {
        if (_restriction is not null || value && !_state.HasAcceptedConsent) { Changed(nameof(JournalConsent)); return; }
        if (value) Save(_settings.Load() with { JournalConsent = true, JournalConsentAt = DateTimeOffset.UtcNow });
        else _ = ApplyRestrictionAsync("Stopping", settings => settings with { JournalConsent = false, JournalConsentAt = null }, stopDiagnostic: false);
    } }
    public bool RecordRoom { get => _state.RecordRoom; set => Save(_settings.Load() with { RecordRoom = value }); }
    public bool RecordPrivate
    {
        get => _state.RecordPrivate;
        set
        {
            if (_restriction is not null || value && !_state.HasAcceptedConsent) { Changed(); return; }
            if (value) Save(_settings.Load() with { RecordPrivate = true, PrivateConsentAt = DateTimeOffset.UtcNow });
            else _ = ApplyRestrictionAsync("Stopping", settings => settings with { RecordPrivate = false, PrivateConsentAt = null }, stopDiagnostic: false);
        }
    }
    public bool RecordTribe { get => _state.RecordTribe; set => Save(_settings.Load() with { RecordTribe = value }); }
    public bool CanConfigurePatreonLink =>
#if PATREON_LINK_DISABLED
        false;
#else
        true;
#endif
    public bool ShowPatreonLink
    {
        get => CanConfigurePatreonLink && _state.ShowPatreonLink;
        set
        {
            if (!CanConfigurePatreonLink || _state.ShowPatreonLink == value) return;
            Save(_settings.Load() with { ShowPatreonLink = value });
            Changed();
        }
    }
    public bool UseLightTheme
    {
        get => _state.UseLightTheme;
        set
        {
            if (_state.UseLightTheme == value) return;
            Save(_settings.Load() with { UseLightTheme = value });
            JournalTheme.Apply(value);
            Changed();
        }
    }
    public string RetentionDraft
    {
        get => _retentionDraft;
        set { _retentionDraft = value; Changed(); }
    }
    public string RetentionStatus => _retentionStatus;
    internal void ReportRetention(string message, int removed)
    {
        _retentionStatus = message;
        Changed(nameof(RetentionStatus));
        if (removed > 0) Browser.Refresh();
    }

    public ICommand AcceptConsentCommand => new RelayCommand(_ =>
    {
        if (!CanChangeCaptureConsent || !ConsentChecked || ConsentVisibility != Visibility.Visible) return;
        var settings = _settings.Load();
        var acceptedAt = DateTimeOffset.UtcNow;
        if (OffersRecordingDefaults(settings))
        {
            settings = settings with
            {
                JournalConsent = true, JournalConsentAt = acceptedAt, RecordingEnabled = true, RecordInBackground = true
            };
        }
        Save(settings with { HasAcceptedConsent = true, CaptureConsentAt = acceptedAt, CaptureConsentWithdrawn = false });
        CloseConsentPrompt();
    });
    public ICommand CancelConsentCommand => new RelayCommand(_ =>
    {
        if (_requestConsent) CloseConsentPrompt();
    });
    public ICommand ChangeCaptureConsentCommand => new RelayCommand(_ =>
    {
        if (!CanChangeCaptureConsent) return;
        if (!_state.HasAcceptedConsent)
        {
            ConsentChecked = false;
            _requestConsent = true;
            NotifyConsentPrompt();
            return;
        }
        ConsentChecked = false;
        _ = ApplyRestrictionAsync("Withdrawing consent", settings => settings with
        {
            HasAcceptedConsent = false, CaptureConsentAt = null, CaptureConsentWithdrawn = true,
            JournalConsent = false, JournalConsentAt = null, RecordingEnabled = false, RecordInBackground = false,
            RecordPrivate = false, PrivateConsentAt = null
        }, stopDiagnostic: true);
    });
    private void CloseConsentPrompt()
    {
        _requestConsent = false;
        ConsentChecked = false;
        NotifyConsentPrompt();
    }

    private void NotifyConsentPrompt()
    {
        Changed(nameof(ConsentVisibility));
        Changed(nameof(CanUseMainInterface));
        Changed(nameof(CancelConsentVisibility));
        Changed(nameof(ConsentDescription));
        Changed(nameof(ConsentAgreement));
    }

    public ICommand TogglePauseCommand => new RelayCommand(_ => _ = TogglePauseAsync());
    private async Task TogglePauseAsync()
    {
        try
        {
            var current = _settings.Load();
            if (!CanPause) return;
            if (current.IsPaused) Save(current with { IsPaused = false });
            else await ApplyRestrictionAsync("Pausing", settings => settings with { IsPaused = true }, stopDiagnostic: true);
        }
        catch (Exception ex) { JournalError = ex.Message; }
    }
    private async Task ApplyRestrictionAsync(string transition, Func<AppSettings, AppSettings> update, bool stopDiagnostic)
    {
        if (_restriction is not null) return;
        _restriction = transition;
        NotifyPauseState();
        try
        {
            var restricted = update(_settings.Load());
            Save(restricted);
            if (restricted.IsPaused) _journal.IgnoreNextVisibleSnapshot();
            var diagnostic = stopDiagnostic && StopDiagnosticAsync is not null ? StopDiagnosticAsync() : Task.CompletedTask;
            await _journal.StopAsync();
            if (stopDiagnostic) await _recognition.StopAsync();
            await diagnostic;
        }
        catch (Exception ex)
        {
            if (_capture is GameChatCapture capture) capture.BlockUntilExit();
            if (StopDiagnosticAsync is not null) await StopDiagnosticAsync();
            await _journal.StopAsync();
            await _recognition.StopAsync();
            JournalError = "Capture blocked for this app run. The setting may not have been saved. " + ex.Message;
        }
        finally
        {
            _restriction = null;
            NotifyPauseState();
            NotifyConsentPrompt();
        }
    }
    internal async Task ApplyRetentionAsync(int days)
    {
        try
        {
            Save(_settings.Load() with { RetentionDays = days });
            var count = days == 0 ? 0 : await Task.Run(()=>_journalStore.DeleteBefore(DateTimeOffset.UtcNow.AddDays(-days)));
            await Browser.RefreshAsync();
            ReportRetention(days == 0 ? "Chat history will be kept until you delete it."
                : $"History limit saved. Messages deleted: {count}.", 0);
        }
        catch (Exception ex) { ReportRetention("Could not finish applying the history limit. " + ex.Message, 0); }
    }

    private void Save(AppSettings settings)
    {
        _settings.Save(settings);
        _state = settings;
        if (_capture is GameChatCapture native) native.ApplySettings(settings);
        UpdateGameSession(_monitor.IsGameRunning);
        Changed(nameof(StartWithWindows));
        Changed(nameof(RecordingEnabled)); Changed(nameof(JournalConsent)); Changed(nameof(RecordRoom));
        Changed(nameof(RecordInBackground));
        Changed(nameof(RecordPrivate)); Changed(nameof(RecordTribe));
        Changed(nameof(HasAcceptedConsent)); Changed(nameof(CaptureConsentAction)); Changed(nameof(CalibrationAdvice));
        NotifyPauseState();
    }

    private void OnGameStateChanged(object? sender, bool running)
    {
        UpdateGameSession(running);
        _dispatcher.BeginInvoke(() =>
        {
            Changed(nameof(GameStatus)); Changed(nameof(SessionDetails)); Changed(nameof(CanStartLiveTest)); RefreshRecordingStatus();
        });
    }

    private void UpdateGameSession(bool running)
    {
        try
        {
            lock (_sessionGate)
            {
                var state = _settings.Load();
                if (running && !IsLiveTestBlocked && state is { HasAcceptedConsent: true, JournalConsent: true, RecordingEnabled: true, IsPaused: false })
                    _sessions.StartSession();
                else if (!running || IsLiveTestBlocked || state is not { HasAcceptedConsent: true, JournalConsent: true, RecordingEnabled: true })
                    _sessions.EndSession();
            }
        }
        catch (Exception ex) { _dispatcher.BeginInvoke(() => ShowError("Session storage: " + ex.Message)); }
    }


    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class RelayCommand(Action<object?> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
}
