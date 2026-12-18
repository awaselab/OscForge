using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Oscforge.Usb;

namespace Oscforge.Desktop;

public sealed class RelayRuleRow(RelayRule rule) : INotifyPropertyChanged
{
    public RelayRule Rule { get; } = rule;
    public string? InputError { get; set; }
    public string? Error { get; private set; }
    public bool HasError => Error is not null;

    public string Summary
    {
        get
        {
            var address = Rule.Address.Length == 0 ? "(no address)" : Rule.Address;
            if (Rule.Drop)
                return $"{address} · drop";
            var parts = new List<string>();
            if (Rule.OutputAddress.Length != 0) parts.Add($"→ {Rule.OutputAddress}");
            if (Rule.Scale) parts.Add(FormattableString.Invariant(
                $"{Rule.InMin}..{Rule.InMax} → {Rule.OutMin}..{Rule.OutMax}"));
            if (Rule.OutputType != RelayOutputType.Keep) parts.Add(Rule.OutputType.ToString().ToLowerInvariant());
            if (Rule.Invert) parts.Add("invert");
            return parts.Count == 0 ? $"{address} · unchanged" : $"{address} · {string.Join(" · ", parts)}";
        }
    }

    public void Refresh(IEnumerable<RelayRule> all)
    {
        Error = InputError ?? RelayRuleSet.Validate(Rule, all);
        PropertyChanged?.Invoke(this, new(nameof(Summary)));
        PropertyChanged?.Invoke(this, new(nameof(Error)));
        PropertyChanged?.Invoke(this, new(nameof(HasError)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed partial class MainWindow
{
    private static readonly string RelayRulesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OscForge", "relay-rules.json");

    private readonly ObservableCollection<RelayRuleRow> relayRuleRows = [];
    private RelayRuleSet savedRelayRules = RelayRuleSet.Empty;
    private bool loadingRuleEditor;
    private bool relayRulesDirty;

    private void InitializeRelayRules()
    {
        RelayRuleList.ItemsSource = relayRuleRows;
        try
        {
            if (File.Exists(RelayRulesPath))
            {
                var rules = RelayRuleSet.Deserialize(File.ReadAllText(RelayRulesPath));
                savedRelayRules = RelayRuleSet.Create(rules);
            }
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            Status.Text = $"Relay rules were not loaded ({RelayRulesPath}): {ex.Message}";
        }
        ShowSavedRelayRules();
    }

    private void ShowSavedRelayRules()
    {
        relayRuleRows.Clear();
        foreach (var rule in savedRelayRules.Rules)
            relayRuleRows.Add(new(rule));
        relayRulesDirty = false;
        RefreshRelayRules();
        RelayRuleList.SelectedIndex = relayRuleRows.Count == 0 ? -1 : 0;
        LoadRuleEditor();
    }

    private RelayRuleRow? CurrentRule => RelayRuleList.SelectedItem as RelayRuleRow;

    private void AddRelayRule(object? sender, RoutedEventArgs e)
    {
        var address = (MonitorValues.SelectedItem as MonitorRow)?.Address ?? "/";
        if (address != "/" && relayRuleRows.FirstOrDefault(row => row.Rule.Address == address) is { } existing)
        {
            RelayRuleList.SelectedItem = existing;
            return;
        }
        var row = new RelayRuleRow(new RelayRule { Address = address });
        relayRuleRows.Add(row);
        MarkRelayRulesChanged();
        RelayRuleList.SelectedItem = row;
        RuleAddress.Focus();
    }

    private void RemoveRelayRule(object? sender, RoutedEventArgs e)
    {
        if (CurrentRule is not { } row)
            return;
        var index = relayRuleRows.IndexOf(row);
        relayRuleRows.RemoveAt(index);
        MarkRelayRulesChanged();
        RelayRuleList.SelectedIndex = Math.Min(index, relayRuleRows.Count - 1);
    }

    private void SaveRelayRules(object? sender, RoutedEventArgs e)
    {
        // Unparsed text exists only in the editor; other rows keep their last valid numbers.
        foreach (var other in relayRuleRows.Where(row => row != CurrentRule))
            other.InputError = null;
        RefreshRelayRules();
        if (relayRuleRows.FirstOrDefault(row => row.HasError) is { } invalid)
        {
            RelayRuleList.SelectedItem = invalid;
            Status.Text = $"Fix the relay rule for {invalid.Rule.Address}: {invalid.Error}";
            return;
        }
        try
        {
            var rules = relayRuleRows.Select(row => row.Rule).ToList();
            var json = RelayRuleSet.Serialize(rules);
            Directory.CreateDirectory(Path.GetDirectoryName(RelayRulesPath)!);
            var temporary = RelayRulesPath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, RelayRulesPath, overwrite: true);
            savedRelayRules = RelayRuleSet.Create(rules);
            if (relay is { } active)
                active.Rules = savedRelayRules;
            relayRulesDirty = false;
            UpdateRelayRuleActions();
            Status.Text = relay is null
                ? $"Saved {savedRelayRules.Count} relay rule(s)."
                : $"Saved {savedRelayRules.Count} relay rule(s). PC relay is using them now.";
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            Status.Text = $"Relay rules were not saved: {ex.Message}";
        }
    }

    private void RevertRelayRules(object? sender, RoutedEventArgs e)
    {
        ShowSavedRelayRules();
        Status.Text = "Relay rule edits discarded.";
    }

    private void SelectRelayRule(object? sender, SelectionChangedEventArgs e) => LoadRuleEditor();

    private void LoadRuleEditor()
    {
        // Unparsed text lives only in the editor; reloading it discards that text and its error.
        if (relayRuleRows.Any(row => row.InputError is not null))
        {
            foreach (var row in relayRuleRows)
                row.InputError = null;
            RefreshRelayRules();
        }
        loadingRuleEditor = true;
        try
        {
            var rule = CurrentRule?.Rule ?? new RelayRule();
            RuleEditor.IsEnabled = CurrentRule is not null;
            RuleAddress.Text = rule.Address;
            RuleOutputAddress.Text = rule.OutputAddress;
            RuleDrop.IsChecked = rule.Drop;
            RuleScale.IsChecked = rule.Scale;
            RuleInMin.Text = Number(rule.InMin);
            RuleInMax.Text = Number(rule.InMax);
            RuleOutMin.Text = Number(rule.OutMin);
            RuleOutMax.Text = Number(rule.OutMax);
            RuleOutputType.SelectedIndex = (int)rule.OutputType;
            RuleInvert.IsChecked = rule.Invert;
        }
        finally { loadingRuleEditor = false; }
        UpdateRuleEditorState();
        UpdateRelayRuleActions();
    }

    private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private void RuleChanged(object? sender, RoutedEventArgs e) => ReadRuleEditor();

    private void RuleTextChanged(object? sender, TextChangedEventArgs e) => ReadRuleEditor();

    private void ReadRuleEditor()
    {
        if (loadingRuleEditor || CurrentRule is not { } row)
            return;
        var rule = row.Rule;
        var before = (rule.Clone(), row.InputError);
        rule.Address = RuleAddress.Text?.Trim() ?? "";
        rule.OutputAddress = RuleOutputAddress.Text?.Trim() ?? "";
        rule.Drop = RuleDrop.IsChecked == true;
        rule.Scale = RuleScale.IsChecked == true;
        rule.OutputType = (RelayOutputType)Math.Max(0, RuleOutputType.SelectedIndex);
        rule.Invert = RuleInvert.IsChecked == true;
        row.InputError = null;
        if (rule.Scale)
        {
            if (TryNumber(RuleInMin, out var inMin) && TryNumber(RuleInMax, out var inMax) &&
                TryNumber(RuleOutMin, out var outMin) && TryNumber(RuleOutMax, out var outMax))
                (rule.InMin, rule.InMax, rule.OutMin, rule.OutMax) = (inMin, inMax, outMin, outMax);
            else
                row.InputError = "Scale limits must be numbers such as 0, 4095, or -1.5.";
        }
        // Avalonia raises TextChanged after LoadRuleEditor returns, so a reload also arrives here unchanged.
        if (!SameRule(before.Item1, rule) || before.InputError != row.InputError)
            MarkRelayRulesChanged();
        UpdateRuleEditorState();
    }

    private static bool SameRule(RelayRule a, RelayRule b) =>
        a.Address == b.Address && a.OutputAddress == b.OutputAddress && a.Drop == b.Drop && a.Scale == b.Scale &&
        a.InMin.Equals(b.InMin) && a.InMax.Equals(b.InMax) && a.OutMin.Equals(b.OutMin) && a.OutMax.Equals(b.OutMax) &&
        a.OutputType == b.OutputType && a.Invert == b.Invert;

    private static bool TryNumber(TextBox field, out float value) =>
        float.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    private void UpdateRuleEditorState()
    {
        var rule = CurrentRule?.Rule;
        var sends = rule is { Drop: false };
        RuleOutputAddress.IsEnabled = RuleScale.IsEnabled = RuleOutputType.IsEnabled = sends;
        RuleInMin.IsEnabled = RuleInMax.IsEnabled = RuleOutMin.IsEnabled = RuleOutMax.IsEnabled = sends && rule!.Scale;
        RuleInvert.IsEnabled = sends && rule!.OutputType is RelayOutputType.Keep or RelayOutputType.Bool;
        RuleError.Text = CurrentRule?.Error;
        RuleError.IsVisible = CurrentRule?.HasError == true;
    }

    private void MarkRelayRulesChanged()
    {
        relayRulesDirty = true;
        RefreshRelayRules();
        UpdateRelayRuleActions();
    }

    private void RefreshRelayRules()
    {
        var rules = relayRuleRows.Select(row => row.Rule).ToArray();
        foreach (var row in relayRuleRows)
            row.Refresh(rules);
    }

    private void UpdateRelayRuleActions()
    {
        RemoveRuleButton.IsEnabled = CurrentRule is not null;
        SaveRulesButton.IsEnabled = RevertRulesButton.IsEnabled = relayRulesDirty;
    }
}
