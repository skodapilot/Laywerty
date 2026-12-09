using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Laywerty.Core.Personalization;

namespace Laywerty.Core.Settings;

/// <summary>
/// Создает и восстанавливает явно авторизованные портативные резервные копии на живых
/// настройках владельца и хранилище Mechanism A. Владелец сериализует доступ и явно сохраняет
/// оба локальных хранилища после успешного импорта. Этот сервис не выполняет I/O.
/// </summary>
public sealed class SettingsBackupService(SwitcherSettings settings, LearnedWordsStore learnedWords)
{
    public const int CurrentFormatVersion = 1;
    private const int MaxUpstreamWordExceptions = 10_000;
    private const int MaxUpstreamApplicationEntries = 2_000;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        Converters = { new SettingsStore.ThemeConverter(), new SettingsStore.ExplicitOffsetConverter() }
    };

    public string Export(DateTimeOffset createdAt)
    {
        settings.Validate();
        var backup = SettingsBackup.Capture(settings, learnedWords.GetSnapshot(), createdAt);
        Validate(backup);
        return JsonSerializer.Serialize(backup, JsonOptions);
    }

    /// <summary>Импортирует оригинальные байты JSON в UTF-8 без потери при декодировании некорректного
    /// текста.</summary>
    public BackupImportResult Import(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            return Import(StrictUtf8.GetString(utf8Json));
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("Invalid backup Unicode.");
        }
    }

    public BackupImportResult Import(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            if (!SwitcherSettings.IsWellFormedText(json))
                throw new InvalidDataException("Invalid backup Unicode.");

            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            ValidateJsonStrings(root);
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("formatVersion", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int formatVersion))
                throw new InvalidDataException("Invalid backup format version.");
            if (formatVersion != CurrentFormatVersion)
                throw new NotSupportedException("Unsupported backup format version.");

            if (!root.TryGetProperty("platform", out var platform))
                return ImportUpstream(root.Deserialize<UpstreamSettingsBackup>(JsonOptions)!);
            if (platform.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Invalid backup platform.");
            if (platform.GetString() != "windows")
                throw new NotSupportedException("Unsupported backup platform.");

            var backup = root.Deserialize<SettingsBackup>(JsonOptions)!;
            var words = Validate(backup);
            Apply(backup, words);
            return new BackupImportResult(BackupSource.Windows, backup.CreatedAt, []);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            // Диагностика парсера может содержать идентификаторы или текст, созданные пользователем.
            throw new InvalidDataException("Invalid backup JSON or fields.");
        }
    }

    private LearnedWordsSnapshot Validate(SettingsBackup backup)
    {
        if (backup.Preferences.IslandInTerminalsEnabled is null ||
            backup.WordExceptions.Distinct(StringComparer.Ordinal).Count() != backup.WordExceptions.Length ||
            backup.AppProfiles.Values.Any(profile => profile is null) ||
            backup.GameModeDeniedApps.Distinct(StringComparer.Ordinal).Count() != backup.GameModeDeniedApps.Length)
            throw new InvalidDataException("Invalid backup preferences or collections.");

        // Проверить полную результирующую модель, включая локальные значения назначения,
        // которые резервная копия не может предоставить или изменить.
        var candidate = new SwitcherSettings
        {
            IsRuntimeEnabled = settings.IsRuntimeEnabled,
            IsAutoStartEnabled = settings.IsAutoStartEnabled,
            UpdatesAutoCheck = settings.UpdatesAutoCheck,
            UpdatesAutoInstall = settings.UpdatesAutoInstall,
            UpdatesPromptSeen = settings.UpdatesPromptSeen,
            UpdatesLastCheckAt = settings.UpdatesLastCheckAt,
            UpdatesLastFailureAt = settings.UpdatesLastFailureAt,
            UpdatesLastSeenBuild = settings.UpdatesLastSeenBuild,
            UpdatesFeedUrl = settings.UpdatesFeedUrl
        };
        backup.ApplyTo(candidate);
        candidate.Validate();
        return new LearnedWordsSnapshot(backup.LearnedWords);
    }

    private void Apply(SettingsBackup backup, LearnedWordsSnapshot words, bool restoreStatistics = true)
    {
        // Как проекция настроек, так и снимок уже были проверены.
        // RestoreSnapshot безусловен, даже когда обучение отключено.
        backup.ApplyTo(settings, restoreStatistics);
        learnedWords.RestoreSnapshot(words);
    }

    private BackupImportResult ImportUpstream(UpstreamSettingsBackup source)
    {
        // Эти ограничения формата передачи применяются только к исходному источнику,
        // а не к допустимым локальным настройкам Windows или сохраненным идентификаторам Windows.
        if (source.WordExceptions.Length > MaxUpstreamWordExceptions ||
            source.AppProfiles.Count > MaxUpstreamApplicationEntries ||
            source.ManualLayoutOverrides.Count > MaxUpstreamApplicationEntries ||
            source.RememberedLayouts.Count > MaxUpstreamApplicationEntries ||
            source.LearnedWords.Length > LearnedWordsStore.Capacity)
            throw new InvalidDataException("Invalid upstream collection bounds.");

        if (!source.AppProfiles.Keys.Concat(source.ManualLayoutOverrides.Keys)
                .Concat(source.RememberedLayouts.Keys).All(IsValidBundleId))
            throw new InvalidDataException("Invalid upstream identifiers.");

        // Проектировать весь источник (включая поля, которые мы отбросим) и проверить его
        // перед заменой выборов специфичных для Windows назначения.
        settings.Validate();
        var local = SettingsBackup.Capture(settings, learnedWords.GetSnapshot(),
            DateTimeOffset.FromUnixTimeSeconds(source.CreatedAt));
        var importedWords = source.LearnedWords.Select(ConvertUpstreamWord).ToArray();
        var backup = local with
        {
            Preferences = source.Preferences with
            {
                IslandInTerminalsEnabled = source.Preferences.IslandInTerminalsEnabled ?? settings.IsIslandInTerminalsEnabled,
                TypoCorrectionEnabled = source.Preferences.TypoCorrectionEnabled ?? settings.IsTypoCorrectionEnabled,
                UseTechnicalVocabulary = source.Preferences.UseTechnicalVocabulary ?? settings.UseTechnicalVocabulary,
                UseSpellingEvidence = source.Preferences.UseSpellingEvidence ?? settings.UseSpellingEvidence
            },
            WordExceptions = source.WordExceptions,
            AppProfiles = source.AppProfiles,
            AutoLearned = source.AutoLearned,
            PerAppLayoutEnabled = source.PerAppLayoutEnabled,
            ManualLayoutOverrides = source.ManualLayoutOverrides,
            RememberedLayouts = source.RememberedLayouts,
            LearnedWords = importedWords,
            // Срок действия более ранних версий принимается и удаляется.
            ResumeAt = null
        };
        Validate(backup);

        var incompatible = ImmutableArray.CreateBuilder<IncompatibleBackupIdentifier>();
        AddIdentifiers(incompatible, BackupIdentifierKind.AppProfile, source.AppProfiles.Keys);
        AddIdentifiers(incompatible, BackupIdentifierKind.ActiveLayout, source.Preferences.ActiveLayoutIds);
        AddIdentifiers(incompatible, BackupIdentifierKind.ManualLayoutApplication, source.ManualLayoutOverrides.Keys);
        AddIdentifiers(incompatible, BackupIdentifierKind.ManualLayout, source.ManualLayoutOverrides.Values);
        AddIdentifiers(incompatible, BackupIdentifierKind.RememberedLayoutApplication, source.RememberedLayouts.Keys);
        AddIdentifiers(incompatible, BackupIdentifierKind.RememberedLayout, source.RememberedLayouts.Values);
        AddIdentifiers(incompatible, BackupIdentifierKind.LearnedWordOriginApp,
            importedWords.Where(entry => entry.OriginApp is not null).Select(entry => entry.OriginApp!));

        var portable = backup with
        {
            Preferences = backup.Preferences with { ActiveLayoutIds = local.Preferences.ActiveLayoutIds },
            AppProfiles = local.AppProfiles,
            ManualLayoutOverrides = local.ManualLayoutOverrides,
            RememberedLayouts = local.RememberedLayouts,
            LearnedWords = importedWords.Select(entry => entry with { OriginApp = null }).ToArray()
        };
        var words = Validate(portable);
        var result = new BackupImportResult(BackupSource.UpstreamV1, portable.CreatedAt, incompatible.ToImmutable());
        Apply(portable, words, restoreStatistics: false);
        return result;
    }

    private static void AddIdentifiers(ImmutableArray<IncompatibleBackupIdentifier>.Builder result,
        BackupIdentifierKind kind, IEnumerable<string> identifiers)
    {
        foreach (string identifier in identifiers.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            result.Add(new IncompatibleBackupIdentifier(kind, identifier));
    }

    private static LearnedWordEntry ConvertUpstreamWord(UpstreamLearnedWord? entry)
    {
        if (entry is null || new StringInfo(entry.Word).LengthInTextElements > 100 ||
            entry.Count is < 1 or > 100 ||
            (entry.OriginApp is not null && !IsValidBundleId(entry.OriginApp)))
            throw new InvalidDataException("Invalid upstream learned word.");

        var language = entry.Lang switch
        {
            "en" => Language.English,
            "ru" => Language.Russian,
            _ => throw new InvalidDataException("Invalid upstream learned word language.")
        };
        var first = DateTimeOffset.FromUnixTimeSeconds(entry.FirstConfirmed);
        var last = DateTimeOffset.FromUnixTimeSeconds(entry.LastConfirmed);
        DateTimeOffset? promoted = entry.PromotedAt is { } timestamp
            ? DateTimeOffset.FromUnixTimeSeconds(timestamp) : null;
        if (entry.Count >= 2 && (promoted is null || promoted == last))
        {
            // Верхний уровень определяет продвижение на lastConfirmed при восстановлении старых данных,
            // даже за пределами 30 дней, а последующий экспорт записывает его явно.
            // Используйте последнее совместимое время внутри проверенного окна A;
            // остальные явные метки времени продвижения проходят строгую проверку.
            promoted = last - first > TimeSpan.FromDays(30) ? first.AddDays(30) : last;
        }
        return new LearnedWordEntry(entry.Word, language, entry.Count, first, last, entry.OriginApp, promoted);
    }

    private static bool IsValidBundleId(string? id) =>
        SwitcherSettings.IsValidIdentifier(id) && new StringInfo(id).LengthInTextElements <= 255 &&
        id.EnumerateRunes().All(rune => Rune.IsLetterOrDigit(rune) || rune.Value is '.' or '-' or '_');

    private static void ValidateJsonStrings(JsonElement value)
    {
        // JsonDocument лениво декодирует строки (включая имена свойств).
        // Принудительно декодировать даже для полей, которые будут отклонены или удалены.
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    if (!SwitcherSettings.IsWellFormedText(property.Name))
                        throw new InvalidDataException("Invalid backup Unicode.");
                    ValidateJsonStrings(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                    ValidateJsonStrings(item);
                break;
            case JsonValueKind.String:
                if (!SwitcherSettings.IsWellFormedText(value.GetString()!))
                    throw new InvalidDataException("Invalid backup Unicode.");
                break;
        }
    }
}
