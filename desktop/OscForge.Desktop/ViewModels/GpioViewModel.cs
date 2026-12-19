using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oscforge.Desktop.Services;
using Oscforge.Usb;

namespace Oscforge.Desktop.ViewModels;

public sealed partial class GpioViewModel : ObservableObject
{
    private const string NoBoardPinHeading = "Read device information to see supported pins.";

    private readonly DeviceContext device;
    private readonly NetworkViewModel network;
    private readonly IProfileFiles files;
    private readonly List<IoBinding> bindings = [];
    private bool loadingEditor;
    private bool updatingPins;
    private bool ioLoaded;
    private string? editorInputError;

    public GpioViewModel(DeviceContext device, NetworkViewModel network, IProfileFiles files)
    {
        this.device = device;
        this.network = network;
        this.files = files;
        PinHeading = NoBoardPinHeading;
        BindingCount = "";
        SelectedIndex = -1;
        device.PropertyChanged += OnDevicePropertyChanged;
        device.Released += (_, _) => OnReleased();
        network.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NetworkViewModel.IsDeviceConfigLoaded))
                UpdateBindingActions();
        };
        ClearEditor();
    }

    public ObservableCollection<GpioBindingRow> Rows { get; } = [];

    [ObservableProperty] public partial int SelectedIndex { get; set; }
    [ObservableProperty] public partial string BindingCount { get; private set; }
    [ObservableProperty] public partial string PinHeading { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<BoardPinRow>? BoardPins { get; private set; }

    [ObservableProperty] public partial bool IsEditorEnabled { get; private set; }
    [ObservableProperty] public partial int ModeIndex { get; set; }
    [ObservableProperty] public partial IReadOnlyList<PinChoice>? PinChoices { get; private set; }
    [ObservableProperty] public partial PinChoice? SelectedPin { get; set; }
    [ObservableProperty] public partial IReadOnlyList<PinChoice>? PinBChoices { get; private set; }
    [ObservableProperty] public partial PinChoice? SelectedPinB { get; set; }
    [ObservableProperty] public partial int PullIndex { get; set; }
    [ObservableProperty] public partial int ValueTypeIndex { get; set; }
    [ObservableProperty] public partial bool Inverted { get; set; }
    [ObservableProperty] public partial string? DebounceText { get; set; }
    [ObservableProperty] public partial string? IntervalText { get; set; }
    [ObservableProperty] public partial bool ScaleEnabled { get; set; }
    [ObservableProperty] public partial string? AnalogMinText { get; set; }
    [ObservableProperty] public partial string? AnalogMaxText { get; set; }
    [ObservableProperty] public partial string? EncoderMinText { get; set; }
    [ObservableProperty] public partial string? EncoderMaxText { get; set; }
    [ObservableProperty] public partial int StepsIndex { get; set; }
    [ObservableProperty] public partial string? OscPath { get; set; }
    [ObservableProperty] public partial string? Description { get; set; }

    [ObservableProperty] public partial string? BindingError { get; private set; }
    [ObservableProperty] public partial bool ShowBindingError { get; private set; }
    [ObservableProperty] public partial bool ShowStrappingWarning { get; private set; }

    [ObservableProperty] public partial bool ShowPull { get; private set; }
    [ObservableProperty] public partial bool ShowValueType { get; private set; }
    [ObservableProperty] public partial bool ShowDebounce { get; private set; }
    [ObservableProperty] public partial bool ShowInterval { get; private set; }
    [ObservableProperty] public partial bool ShowScale { get; private set; }
    [ObservableProperty] public partial bool ShowAnalogRange { get; private set; }
    [ObservableProperty] public partial bool ShowPinB { get; private set; }
    [ObservableProperty] public partial bool ShowEncoderRange { get; private set; }
    [ObservableProperty] public partial bool ShowSteps { get; private set; }
    [ObservableProperty] public partial bool ShowInverted { get; private set; }

    private BoardInfoResponse? Board => device.Board;
    private bool HasRoom => Board is { } board && bindings.Count < board.MaxBindings;

    public bool CanAdd => ioLoaded && HasRoom;
    public bool CanDuplicate => ioLoaded && CurrentIndex is not null && bindings.Count < (Board?.MaxBindings ?? 0);
    public bool CanRemove => ioLoaded && CurrentIndex is not null;
    public bool CanSave => ioLoaded && device.IsConnected && Board is not null;
    public bool CanExport => ioLoaded && network.IsDeviceConfigLoaded && device.IsConnected && Board is not null;
    public bool CanImportReplace => device.IsConnected && Board is not null;
    public bool CanImportAppend => ioLoaded && device.IsConnected && Board is not null;

    private int? CurrentIndex => SelectedIndex is >= 0 and var index && index < bindings.Count ? index : null;

    /// <summary>Shows the latest monitored value on each binding whose OSC path matches.</summary>
    public void ShowLiveValues(IReadOnlyDictionary<string, MonitorRow> latest)
    {
        foreach (var row in Rows)
        {
            if (latest.TryGetValue(row.Binding.OscPath, out var value))
                row.CurrentValue = value.Value;
        }
    }

    public void ClearLiveValues()
    {
        foreach (var row in Rows)
            row.CurrentValue = "—";
    }

    private void OnDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceContext.Board))
            ShowBoard(device.Board);
        if (e.PropertyName is nameof(DeviceContext.Board) or nameof(DeviceContext.Session) or nameof(DeviceContext.IsBusy))
            UpdateBindingActions();
    }

    private void ShowBoard(BoardInfoResponse? board)
    {
        if (board is null)
        {
            BoardPins = null;
            PinHeading = NoBoardPinHeading;
            return;
        }
        PinHeading = $"Board pins · up to {board.MaxBindings} bindings";
        BoardPins = board.Pins.Select(pin => new BoardPinRow(
            $"GPIO {pin.Gpio}", pin.Label, string.Join(", ", PinCapabilities(pin)), pin.Strapping)).ToArray();
        RefreshPinChoices();
    }

    private static IEnumerable<string> PinCapabilities(PinInfo pin)
    {
        if (pin.CanInput) yield return "input";
        if (pin.CanOutput) yield return "output";
        if (pin.CanAnalogInput) yield return "analog";
        if (pin.HasPull) yield return "pull";
        if (pin.Strapping) yield return "strapping";
    }

    private void OnReleased()
    {
        bindings.Clear();
        Rows.Clear();
        Select(-1);
        ioLoaded = false;
        UpdateBindingActions();
    }

    [RelayCommand]
    private Task Read() => device.RunAsync(async () =>
    {
        var response = await device.Connected().GetIoAsync();
        InputRules.EnsureOk(response.Ok, response.Message);
        var config = response.Config ?? throw new InvalidDataException("GPIO configuration is missing.");
        ReplaceRows(config.Bindings.Select(binding => binding.Clone()));
        ioLoaded = true;
        RefreshAllBindingValidation();
        SelectFirstOrClear();
        UpdateBindingActions();
        device.Status = $"GPIO bindings read ({bindings.Count}).";
    });

    [RelayCommand]
    private Task Save() => device.RunAsync(async () =>
    {
        var config = BuildIoConfig();
        var response = await device.Connected().SaveIoAsync(config);
        InputRules.EnsureSaved(response.Ok, response.Message);
        device.Status = $"GPIO settings saved (schema {config.SchemaVersion}).";
    });

    [RelayCommand]
    private Task ExportProfile() => device.RunAsync(async () =>
    {
        var info = Board ?? throw new InvalidDataException("Connect to a board before exporting a profile.");
        if (!network.IsDeviceConfigLoaded || !ioLoaded)
            throw new InvalidDataException("Read or import device settings and read GPIO settings before exporting a profile.");
        var config = network.ReadDeviceEditor();
        var io = BuildIoConfig();
        if (await files.SaveAsync(() => DeviceProfileCodec.Serialize(info, config, io)))
            device.Status = "Profile exported. Wi-Fi SSID and password are not included.";
    });

    [RelayCommand]
    private Task ImportProfileReplace() => ImportProfileAsync(appendBindings: false);

    [RelayCommand]
    private Task ImportProfileAppend() => ImportProfileAsync(appendBindings: true);

    private Task ImportProfileAsync(bool appendBindings) => device.RunAsync(async () =>
    {
        var info = Board ?? throw new InvalidDataException("Connect to a board before importing a profile.");
        if (appendBindings && !ioLoaded)
            throw new InvalidDataException("Read the current GPIO settings before adding imported bindings.");
        var json = await files.OpenAsync(appendBindings ? "Import GPIO bindings" : "Import OscForge profile");
        if (json is null)
            return;
        var profile = DeviceProfileCodec.Deserialize(json);

        if (!appendBindings)
            network.ApplyDeviceConfig(profile.Device);

        StoreEditor();
        var existingBindings = appendBindings
            ? bindings.Select(binding => binding.Clone()).ToArray()
            : Array.Empty<IoBinding>();
        ReplaceRows(existingBindings.Concat(profile.Io.Bindings.Select(binding => binding.Clone())));
        ioLoaded = true;
        SelectFirstOrClear();
        RefreshAllBindingValidation();
        UpdateBindingActions();
        var boardNote = string.Equals(profile.SourceBoard.Name, info.Board, StringComparison.Ordinal)
            ? ""
            : $" Source board was {profile.SourceBoard.Name}; validating for {info.Board}.";
        var capacityNote = bindings.Count > info.MaxBindings
            ? $" The current board supports at most {info.MaxBindings} bindings; remove extras before saving."
            : "";
        device.Status = appendBindings
            ? $"Imported GPIO bindings added to the editor. Review validation and save to apply.{boardNote}{capacityNote}"
            : $"Profile loaded into the editor; nothing was saved to the device. Wi-Fi credentials were left unchanged.{boardNote}{capacityNote}";
    });

    [RelayCommand]
    private void AddBinding()
    {
        if (Board is not { } board || bindings.Count >= board.MaxBindings)
            return;
        var binding = new IoBinding
        {
            Mode = IoMode.DigitalInput,
            Pull = IoPull.Up,
            ValueType = IoValueType.IoValueBool,
            DebounceMs = 20,
            OscPath = UniquePath("/input/new")
        };
        var choices = GpioBindingRules.AvailablePins(board, binding.Mode, bindings, null);
        var pin = choices.FirstOrDefault(candidate => !candidate.Strapping) ?? choices.FirstOrDefault();
        if (pin is null)
        {
            device.Status = "No unused digital input GPIO pins are available.";
            return;
        }
        binding.Pin = pin.Gpio;
        AddBindingRow(binding);
        Select(bindings.Count - 1);
        UpdateBindingActions();
        device.Status = "Binding added. Configure it, then save to the device.";
    }

    [RelayCommand]
    private void AddButtonPreset() => AddBinding();

    [RelayCommand]
    private void AddAnalogPreset() => AddTemplate(new IoBinding
    {
        Mode = IoMode.AnalogInput,
        ValueType = IoValueType.IoValueBool,
        IntervalMs = 50,
        OscPath = UniquePath("/input/analog")
    });

    [RelayCommand]
    private void AddEncoderPreset()
    {
        if (Board is not { } board || bindings.Count >= board.MaxBindings)
            return;
        var choices = GpioBindingRules.AvailablePins(board, IoMode.RotaryEncoder, bindings, null)
            .Where(pin => pin.HasPull)
            .OrderBy(pin => pin.Strapping)
            .ToArray();
        if (choices.Length < 2)
        {
            device.Status = "Two unused input pins with pull resistors are required for an encoder.";
            return;
        }
        AddTemplate(new IoBinding
        {
            Mode = IoMode.RotaryEncoder,
            Pull = IoPull.Up,
            ValueType = IoValueType.IoValueInt32,
            EncoderStepsPerDetent = 4,
            Pin = choices[0].Gpio,
            EncoderPinB = choices[1].Gpio,
            OscPath = UniquePath("/input/encoder")
        });
    }

    private void AddTemplate(IoBinding binding)
    {
        if (Board is not { } board || bindings.Count >= board.MaxBindings)
            return;
        if (binding.Mode == IoMode.AnalogInput)
        {
            var pin = GpioBindingRules.AvailablePins(board, binding.Mode, bindings, null)
                .OrderBy(candidate => candidate.Strapping).FirstOrDefault();
            if (pin is null)
            {
                device.Status = "No unused analog-capable GPIO pins are available.";
                return;
            }
            binding.Pin = pin.Gpio;
        }
        AddBindingRow(binding);
        Select(bindings.Count - 1);
        UpdateBindingActions();
        device.Status = "Template added to the editor. Review it, then save to the device.";
    }

    [RelayCommand]
    private void DuplicateBinding()
    {
        if (CurrentIndex is not int index || Board is not { } board || bindings.Count >= board.MaxBindings)
            return;
        var copy = bindings[index].Clone();
        var choices = GpioBindingRules.AvailablePins(board, copy.Mode, bindings, null);
        var primary = choices.FirstOrDefault(pin => pin.Gpio != copy.EncoderPinB && !pin.Strapping) ??
            choices.FirstOrDefault(pin => pin.Gpio != copy.EncoderPinB);
        if (primary is null)
        {
            device.Status = "No unused compatible GPIO pin is available to duplicate this binding.";
            return;
        }
        copy.Pin = primary.Gpio;
        if (copy.Mode == IoMode.RotaryEncoder)
        {
            var secondary = choices.FirstOrDefault(pin => pin.Gpio != copy.Pin && !pin.Strapping) ??
                choices.FirstOrDefault(pin => pin.Gpio != copy.Pin);
            if (secondary is null)
            {
                device.Status = "No second unused input pin is available for this encoder.";
                return;
            }
            copy.EncoderPinB = secondary.Gpio;
        }
        copy.OscPath = UniquePath(copy.OscPath);
        AddBindingRow(copy);
        Select(bindings.Count - 1);
        UpdateBindingActions();
        device.Status = "Binding duplicated. Review the GPIO pins and OSC path before saving.";
    }

    [RelayCommand]
    private void RemoveBinding()
    {
        if (CurrentIndex is not int index)
            return;
        bindings.RemoveAt(index);
        Rows.RemoveAt(index);
        if (bindings.Count > 0)
            Select(Math.Min(index, bindings.Count - 1));
        else
            Select(-1);
        RefreshAllBindingValidation();
        UpdateBindingActions();
        device.Status = "Binding removed. Save to apply the change to the device.";
    }

    private IoConfig BuildIoConfig()
    {
        StoreEditor();
        var info = Board ?? throw new InvalidDataException("Board capabilities are not available.");
        if (bindings.Count > info.MaxBindings)
            throw new InvalidDataException($"This board supports at most {info.MaxBindings} bindings.");

        RefreshAllBindingValidation();
        for (var index = 0; index < Rows.Count; index++)
        {
            if (Rows[index].InputError is not { } inputError)
                continue;
            Select(index);
            throw new InvalidDataException($"Binding {index + 1}: {inputError}");
        }
        for (var index = 0; index < bindings.Count; index++)
        {
            var error = GpioBindingRules.Validate(bindings, info, index);
            if (error is not null)
            {
                Select(index);
                SetBindingError(error);
                throw new InvalidDataException($"Binding {index + 1}: {error}");
            }
        }
        var config = new IoConfig { SchemaVersion = GpioBindingRules.SchemaVersion(bindings) };
        config.Bindings.Add(bindings);
        return config;
    }

    private string UniquePath(string basePath)
    {
        var used = bindings.Select(binding => binding.OscPath).ToHashSet(StringComparer.Ordinal);
        if (!used.Contains(basePath))
            return basePath;
        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{basePath}{suffix}";
            if (!used.Contains(candidate))
                return candidate;
        }
    }

    private void AddBindingRow(IoBinding binding)
    {
        bindings.Add(binding);
        Rows.Add(new(binding));
        UpdateBindingCount();
    }

    private void ReplaceRows(IEnumerable<IoBinding> replacement)
    {
        var items = replacement.ToArray();
        Select(-1);
        bindings.Clear();
        Rows.Clear();
        foreach (var binding in items)
            AddBindingRow(binding);
    }

    private void SelectFirstOrClear() => Select(bindings.Count > 0 ? 0 : -1);

    /// <summary>
    /// Selects a row and always reloads the editor, even if the index is unchanged after the list was edited.
    /// </summary>
    private void Select(int index)
    {
        if (SelectedIndex == index)
            LoadSelectedBinding();
        else
            SelectedIndex = index;
    }

    partial void OnSelectedIndexChanged(int value) => LoadSelectedBinding();

    private void LoadSelectedBinding()
    {
        if (loadingEditor)
            return;
        if (CurrentIndex is not int index)
        {
            ClearEditor();
            return;
        }
        var binding = bindings[index];
        loadingEditor = true;
        try
        {
            editorInputError = Rows[index].InputError;
            IsEditorEnabled = true;
            ModeIndex = (int)binding.Mode;
            PullIndex = (int)binding.Pull;
            ValueTypeIndex = (int)binding.ValueType;
            Inverted = binding.Inverted;
            DebounceText = binding.DebounceMs.ToString(CultureInfo.InvariantCulture);
            IntervalText = binding.IntervalMs.ToString(CultureInfo.InvariantCulture);
            ScaleEnabled = binding.AnalogScaleEnabled;
            AnalogMinText = binding.AnalogMin.ToString("G", CultureInfo.InvariantCulture);
            AnalogMaxText = binding.AnalogMax.ToString("G", CultureInfo.InvariantCulture);
            ShowEncoderLimits(binding);
            StepsIndex = binding.EncoderStepsPerDetent is >= 1 and <= 4
                ? (int)binding.EncoderStepsPerDetent - 1 : 3;
            OscPath = binding.OscPath;
            Description = binding.Description;
            ConfigureModeFields(binding.Mode);
            RefreshPinChoices(binding);
            RefreshBindingSummary(index);
            ValidateCurrentBinding(index);
        }
        finally { loadingEditor = false; }
        UpdateBindingActions();
    }

    private void ShowEncoderLimits(IoBinding binding)
    {
        var defaults = binding.EncoderMin == 0 && binding.EncoderMax == 0;
        EncoderMinText = defaults ? "" : binding.EncoderMin.ToString(CultureInfo.InvariantCulture);
        EncoderMaxText = defaults ? "" : binding.EncoderMax.ToString(CultureInfo.InvariantCulture);
    }

    private void ClearEditor()
    {
        loadingEditor = true;
        try
        {
            IsEditorEnabled = false;
            ModeIndex = -1;
            PinChoices = PinBChoices = null;
            SelectedPin = SelectedPinB = null;
            PullIndex = -1;
            ValueTypeIndex = -1;
            DebounceText = IntervalText = "";
            ScaleEnabled = false;
            AnalogMinText = AnalogMaxText = EncoderMinText = EncoderMaxText = "";
            StepsIndex = -1;
            Inverted = false;
            OscPath = Description = "";
            ShowBindingError = ShowStrappingWarning = false;
            editorInputError = null;
            ConfigureModeFields(IoMode.Disabled);
        }
        finally { loadingEditor = false; }
        UpdateBindingActions();
    }

    partial void OnModeIndexChanged(int value) => EditorChanged();
    partial void OnPullIndexChanged(int value) => EditorChanged();
    partial void OnValueTypeIndexChanged(int value) => EditorChanged();
    partial void OnStepsIndexChanged(int value) => EditorChanged();
    partial void OnScaleEnabledChanged(bool value) => EditorChanged();
    partial void OnInvertedChanged(bool value) => EditorChanged();
    partial void OnSelectedPinChanged(PinChoice? value) => EditorPinChanged();
    partial void OnSelectedPinBChanged(PinChoice? value) => EditorPinChanged();
    partial void OnDebounceTextChanged(string? value) => EditorTextChanged();
    partial void OnIntervalTextChanged(string? value) => EditorTextChanged();
    partial void OnAnalogMinTextChanged(string? value) => EditorTextChanged();
    partial void OnAnalogMaxTextChanged(string? value) => EditorTextChanged();
    partial void OnEncoderMinTextChanged(string? value) => EditorTextChanged();
    partial void OnEncoderMaxTextChanged(string? value) => EditorTextChanged();
    partial void OnOscPathChanged(string? value) => EditorTextChanged();
    partial void OnDescriptionChanged(string? value) => EditorTextChanged();

    private void EditorChanged()
    {
        if (loadingEditor || CurrentIndex is not int index)
            return;
        StoreEditor();
        var binding = bindings[index];
        var oldMode = binding.Mode;
        NormalizeMode(binding);
        if (binding.Mode != oldMode)
        {
            editorInputError = null;
            Rows[index].InputError = null;
        }
        loadingEditor = true;
        try
        {
            PullIndex = (int)binding.Pull;
            ValueTypeIndex = (int)binding.ValueType;
            DebounceText = binding.DebounceMs.ToString(CultureInfo.InvariantCulture);
            IntervalText = binding.IntervalMs.ToString(CultureInfo.InvariantCulture);
            ScaleEnabled = binding.AnalogScaleEnabled;
            ShowEncoderLimits(binding);
            ConfigureModeFields(binding.Mode);
            RefreshPinChoices(binding);
        }
        finally { loadingEditor = false; }
        RefreshBindingSummary(index);
        ValidateCurrentBinding(index);
    }

    private void EditorPinChanged()
    {
        if (loadingEditor || updatingPins || CurrentIndex is not int index)
            return;
        StoreEditor();
        RefreshPinChoices(bindings[index]);
        RefreshBindingSummary(index);
        ValidateCurrentBinding(index);
    }

    private void EditorTextChanged()
    {
        if (loadingEditor || CurrentIndex is not int index)
            return;
        StoreEditor();
        RefreshBindingSummary(index);
        ValidateCurrentBinding(index);
    }

    private void StoreEditor()
    {
        if (CurrentIndex is not int index)
            return;
        var binding = bindings[index];
        editorInputError = null;
        if (ModeIndex >= 0)
            binding.Mode = (IoMode)ModeIndex;
        if (PullIndex >= 0)
            binding.Pull = (IoPull)PullIndex;
        if (ValueTypeIndex >= 0)
            binding.ValueType = (IoValueType)ValueTypeIndex;
        if (SelectedPin is { } pin)
            binding.Pin = pin.Pin.Gpio;
        if (SelectedPinB is { } pinB)
            binding.EncoderPinB = pinB.Pin.Gpio;
        binding.Inverted = Inverted;
        binding.AnalogScaleEnabled = ScaleEnabled;
        binding.OscPath = OscPath ?? "";
        binding.Description = Description ?? "";
        if (!InputRules.TryUInt(DebounceText, out var debounce))
            editorInputError = "Debounce must be a whole number from 0 to 60000 ms.";
        else
            binding.DebounceMs = debounce;
        if (!InputRules.TryUInt(IntervalText, out var interval))
            editorInputError ??= "Sample interval must be a whole number from 0 to 60000 ms.";
        else
            binding.IntervalMs = interval;
        if (binding.AnalogScaleEnabled)
        {
            if (!float.TryParse(AnalogMinText, NumberStyles.Float, CultureInfo.InvariantCulture, out var min) ||
                !float.TryParse(AnalogMaxText, NumberStyles.Float, CultureInfo.InvariantCulture, out var max))
                editorInputError ??= "Enter numeric minimum and maximum values for the analog range.";
            else
            {
                binding.AnalogMin = min;
                binding.AnalogMax = max;
            }
        }
        if (binding.Mode == IoMode.RotaryEncoder)
        {
            var minText = EncoderMinText ?? "";
            var maxText = EncoderMaxText ?? "";
            if (minText.Length == 0 && maxText.Length == 0)
                binding.EncoderMin = binding.EncoderMax = 0;
            else if (!int.TryParse(minText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var min) ||
                     !int.TryParse(maxText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var max))
                editorInputError ??= "Enter both encoder limits as whole numbers, or leave both blank for defaults.";
            else
            {
                binding.EncoderMin = min;
                binding.EncoderMax = max;
            }
            binding.EncoderStepsPerDetent = (uint)Math.Max(StepsIndex + 1, 1);
        }
        if (editorInputError is not null)
            SetBindingError(editorInputError);
        Rows[index].InputError = editorInputError;
    }

    private static void NormalizeMode(IoBinding binding)
    {
        if (binding.Mode == IoMode.RotaryEncoder)
        {
            binding.ValueType = IoValueType.IoValueInt32;
            if (binding.Pull == IoPull.None)
                binding.Pull = IoPull.Up;
            binding.DebounceMs = binding.IntervalMs = 0;
            if (binding.EncoderStepsPerDetent is < 1 or > 4)
                binding.EncoderStepsPerDetent = 4;
        }
        else
        {
            binding.EncoderPinB = 0;
            binding.EncoderMin = binding.EncoderMax = 0;
            binding.EncoderStepsPerDetent = 0;
        }
        if (binding.Mode == IoMode.AnalogInput)
        {
            binding.Pull = IoPull.None;
            binding.DebounceMs = 0;
        }
        else
        {
            binding.AnalogScaleEnabled = false;
            binding.AnalogMin = binding.AnalogMax = 0;
        }
        if (binding.Mode == IoMode.DigitalOutput)
            binding.Pull = IoPull.None;
    }

    private void ConfigureModeFields(IoMode mode)
    {
        var digitalInput = mode == IoMode.DigitalInput;
        var analog = mode == IoMode.AnalogInput;
        var rotary = mode == IoMode.RotaryEncoder;
        ShowPull = digitalInput || rotary;
        ShowValueType = digitalInput || rotary;
        ShowDebounce = digitalInput;
        ShowInterval = analog;
        ShowScale = analog;
        ShowAnalogRange = analog && ScaleEnabled;
        ShowPinB = rotary;
        ShowEncoderRange = rotary;
        ShowSteps = rotary;
        ShowInverted = mode is IoMode.DigitalInput or IoMode.DigitalOutput or IoMode.RotaryEncoder;
    }

    private void RefreshPinChoices(IoBinding? binding = null)
    {
        if (Board is not { } board)
            return;
        var mode = binding?.Mode ?? (ModeIndex >= 0 ? (IoMode)ModeIndex : IoMode.DigitalInput);
        var available = GpioBindingRules.AvailablePins(board, mode, bindings, binding);
        var availableB = GpioBindingRules.AvailablePins(board, IoMode.RotaryEncoder, bindings, binding, encoderB: true);
        updatingPins = true;
        try
        {
            var choices = available.Select(pin => new PinChoice(pin)).ToArray();
            var choicesB = availableB.Select(pin => new PinChoice(pin)).ToArray();
            // PinChoice compares by value; clearing first makes the new list's instance reach the ComboBox.
            SelectedPin = SelectedPinB = null;
            PinChoices = choices;
            SelectedPin = choices.FirstOrDefault(choice => choice.Pin.Gpio == binding?.Pin);
            PinBChoices = choicesB;
            SelectedPinB = choicesB.FirstOrDefault(choice => choice.Pin.Gpio == binding?.EncoderPinB);
            ShowStrappingWarning = SelectedPin?.Pin.Strapping == true || SelectedPinB?.Pin.Strapping == true;
        }
        finally { updatingPins = false; }
    }

    private void RefreshBindingSummary(int index)
    {
        if (index >= 0 && index < Rows.Count)
            Rows[index].Refresh();
    }

    private void SetBindingError(string? error)
    {
        BindingError = error;
        ShowBindingError = error is not null;
    }

    private void ValidateCurrentBinding(int index)
    {
        if (Rows[index].InputError is { } inputError)
        {
            Rows[index].SetValidationError(inputError);
            SetBindingError(inputError);
            return;
        }
        var error = Board is { } info ? GpioBindingRules.Validate(bindings, info, index) : null;
        Rows[index].SetValidationError(error);
        SetBindingError(error);
    }

    private void RefreshAllBindingValidation()
    {
        var info = Board;
        for (var index = 0; index < Rows.Count; index++)
        {
            var error = Rows[index].InputError ??
                (info is null ? null : GpioBindingRules.Validate(bindings, info, index));
            Rows[index].SetValidationError(error);
        }
        if (CurrentIndex is int selected)
            ValidateCurrentBinding(selected);
    }

    private void UpdateBindingCount() =>
        BindingCount = Board is { } board
            ? $"{bindings.Count} / {board.MaxBindings}"
            : bindings.Count == 0 ? "" : bindings.Count.ToString(CultureInfo.InvariantCulture);

    private void UpdateBindingActions()
    {
        UpdateBindingCount();
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(CanDuplicate));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanImportReplace));
        OnPropertyChanged(nameof(CanImportAppend));
    }
}
