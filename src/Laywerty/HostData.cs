using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;

namespace Laywerty;

internal static class HostData
{
    public const string SettingsName = "settings.json";
    public const string LearnedWordsName = "learned-words.json";
    public const string FrequencyName = "personal-frequency.json";

    public static Task<SettingsOwner> LoadAsync(HostOptions options, TimeProvider? clock = null)
    {
        options.VerifyDirectories();
        bool recovered = false;
        bool sessionOnly = false;
        SettingsStore? store = null;
        var settings = LoadLocal(SettingsName, path =>
        {
            store = path is null ? null : new SettingsStore(path);
            var loaded = store?.Load() ?? new SwitcherSettings();
            if (path is null || !File.Exists(path))
                loaded.IsLearningEnabled = false;
            return loaded;
        });
        var dictionary = LoadBaseDictionary(options);
        bool hasBaseDictionary = dictionary is not null;
        dictionary ??= WordDictionary.Load(TextReader.Null, TextReader.Null);

        var manual = LoadLocal(LearnedWordsName, path => new LearnedWordsStore(settings, dictionary, path));
        var personal = LoadLocal(FrequencyName, path => new PersonalFrequencyStore(settings, dictionary, manual, path));
        var owner = new SettingsOwner(settings, dictionary, manual, personal, clock, store,
            hasBaseDictionary ? LoadTypoCorrector(options, dictionary) : null, LoadTechnicalVocabulary(options))
        {
            HasBaseDictionary = hasBaseDictionary,
            RecoveredLocalData = recovered,
            HasSessionOnlyData = sessionOnly
        };
        return Task.FromResult(owner);

        T LoadLocal<T>(string name, Func<string?, T> load)
        {
            string path = Path.Combine(options.DataDirectory, name);
            try
            {
                path = HostPath.InspectFile(path).FullPath;
                return load(path);
            }
            catch (Exception ex) when (IsLocalDataError(ex))
            {
                Console.Error.WriteLine($"Laywerty: could not load {name} ({ex.GetType().Name}).");
                if (ex is InvalidDataException or NotSupportedException)
                {
                    try
                    {
                        options.VerifyDirectories();
                        HostPath.InspectFile(path);
                        File.Move(path, $"{path}.{Guid.NewGuid():N}.recovery");
                        recovered = true;
                        return load(path);
                    }
                    catch (Exception recoveryError) when (IsLocalDataError(recoveryError))
                    {
                        Console.Error.WriteLine($"Laywerty: could not recover {name} ({recoveryError.GetType().Name}).");
                    }
                }
                sessionOnly = true;
                return load(null);
            }
        }
    }

    private static bool IsLocalDataError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static IWordDictionary? LoadBaseDictionary(HostOptions options)
    {
        var dictionary = TryLoad(options.DictionaryDirectory);
        if (dictionary is null && options.UsesStandardDictionaryLocation &&
            options.PackagedDictionaryDirectory is { } packaged)
        {
            if (!string.Equals(packaged, options.DictionaryDirectory, StringComparison.OrdinalIgnoreCase))
                dictionary = TryLoad(packaged);
        }
        return dictionary;

        static IWordDictionary? TryLoad(string directory)
        {
            try
            {
                using var stream = File.OpenRead(HostPath.InspectFile(
                    Path.Combine(directory, DictionaryPack.BaseFileName)).FullPath);
                return DictionaryPack.LoadBase(stream);
            }
            catch (Exception ex) when (IsLocalDataError(ex))
            {
                Console.Error.WriteLine($"Laywerty: could not load base dictionary ({ex.GetType().Name}).");
                return null;
            }
        }
    }

    private static TypoCorrector? LoadTypoCorrector(HostOptions options, IWordDictionary dictionary)
    {
        string directory = Path.Combine(options.DictionaryDirectory, "Spelling");
        if (!options.IsIsolated && !Directory.Exists(directory))
            directory = Path.Combine(AppContext.BaseDirectory, "Spelling");
        try
        {
            directory = HostPath.InspectDirectory(directory).FullPath;
            return new TypoCorrector(HunspellSymSpellLexicon.Load(directory, path => HostPath.InspectFile(path)), dictionary);
        }
        catch (Exception ex) when (IsLocalDataError(ex))
        {
            return null;
        }
    }

    private static TechnicalVocabulary? LoadTechnicalVocabulary(HostOptions options)
    {
        string directory = options.DictionaryDirectory;
        if (options.UsesStandardDictionaryLocation)
        {
            string personal = Path.Combine(options.DataDirectory, "Dictionaries", DictionaryPack.TechnicalFileName);
            if (File.Exists(personal) || Directory.Exists(personal))
                directory = Path.GetDirectoryName(personal)!;
        }
        string path = Path.Combine(directory, DictionaryPack.TechnicalFileName);
        if (!options.IsIsolated && !File.Exists(path) && !Directory.Exists(path))
            path = Path.Combine(AppContext.BaseDirectory, "Dictionaries", DictionaryPack.TechnicalFileName);
        try
        {
            using var stream = File.OpenRead(HostPath.InspectFile(path).FullPath);
            return DictionaryPack.LoadTechnical(stream);
        }
        catch (Exception ex) when (IsLocalDataError(ex))
        {
            return null;
        }
    }
}
