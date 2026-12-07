using System.Text.Json;
using System.Text.Json.Serialization;

namespace Laywerty.Core.Settings;

/// <summary>
/// Версионированные локальные снимки JSON. При отсутствии файла используются значения по умолчанию;
/// некорректные файлы и неподдерживаемые версии отклоняются даже при сохранении. Вызывающая сторона отвечает
/// за восстановление и порядок сохранения.
/// </summary>
public sealed class SettingsStore
{
    public const int CurrentFormatVersion = 1;

    private sealed record Document(
        [property: JsonRequired] int FormatVersion,
        [property: JsonRequired] SwitcherSettings Settings);

    internal sealed class ThemeConverter : JsonConverter<ThemePreference>
    {
        public override ThemePreference Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("Invalid theme preference.");

            return reader.GetString() switch
            {
                "system" => ThemePreference.System,
                "light" => ThemePreference.Light,
                "dark" => ThemePreference.Dark,
                _ => throw new JsonException("Invalid theme preference.")
            };
        }

        public override void Write(Utf8JsonWriter writer, ThemePreference value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value switch
            {
                ThemePreference.System => "system",
                ThemePreference.Light => "light",
                ThemePreference.Dark => "dark",
                _ => throw new JsonException("Invalid theme preference.")
            });
        }
    }

    internal sealed class ExplicitOffsetConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("Invalid timestamp.");

            string timestamp = reader.GetString()!;
            // Встроенный компонент чтения принимает также локальные даты и время. Требуем явный маркер UTC
            // или знак смещения после даты.
            if (timestamp.Length <= 11 || timestamp[10] != 'T' ||
                (!timestamp.EndsWith('Z') && !timestamp.AsSpan(11).ContainsAny('+', '-')) ||
                !reader.TryGetDateTimeOffset(out DateTimeOffset result))
                throw new JsonException("Invalid timestamp or missing UTC offset.");

            return result;
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        Converters = { new ThemeConverter(), new ExplicitOffsetConverter(),
            new JsonStringEnumConverter<InterfaceLanguage>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    private readonly string path;
    private readonly Dictionary<string, ApplicationProfile> defaultProfiles;

    public SettingsStore(string path) : this(path, null)
    {
    }

    public SettingsStore(string path, IReadOnlyDictionary<string, ApplicationProfile>? defaultProfiles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.path = Path.GetFullPath(path);
        this.defaultProfiles = defaultProfiles is null
            ? new(StringComparer.Ordinal)
            : new(defaultProfiles, StringComparer.Ordinal);
    }

    public SwitcherSettings Load()
    {
        if (ReadExisting() is { } existing)
            return existing;

        var settings = new SwitcherSettings { AppProfiles = defaultProfiles };
        settings.Validate();
        return settings;
    }

    /// <summary>
    /// Независимая копия <paramref name="settings"/>, полученная через контракт хранения. Единственный общий
    /// с исходным объектом экземпляр — <see cref="Statistics"/>.
    /// </summary>
    public static SwitcherSettings DetachedCopy(SwitcherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var json = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions);
        var clone = JsonSerializer.Deserialize<SwitcherSettings>(json, JsonOptions)
            ?? throw new InvalidDataException("Settings document has no settings.");
        clone.Statistics = settings.Statistics;
        return clone;
    }

    public void Save(SwitcherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        // Никогда не заменяйте поврежденный файл или документ, записанный более новой версией,
        // значениями по умолчанию (даже если вызывающая сторона не пыталась загрузить его первым).
        ReadExisting();

        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string candidatePath = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        string? temporaryPath = null;
        try
        {
            using (var stream = new FileStream(candidatePath, FileMode.CreateNew, FileAccess.Write))
            {
                temporaryPath = candidatePath;
                JsonSerializer.Serialize(stream, new Document(CurrentFormatVersion, settings), JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite: true);
            temporaryPath = null;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Сохраняем исходную ошибку сохранения.
                }
            }
        }
    }

    private SwitcherSettings? ReadExisting()
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        using (stream)
        {
            try
            {
                using var json = JsonDocument.Parse(stream);
                var root = json.RootElement;
                int formatVersion = ReadFormatVersion(root);
                if (formatVersion != CurrentFormatVersion)
                    throw new NotSupportedException($"Settings format version {formatVersion} is not supported.");

                var document = root.Deserialize<Document>(JsonOptions);
                if (document?.Settings is not { } settings)
                    throw new InvalidDataException("Settings document has no settings.");

                settings.Validate();
                return settings;
            }
            catch (JsonException)
            {
                // Пути в ошибках JSON могут содержать пользовательские ключи словарей.
                throw new InvalidDataException("Settings document contains invalid JSON or fields.");
            }
        }
    }

    private static int ReadFormatVersion(JsonElement root)
    {
        JsonElement version = default;
        if (root.ValueKind == JsonValueKind.Object)
        {
            try
            {
                // Декодируем все имена свойств внешнего объекта перед определением версии. JsonDocument
                // выполняет разбор лениво и может завершиться ошибкой при декодировании экранированного
                // имени.
                foreach (JsonProperty property in root.EnumerateObject())
                {
                    if (property.Name == "formatVersion")
                        version = property.Value;
                }
            }
            catch (InvalidOperationException)
            {
                throw new JsonException("Invalid JSON property name.");
            }
        }

        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int formatVersion))
            throw new InvalidDataException("Settings document has no valid format version.");

        return formatVersion;
    }
}
