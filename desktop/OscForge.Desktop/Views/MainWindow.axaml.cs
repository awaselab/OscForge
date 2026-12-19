using Avalonia.Controls;
using Oscforge.Desktop.Services;
using Oscforge.Desktop.ViewModels;

namespace Oscforge.Desktop.Views;

public sealed partial class MainWindow : Window
{
    private readonly MainWindowViewModel viewModel;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = viewModel = new MainWindowViewModel(new ProfileFiles(this));
        viewModel.Device.CloseRequested += (_, _) => Close();
        Closing += OnClosing;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (viewModel.Device.CanCloseNow)
        {
            viewModel.Dispose();
            return;
        }
        // Disconnect first so the device leaves monitor or relay mode before the app exits.
        e.Cancel = true;
        await viewModel.Device.BeginCloseAsync();
    }
}
