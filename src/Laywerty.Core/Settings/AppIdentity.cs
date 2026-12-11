namespace Laywerty.Core.Settings;

/// <summary>
/// Идентификатор приложения Windows для настроек, которые применяются к отдельной программе:
/// имя исполняемого файла без пути в нижнем регистре, например <c>notepad.exe</c>.
/// Правило описано в docs/architecture/application-identity.md.
/// </summary>
public static class AppIdentity
{
    private const string DefaultExtension = ".exe";

    /// <summary>
    /// Приводит введённое имя, путь или имя процесса к идентификатору приложения.
    /// Возвращает null, если в значении нет имени файла.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (value is null)
            return null;
        string name = value.Trim().Trim('"').Trim();
        name = name[(name.LastIndexOfAny(['\\', '/']) + 1)..].Trim();
        if (name.Length == 0 || name.Trim('.').Length == 0)
            return null;
        // Имена файлов Windows не различают регистр.
        name = name.ToLowerInvariant();
        if (!name.Contains('.'))
            name += DefaultExtension;
        return SwitcherSettings.IsValidIdentifier(name) ? name : null;
    }
}
