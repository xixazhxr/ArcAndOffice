using ArcAndOffice.ViewModels;
using Wpf.Ui.Controls;

namespace ArcAndOffice.Views;

/// <summary>
/// Change-password window. View wiring only; the logic is in <see cref="ChangePasswordViewModel"/>.
/// Closing it without changing the password counts as cancelling, and the sign-in flow then refuses to go on
/// when the change was required.
/// </summary>
public partial class ChangePasswordWindow : FluentWindow
{
    public ChangePasswordWindow(ChangePasswordViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        viewModel.Completed += ok => DialogResult = ok;
    }
}
