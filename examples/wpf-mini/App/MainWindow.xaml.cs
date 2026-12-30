using System.Windows;
using WpfMini.Core;

namespace WpfMini;

public partial class MainWindow : Window
{
    private readonly CounterViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
    }

    private void OnIncrement(object sender, RoutedEventArgs e) => _viewModel.Increment();
}
