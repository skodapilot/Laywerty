using System.Security.Cryptography;

namespace Laywerty.Windows.Updates;

/// <summary>
/// Проверенный пакет на момент подготовки. Подписанные оболочка и файл должны быть
/// повторно проверены установщиком перед тем, как он будет использовать пакет.
/// </summary>
public sealed class StagedUpdate
{
    internal StagedUpdate(string packagePath, VerifiedUpdateManifest release)
    {
        PackagePath = packagePath;
        Release = release;
    }

    public string PackagePath { get; }
    public VerifiedUpdateManifest Release { get; }
}

public sealed class UpdateStager
{
    private readonly string stagingDirectory;
    private const int BufferSize = 64 * 1024;

    /// <summary>
    /// Хост предоставляет существующий закрытый каталог подготовки пакета отдельно от установки. Каталог и
    /// его родительские каталоги не должны быть точками повторной обработки.
    /// </summary>
    public UpdateStager(string stagingDirectory)
    {
        if (!Path.IsPathFullyQualified(stagingDirectory))
            throw new ArgumentException("An absolute staging directory is required.", nameof(stagingDirectory));
        this.stagingDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingDirectory));
        ValidateDirectory();
    }

    /// <summary>
    /// Повторная проверка подписанного размера и хэша с начала независимо открытого
    /// потока пакета. Оставляет поток открытым в конце файла; вызывающий объект владеет им.
    /// </summary>
    public static Task VerifyPackageAsync(VerifiedUpdateManifest release, Stream package, CancellationToken cancellationToken = default)
        => CopyAndVerifyAsync(release, package, null, cancellationToken);

    internal async Task<StagedUpdate> StageAsync(VerifiedUpdateManifest release, Stream package, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateDirectory();
        string packagePath = Path.Combine(stagingDirectory, $"{Guid.NewGuid():N}.msi");
        bool created = false;
        try
        {
            await using (var target = new FileStream(packagePath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                await CopyAndVerifyAsync(release, package, target, cancellationToken).ConfigureAwait(false);
                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new StagedUpdate(packagePath, release);
        }
        catch
        {
            if (created)
                File.Delete(packagePath);
            throw;
        }
    }

    private void ValidateDirectory()
    {
        var directory = new DirectoryInfo(stagingDirectory);
        if (!directory.Exists || directory.Parent is null)
            throw new IOException("A dedicated staging directory must already exist.");
        for (DirectoryInfo? ancestor = directory; ancestor is not null; ancestor = ancestor.Parent)
        {
            if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The staging path must not contain reparse points.");
        }
    }

    private static async Task CopyAndVerifyAsync(VerifiedUpdateManifest release, Stream package,
        Stream? destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(package);
        if (!package.CanRead || (package.CanSeek && package.Position != 0))
            throw new InvalidDataException("The update package must be readable from its beginning.");
        var manifest = release.Manifest;
        long remaining = manifest.Size;
        var buffer = new byte[BufferSize];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Чтение до одного байта после подписанной длины, чтобы отличить точный от переполненного потока.
            int count = await package.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining + 1)),
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0)
                break;
            if (count > remaining)
                throw new InvalidDataException("Update package exceeds its signed size.");

            remaining -= count;
            hash.AppendData(buffer, 0, count);
            if (destination is not null)
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
        }

        if (remaining != 0)
            throw new InvalidDataException("Update package is shorter than its signed size.");
        if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(manifest.Sha256)))
            throw new InvalidDataException("Update package SHA-256 does not match the signed digest.");
        cancellationToken.ThrowIfCancellationRequested();
    }
}
