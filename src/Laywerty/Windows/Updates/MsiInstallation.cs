using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Laywerty.Installation;

namespace Laywerty.Windows.Updates;

/// <summary>Идентичность установленного для текущего пользователя MSI Laywerty.</summary>
internal static class MsiInstallation
{
    internal const string UpgradeCode = "{E65E94ED-BC8F-41D8-BB26-0F3A810E95E5}";

    internal static bool IsSupportedWindows(Architecture architecture, Version windowsVersion) =>
        WindowsReleaseTarget.ForArchitecture(architecture) is { } target && windowsVersion >= target.MinimumWindowsVersion;

    internal static InstalledRelease? Read(string executablePath)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != RuntimeInformation.OSArchitecture ||
            !IsSupportedWindows(RuntimeInformation.OSArchitecture, Environment.OSVersion.Version))
            return null;
        string expectedDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Laywerty");
        if (!HostPath.SameIdentity(HostPath.InspectFile(executablePath).Identity,
                HostPath.InspectFile(Path.Combine(expectedDirectory, "Laywerty.exe")).Identity))
            return null;
        string runningVersion = Version.Parse(typeof(MsiInstallation).Assembly
            .GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version).ToString(3);
        InstalledRelease? result = null;
        for (uint index = 0; ; index++)
        {
            var product = new StringBuilder(39);
            uint status = MsiEnumRelatedProducts(UpgradeCode, 0, index, product);
            if (status == 259)
                return result;
            if (status != 0)
                throw new IOException("Could not enumerate installed Laywerty MSI products.");
            string? version = ReadProperty(product.ToString(), "VersionString");
            if (version is null)
                continue;
            string? location = ReadProperty(product.ToString(), "InstallLocation");
            if (location is null || version != runningVersion ||
                !HostPath.SameIdentity(HostPath.InspectDirectory(location).Identity,
                    HostPath.InspectDirectory(expectedDirectory).Identity) || result is not null)
                return null;
            var parsed = Version.Parse(version);
            result = new(MsiReleaseVersion.BuildNumber(parsed), version, executablePath);
        }
    }

    private static string? ReadProperty(string product, string property)
    {
        // Запрашиваем только невозвышенную установку текущего пользователя (USERUNMANAGED).
        uint length = 2048;
        var value = new StringBuilder((int)length);
        uint status = MsiGetProductInfoEx(product, null, 2, property, value, ref length);
        return status switch
        {
            0 => value.ToString(),
            1605 or 1608 => null,
            _ => throw new IOException("Could not read installed Laywerty MSI product information.")
        };
    }

    [DllImport("msi.dll", EntryPoint = "MsiEnumRelatedProductsW", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, StringBuilder productCode);

    [DllImport("msi.dll", EntryPoint = "MsiGetProductInfoExW", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetProductInfoEx(string productCode, string? userSid, uint context,
        string property, StringBuilder value, ref uint length);
}
