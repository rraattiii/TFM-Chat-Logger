using System.Drawing;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Navigation;
using System.Windows.Threading;
using TFMChatLogger.Core;
using Forms=System.Windows.Forms;
using Button = System.Windows.Controls.Button;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using ScrollViewer = System.Windows.Controls.ScrollViewer;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
namespace TFMChatLogger.App;
public partial class MainWindow:Window
{
    public static Uri PatreonPage { get; } = new("https://www.patreon.com/cw/Strelok933");
    private readonly Forms.NotifyIcon _tray;
    private readonly Forms.ToolStripMenuItem _trayStatus;
    private readonly Forms.ToolStripMenuItem _trayPause;
#if WOODEN_INTERFACE
    private const string IconName = "CheeseJournal";
#else
    private const string IconName = "ChatLogger";
#endif
    private readonly Icon _appIcon = LoadTrayIcon(IconName);
    private readonly Icon _activeIcon = LoadTrayIcon(IconName + "Active");
    private readonly Icon _pausedIcon = LoadTrayIcon(IconName + "Paused");
    private readonly OcrTestViewModel _ocr;
    private readonly JournalViewModel _journalViewModel;
    private readonly IJournalRecorder _journal;
    private readonly AutomaticJournalController? _automaticJournal;
    private bool _exitRequested;
    private bool _followNewest = true;
    private bool _scrollQueued;
    private bool _sidebarRequested = true;
    private string? _displayedConversationKey;
    private OcrTestWindow? _ocrWindow;
    private JournalWindow? _historyWindow;
    private bool _openingOcr;
    private bool _privateBeta;
    private ConversationBrowserViewModel Browser => ((MainViewModel)DataContext).Browser;
    public string TrayStatusText => _tray.Text;
    public string TrayPauseText => _trayPause.Text ?? "";
    public bool IsTrayVisible => _tray.Visible;
#if WOODEN_INTERFACE
    internal Forms.ContextMenuStrip ReviewTrayMenu => _tray.ContextMenuStrip!;
#endif
    public MainWindow(MainViewModel vm,OcrTestViewModel ocr,JournalViewModel journalViewModel,IJournalRecorder journal,AutomaticJournalController? automaticJournal=null)
    {
        InitializeComponent(); DataContext=vm; vm.Browser.EnableAsyncReads=true; _ocr=ocr; _journalViewModel=journalViewModel; _journal=journal; _automaticJournal=automaticJournal;
        _tray=new Forms.NotifyIcon { Text="TFM Chat Logger", Icon=_appIcon, Visible=true };
        var menu=new Forms.ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false };
#if WOODEN_INTERFACE
        if (!Forms.SystemInformation.HighContrast) WoodenTrayStyle.Apply(menu);
#endif
        _trayStatus=new Forms.ToolStripMenuItem("Status: Not recording") { Enabled=false };
        menu.Items.Add(_trayStatus);
        menu.Items.Add("Open",null,(_,_)=>ShowFromTray());
        _trayPause = new Forms.ToolStripMenuItem("Pause",null,(_,_)=>vm.TogglePauseCommand.Execute(null));
        menu.Items.Add(_trayPause);
        menu.Items.Add("Exit", null, (_, _) =>
        {
            LifecycleDiagnostics?.Record("tray-exit-requested");
            RequestExit();
        });
        _tray.ContextMenuStrip=menu; _tray.DoubleClick+=(_,_)=>ShowFromTray();
        _ocr.PropertyChanged+=OnOcrStateChanged;
        vm.PropertyChanged+=OnMainStateChanged;
        Browser.PropertyChanged += OnBrowserChanged;
        Browser.Messages.CollectionChanged += OnMessagesChanged;
        IsVisibleChanged += (_, _) => UpdateJournalVisibility();
        StateChanged += (_, _) => UpdateJournalVisibility();
        UpdateJournalVisibility();
        Loaded += (_, _) => { ShowPage(0); QueueScrollToLatest(); };
        MessageList.AddHandler(ScrollViewer.ScrollChangedEvent,
            new System.Windows.Controls.ScrollChangedEventHandler(OnMessagesScrolled));
        Closing+=(_,e)=>
        {
            if (_exitRequested || System.Windows.Application.Current?.Dispatcher.HasShutdownStarted==true) return;
            e.Cancel=true;
            WindowState=WindowState.Minimized;
            ShowInTaskbar=false;
            LifecycleDiagnostics?.Record("window-hidden-to-tray");
        };
        UpdateLiveTestTitle(vm);
        UpdateTrayStatus();
    }
    private void StartLiveTestClick(object sender, RoutedEventArgs e)
    {
        var vm = (MainViewModel)DataContext;
        if (!vm.CanStartLiveTest) return;
        if (System.Windows.MessageBox.Show(this,
                "Start only when your account is in a private test room with fictional chat. " +
                "This allows chat capture and saving to a separate local journal for up to 12 minutes.",
                "Start live test?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            vm.AuthorizeLiveTest();
    }

    private async void OpenOcrTest(object sender,RoutedEventArgs e)
    {
        if (_ocrWindow is not null) { _ocrWindow.Activate(); return; }
        if (_openingOcr || _exitRequested) return;
        _openingOcr = true;
        if (sender is Button button) button.IsEnabled = false;
        try
        {
            if (_automaticJournal is not null) await _automaticJournal.SuspendForOcrTestAsync();
            if (_exitRequested)
            {
                _automaticJournal?.ResumeAfterOcrTest();
                return;
            }
            var window=new OcrTestWindow(_ocr){Owner=this, Icon=Icon};
            _ocrWindow = window;
            window.Closed+=(_,_)=>
            {
                _ocrWindow = null;
                ((MainViewModel)DataContext).RefreshCalibrationStatus();
                _automaticJournal?.ResumeAfterOcrTest();
            };
            window.Show();
        }
        catch(Exception ex) { _ocrWindow = null; _automaticJournal?.ResumeAfterOcrTest(); ShowError(ex); }
        finally
        {
            _openingOcr = false;
            if (sender is Button source) source.IsEnabled = true;
        }
    }
    private async void OpenJournal(object sender,RoutedEventArgs e)
    {
        if (_historyWindow is { } open) { open.Activate(); return; }
        var history = new JournalWindow(_journalViewModel) { Owner = this, Icon = Icon };
        _historyWindow = history;
        history.Closed += (_, _) => _historyWindow = null;
        history.Show();
        await _journalViewModel.RefreshAsync();
    }
    private async void RefreshJournalClick(object sender,RoutedEventArgs e) => await Browser.RefreshAsync();
    private void SearchClick(object sender,RoutedEventArgs e) { _followNewest = true; Browser.Search(); }
    private void ClearSearchClick(object sender,RoutedEventArgs e) { _followNewest = true; Browser.ClearSearch(); }
    private void PreviousPageClick(object sender,RoutedEventArgs e) { _followNewest = true; Browser.PreviousPage(); }
    private void NextPageClick(object sender,RoutedEventArgs e) { _followNewest = true; Browser.NextPage(); }
    private async void FavoriteClick(object sender,RoutedEventArgs e) => await Browser.ToggleFavoriteAsync();
    private async void BookmarkClick(object sender,RoutedEventArgs e) => await Browser.ToggleBookmarkAsync();
    private async void CorrectMessageClick(object sender,RoutedEventArgs e)
    {
        await Browser.CorrectSelectedAsync();
        if (Browser.Status.StartsWith("Correction saved", StringComparison.Ordinal))
            CorrectionEditor.Visibility = Visibility.Collapsed;
    }

    private void ShowJournalClick(object sender, RoutedEventArgs e) => ShowPage(0);
    private void ShowSettingsClick(object sender, RoutedEventArgs e) => ShowPage(1);

    private void OpenPatreonLink(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not MainViewModel { IsPatreonLinkAvailable: true } || e.Uri != PatreonPage) return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(PatreonPage.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ((MainViewModel)DataContext).ShowError("Could not open Patreon in the default browser. " + ex.Message);
        }
    }

    internal void ShowPage(int page)
    {
        Navigation.SelectedIndex = page;
        var accent = (Style)FindResource("SelectedNavigation");
        var standard = (Style)FindResource(typeof(Button));
        JournalNav.Style = page == 0 ? accent : standard;
        SettingsNav.Style = page == 1 ? accent : standard;
        UpdateJournalVisibility();
        if (page == 0) Browser.Refresh();
    }

    private void UpdateJournalVisibility()
    {
        if (DataContext is MainViewModel vm)
            vm.IsJournalVisible = IsVisible && WindowState != WindowState.Minimized && Navigation.SelectedIndex == 0;
    }

    internal void MarkAsSample()
    {
#if WOODEN_INTERFACE
        Title = "TFM Chat Logger · Wooden journal review";
#else
        Title = "TFM Chat Logger · Foundation Hardening 01 Review";
#endif
        ReviewLabel.Visibility = Visibility.Visible;
        UpdateTrayStatus();
    }

    private void SelectContextMessage(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: MessageBubble message } item)
        {
            Browser.SelectedMessage = message;
            item.Focus();
        }
    }

    private void OpenMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OpenCorrectionClick(object sender, RoutedEventArgs e) => OpenInspector(edit: true);
    private void OpenUsernameCorrectionClick(object sender, RoutedEventArgs e) => OpenInspector(edit: false, editUsername: true);
    private async void CorrectSenderClick(object sender, RoutedEventArgs e) => await Browser.CorrectSelectedSenderAsync();
    private async void RestoreSenderClick(object sender, RoutedEventArgs e) => await Browser.CorrectSelectedSenderAsync(restoreOriginal: true);
    internal void OpenSampleInspector() => OpenInspector(edit: false);
    private void MessageDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Browser.HasMessage)
            OpenInspector(edit: false);
    }

    private void ToggleInspectorClick(object sender, RoutedEventArgs e)
    {
        if (Inspector.Visibility == Visibility.Visible) CloseInspectorClick(sender, e);
        else OpenInspector(edit: false);
    }

    private void OpenInspector(bool edit, bool editUsername = false)
    {
        if (!Browser.HasMessage) return;
        Inspector.Visibility = Visibility.Visible;
        CorrectionEditor.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        UsernameEditor.Visibility = editUsername ? Visibility.Visible : Visibility.Collapsed;
        UpdatePaneWidths();
        if (edit) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => CorrectionBox.Focus());
        else if (editUsername) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => UsernameCorrectionBox.Focus());
    }

    private void CloseInspectorClick(object sender, RoutedEventArgs e)
    {
        Inspector.Visibility = Visibility.Collapsed;
        CorrectionEditor.Visibility = Visibility.Collapsed;
        UsernameEditor.Visibility = Visibility.Collapsed;
        UpdatePaneWidths();
    }

    private void ToggleSidebarClick(object sender, RoutedEventArgs e)
    {
        _sidebarRequested = Sidebar.Visibility != Visibility.Visible;
        UpdatePaneWidths(forceSidebar: _sidebarRequested);
    }

    private void AdaptLayout(object sender, SizeChangedEventArgs e) => UpdatePaneWidths();

    private void UpdatePaneWidths(bool forceSidebar = false)
    {
        if (Sidebar is null || Inspector is null) return;
        var width = ActualWidth;
        Sidebar.Width = width < 920 ? 194 : 248;
        Inspector.Width = width < 920 ? 210 : 256;
        var sidebarMinimum = Inspector.Visibility == Visibility.Visible ? 900 : 755;
        bool showSidebar = _sidebarRequested && (width >= sidebarMinimum || forceSidebar);
        Sidebar.Visibility = showSidebar ? Visibility.Visible : Visibility.Collapsed;
        ShowSidebarButton.Visibility = showSidebar ? Visibility.Collapsed : Visibility.Visible;
    }

    private void HandleShortcuts(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel { HasAcceptedConsent: true } ||
            e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control) return;
        ShowPage(0);
        SearchBox.Focus();
        SearchBox.SelectAll();
        e.Handled = true;
    }

    private void SearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        SearchClick(sender, e);
        e.Handled = true;
    }

    private void OnBrowserChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConversationBrowserViewModel.SelectedConversation) &&
            _displayedConversationKey != Browser.SelectedConversation?.Key)
        {
            _displayedConversationKey = Browser.SelectedConversation?.Key;
            _followNewest = true;
        }
        if (e.PropertyName == nameof(ConversationBrowserViewModel.SelectedMessage) && !Browser.HasMessage)
        {
            CorrectionEditor.Visibility = Visibility.Collapsed;
            UsernameEditor.Visibility = Visibility.Collapsed;
        }
    }

    private void OnMessagesScrolled(object sender, System.Windows.Controls.ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 && e.ExtentHeightChange == 0)
            _followNewest = e.VerticalOffset >= e.ExtentHeight - e.ViewportHeight - 12;
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueScrollToLatest();

    private void QueueScrollToLatest()
    {
        if (!_followNewest || _scrollQueued || Navigation.SelectedIndex != 0) return;
        _scrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _scrollQueued = false;
            if (_followNewest && Browser.Messages.LastOrDefault() is { } newest)
                MessageList.ScrollIntoView(newest);
        });
    }

    private async void ApplyRetentionClick(object sender, RoutedEventArgs e)
    {
        var vm = (MainViewModel)DataContext;
        var maxDays = (DateTimeOffset.UtcNow - DateTimeOffset.MinValue).Days;
        if (!int.TryParse(vm.RetentionDraft, out var days) || days < 0 || days > maxDays)
        {
            vm.ShowError("Enter a valid number of days, or 0 to keep all messages.");
            return;
        }
        if (days > 0 && !ConfirmPermanentChange("Set history limit",
            $"Keep messages for {days} days? Older messages will be deleted now and as they reach this limit.")) return;
        await MaintainJournalAsync(() => vm.ApplyRetentionAsync(days));
    }
    private void CopyMessageClick(object sender,RoutedEventArgs e)
    {
        if(Browser.SelectedMessage is not { } selected) return;
        try { System.Windows.Clipboard.SetText(selected.Record.Message); }
        catch(Exception ex) { ShowError(ex); }
    }
    private async void DeleteMessageClick(object sender,RoutedEventArgs e)
    {
        if(Browser.SelectedMessage is not { } selected) return;
        if (!ConfirmPermanentChange("Delete message", $"Delete the selected message from {selected.SenderLabel} at {selected.TimeLabel}?")) return;
        await MaintainJournalAsync(() => Browser.DeleteMessageAsync(selected.Record.Id));
        await _journalViewModel.RefreshAsync();
    }
    private async void DeleteConversationClick(object sender,RoutedEventArgs e)
    {
        if (Browser.SelectedConversation is not { IsChannelOverview: false } selected) return;
        if (!ConfirmPermanentChange("Delete conversation", $"Delete every saved message in {selected.Label}?")) return;
        await MaintainJournalAsync(() => Browser.DeleteConversationAsync(selected));
        await _journalViewModel.RefreshAsync();
    }
    private async void DeleteAllHistoryClick(object sender,RoutedEventArgs e)
    {
        if (!ConfirmPermanentChange("Delete all chat history", "Delete saved chat and conversation favorites? Settings and game session dates will be kept. Exports and backups are separate files.")) return;
        await MaintainJournalAsync(Browser.DeleteAllAsync);
    }

    private async Task MaintainJournalAsync(Func<Task> operation)
    {
        try
        {
            if (_automaticJournal is not null) await _automaticJournal.RunMaintenanceAsync(operation);
            else
            {
                await _journal.StopAsync();
                _journal.IgnoreNextVisibleSnapshot();
                await operation();
            }
            if (_historyWindow is not null) await _journalViewModel.RefreshAsync();
        }
        catch(Exception ex) { ShowError(ex); }
    }
    private bool ConfirmPermanentChange(string title, string question) =>
