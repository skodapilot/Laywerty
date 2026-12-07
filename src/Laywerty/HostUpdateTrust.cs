using System.Reflection;
using System.Diagnostics;
using Laywerty.Installation;
using Laywerty.Windows.Updates;

namespace Laywerty;

// Внутренняя точка проверки жизненного цикла GUI в отдельном профиле.
internal sealed record HostMsiFixture(HostUpdateTrust Trust, Func<InstalledRelease?> ReadInstalled,
    Func<ProcessStartInfo, bool> Launch, Action<string, string> VerifyPackage, Version WindowsVersion);

/// <summary>Закреплённое доверие выпуска и отдельный каталог подготовки.</summary>
internal sealed record HostUpdateTrust(UpdateManifestVerifier Verifier, string StagingDirectory)
{
    /// <summary>Доверие промышленного MSI закреплено в сборке.</summary>
    internal static HostUpdateTrust? ReadMsi()
    {
        var metadata = typeof(HostUpdateTrust).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        string? key = metadata.SingleOrDefault(item => item.Key == "LaywertyReleasePublicKey")?.Value;
        string? id = metadata.SingleOrDefault(item => item.Key == "LaywertyReleaseKeyId")?.Value;
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(id))
            return null;
        var origin = new Uri("https://github.com/");
        var verifier = new UpdateManifestVerifier("Laywerty", "stable", new Uri(origin, "/skodapilot/Laywerty/releases/latest/download/Laywerty-update.json"),
            [origin], id, Convert.FromBase64String(key));
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string staging = HostPath.InspectDirectory(Path.Combine(local, "Laywerty.UpdateStaging")).FullPath;
        Directory.CreateDirectory(staging);
        return new(verifier, HostPath.InspectDirectory(staging).FullPath);
    }
}
