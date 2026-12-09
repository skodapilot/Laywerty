using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Laywerty.Resources;
using Laywerty.Services;

namespace Laywerty;

internal enum FileTransfer { ReadBackup, WriteBackup }

/// <summary>Только явный выбор из диалоговых окон файлов хоста попадает в этот сервис.</summary>
internal sealed class HostFiles(HostOptions options, Func<FileTransfer, string, ValueTask<string?>> pick) : ISettingsFiles
{
    private const int MaximumBackupBytes = 64 * 1024 * 1024;

    public async ValueTask<ReadOnlyMemory<byte>?> ReadBackupAsync()
    {
        string? path = await pick(FileTransfer.ReadBackup, "backup.json");
        if (path is null)
            return null;
        var selected = HostPath.InspectFile(path);
        await using var stream = new FileStream(selected.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 8192, useAsync: true);
        if (stream.Length > MaximumBackupBytes)
            throw new InvalidDataException("Backup exceeds the supported size.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes);
        if (stream.ReadByte() != -1)
            throw new IOException("Backup changed during transfer.");
        return bytes;
    }

    public async ValueTask<bool> WriteBackupAsync(string json)
    {
        string? path = await pick(FileTransfer.WriteBackup, "backup.json");
        if (path is null)
            return false;
        var destination = InspectDestination(path);
        var encoding = new UTF8Encoding(false, true);
        if (encoding.GetByteCount(json) > MaximumBackupBytes)
            throw new InvalidDataException("Export exceeds the supported size.");
        var temporary = HostPath.InspectFile(Path.Combine(Path.GetDirectoryName(destination.FullPath)!, $".{Guid.NewGuid():N}.tmp"));
        bool created = false;
        try
        {
            await using (var stream = new FileStream(temporary.FullPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, bufferSize: 8192, useAsync: true))
            {
                created = true;
                await stream.WriteAsync(encoding.GetBytes(json));
                await stream.FlushAsync();
            }
            if (!HostPath.SameIdentity(InspectDestination(destination.FullPath).Identity, destination.Identity))
                throw new IOException("The selected destination changed.");
            if (!HostPath.SameIdentity(HostPath.InspectFile(temporary.FullPath).Identity, temporary.Identity))
                throw new IOException("The temporary transfer path changed.");
            File.Move(temporary.FullPath, destination.FullPath, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
            {
                // Не следуйте за измененным или непроверенным каталогом только для удаления временного файла
                // неудавшейся передачи.
                try
                {
                    if (HostPath.SameIdentity(HostPath.InspectFile(temporary.FullPath).Identity, temporary.Identity))
                        File.Delete(temporary.FullPath);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        return true;
    }

    private HostPath InspectDestination(string path)
    {
        options.VerifyDirectories();
        var destination = HostPath.InspectFile(path);
        string[] reserved = [
            Path.Combine(options.DataDirectory, HostData.SettingsName),
            Path.Combine(options.DataDirectory, HostData.LearnedWordsName),
            Path.Combine(options.DataDirectory, HostData.FrequencyName),
            Path.Combine(options.DictionaryDirectory, Laywerty.Core.Dictionaries.DictionaryPack.BaseFileName),
            Path.Combine(options.DictionaryDirectory, Laywerty.Core.Dictionaries.DictionaryPack.TechnicalFileName),
            Path.Combine(options.DataDirectory, "Dictionaries", Laywerty.Core.Dictionaries.DictionaryPack.TechnicalFileName),
            Path.Combine(AppContext.BaseDirectory, "Dictionaries", Laywerty.Core.Dictionaries.DictionaryPack.TechnicalFileName)
        ];
        if (reserved.Select(HostPath.InspectFile).Any(file => HostPath.SameIdentity(file.Identity, destination.Identity)))
            throw new IOException("A live data file cannot be a transfer destination.");
        return destination;
    }

    public static async ValueTask<string?> PickAsync(Window? window, UiStrings strings, FileTransfer transfer, string suggestedName)
    {
        if (window is null || !window.IsVisible)
            return null;
        var provider = window.StorageProvider;
        var json = new FilePickerFileType("JSON") { Patterns = ["*.json"] };
        IStorageFile? file;
        if (transfer == FileTransfer.ReadBackup)
        {
            var selection = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = strings.Get("ImportBackup"), AllowMultiple = false, FileTypeFilter = [json]
            });
            file = selection.SingleOrDefault();
        }
        else
        {
            file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = strings.Get("ExportBackup"),
                SuggestedFileName = suggestedName, DefaultExtension = "json", FileTypeChoices = [json],
                ShowOverwritePrompt = true
            });
        }
        if (file is null)
            return null;
        using (file)
            return file.TryGetLocalPath() ?? throw new IOException("A local file must be selected.");
    }
}