#if WOODEN_INTERFACE
        new WoodenConfirmation(this, title, question).ShowDialog() == true;
#else
        System.Windows.MessageBox.Show(this, question + "\n\nThis cannot be undone.", title,
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
#endif
    private async void ExportClick(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement { Tag: string format }) return;
        var dialog=new Microsoft.Win32.SaveFileDialog { Title="Export journal messages",Filter=$"{format} files (*.{format.ToLowerInvariant()})|*.{format.ToLowerInvariant()}|All files (*.*)|*.*",FileName="tfm-chat-export."+format.ToLowerInvariant(),OverwritePrompt=false };
        if(dialog.ShowDialog(this)!=true) return;
        try
        {
            if (_automaticJournal is not null)
                await _automaticJournal.RunMaintenanceAsync(() => Browser.ExportSelectedAsync(dialog.FileName, format), protectVisibleChat: false);
            else await Browser.ExportSelectedAsync(dialog.FileName, format);
        }
        catch(Exception ex) { ShowError(ex); }
    }
    private async void BackupClick(object sender,RoutedEventArgs e)
    {
        var password=BackupPassword.Password;
        var dialog=new Microsoft.Win32.SaveFileDialog { Title="Encrypted local database backup",Filter="TFM encrypted backup (*.tfmbackup)|*.tfmbackup",FileName="tfm-chat-journal.tfmbackup",OverwritePrompt=true };
        if(dialog.ShowDialog(this)!=true) return;
        try { await Browser.CreateEncryptedBackupAsync(dialog.FileName,password); BackupPassword.Clear(); }
        catch(Exception ex) { ShowError(ex); }
    }
    private async void DecryptBackupClick(object sender,RoutedEventArgs e)
    {
        var password=BackupPassword.Password;
        var open=new Microsoft.Win32.OpenFileDialog { Title="Select encrypted TFM backup",Filter="TFM encrypted backup (*.tfmbackup)|*.tfmbackup" };
        if(open.ShowDialog(this)!=true) return;
        var save=new Microsoft.Win32.SaveFileDialog { Title="Save decrypted SQLite database to a separate file",Filter="SQLite database (*.db)|*.db",FileName="tfm-chat-restored.db",OverwritePrompt=true };
        if(save.ShowDialog(this)!=true) return;
        try { await Browser.DecryptBackupToFileAsync(open.FileName,save.FileName,password); BackupPassword.Clear(); }
        catch(Exception ex) { ShowError(ex); }
    }
    private void ShowError(Exception exception) => ((MainViewModel)DataContext).ShowError(exception.Message);
    private void OnOcrStateChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(e.PropertyName!=nameof(OcrTestViewModel.RecordingStatus)) return;
        ((MainViewModel)DataContext).UpdateOcrTestStatus(_ocr.IsTestRunning, _ocr.IsTestRunning && _ocr.IsCaptureSuspended);
    }
    private void OnMainStateChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm) return;
        if (e.PropertyName == nameof(MainViewModel.IsPaused) && vm.IsPaused) _ocr.CancelPendingCapture();
        if (e.PropertyName == nameof(MainViewModel.LiveTestWindowTitle)) UpdateLiveTestTitle(vm);
        if (e.PropertyName is nameof(MainViewModel.RecordingStatus) or nameof(MainViewModel.PauseButtonLabel)
            or nameof(MainViewModel.HasAcceptedConsent) or nameof(MainViewModel.PauseActionVisibility)) UpdateTrayStatus();
    }
    private void UpdateLiveTestTitle(MainViewModel vm)
    {
        if (vm.LiveTestWindowTitle is { Length: > 0 } title) Title = title;
    }
    private void UpdateTrayStatus()
    {
        var vm = (MainViewModel)DataContext;
        var label = vm.CompactRecordingStatus;
        var prefix = _privateBeta ? "TFM Chat Logger Beta - " :
            ReviewLabel.Visibility == Visibility.Visible ? "TFM Chat Logger Review - " : "TFM Chat Logger - ";
        var tooltip = prefix + label;
        if (_tray.Text != tooltip) _tray.Text = tooltip;
        _trayStatus.Text = label;
        _trayPause.Text = vm.PauseButtonLabel;
        _trayPause.Enabled = vm.CanPause;
        _trayPause.Visible = vm.PauseActionVisibility == Visibility.Visible;
        var icon = vm.IsCaptureActive ? _activeIcon : vm.IsPaused ? _pausedIcon : _appIcon;
        if (_tray.Icon != icon) _tray.Icon = icon;
    }
    internal void MarkAsPrivateBeta()
    {
        _privateBeta = true;
        Title = PrivateBetaProfile.WindowTitle;
        UpdateTrayStatus();
    }
    private static Icon LoadTrayIcon(string name)
    {
        var resource = System.Windows.Application.GetResourceStream(new Uri($"/TFMChatLogger.App;component/Assets/{name}.ico", UriKind.Relative));
        using var stream = resource!.Stream;
        using var icon = new Icon(stream, 16, 16);
        return (Icon)icon.Clone();
    }
    public void ShowFromExternal(){Browser.Refresh();ShowInTaskbar=true;Show();WindowState=WindowState.Normal;Activate();}
    private void ShowFromTray(){ShowFromExternal();}
    internal ShutdownDiagnostics? LifecycleDiagnostics { private get; set; }

    public async void RequestExit(int exitCode = 0)
    {
        if (_exitRequested) return;
        _exitRequested = true;
        LifecycleDiagnostics?.Record("exit-requested", exitCode: exitCode);
        var stage = "automatic-recorder";
        try
        {
            if (_automaticJournal is not null) await _automaticJournal.StopAsync();
            stage = "ocr-test";
            await _ocr.StopAsync();
            stage = "journal-recorder";
            await _journal.StopAsync();
        }
        catch (Exception ex)
        {
            LifecycleDiagnostics?.Record("exit-drain-failed", stage, failure: ex);
            System.Diagnostics.Trace.TraceError(ex.ToString());
            exitCode = 1;
        }
        System.Windows.Application.Current.Shutdown(exitCode);
    }
    protected override void OnClosed(EventArgs e)
    {
        _ocr.PropertyChanged -= OnOcrStateChanged;
        ((MainViewModel)DataContext).PropertyChanged -= OnMainStateChanged;
        Browser.PropertyChanged -= OnBrowserChanged;
        Browser.Messages.CollectionChanged -= OnMessagesChanged;
        _tray.Visible = false;
        _tray.Dispose();
        _appIcon.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
        base.OnClosed(e);
    }
}
