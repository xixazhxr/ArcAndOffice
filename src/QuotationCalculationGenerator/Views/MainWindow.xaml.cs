using QuotationCalculationGenerator.ViewModels;
using Wpf.Ui.Controls;

namespace QuotationCalculationGenerator.Views;

/// <summary>Shell window. View wiring only: the view model is injected and set as DataContext.</summary>
public partial class MainWindow : FluentWindow
{
    public MainWindow(MainViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }
}
