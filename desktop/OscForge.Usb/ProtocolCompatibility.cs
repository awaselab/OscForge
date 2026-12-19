namespace Oscforge.Usb;

public static class ProtocolCompatibility
{
    public const uint Version = 1;

    public static bool CanInstallBundledFirmware(BoardInfoResponse board) =>
        board.Board == XiaoFirmware.BoardName && board.ProtocolVersion < Version;

    public static string? Warning(BoardInfoResponse board)
    {
        var version = board.ProtocolVersion;
        if (version == Version)
            return null;

        if (version > Version)
            return $"The device uses USB protocol {version}; this desktop supports {Version}. " +
                "Some features may not work. Update OscForge Desktop from GitHub Releases.";

        var detail = version == 0
            ? "The device does not report its USB protocol version."
            : $"The device uses USB protocol {version}; this desktop supports {Version}.";
        var update = CanInstallBundledFirmware(board)
            ? "Use the Firmware page to install the bundled generic firmware, or update your custom sketch."
            : "Update the device firmware or custom sketch with a compatible OscForge version.";
        return $"{detail} Some features may not work. {update}";
    }
}
