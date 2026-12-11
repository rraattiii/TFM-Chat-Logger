namespace TFMChatLogger.Core;

public enum ChatChannel { Unknown, General, Whisper, Tribe, Room }
public enum ChatDirection { Incoming, Outgoing }
public sealed record ChatMessage(long Id, long SessionId, string Username, string Message, DateTimeOffset Timestamp, ChatChannel Channel, ChatDirection Direction);
public sealed record GameSession(long Id, DateTimeOffset StartedAt, DateTimeOffset? EndedAt) { public TimeSpan? Duration => EndedAt is null ? null : EndedAt - StartedAt; }
public sealed record ChatRegion(double X, double Y, double Width, double Height)
{
    public bool IsValid => X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= 1 && Y + Height <= 1;
}
public sealed record AppSettings(bool HasAcceptedConsent = false, bool StartWithWindows = false, bool OpenOnGameLaunch = false, bool IsPaused = false, ChatRegion? Region = null,
    bool RecordingEnabled = false, bool RecordRoom = true, bool RecordPrivate = false, bool RecordTribe = true, int RetentionDays = 0,
    bool JournalConsent = false, bool RecordingRegionConfirmed = false, bool UseLightTheme = false,
    DateTimeOffset? CaptureConsentAt = null, DateTimeOffset? JournalConsentAt = null, DateTimeOffset? PrivateConsentAt = null,
    bool CaptureConsentWithdrawn = false, bool RecordInBackground = false, bool ShowPatreonLink = true);
public sealed record RecognitionDiagnostic(string Text, TimeSpan Duration, string? Error, byte[]? PreviewPng, DateTimeOffset Timestamp,
    bool CaptureAvailable = true, bool CapturePerformed = false, bool RecognitionPerformed = false, long CaptureStartTick = 0,
    RoomRowEvidence? RoomRows = null, ChatCaptureOutcome? CaptureOutcome = null);
public sealed record ChatRowPosition(int Top, int Height, int FrameWidth, int FrameHeight);
public sealed record RoomRowVisual(int Top, int Height, int FrameWidth, ulong InkFingerprint);
public sealed record RoomRowEvidence(IReadOnlySet<int> Headers, IReadOnlySet<int> Continuations,
    IReadOnlyDictionary<int, RoomRowVisual>? VisualRows = null, IReadOnlyDictionary<int, ChatRowPosition>? Positions = null,
    IReadOnlyList<ChatRowPosition>? ChatTextPositions = null);
