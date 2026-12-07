using Laywerty.Windows.Layouts;

namespace Laywerty.Host.Tests;

public sealed class SoundTests
{
    [Theory]
    [InlineData("Pop", "SystemDefault")]
    [InlineData("Glass", "SystemAsterisk")]
    [InlineData("Ping", "SystemQuestion")]
    [InlineData("Basso", "SystemExclamation")]
    [InlineData("None", null)]
    [InlineData("Blow", "SystemDefault")]
    [InlineData("Bottle", "SystemDefault")]
    [InlineData("Frog", "SystemDefault")]
    [InlineData("Funk", "SystemDefault")]
    [InlineData("Hero", "SystemDefault")]
    [InlineData("Morse", "SystemDefault")]
    [InlineData("Purr", "SystemDefault")]
    [InlineData("Sosumi", "SystemDefault")]
    [InlineData("Submarine", "SystemDefault")]
    [InlineData("Tink", "SystemDefault")]
    [InlineData("OldSound", "SystemDefault")]
    [InlineData("none", "SystemDefault")]
    [InlineData(@"C:\private\sound.wav", "SystemDefault")]
    [InlineData("https://example.invalid/sound.wav", "SystemDefault")]
    public void StoredNameResolvesOnlyToDocumentedAliases(string name, string? expected)
    {
        Assert.Equal(expected, WindowsSoundService.ResolveAlias(name));
    }

    [Theory]
    [InlineData(false, "Pop", null)]
    [InlineData(false, "Glass", null)]
    [InlineData(true, "Glass", "SystemAsterisk")]
    [InlineData(true, "None", null)]
    [InlineData(true, "Legacy", "SystemDefault")]
    public void AutomaticToggleCueUsesSoundPreference(bool master, string name, string? expectedToggle)
    {
        Assert.Equal(expectedToggle, WindowsSoundService.ToggleCue(master, name));
    }

    [Fact]
    public async Task HostPreviewReportsNativeAcceptanceAndSilenceWithoutRewritingPreference()
    {
        var calls = new List<string>();
        using var sound = new WindowsSoundService(alias =>
        {
            calls.Add(alias);
            return true;
        });
        var services = new WindowsApplicationServices(new WindowsLayoutService(), null, sound: sound);
        Assert.True(services.CanPreviewSound);
        Assert.Equal(["None", "Pop", "Glass", "Ping", "Basso"], services.SoundChoices.Select(choice => choice.Name));
        Assert.True(await services.PreviewSoundAsync("None"));
        Assert.Empty(calls);
        Assert.True(await services.PreviewSoundAsync("OldSound"));
        Assert.Equal(["SystemDefault"], calls);
        sound.Dispose();
        Assert.False(services.CanPreviewSound);
        Assert.False(await services.PreviewSoundAsync("Pop"));
        Assert.Equal(["SystemDefault"], calls);
    }

    [Fact]
    public async Task InFlightPlaybackDropsNewRequestsAndDisposalNeverWaitsForDevice()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int calls = 0;
        using var sound = new WindowsSoundService(_ =>
        {
            Interlocked.Increment(ref calls);
            entered.SetResult();
            return release.Wait(TimeSpan.FromSeconds(10));
        });

        Task<bool> first = sound.PlayAsync("Pop");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(first.IsCompleted);
            Assert.False(await sound.PlayAsync("Glass").WaitAsync(TimeSpan.FromSeconds(1)));
            Assert.Equal(1, calls);
            // Закрытие не должно ждать зависшего нативного вызова.
            await Task.Run(sound.Dispose).WaitAsync(TimeSpan.FromSeconds(1));
            Assert.False(await sound.PlayAsync("Ping"));
        }
        finally { release.Set(); }
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NativeFailureAndExceptionDoNotPoisonNextRequest()
    {
        int calls = 0;
        using var sound = new WindowsSoundService(_ => ++calls switch
        {
            1 => false,
            2 => throw new IOException("synthetic private backend failure"),
            _ => true
        });
        var services = new WindowsApplicationServices(new WindowsLayoutService(), null, sound: sound);
        Assert.False(await services.PreviewSoundAsync("Glass"));
        Assert.False(await services.PreviewSoundAsync("Pop"));
        Assert.True(await services.PreviewSoundAsync("Ping"));
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task TimedOutPreviewDoesNotFreeInFlightSlotUntilBackendReturns()
    {
        using var release = new ManualResetEventSlim();
        int calls = 0;
        using var sound = new WindowsSoundService(_ =>
        {
            Interlocked.Increment(ref calls);
            return release.Wait(TimeSpan.FromSeconds(10));
        });
        try
        {
            Assert.False(await sound.PreviewAsync("Pop").AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(sound.PendingPlayback.IsCompleted);
            Assert.False(await sound.PreviewAsync("Glass"));
            Assert.True(await sound.PreviewAsync("None"));
            Assert.Equal(1, calls);
        }
        finally { release.Set(); }
        Assert.True(await sound.PendingPlayback.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await sound.PreviewAsync("Glass"));
        Assert.Equal(2, calls);
    }
}
