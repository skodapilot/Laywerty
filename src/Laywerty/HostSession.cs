using System.Security.Principal;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Laywerty;
using Laywerty.Resources;
using Laywerty.Services;
using Laywerty.ViewModels;
using Laywerty.Windows.Layouts;
using Laywerty.Windows.Lifetime;
using Laywerty.Windows.SystemInput;
using Laywerty.Windows.Updates;

namespace Laywerty;

/// <summary>Единая композиция приложения в потоке интерфейса, независимая от жизненного цикла отдельных
/// окон.</summary>
internal sealed class HostSession
{
    private readonly IClassicDesktopStyleApplicationLifetime desktop;
    private readonly SettingsOwner owner;
    private readonly HostUpdateService updates;
    private readonly WindowsApplicationServices applicationServices;
    private readonly DispatcherTimer updateTimer = new() { Interval = UpdatePolicy.FirstCheckDelay };
    private readonly object systemInputSnapshotGate = new();
    private int refreshPosted;
    private bool finished;
    private bool handlingDesktopShutdown;
    private bool backgroundInputAllowed;
    private bool resumeBackgroundAfterFailedExit;
    private SystemInputHook? systemHook;
    private SystemInputCoordinator? systemCoordinator;
    private Action<SystemInputEvent>? systemInputSink;
    private CancellationTokenSource? systemInputCts;
    private Task? systemInputWorker;

    private HostSession(IClassicDesktopStyleApplicationLifetime desktop, SettingsOwner owner,
        WindowsLayoutService layouts, SettingsViewModel model, HostUpdateService updates,
        WindowsSoundService? sound, WindowsApplicationServices applicationServices)
    {
        this.desktop = desktop;
        this.owner = owner;
        this.updates = updates;
        this.applicationServices = applicationServices;
        Sound = sound;
        Layouts = layouts;
        Model = model;
        updateTimer.Tick += UpdateElapsed;
        updates.Changed += model.NotifyUpdateStatus;
    }

    public WindowsLayoutService Layouts { get; }
    public SettingsViewModel Model { get; }
    public WindowsSoundService? Sound { get; }
    public DesktopPresentation Presentation { get; private set; } = null!;
    public int ExitCode { get; set; }

    public static async Task<HostSession> StartAsync(Application application,
        IClassicDesktopStyleApplicationLifetime desktop, HostOptions options, HostUpdateFixture? updateFixture = null,
        Func<string, bool>? soundPlayer = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        var strings = new UiStrings(options.Culture);
        var layouts = new WindowsLayoutService();
        bool? elevated = null;
        try { elevated = IsElevatedHost(); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Laywerty: could not determine host elevation: {ex.Message}");
        }
        bool interactive = Environment.UserInteractive;
        bool regularUser = ArmsBackgroundInput(true, elevated, interactive);
        var sound = soundPlayer is not null ? new WindowsSoundService(soundPlayer) :
            Environment.UserInteractive ? WindowsSoundService.CreateNative() : null;
        // Загрузка данных не обращается к интерфейсу и не запускает фоновую обработку.
        var owner = await Task.Run(() => HostData.LoadAsync(options));
        bool firstLaunch = !File.Exists(Path.Combine(options.DataDirectory, HostData.SettingsName));
        HostSession? session = null;
        SettingsViewModel? model = null;
        var updates = await Task.Run(() => HostUpdateService.Create(options, owner,
            regularUser ? updateFixture?.ExecutablePath ?? Environment.ProcessPath : null,
            () => session?.Presentation?.CurrentSettingsWindow is { IsActive: true } &&
                !session.Presentation.Commands.IsClosing
                ? new UpdateEligibility(null, false, false, null)
                : new UpdateEligibility(null, null, null, null),
            () => model!.PersistHostChangesAsync(), updateFixture?.Transport, msiFixture: updateFixture?.Msi));
        var platform = new WindowsApplicationServices(layouts, CreateAutoStart(options), updates, sound,
            isElevated: elevated == true);
        var files = new HostFiles(options, (transfer, name) =>
            HostFiles.PickAsync(session?.Presentation?.CurrentSettingsWindow, strings, transfer, name));
        model = new SettingsViewModel(owner, platform, files, new AvaloniaUiDispatcher(), strings);
        session = new HostSession(desktop, owner, layouts, model, updates, sound, platform);
        try
        {
            session.Presentation = await DesktopPresentation.StartAsync(application, model, platform.AppVersion,
                session.FinishAsync, observeWindow: session.ObserveWindow, prepareToStop: session.PrepareToStop,
                showSettingsOnStart: firstLaunch || owner.RecoveredLocalData || owner.HasSessionOnlyData || !owner.HasBaseDictionary);
            if (firstLaunch)
                await session.Presentation.Commands.RunAsync(model.PersistHostChangesAsync);
            model.NotifyStartupWarnings(owner);
        }
        catch
        {
            session.finished = true;
            session.updateTimer.Tick -= session.UpdateElapsed;
            updates.Changed -= model.NotifyUpdateStatus;
            updates.Dispose();
            sound?.Dispose();
            model.Dispose();
            throw;
        }
        session.Presentation.Commands.ClosingChanged += session.ClosingChanged;
        if (updates.CanCheck)
            session.updateTimer.Start();
        session.PostRefresh();
        session.backgroundInputAllowed = owner.HasBaseDictionary && ArmsBackgroundInput(options.EnableSystemInput, elevated, interactive);
        if (session.backgroundInputAllowed)
            session.ArmBackgroundInput();
        else if (options.EnableSystemInput && owner.HasBaseDictionary)
            Console.Error.WriteLine("Laywerty: background input is off: the host does not run as a regular user.");
        return session;
    }

