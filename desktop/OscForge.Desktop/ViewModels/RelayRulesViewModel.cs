using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oscforge.Desktop.Services;
using Oscforge.Usb;

namespace Oscforge.Desktop.ViewModels;

public sealed partial class RelayRuleRow(RelayRule rule) : ObservableObject
{
    public RelayRule Rule { get; } = rule;
    public string? InputError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    public string Headline => Rule.Address.Length == 0 ? "(no address)" : Rule.Address;

    public string Detail
    {
        get
        {
            if (Rule.Drop)
                return "drop";
            var parts = new List<string>();
            if (Rule.OutputAddress.Length != 0) parts.Add($"→ {Rule.OutputAddress}");
            if (Rule.Scale) parts.Add(FormattableString.Invariant(
                $"{Rule.InMin}..{Rule.InMax} → {Rule.OutMin}..{Rule.OutMax}"));
            if (Rule.OutputType != RelayOutputType.Keep) parts.Add(Rule.OutputType.ToString().ToLowerInvariant());
            if (Rule.Invert) parts.Add("invert");
            return parts.Count == 0 ? "unchanged" : string.Join(" · ", parts);
        }
    }

    public void Refresh(IEnumerable<RelayRule> all)
    {
        Error = InputError ?? RelayRuleSet.Validate(Rule, all);
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(Detail));
    }
}

public sealed partial class RelayRulesViewModel : ObservableObject
{
    private static readonly string RulesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OscForge", "relay-rules.json");

    private readonly DeviceContext device;
    private readonly Func<string?> selectedMonitorAddress;
    private bool loadingEditor;

    public RelayRulesViewModel(DeviceContext device, Func<string?> selectedMonitorAddress)
    {
        this.device = device;
        this.selectedMonitorAddress = selectedMonitorAddress;
        SavedRules = RelayRuleSet.Empty;
        OutputTypeIndex = 0;
    }

