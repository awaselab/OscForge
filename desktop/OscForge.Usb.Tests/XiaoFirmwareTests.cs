using System.Security.Cryptography;
using Xunit;

namespace Oscforge.Usb.Tests;

public sealed class XiaoFirmwareTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("oscforge-firmware-test-");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void FlashCommandUsesOnlyTheExpectedBoardAndSparseFlashRanges(bool eraseAll, bool manualBoot)
    {
        var command = XiaoFirmware.CreateCommand("esptool", root.FullName, "port with spaces", eraseAll, manualBoot);
        var expected = new List<string>
        {
            "--chip", "esp32c3", "--baud", "115200", "--before", manualBoot ? "no-reset" : "default-reset",
            "--after", "hard-reset", "--port=port with spaces", "write-flash", "--flash-size", "4MB"
        };
        if (eraseAll)
            expected.Add("--erase-all");
        expected.AddRange(["0x0000", "bootloader.bin", "0x8000", "partitions.bin", "0xe000", "boot_app0.bin", "0x10000", "firmware.bin"]);
        Assert.False(command.UseShellExecute);
        Assert.Equal(expected, command.ArgumentList);
        Assert.Equal("1", command.Environment["NO_COLOR"]);
        Assert.False(command.Environment.ContainsKey("TERM"));
    }

    [Fact]
    public async Task ValidImagesAreStagedForFlashing()
    {
        var (source, destination) = await PackageAsync(0x140000);

        await XiaoFirmware.StageAsync(source, destination, CancellationToken.None);

        Assert.Equal(new FileInfo(Path.Combine(source, "firmware.bin")).Length,
            new FileInfo(Path.Combine(destination, "firmware.bin")).Length);
        Assert.Equal(4, Directory.GetFiles(destination).Length);
    }

    [Theory]
    [InlineData(false, "SHA-256 mismatch")]
    [InlineData(true, "outside its allowed flash range")]
    public async Task StagingRejectsTamperedOrOversizeImages(bool oversize, string expectedError)
    {
        var (source, destination) = await PackageAsync(oversize ? 0x140001 : 1);
        if (!oversize)
            await File.WriteAllBytesAsync(Path.Combine(source, "firmware.bin"), [1]);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            XiaoFirmware.StageAsync(source, destination, CancellationToken.None));

        Assert.Contains(expectedError, error.Message);
        Assert.False(File.Exists(Path.Combine(destination, "firmware.bin")));
    }

    private async Task<(string Source, string Destination)> PackageAsync(int appBytes)
    {
        var source = root.CreateSubdirectory("source").FullName;
        var destination = root.CreateSubdirectory("destination").FullName;
        var checksums = new List<string>();
        foreach (var name in new[] { "bootloader.bin", "partitions.bin", "boot_app0.bin", "firmware.bin" })
        {
            var bytes = new byte[name == "firmware.bin" ? appBytes : 32];
            await File.WriteAllBytesAsync(Path.Combine(source, name), bytes);
            checksums.Add($"{Convert.ToHexString(SHA256.HashData(bytes))}  {name}");
        }
        await File.WriteAllLinesAsync(Path.Combine(source, "SHA256SUMS"), checksums);
        return (source, destination);
    }

    public void Dispose() => root.Delete(recursive: true);
}
