using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Laywerty.Core.Dictionaries;

internal static class DictionaryCache
{
    private const uint Magic = 0x51574246;
    // Формат .NET использует контрольные отпечатки SHA-256 исходных данных и кэша и намеренно отличается от
    // формата версии 2 оригинального проекта.
    private const uint Version = 3;
    private const int FingerprintSize = 32;
    private const int MetadataSize = 5 * sizeof(uint) + FingerprintSize;
    private const int HeaderSize = MetadataSize + FingerprintSize;

    public static BloomFilter GetOrBuild(string[] words, string? directory, string fileName)
    {
        var bloom = new BloomFilter(words.Length, falsePositiveRate: 0.005);
        if (string.IsNullOrWhiteSpace(directory))
        {
            Populate(bloom, words);
            return bloom;
        }

        // Все ожидаемые размерности выводятся из реального списка слов. Сохранённый заголовок никогда не
        // должен определять размеры выделения или итерации.
        Span<byte> metadata = stackalloc byte[MetadataSize];
        BinaryPrimitives.WriteUInt32LittleEndian(metadata, Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata[4..], Version);
        BinaryPrimitives.WriteInt32LittleEndian(metadata[8..], bloom.BitCount);
        BinaryPrimitives.WriteInt32LittleEndian(metadata[12..], bloom.HashCount);
        BinaryPrimitives.WriteInt32LittleEndian(metadata[16..], bloom.Bits.Length);
        Fingerprint(words).CopyTo(metadata[20..]);

        string path = Path.Combine(directory, fileName);
        if (!TryLoad(path, bloom, metadata))
        {
            Populate(bloom, words);
            TrySave(directory, path, bloom, metadata);
        }

        return bloom;
    }

    private static void Populate(BloomFilter bloom, string[] words)
    {
        foreach (string word in words)
        {
            bloom.Add(word);
        }
    }

    private static byte[] Fingerprint(string[] words)
    {
        // TextReader предоставляет текст вместо сырых байтов файла. Вычислить отпечаток нормализованного
        // отсортированного источника, включая разделители между словами.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[256];
        foreach (string word in words)
        {
            int length = Encoding.UTF8.GetByteCount(word);
            Span<byte> bytes = length < buffer.Length ? buffer[..(length + 1)] : new byte[length + 1];
            Encoding.UTF8.GetBytes(word, bytes);
            bytes[length] = (byte)'\n';
            hash.AppendData(bytes);
        }

        return hash.GetHashAndReset();
    }

    private static bool TryLoad(string path, BloomFilter bloom, ReadOnlySpan<byte> metadata)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            int payloadSize = bloom.Bits.Length * sizeof(ulong);
            if (stream.Length != HeaderSize + (long)payloadSize)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[HeaderSize];
            stream.ReadExactly(header);
            if (!header[..MetadataSize].SequenceEqual(metadata))
            {
                return false;
            }

            var payload = new byte[payloadSize];
            stream.ReadExactly(payload);
            if (stream.ReadByte() != -1 || !header[MetadataSize..].SequenceEqual(FingerprintCache(metadata, payload)))
            {
                return false;
            }

            // Публиковать биты только после полной проверки всего кэша.
            for (int i = 0; i < bloom.Bits.Length; i++)
            {
                bloom.Bits[i] = BinaryPrimitives.ReadUInt64LittleEndian(payload.AsSpan(i * sizeof(ulong)));
            }

            return true;
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            return false;
        }
    }

    private static void TrySave(string directory, string path, BloomFilter bloom, ReadOnlySpan<byte> metadata)
    {
        string? temporaryPath = null;
        try
        {
            Directory.CreateDirectory(directory);
            var payload = new byte[bloom.Bits.Length * sizeof(ulong)];
            for (int i = 0; i < bloom.Bits.Length; i++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(i * sizeof(ulong)), bloom.Bits[i]);
            }

            // Запись в отдельный файл в той же директории, затем атомарная замена. Параллельные загрузки
            // никогда не наблюдают частичного кэша.
            string candidatePath = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(candidatePath, FileMode.CreateNew, FileAccess.Write))
            {
                temporaryPath = candidatePath;
                stream.Write(metadata);
                stream.Write(FingerprintCache(metadata, payload));
                stream.Write(payload);
            }

            File.Move(temporaryPath, path, overwrite: true);
            temporaryPath = null;
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            // Кэш является опциональным; фильтр в памяти уже построен.
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception) when (IsCacheError(exception))
                {
                    // Попытка очистки после неудачной записи.
                }
            }
        }
    }

    private static bool IsCacheError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static byte[] FingerprintCache(ReadOnlySpan<byte> metadata, ReadOnlySpan<byte> payload)
    {
        // Привязка бит к их источнику и размерности, а также проверка самого полезного содержания, чтобы
        // скопированный контрольный сумма и полезное содержание не прошли.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(metadata);
        hash.AppendData(payload);
        return hash.GetHashAndReset();
    }
}
