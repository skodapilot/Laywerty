using System.Collections.Immutable;
using System.Reflection;
using Laywerty.Services;
using Laywerty.Core.Platform;
using Laywerty.Windows.Layouts;
using Laywerty.Windows.Lifetime;

namespace Laywerty;

internal sealed class WindowsApplicationServices(WindowsLayoutService layouts, AutoStartService? autoStart,
    HostUpdateService? updates = null, WindowsSoundService? sound = null,
    bool isElevated = false) : IApplicationServices
{
    public bool IsBackgroundInputActive { get; internal set; }
    public bool IsElevatedHost => isElevated;
    public bool CanCheckForUpdates => updates?.CanCheck == true;
    public bool CanInstallUpdate => updates?.CanInstall == true;
    public UpdateStatus UpdateStatus => updates?.Status ?? UpdateStatus.Unavailable;
    public string? OfferedUpdateVersion => updates?.OfferedVersion;
    public string? UpdateOfferId => updates?.OfferId;
    public string? RunningUpdateVersion => updates?.Running?.Version;
    public string? CommittedUpdateVersion => updates?.Current?.Version;
    public string? CommittedExecutablePath => updates?.Current?.ExecutablePath;
    public bool IsAutoStartAvailable => autoStart is not null;
    public bool CanPreviewSound => sound?.IsAvailable == true;
    public ImmutableArray<SoundChoice> SoundChoices => WindowsSoundService.Choices;
    public Version AppVersion => Version.Parse(typeof(WindowsApplicationServices).Assembly
        .GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version);

    public ImmutableArray<AvailableLayout> GetAvailableLayouts() =>
        layouts.GetInstalledLayouts().Select(ToAvailable).ToImmutableArray();

    public AvailableLayout? GetCurrentLayout() =>
        layouts.GetCurrentLayout() is { } layout ? ToAvailable(layout) : null;

    private static AvailableLayout ToAvailable(LayoutDescriptor layout) =>
        new(layout.Id, layout.DisplayName, layout.Language, layout.Support switch
        {
            LayoutSupport.Supported => LayoutAvailability.Supported,
            LayoutSupport.Ambiguous => LayoutAvailability.Ambiguous,
            _ => LayoutAvailability.Unsupported
        });

    public AutoStartRegistrationState GetAutoStartState()
    {
        if (autoStart is null)
            return AutoStartRegistrationState.Unavailable;
        try
        {
            return autoStart.GetStatus() switch
            {
                AutoStartStatus.Absent => AutoStartRegistrationState.Absent,
                AutoStartStatus.Registered => AutoStartRegistrationState.Registered,
                _ => AutoStartRegistrationState.DifferentCommand
            };
        }
        catch (Exception)
        {
            return AutoStartRegistrationState.Unknown;
        }
    }

    public ValueTask<bool> SetAutoStartAsync(bool enabled) => ValueTask.FromResult(autoStart?.SetEnabled(enabled) == true);
    public ValueTask<bool> CheckForUpdatesAsync() => updates?.CheckAsync() ?? ValueTask.FromResult(false);
    public ValueTask<bool> InstallUpdateAsync() => updates?.InstallAsync() ?? ValueTask.FromResult(false);
    public ValueTask<bool> RunAutomaticUpdatesAsync() => updates?.RunAutomaticAsync() ?? ValueTask.FromResult(false);
    public ValueTask<bool> PreviewSoundAsync(string soundName) => sound?.PreviewAsync(soundName) ?? ValueTask.FromResult(false);
    public void PlayAutoSwitchCue(SettingsSnapshot settings) => sound?.PlayToggle(settings);
}
