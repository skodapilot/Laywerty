using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.VisualTree;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Reflection;
using Laywerty.ViewModels;
using Laywerty.Services;
using Laywerty;
using Laywerty.Core;
using Laywerty.Core.Correction;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;
using Laywerty.Windows.Layouts;
using Laywerty.Windows.Lifetime;
using HostProgram = Laywerty.Program;

namespace Laywerty.Host.UiHarness;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["sound-native"])
        {
            using var sound = WindowsSoundService.CreateNative();
            var platform = new WindowsApplicationServices(new WindowsLayoutService(), null, sound: sound);
            bool accepted = platform.PreviewSoundAsync("Pop").AsTask().GetAwaiter().GetResult();
            Console.WriteLine($"One explicit Pop preview: native API accepted={accepted}; audibility not measured.");
            Thread.Sleep(1000);
            return accepted ? 0 : 1;
        }
        if (args.Length == 5 && args[4] is "updates" or "updates-now" or "updates-cancel" or "updates-competing")
            return UpdateExercise.Run(args);
        // Отдельный запуск на каждый язык и тему сохраняет изолированность времени жизни нативного UI и всех
        // данных. Нормальная точка входа хоста владеет блокировкой.
        string directory = Path.Combine(args[0], Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        var theme = Enum.Parse<ThemePreference>(args[3]);
        bool firstLaunch = args is [_, _, _, _, "first-launch"];
        if (!firstLaunch)
            store.Save(new SwitcherSettings()
            {
                ThemePreference = theme,
                IsRuntimeEnabled = true,
                ActiveLayoutIds = [LayoutProjection.UsId, LayoutProjection.RussianId]
            });
        string prefix = $"{args[2]}-{theme}";
        var sounds = new SoundProbe();
        string[] hostArgs = ["--data-directory", directory, "--dictionary-directory", args[1], "--culture", args[2], "--no-system-input"];
        int result = HostProgram.Run(hostArgs,
            async host =>
            {
                try
                {
                    if (firstLaunch)
                        await VerifyFirstLaunchAsync(host, directory);
                    else if (args is [_, _, _, _, "background-exit"])
                        await VerifyBackgroundExitAsync(host, store);
                    else if (args is [_, _, _, _, "background-exit-retry"])
                        await VerifyBackgroundExitAsync(host, store, Path.Combine(directory, "settings.json"));
                    else if (args is [_, _, _, _, "background-exit-timeout"])
                        await VerifyBackgroundExitTimeoutAsync(host, store);
                    else if (args is [_, _, _, _, "background-worker-failure"])
                        await VerifyBackgroundWorkerFailureAsync(host);
                    else
                        await VerifyAsync(host, store, args[0], prefix, directory, args[1], args[2], sounds);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    throw;
                }
            }, soundPlayer: sounds.Play);
        if (result == 0 && args.Length == 4)
        {
            var options = HostOptions.Parse(hostArgs);
            using var nextLease = SingleInstance.TryAcquire(options.InstanceName);
            Assert.NotNull(nextLease);
        }
        return result;
    }

    private static async Task VerifyFirstLaunchAsync(HostSession host, string directory)
    {
        Assert.NotNull(host.Presentation.CurrentSettingsWindow);
        Assert.True(host.Presentation.CurrentSettingsWindow.IsVisible);
        Assert.True(File.Exists(Path.Combine(directory, "settings.json")));
        Assert.True(await host.RequestExitAsync());
        Console.WriteLine("First launch: settings shown and saved before shutdown.");
    }

    private static object? PrivateField(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance);

    private static async Task VerifyBackgroundExitAsync(HostSession host, SettingsStore store, string? lockedSettings = null)
    {
        Assert.False(host.Model.IsBackgroundInputActive);
        var owner = (SettingsOwner)PrivateField(host, "owner")!;
        var statistics = owner.PublishedSettings.Statistics;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = host.StartSystemInputWorker(token =>
        {
            started.SetResult();
            token.WaitHandle.WaitOne();
            // Уже выполняющееся фоновое действие завершается во время выключения.
            statistics.RecordShiftSwitch();
            return Task.CompletedTask;
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        if (lockedSettings is not null)
        {
            using (File.Open(lockedSettings, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(await host.RequestExitAsync());
                Assert.True(worker.IsCompletedSuccessfully);
                Assert.True(host.Model.HasUnsavedChanges);
                Assert.False(host.Presentation.Commands.IsClosing);
                Assert.False(host.Model.IsBackgroundInputActive);
            }
        }

        Assert.True(await host.RequestExitAsync());
        Assert.Equal(1, store.Load().Statistics.ShiftSwitchCount);
        Assert.False(host.Model.IsBackgroundInputActive);
        Console.WriteLine("Background exit: in-flight counter persisted; no native hook installed.");
    }

    private static async Task VerifyBackgroundExitTimeoutAsync(HostSession host, SettingsStore store)
    {
        var owner = (SettingsOwner)PrivateField(host, "owner")!;
        var statistics = owner.PublishedSettings.Statistics;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = host.StartSystemInputWorker(async _ =>
        {
            started.SetResult();
            await complete.Task;
            statistics.RecordShiftSwitch();
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.False(await host.RequestExitAsync());
            Assert.False(host.Presentation.Commands.IsClosing);
            Assert.False(host.Model.IsBackgroundInputActive);
            Assert.False(worker.IsCompleted);
            Assert.Equal(0, store.Load().Statistics.ShiftSwitchCount);
        }
        finally
        {
            complete.SetResult();
        }
        await worker.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await host.RequestExitAsync());
        Assert.Equal(1, store.Load().Statistics.ShiftSwitchCount);
        Console.WriteLine("Background exit timeout: retry persisted the late counter after worker quiescence.");
    }

    private static async Task VerifyBackgroundWorkerFailureAsync(HostSession host)
    {
        Assert.False(host.Model.IsBackgroundInputActive);
        var fault = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void ObserveStatus(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(SettingsViewModel.IsBackgroundInputActive) &&
                !host.Model.IsBackgroundInputActive)
                stopped.TrySetResult(Dispatcher.UIThread.CheckAccess());
        }

        using var diagnostics = new StringWriter();
        var previousError = Console.Error;
        Console.SetError(diagnostics);
        host.Model.PropertyChanged += ObserveStatus;
        try
        {
            var worker = host.StartSystemInputWorker(_ => fault.Task);
            Assert.True(host.Model.IsBackgroundInputActive);
            fault.SetException(new IOException("synthetic worker failure"));
            Assert.True(await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(worker.IsFaulted);
            Assert.False(host.Model.IsBackgroundInputActive);
            Assert.Equal(host.Model.Strings.Get("BackgroundInputUnavailable"), host.Model.BackgroundInputStatus);
            Assert.Contains("synthetic worker failure", diagnostics.ToString());

            // Остановите старого некорректного рабочего потока в UI-потоке до того, как его поставленное в
            // очередь завершение может выполниться; затем замените его другим синтетическим рабочим.
            var oldWorker = host.StartSystemInputWorker(token =>
            {
                token.WaitHandle.WaitOne();
                throw new InvalidOperationException("synthetic stale worker failure");
            });
            Assert.True((bool)typeof(HostSession).GetMethod("StopSystemInput", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(host, null)!);
            Assert.True(oldWorker.IsFaulted);
            var replacement = host.StartSystemInputWorker(async token =>
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            });
            await SettleAsync();
            Assert.Contains("synthetic stale worker failure", diagnostics.ToString());
            Assert.True(host.Model.IsBackgroundInputActive);
            Assert.False(replacement.IsCompleted);
            Assert.True(await host.RequestExitAsync());
            Assert.True(replacement.IsCompletedSuccessfully);
        }
        finally
        {
            host.Model.PropertyChanged -= ObserveStatus;
            Console.SetError(previousError);
        }
        Console.WriteLine("Background worker: failure observed on UI thread; stale failure did not disarm replacement.");
    }

    private static async Task VerifyAsync(HostSession host, SettingsStore store, string output, string prefix,
        string directory, string dictionaries, string culture, SoundProbe sounds)
    {
        var model = host.Model;
        var presentation = host.Presentation;
        Assert.True(model.IsAutoSwitchEnabled);
        Assert.False(model.IsAutoStartAvailable);
        Assert.False(model.IsBackgroundInputActive);
        Assert.False(model.IsElevatedHost);
        Assert.False(model.CanCheckForUpdates);
        Assert.True(model.CanPreviewSound);
        Assert.Empty(sounds.Calls);
        var competingStart = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Laywerty.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string arg in new[] { "--data-directory", directory, "--dictionary-directory", dictionaries, "--culture", culture, "--no-system-input" })
            competingStart.ArgumentList.Add(arg);
        using (var competing = Process.Start(competingStart)!)
        {
            await competing.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(2, competing.ExitCode);
        }
        if (Application.Current!.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException();
        Assert.Null(presentation.CurrentSettingsWindow);
        Assert.Empty(desktop.Windows);
        Assert.True(Assert.Single(TrayIcon.GetIcons(Application.Current)!).IsVisible);
        presentation.ShowSettings();
        Assert.Same(presentation.CurrentSettingsWindow, Assert.Single(desktop.Windows));
        await CaptureAsync(presentation.CurrentSettingsWindow!, output, prefix + "-settings");
        Assert.True(await presentation.Commands.RunAsync(() => model.SetToggleAsync(SettingToggle.UpdatesAutoCheck, true)));
        await VerifyPreviewAsync(host, store, sounds);
        for (int i = 0; i < 3; i++)
        {
            presentation.CurrentSettingsWindow!.Close();
            presentation.ShowSettings();
            await presentation.Commands.RunAsync(model.RefreshAsync);
            await SettleAsync();
            Assert.Same(model, presentation.Commands.Model);
        }
        Assert.True(store.Load().UpdatesAutoCheck);
        presentation.CurrentSettingsWindow!.NavigateTo(Laywerty.Views.SettingsPage.Updates);
        await CaptureAsync(presentation.CurrentSettingsWindow!, output, prefix + "-updates");
        presentation.CurrentSettingsWindow!.NavigateTo(Laywerty.Views.SettingsPage.General);
        await CaptureAsync(presentation.CurrentSettingsWindow!, output, prefix + "-general");
        if (prefix == "ru-Dark")
        {
            using (File.Open(Path.Combine(directory, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(desktop.TryShutdown());
                Assert.False(host.IsFinished);
                Assert.False(presentation.Commands.IsClosing);
            }
            presentation.CurrentSettingsWindow!.Close();
            Assert.Empty(desktop.Windows);

            int exitCount = 0;
            desktop!.Exit += (_, _) =>
            {
                exitCount++;
                Assert.True(host.IsFinished);
                Assert.False(host.Sound!.IsAvailable);
                Assert.False(store.Load().IsRuntimeEnabled);
                Console.WriteLine($"{prefix}: desktop shutdown request drained and saved.");
            };
            Assert.True(desktop.TryShutdown());
            Assert.Equal(1, exitCount);
        }
        else
        {
            Assert.True(await presentation.RequestExitAsync());
            Assert.False(store.Load().IsRuntimeEnabled);
            Assert.False(host.Sound!.IsAvailable);
        }
        Console.WriteLine($"{prefix}: actual host composition, preferences and shutdown passed.");
    }

    private static async Task VerifyPreviewAsync(HostSession host, SettingsStore store, SoundProbe sounds)
    {
        var model = host.Model;
        var commands = host.Presentation.Commands;
        Assert.True(await commands.RunAsync(() => model.SetToggleAsync(SettingToggle.Sound, false)));
        Assert.True(await commands.RunAsync(() => model.SetSoundAsync("OldSound")));
        host.Presentation.ShowSettings(Laywerty.Views.SettingsPage.Sounds);
        var window = host.Presentation.CurrentSettingsWindow!;
        await SettleAsync();
        var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(control => control.Name == "LayoutSoundName");
        Assert.Contains("OldSound", picker.SelectedItem!.ToString());
        var preview = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "PreviewSound");
        Assert.True(preview.IsEnabled);
        ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(preview)).Invoke();
        await SettleAsync();
        await commands.WaitForIdleAsync();
        await AssertCuesAsync(host, sounds, 1, "SystemDefault");
        Assert.Equal("OldSound", store.Load().LayoutSoundName);
        picker.SelectedIndex = 0; // Нет.
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.Equal("None", store.Load().LayoutSoundName);
        ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(preview)).Invoke();
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.Equal(model.Strings.Get("SoundPreviewSilent"), model.Message);
        await AssertCuesAsync(host, sounds, 1);
        Assert.Equal("None", store.Load().LayoutSoundName);
        picker.SelectedIndex = 2; // Стекло.
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.Equal("Glass", store.Load().LayoutSoundName);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), control => control.Name == "SaveSound");
        Assert.True(await commands.RunAsync(() => model.SetToggleAsync(SettingToggle.Sound, true)));
        await AssertCuesAsync(host, sounds, 1);
    }

    private static async Task AssertCuesAsync(HostSession host, SoundProbe sounds, int count, string? last = null)
    {
        await host.Sound!.PendingPlayback.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(count, sounds.Calls.Count);
        if (last is not null)
            Assert.Equal(last, sounds.Calls.Last());
    }

    private sealed class SoundProbe
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public bool Fail { get; set; }
        public bool Play(string alias)
        {
            Calls.Enqueue(alias);
            if (Fail)
                throw new IOException("synthetic audio failure");
            return true;
        }
    }

    private static async Task SettleAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Task.Delay(80);
    }

    private static async Task CaptureAsync(Window window, string output, string name)
    {
        await SettleAsync();
        var size = PixelSize.FromSize(window.ClientSize, 1);
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(output, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
