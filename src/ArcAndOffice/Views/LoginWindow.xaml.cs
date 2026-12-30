using ArcAndOffice.ViewModels;
using Wpf.Ui.Controls;

namespace ArcAndOffice.Views;

/// <summary>Sign-in / first-run setup window. View wiring only; the logic is in <see cref="LoginViewModel"/>.</summary>
public partial class LoginWindow : FluentWindow
{
    public LoginWindow(LoginViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        viewModel.Completed += ok => DialogResult = ok;
    }
}