    /// <summary>
    /// Активирует фоновый ввод в обычном режиме программы с использованием загруженных
    /// данных владельца. Сбой никогда не мешает хосту начать работу и оставляет статус
    /// "не запущен".</summary>
    private void ArmBackgroundInput()
    {
        try
        {
            var platform = new NativeSystemInputPlatform(Layouts);
            var hook = systemHook = new SystemInputHook(platform);
            SystemInputCoordinator coordinator;
            lock (systemInputSnapshotGate)
            {
                // Подпишитесь до чтения первого экземпляра, чтобы публикация владельца не была потеряна во
                // время активации.
                owner.SettingsPublished += OwnerSettingsPublished;
                systemCoordinator = coordinator = new SystemInputCoordinator(platform, Layouts, BuildSnapshot())
                {
                    LearningSink = owner.ApplyLearningFeedback
                };
            }
            coordinator.ToggleAutoSwitchRequested += BackgroundToggleRequested;
            coordinator.StatisticsChanged += BackgroundStatisticsChanged;

            // Функция обратного вызова хука должна быть быстрой и без выделения памяти, поэтому она только
            // помещает переведенное событие в очередь. Тяжелая конвейерная логика координатора (чтение
            // контекста, обнаружение, SendInput) выполняется на отдельном рабочем потоке, который читает из
            // ограниченного канала. Отключение синхронных продолжений гарантирует, что рабочий поток никогда
            // не будет выполняться в том же потоке хука при пробуждении по записи.
            var channel = Channel.CreateBounded<SystemInputEvent>(new BoundedChannelOptions(64)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest,
                AllowSynchronousContinuations = false
            });
            long lastInputTimestamp = 0;
            coordinator.HasNewerInput = timestamp => Volatile.Read(ref lastInputTimestamp) > timestamp;
            Action<SystemInputEvent> sink = e =>
            {
                if (!e.IsInjected)
                    Volatile.Write(ref lastInputTimestamp, e.HookTimestamp ?? TimeProvider.System.GetTimestamp());
                channel.Writer.TryWrite(e);
            };
            systemInputSink = sink;
            hook.EventRaised += sink;

            coordinator.Start();
            if (!hook.TryStart())
            {
                StopSystemInput();
                Console.Error.WriteLine(
                    "Laywerty: system input did not arm: the low-level keyboard hook could not be installed.");
                return;
            }

            StartSystemInputWorker(token => DrainSystemInputAsync(channel, coordinator, token));
        }
        catch (Exception ex)
        {
            StopSystemInput();
            Console.Error.WriteLine($"Laywerty: system input did not arm: {ex.Message}");
        }
    }

    internal Task StartSystemInputWorker(Func<CancellationToken, Task> drain)
    {
        Dispatcher.UIThread.VerifyAccess();
        var cts = systemInputCts = new CancellationTokenSource();
        var token = cts.Token;
        var worker = systemInputWorker = Task.Run(() => drain(token));
        applicationServices.IsBackgroundInputActive = true;
        Model.NotifyHostCapabilities();
        _ = ObserveSystemInputWorkerAsync(worker, token);
        return worker;
    }

    private async Task ObserveSystemInputWorkerAsync(Task worker, CancellationToken token)
    {
        try
        {
            await worker.ConfigureAwait(false);
            if (!token.IsCancellationRequested)
                Console.Error.WriteLine("Laywerty: system input worker stopped unexpectedly.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Ожидается во время завершения работы.
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Laywerty: system input worker failed: {ex.Message}");
        }

        Dispatcher.UIThread.Post(() =>
        {
            // После неудачного выхода новый фоновый обработчик уже может быть запущен к моменту доставки
            // события завершения в поток интерфейса.
            if (ReferenceEquals(systemInputWorker, worker))
                StopSystemInput();
        });
    }

    /// <summary>
    /// Освобождает ограниченный канал событий на выделенном рабочем потоке, выполняя последовательно конвейер
    /// принятия решений координатора вне обратного вызова хука. Когда канал простаивает в течение короткого
    /// времени, рабочий поток управляет истечением срока действия жеста координатора, чтобы одиночный Shift
    /// сработал без последующего события.
    /// </summary>
    private static async Task DrainSystemInputAsync(Channel<SystemInputEvent> channel,
        SystemInputCoordinator coordinator, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (channel.Reader.TryRead(out var e))
                {
                    coordinator.OnEvent(e);
                    continue;
                }

                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
                linked.CancelAfter(TimeSpan.FromMilliseconds(50));
                try
                {
                    await channel.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    // Событие, пришедшее одновременно с тайм-аутом, обрабатывается раньше одиночного Shift.
                    long idleAt = TimeProvider.System.GetTimestamp();
                    if (!channel.Reader.TryPeek(out _))
                        coordinator.AdvanceGestures(idleAt);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Нормальное завершение работы: рабочий поток отменяется, когда путь ввода системы прекращается.
        }
    }

    private SystemInputSnapshot BuildSnapshot()
    {
        return owner.PublishedInput;
    }

    private void OwnerSettingsPublished(object? sender, EventArgs e)
    {
        lock (systemInputSnapshotGate)
        {
            systemCoordinator?.UpdateSnapshot(BuildSnapshot());
        }
    }

    // Событие возникает на рабочем потоке координатора: собственные команды приложения изменяются,
    // сохраняются и публикуются; отказанная команда ничего не меняет.
    private void BackgroundToggleRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(async () =>
        {
            if (finished || Presentation is null)
                return;
            await Presentation.Commands.RunAsync(() =>
                Model.SetToggleAsync(SettingToggle.AutoSwitch, !Model.IsAutoSwitchEnabled));
        });

    private void BackgroundStatisticsChanged(object? sender, EventArgs e) => PostRefresh();

    internal static bool IsElevatedHost()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static bool ArmsBackgroundInput(bool enableSystemInput, bool? elevated, bool interactive) =>
        enableSystemInput && elevated == false && interactive;

    private static AutoStartService? CreateAutoStart(HostOptions options)
    {
        if (options.IsIsolated ||
            !options.UsesStandardDictionaryLocation ||
            Environment.ProcessPath is not { } path ||
            !string.Equals(Path.GetFileName(path), "Laywerty.exe", StringComparison.OrdinalIgnoreCase))
            return null;
        try { return new AutoStartService(path); }
        catch (ArgumentException) { return null; }
    }

    private void ObserveWindow(Window window)
    {
        // Только эти окна владельца получают уведомления о локали ввода. Никакие сообщения клавиатуры или
        // внешние данные окон не обрабатываются.
        nint LanguageChanged(nint hwnd, uint msg, nint wParam, nint lParam, ref bool handled)
        {
            if (msg == 0x0051) // WM_INPUTLANGCHANGE
            {
                PostRefresh();
            }
            return 0;
        }
        void Activated(object? sender, EventArgs args) => PostRefresh();
        Win32Properties.CustomWndProcHookCallback callback = LanguageChanged;
        Win32Properties.AddWndProcHookCallback(window, callback);
        window.Activated += Activated;
        window.Closed += (_, _) =>
        {
            window.Activated -= Activated;
            Win32Properties.RemoveWndProcHookCallback(window, callback);
        };
    }

    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref refreshPosted, 1) != 0)
            return;
        Dispatcher.UIThread.Post(async () =>
        {
            Interlocked.Exchange(ref refreshPosted, 0);
            if (finished || Presentation is null || Presentation.Commands.IsClosing)
                return;
            await Presentation.Commands.RunAsync(() => Model.RefreshAsync(preserveMessage: true));
        });
    }

    private void ClosingChanged()
    {
        if (Presentation.Commands.IsClosing)
        {
            updateTimer.Stop();
            updates.CancelPending();
        }
        else
        {
            if (resumeBackgroundAfterFailedExit)
            {
                resumeBackgroundAfterFailedExit = false;
                ArmBackgroundInput();
            }
            PostRefresh();
            if (updates.CanCheck)
                updateTimer.Start();
        }
    }

    private async void UpdateElapsed(object? sender, EventArgs args)
    {
        if (finished || Presentation.Commands.IsClosing || Model.IsBusy || Model.HasUnsavedChanges)
            return;
        if (!updates.CanCheck)
        {
            updateTimer.Stop();
            return;
        }
        if (Model.Settings is { } settings && updates.NeedsAutomaticWork(settings))
            await Presentation.Commands.RunAsync(Model.RunAutomaticUpdatesAsync);
    }

    private bool PrepareToStop()
    {
        // Останавливаем фоновый обработчик перед окончательным сохранением владельцем. После неудачного
        // выхода можно повторно запустить только ранее запущенный исправный обработчик.
        var worker = systemInputWorker;
        bool wasActive = backgroundInputAllowed && applicationServices.IsBackgroundInputActive &&
            worker is { IsCompleted: false };
        bool stopped = StopSystemInput();
        resumeBackgroundAfterFailedExit = stopped && wasActive && worker is { IsCompletedSuccessfully: true };
        return stopped;
    }

    private bool StopSystemInput()
    {
        // Выполняется в потоке интерфейса. Обратный вызов перехвата только помещает события в ограниченный
        // канал; координатор работает в отдельном рабочем потоке, а не в потоке перехвата. Отменяем
        // обработчик и отключаем перехват перед ожиданием завершения.
        // Если обработчик завис, отклоняем выход вместо сохранения счётчиков, которые ещё может изменить
        // выполняющаяся операция.
        SystemInputHook? hook = systemHook;
        SystemInputCoordinator? coordinator;
        lock (systemInputSnapshotGate)
        {
            owner.SettingsPublished -= OwnerSettingsPublished;
            coordinator = systemCoordinator;
        }
        Action<SystemInputEvent>? sink = systemInputSink;
        CancellationTokenSource? cts = systemInputCts;
        Task? worker = systemInputWorker;
        systemHook = null;
        systemInputSink = null;
        bool wasActive = applicationServices.IsBackgroundInputActive;
        applicationServices.IsBackgroundInputActive = false;
        if (wasActive)
            Model.NotifyHostCapabilities();
        if (coordinator is not null)
        {
            coordinator.ToggleAutoSwitchRequested -= BackgroundToggleRequested;
            coordinator.StatisticsChanged -= BackgroundStatisticsChanged;
        }
        cts?.Cancel();
        if (hook is not null && sink is not null)
            hook.EventRaised -= sink;
        hook?.Dispose();

        if (worker is not null)
        {
            try
            {
                // Ограничиваем время ожидания завершения, чтобы выход не зависал из-за зависшего обработчика.
                if (!worker.Wait(TimeSpan.FromSeconds(2)))
                {
                    Console.Error.WriteLine("Laywerty: system input worker did not stop; retry exit after it finishes.");
                    return false;
                }
            }
            catch (AggregateException)
            {
                // Наблюдатель завершения сообщает об ошибке; обработчик, завершившийся с ошибкой, уже
                // остановлен, поэтому можно продолжить очистку.
            }
        }

        coordinator?.Stop();
        lock (systemInputSnapshotGate)
            systemCoordinator = null;
        systemInputCts = null;
        systemInputWorker = null;
        cts?.Dispose();
        return true;
    }

    public async Task<bool> RequestExitAsync() =>
        finished || await Presentation.RequestExitAsync();

    internal bool TryExitForDesktopShutdown()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (handlingDesktopShutdown || Presentation.Commands.IsClosing)
            return false;

        // Restart Manager ожидает результат до возврата из WM_QUERYENDSESSION.
        // Вложенный цикл позволяет асинхронному сохранению завершиться в потоке интерфейса.
        handlingDesktopShutdown = true;
        try
        {
            var frame = new DispatcherFrame();
            using var timeout = DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromSeconds(4));
            var exit = RequestExitAsync();
            if (!exit.IsCompleted)
            {
                exit.GetAwaiter().OnCompleted(() => frame.Continue = false);
                Dispatcher.UIThread.PushFrame(frame);
            }

            return exit.IsCompleted && exit.GetAwaiter().GetResult();
        }
        finally
        {
            handlingDesktopShutdown = false;
        }
    }

    private async Task FinishAsync()
    {
        finished = true;
        updateTimer.Stop();
        updateTimer.Tick -= UpdateElapsed;
        updates.Changed -= Model.NotifyUpdateStatus;
        Sound?.Dispose();
        Presentation.Commands.ClosingChanged -= ClosingChanged;
        await Presentation.Commands.WaitForIdleAsync();
        updates.Dispose();
        Model.Dispose();
        // При системном запросе Avalonia сама завершит рабочий цикл после подтверждения.
        if (!handlingDesktopShutdown)
            desktop.Shutdown(ExitCode);
    }

    public bool IsFinished => finished;

    // После возврата рабочего цикла Avalonia и освобождения блокировки экземпляра.
    internal Task<bool> StartPreparedMsiAsync() => updates.StartPreparedMsiAsync();
}
