using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using TFMChatLogger.Core;

namespace TFMChatLogger.App;

public sealed class JournalViewModel : INotifyPropertyChanged
{
    private readonly IJournalStore _store;
    private IReadOnlyList<JournalMessage> _all = [];
    private string _selectedConversation = "All messages";
    private JournalMessage? _selectedMessage;
    private string _associateWith = "";
    private string _error = "";

    public JournalViewModel(IJournalStore store, bool loadImmediately = true)
    {
        _store = store;
        if (loadImmediately) Refresh();
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<JournalMessage> Messages { get; } = [];
    public ObservableCollection<string> Conversations { get; } = [];
    public string SelectedConversation { get => _selectedConversation; set { _selectedConversation = value; Changed(); Filter(); } }
    public JournalMessage? SelectedMessage { get => _selectedMessage; set { _selectedMessage = value; Changed(); } }
    public string AssociateWith { get => _associateWith; set { _associateWith = value; Changed(); } }
    public string Error { get => _error; private set { _error = value; Changed(); } }
    public void ReportError(string message) => Error = message;
    public ICommand RefreshCommand => new RelayCommand(_ => _ = RefreshAsync());
    public ICommand AssociateCommand => new RelayCommand(_ => Associate());

    public void Refresh()
    {
        try
        {
            ApplyMessages(_store.GetAll());
        }
        catch (Exception ex) { Error = ex.Message; }
    }
    public async Task RefreshAsync()
    {
        try { ApplyMessages(await Task.Run(_store.GetAll)); }
        catch(Exception ex) { Error=ex.Message; }
    }
    private void ApplyMessages(IReadOnlyList<JournalMessage> messages)
    {
            _all = messages;
            if (SelectedMessage is { } selectedRecord && !_all.Any(message => message.Id == selectedRecord.Id))
                SelectedMessage = null;
            var selected = SelectedConversation;
            Conversations.Clear();
            Conversations.Add("All messages");
            Conversations.Add("Unresolved whispers");
            foreach (var name in _all.Select(x => x.DisplayConversationUsername).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x => x))
                Conversations.Add(name!);
            if (!Conversations.Contains(selected)) _selectedConversation = "All messages";
            Changed(nameof(SelectedConversation));
            Filter();
            Error = "";
    }

    private void Filter()
    {
        Messages.Clear();
        foreach (var message in _all.Where(x => SelectedConversation switch
        {
            "All messages" => true,
            "Unresolved whispers" => x.Channel == ChatChannel.Whisper && x.Direction == ChatDirection.Outgoing && x.Recipient is null,
            _ => x.DisplayConversationUsername == SelectedConversation
        })) Messages.Add(message);
    }

    private void Associate()
    {
        if (SelectedMessage is null) { Error = "Select an unresolved outgoing whisper first."; return; }
        try { _store.AssociateRecipient(SelectedMessage.Id, AssociateWith); AssociateWith = ""; Refresh(); }
        catch (Exception ex) { Error = ex.Message; }
    }
    public async Task AssociateAsync()
    {
        if(SelectedMessage is null) { Error="Select an unresolved outgoing whisper first."; return; }
        var id=SelectedMessage.Id;
        var recipient=AssociateWith;
        try { await Task.Run(()=>_store.AssociateRecipient(id,recipient)); AssociateWith=""; await RefreshAsync(); }
        catch(Exception ex) { Error=ex.Message; }
    }

    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
