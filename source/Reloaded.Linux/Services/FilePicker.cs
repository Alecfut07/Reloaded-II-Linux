using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Reloaded.Linux.Services;

/// <summary>Picks files. A seam so view models don't depend on a window (and can be tested).</summary>
public interface IFilePicker
{
    /// <summary>Lets the user pick one file; null when cancelled.</summary>
    Task<string?> PickAsync(string title, IReadOnlyList<(string Name, string[] Patterns)> filters);
}

/// <summary>The system file picker (the XDG portal inside Flatpak). A controller-driven in-app browser comes later.</summary>
public sealed class FilePicker(TopLevel topLevel) : IFilePicker
{
    public async Task<string?> PickAsync(string title, IReadOnlyList<(string Name, string[] Patterns)> filters)
    {
        var result = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns }).ToList(),
        });
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }
}
