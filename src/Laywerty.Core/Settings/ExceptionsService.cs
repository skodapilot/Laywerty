using System.Globalization;
using System.Text;
using Laywerty.Core.Detection;

namespace Laywerty.Core.Settings;

/// <summary>Явные исключения слов, профили приложений и ограниченные пары обученных исключений.</summary>
public sealed class ExceptionsService(SwitcherSettings settings)
{
    public const int MaxAutoLearnedEntries = 1000;

    public static bool IsValidException(string? word)
    {
        if (word is null)
            return false;

        string trimmed = word.Trim();
        return SwitcherSettings.IsWellFormedText(trimmed) &&
            new StringInfo(trimmed).LengthInTextElements is >= 2 and <= 20 &&
            trimmed.IndexOfAny(['=', '%', '/', '\\', '\0']) < 0 &&
            trimmed.EnumerateRunes().Any(Rune.IsLetter);
    }

    public bool AddWordException(string word)
    {
        string normalized = SwitcherSettings.NormalizeWord(word);
        if (!IsValidException(normalized))
            return false;

        settings.WordExceptions.Add(normalized);
        return true;
    }

    public void RemoveWordException(string word) => settings.WordExceptions.Remove(SwitcherSettings.NormalizeWord(word));

    public bool IsWordExcepted(string word) => settings.WordExceptions.Contains(SwitcherSettings.NormalizeWord(word));

    public ApplicationProfile? ProfileFor(string appId) => settings.AppProfiles.GetValueOrDefault(appId);
    public CorrectionMode ModeFor(string appId) => ProfileFor(appId)?.Mode ?? CorrectionMode.Inherit;

    public bool BlocksAutoSwitch(string appId) => ProfileFor(appId)?.BlockAutoSwitch ?? false;
    public bool BlocksInstantCorrection(string appId) => ProfileFor(appId)?.BlockInstantCorrection ?? false;
    public bool BlocksHotkeys(string appId) => ProfileFor(appId)?.BlockHotkeys ?? false;

    public void SetProfile(string appId, ApplicationProfile profile)
    {
        if (!SwitcherSettings.IsValidIdentifier(appId))
            throw new ArgumentException("An application identifier is required.", nameof(appId));
        ArgumentNullException.ThrowIfNull(profile);
        if (!Enum.IsDefined(profile.Mode))
            throw new ArgumentOutOfRangeException(nameof(profile), "Invalid correction mode.");

        if (profile.IsEmpty)
            settings.AppProfiles.Remove(appId);
        else
            settings.AppProfiles[appId] = profile;
    }

    public void RemoveProfiles(IEnumerable<string> appIds)
    {
        foreach (string appId in appIds)
            settings.AppProfiles.Remove(appId);
    }

    public void AddAppException(string appId)
    {
        var profile = ProfileFor(appId) ?? new ApplicationProfile();
        SetProfile(appId, profile with { BlockAutoSwitch = true });
    }

    public void RemoveAppException(string appId)
    {
        if (ProfileFor(appId) is { } profile)
            SetProfile(appId, profile with { BlockAutoSwitch = false });
    }

    /// <summary>Возвращает false для недопустимой пары или нового ключа, когда хранилище заполнено.</summary>
    public bool LearnException(string original, string corrected)
    {
        if (!IsValidLearnedPair(original, corrected))
            return false;

        string key = original.ToLowerInvariant();
        if (!settings.AutoLearned.ContainsKey(key) && settings.AutoLearned.Count >= MaxAutoLearnedEntries)
            return false;

        settings.AutoLearned[key] = corrected.ToLowerInvariant();
        return true;
    }

    public bool IsAutoLearned(string word) => settings.AutoLearned.ContainsKey(word.ToLowerInvariant());

    public void RemoveAutoLearned(string word) => settings.AutoLearned.Remove(word.ToLowerInvariant());

    internal static bool IsValidLearnedPair(string? original, string? corrected) =>
        IsValidLearnedWord(original) && IsValidLearnedWord(corrected);

    private static bool IsValidLearnedWord(string? word) =>
        !string.IsNullOrWhiteSpace(word) && SwitcherSettings.IsWellFormedText(word) &&
        new StringInfo(word).LengthInTextElements <= 100 && !word.Contains('\0');
}
