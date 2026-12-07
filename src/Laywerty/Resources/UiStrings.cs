using System.Globalization;
using System.Resources;
using Laywerty.Core.Settings;

namespace Laywerty.Resources;

/// <summary>Явно заданная культура интерфейса; английский — нейтральный язык по умолчанию.</summary>
public sealed class UiStrings
{
    public static ResourceManager ResourceManager { get; } =
        new("Laywerty.Resources.Strings", typeof(UiStrings).Assembly);

    private readonly CultureInfo systemCulture;

    public UiStrings(CultureInfo culture)
    {
        systemCulture = culture;
        Culture = culture;
    }

    public CultureInfo Culture { get; private set; }

    internal bool ApplyLanguage(InterfaceLanguage preference)
    {
        var next = preference switch
        {
            InterfaceLanguage.Russian => CultureInfo.GetCultureInfo("ru-RU"),
            InterfaceLanguage.English => CultureInfo.GetCultureInfo("en-US"),
            _ => systemCulture
        };
        if (Culture.Equals(next))
            return false;
        Culture = next;
        return true;
    }

    public string Get(string key) => ResourceManager.GetString(key, Culture)
        ?? throw new InvalidOperationException("Missing UI resource.");
}
