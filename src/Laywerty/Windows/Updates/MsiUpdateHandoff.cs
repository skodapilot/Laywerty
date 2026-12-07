using System.Diagnostics;
using Laywerty.Installation;

namespace Laywerty.Windows.Updates;

/// <summary>Повторно проверяет подготовленный MSI перед явной передачей штатному установщику Windows.</summary>
internal sealed class MsiUpdateHandoff(UpdateManifestVerifier verifier, TimeProvider clock,
    Func<InstalledRelease?> readInstalled, Func<ProcessStartInfo, bool> launch, Version? windowsVersion = null,
    Action<string, string>? verifyPackage = null)
{
    internal async Task<bool> StartAsync(StagedUpdate stage, InstalledRelease expected, CancellationToken token = default)
    {
        var verified = verifier.Verify(stage.Release.GetSignedEnvelope());
        if (verified.Manifest.SchemaVersion != 2 || readInstalled() != expected ||
            UpdatePolicy.Evaluate(verified, new(expected.Build, expected.Build,
                 verifier.ReleaseTarget.Platform, windowsVersion ?? Environment.OSVersion.Version), clock.GetUtcNow()) != UpdateCheckOutcome.Available)
            return false;
        string path = HostPath.InspectFile(stage.PackagePath).FullPath;
        if (!string.Equals(Path.GetExtension(path), ".msi", StringComparison.OrdinalIgnoreCase))
            return false;
        using var payload = HostPath.OpenProtectedFile(path);
        await UpdateStager.VerifyPackageAsync(verified, payload, token).ConfigureAwait(false);
        if (verifyPackage is null)
            MsiPackageIdentity.Verify(path, verified.Manifest.Version, verifier.ReleaseTarget);
        else
            verifyPackage(path, verified.Manifest.Version);
        token.ThrowIfCancellationRequested();
        if (readInstalled() != expected || clock.GetUtcNow() >= verified.Manifest.ValidUntil)
            return false;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
        {
            UseShellExecute = false
        };
        start.ArgumentList.Add("/i");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add("/norestart");
        return launch(start);
    }
}
