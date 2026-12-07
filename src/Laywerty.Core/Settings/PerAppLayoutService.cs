namespace Laywerty.Core.Settings;

/// <summary>
/// Платформонезависимые правила выбора раскладки. Вызывающая сторона передаёт идентификаторы приложений и
/// определённые текущие идентификаторы активных раскладок. Здесь не меняются раскладки и не выполняются
/// запросы к ОС.
/// </summary>
public sealed class PerAppLayoutService(SwitcherSettings settings)
{
    public void SetOverride(string appId, string layoutId)
    {
        if (!SwitcherSettings.IsValidIdentifier(appId))
            throw new ArgumentException("An application identifier is required.", nameof(appId));
        if (!SwitcherSettings.IsValidIdentifier(layoutId))
            throw new ArgumentException("A layout identifier is required.", nameof(layoutId));

        settings.ManualLayoutOverrides[appId] = layoutId;
    }

    public void RemoveOverride(string appId) => settings.ManualLayoutOverrides.Remove(appId);

    /// <summary>Возвращает true только тогда, когда подходящая раскладка изменила запомненный
    /// выбор.</summary>
    public bool RememberCurrentLayout(string? appId, string? layoutId, IReadOnlyCollection<string> activeLayoutIds)
    {
        if (!settings.IsPerAppLayoutEnabled || !SwitcherSettings.IsValidIdentifier(appId) ||
            !SwitcherSettings.IsValidIdentifier(layoutId) ||
            !activeLayoutIds.Contains(layoutId, StringComparer.Ordinal))
            return false;

        if (settings.RememberedLayouts.GetValueOrDefault(appId) == layoutId)
            return false;

        settings.RememberedLayouts[appId] = layoutId;
        return true;
    }

    /// <summary>Возвращает допустимое ручное переопределение, затем допустимый запомненный выбор или
    /// null.</summary>
    public string? ResolveLayout(string? appId, IReadOnlyCollection<string> activeLayoutIds)
    {
        if (!settings.IsPerAppLayoutEnabled || !SwitcherSettings.IsValidIdentifier(appId))
            return null;

        if (settings.ManualLayoutOverrides.TryGetValue(appId, out var manual) &&
            activeLayoutIds.Contains(manual, StringComparer.Ordinal))
            return manual;
        if (settings.RememberedLayouts.TryGetValue(appId, out var remembered) &&
            activeLayoutIds.Contains(remembered, StringComparer.Ordinal))
            return remembered;

        return null;
    }
}
