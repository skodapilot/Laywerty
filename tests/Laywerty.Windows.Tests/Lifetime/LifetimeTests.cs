using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;
using Laywerty.Core.Settings;
using Laywerty.Windows.Lifetime;

namespace Laywerty.Windows.Tests.Lifetime;

public class LifetimeTests
{
    [Fact]
    public void SingleInstanceLeaseExcludesAnotherInstanceUntilDisposed()
    {
        string name = Guid.NewGuid().ToString("N");
        using var first = SingleInstance.TryAcquire(name);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(name));
        using var unrelated = SingleInstance.TryAcquire(Guid.NewGuid().ToString("N"));
        Assert.NotNull(unrelated);
        first.Dispose();

        using var next = SingleInstance.TryAcquire(name);
        Assert.NotNull(next);
        first.Dispose();
        Assert.Null(SingleInstance.TryAcquire(name));
    }

    [Fact]
    public async Task InstanceLeaseCanBeDisposedOnAnotherThread()
    {
        string name = Guid.NewGuid().ToString("N");
        using var first = SingleInstance.TryAcquire(name);
        Assert.NotNull(first);
        await Task.Run(first.Dispose);
        using var next = SingleInstance.TryAcquire(name);
        Assert.NotNull(next);
    }

    [Fact]
    public void AutostartRemainsAbsentUntilExplicitlyEnabledAndIsIndependentOfRuntimeConsent()
    {
        var settings = new SwitcherSettings { IsRuntimeEnabled = true };
        var registration = new FakeRegistration();
        var service = new AutoStartService(@"C:\Program Files\Laywerty\Laywerty.exe", registration);

        Assert.False(settings.IsAutoStartEnabled);
        Assert.Equal(AutoStartStatus.Absent, service.GetStatus());
        Assert.Equal(0, registration.Writes);
        Assert.True(service.SetEnabled(true));
        Assert.Equal(new AutoStartRegistrationValue(RegistryValueKind.String,
            "\"C:\\Program Files\\Laywerty\\Laywerty.exe\""), registration.Value);
        Assert.Equal(AutoStartStatus.Registered, service.GetStatus());
        Assert.True(service.SetEnabled(true));
        Assert.Equal(1, registration.Writes);
        Assert.True(service.SetEnabled(false));
        Assert.Equal(AutoStartStatus.Absent, service.GetStatus());
        Assert.Null(registration.Value);
        Assert.True(settings.IsRuntimeEnabled);
        Assert.False(settings.IsAutoStartEnabled);
    }

    [Fact]
    public void StaleOrMalformedRegistrationIsReportedAndReplacedOnlyByExplicitOptIn()
    {
        var registration = new FakeRegistration
        {
            Value = new(RegistryValueKind.String, @"C:\Old\Laywerty.exe")
        };
        var service = new AutoStartService(@"C:\New\Laywerty.exe", registration);

        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
        Assert.Equal(0, registration.Writes);
        Assert.True(service.SetEnabled(true));
        Assert.Equal(new AutoStartRegistrationValue(RegistryValueKind.String,
            "\"C:\\New\\Laywerty.exe\""), registration.Value);
        registration.Value = new(RegistryValueKind.DWord, null);
        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
        Assert.True(service.SetEnabled(false));
        Assert.Null(registration.Value);
    }

    [Fact]
    public void AutostartReadBackFailureIsNotReportedAsEnabledOrDisabled()
    {
        var registration = new FakeRegistration { IgnoreChanges = true };
        var service = new AutoStartService(@"C:\App\Laywerty.exe", registration);

        Assert.False(service.SetEnabled(true));
        Assert.Equal(AutoStartStatus.Absent, service.GetStatus());
        registration.Value = new(RegistryValueKind.String, "\"C:\\App\\Laywerty.exe\"");
        Assert.False(service.SetEnabled(false));
        Assert.Equal(AutoStartStatus.Registered, service.GetStatus());
    }

    [Fact]
    public void ExactCommandOfWrongTypeDoesNotConfirmRegistration()
    {
        var registration = new FakeRegistration
        {
            Value = new(RegistryValueKind.ExpandString, "\"C:\\App\\Laywerty.exe\""),
            IgnoreChanges = true
        };
        var service = new AutoStartService(@"C:\App\Laywerty.exe", registration);

        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
        Assert.False(service.SetEnabled(true));
        Assert.Equal(1, registration.Writes);
        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
    }

    [Theory]
    [InlineData(RegistryValueKind.String)]
    [InlineData(RegistryValueKind.Unknown)]
    public void MalformedOrUnsupportedPresentValueMustBeRemovedBeforeOptOutIsConfirmed(RegistryValueKind kind)
    {
        var registration = new FakeRegistration
        {
            Value = new(kind, null),
            IgnoreChanges = true
        };
        var service = new AutoStartService(@"C:\App\Laywerty.exe", registration);

        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
        Assert.False(service.SetEnabled(false));
        Assert.Equal(1, registration.Writes);
        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());

        registration.IgnoreChanges = false;
        Assert.True(service.SetEnabled(false));
        Assert.Null(registration.Value);
        Assert.Equal(AutoStartStatus.Absent, service.GetStatus());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InitialReadFailurePropagatesWithoutMutatingRegistration(bool enabled)
    {
        var failure = new IOException("Test registration cannot be read.");
        var registration = new FakeRegistration
        {
            Value = new(RegistryValueKind.Unknown, null),
            ReadFailure = failure
        };
        var service = new AutoStartService(@"C:\App\Laywerty.exe", registration);

        Assert.Same(failure, Assert.Throws<IOException>(() => service.GetStatus()));
        Assert.Same(failure, Assert.Throws<IOException>(() => service.SetEnabled(enabled)));
        Assert.Equal(0, registration.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadBackFailurePropagatesEvenAfterMutation(bool enabled)
    {
        var failure = new IOException("Test registration read-back failed.");
        var registration = new FakeRegistration
        {
            Value = enabled ? null : new(RegistryValueKind.String, "\"C:\\App\\Laywerty.exe\""),
            ReadBackFailure = failure
        };
        var service = new AutoStartService(@"C:\App\Laywerty.exe", registration);

        Assert.Same(failure, Assert.Throws<IOException>(() => service.SetEnabled(enabled)));
        Assert.Equal(1, registration.Writes);
    }

    [Fact]
    public void FailedRemovalPropagatesWithoutConfirmingDeregistration()
    {
        var failure = new UnauthorizedAccessException("Test deletion denied.");
        var registration = new FakeRegistration
        {
            Value = new(RegistryValueKind.Unknown, null),
            RemoveFailure = failure
        };
        var service = new AutoStartService(@"C:\App\Laywerty.exe", registration);

        Assert.Same(failure, Assert.Throws<UnauthorizedAccessException>(() => service.SetEnabled(false)));
        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
    }

    [Fact]
    public void IsolatedRegistryConfirmsMissingKeyMissingValueAndExactStringKind()
    {
        using var temporary = new TemporaryRegistration();
        var service = new AutoStartService(@"C:\Программы\Laywerty.exe", temporary.Registration);

        Assert.Equal(AutoStartStatus.Absent, service.GetStatus());
        Assert.True(service.SetEnabled(false));
        using (var missingKey = Registry.CurrentUser.OpenSubKey(temporary.KeyPath))
            Assert.Null(missingKey);

        using var key = temporary.CreateKey();
        key.SetValue("Unrelated", "keep");
        Assert.Equal(AutoStartStatus.Absent, service.GetStatus());
        Assert.True(service.SetEnabled(true));
        Assert.Equal(RegistryValueKind.String, key.GetValueKind(temporary.ValueName));
        Assert.Equal("\"C:\\Программы\\Laywerty.exe\"", key.GetValue(temporary.ValueName));
        Assert.Equal(AutoStartStatus.Registered, service.GetStatus());
        Assert.True(service.SetEnabled(false));
        Assert.DoesNotContain(temporary.ValueName, key.GetValueNames());
        Assert.Equal("keep", key.GetValue("Unrelated"));
        Assert.Equal(AutoStartStatus.Absent, service.GetStatus());
    }

    [Fact]
    public void IsolatedExpandableStringWithExactCommandRequiresExplicitRepair()
    {
        using var temporary = new TemporaryRegistration();
        using var key = temporary.CreateKey();
        key.SetValue(temporary.ValueName, "\"C:\\App\\Laywerty.exe\"", RegistryValueKind.ExpandString);
        var service = new AutoStartService(@"C:\App\Laywerty.exe", temporary.Registration);

        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
        Assert.True(service.SetEnabled(true));
        Assert.Equal(RegistryValueKind.String, key.GetValueKind(temporary.ValueName));
        Assert.Equal(AutoStartStatus.Registered, service.GetStatus());
    }

    [Fact]
    public void IsolatedUnsupportedRegistryTypeIsPresentAndRemovedOnOptOut()
    {
        using var temporary = new TemporaryRegistration();
        using var key = temporary.CreateKey();
        // REG_RESOURCE_LIST (8) — существующий тип реестра, который RegistryKey.GetValue не декодирует. Это
        // только значение в изолированном тестовом ключе.
        temporary.SetRawValue(key, 8, [0, 0, 0, 0]);
        var service = new AutoStartService(@"C:\App\Laywerty.exe", temporary.Registration);

        Assert.Contains(temporary.ValueName, key.GetValueNames());
        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
        Assert.True(service.SetEnabled(false));
        Assert.DoesNotContain(temporary.ValueName, key.GetValueNames());
        Assert.Equal(AutoStartStatus.Absent, service.GetStatus());
    }

    [Fact]
    public void IsolatedUnterminatedStringCannotConfirmExactCommand()
    {
        using var temporary = new TemporaryRegistration();
        using var key = temporary.CreateKey();
        byte[] unterminated = Encoding.Unicode.GetBytes("\"C:\\App\\Laywerty.exe\"X");
        // Сохраняйте символ, отличный от NUL, сразу после объявленных данных: некоторые
        // версии Windows добавляют терминатор, если находят его там.
        temporary.SetRawValue(key, 1, unterminated, unterminated.Length - sizeof(char));
        var service = new AutoStartService(@"C:\App\Laywerty.exe", temporary.Registration);

        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
        Assert.True(service.SetEnabled(true));
        Assert.Equal(AutoStartStatus.Registered, service.GetStatus());
    }

    [Fact]
    public void IsolatedOversizedValueIsPresentAndRemovedOnOptOut()
    {
        using var temporary = new TemporaryRegistration();
        using var key = temporary.CreateKey();
        key.SetValue(temporary.ValueName, new string('x', 500), RegistryValueKind.String);
        var service = new AutoStartService(@"C:\App\Laywerty.exe", temporary.Registration);

        Assert.Equal(AutoStartStatus.DifferentCommand, service.GetStatus());
        Assert.True(service.SetEnabled(false));
        Assert.DoesNotContain(temporary.ValueName, key.GetValueNames());
        Assert.Equal(AutoStartStatus.Absent, service.GetStatus());
    }

    [Fact]
    public void IsolatedMaximumLengthCommandIsConfirmedWithoutTruncation()
    {
        using var temporary = new TemporaryRegistration();
        string path = @"C:\App\" + new string('a', 247) + ".exe";
        string expected = $"\"{path}\"";
        Assert.Equal(260, expected.Length);
        var service = new AutoStartService(path, temporary.Registration);

        Assert.True(service.SetEnabled(true));
        Assert.Equal(AutoStartStatus.Registered, service.GetStatus());
        using var key = temporary.CreateKey();
        Assert.Equal(expected, key.GetValue(temporary.ValueName));
        Assert.Equal(RegistryValueKind.String, key.GetValueKind(temporary.ValueName));
    }

    [Theory]
    [InlineData("Laywerty.exe")]
    [InlineData(@"C:Laywerty.exe")]
    [InlineData("C:\\App\\Qwerty\"Switcher.exe")]
    [InlineData(@"C:\App\Laywerty.dll")]
    [InlineData("C:\\App\\Qwerty\nSwitcher.exe")]
    [InlineData(@"C:\App\Qwerty*.exe")]
    [InlineData(@"C:\App\Qwerty:Switcher.exe")]
    public void InvalidExecutableCommandIsRejectedBeforeRegistration(string path)
    {
        var registration = new FakeRegistration();
        Assert.Throws<ArgumentException>(() => new AutoStartService(path, registration));
        Assert.Equal(0, registration.Writes);
    }

    [Fact]
    public void CommandExceedingWindowsRunLimitIsRejected()
    {
        var registration = new FakeRegistration();
        var path = @"C:\" + new string('a', 260) + ".exe";
        Assert.Throws<ArgumentException>(() => new AutoStartService(path, registration));
        Assert.Equal(0, registration.Writes);
    }

    private sealed class FakeRegistration : IAutoStartRegistration
    {
        public AutoStartRegistrationValue? Value { get; set; }
        public bool IgnoreChanges { get; set; }
        public Exception? ReadFailure { get; set; }
        public Exception? ReadBackFailure { get; set; }
        public Exception? RemoveFailure { get; set; }
        public int Writes { get; private set; }

        public AutoStartRegistrationValue? ReadValue()
        {
            if (ReadFailure is not null)
                throw ReadFailure;
            if (Writes > 0 && ReadBackFailure is not null)
                throw ReadBackFailure;
            return Value;
        }

        public void WriteCommand(string command)
        {
            Writes++;
            if (!IgnoreChanges)
                Value = new(RegistryValueKind.String, command);
        }
        public void RemoveValue()
        {
            if (RemoveFailure is not null)
                throw RemoveFailure;
            Writes++;
            if (!IgnoreChanges)
                Value = null;
        }
    }

    private sealed class TemporaryRegistration : IDisposable
    {
        public string KeyPath { get; } = $@"Software\Laywerty.Tests-{Guid.NewGuid():N}";
        public string ValueName => "Registration";
        public IAutoStartRegistration Registration => new AutoStartService.CurrentUserRegistration(KeyPath, ValueName);

        public RegistryKey CreateKey() => Registry.CurrentUser.CreateSubKey(KeyPath);

        public void SetRawValue(RegistryKey key, uint type, byte[] data, int? dataLength = null) =>
            Assert.Equal(0, RegSetValueExW(key.Handle, ValueName, 0, type, data, (uint)(dataLength ?? data.Length)));

        public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int RegSetValueExW(SafeRegistryHandle key, string valueName, uint reserved,
            uint type, [In] byte[] data, uint dataLength);
    }
}
