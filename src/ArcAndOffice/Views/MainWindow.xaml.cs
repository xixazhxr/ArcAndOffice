using System.ComponentModel;
using System.Windows.Data;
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

        // The sidebar lists pages under headings (Sales, Directory, ...); the view model only knows each page's Group.
        CollectionViewSource.GetDefaultView(viewModel.MenuItems).GroupDescriptions.Add(new PropertyGroupDescription("Group"));

        // When the guide opens, put the cursor on its Next button so Enter carries on and Esc skips.
        GuideOverlay.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) Dispatcher.BeginInvoke(() => GuideNext.Focus());
        };

        // When the lock screen appears, put the cursor in its password box.
        UnlockBox.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) Dispatcher.BeginInvoke(() => UnlockBox.Focus());
        };
    }
}
