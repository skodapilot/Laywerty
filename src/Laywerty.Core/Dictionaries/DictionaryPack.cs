using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Laywerty.Core.Dictionaries;

/// <summary>Проверяет и загружает словарные пакеты версии 1 с текстовым индексом версии 0.</summary>
public static class DictionaryPack
{
    private const int MiB = 1024 * 1024;
    private const int MaxArchiveSize = 32 * MiB;
    private static readonly UTF8Encoding StrictUtf8 = new(true, true);
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 16
    };

    public const string BaseFileName = "base.lwdpack";
    public const string TechnicalFileName = "technical.lwdpack";

    /// <summary>Загружает обязательный пакет двух базовых языков, не закрывая входной поток.</summary>
    public static IWordDictionary LoadBase(Stream stream)
    {
        var files = ReadFiles(stream, "language.base", 16 * MiB,
            ["en_US.txt", "ru_RU.txt", "LICENSE.txt", "sources.json"]);
        using var english = OpenText(files["en_US.txt"]);
        using var russian = OpenText(files["ru_RU.txt"]);
        var englishEvidence = new DictionaryEvidenceReader(english, Language.English);
        var russianEvidence = new DictionaryEvidenceReader(russian, Language.Russian);
        var dictionary = WordDictionary.Load(englishEvidence, russianEvidence);
        if (!englishEvidence.HasUsableWord || !russianEvidence.HasUsableWord)
            throw new InvalidDataException("Both dictionaries must contain language-appropriate words.");
        return dictionary;
    }

    /// <summary>Загружает дополнительную лексику границы слова, не закрывая входной поток.</summary>
    public static TechnicalVocabulary LoadTechnical(Stream stream)
    {
        var files = ReadFiles(stream, "technical.general", MiB,
            ["technical-en.txt", "technical-ru.txt", "technical-protected.txt", "LICENSE.txt", "sources.json"]);
        using var english = OpenText(files["technical-en.txt"]);
        using var russian = OpenText(files["technical-ru.txt"]);
        using var protectedTerms = OpenText(files["technical-protected.txt"]);
        return TechnicalVocabulary.Load(english, russian, protectedTerms);
    }

    private static Dictionary<string, byte[]> ReadFiles(Stream stream, string expectedId, int maxFileSize,
        string[] expectedFiles)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek || stream.Length > MaxArchiveSize || stream.Position != 0)
            throw new InvalidDataException("Invalid dictionary package stream.");

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        if (archive.Entries.Count != expectedFiles.Length + 1)
            throw new InvalidDataException("Invalid dictionary package file count.");
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName != "manifest.json" && !expectedFiles.Contains(entry.FullName, StringComparer.Ordinal) ||
                !entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("Invalid dictionary package file name.");
        }

        if (!entries.TryGetValue("manifest.json", out var manifestEntry))
            throw new InvalidDataException("Dictionary package manifest is missing.");
        Manifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<Manifest>(ReadEntry(manifestEntry, 128 * 1024), ManifestOptions)
                ?? throw new InvalidDataException("Invalid dictionary package manifest.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Invalid dictionary package manifest.", ex);
        }
        if (manifest.FormatVersion != 1 || manifest.IndexVersion != 0 || manifest.Id != expectedId ||
            !Version.TryParse(manifest.Version, out var version) || version.Build < 0 || version.Revision != -1 ||
            manifest.Files is null || manifest.Files.Length != expectedFiles.Length)
            throw new InvalidDataException("Unsupported dictionary package manifest.");

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long totalSize = 0;
        foreach (var file in manifest.Files)
        {
            if (file is null || file.Name is null || !expectedFiles.Contains(file.Name, StringComparer.Ordinal) ||
                !entries.TryGetValue(file.Name, out var entry) || files.ContainsKey(file.Name) ||
                entry.Length != file.Size || file.Size < 0 || file.Size > maxFileSize ||
                (totalSize += file.Size) > MaxArchiveSize)
                throw new InvalidDataException("Invalid dictionary package file metadata.");

            byte[] bytes = ReadEntry(entry, maxFileSize);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Dictionary package file checksum does not match.");
            try
            {
                StrictUtf8.GetCharCount(bytes);
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException("Invalid dictionary package text encoding.", ex);
            }
            files.Add(file.Name, bytes);
        }
        if (files["LICENSE.txt"].Length == 0 || files["sources.json"].Length == 0)
            throw new InvalidDataException("Dictionary package provenance is missing.");
        return files;
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length < 0 || entry.Length > limit)
            throw new InvalidDataException("Dictionary package entry is too large.");
        byte[] bytes = new byte[(int)entry.Length];
        using var stream = entry.Open();
        try
        {
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException("Dictionary package entry length does not match.");
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Dictionary package entry is incomplete.", ex);
        }
        return bytes;
    }

    private static StreamReader OpenText(byte[] bytes) =>
        new(new MemoryStream(bytes, writable: false), StrictUtf8, detectEncodingFromByteOrderMarks: false);

    private sealed record Manifest
    {
        public required int FormatVersion { get; init; }
        public required int IndexVersion { get; init; }
        public required string Id { get; init; }
        public required string Version { get; init; }
        public required FileMetadata[] Files { get; init; }
    }

    private sealed record FileMetadata
    {
        public required string Name { get; init; }
        public required int Size { get; init; }
        public required string Sha256 { get; init; }
    }

    // Проверяем наличие пригодной записи, но не изменяем содержимое исходного корпуса.
    private sealed class DictionaryEvidenceReader(TextReader reader, Language language) : TextReader
    {
        public bool HasUsableWord { get; private set; }

        public override string? ReadLine()
        {
            string? line = reader.ReadLine();
            if (!HasUsableWord && line is not null)
            {
                string word = line.Trim().ToLowerInvariant();
                HasUsableWord = word.Length >= 3 && (language == Language.English
                    ? word.All(character => character is >= 'a' and <= 'z')
                    : word.All(character => character is >= 'а' and <= 'я' or 'ё'));
            }
            return line;
        }
    }
}
