using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Laywerty.Windows.Updates;

/// <summary>Проверяет свойства пакета без запуска действий Windows Installer.</summary>
internal static class MsiPackageIdentity
{
    internal static void Verify(string path, string version)
        => Verify(path, version, WindowsReleaseTarget.X64);

    internal static void Verify(string path, string version, WindowsReleaseTarget target)
    {
        Check(MsiOpenDatabase(path, IntPtr.Zero, out uint database));
        try
        {
            var properties = ReadProperties(database);
            if (properties.GetValueOrDefault("ProductName") != "Laywerty" ||
                properties.GetValueOrDefault("ProductVersion") != version ||
                !string.Equals(properties.GetValueOrDefault("UpgradeCode"), MsiInstallation.UpgradeCode,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty(properties.GetValueOrDefault("ALLUSERS")))
                throw new InvalidDataException("MSI product identity does not match its release.");

            Check(MsiGetSummaryInformation(database, null, 0, out uint summary));
            try
            {
                var template = new StringBuilder(256);
                uint length = (uint)template.Capacity;
                Check(MsiSummaryInfoGetProperty(summary, 7, out uint type, out _, out _, template, ref length));
                if (type != 30 || !template.ToString().StartsWith(target.MsiTemplate, StringComparison.Ordinal))
                    throw new InvalidDataException("MSI does not target the release architecture.");
                length = 0;
                Check(MsiSummaryInfoGetProperty(summary, 15, out type, out int wordCount, out _, null, ref length));
                if (type != 3 || (wordCount & 8) == 0)
                    throw new InvalidDataException("MSI does not declare unelevated installation.");
            }
            finally { MsiCloseHandle(summary); }
        }
        finally { MsiCloseHandle(database); }
    }

    private static Dictionary<string, string> ReadProperties(uint database)
    {
        Check(MsiDatabaseOpenView(database, "SELECT `Property`, `Value` FROM `Property`", out uint view));
        try
        {
            Check(MsiViewExecute(view, 0));
            var properties = new Dictionary<string, string>(StringComparer.Ordinal);
            while (true)
            {
                uint result = MsiViewFetch(view, out uint record);
                if (result == 259)
                    return properties;
                Check(result);
                try { properties.Add(ReadString(record, 1), ReadString(record, 2)); }
                finally { MsiCloseHandle(record); }
            }
        }
        finally { MsiCloseHandle(view); }
    }

    private static string ReadString(uint record, uint field)
    {
        var value = new StringBuilder(1024);
        uint length = (uint)value.Capacity;
        Check(MsiRecordGetString(record, field, value, ref length));
        return value.ToString();
    }

    private static void Check(uint status)
    {
        if (status != 0)
            throw new InvalidDataException($"Could not read MSI metadata (Windows Installer error {status}).");
    }

    [DllImport("msi.dll", EntryPoint = "MsiOpenDatabaseW", CharSet = CharSet.Unicode)]
    private static extern uint MsiOpenDatabase(string path, IntPtr persist, out uint database);

    [DllImport("msi.dll", EntryPoint = "MsiDatabaseOpenViewW", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenView(uint database, string query, out uint view);

    [DllImport("msi.dll")]
    private static extern uint MsiViewExecute(uint view, uint record);

    [DllImport("msi.dll")]
    private static extern uint MsiViewFetch(uint view, out uint record);

    [DllImport("msi.dll", EntryPoint = "MsiRecordGetStringW", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordGetString(uint record, uint field, StringBuilder value, ref uint length);

    [DllImport("msi.dll", EntryPoint = "MsiGetSummaryInformationW", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetSummaryInformation(uint database, string? path, uint updateCount, out uint summary);

    [DllImport("msi.dll", EntryPoint = "MsiSummaryInfoGetPropertyW", CharSet = CharSet.Unicode)]
    private static extern uint MsiSummaryInfoGetProperty(uint summary, uint property, out uint type,
        out int integer, out FILETIME date, StringBuilder? value, ref uint length);

    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);
}
