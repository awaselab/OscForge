using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Oscforge.Usb;

public static class XiaoFirmware
{
    public const string BoardName = "Seeed XIAO ESP32C3";
    private const string ToolVersion = "v5.2.0";
    private static readonly HttpClient Downloads = new()
    {
        Timeout = TimeSpan.FromMinutes(5),
        MaxResponseContentBufferSize = 80 * 1024 * 1024
    };

    // esptool erases whole 4 KiB sectors. These ranges exclude NVS and LittleFS.
    private static readonly (string Address, string Name, int MaxBytes)[] Images =
    [
        ("0x0000", "bootloader.bin", 0x8000),
        ("0x8000", "partitions.bin", 0x1000),
        ("0xe000", "boot_app0.bin", 0x2000),
        ("0x10000", "firmware.bin", 0x140000)
    ];

    public static async Task StageAsync(string source, string destination, CancellationToken cancellationToken)
    {
        var index = new FileInfo(Path.Combine(source, "SHA256SUMS"));
        if (!index.Exists)
            throw new FileNotFoundException("Bundled firmware is missing. Use an official OscForge Desktop package.", index.FullName);
        if (index.Length > 1024)
            throw new InvalidDataException("Invalid bundled firmware checksum index.");
        var checksums = await File.ReadAllLinesAsync(index.FullName, cancellationToken).ConfigureAwait(false);
        if (checksums.Length != Images.Length)
            throw new InvalidDataException("Invalid bundled firmware checksum index.");

        foreach (var (_, name, maxBytes) in Images)
        {
            var matches = checksums.Where(line => line.Length == 66 + name.Length &&
                line.AsSpan(64, 2).SequenceEqual("  ") && line.EndsWith(name, StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException($"Missing or invalid checksum for {name}.");

            await using var file = File.OpenRead(Path.Combine(source, name));
            if (file.Length is <= 0 || file.Length > maxBytes)
                throw new InvalidDataException($"{name} is empty or outside its allowed flash range.");

            var bytes = new byte[(int)file.Length];
            await file.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            CheckHash(bytes, matches[0][..64], name);
            await File.WriteAllBytesAsync(Path.Combine(destination, name), bytes, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<string> DownloadToolAsync(string destination, CancellationToken cancellationToken)
    {
        var (platform, extension, hash) = (OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), RuntimeInformation.OSArchitecture) switch
        {
            (true, _, Architecture.X64) => ("windows-amd64", "zip", "ef0522120afb5e8e673d68726c32e0de416990fc62dc313191721edeb0a74fc6"),
            (_, true, Architecture.Arm64) => ("macos-arm64", "tar.gz", "2b45270273ff96b6394bd6e317b153cf4a42869ca917d2bcebafc9a3cdac0e1e"),
            (_, true, Architecture.X64) => ("macos-amd64", "tar.gz", "dcb6c38cb10e1d7ca5ce658687e4abe47dfda22284857673b55cae010ff5f5ee"),
            _ => throw new PlatformNotSupportedException("Firmware flashing requires Windows x64 or macOS (Apple Silicon or Intel).")
        };
        var executable = OperatingSystem.IsWindows() ? "esptool.exe" : "esptool";
        var output = Path.Combine(destination, executable);
        var url = $"https://github.com/espressif/esptool/releases/download/{ToolVersion}/esptool-{ToolVersion}-{platform}.{extension}";
        byte[] bytes;
        try
        {
            bytes = await Downloads.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out downloading esptool. Check your internet connection and retry.", ex);
        }
        CheckHash(bytes, hash, "esptool download");
        await using var archive = new MemoryStream(bytes, writable: false);
        await ExtractToolAsync(archive, $"esptool-{platform}/{executable}", output, extension == "zip", cancellationToken)
            .ConfigureAwait(false);
        if (OperatingSystem.IsMacOS())
            File.SetUnixFileMode(output, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return output;
    }

    internal static async Task ExtractToolAsync(Stream archive, string entryName, string output, bool zip, CancellationToken token)
    {
        if (zip)
        {
            using var entries = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            var entry = entries.GetEntry(entryName) ?? throw new InvalidDataException("Missing esptool executable in ZIP.");
            await using var source = entry.Open();
            await using var destination = File.Create(output);
            await source.CopyToAsync(destination, token).ConfigureAwait(false);
            return;
        }

        await using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
        await using var tar = new TarReader(gzip, leaveOpen: true);
        while (await tar.GetNextEntryAsync(cancellationToken: token).ConfigureAwait(false) is { } entry)
        {
            if (entry.Name != entryName || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                entry.DataStream is not { } source)
                continue;
            await using var destination = File.Create(output);
            await source.CopyToAsync(destination, token).ConfigureAwait(false);
            return;
        }
        throw new InvalidDataException("Missing esptool executable in tar archive.");
    }

    private static void CheckHash(byte[] bytes, string expected, string name)
    {
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 mismatch for {name}. Get a fresh copy before retrying.");
    }

    internal static ProcessStartInfo CreateCommand(string tool, string directory, string port, bool eraseAll, bool manualBoot)
    {
        var startInfo = new ProcessStartInfo(tool)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        // Do not let host esptool environment/config settings select another target or reset mode.
        foreach (var key in startInfo.Environment.Keys.Where(key => key.StartsWith("ESPTOOL_", StringComparison.OrdinalIgnoreCase)).ToArray())
            startInfo.Environment.Remove(key);
        startInfo.Environment["ESPTOOL_CFGFILE"] = Path.Combine(directory, "esptool.cfg");
        // Output is shown as plain text; an inherited color TERM would otherwise enable ANSI colors and cursor moves.
        startInfo.Environment.Remove("TERM");
        startInfo.Environment["NO_COLOR"] = "1";
        var args = startInfo.ArgumentList;
        foreach (var arg in new[] { "--chip", "esp32c3", "--baud", "115200",
            "--before", manualBoot ? "no-reset" : "default-reset", "--after", "hard-reset",
            $"--port={port}", "write-flash", "--flash-size", "4MB" })
            args.Add(arg);
        if (eraseAll)
            args.Add("--erase-all");
        foreach (var (address, name, _) in Images)
        {
            args.Add(address);
            args.Add(name);
        }
        return startInfo;
    }

    public static async Task FlashAsync(string tool, string directory, string port, bool eraseAll,
        bool manualBoot, IProgress<string> progress)
    {
        await File.WriteAllTextAsync(Path.Combine(directory, "esptool.cfg"), "[esptool]\n").ConfigureAwait(false);
        using var process = new Process { StartInfo = CreateCommand(tool, directory, port, eraseAll, manualBoot) };
        try
        {
            if (!process.Start())
                throw new IOException("Could not start esptool.");
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"Could not start esptool: {ex.Message}", ex);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var output = ReadOutputAsync(process.StandardOutput, progress);
        var errors = ReadOutputAsync(process.StandardError, progress);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(output, errors).ConfigureAwait(false);
            throw new TimeoutException("esptool did not finish in 8 minutes. The firmware may be incomplete.");
        }
        await Task.WhenAll(output, errors).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new IOException($"esptool exited with code {process.ExitCode}.\n{string.Join('\n', output.Result.Concat(errors.Result))}");
    }

    private static async Task<Queue<string>> ReadOutputAsync(StreamReader stream, IProgress<string> progress)
    {
        var tail = new Queue<string>();
        while (await stream.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var message = line.Trim();
            progress.Report(message);
            if (tail.Count == 8)
                tail.Dequeue();
            tail.Enqueue(message);
        }
        return tail;
    }
}
