using Avalonia.Controls;
using Oscforge.Desktop.ViewModels;

namespace Oscforge.Desktop.Views;

public sealed partial class RelayRulesView : UserControl
{
    private RelayRulesViewModel? viewModel;

    public RelayRulesView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (viewModel is not null)
            viewModel.RuleAdded -= FocusAddress;
        viewModel = DataContext as RelayRulesViewModel;
        if (viewModel is not null)
            viewModel.RuleAdded += FocusAddress;
    }

    private void FocusAddress(object? sender, EventArgs e) => RuleAddress.Focus();
}
