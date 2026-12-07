namespace Laywerty.Windows.Updates;

/// <summary>Монотонная нумерация трёхкомпонентных версий Windows Installer.</summary>
internal static class MsiReleaseVersion
{
    public static long BuildNumber(Version version)
    {
        if (version.Major > 255 || version.Minor > 255 || version.Build is < 0 or > 65535 ||
            version.Revision != -1)
            throw new InvalidDataException("Invalid Windows Installer product version.");
        return (version.Major * 256L + version.Minor) * 65536L + version.Build;
    }
}
