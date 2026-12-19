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

    private AboutWindow? about;

    public void ShowAbout()
    {
        if (about is not null)
        {
            about.Activate();
            return;
        }
        about = new AboutWindow();
        about.Closed += (_, _) => about = null;
        about.Show(this);
    }

    private void OpenAbout(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ShowAbout();

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (viewModel.Firmware.IsRunning)
        {
            e.Cancel = true;
            return;
        }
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
