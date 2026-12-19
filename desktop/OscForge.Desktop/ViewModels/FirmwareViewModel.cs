using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oscforge.Desktop.Services;
using Oscforge.Usb;

namespace Oscforge.Desktop.ViewModels;

public sealed partial class FirmwareViewModel : ObservableObject
{
    private readonly DeviceContext device;
    private CancellationTokenSource? preparation;

    public FirmwareViewModel(DeviceContext device)
    {
        this.device = device;
        device.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DeviceContext.Board))
            {
                Confirmed = false;
                OnPropertyChanged(nameof(Target));
                OnPropertyChanged(nameof(CanFlash));
            }
            if (e.PropertyName == nameof(DeviceContext.IsBusy))
            {
                OnPropertyChanged(nameof(CanConfigure));
                OnPropertyChanged(nameof(CanFlash));
            }
        };
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Target), nameof(CanFlash))]
    public partial string? Port { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmationText))]
    public partial bool EraseAll { get; set; }

    [ObservableProperty] public partial bool ManualBoot { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFlash))]
    public partial bool Confirmed { get; set; }

    [ObservableProperty] public partial bool IsRunning { get; private set; }
    [ObservableProperty] public partial bool CanCancelPreparation { get; private set; }
    [ObservableProperty] public partial string? ProgressLine { get; private set; }
    [ObservableProperty] public partial string? Result { get; private set; }

    public bool CanConfigure => !device.IsBusy;
    public bool CanFlash => CanConfigure && Port is not null && Confirmed && IsSupportedBoard;
    private bool IsSupportedBoard => device.Board is null || device.Board.Board == XiaoFirmware.BoardName;
    public string Target => !IsSupportedBoard
        ? $"Connected board ({device.Board?.Board}) is not supported."
        : $"Target: {XiaoFirmware.BoardName} — {Port ?? "select its serial port above"}";
    public string ConfirmationText => EraseAll
        ? "This is my XIAO ESP32C3. I accept erasing all flash, including settings, and replacing its firmware."
        : "This is my XIAO ESP32C3. I accept replacing its firmware, including any custom sketch.";

    partial void OnPortChanged(string? value) => Confirmed = false;
    partial void OnEraseAllChanged(bool value) => Confirmed = false;

    [RelayCommand]
    private void CancelPreparation()
    {
        CanCancelPreparation = false;
        preparation?.Cancel();
    }

    [RelayCommand]
    private Task Flash()
    {
        if (!CanFlash || Port is not { } port)
        {
            device.Status = "Select the XIAO ESP32C3 port and confirm the firmware overwrite first.";
            return Task.CompletedTask;
        }

        var eraseAll = EraseAll;
        var manualBoot = ManualBoot;
        return device.RunAsync(async () =>
        {
            IsRunning = true;
            Confirmed = false;
            Result = null;
            ProgressLine = null;
            using var cancel = new CancellationTokenSource();
            preparation = cancel;
            CanCancelPreparation = true;
            var flashStarted = false;
            DirectoryInfo? staging = null;
            try
            {
                device.Status = "Checking the bundled firmware (SHA-256)...";
                staging = Directory.CreateTempSubdirectory("oscforge-flash-");
                var source = Path.Combine(AppContext.BaseDirectory, "Firmware");
                if (OperatingSystem.IsMacOS() &&
                    Directory.Exists(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "Firmware")))
                    source = Path.Combine(AppContext.BaseDirectory, "..", "Resources", "Firmware");
                await XiaoFirmware.StageAsync(source, staging.FullName, cancel.Token);

                device.Status = "Downloading and verifying Espressif esptool. You can cancel preparation.";
                var tool = await XiaoFirmware.DownloadToolAsync(staging.FullName, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                if (!UsbSession.GetPorts().Contains(port, StringComparer.Ordinal))
                    throw new IOException($"Port {port} is no longer available. Refresh ports and select the board again.");

                CanCancelPreparation = false;
                device.Status = "Closing the USB session before flashing...";
                await device.DisconnectAsync();

                flashStarted = true;
                device.Status = "Flashing and verifying. Do not disconnect the board. Flashing cannot be canceled.";
                var progress = new Progress<string>(line => ProgressLine = line);
                await XiaoFirmware.FlashAsync(tool, staging.FullName, port, eraseAll, manualBoot, progress);
                device.Status = Result = "Firmware written and verified. Refresh ports, select the board, then click Connect. " +
                    "If it is still in BOOT mode, press RESET or reconnect USB without holding BOOT.";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                device.Status = Result = "Preparation canceled. Nothing was written.";
            }
            catch (Exception ex) when (InputRules.IsOperationError(ex) || ex is HttpRequestException)
            {
                device.Status = flashStarted
                    ? "Flashing failed. Follow the BOOT recovery steps on the Firmware page and retry."
                    : "Could not start flashing. Nothing was written. See the Firmware page for details.";
                Result = $"{device.Status}\n{ex.Message}";
            }
            finally
            {
                preparation = null;
                CanCancelPreparation = false;
                IsRunning = false;
                EraseAll = false;
                try { staging?.Delete(recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Result += $"\nCould not remove temporary firmware files: {ex.Message}";
                }
            }
        });
    }
}
