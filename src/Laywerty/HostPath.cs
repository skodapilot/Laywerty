using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Laywerty;

/// <summary>
/// Обычный локальный путь Windows и его нормализованная идентичность относительно тома.
/// Проверьте существующие компоненты без перехода к точкам повторной записи; отсутствующий
/// суффикс выводится только из последнего проверенного каталога.</summary>
internal readonly record struct HostPath(string FullPath, string Identity)
{
    public static HostPath InspectDirectory(string path) => Inspect(path, directory: true);
    public static HostPath InspectFile(string path) => Inspect(path, directory: false);

    // Проверяйте фактическое открытый дескриптор, а не отдельный поиск по пути. Совместное использование
    // чтения
    // исключает одновременные записи/удаление для всего пакета чтения.
    internal static FileStream OpenProtectedFile(string path, bool exclusiveLease = false)
    {
        HostPath inspected = InspectFile(path);
        const uint genericRead = 0x80000000;
        const uint genericWrite = 0x40000000;
        const uint openExisting = 3;
        const uint openAlways = 4;
        const uint openReparsePoint = 0x00200000;
        var handle = CreateFile(inspected.FullPath,
            exclusiveLease ? genericRead | genericWrite : genericRead,
            exclusiveLease ? 0u : 1u, 0, exclusiveLease ? openAlways : openExisting,
            openReparsePoint, 0);
        try
        {
            if (handle.IsInvalid || !SameIdentity(inspected.Identity, InspectHandle(handle, directory: false)))
                throw new IOException("The local file could not be opened with a verified identity.");
            return new FileStream(handle, exclusiveLease ? FileAccess.ReadWrite : FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static bool SameIdentity(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    public static bool Overlaps(string first, string second) =>
        SameIdentity(first, second) ||
        first.StartsWith(second.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ||
        second.StartsWith(first.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string path)
    {
        // Исключить UNC, пространства имен устройств и относительные пути дисков. Отклонять
        // компоненты, которые Windows может переинтерпретировать вместо использования буквально.
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('\\' or '/') || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("A fully qualified local drive path is required.");
        foreach (string component in path[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (component is "." or "..")
                continue;
            if (component.EndsWith('.') || component.EndsWith(' ') ||
                component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || IsDeviceName(component))
                throw new IOException("An ambiguous local path is not supported.");
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool IsDeviceName(string component)
    {
        string stem = component.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3]);
    }

    private static HostPath Inspect(string path, bool directory)
    {
        if (!directory && Path.EndsInDirectorySeparator(path))
            throw new IOException("A local file path is required.");
        string fullPath = Normalize(path);
        string root = Path.GetPathRoot(fullPath)!;
        string[] components = fullPath[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (!directory && components.Length == 0)
            throw new IOException("A local file path is required.");

        string identity = InspectExisting(root, directory: true) ??
            throw new IOException("The local volume could not be verified.");
        // Обычный корень диска должен разрешаться в корень локального тома.
        // Замененный или иным образом перенаправленный диск не принимается.
        if (!identity.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) ||
            !identity.EndsWith('}') || identity[4..].Contains('\\'))
            throw new IOException("A redirected volume is not supported.");

        string current = root;
        bool missing = false;
        for (int i = 0; i < components.Length; i++)
        {
            current = Path.Combine(current, components[i]);
            identity += "\\" + components[i];
            if (missing)
                continue;
            string? observed = InspectExisting(current, directory || i < components.Length - 1);
            if (observed is null)
            {
                missing = true;
                continue;
            }
            // Это также отклоняет короткие имена и любые другие неподтвержденные псевдонимы.
            if (!SameIdentity(observed, identity))
                throw new IOException("A local path alias is not supported.");
            identity = observed;
        }
        return new(fullPath, identity);
    }

    private static string? InspectExisting(string path, bool directory)
    {
        const uint shareAll = 1 | 2 | 4;
        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        const uint backupSemantics = 0x02000000;
        using var handle = CreateFile(path, 0, shareAll, 0, openExisting, openReparsePoint | backupSemantics, 0);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 2 or 3)
                return null;
            throw new IOException("The local path could not be verified.");
        }
        return InspectHandle(handle, directory);
    }

    private static string InspectHandle(SafeFileHandle handle, bool directory)
    {
        if (!GetFileInformationByHandle(handle, out var information) ||
            information.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            information.Attributes.HasFlag(FileAttributes.Device) ||
            information.Attributes.HasFlag(FileAttributes.Directory) != directory ||
            (!directory && information.NumberOfLinks != 1))
            throw new IOException("The local path is not an ordinary directory or file.");

        // FILE_NAME_NORMALIZED | VOLUME_NAME_GUID производит стабильную идентичность тома
        // независимо от орфографии буквенных обозначений DOS.
        const uint volumeNameGuid = 1;
        var buffer = new StringBuilder(512);
        uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, volumeNameGuid);
        if (length >= buffer.Capacity && length < 32768)
        {
            buffer.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, volumeNameGuid);
        }
        if (length == 0 || length >= buffer.Capacity)
            throw new IOException("The local path identity could not be verified.");
        return buffer.ToString().TrimEnd('\\');
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
        nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder filePath,
        uint filePathLength, uint flags);
}
