using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Laywerty.Services;
using Laywerty.Core.Platform;

namespace Laywerty;

/// <summary>Воспроизведение системных звуков по возможности. Одновременно выполняется не более одного
/// нативного запуска; сигналы не накапливаются в очереди.</summary>
internal sealed class WindowsSoundService(Func<string, bool> play) : IDisposable
{
    private const string DefaultAlias = "SystemDefault";
    private readonly object gate = new();
    private Task<bool> pending = Task.FromResult(true);
    private bool disposed;

    private static readonly ImmutableArray<(SoundChoice Choice, string? Alias)> Sounds =
    [
        (new("None", "SoundChoiceNone"), null),
        (new("Pop", "SoundChoicePop"), DefaultAlias),
        (new("Glass", "SoundChoiceGlass"), "SystemAsterisk"),
        (new("Ping", "SoundChoicePing"), "SystemQuestion"),
        (new("Basso", "SoundChoiceBasso"), "SystemExclamation")
    ];

    public static ImmutableArray<SoundChoice> Choices { get; } = Sounds.Select(sound => sound.Choice).ToImmutableArray();

    public static string? ResolveAlias(string storedName)
    {
        foreach (var sound in Sounds)
            if (sound.Choice.Name == storedName)
                return sound.Alias;
        return DefaultAlias;
    }

    public static string? ToggleCue(bool master, string name) => master ? ResolveAlias(name) : null;

    public bool IsAvailable { get { lock (gate) return !disposed; } }

    // Вызывающая сторона может наблюдать завершение, не удерживая блокировку воспроизведения или интерфейса.
    public Task<bool> PendingPlayback { get { lock (gate) return pending; } }

    public static WindowsSoundService CreateNative() => new(PlaySystemAlias);

    public Task<bool> PlayAsync(string storedName) => Start(ResolveAlias(storedName));

    public async ValueTask<bool> PreviewAsync(string storedName)
    {
        // Запуск устройства может зависнуть даже с SND_ASYNC. Ограничьте явное ожидание
        // команды без освобождения слота в полёте раньше времени.
        try { return await PlayAsync(storedName).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { return false; }
    }

    public void PlayToggle(SettingsSnapshot settings) =>
        _ = Start(ToggleCue(settings.IsSoundEnabled, settings.LayoutSoundName));

    private Task<bool> Start(string? alias)
    {
        lock (gate)
        {
            if (disposed)
                return Task.FromResult(false);
            if (alias is null)
                return Task.FromResult(true);
            if (!pending.IsCompleted)
                return Task.FromResult(false);
            pending = Task.Run(() =>
            {
                try
                {
                    lock (gate)
                        if (disposed)
                            return false;
                    return play(alias);
                }
                catch (Exception)
                {
                    // Ошибки аудио не могут повлиять на уже подтверждённую операцию.
                    return false;
                }
            });
            return pending;
        }
    }

    public void Dispose()
    {
        // Нативный вызов, который уже был принят, может завершиться позже. Не ждите его,
        // запустите другую команду или остановите неподходящее аудио процесса/системы при выходе.
        lock (gate)
            disposed = true;
    }

    private static bool PlaySystemAlias(string alias)
    {
        const uint async = 0x0001;       // SND_ASYNC
        const uint noDefault = 0x0002;   // SND_NODEFAULT
        const uint noStop = 0x0010;      // SND_NOSTOP
        const uint systemAlias = 0x00010000; // SND_ALIAS
        const uint system = 0x00200000;  // SND_SYSTEM
        return PlaySoundW(alias, 0, async | noDefault | noStop | systemAlias | system);
    }

    [DllImport("winmm.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySoundW(string sound, nint module, uint flags);
}
