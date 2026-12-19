using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Oscforge.Desktop.Views;

public sealed partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {AppVersion}";
    }

    public static string AppVersion
    {
        get
        {
            var version = typeof(AboutWindow).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
            // Drop the "+<commit>" source revision suffix that the SDK appends.
            var plus = version.IndexOf('+');
            return plus < 0 ? version : version[..plus];
        }
    }

    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();
}
