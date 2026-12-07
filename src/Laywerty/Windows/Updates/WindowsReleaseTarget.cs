using System.Runtime.InteropServices;

namespace Laywerty.Windows.Updates;

internal sealed record WindowsReleaseTarget(string Platform, string MsiTemplate, string PackageSuffix, Version MinimumWindowsVersion)
{
    internal static WindowsReleaseTarget X64 { get; } = new("windows-x64", "x64;", "-x64", new Version(10, 0, 19044));
    internal static WindowsReleaseTarget Arm64 { get; } = new("windows-arm64", "Arm64;", "-arm64", new Version(10, 0, 22621));
    internal static WindowsReleaseTarget X86 { get; } = new("windows-x86", "Intel;", "-x86", new Version(10, 0, 19044));

    internal string ManifestName => $"Laywerty-update{PackageSuffix}.json";

    internal static WindowsReleaseTarget? ForArchitecture(Architecture architecture) => architecture switch
    {
        Architecture.X64 => X64,
        Architecture.Arm64 => Arm64,
        Architecture.X86 => X86,
        _ => null
    };
}
