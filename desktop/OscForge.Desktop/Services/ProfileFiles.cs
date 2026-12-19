using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Oscforge.Desktop.Services;

public interface IProfileFiles
{
    /// <summary>Returns false when the user cancels the picker.</summary>
    Task<bool> SaveAsync(Func<string> content);

    /// <summary>Returns null when the user cancels the picker.</summary>
    Task<string?> OpenAsync(string title);
}

public sealed class ProfileFiles(TopLevel owner) : IProfileFiles
{
    private const int MaximumBytes = 1_048_576;

    private static FilePickerFileType FileType() =>
        new("OscForge profile") { Patterns = ["*.oscforge.json", "*.json"] };

    public async Task<bool> SaveAsync(Func<string> content)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export OscForge profile",
            SuggestedFileName = "oscforge-profile.oscforge.json",
            DefaultExtension = "json",
            FileTypeChoices = [FileType()]
        });
        if (file is null)
            return false;
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        await writer.WriteAsync(content());
        return true;
    }

    public async Task<string?> OpenAsync(string title)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [FileType()]
        });
        if (files.Count == 0)
            return null;
        await using var stream = await files[0].OpenReadAsync();
        return await ReadLimitedAsync(stream, MaximumBytes);
    }

    private static async Task<string> ReadLimitedAsync(Stream stream, int maximumBytes)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk);
            if (read == 0)
                break;
            if (buffer.Length + read > maximumBytes)
                throw new InvalidDataException("Profile is too large.");
            await buffer.WriteAsync(chunk.AsMemory(0, read));
        }
        try { return new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length); }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Profile must be UTF-8 encoded.", ex);
        }
    }
}
