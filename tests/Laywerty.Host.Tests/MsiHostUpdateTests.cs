using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Laywerty.Core.Settings;
using Laywerty.Installation;
using Laywerty.Services;
using Laywerty.Windows.Updates;

namespace Laywerty.Host.Tests;

public sealed class MsiHostUpdateTests : IDisposable
{
    private static readonly Uri Feed = new("https://release.example.test/skodapilot/Laywerty/releases/latest/download/Laywerty-update-x64.json");
    private static readonly Uri PackageUri = new(Feed, "/skodapilot/Laywerty/releases/download/v0.12.1/Laywerty-0.12.1-x64.msi");
    private static readonly byte[] Package = [1, 2, 3, 4, 5];
    private readonly string root = Path.Combine(Path.GetTempPath(), "Laywerty-msi-tests", Guid.NewGuid().ToString("N"));
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly Clock clock = new();
    private readonly InstalledRelease first;
    private InstalledRelease? current;
    private ProcessStartInfo? launched;
    private string Data => Path.Combine(root, "data");
    private string Stage => Path.Combine(root, "staging");
    private string Dictionaries => Path.Combine(root, "dictionaries");
    private SettingsStore Store => new(Path.Combine(Data, "settings.json"));

    public MsiHostUpdateTests()
    {
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Stage);
        Directory.CreateDirectory(Dictionaries);
        DictionaryPackFixture.WriteBase(Dictionaries);
        first = new(786432, "0.12.0", Path.Combine(root, "app", "Laywerty.exe"));
        current = first;
    }

    [Fact]
    public async Task UnregisteredOrIsolatedHostCannotCheckProductionUpdates()
    {
        var (options, owner) = await OwnerAsync();
        var transport = Transport();
        using var updates = HostUpdateService.Create(options, owner, first.ExecutablePath,
            () => null, () => SaveAsync(owner), transport, clock);
        Assert.Equal(UpdateStatus.Unavailable, updates.Status);
        Assert.False(await updates.CheckAsync());
        Assert.False(await updates.InstallAsync());
        Assert.Empty(transport.Requests);
    }

    [Theory]
    [InlineData(Architecture.X64, "x64")]
    [InlineData(Architecture.Arm64, "arm64")]
    [InlineData(Architecture.X86, "x86")]
    public async Task ManualOfferIsPreparedOnlyAfterSaveAndLaunchedOnceAtShutdown(Architecture architecture, string suffix)
    {
        var target = WindowsReleaseTarget.ForArchitecture(architecture)!;
        var (options, owner) = await OwnerAsync();
        var transport = Transport(target);
        using var updates = Create(options, owner, transport, target: target);
        Assert.True(await updates.CheckAsync());
        Assert.Equal(clock.Now, Store.Load().UpdatesLastCheckAt);
        Assert.True(await updates.InstallAsync());
        Assert.Equal(UpdateStatus.ReadyToInstall, updates.Status);
        Assert.Equal(first, updates.Current);
        Assert.Null(launched);
        Assert.False(await updates.CheckAsync());
        Assert.False(await updates.InstallAsync());
        Assert.Equal(new[] {
            new Uri(Feed, $"/skodapilot/Laywerty/releases/latest/download/Laywerty-update-{suffix}.json"),
            new Uri(Feed, $"/skodapilot/Laywerty/releases/download/v0.12.1/Laywerty-0.12.1-{suffix}.msi")
        }, transport.Requests);
        Assert.Single(Directory.GetFiles(Stage, "*.msi"));
        Assert.True(await updates.StartPreparedMsiAsync());
        var start = Assert.IsType<ProcessStartInfo>(launched);
        Assert.Equal("/i", start.ArgumentList[0]);
        Assert.Equal(Package, File.ReadAllBytes(start.ArgumentList[1]));
        launched = null;
        Assert.True(await updates.StartPreparedMsiAsync());
        Assert.Null(launched);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticCheckNeverStagesAnMsiEvenWithOldAutoInstallPreference(bool automaticallyInstall)
    {
        var (options, owner) = await OwnerAsync(autoCheck: true, autoInstall: automaticallyInstall);
        var transport = Transport();
        using var updates = Create(options, owner, transport);
        Assert.False(await updates.RunAutomaticAsync());
        clock.Now += UpdatePolicy.FirstCheckDelay;
        Assert.True(updates.NeedsAutomaticWork(await owner.GetSettingsSnapshotAsync()));
        Assert.True(await updates.RunAutomaticAsync());
        Assert.Equal(UpdateStatus.Available, updates.Status);
        Assert.False(updates.NeedsAutomaticWork(await owner.GetSettingsSnapshotAsync()));
        Assert.False(await updates.RunAutomaticAsync());
        Assert.Equal(new[] { Feed }, transport.Requests);
        Assert.Empty(Directory.GetFiles(Stage));
        Assert.Null(launched);
    }

    [Fact]
    public async Task FailedSaveDoesNotAuthorizeInstallerAndAllowsRetry()
    {
        var (options, owner) = await OwnerAsync();
        var transport = Transport();
        bool saveAllowed = true;
        using var updates = Create(options, owner, transport, persist: () =>
            saveAllowed ? SaveAsync(owner) : ValueTask.FromResult(false));
        Assert.True(await updates.CheckAsync());
        saveAllowed = false;
        Assert.False(await updates.InstallAsync());
        Assert.Equal(UpdateStatus.Failed, updates.Status);
        Assert.Empty(Directory.GetFiles(Stage));
        Assert.True(await updates.StartPreparedMsiAsync());
        Assert.Null(launched);
        saveAllowed = true;
        Assert.True(await updates.CheckAsync());
        Assert.True(await updates.InstallAsync());
        Assert.True(await updates.StartPreparedMsiAsync());
        Assert.NotNull(launched);
    }

    [Fact]
    public async Task CancellationDuringDownloadExcludesConcurrentCheckAndAllowsRetry()
    {
        var (options, owner) = await OwnerAsync();
        var transport = Transport();
        var blocked = new BlockingPackageStream();
        transport.PackageStream = () => blocked;
        using var updates = Create(options, owner, transport);
        Assert.True(await updates.CheckAsync());
        Task<bool> install = updates.InstallAsync().AsTask();
        await blocked.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(await updates.CheckAsync());
        updates.CancelPending();
        Assert.False(await install);
        Assert.Equal(UpdateStatus.Cancelled, updates.Status);
        Assert.Empty(Directory.GetFiles(Stage));
        Assert.Null(launched);
        transport.PackageStream = null;
        Assert.True(await updates.CheckAsync());
        Assert.True(await updates.InstallAsync());
    }

    [Fact]
    public async Task ChangedInstallationDuringDownloadIsRejectedBeforeHandoff()
    {
        var (options, owner) = await OwnerAsync();
        var transport = Transport();
        current = first;
        transport.PackageStream = () =>
        {
            current = first with { Build = 786433, Version = "0.12.1" };
            return new MemoryStream(Package);
        };
        using var updates = Create(options, owner, transport);
        Assert.True(await updates.CheckAsync());
        Assert.False(await updates.InstallAsync());
        Assert.Equal(UpdateStatus.RestartRequired, updates.Status);
        Assert.Empty(Directory.GetFiles(Stage));
        Assert.True(await updates.StartPreparedMsiAsync());
        Assert.Null(launched);
    }

    [Theory]
    [InlineData("bytes")]
    [InlineData("version")]
    [InlineData("expired")]
    public async Task PreparedPackageIsRevalidatedAfterShutdown(string change)
    {
        var (options, owner) = await OwnerAsync();
        using var updates = Create(options, owner, Transport());
        Assert.True(await updates.CheckAsync());
        Assert.True(await updates.InstallAsync());
        string path = Assert.Single(Directory.GetFiles(Stage));
        switch (change)
        {
            case "bytes": File.WriteAllBytes(path, [5, 4, 3, 2, 1]); break;
            case "version": current = first with { Build = 786433, Version = "0.12.1" }; break;
            case "expired": clock.Now += TimeSpan.FromDays(2); break;
        }
        Assert.False(await updates.StartPreparedMsiAsync());
        Assert.Null(launched);
        Assert.Empty(Directory.GetFiles(Stage));
    }

    [Fact]
    public async Task FailedCheckHonorsBackoffButManualRetryIsAllowed()
    {
        var (options, owner) = await OwnerAsync(autoCheck: true);
        var transport = Transport();
        transport.FeedStream = () => throw new IOException("Fixture transport failed.");
        using var updates = Create(options, owner, transport);
        clock.Now += UpdatePolicy.FirstCheckDelay;
        Assert.False(await updates.RunAutomaticAsync());
        Assert.Equal(clock.Now, Store.Load().UpdatesLastFailureAt);
        Assert.False(updates.NeedsAutomaticWork(await owner.GetSettingsSnapshotAsync()));
        transport.FeedStream = null;
        Assert.True(await updates.CheckAsync());
        Assert.Null(Store.Load().UpdatesLastFailureAt);
    }

    [Fact]
    public async Task LostInstallationDisablesUpdateBeforeNetworkRequest()
    {
        var (options, owner) = await OwnerAsync();
        var transport = Transport();
        using var updates = Create(options, owner, transport);
        current = null;
        Assert.False(await updates.CheckAsync());
        Assert.Equal(UpdateStatus.Unavailable, updates.Status);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task DownloadFinishesAfterFocusChangesAndWaitsForShutdown()
    {
        var (options, owner) = await OwnerAsync();
        var transport = Transport();
        bool eligible = true;
        using var updates = Create(options, owner, transport,
            () => new UpdateEligibility(null, !eligible, false, null), async () =>
            {
                await owner.SaveAsync();
                if (transport.Requests.Count == 2)
                    eligible = false;
                return true;
            });
        Assert.True(await updates.CheckAsync());
        Assert.True(await updates.InstallAsync());
        Assert.Equal(UpdateStatus.ReadyToInstall, updates.Status);
        Assert.Single(Directory.GetFiles(Stage, "*.msi"));
        Assert.Null(launched);
        Assert.True(await updates.StartPreparedMsiAsync());
        Assert.NotNull(launched);
    }

    [Fact]
    public async Task HostTransportRefusesUnconfiguredOriginsBeforeOpeningNetwork()
    {
        using var transport = new HttpsUpdateTransport(Feed);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await transport.OpenAsync(new Uri("https://unconfigured.example.test/package"), default));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await transport.OpenAsync(new Uri("http://release.example.test/package"), default));
    }

    private async Task<(HostOptions, SettingsOwner)> OwnerAsync(bool autoCheck = false, bool autoInstall = false)
    {
        Store.Save(new SwitcherSettings { UpdatesAutoCheck = autoCheck, UpdatesAutoInstall = autoInstall });
        var options = HostOptions.Parse(["--data-directory", Data, "--dictionary-directory", Dictionaries]);
        return (options, await HostData.LoadAsync(options, clock));
    }

    private HostUpdateService Create(HostOptions options, SettingsOwner owner, FixtureTransport transport,
        Func<UpdateEligibility?>? eligibility = null, Func<ValueTask<bool>>? persist = null, WindowsReleaseTarget? target = null)
    {
        target ??= WindowsReleaseTarget.X64;
        var feed = new Uri(Feed, $"/skodapilot/Laywerty/releases/latest/download/{target.ManifestName}");
        var verifier = new UpdateManifestVerifier("Laywerty", "stable", feed,
            [new Uri(Feed.GetLeftPart(UriPartial.Authority))], "fixture", key.ExportSubjectPublicKeyInfo(), target);
        var fixture = new HostMsiFixture(new(verifier, Stage), () => current,
            start => { launched = start; return true; }, (_, version) => Assert.Equal("0.12.1", version),
            target.MinimumWindowsVersion);
        return HostUpdateService.Create(options, owner, first.ExecutablePath,
            eligibility ?? (() => new UpdateEligibility(TimeSpan.FromMinutes(3), false, false, false)),
            persist ?? (() => SaveAsync(owner)), transport, clock, fixture);
    }

    private FixtureTransport Transport(WindowsReleaseTarget? target = null)
    {
        target ??= WindowsReleaseTarget.X64;
        var packageUri = new Uri(Feed, $"/skodapilot/Laywerty/releases/download/v0.12.1/Laywerty-0.12.1{target.PackageSuffix}.msi");
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 2, product = "Laywerty", platform = target.Platform, channel = "stable",
            packageFormat = "msi", build = 786433, version = "0.12.1", minimumWindowsVersion = target.MinimumWindowsVersion.ToString(),
            publishedAt = clock.Now.AddMinutes(-1).ToString("yyyy-MM-ddTHH:mm:ssZ"),
            validUntil = clock.Now.AddDays(1).ToString("yyyy-MM-ddTHH:mm:ssZ"),
            packageUri = packageUri.AbsoluteUri, size = Package.Length,
            sha256 = Convert.ToHexString(SHA256.HashData(Package))
        });
        return new(JsonSerializer.SerializeToUtf8Bytes(new
        {
            keyId = "fixture", manifestBase64 = Convert.ToBase64String(payload),
            signature = Convert.ToBase64String(key.SignData(payload, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        }), new Uri(Feed, $"/skodapilot/Laywerty/releases/latest/download/{target.ManifestName}"));
    }

    private static async ValueTask<bool> SaveAsync(SettingsOwner owner)
    {
        await owner.SaveAsync();
        return true;
    }

    public void Dispose()
    {
        key.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FixtureTransport(byte[] envelope, Uri? feed = null) : IUpdateTransport
    {
        public List<Uri> Requests { get; } = [];
        public Func<Stream>? FeedStream { get; set; }
        public Func<Stream>? PackageStream { get; set; }

        public ValueTask<UpdateTransportResponse> OpenAsync(Uri uri, CancellationToken cancellationToken)
        {
            Requests.Add(uri);
            return ValueTask.FromResult(new UpdateTransportResponse(uri, uri == (feed ?? Feed)
                ? FeedStream?.Invoke() ?? new MemoryStream(envelope)
                : PackageStream?.Invoke() ?? new MemoryStream(Package)));
        }
    }

    private sealed class BlockingPackageStream() : MemoryStream(Package, writable: false)
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == 0)
                return await base.ReadAsync(buffer[..1], cancellationToken);
            Reading.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Fixture read must be cancelled.");
        }
    }
}
