using System.Security.Principal;

namespace Laywerty.Windows.Lifetime;

/// <summary>
/// Содержит время жизни именованного объекта ядра для одного экземпляра на интерактивную сессию и
/// пользователя. Блокировка может быть освобождена в любом потоке.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private Mutex? mutex;

    private SingleInstance(Mutex mutex) => this.mutex = mutex;

    public static SingleInstance? TryAcquire() => TryAcquire("Desktop");

    /// <summary>Возвращает null, если блокировка с таким же идентификатором приложения уже
    /// существует.</summary>
    public static SingleInstance? TryAcquire(string instanceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);
        if (instanceName.Length > 100 || instanceName.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_')))
            throw new ArgumentException("Invalid instance name.", nameof(instanceName));

        using var identity = WindowsIdentity.GetCurrent();
        string userSid = identity.User?.Value ?? throw new InvalidOperationException("Current user SID is unavailable.");
        string name = $@"Local\Laywerty.{userSid}.{instanceName}";
        // Не захватывайте мьютекс: создание атомарно, и сохранение его дескриптора открытым резервирует имя
        // до освобождения блокировки или завершения процесса.
        var mutex = new Mutex(false, name, out bool createdNew);
        if (createdNew)
            return new SingleInstance(mutex);

        mutex.Dispose();
        return null;
    }

    public void Dispose() => Interlocked.Exchange(ref mutex, null)?.Dispose();
}
