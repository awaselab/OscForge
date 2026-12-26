using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oscforge.Usb;
using OperationMode = Oscforge.SyncResponse.Types.OperationMode;

namespace Oscforge.Desktop.Services;

/// <summary>
/// Shared state for every page: the USB session, board capabilities, operation mode, busy flag,
/// status line, the active USB PC relay sender, and the Wi-Fi relay receiver (independent of USB).
/// </summary>
public sealed partial class DeviceContext : ObservableObject
{
    public const string RelayLostMessage =
        "PC relay stopped; the ESP32 resumes direct OSC after its 3-second keepalive timeout.";

    private bool closing;
    private bool readyToClose;
    private OscQueryRelayTarget? relayTarget;
    private OscQueryRelayTarget? wifiRelayTarget;

    public DeviceContext()
    {
        Status = "Select the OscForge serial port to begin.";
        ConnectionStatus = "Disconnected";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(CanUseTools))]
    public partial UsbSession? Session { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompatibilityWarning), nameof(HasCompatibilityWarning), nameof(CanInstallBundledFirmware), nameof(ShouldUpdateDesktop))]
    public partial BoardInfoResponse? Board { get; private set; }

    [ObservableProperty]
    public partial OperationMode Mode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseTools))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string Status { get; set; }

    [ObservableProperty]
    public partial string ConnectionStatus { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFrameWarning))]
    public partial string? FrameWarning { get; set; }

    [ObservableProperty]
    public partial OscUdpRelay? Relay { get; set; }

    /// <summary>Relays OSC received over Wi-Fi; runs with or without a USB session.</summary>
    [ObservableProperty]
    public partial OscUdpReceiver? WifiRelay { get; private set; }

    public bool IsConnected => Session is not null;
    public bool CanUseTools => !IsBusy && Session is not null;
    public bool HasFrameWarning => FrameWarning is not null;
    public string? CompatibilityWarning => Board is { } board ? ProtocolCompatibility.Warning(board) : null;
    public bool HasCompatibilityWarning => CompatibilityWarning is not null;
    public bool CanInstallBundledFirmware => Board is { } board && ProtocolCompatibility.CanInstallBundledFirmware(board);
    public bool ShouldUpdateDesktop => Board is { } board && board.ProtocolVersion > ProtocolCompatibility.Version;
    public bool CanCloseNow => readyToClose || (!IsBusy && Session is null);

    /// <summary>Raised after the session is dropped so pages can clear device data.</summary>
    public event EventHandler? Released;

    public event EventHandler? CloseRequested;

    public UsbSession Connected() => Session ?? throw new IOException("USB session is not connected.");

    public async Task RunAsync(Func<Task> action)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        try { await action(); }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            Status = ex.Message;
        }
        finally
        {
            if (Session is { } link && link.Completion.IsFaulted)
                await ReleaseAsync(link);
            IsBusy = false;
            if (closing)
                CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task ConnectAsync(string port)
    {
        Status = $"Connecting to {port}...";
        var link = await UsbSession.OpenAsync(port);
        Session = link;
        _ = ObserveSessionAsync(link);
        BoardInfoResponse info;
        try
        {
            info = await link.GetBoardAsync();
        }
        catch (TimeoutException ex)
        {
            await ReleaseAsync(link);
            throw new IOException($"No OscForge board replied on {port}. Check the port and that the board is running OscForge firmware.", ex);
        }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            await ReleaseAsync(link);
            throw;
        }
        Board = info;
        ConnectionStatus = $"{info.Board} · firmware {info.FirmwareVer} · {port}";
        Status = "Connected. Read settings or start the USB monitor.";
    }

    public async Task DisconnectAsync()
    {
        if (Session is not { } link)
            return;
        try
        {
            if (Mode != OperationMode.ModeStandalone)
                await link.SetMonitoringAsync(false);
        }
        finally { await ReleaseAsync(link); }
    }

    public void StopRelay()
    {
        relayTarget?.Dispose();
        relayTarget = null;
        Relay?.Dispose();
        Relay = null;
    }

    /// <summary>Publishes a relay confirmed by the device and, for OSCQuery, the tracker that keeps its target.</summary>
    public void BeginRelay(OscUdpRelay relay, OscQueryRelayTarget? target)
    {
        relayTarget = target;
        Relay = relay;
    }

    /// <summary>Publishes a running Wi-Fi relay and, for OSCQuery, the tracker that keeps its target.</summary>
    public void BeginWifiRelay(OscUdpReceiver receiver, OscQueryRelayTarget? target)
    {
        wifiRelayTarget = target;
        WifiRelay = receiver;
    }

    public void StopWifiRelay()
    {
        wifiRelayTarget?.Dispose();
        wifiRelayTarget = null;
        if (WifiRelay is { } receiver)
        {
            receiver.Dispose();
            receiver.Relay.Dispose();
        }
        WifiRelay = null;
    }

    /// <summary>Applies saved relay rules to every running relay.</summary>
    public void ApplyRelayRules(RelayRuleSet rules)
    {
        if (Relay is { } relay)
            relay.Rules = rules;
        if (WifiRelay is { } receiver)
            receiver.Relay.Rules = rules;
    }

    /// <summary>Called after the window cancelled a close because the device is still connected or busy.</summary>
    public async Task BeginCloseAsync()
    {
        closing = true;
        if (IsBusy)
            return;
        IsBusy = true;
        try { await DisconnectAsync(); }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            Status = $"Disconnect failed: {ex.Message}. The device will time out of USB mode.";
            closing = false;
            IsBusy = false;
            return;
        }
        readyToClose = true;
        Dispatcher.UIThread.Post(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    private async Task ObserveSessionAsync(UsbSession link)
    {
        try { await link.Completion; }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            if (!IsBusy && Session == link)
            {
                var wasRelaying = Mode == OperationMode.ModePcRelay;
                await ReleaseAsync(link);
                Status = $"USB connection lost: {ex.Message}" + (wasRelaying ? " " + RelayLostMessage : "");
            }
        }
    }

    private async Task ReleaseAsync(UsbSession link)
    {
        Session = null;
        Board = null;
        Mode = OperationMode.ModeStandalone;
        FrameWarning = null;
        ConnectionStatus = "Disconnected";
        Released?.Invoke(this, EventArgs.Empty);
        try { await link.DisposeAsync(); }
        catch (Exception ex) when (link.Completion.IsFaulted && InputRules.IsOperationError(ex))
        {
            // The caller or session observer displays the original error.
        }
        finally { StopRelay(); }
    }
}
