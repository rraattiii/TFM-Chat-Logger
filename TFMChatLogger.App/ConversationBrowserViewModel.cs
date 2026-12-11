using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using TFMChatLogger.Core;

namespace TFMChatLogger.App;

public sealed record ConversationRow(string Section, string Key, string Label, int Count,
    string Preview, DateTimeOffset LatestAt, bool IsFavorite, ChatChannel? ChannelScope = null)
{
    public bool IsChannelOverview => Key.Length == 0 || ChannelScope.HasValue;
    public bool IsBookmarkView => Key.StartsWith("bookmarks:", StringComparison.Ordinal);
    public string? ConversationKey => IsChannelOverview ? null : IsBookmarkView ? Key[10..] : Key;
    public string LatestLabel => LatestAt == DateTimeOffset.MinValue ? "" : LatestAt.ToLocalTime().ToString("g");
    public string DisplayName => Label.Contains(" · ", StringComparison.Ordinal)
        ? Label[(Label.IndexOf(" · ", StringComparison.Ordinal) + 3)..] : Label;
    public string Kind => ChannelScope switch
    {
        ChatChannel.Room => "Room chat",
        ChatChannel.Tribe => "Tribe chat",
        ChatChannel.Whisper => "Private messages",
        _ => Key.Length == 0 ? "Local journal" :
        Key == "unresolved:private" ? "Private · unknown recipient" :
        IsBookmarkView ? "Bookmarked messages" :
        Label.StartsWith("Private · ", StringComparison.Ordinal) ? "Private messages" :
        Label.StartsWith("Room · ", StringComparison.Ordinal) ? "Room chat" :
        Label.StartsWith("Tribe · ", StringComparison.Ordinal) ? "Tribe chat" : "Unknown channel"
    };
    public string PreviewLine => Preview.Replace('\r', ' ').Replace('\n', ' ');
    public string Initials => JournalLabels.Initials(DisplayName);
    public int AvatarColor => JournalLabels.ColorIndex(DisplayName);
    public string CompactTimeLabel => LatestAt == DateTimeOffset.MinValue ? "" :
        LatestAt.LocalDateTime.Date == DateTime.Today ? LatestAt.ToLocalTime().ToString("HH:mm") :
        LatestAt.ToLocalTime().ToString("MMM d");
}
public sealed record MessageBubble(JournalMessage Record, bool ShowDate, string DateLabel)
{
    public bool IsOutgoing => Record.Direction == ChatDirection.Outgoing;
    private bool IsEdited => Record.IsCorrected || Record.CorrectedSender is not null;
    public string StatusLabel => IsEdited ? "Manually corrected · original OCR retained" :
        Record.RecognitionStatus == ParsingStatus.Parsed ? "OCR · unverified" : "Uncertain OCR · unverified";
    public string ShortStatus => IsEdited ? "Edited" :
        Record.RecognitionStatus == ParsingStatus.Parsed ? "" : "Uncertain OCR";
    public bool HasStatusNote => ShortStatus.Length > 0;
    public string DirectionLabel => Record.Direction switch
    {
        ChatDirection.Outgoing => "Sent",
        ChatDirection.Incoming => "Received",
        _ => ""
    };
    public string ChannelLabel => Record.Channel switch
    {
        ChatChannel.Whisper => "PRIVATE", ChatChannel.Room => "ROOM", ChatChannel.Tribe => "TRIBE", _ => "UNKNOWN"
    };
    public string SenderLabel => Record.DisplaySender ?? "Unknown sender";
    public string TimeLabel => Record.Recovery is null ? Record.ObservedAt.ToLocalTime().ToString("t") :
        Record.Recovery.EstimatedAt is { } estimate ? $"~{estimate.ToLocalTime():t}" : "Time unknown";
    public string Initials => JournalLabels.Initials(SenderLabel);
    public int AvatarColor => JournalLabels.ColorIndex(SenderLabel);
    public string ChannelDisplay => Record.Direction switch
    {
        ChatDirection.Outgoing => $"{ChannelLabel} · sent",
        ChatDirection.Incoming => $"{ChannelLabel} · received",
        _ => ChannelLabel
    };
    public string AccessibleLabel => $"{SenderLabel}, {Record.ObservedTimeLabel}, {ChannelDisplay}. {Record.Message}. {StatusLabel}";
    public string OriginalText => Record.OriginalRecognizedText ?? Record.Message;
    public string BookmarkLabel => Record.IsBookmarked ? "★ Bookmarked" : "☆ Bookmark";
}

