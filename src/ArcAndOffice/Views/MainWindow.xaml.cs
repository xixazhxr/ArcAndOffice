using ArcAndOffice.ViewModels;
using Wpf.Ui.Controls;

namespace ArcAndOffice.Views;

/// <summary>Shell window. View wiring only: the view model is injected and set as DataContext.</summary>
public partial class MainWindow : FluentWindow
{
    public MainWindow(MainViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();

        // When the lock screen appears, put the cursor in its password box.
        UnlockBox.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) Dispatcher.BeginInvoke(() => UnlockBox.Focus());
        };
    }
}
