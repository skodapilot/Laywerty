using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Presenters;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Laywerty;
using Laywerty.Services;
using Laywerty.UI.Tests;
using Laywerty.Views;
using Laywerty.ViewModels;
using Laywerty.Core.Settings;
using Laywerty.Core.Detection;
using System.Text;
using System.Text.Json.Nodes;

namespace Laywerty.UI.UiHarness;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure<HarnessApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

internal sealed class HarnessApp : App
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("A desktop lifetime is required.");
        ConfigureDesktop = lifetime =>
        {
            lifetime.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await VerifyAsync(desktop.Args![0]);
                    desktop.Shutdown(0);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    desktop.Shutdown(1);
                }
            });
        };
        base.OnFrameworkInitializationCompleted();
    }

    private async Task VerifyAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        VerifyPreviewResources();
        await VerifyElevatedHostWarningAsync(directory);
        await VerifyTrayFeedbackAsync(directory);
        await VerifyInterfaceLanguageAsync();
        foreach (string culture in new[] { "en", "ru" })
        foreach (ThemePreference theme in new[] { ThemePreference.Light, ThemePreference.Dark })
        {
            using var fixture = new SettingsFixture(new SwitcherSettings
            {
                IsRuntimeEnabled = true,
                ActiveLayoutIds = ["us", "ru"],
                ThemePreference = theme
            }, culture);
            fixture.CurrentLayout = fixture.Layouts[2];
            fixture.SeedLearning();
            fixture.LiveSettings.Statistics.AutoSwitchCount = 1800;
            var commands = new PresentationCommands(fixture.Model);
            await fixture.Model.RefreshAsync();
            int initialMutations = fixture.MutationCount;
            var settings = new SettingsWindow(fixture.Model, fixture.AppVersion, commands, requestExit: () => Task.CompletedTask);
            settings.Show();
            await SettleAsync();
            VerifyWindowBackgroundCorners(settings);
            Assert.NotNull(settings.Icon);
            Assert.Null(settings.FindControl<Border>("BorderHeader"));
            Assert.DoesNotContain(Find<ListBox>(settings, "Navigation").Items.OfType<ListBoxItem>(),
                item => item.Tag?.ToString() == "Backup");
            var selectedMenuItem = Assert.IsType<ListBoxItem>(Find<ListBox>(settings, "Navigation").SelectedItem);
            var exitButton = Find<Button>(settings, "Exit");
            VerifyNavigationOrder(Find<ListBox>(settings, "Navigation"));
            foreach (var item in Find<ListBox>(settings, "Navigation").Items.OfType<ListBoxItem>())
            {
                var page = Assert.IsType<SettingsPage>(item.Tag);
                string key = page switch
                {
                    SettingsPage.Exceptions => "ExceptionsTitle",
                    SettingsPage.Learning => "LearningTitle",
                    _ => page.ToString()
                };
                VerifyNavigationEntry(item, fixture.Model.Strings.Get(key));
            }
            VerifyNavigationEntry(exitButton, fixture.Model.Strings.Get("Exit"));
            var exitPosition = exitButton.TranslatePoint(default, settings)!.Value;
            var navigationPosition = Find<ListBox>(settings, "Navigation").TranslatePoint(default, settings)!.Value;
            Assert.Equal(navigationPosition.X, exitPosition.X, precision: 1);
            Assert.Equal(settings.ClientSize.Height - 8, exitPosition.Y + exitButton.Bounds.Height, precision: 1);
            Assert.Equal(selectedMenuItem.Padding, exitButton.Padding);
            Assert.Equal(selectedMenuItem.MinHeight, exitButton.MinHeight);
            var navigationScroll = Find<ListBox>(settings, "Navigation").GetVisualDescendants().OfType<ScrollViewer>()
                .Single(viewer => viewer.Name == "PART_ScrollViewer");
            Assert.False(navigationScroll.AllowAutoHide);
            var menuContent = navigationScroll.GetVisualDescendants().OfType<ScrollContentPresenter>()
                .Single(presenter => presenter.Name == "PART_ContentPresenter");
            Assert.Equal(1, Grid.GetColumnSpan(menuContent));
            var menuHighlight = selectedMenuItem.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_ContentPresenter");
            Assert.Equal(new CornerRadius(4), menuHighlight.CornerRadius);
            Assert.All(settings.GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("group")),
                border => Assert.Equal(new CornerRadius(4), border.CornerRadius));
            var toggle = Find<ToggleSwitch>(settings, "AutoSwitch");
            var switchBorders = toggle.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Name is "OuterBorder" or "SwitchKnobBounds").ToArray();
            Assert.Equal(2, switchBorders.Length);
            Assert.All(switchBorders, border => Assert.Equal(new CornerRadius(4), border.CornerRadius));
            var hotkeyCards = new List<Border>();
            foreach (string key in new[] { "SingleShift", "DoubleShift", "SplitShift" })
            {
                var hotkey = Find<ToggleSwitch>(settings, key);
                var card = hotkey.GetVisualAncestors().OfType<Border>()
                    .First(border => border.Classes.Contains("group"));
                hotkeyCards.Add(card);
                var description = card.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => Equals(text.Tag, $"{key}Description"));
                var label = Assert.IsType<TextBlock>(hotkey.IsChecked == true ? hotkey.OnContent : hotkey.OffContent);
                Assert.Equal(label.TranslatePoint(default, card)!.Value.X,
                    description.TranslatePoint(default, card)!.Value.X, precision: 1);
            }
            Assert.Equal(3, hotkeyCards.Distinct().Count());
            Assert.Equal(initialMutations, fixture.MutationCount);
            Assert.Null(settings.FindControl<Button>("Refresh"));
            Assert.Null(settings.FindControl<TextBlock>("CommandMessage"));
            Assert.Empty(settings.GetVisualDescendants().OfType<NotificationCard>());
            await CaptureAsync(settings, directory, $"{culture}-{theme}-settings");
            Assert.Equal(theme == ThemePreference.Light ? ThemeVariant.Light : ThemeVariant.Dark, settings.ActualThemeVariant);
            Assert.Equal("ru", fixture.Model.CurrentLayout?.Id);
            await CapturePagesAsync(settings, directory, $"{culture}-{theme}");
            settings.NavigateTo(SettingsPage.General);
            await SettleAsync();
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<Button>(), button => button.Name == "ResetStatistics");
            settings.NavigateTo(SettingsPage.Statistics);
            await SettleAsync();
            Click(settings, "ResetStatistics");
            Assert.Equal(1800, fixture.LiveSettings.Statistics.AutoSwitchCount);
            await VerifyWarningAsync(settings, fixture, "ResetStatisticsConfirmation");
            PressFocusedSpace(settings, "CancelConfirmation");
            Assert.False(settings.FindControl<Border>("ConfirmationPanel")!.IsVisible);
            Assert.Null(settings.FindControl<TextBlock>("ConfirmationText")!.Text);
            Assert.Null(AutomationProperties.GetLabeledBy(settings.FindControl<Button>("Confirm")!));
            Assert.Equal(fixture.Model.Strings.Get("Confirm"),
                ControlAutomationPeer.CreatePeerForElement(settings.FindControl<Button>("Confirm")!).GetName());
            Assert.Equal(1800, fixture.LiveSettings.Statistics.AutoSwitchCount);
            Click(settings, "ResetStatistics");
            await VerifyWarningAsync(settings, fixture, "ResetStatisticsConfirmation");
            ConfirmWithKeyboard(settings);
            await commands.WaitForIdleAsync();
            Assert.Equal(0, fixture.LiveSettings.Statistics.AutoSwitchCount);
            settings.NavigateTo(SettingsPage.General);
            await SettleAsync();
            SetCheck(settings, "AutoSwitch", false);
            await SettleAsync();
            await commands.WaitForIdleAsync();
            Assert.False(fixture.IsAutoSwitchEnabled);
            if (culture == "en" && theme == ThemePreference.Light)
            {
                await SettleAsync();
                AssertNotification(settings, fixture.Model.Message);
                await Task.Delay(TimeSpan.FromMilliseconds(300));
                await CaptureAsync(settings, directory, "settings-notification");
                await Task.Delay(TimeSpan.FromSeconds(5));
                await SettleAsync();
                Assert.DoesNotContain(settings.GetVisualDescendants().OfType<NotificationCard>(),
                    card => !card.IsClosed && !card.IsClosing);
            }
            settings.NavigateTo(SettingsPage.Exceptions);
            await SettleAsync();
            Find<TextBox>(settings, "NewWordException").Text = "hello";
            Click(settings, "AddWordException");
            await commands.WaitForIdleAsync();
            Assert.Contains("hello", fixture.LiveSettings.WordExceptions);
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<ListBox>(),
                control => control.Name == "SnippetsList");
            Click(settings, "ClearLearnedExceptions");
            Assert.NotEmpty(fixture.LiveSettings.AutoLearned);
            await VerifyWarningAsync(settings, fixture, "DeleteLearnedExceptionsConfirmation");
            Click(settings, "Confirm");
            await commands.WaitForIdleAsync();
            Assert.Empty(fixture.LiveSettings.AutoLearned);
            settings.NavigateTo(SettingsPage.Layouts);
            await SettleAsync();
            var english = Find<ComboBox>(settings, "EnglishLayout");
            var russian = Find<ComboBox>(settings, "RussianLayout");
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Name == "InstalledLayoutList" || Equals(text.Tag, "InstalledLayouts"));
            foreach (var combo in new[] { english, russian })
            {
                var label = Find<TextBlock>(settings, $"{combo.Name}Label");
                var labelPosition = label.TranslatePoint(default, settings)!.Value;
                var comboPosition = combo.TranslatePoint(default, settings)!.Value;
                Assert.True(labelPosition.X + label.Bounds.Width <= comboPosition.X);
                Assert.True(labelPosition.Y >= comboPosition.Y &&
                    labelPosition.Y + label.Bounds.Height <= comboPosition.Y + combo.Bounds.Height);
            }
            english.SelectedIndex = 2;
            await commands.WaitForIdleAsync();
            Assert.Equal(new[] { "uk", "ru" }, fixture.Store.Load().ActiveLayoutIds);
            int layoutMutations = fixture.MutationCount;
            await fixture.Model.RefreshAsync();
            Assert.Equal(2, english.SelectedIndex);
            Assert.Equal(layoutMutations, fixture.MutationCount);
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<Button>(), button => button.Name == "SaveLayouts");
            Assert.Equal(new[] { "uk", "ru" }, fixture.LiveSettings.ActiveLayoutIds);
            Assert.Equal("ru", fixture.Model.CurrentLayout?.Id);
            var navigation = Find<ListBox>(settings, "Navigation");
            var installedLayouts = fixture.Layouts;
            fixture.Layouts = installedLayouts.RemoveAt(1);
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            Assert.DoesNotContain(navigation.Items.OfType<ListBoxItem>(), item => Equals(item.Tag, SettingsPage.Layouts));
            Assert.Equal(SettingsPage.General, Assert.IsType<ListBoxItem>(navigation.SelectedItem).Tag);
            Assert.Equal("us", fixture.Model.SelectedEnglishLayoutId);
            Assert.True(fixture.Model.HasUsableLayoutPair);
            Assert.Equal(layoutMutations, fixture.MutationCount);
            fixture.Layouts = installedLayouts;
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            Assert.Contains(navigation.Items.OfType<ListBoxItem>(), item => Equals(item.Tag, SettingsPage.Layouts));
            VerifyNavigationEntry(navigation.Items.OfType<ListBoxItem>()
                .Single(item => Equals(item.Tag, SettingsPage.Layouts)), fixture.Model.Strings.Get("Layouts"));
            Assert.Equal("uk", fixture.Model.SelectedEnglishLayoutId);
            await VerifyLearningAsync(settings, fixture, commands, directory, $"{culture}-{theme}");
            settings.NavigateTo(SettingsPage.General);
            await SettleAsync();
            bool oldShift = fixture.LiveSettings.IsSingleShiftEnabled;
            SetCheck(settings, "SingleShift", !oldShift);
            await SettleAsync();
            await commands.WaitForIdleAsync();
            Assert.Equal(!oldShift, fixture.LiveSettings.IsSingleShiftEnabled);
            var singleShiftDescription = settings.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => Equals(text.Tag, "SingleShiftDescription"));
            string doubleShiftHint = fixture.Model.Strings.Get("SingleShiftDoubleShiftDescription");
            Assert.Contains(doubleShiftHint, singleShiftDescription.Text);
            SetCheck(settings, "DoubleShift", false);
            await commands.WaitForIdleAsync();
            Assert.Equal(fixture.Model.Strings.Get("SingleShiftDescription"), singleShiftDescription.Text);
            SetCheck(settings, "DoubleShift", true);
            await commands.WaitForIdleAsync();
            Assert.Contains(doubleShiftHint, singleShiftDescription.Text);
            settings.NavigateTo(SettingsPage.Corrections);
            await SettleAsync();
            var typoCorrection = Find<ToggleSwitch>(settings, "TypoCorrection");
            Assert.Equal(fixture.Model.Strings.Get("TypoCorrection"), Assert.IsType<TextBlock>(typoCorrection.OnContent).Text);
            Assert.False(typoCorrection.IsChecked);
            var spellingAvailability = Find<TextBlock>(settings, "TypoCorrectionAvailability");
            Assert.True(spellingAvailability.IsVisible);
            Assert.Contains(fixture.Model.Strings.Get("TypoCorrectionUnavailableEnglish"), spellingAvailability.Text);
            Assert.Contains(fixture.Model.Strings.Get("TypoCorrectionUnavailableRussian"), spellingAvailability.Text);
            SetCheck(settings, "TypoCorrection", true);
            await commands.WaitForIdleAsync();
            Assert.True(fixture.LiveSettings.IsTypoCorrectionEnabled);
            SetCheck(settings, "TypoCorrection", false);
            await commands.WaitForIdleAsync();
            Assert.False(fixture.LiveSettings.IsTypoCorrectionEnabled);
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBox>(),
                control => control.Name == "GameApplication");
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<ListBox>(),
                control => control.Name == "GameDenialsList");
            settings.NavigateTo(SettingsPage.Exceptions);
            await SettleAsync();
            Find<TextBox>(settings, "GameApplication").Text = "owned.editor";
            Click(settings, "DenyGame");
            await commands.WaitForIdleAsync();
            Assert.Contains("owned.editor", fixture.LiveSettings.GameModeDeniedApps);
            Find<ListBox>(settings, "GameDenialsList").SelectedIndex = 0;
            Click(settings, "RestoreGameRecognition");
            await commands.WaitForIdleAsync();
            Assert.Empty(fixture.LiveSettings.GameModeDeniedApps);
            await VerifyApplicationAsync(settings, fixture, commands);
            settings.NavigateTo(SettingsPage.Interface);
            await SettleAsync();
            var themeChoice = Find<ComboBox>(settings, "ThemeChoice");
            themeChoice.SelectedIndex = (int)theme;
            await commands.WaitForIdleAsync();
            Assert.Equal(theme == ThemePreference.Light ? ThemeVariant.Light : ThemeVariant.Dark, settings.ActualThemeVariant);
            fixture.PendingBackupWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var export = commands.RunAsync(() => fixture.Model.ExportBackupAsync(true));
            Assert.True(fixture.Model.IsBusy);
            Assert.False(themeChoice.IsEnabled);
            fixture.CurrentLayout = fixture.Layouts[0];
            Assert.True(await commands.RunAsync(fixture.Model.RefreshAsync));
            Assert.Equal("ru", fixture.Model.CurrentLayout?.Id);
            fixture.PendingBackupWrite.SetResult(true);
            Assert.True(await export);
            await commands.WaitForIdleAsync();
            Assert.Equal("us", fixture.Model.CurrentLayout?.Id);
            await SettleAsync();
            AssertNotification(settings, fixture.Model.Strings.Get("BackupExported"));
            fixture.CurrentLayout = null;
            await commands.RunAsync(fixture.Model.RefreshAsync);
            Assert.Null(fixture.Model.CurrentLayout);
            await VerifyImportAsync(fixture, commands);
            settings.Close();
            Console.WriteLine($"PASS {culture}/{theme}: status, statistics, layouts, exceptions, saved vocabulary, game denials, preferences, retry and internal import/export");
        }
        using var trayFixture = new SettingsFixture();
        trayFixture.CurrentLayout = trayFixture.Layouts[0];
        var exited = false;
        var presentation = await DesktopPresentation.StartAsync(this, trayFixture.Model, trayFixture.AppVersion,
            () => { exited = true; return Task.CompletedTask; });
        var icon = TrayIcon.GetIcons(this)!.Single();
        Assert.Contains("EN", icon.ToolTipText);
        trayFixture.CurrentLayout = trayFixture.Layouts[2];
        await presentation.Commands.RunAsync(trayFixture.Model.RefreshAsync);
        Assert.Contains("RU", icon.ToolTipText);
        var exportGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        trayFixture.PendingBackupWrite = exportGate;
        var write = presentation.Commands.RunAsync(() => trayFixture.Model.ExportBackupAsync(true));
        trayFixture.CurrentLayout = trayFixture.Layouts[2];
        Assert.True(await trayFixture.Model.RefreshAsync());
        var exit = presentation.RequestExitAsync();
        Assert.False(exited);
        Assert.False(exit.IsCompleted);
        exportGate.SetResult(true);
        Assert.True(await write);
        Assert.True(await exit);
        Assert.True(exited);
        Assert.Empty(TrayIcon.GetIcons(this)!);
        Console.WriteLine("PASS tray: current layout and shutdown waits for pending transfer");
        await VerifyExitWithFailedImportAsync();
    }

    private async Task VerifyInterfaceLanguageAsync()
    {
        using var fixture = new SettingsFixture(culture: "en");
        var presentation = await DesktopPresentation.StartAsync(this, fixture.Model, fixture.AppVersion,
            () => Task.CompletedTask);
        try
        {
            presentation.ShowSettings(SettingsPage.Interface);
            await SettleAsync();
            var window = presentation.CurrentSettingsWindow!;
            Find<ComboBox>(window, "InterfaceLanguageChoice").SelectedIndex = 1;
            await presentation.Commands.WaitForIdleAsync();
            await SettleAsync();
            Assert.Equal("ru", fixture.Model.Strings.Culture.TwoLetterISOLanguageName);
            Assert.Equal(InterfaceLanguage.Russian, fixture.Store.Load().InterfaceLanguage);
            window = presentation.CurrentSettingsWindow!;
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Интерфейс");
            Assert.Contains(TrayIcon.GetIcons(this)!.Single().Menu!.Items.OfType<NativeMenuItem>(),
                item => item.Header == fixture.Model.Strings.Get("ShowSettings"));
            Find<ComboBox>(window, "InterfaceLanguageChoice").SelectedIndex = 2;
            await presentation.Commands.WaitForIdleAsync();
            await SettleAsync();
            Assert.Equal("en", fixture.Model.Strings.Culture.TwoLetterISOLanguageName);
            Assert.Equal(InterfaceLanguage.English, fixture.Store.Load().InterfaceLanguage);
            using (var restored = new SettingsFixture(fixture.Store.Load(), culture: "ru"))
            {
                await restored.Model.RefreshAsync();
                Assert.Equal("en", restored.Model.Strings.Culture.TwoLetterISOLanguageName);
            }
            window = presentation.CurrentSettingsWindow!;
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Interface");
            Find<ComboBox>(window, "InterfaceLanguageChoice").SelectedIndex = 0;
            await presentation.Commands.WaitForIdleAsync();
            await SettleAsync();
            Assert.Equal("en", fixture.Model.Strings.Culture.TwoLetterISOLanguageName);
            Assert.Equal(InterfaceLanguage.System, fixture.Store.Load().InterfaceLanguage);
            Console.WriteLine("PASS: interface language changes immediately, retains the current page and updates the tray.");
        }
        finally
        {
            await presentation.RequestExitAsync();
        }
    }

    private static void VerifyPreviewResources()
    {
        var designModeProperty = typeof(Design).GetProperty(nameof(Design.IsDesignMode))!;
        bool previousDesignMode = Design.IsDesignMode;
        try
        {
            designModeProperty.SetValue(null, true);
            var preview = new SettingsWindow();
            VerifyNavigationOrder(preview.FindControl<ListBox>("Navigation")!);
        }
        finally
        {
            designModeProperty.SetValue(null, previousDesignMode);
        }

        // Предварительный просмотр в IDE использует публичный загрузчик XAML без модели рабочего режима.
        foreach (string resource in new[]
        {
            "SettingsWindow", "DictionaryWindow"
        })
        {
            var window = Assert.IsAssignableFrom<Window>(
                AvaloniaXamlLoader.Load(new Uri($"avares://Laywerty/Views/{resource}.axaml")));
            Assert.NotNull(window.Content);
        }

        foreach (string page in Enum.GetNames<SettingsPage>())
        {
            var control = Assert.IsAssignableFrom<UserControl>(
                AvaloniaXamlLoader.Load(new Uri($"avares://Laywerty/Views/Pages/{page}Page.axaml")));
            Assert.NotNull(control.Content);
            if (page == nameof(SettingsPage.General))
                Assert.Null(control.FindControl<TextBlock>("AutoStartState"));
            if (page == nameof(SettingsPage.Layouts))
                Assert.Null(control.FindControl<TextBlock>("LayoutSelectionState"));
            if (page == nameof(SettingsPage.Corrections))
                Assert.Null(control.FindControl<ToggleSwitch>("SnippetExpansion"));
        }

        Console.WriteLine("PASS: compiled XAML resources load without host services or settings.");
    }

    private async Task VerifyElevatedHostWarningAsync(string directory)
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("A desktop lifetime is required.");
        foreach (string culture in new[] { "en", "ru" })
        {
            using var fixture = new SettingsFixture(culture: culture) { IsElevatedHost = true };
            var strings = fixture.Model.Strings;
            var presentation = await DesktopPresentation.StartAsync(this, fixture.Model, fixture.AppVersion,
                () => Task.CompletedTask);
            try
            {
                await SettleAsync();
                var settings = Assert.Single(desktop.Windows.OfType<SettingsWindow>());
                var warning = Assert.Single(desktop.Windows, window => window is not SettingsWindow);
                Assert.NotNull(warning.Icon);
                Assert.Equal(strings.Get("ElevatedHostTitle"), warning.Title);
                Assert.Contains(warning.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == strings.Get("ElevatedHostWarning"));
                var close = Assert.Single(warning.GetVisualDescendants().OfType<Button>());
                Assert.Equal(strings.Get("Close"), close.Content);
                await CaptureAsync(warning, directory, culture == "en" ? "elevated-host-warning" : "ru-elevated-host-warning");
                Assert.True(close.IsEffectivelyEnabled);
                close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await SettleAsync();
                Assert.Same(settings, Assert.Single(desktop.Windows));
                Assert.True(settings.IsVisible);

                settings.Close();
                Assert.Empty(desktop.Windows);
                var menu = TrayIcon.GetIcons(this)!.Single().Menu!;
                ClickMenu(MenuItem(menu, strings.Get("ShowSettings")));
                await SettleAsync();
                var reopened = Assert.IsType<SettingsWindow>(Assert.Single(desktop.Windows));
                Assert.NotSame(settings, reopened);
                Assert.True(reopened.IsVisible);
            }
            finally
            {
                await presentation.RequestExitAsync();
            }
        }

        using var regular = new SettingsFixture { IsElevatedHost = false };
        var regularPresentation = await DesktopPresentation.StartAsync(this, regular.Model, regular.AppVersion,
            () => Task.CompletedTask);
        try
        {
            await SettleAsync();
            Assert.IsType<SettingsWindow>(Assert.Single(desktop.Windows));
        }
        finally
        {
            await regularPresentation.RequestExitAsync();
        }

        using var returning = new SettingsFixture { IsElevatedHost = true };
        var returningPresentation = await DesktopPresentation.StartAsync(this, returning.Model, returning.AppVersion,
            () => Task.CompletedTask, showSettingsOnStart: false);
        try
        {
            await SettleAsync();
            Assert.Null(returningPresentation.CurrentSettingsWindow);
            var warning = Assert.Single(desktop.Windows);
            Assert.Equal(returning.Model.Strings.Get("ElevatedHostTitle"), warning.Title);
            warning.Close();
            Assert.Empty(desktop.Windows);
        }
        finally
        {
            await returningPresentation.RequestExitAsync();
        }
        Console.WriteLine("PASS elevated host warning");
    }

    private async Task VerifyTrayFeedbackAsync(string directory)
    {
        foreach (string culture in new[] { "en", "ru" })
        {
            using var fixture = new SettingsFixture(new SwitcherSettings
            {
                IsRuntimeEnabled = true,
                ActiveLayoutIds = ["us", "ru"]
            }, culture);
            fixture.CurrentLayout = fixture.Layouts[0];
            var model = fixture.Model;
            var presentation = await DesktopPresentation.StartAsync(this, model, fixture.AppVersion,
                () => Task.CompletedTask);
            presentation.CurrentSettingsWindow!.Close();
            Assert.Null(presentation.CurrentSettingsWindow);
            var icon = TrayIcon.GetIcons(this)!.Single();
            var menu = icon.Menu!;
            string[] expectedMenu = culture == "ru"
                ? ["Автопереключение", "-", "Настройки", "-", "Завершить работу"]
                : ["Automatic switching", "-", "Settings", "-", "Quit application"];
            Assert.Equal(expectedMenu, menu.Items.OfType<NativeMenuItem>()
                .Where(item => item.IsVisible).Select(item => item.Header));
            string automaticMode = culture == "ru" ? "Автоматический" : "Automatic";
            string manualMode = culture == "ru" ? "Ручной" : "Manual";
            var inactive = CaptureTrayIcon(icon, directory, $"{culture}-tray-en-inactive");
            Assert.Equal($"EN — {automaticMode}", icon.ToolTipText);

            fixture.IsBackgroundInputActive = true;
            Assert.True(await presentation.Commands.RunAsync(model.RefreshAsync));
            var active = CaptureTrayIcon(icon, directory, $"{culture}-tray-en-active");
            Assert.NotEqual(inactive, active);
            Assert.Equal($"EN — {automaticMode}", icon.ToolTipText);

            ClickMenu(MenuItem(menu, model.Strings.Get("AutoSwitch")));
            await presentation.Commands.WaitForIdleAsync();
            var manual = CaptureTrayIcon(icon, directory, $"{culture}-tray-en-manual");
            Assert.NotEqual(active, manual);
            Assert.NotEqual(inactive, manual);
            Assert.Equal($"EN — {manualMode}", icon.ToolTipText);
            ClickMenu(MenuItem(menu, model.Strings.Get("AutoSwitch")));
            await presentation.Commands.WaitForIdleAsync();
            Assert.Equal(active, CaptureTrayIcon(icon, directory, $"{culture}-tray-en-auto"));

            fixture.CurrentLayout = fixture.Layouts[2];
            await presentation.Commands.RunAsync(model.RefreshAsync);
            var russian = CaptureTrayIcon(icon, directory, $"{culture}-tray-ru-active");
            Assert.NotEqual(active, russian);
            Assert.Equal($"RU — {automaticMode}", icon.ToolTipText);
            fixture.ThrowLayoutObservation = true;
            await presentation.Commands.RunAsync(model.RefreshAsync);
            await presentation.Commands.WaitForIdleAsync();
            Assert.Equal(model.Strings.Get("RefreshFailed"), model.Message);
            Assert.Equal(expectedMenu, menu.Items.OfType<NativeMenuItem>()
                .Where(item => item.IsVisible).Select(item => item.Header));
            var unknownAfterFailure = CaptureTrayIcon(icon, directory, $"{culture}-tray-unknown-active");
            Assert.Equal($"— — {automaticMode}", icon.ToolTipText);
            fixture.ThrowLayoutObservation = false;
            fixture.CurrentLayout = null;
            await presentation.Commands.RunAsync(model.RefreshAsync);
            var unknown = CaptureTrayIcon(icon, directory, $"{culture}-tray-unknown-refreshed");
            Assert.Equal(unknownAfterFailure, unknown);
            Assert.NotEqual(active, unknown);
            Assert.NotEqual(russian, unknown);
            Assert.Equal($"— — {automaticMode}", icon.ToolTipText);
            fixture.IsBackgroundInputActive = false;
            Assert.True(await presentation.Commands.RunAsync(model.RefreshAsync));
            var unknownInactive = CaptureTrayIcon(icon, directory, $"{culture}-tray-unknown-inactive");
            Assert.NotEqual(unknown, unknownInactive);
            Assert.Equal($"— — {automaticMode}", icon.ToolTipText);
            fixture.CurrentLayout = fixture.Layouts[0];
            await presentation.Commands.RunAsync(model.RefreshAsync);
            Assert.Equal(inactive, CaptureTrayIcon(icon, directory, $"{culture}-tray-en-inactive-restored"));
            Assert.Equal($"EN — {automaticMode}", icon.ToolTipText);

            fixture.RejectSave = true;
            ClickMenu(MenuItem(menu, model.Strings.Get("AutoSwitch")));
            await presentation.Commands.WaitForIdleAsync();
            Assert.Equal(model.Strings.Get("SaveFailed"), model.Message);
            Assert.Equal($"EN — {manualMode}", icon.ToolTipText);
            Assert.DoesNotContain(menu.Items.OfType<NativeMenuItem>(), item => item.Header == model.Message);
            Assert.True(MenuItem(menu, model.Strings.Get("RetrySave")).IsVisible);
            Assert.Null(presentation.CurrentSettingsWindow);
            fixture.RejectSave = false;
            ClickMenu(MenuItem(menu, model.Strings.Get("RetrySave")));
            await presentation.Commands.WaitForIdleAsync();
            Assert.Equal(model.Strings.Get("Saved"), model.Message);
            Assert.Equal(expectedMenu, menu.Items.OfType<NativeMenuItem>()
                .Where(item => item.IsVisible).Select(item => item.Header));
            Assert.True(await presentation.RequestExitAsync());
            Console.WriteLine($"PASS {culture}: tray runtime badge transitions, concise menu and retry save");
        }
    }

    private static string CaptureTrayIcon(TrayIcon icon, string directory, string name)
    {
        using var stream = new MemoryStream();
        icon.Icon!.Save(stream);
        var bytes = stream.ToArray();
        Assert.NotEmpty(bytes);
        File.WriteAllBytes(Path.Combine(directory, name + ".png"), bytes);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    private static NativeMenuItem MenuItem(NativeMenu menu, string label) =>
        menu.Items.OfType<NativeMenuItem>().Single(item => item.Header == label);

    private static void ClickMenu(NativeMenuItem item)
    {
        Assert.True(item.IsEnabled);
        ((INativeMenuItemExporterEventsImplBridge)item).RaiseClicked();
    }

    private async Task VerifyExitWithFailedImportAsync()
    {
        using var fixture = new SettingsFixture();
        var exited = false;
        var presentation = await DesktopPresentation.StartAsync(this, fixture.Model, fixture.AppVersion,
            () => { exited = true; return Task.CompletedTask; });
        var bytes = Encoding.UTF8.GetBytes(await fixture.ExportBackupAsync());
        var readGate = new TaskCompletionSource<ReadOnlyMemory<byte>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.PendingBackupRead = readGate;
        var import = presentation.Commands.RunAsync(() => fixture.Model.ImportBackupAsync(true));
        var exit = presentation.RequestExitAsync();
        Assert.False(exit.IsCompleted);
        fixture.RejectSave = true;
        readGate.SetResult(bytes);
        Assert.False(await import);
        Assert.False(await exit);
        Assert.False(exited);
        Assert.True(fixture.Model.HasUnsavedChanges);
        Assert.False(presentation.Commands.IsClosing);
        fixture.RejectSave = false;
        Assert.True(await presentation.Commands.RunAsync(fixture.Model.SaveAsync));
        Assert.True(await presentation.RequestExitAsync());
        Assert.True(exited);
        Console.WriteLine("PASS exit: failed persistence after a pending import leaves retry available");
    }

    private static async Task CapturePagesAsync(SettingsWindow settings, string directory, string prefix)
    {
        foreach (var page in Enum.GetValues<SettingsPage>())
        {
            settings.NavigateTo(page);
            await CaptureAsync(settings, directory, $"{prefix}-{page}");
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "ExportBackup" or "ImportBackup");
            if (page == SettingsPage.About)
            {
                Assert.DoesNotContain(settings.GetVisualDescendants().OfType<Image>(),
                    image => image.Name == "AboutLogo");
                Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "AboutExternalState");
            }
            VerifySettingsBackdrop(settings);
        }
        settings.Width = settings.MinWidth;
        settings.Height = settings.MinHeight;
        settings.NavigateTo(SettingsPage.Corrections);
        await CaptureAsync(settings, directory, $"{prefix}-compact");
        VerifySettingsBackdrop(settings);
        settings.Width = 790;
        settings.Height = 700;
        await SettleAsync();
        VerifySettingsBackdrop(settings);
    }

    private static void VerifySettingsBackdrop(SettingsWindow settings)
    {
        var backdrop = Find<Image>(settings, "SettingsBackdrop");
        Assert.NotNull(backdrop.Source);
        Assert.True(backdrop.IsEffectivelyVisible);
        Assert.False(backdrop.IsHitTestVisible);
        Assert.InRange(backdrop.Opacity, 0.01, settings.ActualThemeVariant == ThemeVariant.Dark ? 0.15 : 0.25);
        var bottomRight = backdrop.TranslatePoint(new Point(backdrop.Bounds.Width, backdrop.Bounds.Height), settings)!.Value;
        Assert.InRange(settings.ClientSize.Width - bottomRight.X, 0, 24);
        Assert.InRange(settings.ClientSize.Height - bottomRight.Y, 0, 24);
    }

    private static async Task VerifyLearningAsync(SettingsWindow settings, SettingsFixture fixture, PresentationCommands commands,
        string directory, string prefix)
    {
        settings.NavigateTo(SettingsPage.Learning);
        await SettleAsync();
        Click(settings, "ShowPersonalWords");
        var desktop = Assert.IsAssignableFrom<IClassicDesktopStyleApplicationLifetime>(Application.Current!.ApplicationLifetime);
        await SettleAsync();
        Assert.False(Find<Border>(settings, "ConfirmationPanel").IsVisible);
        var dictionary = Assert.Single(desktop.Windows, window => window.Name == "DictionaryDialog");
        VerifyWindowBackgroundCorners(dictionary);
        Assert.Equal(fixture.Model.Strings.Get("PersonalWords"), dictionary.Title);
        var list = Find<ListBox>(dictionary, "DictionaryEntriesList");
        Assert.True(list.IsEffectivelyVisible);
        Assert.Equal(3, list.Items.Count);
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<ListBox>(),
            control => control.Name == "LearnedWordsList" || control.Name == "PersonalWordsList");
        var words = list.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
        var strings = fixture.Model.Strings;
        string manual = strings.Get("VocabularyManualSource");
        string automatic = strings.Get("VocabularyAutomaticSource");
        Assert.Contains(words, text => text is not null && text.StartsWith("hello ") &&
            text.Contains(manual) && text.Contains(automatic));
        Assert.Contains(words, text => text is not null && text.StartsWith("novel ") &&
            text.Contains(manual) && !text.Contains(automatic));
        Assert.Contains(words, text => text is not null && text.StartsWith("clear ") &&
            !text.Contains(manual) && text.Contains(automatic));
        await CaptureAsync(dictionary, directory, $"{prefix}-personal-dictionary");
        list.SelectedIndex = 1;
        Click(dictionary, "DeleteWord");
        await commands.WaitForIdleAsync();
        Assert.Equal(2, list.Items.Count);
        Assert.DoesNotContain(fixture.LoadManual().GetSnapshot().Entries, entry => entry.Word == "hello");
        Assert.DoesNotContain(fixture.LoadPersonal().GetLocalWords(), entry => entry.Word == "hello");
        Click(dictionary, "ClearWords");
        Assert.True(Find<Border>(dictionary, "ConfirmationPanel").IsVisible);
        await SettleAsync();
        var panel = Find<Border>(dictionary, "ConfirmationPanel");
        var center = panel.TranslatePoint(new Point(panel.Bounds.Width / 2, panel.Bounds.Height / 2), dictionary)!.Value;
        Assert.InRange(Math.Abs(dictionary.ClientSize.Width / 2 - center.X), 0, 1);
        Assert.InRange(Math.Abs(dictionary.ClientSize.Height / 2 - center.Y), 0, 1);
        Assert.Equal(fixture.Model.Strings.Get("DeleteWordsConfirmation"),
            Find<TextBlock>(dictionary, "ConfirmationText").Text);
        Click(dictionary, "CancelConfirmation");
        Assert.Equal(2, list.Items.Count);
        Click(dictionary, "ClearWords");
        Click(dictionary, "Confirm");
        await commands.WaitForIdleAsync();
        Assert.Empty(fixture.LoadManual().GetSnapshot().Entries);
        Assert.Equal(0, fixture.LoadPersonal().Count);
        Assert.True(Find<TextBlock>(dictionary, "DictionaryEntriesEmpty").IsVisible);
        Assert.False(Find<ListBox>(dictionary, "DictionaryEntriesList").IsVisible);
        Click(dictionary, "CloseDictionary");
        await SettleAsync();
        Assert.DoesNotContain(desktop.Windows, window => window.Name == "DictionaryDialog");
        Click(settings, "ShowPersonalWords");
        await SettleAsync();
        var reopenedDictionary = Assert.Single(desktop.Windows, window => window.Name == "DictionaryDialog");
        Assert.True(Find<TextBlock>(reopenedDictionary, "DictionaryEntriesEmpty").IsVisible);
        Assert.False(Find<Button>(reopenedDictionary, "ClearWords").IsEnabled);
        Click(reopenedDictionary, "CloseDictionary");
        await SettleAsync();
    }

    private static async Task VerifyApplicationAsync(SettingsWindow settings, SettingsFixture fixture, PresentationCommands commands)
    {
        Assert.DoesNotContain(Enum.GetNames<SettingsPage>(), name => name == "Application");
        Assert.DoesNotContain(Enum.GetNames<SettingsPage>(), name => name == "AutoStart");
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        var autoStartToggle = Find<ToggleSwitch>(settings, "AutoStart");
        Assert.False(autoStartToggle.IsEnabled);
        var autoStartCard = autoStartToggle.GetVisualAncestors().OfType<Border>()
            .First(border => border.Classes.Contains("group"));
        Assert.False(autoStartCard.IsEnabled);
        var disabledCardBorder = Assert.IsAssignableFrom<ISolidColorBrush>(autoStartCard.BorderBrush).Color;
        Assert.DoesNotContain(autoStartCard.GetVisualDescendants().OfType<TextBlock>(),
            text => !text.GetVisualAncestors().Contains(autoStartToggle));
        fixture.IsAutoStartAvailable = true;
        await commands.RunAsync(fixture.Model.RefreshAsync);
        settings.NavigateTo(SettingsPage.Updates);
        await SettleAsync();
        Assert.False(Find<Button>(settings, "CheckUpdates").IsEnabled);
        Assert.False(Find<Button>(settings, "InstallUpdate").IsEnabled);
        Assert.False(Find<Button>(settings, "InstallUpdate").IsVisible);
        Assert.False(Find<ProgressBar>(settings, "UpdateProgress").IsVisible);
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<ToggleSwitch>(),
            control => control.Name == "UpdatesAutoInstall");
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBlock>(),
            control => Equals(control.Tag, "UpdatesDescription"));
        SetCheck(settings, "UpdatesAutoCheck", true);
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<ToggleSwitch>(), control => control.Name == "AutoStart");
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<Button>(), control =>
            control.Name is "RegisterAutoStart" or "RemoveAutoStart");
        Assert.True(Find<ToggleSwitch>(settings, "AutoStart").IsEnabled);
        Assert.True(autoStartCard.IsEnabled);
        Assert.NotEqual(disabledCardBorder,
            Assert.IsAssignableFrom<ISolidColorBrush>(autoStartCard.BorderBrush).Color);
        Assert.False(Find<ToggleSwitch>(settings, "AutoStart").IsChecked);
        Assert.DoesNotContain(autoStartCard.GetVisualDescendants().OfType<TextBlock>(),
            text => !text.GetVisualAncestors().Contains(autoStartToggle));
        await fixture.SetAutoStartAsync(true);
        await commands.RunAsync(fixture.Model.RefreshAsync);
        await SettleAsync();
        Assert.True(Find<ToggleSwitch>(settings, "AutoStart").IsChecked);
        Assert.DoesNotContain(autoStartCard.GetVisualDescendants().OfType<TextBlock>(),
            text => !text.GetVisualAncestors().Contains(autoStartToggle));
        SetCheck(settings, "AutoStart", false);
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.Equal(AutoStartRegistrationState.Absent, fixture.GetAutoStartState());
        Assert.False(fixture.LiveSettings.IsAutoStartEnabled);
        SetCheck(settings, "AutoStart", true);
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.Equal(AutoStartRegistrationState.Registered, fixture.GetAutoStartState());
        Assert.True(fixture.LiveSettings.UpdatesAutoCheck);
        Assert.False(fixture.LiveSettings.UpdatesAutoInstall);
        Assert.True(fixture.LiveSettings.IsAutoStartEnabled);
        settings.NavigateTo(SettingsPage.Updates);
        await SettleAsync();
        Assert.Equal(0, fixture.UpdateCalls);
        fixture.CanCheckForUpdates = true;
        foreach (var status in new[] { UpdateStatus.Checking, UpdateStatus.Installing })
        {
            fixture.UpdateStatus = status;
            fixture.Model.NotifyUpdateStatus();
            Assert.True(Find<ProgressBar>(settings, "UpdateProgress").IsVisible);
            Assert.True(Find<ProgressBar>(settings, "UpdateProgress").IsIndeterminate);
            Assert.False(Find<ProgressBar>(settings, "BusyProgress").IsVisible);
            Assert.False(Find<Button>(settings, "CheckUpdates").IsVisible);
            Assert.False(Find<Button>(settings, "InstallUpdate").IsVisible);
        }
        fixture.CanInstallUpdate = true;
        fixture.UpdateStatus = UpdateStatus.Available;
        fixture.OfferedUpdateVersion = "1.2.3";
        fixture.UpdateOfferId = "offer-1";
        await commands.RunAsync(fixture.Model.RefreshAsync);
        Assert.True(Find<Button>(settings, "InstallUpdate").IsVisible);
        Assert.True(Find<Button>(settings, "CheckUpdates").IsVisible);
        Assert.False(Find<ProgressBar>(settings, "UpdateProgress").IsVisible);
        Click(settings, "CheckUpdates");
        await commands.WaitForIdleAsync();
        Click(settings, "InstallUpdate");
        await commands.WaitForIdleAsync();
        await SettleAsync();
        Assert.Equal(2, fixture.UpdateCalls);
        var desktop = Assert.IsAssignableFrom<IClassicDesktopStyleApplicationLifetime>(Application.Current!.ApplicationLifetime);
        var updateConfirmation = Assert.Single(desktop.Windows, window => window.Name == "UpdateInstallConfirmationDialog");
        Click(updateConfirmation, "InstallUpdateLater");
        await SettleAsync();
        Assert.DoesNotContain(desktop.Windows, window => window.Name == "UpdateInstallConfirmationDialog");
        fixture.UpdateStatus = UpdateStatus.RestartRequired;
        fixture.RunningUpdateVersion = "1.2.2";
        fixture.CommittedUpdateVersion = "1.2.3";
        fixture.CommittedExecutablePath = @"C:\fixture\verified.exe";
        fixture.CanCheckForUpdates = false;
        fixture.CanInstallUpdate = false;
        await commands.RunAsync(fixture.Model.RefreshAsync);
        Assert.False(Find<Button>(settings, "CheckUpdates").IsEnabled);
        Assert.False(Find<Button>(settings, "InstallUpdate").IsEnabled);
        Assert.False(Find<Button>(settings, "CheckUpdates").IsVisible);
        Assert.False(Find<Button>(settings, "InstallUpdate").IsVisible);
        await SettleAsync();
        VerifyNavigationEntry(Find<Button>(settings, "Exit"), fixture.Model.Strings.Get("ExitToRestart"));
        Assert.Contains(settings.GetVisualDescendants().OfType<TextBlock>(), text =>
            text.Text?.Contains(fixture.Model.Strings.Get("UpdateRestartRequired")) == true);
        Assert.DoesNotContain(@"C:\fixture\verified.exe", fixture.Model.UpdatesStatus);
        settings.NavigateTo(SettingsPage.Sounds);
        await SettleAsync();
        Assert.False(Find<Button>(settings, "PreviewSound").IsEnabled);
        var sound = Find<TextBox>(settings, "LegacyLayoutSoundName");
        sound.Text = "Click";
        sound.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, PhysicalKey = PhysicalKey.Enter,
            KeyDeviceType = KeyDeviceType.Keyboard
        });
        await commands.WaitForIdleAsync();
        Assert.Equal("Click", fixture.Store.Load().LayoutSoundName);
        fixture.CanPreviewSound = true;
        await commands.RunAsync(fixture.Model.RefreshAsync);
        Click(settings, "PreviewSound");
        await commands.WaitForIdleAsync();
        Assert.Equal(fixture.Model.Strings.Get("SoundPreviewed"), fixture.Model.Message);

        settings.NavigateTo(SettingsPage.Interface);
        await SettleAsync();
        var theme = Find<ComboBox>(settings, "ThemeChoice");
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<Button>(),
            button => button.Name is "SaveTheme" or "SaveSound");
        theme.SelectedIndex = 0;
        await commands.WaitForIdleAsync();
        Assert.Equal(ThemePreference.System, fixture.LiveSettings.ThemePreference);
        Assert.Equal(ThemeVariant.Default, settings.RequestedThemeVariant);
        theme.SelectedIndex = 2;
        await commands.WaitForIdleAsync();
        Assert.Equal(ThemeVariant.Dark, settings.ActualThemeVariant);
        Assert.Equal(ThemePreference.Dark, fixture.Store.Load().ThemePreference);

        fixture.RejectSave = true;
        settings.NavigateTo(SettingsPage.Sounds);
        await SettleAsync();
        SetCheck(settings, "Sound", !fixture.LiveSettings.IsSoundEnabled);
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.True(Find<Button>(settings, "RetrySave").IsVisible);
        await SettleAsync();
        AssertNotification(settings, fixture.Model.Strings.Get("SaveFailed"));
        fixture.RejectSave = false;
        int mutations = fixture.MutationCount;
        Click(settings, "RetrySave");
        await commands.WaitForIdleAsync();
        Assert.Equal(mutations, fixture.MutationCount);
        Assert.False(Find<Button>(settings, "RetrySave").IsVisible);
    }

    private static async Task VerifyImportAsync(SettingsFixture fixture, PresentationCommands commands)
    {
        fixture.ImportBytes = Encoding.UTF8.GetBytes("""
            {
              "formatVersion": 1, "createdAt": 1000,
              "preferences": {
                "autoSwitchEnabled": false, "soundEnabled": false, "layoutSoundEnabled": false,
                "layoutSoundName": "Glass", "yoficatorEnabled": true, "splitShiftEnabled": false,
                "pasteNoFormatEnabled": false, "singleShiftEnabled": false, "doubleShiftEnabled": false,
                "instantCorrectionEnabled": false,
                "snippetExpansionEnabled": false, "smartCaseEnabled": true, "verboseLogEnabled": true,
                "activeLayoutIDs": ["com.apple.keylayout.US"], "themePreference": "dark"
              },
              "wordExceptions": ["hello"],
              "appProfiles": {
                "com.app.editor": {"blockAutoSwitch": false, "blockInstantCorrection": true, "blockHotkeys": false}
              },
              "autoLearned": {}, "snippets": {}, "perAppLayoutEnabled": true,
              "manualLayoutOverrides": {}, "rememberedLayouts": {}, "learnedWords": []
            }
            """);
        Assert.True(await commands.RunAsync(() => fixture.Model.ImportBackupAsync(true)));
        await commands.WaitForIdleAsync();
        Assert.True(fixture.Model.HasImportWarnings);
        Assert.Contains(fixture.Model.ImportWarnings, warning =>
            warning.Kind == BackupIdentifierKind.ActiveLayout && warning.Identifier == "com.apple.keylayout.US");
        Assert.True(fixture.LiveSettings.IsAutoStartEnabled);
        Assert.True(fixture.LiveSettings.UpdatesAutoCheck);
    }

    private static async Task VerifyWarningAsync(SettingsWindow settings, SettingsFixture fixture, string warningKey)
    {
        await SettleAsync();
        var strings = fixture.Model.Strings;
        string expected = strings.Get(warningKey);
        var warning = Find<TextBlock>(settings, "ConfirmationText");
        var panel = Find<Border>(settings, "ConfirmationPanel");
        var center = panel.TranslatePoint(new Point(panel.Bounds.Width / 2, panel.Bounds.Height / 2), settings)!.Value;
        Assert.InRange(Math.Abs(settings.ClientSize.Width / 2 - center.X), 0, 1);
        Assert.InRange(Math.Abs(settings.ClientSize.Height / 2 - center.Y), 0, 1);
        var confirm = Find<Button>(settings, "Confirm");
        var cancel = Find<Button>(settings, "CancelConfirmation");
        var warningPeer = ControlAutomationPeer.CreatePeerForElement(warning);
        var confirmPeer = ControlAutomationPeer.CreatePeerForElement(confirm);
        var cancelPeer = ControlAutomationPeer.CreatePeerForElement(cancel);
        Assert.Equal(expected, warning.Text);
        Assert.Equal(expected, warningPeer.GetName());
        Assert.Equal(AutomationLiveSetting.Assertive, warningPeer.GetLiveSetting());
        Assert.Same(warning, AutomationProperties.GetLabeledBy(confirm));
        Assert.Same(warningPeer, confirmPeer.GetLabeledBy());
        Assert.Equal($"{strings.Get("Confirm")}: {expected}", confirmPeer.GetName());
        Assert.Same(warning, AutomationProperties.GetLabeledBy(cancel));
        Assert.Equal($"{strings.Get("Cancel")}: {expected}", cancelPeer.GetName());
        Assert.Same(cancel, settings.FocusManager!.GetFocusedElement());
        Assert.True(cancelPeer.HasKeyboardFocus());
        Assert.False(confirm.IsDefault);
        Assert.True(Find<Button>(settings, "Exit").IsEnabled);
    }

    private static void ConfirmWithKeyboard(SettingsWindow settings)
    {
        Assert.True(settings.FocusManager!.TryMoveFocus(NavigationDirection.Previous, new FindNextElementOptions()));
        PressFocusedSpace(settings, "Confirm");
    }

    private static void PressFocusedSpace(SettingsWindow settings, string expected)
    {
        var button = Find<Button>(settings, expected);
        Assert.Same(button, settings.FocusManager!.GetFocusedElement());
        button.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space, PhysicalKey = PhysicalKey.Space,
            KeyDeviceType = KeyDeviceType.Keyboard
        });
        button.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space, PhysicalKey = PhysicalKey.Space,
            KeyDeviceType = KeyDeviceType.Keyboard
        });
    }

    private static void VerifyNavigationOrder(ListBox navigation)
    {
        Assert.Equal(new[]
        {
            SettingsPage.General, SettingsPage.Layouts, SettingsPage.Corrections, SettingsPage.Exceptions,
            SettingsPage.Learning, SettingsPage.Sounds, SettingsPage.Interface, SettingsPage.Updates,
            SettingsPage.Statistics, SettingsPage.About
        }, navigation.Items.OfType<ListBoxItem>().Select(item => Assert.IsType<SettingsPage>(item.Tag)));
    }

    private static void VerifyNavigationEntry(ContentControl item, string expectedLabel)
    {
        var row = Assert.IsType<Grid>(item.Content);
        Assert.Equal(2, row.Children.Count);
        var icon = row.Children[0];
        var label = Assert.IsType<TextBlock>(row.Children[1]);
        Assert.Equal(expectedLabel, label.Text);
        Assert.Equal(expectedLabel, AutomationProperties.GetName(item));
        Assert.Equal(18, icon.Width);
        Assert.Equal(18, icon.Height);
        Assert.Equal(10, row.ColumnSpacing);
        Assert.Equal(1, Grid.GetColumn(label));
        Assert.False(icon.IsHitTestVisible);
        Assert.Equal(label.Foreground, icon.GetValue(TextBlock.ForegroundProperty));
        Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
        if (label.Bounds.Width > 0)
            Assert.True(label.Bounds.Height + 1 >= label.TextLayout.Height);
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static void AssertNotification(Window window, string message)
    {
        var card = Assert.Single(window.GetVisualDescendants().OfType<NotificationCard>(), card =>
            card.Content is INotification notification && notification.Message == message && !card.IsClosing);
        Assert.Null(Assert.IsAssignableFrom<INotification>(card.Content).Title);
        Assert.Equal(message, Assert.Single(card.GetVisualDescendants().OfType<TextBlock>()).Text);
    }

    private static void Click(Window window, string name)
    {
        var button = Find<Button>(window, name);
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void SetCheck(Window window, string name, bool value)
    {
        var check = Find<ToggleSwitch>(window, name);
        Assert.True(check.IsEffectivelyEnabled);
        if (check.IsChecked != value)
            ((IToggleProvider)ControlAutomationPeer.CreatePeerForElement(check)).Toggle();
    }

    private static void VerifyWindowBackgroundCorners(Window window)
    {
        var backgroundBorders = window.GetVisualDescendants().OfType<Border>()
            .Where(border => ReferenceEquals(border.TemplatedParent, window)).ToArray();
        Assert.NotEmpty(backgroundBorders);
        Assert.All(backgroundBorders, border => Assert.Equal(new CornerRadius(0), border.CornerRadius));
    }

    private static async Task SettleAsync() =>
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

    private static async Task CaptureAsync(Window window, string directory, string name)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size, 1));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
