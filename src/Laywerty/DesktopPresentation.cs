using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Laywerty.ViewModels;
using Laywerty.Views;
using Laywerty.Core.Settings;

namespace Laywerty;

/// <summary>
/// Платформонезависимое представление настольного приложения. Хост предоставляет единственную рабочую модель
/// и окончательное асинхронное завершение. Вызывайте в потоке интерфейса, используя режим явного завершения
/// настольного приложения.
/// </summary>
public sealed class DesktopPresentation
{
    private readonly Application application;
    private readonly SettingsViewModel model;
    private readonly Version version;
    private readonly Func<Task> finishHostShutdown;
    private readonly Action<Avalonia.Controls.Window>? observeWindow;
    private readonly TrayController tray;
    private SettingsWindow? settings;
    private Window? elevatedHostWarning;

    private DesktopPresentation(Application application, SettingsViewModel model, Version version,
        Func<Task> finishHostShutdown, Action<Avalonia.Controls.Window>? observeWindow, Func<bool>? prepareToStop)
    {
        this.application = application;
        this.model = model;
        this.version = version;
        this.finishHostShutdown = finishHostShutdown;
        this.observeWindow = observeWindow;
        Commands = new PresentationCommands(model, prepareToStop);
        tray = new TrayController(application, Commands, ShowSettings,
            async () => await RequestExitAsync());
        model.PropertyChanged += ModelChanged;
        ApplyTheme();
    }

    public PresentationCommands Commands { get; }
    /// <summary>Разрешить текущую поверхность настроек во время вызова выбора файла.</summary>
    public SettingsWindow? CurrentSettingsWindow => settings;

    public static async Task<DesktopPresentation> StartAsync(Application application, SettingsViewModel model,
        Version version, Func<Task> finishHostShutdown,
        Action<Avalonia.Controls.Window>? observeWindow = null, Func<bool>? prepareToStop = null,
        bool showSettingsOnStart = true)
    {
        await model.RefreshAsync();
        var presentation = new DesktopPresentation(application, model, version, finishHostShutdown, observeWindow, prepareToStop);
        try
        {
            if (showSettingsOnStart)
                presentation.ShowSettings(SettingsPage.General);
            if (model.IsElevatedHost)
                presentation.ShowElevatedHostWarning();
            return presentation;
        }
        catch
        {
            presentation.CloseViews();
            throw;
        }
    }

    public void ShowSettings(SettingsPage page = SettingsPage.General)
    {
        if (Commands.IsClosing)
            return;
        if (settings is null)
        {
            settings = new SettingsWindow(model, version, Commands, async () => await RequestExitAsync(), page);
            settings.Closed += (_, _) => settings = null;
            observeWindow?.Invoke(settings);
        }
        settings.NavigateTo(page);
        settings.Show();
        settings.Activate();
    }

    private void ShowElevatedHostWarning()
    {
        var strings = model.Strings;
        string title = strings.Get("ElevatedHostTitle");
        var heading = PresentationStyle.Text(title);
        heading.Classes.Add("sectionTitle");
        heading.Classes.Add("statusWarning");
        var close = new Button
        {
            Content = strings.Get("Close"),
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true
        };
        var window = new Window
        {
            Title = title,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = settings is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Classes = { "switcher" },
            Content = new Border
            {
                Classes = { "group" },
                Margin = new Thickness(8),
                Child = new StackPanel
                {
                    Spacing = 8,
                    Children = { heading, PresentationStyle.Text(strings.Get("ElevatedHostWarning")), close }
                }
            }
        };
        close.Click += (_, _) => window.Close();
        elevatedHostWarning = window;
        window.Closed += (_, _) => elevatedHostWarning = null;
        observeWindow?.Invoke(window);
        if (settings is { } owner)
            window.Show(owner);
        else
            window.Show();
        window.Activate();
    }

    /// <summary>
    /// Остановить и дождаться завершения немедленно, даже во время ожидающей передачи файла; дождаться
    /// всех команд представления перед финальным обратным вызовом хоста.
    /// Неудавшийся сохранение или остановка оставляет окно настроек доступным для повторной попытки.
    /// Хост отвечает за остановку фоновой обработки и завершение выбора файла.
    /// Модель представления все еще принадлежит хосту.</summary>
    public async Task<bool> RequestExitAsync()
    {
        if (Commands.IsClosing)
            return false;
        Task<bool>? acceptedDraft = settings?.ApplyLegacySoundAsync();
        if (!await Commands.StopAndDrainAsync(acceptedDraft))
        {
            bool draftNotApplied = acceptedDraft is not null &&
                (!acceptedDraft.IsCompletedSuccessfully || !acceptedDraft.Result);
            ShowSettings(draftNotApplied ? SettingsPage.Sounds : SettingsPage.General);
            return false;
        }
        CloseViews();
        await finishHostShutdown();
        return true;
    }

    private void CloseViews()
    {
        model.PropertyChanged -= ModelChanged;
        tray.Dispose();
        elevatedHostWarning?.Close();
        settings?.Close();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SettingsViewModel.Settings))
            ApplyTheme();
        if (args.PropertyName == nameof(SettingsViewModel.Strings) && settings is { } oldWindow)
        {
            var page = oldWindow.CurrentPage;
            var position = oldWindow.Position;
            double width = oldWindow.Width;
            double height = oldWindow.Height;
            var windowState = oldWindow.WindowState;
            bool warningVisible = elevatedHostWarning is not null;
            elevatedHostWarning?.Close();
            oldWindow.Close();
            ShowSettings(page);
            if (settings is { } newWindow)
            {
                newWindow.RestoreNavigationFrom(oldWindow);
                newWindow.Width = width;
                newWindow.Height = height;
                newWindow.Position = position;
                newWindow.WindowState = windowState;
                if (warningVisible)
                    ShowElevatedHostWarning();
            }
        }
    }

    private void ApplyTheme() =>
        application.RequestedThemeVariant = PresentationStyle.Theme(model.Settings?.ThemePreference ?? ThemePreference.System);
}
