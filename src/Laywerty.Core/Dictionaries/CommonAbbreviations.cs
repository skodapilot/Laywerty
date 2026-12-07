namespace Laywerty.Core.Dictionaries;

/// <summary>Общеупотребительные сокращения, доступные независимо от дополнительных словарей.</summary>
internal static class CommonAbbreviations
{
    // Только однозначные, широко употребимые сокращения. Обычные слова и двухбуквенные
    // конфликтующие варианты остаются в общих правилах распознавания языка.
    private static readonly HashSet<string> Terms = new(StringComparer.OrdinalIgnoreCase)
    {
        "api", "cpu", "css", "csv", "dns", "ftp", "gif", "gpu", "hdd", "html", "http", "https",
        "imap", "jpeg", "jpg", "json", "pdf", "png", "smtp", "sql", "ssd", "uri", "url", "usb",
        "vpn", "wifi", "xml"
    };

    public static bool Contains(string word) => Terms.Contains(word);

    public static bool Contains(Language language, string word) =>
        language == Language.English && Contains(word);
}