public sealed record JournalOcrResult(string Text, RoomRowEvidence RoomRows);
public enum ChatCaptureOutcome { Accepted, Unchanged, WindowUnavailable, PrintWindowFailed, TimedOut, BlankFrame, RegionUnverified }
public sealed record JournalCaptureFrame(byte[]? Image, ChatCaptureOutcome Outcome);
public interface IOcrEngine
{
    string Status { get; }
    Task<string> RecognizeAsync(byte[] png, CancellationToken cancellationToken);
}
public interface IJournalOcrEngine : IOcrEngine
{
    /// <summary>Recognize an independently verified message-list crop and return visual room evidence by text line.</summary>
    Task<JournalOcrResult> RecognizeJournalAsync(byte[] png, CancellationToken cancellationToken);
}
public interface IChatRegionCapture
{
    bool IsGameAvailable { get; }
    bool IsJournalGameAvailable => IsGameAvailable;
    Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken cancellationToken);
}
public interface IAutomaticChatRegionCapture : IChatRegionCapture
{
    bool HasViewportEvidence => false;
    /// <summary>Return only the detected message area, or null when its boundaries are uncertain.</summary>
    Task<byte[]?> CaptureChatAsync(CancellationToken cancellationToken);
    async Task<JournalCaptureFrame> CaptureJournalFrameAsync(CancellationToken cancellationToken)
    {
        var image = await CaptureChatAsync(cancellationToken).ConfigureAwait(false);
        return new(image, image is null ? ChatCaptureOutcome.RegionUnverified : ChatCaptureOutcome.Accepted);
    }
}
public interface IChatRecognitionService
{
    bool IsRecording { get; }
    event EventHandler<RecognitionDiagnostic>? DiagnosticUpdated;
    Task StartAsync(long sessionId, CancellationToken cancellationToken = default);
    Task StartJournalAsync(long sessionId, CancellationToken cancellationToken = default) =>
        StartAsync(sessionId, cancellationToken);
    Task StopAsync(CancellationToken cancellationToken = default);
    void InvalidateFrame() { }
}
public interface IProcessMonitor { bool IsGameRunning { get; } event EventHandler<bool>? GameRunningChanged; Task StartAsync(CancellationToken cancellationToken = default); Task StopAsync(CancellationToken cancellationToken = default); }
public interface IGameSessionService { GameSession? CurrentSession { get; } GameSession StartSession(DateTimeOffset? startedAt = null); GameSession? EndSession(DateTimeOffset? endedAt = null); }
public interface ISettingsStore { AppSettings Load(); void Save(AppSettings settings); }
public interface IStartupManager { void SetEnabled(bool enabled); }
public interface IChatMessageStore { long Add(ChatMessage message); IReadOnlyList<ChatMessage> GetForSession(long sessionId); }
public interface IGameSessionStore { long Add(GameSession session); void End(long id, DateTimeOffset endedAt); IReadOnlyList<GameSession> GetAll(); }
public enum RecipientSource { Unknown, Visible, ManuallyAssociated }
public sealed record RecoveredMessageTime(DateTimeOffset RecoveredAt, DateTimeOffset? EstimatedAt, DateTimeOffset AnchorObservedAt);
public sealed record JournalMessage(long Id, long SessionId, string? Sender, string? Recipient, string Message,
    DateTimeOffset ObservedAt, ChatChannel? Channel, ChatDirection? Direction, ParsingStatus RecognitionStatus,
    string? ConversationUsername, RecipientSource RecipientSource, string EvidenceKey,
    string? OriginalRecognizedText = null, bool IsBookmarked = false, bool IsCorrected = false, string? CorrectedSender = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    RecoveredMessageTime? Recovery = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string ObservedTimeLabel => Recovery is null ? ObservedAt.ToLocalTime().ToString("g") :
        Recovery.EstimatedAt is { } estimate ? $"{estimate.ToLocalTime():g} (estimated)" : "Time unknown";

    [System.Text.Json.Serialization.JsonIgnore]
    public string? DisplaySender => CorrectedSender ?? Sender;

    [System.Text.Json.Serialization.JsonIgnore]
    public string? DisplayConversationUsername => Channel == ChatChannel.Whisper && Direction == ChatDirection.Incoming &&
        Sender is not null && Sender == ConversationUsername ? DisplaySender : ConversationUsername;
}
public sealed record ConversationSummary(string Key, string Label, ChatChannel? Channel, int MessageCount,
    string LatestPreview, DateTimeOffset LatestAt, bool IsFavorite, int BookmarkedCount = 0);
public sealed record JournalSearch(string? ConversationKey = null, string? Text = null,
    DateTimeOffset? From = null, DateTimeOffset? ToExclusive = null,
    ChatChannel? Channel = null, ChatDirection? Direction = null,
    int Page = 0, int PageSize = 100, bool BookmarkedOnly = false);
public sealed record JournalSearchResult(IReadOnlyList<JournalMessage> Messages, int TotalCount);
public sealed record JournalInsertResult(long Id,bool Inserted);
public sealed record JournalDeletionResult(int MessagesDeleted, string? CompactionError = null);
public interface IJournalStore
{
    long AddIfNew(JournalMessage message);
    JournalInsertResult AddWithOutcome(JournalMessage message) => new(AddIfNew(message),true);
    IReadOnlyList<JournalMessage> GetAll();
    IReadOnlyList<JournalMessage> GetRecentForSession(long sessionId, int limit);
    void AssociateRecipient(long id, string recipient);
    int DeleteBefore(DateTimeOffset cutoff);
    int DeleteAll();
    JournalDeletionResult DeleteAllWithResult() => new(DeleteAll());
    bool NeedsFreshCaptureBaseline() => false;
}
public interface IJournalBrowserStore : IJournalStore
{
    string DatabasePath { get; }
    IReadOnlyList<ConversationSummary> GetConversations();
    JournalSearchResult Search(JournalSearch query);
    void SetFavorite(string conversationKey, bool favorite);
    void SetBookmarked(long messageId, bool bookmarked);
    void CorrectMessage(long messageId, string correctedText);
    void CorrectSender(long messageId, string? correctedSender);
    int DeleteMessage(long messageId);
    int DeleteConversation(string conversationKey);
    void CreateEncryptedBackup(string destinationPath, string password);
    void DecryptBackupToFile(string backupPath, string destinationPath, string password);
}
