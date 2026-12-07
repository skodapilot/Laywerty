using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

[assembly: InternalsVisibleTo("Laywerty.Windows.Tests")]

namespace Laywerty.Windows.Lifetime;

public enum AutoStartStatus
{
    Absent,
    Registered,
    DifferentCommand
}

/// <summary>Подтвержденная текущая запись. Null команды указывает на некорректные, слишком большие или
/// неподдерживаемые данные.</summary>
public sealed record AutoStartRegistrationValue(RegistryValueKind Kind, string? Command);

/// <summary>Изолирует регистрацию конкретного приложения для текущего пользователя.</summary>
public interface IAutoStartRegistration
{
    /// <summary>Возвращает null только в случае подтвержденного отсутствия. Ошибки чтения должны вызывать
    /// исключения.</summary>
    AutoStartRegistrationValue? ReadValue();
    void WriteCommand(string command);
    void RemoveValue();
}

/// <summary>
/// Управляет только записью запуска текущего пользователя для приложения, по явному запросу.
/// Создание или инспектирование этого сервиса никогда не регистрирует приложение.
/// </summary>
public sealed class AutoStartService
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Laywerty";
    private const int MaximumCommandLength = 260;
    private readonly string command;
    private readonly IAutoStartRegistration registration;

    public AutoStartService(string executablePath) : this(executablePath, new CurrentUserRegistration(RunPath, ValueName)) { }

    public AutoStartService(string executablePath, IAutoStartRegistration registration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (!Path.IsPathFullyQualified(executablePath) ||
            executablePath.Any(character => char.IsControl(character) || character is '"' or '<' or '>' or '|' or '*' or '?') ||
            !string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A fully qualified executable path is required.", nameof(executablePath));

        string fullPath = Path.GetFullPath(executablePath);
        string root = Path.GetPathRoot(fullPath)!;
        if (fullPath.AsSpan(root.Length).Contains(':') || root.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new ArgumentException("A normal executable file path is required.", nameof(executablePath));

        command = $"\"{fullPath}\"";
        // Документированный лимит ключа Run включает всю командную строку.
        if (command.Length > MaximumCommandLength)
            throw new ArgumentException("The startup command exceeds 260 characters.", nameof(executablePath));

        this.registration = registration ?? throw new ArgumentNullException(nameof(registration));
    }

    /// <summary>Отчет о регистрации, а не о том, выполнит ли Windows его при входе в систему.</summary>
    public AutoStartStatus GetStatus() => registration.ReadValue() switch
    {
        null => AutoStartStatus.Absent,
        { Kind: RegistryValueKind.String } value when value.Command == command => AutoStartStatus.Registered,
        _ => AutoStartStatus.DifferentCommand
    };

    /// <summary>
    /// Явный выбор включения или отключения. Возвращает true только если обратное чтение подтверждает
    /// запрашиваемое состояние регистрации. Ошибки доступа к реестру передаются вызывающему.
    /// </summary>
    public bool SetEnabled(bool enabled)
    {
        var expected = enabled ? AutoStartStatus.Registered : AutoStartStatus.Absent;
        if (GetStatus() == expected)
            return true;
        if (enabled)
            registration.WriteCommand(command);
        else
            registration.RemoveValue();
        return GetStatus() == expected;
    }

    internal sealed class CurrentUserRegistration(string keyPath, string valueName) : IAutoStartRegistration
    {
        private const int ErrorSuccess = 0;
        private const int ErrorFileNotFound = 2;
        private const int ErrorMoreData = 234;
        private const uint KeyQueryValue = 0x0001;
        private const uint KeySetValue = 0x0002;
        private static readonly UnicodeEncoding StrictUnicode = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

        public AutoStartRegistrationValue? ReadValue()
        {
            using var key = OpenKey(KeyQueryValue);
            if (key is null)
                return null;

            // Прочитать тип и необработанные байты за один запрос. RegistryKey.GetValue может вернуть
            // значение по умолчанию при ошибках чтения или для неподдерживаемого типа. Никакая команда длиной
            // больше этого буфера не может быть ожидаемой записью Run.
            var data = new byte[(MaximumCommandLength + 1) * sizeof(char)];
            uint length = (uint)data.Length;
            int result = RegQueryValueExW(key, valueName, 0, out uint type, data, ref length);
            if (result == ErrorFileNotFound)
                return null;
            if (result == ErrorMoreData)
                return new(RegistryValueKind.Unknown, null);
            if (result != ErrorSuccess)
                throw new Win32Exception(result, "Could not read startup registration.");

            var kind = GetRegistryValueKind(type);
            if (kind != RegistryValueKind.String)
                return new(kind, null);

            // RegQueryValueEx не гарантирует правильное завершение. Не нормализуйте поврежденные данные в
            // видимо точную команду.
            if (length < sizeof(char) || length > data.Length || length % sizeof(char) != 0 ||
                data[length - 2] != 0 || data[length - 1] != 0)
                return new(kind, null);
            try
            {
                string command = StrictUnicode.GetString(data, 0, (int)length - sizeof(char));
                return new(kind, command.Contains('\0') ? null : command);
            }
            catch (DecoderFallbackException)
            {
                return new(kind, null);
            }
        }

        private static RegistryValueKind GetRegistryValueKind(uint type)
        {
            // RegistryValueKind.None использует -1, в отличие от нативного REG_NONE (0).
            if (type == 0)
                return RegistryValueKind.None;
            return type <= int.MaxValue && Enum.IsDefined((RegistryValueKind)type)
                ? (RegistryValueKind)type
                : RegistryValueKind.Unknown;
        }

        public void WriteCommand(string command)
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath);
            key.SetValue(valueName, command, RegistryValueKind.String);
        }

        public void RemoveValue()
        {
            using var key = OpenKey(KeySetValue);
            if (key is null)
                return;

            int result = RegDeleteValueW(key, valueName);
            if (result is not (ErrorSuccess or ErrorFileNotFound))
                throw new Win32Exception(result, "Could not remove startup registration.");
        }

        private SafeRegistryHandle? OpenKey(uint access)
        {
            // Предопределенный дескриптор текущего пользователя заимствован; возвращаемый дескриптор
            // подключенного ключа принадлежит вызывающей стороне и освобождается ею.
            using var root = new SafeRegistryHandle((nint)(int)RegistryHive.CurrentUser, ownsHandle: false);
            int result = RegOpenKeyExW(root, keyPath, 0, access, out SafeRegistryHandle key);
            if (result == ErrorSuccess && !key.IsInvalid)
                return key;

            key.Dispose();
            if (result == ErrorFileNotFound)
                return null;
            if (result == ErrorSuccess)
                throw new IOException("Startup registration key opened with an invalid handle.");
            throw new Win32Exception(result, "Could not open startup registration key.");
        }

        // Эти API возвращают LSTATUS напрямую, а не значение GetLastError.
        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int RegOpenKeyExW(SafeRegistryHandle key, string subKey, uint options,
            uint access, out SafeRegistryHandle result);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int RegQueryValueExW(SafeRegistryHandle key, string valueName, nint reserved,
            out uint type, [Out] byte[] data, ref uint dataLength);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int RegDeleteValueW(SafeRegistryHandle key, string valueName);
    }
}
