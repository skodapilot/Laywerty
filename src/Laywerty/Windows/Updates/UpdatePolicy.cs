namespace Laywerty.Windows.Updates;

public enum UpdateRequest
{
    Automatic,
    Manual
}

public sealed record UpdateCheckSchedule(bool AutomaticChecksEnabled, DateTimeOffset StartedAt,
    DateTimeOffset? LastSuccessfulCheckAt = null, DateTimeOffset? LastFailureAt = null);

public sealed record UpdateInstallationState(long? InstalledBuild, long? HighestSuccessfulBuild,
    string? Platform, Version? WindowsVersion);

public sealed record UpdateEligibility(TimeSpan? IdleTime, bool? ProtectedInput, bool? ActiveEdit, bool? GameModeActive);

public enum UpdateCheckOutcome
{
    NotDue,
    Busy,
    Available,
    CurrentOrRollback,
    NotYetValid,
    Expired,
    UnsupportedSystem,
    UnknownHistory
}

public static class UpdatePolicy
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromHours(6);
    public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MinimumIdleTime = TimeSpan.FromSeconds(120);

    /// <summary>Ручные проверки обходят автоматическое время и настройки; ни одна из них не зависит от
    /// установки опции.</summary>
    public static bool ShouldCheck(UpdateRequest request, UpdateCheckSchedule schedule, DateTimeOffset now)
    {
        if (request == UpdateRequest.Manual)
            return true;
        return request == UpdateRequest.Automatic && schedule.AutomaticChecksEnabled &&
            now - schedule.StartedAt >= FirstCheckDelay &&
            (schedule.LastSuccessfulCheckAt is not { } checkedAt || now - checkedAt >= CheckInterval) &&
            (schedule.LastFailureAt is not { } failedAt || now - failedAt >= FailureBackoff);
    }

    /// <summary>Номера сборок — это знаковый монотонный счётчик выпуска. Нулевая история означает известное
    /// отсутствие предыдущего успеха.</summary>
    public static UpdateCheckOutcome Evaluate(VerifiedUpdateManifest release, UpdateInstallationState installation, DateTimeOffset now)
    {
        UpdateManifest manifest = release.Manifest;
        if (now < manifest.PublishedAt)
            return UpdateCheckOutcome.NotYetValid;
        if (now >= manifest.ValidUntil)
            return UpdateCheckOutcome.Expired;
        if (installation.Platform != manifest.Platform || installation.WindowsVersion is null ||
            installation.WindowsVersion < manifest.MinimumWindowsVersion)
        {
            return UpdateCheckOutcome.UnsupportedSystem;
        }
        if (installation.InstalledBuild is not > 0 || installation.HighestSuccessfulBuild is not >= 0)
            return UpdateCheckOutcome.UnknownHistory;
        if (manifest.Build <= installation.InstalledBuild || manifest.Build < installation.HighestSuccessfulBuild)
            return UpdateCheckOutcome.CurrentOrRollback;
        return UpdateCheckOutcome.Available;
    }

    public static bool CanStage(UpdateRequest request, bool automaticInstallEnabled) =>
        request == UpdateRequest.Manual || (request == UpdateRequest.Automatic && automaticInstallEnabled);

    /// <summary>
    /// Для установки необходимы свежие доказательства пригодности. Ручные запросы обходят время простоя и
    /// игровой режим,
    /// но требуют явных доказательств отсутствия защищенного ввода и активных правок.
    /// </summary>
    public static bool ShouldInstallNow(UpdateRequest request, bool automaticInstallEnabled, UpdateEligibility? eligibility)
    {
        if (!CanStage(request, automaticInstallEnabled) || eligibility is null ||
            eligibility.ProtectedInput != false || eligibility.ActiveEdit != false)
        {
            return false;
        }
        return request == UpdateRequest.Manual ||
            (eligibility.IdleTime >= MinimumIdleTime && eligibility.GameModeActive == false);
    }
}
