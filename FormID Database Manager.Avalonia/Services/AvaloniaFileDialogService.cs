using Avalonia.Platform.Storage;
using FormID_Database_Manager.Services;

namespace FormID_Database_Manager.Avalonia.Services;

/// <summary>
///     Provides Avalonia file and folder selection through <see cref="IStorageProvider" />.
/// </summary>
public sealed class AvaloniaFileDialogService : IFileDialogService
{
    private const string MissingLocalPathMessage = "The selected location does not have a local file system path.";

    private readonly IStorageProvider _storageProvider;

    /// <summary>
    ///     Creates a picker service backed by the supplied Avalonia <see cref="IStorageProvider" />.
    /// </summary>
    /// <param name="storageProvider">The top-level storage provider used to display OS pickers.</param>
    public AvaloniaFileDialogService(IStorageProvider storageProvider)
    {
        ArgumentNullException.ThrowIfNull(storageProvider);
        _storageProvider = storageProvider;
    }

    /// <inheritdoc />
    public async Task<FileDialogResult> SelectGameDirectory()
    {
        try
        {
            if (!_storageProvider.CanPickFolder)
            {
                return FileDialogResult.Failure("Folder selection is not supported on this platform.");
            }

            var folders = await _storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Game Directory",
                AllowMultiple = false,
                SuggestedStartLocation = null
            });

            return ExtractSingleLocalPathResult(folders);
        }
        catch (Exception ex)
        {
            return FileDialogResult.Failure(FormatExceptionMessage(ex));
        }
    }

    /// <inheritdoc />
    public async Task<FileDialogResult> SelectDatabaseFile()
    {
        try
        {
            if (!_storageProvider.CanSave)
            {
                return FileDialogResult.Failure("File save dialogs are not supported on this platform.");
            }

            using var suggestedStartLocation = await TryGetDocumentsFolderAsync();

            // ShowOverwritePrompt is disabled because selecting an existing SQLite database appends or
            // updates entries rather than truncating the file.
            using var file = await _storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Select Database File",
                SuggestedFileName = "FormIDs.db",
                DefaultExtension = "db",
                ShowOverwritePrompt = false,
                FileTypeChoices =
                [
                    new FilePickerFileType("Database Files")
                    {
                        Patterns = ["*.db"]
                    }
                ],
                SuggestedStartLocation = suggestedStartLocation
            });

            if (file is null)
            {
                return FileDialogResult.Cancelled();
            }

            return ExtractLocalPathResult(file);
        }
        catch (Exception ex)
        {
            return FileDialogResult.Failure(FormatExceptionMessage(ex));
        }
    }

    /// <inheritdoc />
    public async Task<FileDialogResult> SelectFormIdListFile()
    {
        try
        {
            if (!_storageProvider.CanOpen)
            {
                return FileDialogResult.Failure("File open dialogs are not supported on this platform.");
            }

            using var suggestedStartLocation = await TryGetDocumentsFolderAsync();

            var files = await _storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select FormID List File",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Text Files")
                    {
                        Patterns = ["*.txt"]
                    }
                ],
                SuggestedStartLocation = suggestedStartLocation
            });

            return ExtractSingleLocalPathResult(files);
        }
        catch (Exception ex)
        {
            return FileDialogResult.Failure(FormatExceptionMessage(ex));
        }
    }

    private async Task<IStorageFolder?> TryGetDocumentsFolderAsync()
    {
        try
        {
            return await _storageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents);
        }
        catch
        {
            // Best-effort start location: a missing or redirected Documents folder must not block opening the picker.
            return null;
        }
    }

    private static FileDialogResult ExtractSingleLocalPathResult<TItem>(IReadOnlyList<TItem>? items)
        where TItem : class, IStorageItem
    {
        if (items is null || items.Count == 0)
        {
            return FileDialogResult.Cancelled();
        }

        try
        {
            var selectedItem = items[0];
            return selectedItem is null
                ? FileDialogResult.Cancelled()
                : ExtractLocalPathResult(selectedItem);
        }
        finally
        {
            foreach (var item in items)
            {
                item?.Dispose();
            }
        }
    }

    private static FileDialogResult ExtractLocalPathResult(IStorageItem item)
    {
        var localPath = item.TryGetLocalPath();
        return string.IsNullOrWhiteSpace(localPath)
            ? FileDialogResult.Failure(MissingLocalPathMessage)
            : FileDialogResult.Success(localPath);
    }

    private static string FormatExceptionMessage(Exception exception)
    {
        return string.IsNullOrWhiteSpace(exception.Message)
            ? exception.GetType().Name
            : exception.Message;
    }
}
