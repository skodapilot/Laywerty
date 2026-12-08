using Laywerty.ViewModels;

namespace Laywerty;

/// <summary>
/// Жизненный цикл команд в потоке интерфейса общий для обоих окон и трея. Хост может отменить или завершить
/// диалоги выбора файлов при ожидании завершения работы.
/// </summary>
public sealed class PresentationCommands(SettingsViewModel model, Func<bool>? prepareToStop = null)
{
    private readonly HashSet<Task> pending = [];

    public SettingsViewModel Model { get; } = model;
    public bool IsClosing { get; private set; }
    public event Action? ClosingChanged;

    public async Task<bool> RunAsync(Func<ValueTask<bool>> execute)
    {
        if (IsClosing)
            return false;

        return await TrackAsync(execute);
    }

    /// <summary>Отслеживать очистку владельца даже тогда, когда обычное обращение к команде
    /// закрыто.</summary>
    public async Task RunCleanupAsync(Func<ValueTask> cleanup)
    {
        await TrackAsync(async () =>
        {
            await cleanup();
            return true;
        });
    }

    private async Task<bool> TrackAsync(Func<ValueTask<bool>> execute)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Add(completion.Task);
        try { return await execute(); }
        finally
        {
            pending.Remove(completion.Task);
            completion.SetResult();
        }
    }

    public async Task WaitForIdleAsync()
    {
        // Остановка или последующее продолжение в UI может быть завершено, пока
        // ранее задание передачи файла всё ещё не выполнено.
        while (pending.Count != 0)
            await Task.WhenAll(pending.ToArray());
    }

    /// <summary>Закрыть доступ к командам, остановить/дождаться незавершённых операций, затем дождаться
    /// остальных команд.</summary>
    public Task<bool> StopAndDrainAsync() => StopAndDrainAsync(null);

    internal async Task<bool> StopAndDrainAsync(Task<bool>? acceptedDraft)
    {
        if (IsClosing)
            return false;

        IsClosing = true;
        ClosingChanged?.Invoke();
        bool completed = false;
        try
        {
            if (prepareToStop is not null && !prepareToStop())
                return false;
            bool stopped = await TrackAsync(Model.StopAsync);
            await WaitForIdleAsync();
            bool draftApplied = acceptedDraft is null || await acceptedDraft;
            // Предpending импорт может применить изменения и потерпеть неудачу в сохранении после
            // того, как сама остановка сохранила. В этом случае необходимо сохранять поверхность повторных
            // попыток.
            completed = stopped && draftApplied && !Model.HasUnsavedChanges;
            return completed;
        }
        finally
        {
            if (!completed)
            {
                IsClosing = false;
                ClosingChanged?.Invoke();
            }
        }
    }
}
