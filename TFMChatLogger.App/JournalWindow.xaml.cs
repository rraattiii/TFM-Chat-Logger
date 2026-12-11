using System.Windows;

namespace TFMChatLogger.App;

public partial class JournalWindow : Window
{
    private readonly JournalViewModel _viewModel;
    public JournalWindow(JournalViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _ = _viewModel.RefreshAsync();
    }

    private async void AssociateClick(object sender,RoutedEventArgs e) => await _viewModel.AssociateAsync();
}