    public ObservableCollection<RelayRuleRow> Rows { get; } = [];
    public RelayRuleSet SavedRules { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove), nameof(IsEditorEnabled))]
    public partial RelayRuleRow? SelectedRule { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveOrRevert))]
    public partial bool IsDirty { get; private set; }

    [ObservableProperty] public partial string? Address { get; set; }
    [ObservableProperty] public partial string? OutputAddress { get; set; }
    [ObservableProperty] public partial bool Drop { get; set; }
    [ObservableProperty] public partial bool Scale { get; set; }
    [ObservableProperty] public partial string? InMin { get; set; }
    [ObservableProperty] public partial string? InMax { get; set; }
    [ObservableProperty] public partial string? OutMin { get; set; }
    [ObservableProperty] public partial string? OutMax { get; set; }
    [ObservableProperty] public partial int OutputTypeIndex { get; set; }
    [ObservableProperty] public partial bool Invert { get; set; }

    [ObservableProperty] public partial bool CanEditOutput { get; private set; }
    [ObservableProperty] public partial bool CanEditRange { get; private set; }
    [ObservableProperty] public partial bool CanEditInvert { get; private set; }
    [ObservableProperty] public partial string? RuleError { get; private set; }
    [ObservableProperty] public partial bool ShowRuleError { get; private set; }

    public bool IsEditorEnabled => SelectedRule is not null;
    public bool CanRemove => SelectedRule is not null;
    public bool CanSaveOrRevert => IsDirty;

    /// <summary>Raised after a rule is added so the view can focus the address field.</summary>
    public event EventHandler? RuleAdded;

    public void LoadSaved()
    {
        try
        {
            if (File.Exists(RulesPath))
                SavedRules = RelayRuleSet.Create(RelayRuleSet.Deserialize(File.ReadAllText(RulesPath)));
        }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            device.Status = $"Relay rules were not loaded ({RulesPath}): {ex.Message}";
        }
        ShowSavedRules();
    }

    private void ShowSavedRules()
    {
        Rows.Clear();
        foreach (var rule in SavedRules.Rules)
            Rows.Add(new(rule));
        IsDirty = false;
        RefreshRules();
        SelectedRule = Rows.FirstOrDefault();
        LoadEditor();
    }

    partial void OnSelectedRuleChanged(RelayRuleRow? value) => LoadEditor();

    [RelayCommand]
    private void AddRule()
    {
        var address = selectedMonitorAddress() ?? "/";
        if (address != "/" && Rows.FirstOrDefault(row => row.Rule.Address == address) is { } existing)
        {
            SelectedRule = existing;
            return;
        }
        var row = new RelayRuleRow(new RelayRule { Address = address });
        Rows.Add(row);
        MarkChanged();
        SelectedRule = row;
        RuleAdded?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void RemoveRule()
    {
        if (SelectedRule is not { } row)
            return;
        var index = Rows.IndexOf(row);
        Rows.RemoveAt(index);
        MarkChanged();
        SelectedRule = Rows.Count == 0 ? null : Rows[Math.Min(index, Rows.Count - 1)];
    }

    [RelayCommand]
    private void SaveRules()
    {
        // Unparsed text exists only in the editor; other rows keep their last valid numbers.
        foreach (var other in Rows.Where(row => row != SelectedRule))
            other.InputError = null;
        RefreshRules();
        if (Rows.FirstOrDefault(row => row.HasError) is { } invalid)
        {
            SelectedRule = invalid;
            device.Status = $"Fix the relay rule for {invalid.Rule.Address}: {invalid.Error}";
            return;
        }
        try
        {
            var rules = Rows.Select(row => row.Rule).ToList();
            var json = RelayRuleSet.Serialize(rules);
            Directory.CreateDirectory(Path.GetDirectoryName(RulesPath)!);
            var temporary = RulesPath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, RulesPath, overwrite: true);
            SavedRules = RelayRuleSet.Create(rules);
            if (device.Relay is { } active)
                active.Rules = SavedRules;
            IsDirty = false;
            device.Status = device.Relay is null
                ? $"Saved {SavedRules.Count} relay rule(s)."
                : $"Saved {SavedRules.Count} relay rule(s). PC relay is using them now.";
        }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            device.Status = $"Relay rules were not saved: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RevertRules()
    {
        ShowSavedRules();
        device.Status = "Relay rule edits discarded.";
    }

    private void LoadEditor()
    {
        // Unparsed text lives only in the editor; reloading it discards that text and its error.
        if (Rows.Any(row => row.InputError is not null))
        {
            foreach (var row in Rows)
                row.InputError = null;
            RefreshRules();
        }
        loadingEditor = true;
        try
        {
            var rule = SelectedRule?.Rule ?? new RelayRule();
            Address = rule.Address;
            OutputAddress = rule.OutputAddress;
            Drop = rule.Drop;
            Scale = rule.Scale;
            InMin = Number(rule.InMin);
            InMax = Number(rule.InMax);
            OutMin = Number(rule.OutMin);
            OutMax = Number(rule.OutMax);
            OutputTypeIndex = (int)rule.OutputType;
            Invert = rule.Invert;
        }
        finally { loadingEditor = false; }
        UpdateEditorState();
    }

    private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    partial void OnAddressChanged(string? value) => ReadEditor();
    partial void OnOutputAddressChanged(string? value) => ReadEditor();
    partial void OnDropChanged(bool value) => ReadEditor();
    partial void OnScaleChanged(bool value) => ReadEditor();
    partial void OnInMinChanged(string? value) => ReadEditor();
    partial void OnInMaxChanged(string? value) => ReadEditor();
    partial void OnOutMinChanged(string? value) => ReadEditor();
    partial void OnOutMaxChanged(string? value) => ReadEditor();
    partial void OnOutputTypeIndexChanged(int value) => ReadEditor();
    partial void OnInvertChanged(bool value) => ReadEditor();

    private void ReadEditor()
    {
        if (loadingEditor || SelectedRule is not { } row)
            return;
        var rule = row.Rule;
        var before = (rule.Clone(), row.InputError);
        rule.Address = Address?.Trim() ?? "";
        rule.OutputAddress = OutputAddress?.Trim() ?? "";
        rule.Drop = Drop;
        rule.Scale = Scale;
        rule.OutputType = (RelayOutputType)Math.Max(0, OutputTypeIndex);
        rule.Invert = Invert;
        row.InputError = null;
        if (rule.Scale)
        {
            if (TryNumber(InMin, out var inMin) && TryNumber(InMax, out var inMax) &&
                TryNumber(OutMin, out var outMin) && TryNumber(OutMax, out var outMax))
                (rule.InMin, rule.InMax, rule.OutMin, rule.OutMax) = (inMin, inMax, outMin, outMax);
            else
                row.InputError = "Scale limits must be numbers such as 0, 4095, or -1.5.";
        }
        if (!SameRule(before.Item1, rule) || before.InputError != row.InputError)
            MarkChanged();
        UpdateEditorState();
    }

    private static bool SameRule(RelayRule a, RelayRule b) =>
        a.Address == b.Address && a.OutputAddress == b.OutputAddress && a.Drop == b.Drop && a.Scale == b.Scale &&
        a.InMin.Equals(b.InMin) && a.InMax.Equals(b.InMax) && a.OutMin.Equals(b.OutMin) && a.OutMax.Equals(b.OutMax) &&
        a.OutputType == b.OutputType && a.Invert == b.Invert;

    private static bool TryNumber(string? text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    private void UpdateEditorState()
    {
        var rule = SelectedRule?.Rule;
        var sends = rule is { Drop: false };
        CanEditOutput = sends;
        CanEditRange = sends && rule!.Scale;
        CanEditInvert = sends && rule!.OutputType is RelayOutputType.Keep or RelayOutputType.Bool;
        RuleError = SelectedRule?.Error;
        ShowRuleError = SelectedRule?.HasError == true;
    }

    private void MarkChanged()
    {
        IsDirty = true;
        RefreshRules();
    }

    private void RefreshRules()
    {
        var rules = Rows.Select(row => row.Rule).ToArray();
        foreach (var row in Rows)
            row.Refresh(rules);
    }
}
