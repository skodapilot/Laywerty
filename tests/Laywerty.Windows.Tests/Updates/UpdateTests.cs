using System.Security.Cryptography;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Laywerty.Windows.Updates;
using Laywerty.Installation;

namespace Laywerty.Windows.Tests.Updates;

public sealed class UpdateTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly Uri Feed = new("https://release.example.test/skodapilot/Laywerty/releases/latest/download/Laywerty-update-x64.json");
    private static readonly Uri Package = new(Feed, "/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x64.msi");
    private static readonly byte[] PackageBytes = "local fixture package"u8.ToArray();
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string root = Directory.CreateTempSubdirectory("qsw-update-tests-").FullName;
    private readonly string stages;
    private readonly string active;
    private readonly FixtureClock clock = new();
    private readonly UpdateInstallationState installed = new(786431, 786431, "windows-x64", new Version(10, 0, 19044));
    private readonly UpdateCheckSchedule schedule = new(true, Now.AddSeconds(-30));

    public UpdateTests()
    {
        stages = Directory.CreateDirectory(Path.Combine(root, "stages")).FullName;
        active = Path.Combine(root, "active.exe");
        File.WriteAllText(active, "current installation");
    }

    [Theory]
    [InlineData(19043, Architecture.X64, false)]
    [InlineData(19044, Architecture.X64, true)]
    [InlineData(19045, Architecture.X64, true)]
    [InlineData(26100, Architecture.X64, true)]
    [InlineData(19044, Architecture.Arm64, false)]
    [InlineData(22620, Architecture.Arm64, false)]
    [InlineData(22621, Architecture.Arm64, true)]
    [InlineData(26100, Architecture.Arm64, true)]
    [InlineData(19043, Architecture.X86, false)]
    [InlineData(19044, Architecture.X86, true)]
    [InlineData(19045, Architecture.X86, true)]
    public void MsiInstallationSupportsArchitectureSpecificWindowsFloor(int build,
        Architecture architecture, bool expected)
    {
        Assert.Equal(expected, MsiInstallation.IsSupportedWindows(architecture, new Version(10, 0, build)));
    }

    [Fact]
    public async Task ValidSignedPackageStagesExactBytesAndPreservesInstallation()
    {
        // Полезная нагрузка содержит форматирование, которое должно остаться без изменений после
        // аутентификации.
        byte[] envelope = Sign(Payload());
        var transport = Transport(envelope);
        var service = Service(transport);
        UpdateCheckResult result = await service.CheckAsync(UpdateRequest.Automatic, schedule, installed);
        Assert.Equal(UpdateCheckOutcome.Available, result.Outcome);
        var release = Assert.IsType<VerifiedUpdateManifest>(result.Release);
        Assert.Equal(786432, release.Manifest.Build);
        Assert.Equal("0.12.0", release.Manifest.Version);
        Assert.Equal(Package, release.Manifest.PackageUri);
        Assert.Equal(envelope, release.GetSignedEnvelope());

        StagedUpdate stage = await service.StageAsync(release, UpdateRequest.Automatic, true, installed);
        Assert.Equal(stages, Path.GetDirectoryName(stage.PackagePath));
        Assert.Equal(PackageBytes, await File.ReadAllBytesAsync(stage.PackagePath));
        Assert.Equal(envelope, stage.Release.GetSignedEnvelope());
        using var stream = File.OpenRead(stage.PackagePath);
        await UpdateStager.VerifyPackageAsync(Verifier().Verify(stage.Release.GetSignedEnvelope()), stream);
        Assert.Equal(new[] { Feed, Package }, transport.Requests);
        Assert.Equal("current installation", File.ReadAllText(active));
    }

    [Fact]
    public void MsiManifestRequiresMatchingVersionBuildAndDownloadPath()
    {
        var fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Payload())!;
        fields["schemaVersion"] = JsonSerializer.SerializeToElement(2);
        fields["packageFormat"] = JsonSerializer.SerializeToElement("msi");
        fields["build"] = JsonSerializer.SerializeToElement(786432);
        fields["packageUri"] = JsonSerializer.SerializeToElement("https://release.example.test/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x64.msi");
        var verifier = new UpdateManifestVerifier("Laywerty", "stable", Feed,
            [new Uri("https://release.example.test/")], "fixture", key.ExportSubjectPublicKeyInfo());
        byte[] Signed() => Sign(JsonSerializer.SerializeToUtf8Bytes(fields));
        var release = verifier.Verify(Signed());
        Assert.Equal(2, release.Manifest.SchemaVersion);
        Assert.Equal(786432, release.Manifest.Build);
        Assert.Throws<InvalidDataException>(() => verifier.Verify(Sign(Payload("schemaVersion", "1"))));

        fields["build"] = JsonSerializer.SerializeToElement(786433);
        Assert.Throws<InvalidDataException>(() => verifier.Verify(Signed()));
        fields["build"] = JsonSerializer.SerializeToElement(786432);
        fields["packageUri"] = JsonSerializer.SerializeToElement("https://release.example.test/skodapilot/Laywerty/releases/download/v0.12.1/Laywerty-0.12.1-x64.msi");
        Assert.Throws<InvalidDataException>(() => verifier.Verify(Signed()));
        fields["packageUri"] = JsonSerializer.SerializeToElement("https://release.example.test/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x64.msi");
        fields["packageFormat"] = JsonSerializer.SerializeToElement("zip");
        Assert.Throws<InvalidDataException>(() => verifier.Verify(Signed()));
    }

    [Theory]
    [InlineData(Architecture.X64, "x64", 19044)]
    [InlineData(Architecture.Arm64, "arm64", 22621)]
    [InlineData(Architecture.X86, "x86", 19044)]
    public async Task MsiHandoffRevalidatesStagedBytesAndInstalledVersionBeforeStartingInstaller(
        Architecture architecture, string suffix, int minimumBuild)
    {
        var target = WindowsReleaseTarget.ForArchitecture(architecture)!;
        var platform = $"windows-{suffix}";
        var packageUri = new Uri(Feed, $"/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-{suffix}.msi");
        var windowsVersion = new Version(10, 0, minimumBuild);
        var fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Payload())!;
        fields["schemaVersion"] = JsonSerializer.SerializeToElement(2);
        fields["packageFormat"] = JsonSerializer.SerializeToElement("msi");
        fields["build"] = JsonSerializer.SerializeToElement(786432);
        fields["platform"] = JsonSerializer.SerializeToElement(platform);
        fields["minimumWindowsVersion"] = JsonSerializer.SerializeToElement(windowsVersion.ToString());
        fields["packageUri"] = JsonSerializer.SerializeToElement(packageUri.AbsoluteUri);
        var verifier = new UpdateManifestVerifier("Laywerty", "stable", Feed,
            [new Uri("https://release.example.test/")], "fixture", key.ExportSubjectPublicKeyInfo(), target);
        var release = verifier.Verify(Sign(JsonSerializer.SerializeToUtf8Bytes(fields)));
        Assert.Equal(platform, release.Manifest.Platform);
        Assert.Equal(packageUri, release.Manifest.PackageUri);
        var otherTarget = architecture == Architecture.X64 ? WindowsReleaseTarget.Arm64 : WindowsReleaseTarget.X64;
        var otherVerifier = new UpdateManifestVerifier("Laywerty", "stable", Feed,
            [new Uri("https://release.example.test/")], "fixture", key.ExportSubjectPublicKeyInfo(), otherTarget);
        Assert.Throws<InvalidDataException>(() => otherVerifier.Verify(release.GetSignedEnvelope()));
        var current = new InstalledRelease(786431, "0.11.65535", active);
        InstalledRelease? actual = current;
        ProcessStartInfo? launched = null;
        var handoff = new MsiUpdateHandoff(verifier, clock, () => actual,
            start => { launched = start; return true; }, windowsVersion,
            verifyPackage: (_, _) => { });
        StagedUpdate stage = await new UpdateStager(stages).StageAsync(release, new MemoryStream(PackageBytes), default);
        Assert.EndsWith(".msi", stage.PackagePath);
        actual = current with { Build = 786432 };
        Assert.False(await handoff.StartAsync(stage, current));
        Assert.Null(launched);
        actual = current;
        File.WriteAllBytes(stage.PackagePath, new byte[PackageBytes.Length]);
        await Assert.ThrowsAsync<InvalidDataException>(() => handoff.StartAsync(stage, current));
        Assert.Null(launched);
        File.WriteAllBytes(stage.PackagePath, PackageBytes);
        // Даже корректно подписанный файл без таблиц MSI не допускается к запуску.
        var nativeHandoff = new MsiUpdateHandoff(verifier, clock, () => actual,
            start => { launched = start; return true; }, windowsVersion);
        Assert.Throws<InvalidDataException>(() => MsiPackageIdentity.Verify(stage.PackagePath, "0.12.0"));
        await Assert.ThrowsAsync<InvalidDataException>(() => nativeHandoff.StartAsync(stage, current));
        Assert.Null(launched);
        Assert.True(await handoff.StartAsync(stage, current));
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), launched!.FileName);
        Assert.Equal(new[] { "/i", stage.PackagePath, "/norestart" }, launched.ArgumentList);
        Assert.False(launched.UseShellExecute);
    }

    [Fact]
    public async Task NoPublishedReleaseIsSuccessfulCheckWithoutDownload()
    {
        var transport = new FixtureTransport(uri => new(uri, Stream.Null, NoRelease: true));
        var result = await Service(transport).CheckAsync(UpdateRequest.Manual, schedule, installed);
        Assert.Equal(UpdateCheckOutcome.CurrentOrRollback, result.Outcome);
        Assert.Null(result.Release);
        Assert.Equal(new[] { Feed }, transport.Requests);
    }

    [Fact]
    public void SignatureIsCheckedBeforePayloadJsonAndCannotAuthenticateAlteredBytes()
    {
        byte[] original = Payload();
        byte[] signature = key.SignData(original, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var error = Assert.Throws<InvalidDataException>(() => Verifier().Verify(Envelope("not JSON"u8.ToArray(), signature)));
        Assert.Contains("signature", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidDataException>(() => Verifier().Verify(Envelope(original, new byte[63])));
        Assert.Throws<InvalidDataException>(() => Verifier().Verify(Envelope(original, signature, "unknown")));
        using var wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<InvalidDataException>(() => Verifier().Verify(Sign(original, wrongKey)));
        Assert.Throws<InvalidDataException>(() => Verifier().Verify(Sign("not JSON"u8.ToArray())));
        AssertUntouched();
    }

    [Theory]
    [InlineData("schemaVersion", "1")]
    [InlineData("product", "\"other-product\"")]
    [InlineData("channel", "\"preview\"")]
    [InlineData("platform", "\"windows-arm64\"")]
    [InlineData("platform", "\"windows-x86\"")]
    [InlineData("build", "0")]
    [InlineData("build", "1.5")]
    [InlineData("version", "\"0.12\"")]
    [InlineData("version", "\"0.012.0\"")]
    [InlineData("version", "\"0.12.0-beta\"")]
    [InlineData("minimumWindowsVersion", "\"10.x\"")]
    [InlineData("publishedAt", "\"2026-02-30T00:00:00Z\"")]
    [InlineData("validUntil", "\"tomorrow\"")]
    [InlineData("validUntil", "\"2026-12-04T00:00:00Z\"")]
    [InlineData("size", "0")]
    [InlineData("size", "536870913")]
    [InlineData("sha256", "\"abcdef\"")]
    [InlineData("sha256", "null")]
    [InlineData("packageUri", "\"http://release.example.test/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x64.msi\"")]
    [InlineData("packageUri", "\"https://other.example.test/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x64.msi\"")]
    [InlineData("packageUri", "\"https://release.example.test:444/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x64.msi\"")]
    [InlineData("packageUri", "\"https://user@release.example.test/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x64.msi\"")]
    [InlineData("packageUri", "\"https://@release.example.test/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x64.msi\"")]
    [InlineData("packageUri", "\"https://release.example.test/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x64.msi#fragment\"")]
    [InlineData("packageUri", "\"https://release.example.test/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-arm64.msi\"")]
    [InlineData("packageUri", "\"https://release.example.test/skodapilot/Laywerty/releases/download/v0.12.0/Laywerty-0.12.0-x86.msi\"")]
    public async Task SignedInvalidManifestIsRejectedBeforePackageAccess(string field, string value)
    {
        var transport = Transport(Sign(Payload(field, value)));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(transport).CheckAsync(UpdateRequest.Manual, schedule, installed));
        Assert.Equal(new[] { Feed }, transport.Requests);
        AssertUntouched();
    }

    [Theory]
    [InlineData("unknown", "true")]
    [InlineData("build", "48")]
    [InlineData("Build", "48")]
    public void UnknownOrDuplicatePayloadFieldsAreRejected(string field, string value)
    {
        string json = Encoding.UTF8.GetString(Payload());
        json = json.TrimEnd()[..^1] + $",\"{field}\":{value}}}";
        Assert.Throws<InvalidDataException>(() => Verifier().Verify(Sign(Encoding.UTF8.GetBytes(json))));
    }

    [Theory]
    [InlineData("keyId", "\"fixture\"")]
    [InlineData("algorithm", "\"none\"")]
    public void UnknownOrDuplicateEnvelopeFieldsAreRejected(string field, string value)
    {
        string json = Encoding.UTF8.GetString(Sign(Payload()));
        json = json[..^1] + $",\"{field}\":{value}}}";
        Assert.Throws<InvalidDataException>(() => Verifier().Verify(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void MissingFieldsInvalidBase64AndOversizedEnvelopeAreRejected()
    {
        var payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Payload())!;
        payload.Remove("size");
        Assert.Throws<InvalidDataException>(() => Verifier().Verify(Sign(JsonSerializer.SerializeToUtf8Bytes(payload))));
        Assert.Throws<InvalidDataException>(() => Verifier().Verify("""{"keyId":"fixture","manifestBase64":"!","signature":"!"}"""u8));
        Assert.Throws<InvalidDataException>(() => Verifier().Verify(new byte[65_537]));
        Assert.Throws<InvalidDataException>(() => Verifier().Verify(Sign(new byte[32_769])));
    }

    [Fact]
    public void TrustConfigurationRejectsUnsupportedChannelInsecureOriginsAndWrongCurve()
    {
        byte[] publicKey = key.ExportSubjectPublicKeyInfo();
        Uri origin = new("https://packages.example.test");
        Assert.Throws<ArgumentException>(() => new UpdateManifestVerifier("Laywerty", "preview", Feed, [origin], "fixture", publicKey));
        Assert.Throws<ArgumentException>(() => new UpdateManifestVerifier("Laywerty", "stable",
            new Uri("http://release.example.test/appcast"), [origin], "fixture", publicKey));
        Assert.Throws<ArgumentException>(() => new UpdateManifestVerifier("Laywerty", "stable", Feed,
            [new Uri("https://packages.example.test/subpath")], "fixture", publicKey));
        Assert.Throws<ArgumentException>(() => new UpdateManifestVerifier("Laywerty", "stable", Feed, [], "fixture", publicKey));
        using var wrongCurve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Throws<ArgumentException>(() => Verifier(wrongCurve));
        Assert.Throws<ArgumentException>(() => new UpdateManifestVerifier("Laywerty", "stable", Feed,
            [origin], "fixture", [.. publicKey, 0]));
    }

    [Fact]
    public void AuthenticatedPayloadAndRetainedEnvelopeAreIndependentOfCallerBuffers()
    {
        byte[] envelope = Sign(Payload());
        var release = Verifier().Verify(envelope);
        byte[] expected = (byte[])envelope.Clone();
        Array.Clear(envelope);
        Array.Clear(release.GetSignedEnvelope());
        Assert.Equal(expected, release.GetSignedEnvelope());
        Assert.Equal(786432, Verifier().Verify(release.GetSignedEnvelope()).Manifest.Build);
    }

    [Theory]
    [InlineData(786431L, 786431L, "10.0.19044", "windows-x64", UpdateCheckOutcome.Available)]
    [InlineData(786431L, 786431L, "10.0.19045", "windows-x64", UpdateCheckOutcome.Available)]
    [InlineData(786431L, 786431L, "10.0.26100", "windows-x64", UpdateCheckOutcome.Available)]
    [InlineData(786432L, 786432L, "10.0.19044", "windows-x64", UpdateCheckOutcome.CurrentOrRollback)]
    [InlineData(786430L, 786433L, "10.0.19044", "windows-x64", UpdateCheckOutcome.CurrentOrRollback)]
    [InlineData(786430L, 786432L, "10.0.19044", "windows-x64", UpdateCheckOutcome.Available)]
    [InlineData(786431L, 0L, "10.0.19044", "windows-x64", UpdateCheckOutcome.Available)]
    [InlineData(786431L, 786431L, "10.0.19043", "windows-x64", UpdateCheckOutcome.UnsupportedSystem)]
    [InlineData(786431L, 786431L, "10.0.19044", "windows-arm64", UpdateCheckOutcome.UnsupportedSystem)]
    [InlineData(786431L, 786431L, null, "windows-x64", UpdateCheckOutcome.UnsupportedSystem)]
    [InlineData(786431L, 786431L, "10.0.19044", null, UpdateCheckOutcome.UnsupportedSystem)]
    [InlineData(0L, 786431L, "10.0.19044", "windows-x64", UpdateCheckOutcome.UnknownHistory)]
    [InlineData(null, 786431L, "10.0.19044", "windows-x64", UpdateCheckOutcome.UnknownHistory)]
    [InlineData(786431L, null, "10.0.19044", "windows-x64", UpdateCheckOutcome.UnknownHistory)]
    [InlineData(786431L, -1L, "10.0.19044", "windows-x64", UpdateCheckOutcome.UnknownHistory)]
    public async Task CheckUsesInstalledBuildHistoryAndSystemFloor(long? build, long? highest, string? os, string? platform, UpdateCheckOutcome expected)
    {
        var transport = Transport(Sign(Payload()));
        var state = new UpdateInstallationState(build, highest, platform, os is null ? null : Version.Parse(os));
        UpdateCheckResult result = await Service(transport).CheckAsync(UpdateRequest.Manual, schedule, state);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(expected == UpdateCheckOutcome.Available, result.Release is not null);
        Assert.Equal(new[] { Feed }, transport.Requests);
        AssertUntouched();
    }

    [Fact]
    public async Task FutureAndExpiredMetadataNeverOffersAnUpdate()
    {
        byte[] envelope = Sign(Payload());
        clock.UtcNow = new(2026, 12, 4, 23, 59, 59, TimeSpan.Zero);
        var transport = Transport(envelope);
        var service = Service(transport);
        Assert.Equal(UpdateCheckOutcome.NotYetValid, (await service.CheckAsync(UpdateRequest.Manual, schedule, installed)).Outcome);
        clock.UtcNow = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(UpdateCheckOutcome.Expired, (await service.CheckAsync(UpdateRequest.Manual, schedule, installed)).Outcome);
        Assert.Equal(new[] { Feed, Feed }, transport.Requests);
        AssertUntouched();
    }

    [Fact]
    public async Task AutomaticCheckScheduleHonorsDelayCadenceBackoffAndIndependentOptIn()
    {
        var transport = Transport(Sign(Payload()));
        var service = Service(transport);
        foreach (UpdateCheckSchedule blocked in new[]
        {
            schedule with { AutomaticChecksEnabled = false },
            schedule with { StartedAt = Now.AddSeconds(-29) },
            schedule with { LastSuccessfulCheckAt = Now.AddHours(-24).AddSeconds(1) },
            schedule with { LastFailureAt = Now.AddHours(-6).AddSeconds(1) }
        })
        {
            Assert.Equal(UpdateCheckOutcome.NotDue, (await service.CheckAsync(UpdateRequest.Automatic, blocked, installed)).Outcome);
        }
        Assert.Empty(transport.Requests);
        Assert.Equal(UpdateCheckOutcome.Available, (await service.CheckAsync(UpdateRequest.Automatic,
            schedule with { LastSuccessfulCheckAt = Now.AddHours(-24), LastFailureAt = Now.AddHours(-6) }, installed)).Outcome);
        Assert.Equal(UpdateCheckOutcome.Available, (await service.CheckAsync(UpdateRequest.Manual,
            new(false, Now, Now, Now), installed)).Outcome);
        Assert.Equal(new[] { Feed, Feed }, transport.Requests);
    }

    [Theory]
    [InlineData(true, 120, false, false, false, true)]
    [InlineData(false, 120, false, false, false, false)]
    [InlineData(true, 119, false, false, false, false)]
    [InlineData(true, null, false, false, false, false)]
    [InlineData(true, 120, true, false, false, false)]
    [InlineData(true, 120, false, true, false, false)]
    [InlineData(true, 120, false, false, true, false)]
    [InlineData(true, 120, null, false, false, false)]
    [InlineData(true, 120, false, null, false, false)]
    [InlineData(true, 120, false, false, null, false)]
    public void AutomaticInstallationRequiresAllKnownSafeGates(bool enabled, int? idle, bool? protectedInput,
        bool? activeEdit, bool? game, bool expected)
    {
        var eligibility = new UpdateEligibility(idle is int seconds ? TimeSpan.FromSeconds(seconds) : null,
            protectedInput, activeEdit, game);
        Assert.Equal(expected, UpdatePolicy.ShouldInstallNow(UpdateRequest.Automatic, enabled, eligibility));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(null, false, false)]
    [InlineData(false, null, false)]
    public void ManualInstallRequiresExplicitRequestAndKnownSafeProtectedAndEditGates(bool? protectedInput, bool? activeEdit, bool expected)
    {
        Assert.Equal(expected, UpdatePolicy.ShouldInstallNow(UpdateRequest.Manual, false,
            new(null, protectedInput, activeEdit, true)));
        Assert.False(UpdatePolicy.ShouldInstallNow((UpdateRequest)99, true, new(TimeSpan.FromMinutes(5), false, false, false)));
    }

    [Fact]
    public void AbsentEligibilityCannotAuthorizeAutomaticOrManualInstallation()
    {
        Assert.False(UpdatePolicy.ShouldInstallNow(UpdateRequest.Automatic, true, null));
        Assert.False(UpdatePolicy.ShouldInstallNow(UpdateRequest.Manual, true, null));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("wrong hash")]
    public async Task PackageLengthAndDigestFailuresDeletePartialFile(string failure)
    {
        byte[] bytes = failure switch
        {
            "short" => PackageBytes[..^1],
            "long" => [.. PackageBytes, 0],
            _ => PackageBytes.Select(b => (byte)(b ^ 1)).ToArray()
        };
        var transport = Transport(Sign(Payload()), () => new MemoryStream(bytes));
        var release = Verifier().Verify(Sign(Payload()));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(transport).StageAsync(release, UpdateRequest.Manual, false, installed));
        Assert.Equal(new[] { Package }, transport.Requests);
        AssertUntouched();
    }

    [Fact]
    public async Task CancelledOrInterruptedPackageReadRemovesPartialFile()
    {
        using var cancellation = new CancellationTokenSource();
        var release = Verifier().Verify(Sign(Payload()));
        var transport = Transport(Sign(Payload()), () => new InterruptedStream(cancellation.Cancel));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(transport).StageAsync(
            release, UpdateRequest.Manual, false, installed, cancellation.Token));
        AssertUntouched();

        transport = Transport(Sign(Payload()), () => new InterruptedStream(() => throw new IOException("Fixture interruption")));
        await Assert.ThrowsAsync<IOException>(() => Service(transport).StageAsync(release, UpdateRequest.Manual, false, installed));
        AssertUntouched();
    }

    [Fact]
    public async Task ExpiryDuringStreamingRemovesCompletedFile()
    {
        var release = Verifier().Verify(Sign(Payload()));
        var transport = Transport(release.GetSignedEnvelope(),
            () => new InterruptedStream(() => clock.UtcNow = release.Manifest.ValidUntil));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(transport).StageAsync(release, UpdateRequest.Manual, false, installed));
        AssertUntouched();
    }

    [Fact]
    public async Task CancellationOrFailureDuringTransportDisposalRemovesCompletedFile()
    {
        var release = Verifier().Verify(Sign(Payload()));
        using var cancellation = new CancellationTokenSource();
        var transport = Transport(release.GetSignedEnvelope(), () => new CompletionStream(cancellation.Cancel));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(transport).StageAsync(
            release, UpdateRequest.Manual, false, installed, cancellation.Token));
        AssertUntouched();

        transport = Transport(release.GetSignedEnvelope(),
            () => new CompletionStream(() => throw new IOException("Fixture disposal failure")));
        await Assert.ThrowsAsync<IOException>(() => Service(transport).StageAsync(release, UpdateRequest.Manual, false, installed));
        AssertUntouched();
    }

    [Fact]
    public async Task NonSeekableShortReadsAreSupportedAndPackageVerificationLeavesStreamOpen()
    {
        var release = Verifier().Verify(Sign(Payload()));
        var transport = Transport(release.GetSignedEnvelope(), () => new CompletionStream(() => { }));
        var stage = await Service(transport).StageAsync(release, UpdateRequest.Manual, false, installed);
        Assert.Equal(PackageBytes, await File.ReadAllBytesAsync(stage.PackagePath));

        using var stream = new CompletionStream(() => { });
        await UpdateStager.VerifyPackageAsync(release, stream);
        Assert.True(stream.CanRead);
        Assert.Equal(-1, stream.ReadByte());
    }

    [Fact]
    public async Task StageRechecksAvailabilityAndConsentInsteadOfTrustingAnOldOffer()
    {
        var release = Verifier().Verify(Sign(Payload()));
        var transport = Transport(release.GetSignedEnvelope());
        var service = Service(transport);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StageAsync(release, UpdateRequest.Automatic, false, installed));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StageAsync(release, UpdateRequest.Manual, false, installed with { HighestSuccessfulBuild = 786433 }));
        clock.UtcNow = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StageAsync(release, UpdateRequest.Manual, false, installed));
        Assert.Empty(transport.Requests);
        AssertUntouched();
    }

    [Fact]
    public async Task StagingDoesNotAcceptProofFromDifferentTrustedKey()
    {
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var release = Verifier(otherKey).Verify(Sign(Payload(), otherKey));
        var transport = Transport(release.GetSignedEnvelope());
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(transport).StageAsync(release, UpdateRequest.Manual, false, installed));
        Assert.Empty(transport.Requests);
        AssertUntouched();
    }

    [Fact]
    public async Task RedirectedFeedOrPackageResponseIsRejected()
    {
        byte[] envelope = Sign(Payload());
        var release = Verifier().Verify(envelope);
        var transport = new FixtureTransport(uri => new(new Uri(uri, "redirected"), new MemoryStream(uri == Feed ? envelope : PackageBytes)));
        var service = Service(transport);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.CheckAsync(UpdateRequest.Manual, schedule, installed));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.StageAsync(release, UpdateRequest.Manual, false, installed));
        AssertUntouched();
    }

    [Fact]
    public async Task OversizedFeedStreamIsRejected()
    {
        var transport = Transport(new byte[65_537]);
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(transport).CheckAsync(UpdateRequest.Manual, schedule, installed));
        AssertUntouched();
    }

    [Fact]
    public async Task StagedFilesAreUniqueAndReverificationRejectsTamperedBytes()
    {
        var release = Verifier().Verify(Sign(Payload()));
        var service = Service(Transport(release.GetSignedEnvelope()));
        StagedUpdate first = await service.StageAsync(release, UpdateRequest.Manual, false, installed);
        StagedUpdate second = await service.StageAsync(release, UpdateRequest.Manual, false, installed);
        Assert.NotEqual(first.PackagePath, second.PackagePath);
        File.WriteAllBytes(first.PackagePath, new byte[PackageBytes.Length]);
        using var tampered = File.OpenRead(first.PackagePath);
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateStager.VerifyPackageAsync(release, tampered));
        Assert.Equal(PackageBytes, File.ReadAllBytes(second.PackagePath));
        Assert.Equal("current installation", File.ReadAllText(active));
    }

    [Fact]
    public async Task ConcurrentChecksCannotRaceAnInFlightStage()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = Verifier().Verify(Sign(Payload()));
        var stream = new BlockingStream(entered, resume);
        var transport = Transport(release.GetSignedEnvelope(), () => stream);
        var service = Service(transport);
        Task<StagedUpdate> stage = service.StageAsync(release, UpdateRequest.Manual, false, installed);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(UpdateCheckOutcome.Busy, (await service.CheckAsync(UpdateRequest.Manual, schedule, installed)).Outcome);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.StageAsync(release, UpdateRequest.Manual, false, installed));
            Assert.Equal(new[] { Package }, transport.Requests);
        }
        finally
        {
            resume.TrySetResult();
            await stage;
        }
        Assert.Equal(UpdateCheckOutcome.Available, (await service.CheckAsync(UpdateRequest.Manual, schedule, installed)).Outcome);
    }

    private UpdateManifestVerifier Verifier(ECDsa? signer = null) => new("Laywerty", "stable", Feed,
        [new Uri("https://release.example.test/")], "fixture", (signer ?? key).ExportSubjectPublicKeyInfo());

    private UpdateService Service(FixtureTransport transport) => new(Verifier(), new UpdateStager(stages), transport, clock);

    private static FixtureTransport Transport(byte[] envelope, Func<Stream>? package = null) =>
        new(uri => new(uri, uri == Feed ? new MemoryStream(envelope) : (package?.Invoke() ?? new MemoryStream(PackageBytes))));

    private static byte[] Payload(string? replaceField = null, string? replacement = null)
    {
        var fields = new Dictionary<string, JsonElement>
        {
            ["schemaVersion"] = JsonSerializer.SerializeToElement(2),
            ["packageFormat"] = JsonSerializer.SerializeToElement("msi"),
            ["product"] = JsonSerializer.SerializeToElement("Laywerty"),
            ["platform"] = JsonSerializer.SerializeToElement("windows-x64"),
            ["channel"] = JsonSerializer.SerializeToElement("stable"),
            ["build"] = JsonSerializer.SerializeToElement(786432),
            ["version"] = JsonSerializer.SerializeToElement("0.12.0"),
            ["minimumWindowsVersion"] = JsonSerializer.SerializeToElement("10.0.19044"),
            ["publishedAt"] = JsonSerializer.SerializeToElement("2026-12-05T00:00:00Z"),
            ["validUntil"] = JsonSerializer.SerializeToElement("2026-12-06T00:00:00Z"),
            ["packageUri"] = JsonSerializer.SerializeToElement(Package.AbsoluteUri),
            ["size"] = JsonSerializer.SerializeToElement(PackageBytes.Length),
            ["sha256"] = JsonSerializer.SerializeToElement(Convert.ToHexString(SHA256.HashData(PackageBytes)))
        };
        if (replaceField is not null)
        {
            using var doc = JsonDocument.Parse(replacement!);
            fields[replaceField] = doc.RootElement.Clone();
        }
        return JsonSerializer.SerializeToUtf8Bytes(fields, new JsonSerializerOptions { WriteIndented = true });
    }

    private byte[] Sign(byte[] payload, ECDsa? signer = null) => Envelope(payload,
        (signer ?? key).SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    private static byte[] Envelope(byte[] payload, byte[] signature, string keyId = "fixture") =>
        JsonSerializer.SerializeToUtf8Bytes(new { keyId, manifestBase64 = Convert.ToBase64String(payload), signature = Convert.ToBase64String(signature) });

    private void AssertUntouched()
    {
        Assert.Empty(Directory.EnumerateFileSystemEntries(stages));
        Assert.Equal("current installation", File.ReadAllText(active));
    }

    public void Dispose()
    {
        key.Dispose();
        Directory.Delete(root, true);
    }

    private sealed class FixtureClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = Now;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class FixtureTransport(Func<Uri, UpdateTransportResponse> open) : IUpdateTransport
    {
        public List<Uri> Requests { get; } = [];

        public ValueTask<UpdateTransportResponse> OpenAsync(Uri uri, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(uri);
            return ValueTask.FromResult(open(uri));
        }
    }

    private sealed class InterruptedStream(Action interrupt) : MemoryStream(PackageBytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position > 0)
                interrupt();
            return base.ReadAsync(buffer[..1], cancellationToken);
        }
    }

    private sealed class BlockingStream(TaskCompletionSource entered, TaskCompletionSource resume) : MemoryStream(PackageBytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            await resume.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class CompletionStream(Action onDispose) : MemoryStream(PackageBytes)
    {
        public override bool CanSeek => false;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 3)], cancellationToken);

        public override ValueTask DisposeAsync()
        {
            Dispose();
            onDispose();
            return ValueTask.CompletedTask;
        }
    }
}