internal static class JournalLabels
{
    public static string Initials(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "?";
        var first = StringInfo.GetNextTextElement(words[0]);
        if (words.Length > 1) first += StringInfo.GetNextTextElement(words[^1]);
        else if (first.Length < words[0].Length) first += StringInfo.GetNextTextElement(words[0], first.Length);
        return first.ToUpperInvariant();
    }

    public static int ColorIndex(string name) => name.Aggregate(0, (index, letter) => (index + letter) % 4);
}

public sealed class ConversationBrowserViewModel : INotifyPropertyChanged
{
    private readonly IJournalBrowserStore _store;
    private ConversationRow? _selectedConversation;
    private MessageBubble? _selectedMessage;
    private string _searchText = "";
    private DateTime? _fromDate;
    private DateTime? _toDate;
    private string _channel = "All channels";
    private string _direction = "All directions";
    private int _page;
    private int _total;
    private string _status = "";
    private string _correctionText = "";
    private string _correctedSender = "";
    private int _loadVersion;
    private int _refreshVersion;
    private bool _applyingConversations;
    private bool _applyingMessages;
    public bool EnableAsyncReads { get; set; }
    public const int PageSize = 100;

    public ConversationBrowserViewModel(IJournalBrowserStore store)
    {
        _store = store;
        ConversationView = CollectionViewSource.GetDefaultView(Conversations);
        ConversationView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ConversationRow.Section)));
        Refresh();
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<ConversationRow> Conversations { get; } = [];
    public ICollectionView ConversationView { get; }
    public ObservableCollection<MessageBubble> Messages { get; } = [];
    public IReadOnlyList<string> ChannelOptions { get; } = ["All channels", "Private", "Room", "Tribe"];
    public IReadOnlyList<string> DirectionOptions { get; } = ["All directions", "Incoming", "Outgoing"];
    public ConversationRow? SelectedConversation { get => _selectedConversation; set
    {
        if (_applyingConversations || Equals(_selectedConversation, value)) return;
        _selectedConversation = value;
        _page = 0;
        NotifyConversation();
        RequestPage();
    } }
    public MessageBubble? SelectedMessage { get => _selectedMessage; set
    {
        if (_applyingMessages || Equals(_selectedMessage, value)) return;
        bool sameMessage = value is not null && _selectedMessage?.Record == value.Record;
        _selectedMessage = value;
        if (!sameMessage)
        {
            _correctionText = value?.Record.Message ?? "";
            _correctedSender = value?.Record.DisplaySender ?? "";
        }
        Changed(); Changed(nameof(CorrectionText)); Changed(nameof(SelectedOriginalText));
        Changed(nameof(CorrectedSender)); Changed(nameof(SelectedOriginalUsername)); Changed(nameof(CanRestoreSender));
        Changed(nameof(HasMessage)); Changed(nameof(DeletionTarget));
    } }
    public string SelectedOriginalText => SelectedMessage?.OriginalText ?? "Select a message to inspect its original OCR text.";
    public string SelectedOriginalUsername => SelectedMessage?.Record.Sender ?? "Unknown";
    public bool CanRestoreSender => SelectedMessage?.Record.CorrectedSender is not null;
    public string CorrectedSender { get => _correctedSender; set { _correctedSender = value; Changed(); } }

    public async Task CorrectSelectedSenderAsync(bool restoreOriginal = false)
    {
        if (SelectedMessage is not { } bubble) return;
        var value = restoreOriginal ? null : CorrectedSender;
        try
        {
            await Task.Run(() => _store.CorrectSender(bubble.Record.Id, value));
            await RefreshAsync();
            Status = restoreOriginal ? "Original OCR username restored." : "Username correction saved for this message.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }
    public string SelectedConversationLabel => SelectedConversation?.Label ?? "All messages";
    public string SelectedConversationTitle => SelectedConversation?.DisplayName ?? "All messages";
    public string SelectedConversationSubtitle => SelectedConversation?.Kind ?? "Local journal";
    public bool HasConversation => SelectedConversation is { IsChannelOverview: false };
    public bool ShowMessageChannel => SelectedConversation is null or { Key: "" } or { IsBookmarkView: true };
    public bool HasMessage => SelectedMessage is not null;
    public string DeletionTarget => HasMessage
        ? $"Selected in Journal: {SelectedMessage!.SenderLabel}, {SelectedMessage.TimeLabel}"
        : HasConversation ? $"Selected conversation: {SelectedConversationTitle}" : "Select a message or conversation in Journal.";
    public string FavoriteLabel => SelectedConversation?.IsFavorite == true ? "★ Remove favorite" : "☆ Favorite conversation";
    public string ExportLabel => HasConversation ? "_Export conversation" :
        SelectedConversation?.ChannelScope is null ? "_Export all messages" : "_Export channel";
    public string SearchText { get => _searchText; set { _searchText = value; Changed(); NotifySearch(); } }
    public DateTime? FromDate { get => _fromDate; set { if(_fromDate==value)return; _fromDate = value; Changed(); _page=0; RequestPage(); } }
    public DateTime? ToDate { get => _toDate; set { if(_toDate==value)return; _toDate = value; Changed(); _page=0; RequestPage(); } }
    public bool CanFilterChannel => SelectedConversation?.ChannelScope is null;
    public string SelectedChannel
    {
        get => SelectedConversation?.ChannelScope switch
        {
            ChatChannel.Room => "Room",
            ChatChannel.Tribe => "Tribe",
            ChatChannel.Whisper => "Private",
            _ => _channel
        };
        set
        {
            if (!CanFilterChannel || _channel == value) return;
            _channel = value;
            Changed();
            _page = 0;
            RequestPage();
        }
    }
    public string SelectedDirection { get => _direction; set { if(_direction==value)return; _direction = value; Changed(); _page=0; RequestPage(); } }
    public string CorrectionText { get => _correctionText; set { _correctionText = value; Changed(); } }
    public string Status { get => _status; private set { _status = value; Changed(); } }
    public int PageNumber => _page + 1;
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(_total / (double)PageSize));
    public string PageLabel => $"Page {PageNumber} of {TotalPages} · {_total} messages";
    public bool CanPrevious => _page > 0;
    public bool CanNext => _page + 1 < TotalPages;
    public bool HasSearch => !string.IsNullOrWhiteSpace(SearchText) || FromDate.HasValue || ToDate.HasValue ||
        (CanFilterChannel && SelectedChannel != "All channels") || SelectedDirection != "All directions";
    public bool IsEmpty => Messages.Count == 0;
    public string EmptyTitle => HasSearch ? "No matching messages" : "No messages yet";
    public string EmptyHint => HasSearch ? "Try another search or clear your filters." :
        "Saved Transformice chat appears here.";

    public void Refresh()
    {
        if (EnableAsyncReads) { _ = RefreshAsync(); return; }
        try
        {
            var summaries = _store.GetConversations();
            ApplySummaries(summaries);
            LoadPage();
        }
        catch (Exception ex) { Status = ex.Message; }
    }
    public async Task RefreshAsync()
    {
        var version=Interlocked.Increment(ref _refreshVersion);
        try
        {
            var summaries=await Task.Run(_store.GetConversations);
            if(version!=_refreshVersion) return;
            ApplySummaries(summaries);
            await LoadPageAsync();
        }
        catch(Exception ex) { if(version==_refreshVersion) Status=ex.Message; }
    }
    private void ApplySummaries(IReadOnlyList<ConversationSummary> summaries)
    {
            var selectedKey = SelectedConversation?.Key ?? "";
            var rows = new List<ConversationRow>
            {
                new("Channels", "", "All messages", summaries.Sum(x => x.MessageCount), "", DateTimeOffset.MinValue, false),
                ChannelRow("channel:room", "Room", ChatChannel.Room),
                ChannelRow("channel:tribe", "Tribe", ChatChannel.Tribe),
                ChannelRow("channel:whispers", "Whispers", ChatChannel.Whisper)
            };
            foreach (var summary in summaries.Where(x=>x.IsFavorite).OrderByDescending(x=>x.LatestAt))
                rows.Add(new("Favorites",summary.Key,summary.Label,summary.MessageCount,summary.LatestPreview,summary.LatestAt,true));
            foreach (var summary in summaries.Where(x=>x.BookmarkedCount>0).OrderByDescending(x=>x.LatestAt))
                rows.Add(new("Bookmarks","bookmarks:"+summary.Key,summary.Label,
                    summary.BookmarkedCount,"Saved message bookmarks",summary.LatestAt,summary.IsFavorite));
            foreach (var summary in summaries.Where(x=>!x.IsFavorite || x.Key=="unresolved:private").OrderBy(x => x.Key == "unresolved:private" ? 1 : 0)
                         .ThenByDescending(x => x.LatestAt))
            {
                var section = summary.Key == "unresolved:private" ? "Unknown recipients" :
                    "Recent conversations";
                rows.Add(new(section, summary.Key, summary.Label, summary.MessageCount,
                    summary.LatestPreview, summary.LatestAt, summary.IsFavorite));
            }
            if (Conversations.SequenceEqual(rows)) return;
            _applyingConversations = true;
            try
            {
                Conversations.Clear();
                foreach (var row in rows) Conversations.Add(row);
            }
            finally { _applyingConversations = false; }
            _selectedConversation = Conversations.FirstOrDefault(x => x.Key == selectedKey) ?? Conversations[0];
            NotifyConversation();

            ConversationRow ChannelRow(string key, string label, ChatChannel channel) =>
                new("Channels", key, label, summaries.Where(summary => summary.Channel == channel).Sum(summary => summary.MessageCount),
                    "", DateTimeOffset.MinValue, false, channel);
    }

    private void NotifyConversation()
    {
        Changed(nameof(SelectedConversation)); Changed(nameof(SelectedConversationLabel));
        Changed(nameof(SelectedConversationTitle)); Changed(nameof(SelectedConversationSubtitle));
        Changed(nameof(HasConversation)); Changed(nameof(FavoriteLabel)); Changed(nameof(DeletionTarget));
        Changed(nameof(ShowMessageChannel)); Changed(nameof(ExportLabel));
        Changed(nameof(SelectedChannel)); Changed(nameof(CanFilterChannel));
    }

    private void NotifySearch()
    {
        Changed(nameof(HasSearch)); Changed(nameof(EmptyTitle)); Changed(nameof(EmptyHint));
    }

    private void RequestPage() { NotifySearch(); if(EnableAsyncReads) _=LoadPageAsync(); else LoadPage(); }
    public void Search() { _page = 0; RequestPage(); }
    public void ClearSearch()
    {
        SearchText = ""; _fromDate = null; _toDate = null;
        _channel = "All channels"; _direction = "All directions";
        Changed(nameof(FromDate)); Changed(nameof(ToDate)); Changed(nameof(SelectedChannel)); Changed(nameof(SelectedDirection));
        Search();
    }
    public void NextPage() { if (CanNext) { _page++; RequestPage(); } }
    public void PreviousPage() { if (CanPrevious) { _page--; RequestPage(); } }

    private JournalSearch Query(int page) => new(
        SelectedConversation?.ConversationKey,
        SearchText,
        FromDate is { } from ? new DateTimeOffset(from.Date) : null,
        ToDate is { } to ? new DateTimeOffset(to.Date.AddDays(1)) : null,
        SelectedChannel switch { "Private" => ChatChannel.Whisper, "Room" => ChatChannel.Room,
            "Tribe" => ChatChannel.Tribe, _ => null },
        SelectedDirection switch { "Incoming" => ChatDirection.Incoming, "Outgoing" => ChatDirection.Outgoing, _ => null },
        page, PageSize, SelectedConversation?.IsBookmarkView == true);

    private void LoadPage()
    {
        try
        {
            var selectedId = SelectedMessage?.Record.Id;
            if (FromDate is { } from && ToDate is { } to && from.Date > to.Date)
                throw new ArgumentException("Start date must be on or before end date.");
            var result = _store.Search(Query(_page));
            _total = result.TotalCount;
            if (_page >= TotalPages) { _page = TotalPages - 1; result = _store.Search(Query(_page)); }
            ApplyPage(result,selectedId);
        }
        catch (Exception ex) { Status = ex.Message; }
    }
    private async Task LoadPageAsync()
    {
        var version=Interlocked.Increment(ref _loadVersion);
        try
        {
            var selectedId=SelectedMessage?.Record.Id;
            if (FromDate is { } from && ToDate is { } to && from.Date > to.Date)
                throw new ArgumentException("Start date must be on or before end date.");
            var query=Query(_page);
            var result=await Task.Run(()=>_store.Search(query));
            if(version!=_loadVersion) return;
            _total=result.TotalCount;
            if(_page>=TotalPages)
            {
                _page=TotalPages-1;
                var corrected=Query(_page);
                result=await Task.Run(()=>_store.Search(corrected));
                if(version!=_loadVersion) return;
            }
            ApplyPage(result,selectedId);
        }
        catch(Exception ex) { if(version==_loadVersion) Status=ex.Message; }
    }
    private void ApplyPage(JournalSearchResult result,long? selectedId)
    {
            var page = new List<MessageBubble>();
            DateTime? lastDate = null;
            foreach (var record in result.Messages)
            {
                var date = (record.Recovery?.AnchorObservedAt ?? record.ObservedAt).ToLocalTime().Date;
                var showDate = lastDate != date;
                page.Add(new(record, showDate, date.ToString("D")));
                lastDate = date;
            }
            // Extend the newest page without resetting the scroll position or the selection.
            _applyingMessages = true;
            bool reset = Messages.Count > page.Count || !Messages.SequenceEqual(page.Take(Messages.Count));
            try
            {
                if (reset) Messages.Clear();
                for (int index = Messages.Count; index < page.Count; index++) Messages.Add(page[index]);
            }
            finally { _applyingMessages = false; }
            var selection = Messages.FirstOrDefault(x => x.Record.Id == selectedId);
            if (reset && Equals(selection, SelectedMessage))
            {
                _selectedMessage = selection;
                Changed(nameof(SelectedMessage));
            }
            else SelectedMessage = selection;
            Changed(nameof(PageLabel)); Changed(nameof(CanPrevious)); Changed(nameof(CanNext));
            Changed(nameof(IsEmpty));
            NotifySearch();
            Status = "";
    }

    public void ToggleFavorite()
    {
        if (SelectedConversation is not { ConversationKey: { } key } row) return;
        try { _store.SetFavorite(key, !row.IsFavorite); Refresh(); }
        catch (Exception ex) { Status = ex.Message; }
    }
    public void ToggleBookmark()
    {
        if (SelectedMessage is not { } bubble) return;
        try { _store.SetBookmarked(bubble.Record.Id, !bubble.Record.IsBookmarked); Refresh(); }
        catch (Exception ex) { Status = ex.Message; }
    }
    public void CorrectSelected()
    {
        if (SelectedMessage is not { } bubble) return;
        try { _store.CorrectMessage(bubble.Record.Id, CorrectionText); Refresh(); Status = "Correction saved; original OCR text retained."; }
        catch (Exception ex) { Status = ex.Message; }
    }
    public void DeleteSelectedMessage()
    {
        if (SelectedMessage is not { } bubble) return;
        try { _store.DeleteMessage(bubble.Record.Id); Refresh(); Status = "Message deleted locally."; }
        catch (Exception ex) { Status = ex.Message; }
    }
    public void DeleteSelectedConversation()
    {
        if (SelectedConversation?.ConversationKey is not { } key) return;
        try { var count = _store.DeleteConversation(key); Refresh(); Status = $"Deleted {count} messages locally."; }
        catch (Exception ex) { Status = ex.Message; }
    }
    public void DeleteAll()
    {
        try { var count = _store.DeleteAll(); Refresh(); Status = $"Deleted {count} messages locally."; }
        catch (Exception ex) { Status = ex.Message; }
    }
    public int ExportSelected(string path, string format)
    {
        var row = SelectedConversation;
        var count = JournalExportService.Export(_store, row?.ConversationKey, path, format, row?.ChannelScope);
        Status = $"Exported {count} messages to {path}";
        return count;
    }
    public void CreateEncryptedBackup(string path, string password)
    {
        _store.CreateEncryptedBackup(path, password);
        Status = $"Encrypted backup saved to {path}";
    }
    public void DecryptBackupToFile(string backupPath, string destinationPath, string password)
    {
        _store.DecryptBackupToFile(backupPath, destinationPath, password);
        Status = $"Decrypted backup to {destinationPath}. Close the app before replacing the live database.";
    }

    public async Task ToggleFavoriteAsync()
    {
        if (SelectedConversation is not { ConversationKey: { } key } row) return;
        try { await Task.Run(()=>_store.SetFavorite(key,!row.IsFavorite)); await RefreshAsync(); }
        catch(Exception ex) { Status=ex.Message; }
    }
    public async Task ToggleBookmarkAsync()
    {
        if(SelectedMessage is not { } bubble) return;
        try { await Task.Run(()=>_store.SetBookmarked(bubble.Record.Id,!bubble.Record.IsBookmarked)); await RefreshAsync(); }
        catch(Exception ex) { Status=ex.Message; }
    }
    public async Task CorrectSelectedAsync()
    {
        if(SelectedMessage is not { } bubble) return;
        var correction=CorrectionText;
        try { await Task.Run(()=>_store.CorrectMessage(bubble.Record.Id,correction)); await RefreshAsync(); Status="Correction saved; original OCR text retained."; }
        catch(Exception ex) { Status=ex.Message; }
    }
    internal async Task DeleteMessageAsync(long id)
    {
        try { await Task.Run(()=>_store.DeleteMessage(id)); await RefreshAsync(); Status="Message deleted locally."; }
        catch(Exception ex) { Status=ex.Message; }
    }
    internal async Task DeleteConversationAsync(ConversationRow row)
    {
        if (row.ConversationKey is not { } key) return;
        try { var count=await Task.Run(()=>_store.DeleteConversation(key)); await RefreshAsync(); Status=$"Deleted {count} messages locally."; }
        catch(Exception ex) { Status=ex.Message; }
    }
    public async Task DeleteAllAsync()
    {
        try
        {
            var result = await Task.Run(_store.DeleteAllWithResult);
            await RefreshAsync();
            Status = $"Deleted {result.MessagesDeleted} messages and conversation favorites. Settings and session dates are kept.";
            if (result.CompactionError is { } error) Status += " Database compaction failed. " + error;
        }
        catch (Exception ex)
        {
            await RefreshAsync();
            Status = "Could not delete chat history. " + ex.Message;
        }
    }
    public async Task<int> ExportSelectedAsync(string path,string format)
    {
        var row = SelectedConversation;
        Status="Exporting messages locally...";
        var count=await Task.Run(()=>JournalExportService.Export(_store,row?.ConversationKey,path,format,row?.ChannelScope));
        Status=$"Exported {count} messages to {path}";
        return count;
    }
    public async Task CreateEncryptedBackupAsync(string path,string password)
    {
        Status="Creating encrypted local backup...";
        await Task.Run(()=>_store.CreateEncryptedBackup(path,password));
        Status=$"Encrypted backup saved to {path}";
    }
    public async Task DecryptBackupToFileAsync(string backupPath,string destinationPath,string password)
    {
        Status="Verifying encrypted backup locally...";
        await Task.Run(()=>_store.DecryptBackupToFile(backupPath,destinationPath,password));
        Status=$"Decrypted backup to {destinationPath}. Close the app before replacing the live database.";
    }

    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
