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
        string settingsPath = HostPath.InspectFile(Path.Combine(options.DataDirectory, SettingsName)).FullPath;
        var store = new SettingsStore(settingsPath);
        string manualPath = HostPath.InspectFile(Path.Combine(options.DataDirectory, LearnedWordsName)).FullPath;
        string frequencyPath = HostPath.InspectFile(Path.Combine(options.DataDirectory, FrequencyName)).FullPath;
        var settings = store.Load();
        if (!File.Exists(settingsPath))
            settings.IsLearningEnabled = false;
        using var basePack = File.OpenRead(HostPath.InspectFile(
            Path.Combine(options.DictionaryDirectory, DictionaryPack.BaseFileName)).FullPath);
        var dictionary = DictionaryPack.LoadBase(basePack);

        var manual = new LearnedWordsStore(settings, dictionary, manualPath);
        var personal = new PersonalFrequencyStore(settings, dictionary, manual, frequencyPath);
        var owner = new SettingsOwner(settings, dictionary, manual, personal, clock, store,
            LoadTypoCorrector(options, dictionary));
        return Task.FromResult(owner);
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

}
