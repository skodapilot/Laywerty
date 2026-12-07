using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;
using Laywerty.Resources;
using Laywerty.Windows.Lifetime;
using Laywerty.Windows.Updates;
using System.Globalization;

namespace Laywerty;

// Только изолированный внутренний тестовый GUI-хост может предоставить эту точку доступа. Исполняемый CLI не
// может заменить свой запущенный идентификатор или транспорт.
internal sealed record HostUpdateFixture(string ExecutablePath, IUpdateTransport Transport, HostMsiFixture? Msi = null);

public static class Program
{
    [STAThread]
    public static int Main(string[] args) => Run(args);

    // Контролируемый GUI-хост использует тот же путь входа и изолированные параметры CLI;
    // его наблюдатель вызывается только после нормальной композиции.
    internal static int Run(string[] args, Func<HostSession, Task>? ready = null, HostUpdateFixture? updateFixture = null,
        Func<string, bool>? soundPlayer = null)
    {
        HostOptions options;
        try { options = HostOptions.Parse(args); }
        catch (Exception)
        {
            return ShowFailure(new UiStrings(CultureInfo.CurrentUICulture), "StartupOptionsInvalid");
        }
        if (updateFixture is not null && (!options.IsIsolated || ready is null))
            throw new ArgumentException("The update fixture requires an isolated observed host.");
        if (soundPlayer is not null && (!options.IsIsolated || ready is null))
            throw new ArgumentException("The sound fixture requires an isolated observed host.");

        SingleInstance? lease;
        try { lease = SingleInstance.TryAcquire(options.InstanceName); }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Laywerty: single-instance initialization failed ({exception.GetType().Name}).");
            return ShowFailure(new UiStrings(options.Culture), "StartupFailed");
        }
        if (lease is null)
        {
            Console.Error.WriteLine(new UiStrings(options.Culture).Get("AlreadyRunning"));
            return 2;
        }

        HostSession? session = null;
        int exitCode;
        using (lease)
        {
            exitCode = BuildAvaloniaApp(desktop =>
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                bool startupFailed = false;
                bool shutdownPending = false;
                desktop.ShutdownRequested += (_, request) =>
                {
                    if (startupFailed)
                        return;
                    if (session is not null)
                        request.Cancel = !session.TryExitForDesktopShutdown();
                    else
                    {
                        request.Cancel = true;
                        shutdownPending = true;
                    }
                };
                desktop.Exit += (_, exit) =>
                {
                    if (session?.IsFinished == true)
                        exit.ApplicationExitCode = session.ExitCode;
                };
                Dispatcher.UIThread.Post(async () =>
                {
                    try
                    {
                        session = await HostSession.StartAsync(Application.Current!, desktop, options, updateFixture, soundPlayer);
                    }
                    catch (Exception exception)
                    {
                        Console.Error.WriteLine($"Laywerty: startup failed ({exception.GetType().Name}).");
#if DEBUG
                        Console.Error.WriteLine(exception.StackTrace);
#endif
                        startupFailed = true;
                        ShowFailureWindow(desktop, new UiStrings(options.Culture), "StartupFailed");
                        return;
                    }
                    if (shutdownPending)
                    {
                        await session.RequestExitAsync();
                        return;
                    }
                    if (ready is not null)
                    {
                        try { await ready(session); }
                        catch (Exception)
                        {
                            session.ExitCode = 1;
                            await session.RequestExitAsync();
                        }
                    }
                });
            }).StartWithClassicDesktopLifetime([]);
        }
        if (exitCode == 0 && session?.IsFinished == true &&
            !session.StartPreparedMsiAsync().GetAwaiter().GetResult())
            return 1;
        return exitCode;
    }

    private static int ShowFailure(UiStrings strings, string key) =>
        BuildAvaloniaApp(desktop =>
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.UIThread.Post(() => ShowFailureWindow(desktop, strings, key));
        }).StartWithClassicDesktopLifetime([]);

    private static void ShowFailureWindow(IClassicDesktopStyleApplicationLifetime desktop, UiStrings strings, string key)
    {
        var close = new Button { Content = strings.Get("Close") };
        var window = new Window
        {
            Title = strings.Get("AppName"), Width = 480, Height = 240,
            Content = new StackPanel
            {
                Margin = new Thickness(24), Spacing = 16,
                Children =
                {
                    new TextBlock { Text = strings.Get(key), TextWrapping = TextWrapping.Wrap },
                    close
                }
            }
        };
        window.Closed += (_, _) => desktop.Shutdown(1);
        close.Click += (_, _) => window.Close();
        window.Show();
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect();

    private static AppBuilder BuildAvaloniaApp(Action<IClassicDesktopStyleApplicationLifetime> configure) =>
        AppBuilder.Configure(() => new App { ConfigureDesktop = configure }).UsePlatformDetect();
}
