using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Laywerty.Core.Dictionaries;

namespace Laywerty;

internal sealed class HostOptions
{
    private readonly HostPath data;
    private readonly HostPath dictionaries;

    private HostOptions(HostPath data, HostPath dictionaries, CultureInfo culture, bool isIsolated,
        bool enableSystemInput, bool usesStandardDictionaryLocation, string? packagedDictionaryDirectory)
    {
        this.data = data;
        this.dictionaries = dictionaries;
        Culture = culture;
        IsIsolated = isIsolated;
        EnableSystemInput = enableSystemInput;
        UsesStandardDictionaryLocation = usesStandardDictionaryLocation;
        PackagedDictionaryDirectory = packagedDictionaryDirectory;
    }

    public string DataDirectory => data.FullPath;
    public string DictionaryDirectory => dictionaries.FullPath;
    public CultureInfo Culture { get; }
    public bool IsIsolated { get; }
    public bool UsesStandardDictionaryLocation { get; }
    public string? PackagedDictionaryDirectory { get; }

    /// <summary>Системный фоновый ввод: включен, если не указан --no-system-input; когда оба переключателя
    /// заданы, побеждает последний.</summary>
    public bool EnableSystemInput { get; }

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osoTEC", "Laywerty");

    // Явные корневые данные получают свою собственную блокировку и не могут использовать реальную точку
    // запуска.
    public string InstanceName => IsIsolated
        ? "Data-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.Identity.ToUpperInvariant())))
        : "Desktop";

    public static HostOptions Parse(string[] args)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "Dictionaries");
        string installedDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Laywerty");
        bool installed = string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            installedDirectory, StringComparison.OrdinalIgnoreCase);
        return Parse(args, DefaultDataDirectory, directory, installed);
    }

    internal static HostOptions Parse(string[] args, string defaultDataDirectory, string? packagedDictionaries = null,
        bool installed = true)
    {
        // Цикл пар ниже предполагает, что каждый токен имеет значение; заранее проверьте
        // логические переключатели, чтобы они никогда не потребляли следующий токен.
        bool enableSystemInput = true;
        var tokens = new List<string>(args.Length);
        foreach (string arg in args)
        {
            if (arg == "--system-input")
                enableSystemInput = true;
            else if (arg == "--no-system-input")
                enableSystemInput = false;
            else
                tokens.Add(arg);
        }

        string? data = null;
        string? dictionaries = null;
        CultureInfo? culture = null;
        for (int i = 0; i < tokens.Count; i += 2)
        {
            if (i + 1 == tokens.Count)
                throw new ArgumentException("Missing startup option value.");

            string value = tokens[i + 1];
            switch (tokens[i])
            {
                case "--data-directory" when data is null:
                    data = HostPath.Normalize(value);
                    break;
                case "--dictionary-directory" when dictionaries is null:
                    dictionaries = HostPath.Normalize(value);
                    break;
                case "--culture" when culture is null:
                    culture = CultureInfo.GetCultureInfo(value);
                    if (culture.TwoLetterISOLanguageName is not ("en" or "ru"))
                        throw new ArgumentException("Unsupported UI culture.");
                    break;
                default:
                    throw new ArgumentException("Unknown or repeated startup option.");
            }
        }

        string defaultData = HostPath.Normalize(defaultDataDirectory);
        bool isolated = data is not null;
        string dataPath = data ?? defaultData;
        string dictionaryPath = dictionaries ?? Path.Combine(dataPath, "Dictionaries");
        bool packaged = !isolated && dictionaries is null && packagedDictionaries is not null &&
            !File.Exists(Path.Combine(dictionaryPath, DictionaryPack.BaseFileName)) &&
            !Directory.Exists(Path.Combine(dictionaryPath, DictionaryPack.BaseFileName)) &&
            File.Exists(Path.Combine(packagedDictionaries, DictionaryPack.BaseFileName));
        if (packaged)
            dictionaryPath = packagedDictionaries!;
        if (isolated && (HostPath.Overlaps(dataPath, defaultData) || HostPath.Overlaps(dictionaryPath, defaultData)))
            throw new ArgumentException("Isolated directories cannot overlap the default data directory.");

        // Изолированное разбор не проверяет реальный корневой каталог приложения пользователя.
        // Выведите его потенциальную идентичность из проверенного родителя.
        var checkedData = HostPath.InspectDirectory(dataPath);
        var checkedDictionaries = HostPath.InspectDirectory(dictionaryPath);
        if (isolated)
        {
            var defaultParent = HostPath.InspectDirectory(Path.GetDirectoryName(defaultData)!);
            string defaultIdentity = defaultParent.Identity + "\\" + Path.GetFileName(defaultData);
            if (HostPath.Overlaps(checkedData.Identity, defaultIdentity) ||
                HostPath.Overlaps(checkedDictionaries.Identity, defaultIdentity))
                throw new ArgumentException("Isolated directories cannot overlap the default data directory.");
        }
        bool standardLocation = !isolated &&
            (packaged && installed || string.Equals(checkedDictionaries.FullPath,
                Path.Combine(checkedData.FullPath, "Dictionaries"), StringComparison.OrdinalIgnoreCase));
        return new(checkedData, checkedDictionaries, culture ?? CultureInfo.CurrentUICulture, isolated,
            enableSystemInput, standardLocation, packagedDictionaries);
    }

    public void VerifyDirectories()
    {
        if (!HostPath.SameIdentity(HostPath.InspectDirectory(DataDirectory).Identity, data.Identity) ||
            !HostPath.SameIdentity(HostPath.InspectDirectory(DictionaryDirectory).Identity, dictionaries.Identity))
            throw new IOException("The host directory identity changed.");
    }
}
