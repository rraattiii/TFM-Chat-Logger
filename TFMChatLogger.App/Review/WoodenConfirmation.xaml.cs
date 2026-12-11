#if WOODEN_INTERFACE
using System.Windows;

namespace TFMChatLogger.App;

internal partial class WoodenConfirmation : Window
{
    internal WoodenConfirmation(Window owner, string title, string question)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        Title = title;
        Question.Text = question;
    }

    private void ConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
#endif
