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
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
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
using Laywerty.Core.Platform;
using Laywerty.Core;
using System.Text;
using System.Text.Json.Nodes;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.InteropServices;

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
        await VerifyRecreatedSaveErrorAsync(directory);
        await VerifyLegacySoundFocusAfterRefreshAsync();
        await VerifySoundSelectionDuringStopAsync();
        await VerifyLegacySoundFocusAsync(directory);
        await VerifyLegacySoundExitAsync(directory);
        await VerifyLegacySoundSaveRetryAsync();
        foreach (string culture in new[] { "en", "ru" })
        foreach (ThemePreference theme in new[] { ThemePreference.Light, ThemePreference.Dark })
        {
            await VerifyCorrectionsWithoutSnapshotAsync(culture, theme, directory);
            await VerifyInstallNowAsync(culture, theme, directory);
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
            int exitRequests = 0;
            var settings = new SettingsWindow(fixture.Model, fixture.AppVersion, commands,
                requestExit: () => { exitRequests++; return Task.CompletedTask; });
            settings.Show();
            await SettleAsync();
            VerifyWindowBackgroundCorners(settings);
            Assert.NotNull(settings.Icon);
            await VerifySettingsNavigationAsync(settings, fixture, directory, $"{culture}-{theme}");
            await VerifyOverviewStatusAsync(settings, fixture, directory, $"{culture}-{theme}");
            await VerifyDesignSystemAsync(settings);
            await VerifyContrastPalettesAsync(settings, fixture, directory, $"{culture}-{theme}");
            await VerifyCompactLayoutAsync(settings, directory, $"{culture}-{theme}");
            await VerifySecondaryPagesAsync(culture, theme, directory);
            Assert.Null(settings.FindControl<Border>("BorderHeader"));
            Assert.DoesNotContain(Find<ListBox>(settings, "Navigation").Items.OfType<ListBoxItem>(),
                item => item.Tag?.ToString() == "Backup");
            var selectedMenuItem = Assert.IsType<ListBoxItem>(Find<ListBox>(settings, "Navigation").SelectedItem);
            var exitButton = Find<Button>(settings, "Exit");
            VerifyNavigationOrder(Find<ListBox>(settings, "Navigation"));
            foreach (var item in Find<ListBox>(settings, "Navigation").Items.OfType<ListBoxItem>().Where(item => item.Tag is SettingsPage))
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
            Assert.Equal(settings.ClientSize.Height - 16, exitPosition.Y + exitButton.Bounds.Height, precision: 1);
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
                border => Assert.Equal(new CornerRadius(8), border.CornerRadius));
            var toggle = Find<ToggleSwitch>(settings, "AutoSwitch");
            var switchBorders = toggle.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Name is "OuterBorder" or "SwitchKnobBounds").ToArray();
            Assert.Equal(2, switchBorders.Length);
            Assert.All(switchBorders, border => Assert.True(border.CornerRadius.TopLeft > 4));
            var hotkeyCards = new List<Border>();
            foreach (string key in new[] { "SingleShift", "DoubleShift", "SplitShift" })
            {
                var hotkey = Find<ToggleSwitch>(settings, key);
                var card = hotkey.GetVisualAncestors().OfType<Border>()
                    .First(border => border.Classes.Contains("group"));
                hotkeyCards.Add(card);
                var description = card.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => Equals(text.Tag, $"{key}Description"));
                var label = card.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => Equals(text.Tag, key));
                Assert.Equal(14, label.FontSize);
                Assert.Equal(13, description.FontSize);
                Assert.Equal(label.TranslatePoint(default, card)!.Value.X,
                    description.TranslatePoint(default, card)!.Value.X, precision: 1);
                Assert.True(label.TranslatePoint(default, card)!.Value.X + label.Bounds.Width <=
                    hotkey.TranslatePoint(default, card)!.Value.X);
            }
            Assert.Equal(3, hotkeyCards.Distinct().Count());
            Assert.Equal(initialMutations, fixture.MutationCount);
            Assert.Null(settings.FindControl<Button>("Refresh"));
            Assert.Null(settings.FindControl<TextBlock>("CommandMessage"));
            Assert.Empty(settings.GetVisualDescendants().OfType<NotificationCard>());
            Assert.Null(settings.FindControl<TextBlock>("SaveStatus"));
            Assert.Null(settings.FindControl<Button>("RetrySave"));
            await CaptureAsync(settings, directory, $"{culture}-{theme}-settings");
            Assert.Equal(theme == ThemePreference.Light ? ThemeVariant.Light : ThemeVariant.Dark, settings.ActualThemeVariant);
            Assert.Equal("ru", fixture.Model.CurrentLayout?.Id);
            await CapturePagesAsync(settings, directory, $"{culture}-{theme}");
            settings.Width = 640;
            settings.Height = 480;
            await SettleAsync();
            await VerifyDestructiveConfirmationFocusAsync(settings, fixture, commands, directory, $"{culture}-{theme}");
            await VerifyTransientSaveFeedbackAsync(settings, fixture, commands, directory, $"{culture}-{theme}");
            settings.Width = 800;
            settings.Height = 600;
            settings.NavigateTo(SettingsPage.General);
            await SettleAsync();
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<Button>(), button => button.Name == "ResetStatistics");
            SetCheck(settings, "AutoSwitch", false);
            await SettleAsync();
            await commands.WaitForIdleAsync();
            Assert.False(fixture.IsAutoSwitchEnabled);
            if (culture == "en" && theme == ThemePreference.Light)
            {
                await SettleAsync();
                AssertNotification(settings, fixture.Model.Message);
                await Task.Delay(TimeSpan.FromMilliseconds(900));
                await CaptureAsync(settings, directory, "settings-notification");
                await Task.Delay(TimeSpan.FromSeconds(5));
                await SettleAsync();
                Assert.DoesNotContain(settings.GetVisualDescendants().OfType<NotificationCard>(),
                    card => !card.IsClosed && !card.IsClosing);
            }
            settings.NavigateTo(SettingsPage.Exceptions);
            await SettleAsync();
            Click(settings, "ShowWordExceptions");
            await SettleAsync();
            Find<TextBox>(settings, "NewWordException").Text = "hello";
            Click(settings, "AddWordException");
            await commands.WaitForIdleAsync();
            Assert.Contains("hello", fixture.LiveSettings.WordExceptions);
            settings.Width = 640;
            settings.Height = 480;
            await SettleAsync();
            await VerifyPageLayoutAsync(settings);
            settings.Width = 800;
            settings.Height = 600;
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<ListBox>(),
                control => control.Name == "SnippetsList");
            Click(settings, "ParentBreadcrumb");
            await SettleAsync();
            Click(settings, "ShowLearnedExceptions");
            await SettleAsync();
            Find<ListBox>(settings, "LearnedExceptionsList").SelectedIndex = 0;
            Click(settings, "RemoveLearnedException");
            var removeDialog = await VerifyWarningAsync(settings, fixture, "DeleteLearnedExceptionConfirmation", "DeleteLearnedException");
            Click(removeDialog, "CancelConfirmation");
            await SettleAsync();
            Assert.NotEmpty(fixture.LiveSettings.AutoLearned);
            Click(settings, "ClearLearnedExceptions");
            Assert.NotEmpty(fixture.LiveSettings.AutoLearned);
            var learnedDialog = await VerifyWarningAsync(settings, fixture, "DeleteLearnedExceptionsConfirmation", "DeleteLearnedExceptions", 1);
            Click(learnedDialog, "Confirm");
            await SettleAsync();
            await commands.WaitForIdleAsync();
            Assert.Empty(fixture.LiveSettings.AutoLearned);
            settings.NavigateTo(SettingsPage.Layouts);
            await SettleAsync();
            var english = Find<ComboBox>(settings, "EnglishLayout");
            var russian = Find<ComboBox>(settings, "RussianLayout");
            Assert.False(russian.IsEffectivelyVisible);
            var originalLayouts = fixture.Layouts;
            const string longLayoutName = "Английская раскладка клавиатуры (расширенный вариант)";
            fixture.Layouts = originalLayouts.SetItem(0, originalLayouts[0] with { DisplayName = longLayoutName });
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            var selectedLayoutText = english.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Text == longLayoutName && text.IsEffectivelyVisible);
            Assert.True(selectedLayoutText.Bounds.Height + 1 >= selectedLayoutText.TextLayout.Height);
            fixture.Layouts = originalLayouts;
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Name == "InstalledLayoutList" || Equals(text.Tag, "InstalledLayouts"));
            foreach (var (key, value) in new (string, Control)[]
            {
                ("EnglishLayout", english), ("RussianLayout", Find<TextBlock>(settings, "RussianLayoutValue"))
            })
            {
                var label = Find<TextBlock>(settings, $"{key}Label");
                var labelPosition = label.TranslatePoint(default, settings)!.Value;
                var valuePosition = value.TranslatePoint(default, settings)!.Value;
                Assert.True(labelPosition.X + label.Bounds.Width <= valuePosition.X);
                Assert.True(labelPosition.Y >= valuePosition.Y &&
                    labelPosition.Y + label.Bounds.Height <= valuePosition.Y + value.Bounds.Height);
            }
            Assert.False(Find<TextBlock>(settings, "LayoutPairStatus").IsEffectivelyVisible);
            english.SelectedIndex = 0;
            await commands.WaitForIdleAsync();
            await SettleAsync();
            var layoutWarning = Find<TextBlock>(settings, "LayoutPairStatus");
            Assert.True(layoutWarning.IsEffectivelyVisible);
            Assert.Equal(fixture.Model.Strings.Get("LayoutPairUnavailable"), layoutWarning.Text);
            english.SelectedIndex = 2;
            await commands.WaitForIdleAsync();
            Assert.False(layoutWarning.IsEffectivelyVisible);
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
            Assert.Contains(navigation.Items.OfType<ListBoxItem>(), item => Equals(item.Tag, SettingsPage.Layouts));
            Assert.Equal(SettingsPage.Layouts, Assert.IsType<ListBoxItem>(navigation.SelectedItem).Tag);
            Assert.Equal("us", fixture.Model.SelectedEnglishLayoutId);
            Assert.True(fixture.Model.HasUsableLayoutPair);
            Assert.Equal(layoutMutations, fixture.MutationCount);
            fixture.Layouts = installedLayouts;
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            Assert.Contains(navigation.Items.OfType<ListBoxItem>(), item => Equals(item.Tag, SettingsPage.Layouts));
            Assert.Contains(navigation.GetVisualDescendants().OfType<ListBoxItem>(),
                item => Equals(item.Tag, SettingsPage.General) && item.IsEffectivelyVisible && item.Bounds.Height > 0);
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
            await VerifyCorrectionAvailabilityAsync(settings, fixture, commands, directory, $"{culture}-{theme}");
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBox>(),
                control => control.Name == "GameApplication");
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<ListBox>(),
                control => control.Name == "GameDenialsList");
            settings.NavigateTo(SettingsPage.Exceptions);
            await SettleAsync();
            Click(settings, "ShowGameDenials");
            await SettleAsync();
            Find<TextBox>(settings, "GameApplication").Text = "owned.editor";
            Click(settings, "DenyGame");
            await commands.WaitForIdleAsync();
            Assert.Contains("owned.editor", fixture.LiveSettings.GameModeDeniedApps);
            settings.Width = 640;
            settings.Height = 480;
            await SettleAsync();
            await VerifyPageLayoutAsync(settings);
            settings.Width = 800;
            settings.Height = 600;
            Find<ListBox>(settings, "GameDenialsList").SelectedIndex = 0;
            Click(settings, "RestoreGameRecognition");
            await commands.WaitForIdleAsync();
            Assert.Empty(fixture.LiveSettings.GameModeDeniedApps);
            await VerifyApplicationAsync(settings, fixture, commands, directory, $"{culture}-{theme}", () => exitRequests);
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
            Assert.True(Find<ProgressBar>(settings, "BusyProgress").IsVisible);
            Assert.Equal(fixture.Model.Strings.Get("Busy"), Find<TextBlock>(settings, "BusyStatus").Text);
            Assert.True(Find<TextBlock>(settings, "BusyStatus").IsEffectivelyVisible);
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
            settings.NavigateTo(SettingsPage.Statistics);
            await SettleAsync();
            int mutationsBeforeClose = fixture.MutationCount;
            Click(settings, "ResetStatistics");
            await VerifyWarningAsync(settings, fixture, "ResetStatisticsConfirmation", "ResetStatistics");
            settings.Close();
            await SettleAsync();
            Assert.Empty(OwnedWindows(settings));
            Assert.Equal(mutationsBeforeClose, fixture.MutationCount);
            Console.WriteLine($"PASS {culture}/{theme}: status, statistics, layouts, exceptions, saved vocabulary, game denials, preferences, retry and internal import/export");
            await VerifyFilteredListsAsync(culture, theme, directory);
            await VerifyLongListsAsync(culture, theme, directory);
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
        await VerifyExitAfterConfirmationAsync();
    }

    private async Task VerifyInterfaceLanguageAsync()
    {
        using var fixture = new SettingsFixture(culture: "en")
        {
            CanPreviewSound = true,
            SoundChoices = [new("Pop", "SoundChoicePop"), new("Glass", "SoundChoiceGlass")]
        };
        var presentation = await DesktopPresentation.StartAsync(this, fixture.Model, fixture.AppVersion,
            () => Task.CompletedTask, showSettingsOnStart: false);
        try
        {
            presentation.ShowSettings(SettingsPage.Interface);
            await SettleAsync();
            var window = presentation.CurrentSettingsWindow!;
            Assert.Null(window.FindControl<Button>("NavigateBack"));
            await VerifyThemeAutomationAsync(window, fixture);
            window.NavigateTo(SettingsPage.Corrections);
            window.NavigateTo(SettingsPage.Interface);
            await SettleAsync();
            Find<ComboBox>(window, "InterfaceLanguageChoice").SelectedIndex = 1;
            await presentation.Commands.WaitForIdleAsync();
            await SettleAsync();
            Assert.Equal("ru", fixture.Model.Strings.Culture.TwoLetterISOLanguageName);
            Assert.Equal(InterfaceLanguage.Russian, fixture.Store.Load().InterfaceLanguage);
            window = presentation.CurrentSettingsWindow!;
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Интерфейс");
            await VerifyThemeAutomationAsync(window, fixture);
            PressHistoryKey(window, Key.Left);
            await SettleAsync();
            Assert.Equal(SettingsPage.Corrections, window.CurrentPage);
            PressHistoryKey(window, Key.Right);
            await SettleAsync();
            Assert.Equal(SettingsPage.Interface, window.CurrentPage);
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
            await VerifyThemeAutomationAsync(window, fixture);
            Find<ComboBox>(window, "InterfaceLanguageChoice").SelectedIndex = 0;
            await presentation.Commands.WaitForIdleAsync();
            await SettleAsync();
            Assert.Equal("en", fixture.Model.Strings.Culture.TwoLetterISOLanguageName);
            Assert.Equal(InterfaceLanguage.System, fixture.Store.Load().InterfaceLanguage);
            window = presentation.CurrentSettingsWindow!;
            window.NavigateTo(SettingsPage.Exceptions);
            await SettleAsync();
            Click(window, "ShowWordExceptions");
            await SettleAsync();
            // Изменение языка из опубликованного снимка сохраняет вложенную страницу и историю.
            fixture.LiveSettings.InterfaceLanguage = InterfaceLanguage.Russian;
            await presentation.Commands.RunAsync(fixture.Model.RefreshAsync);
            await SettleAsync();
            var localized = presentation.CurrentSettingsWindow!;
            Assert.NotSame(window, localized);
            VerifyNavigationOrder(Find<ListBox>(localized, "Navigation"));
            Assert.Equal(fixture.Model.Strings.Get("WordExceptions"), Find<TextBlock>(localized, "PageHeading").Text);
            PressHistoryKey(localized, Key.Left);
            await SettleAsync();
            Assert.Equal(fixture.Model.Strings.Get("ExceptionsTitle"), Find<TextBlock>(localized, "PageHeading").Text);
            PressHistoryKey(localized, Key.Right);
            await SettleAsync();
            Assert.Equal(fixture.Model.Strings.Get("WordExceptions"), Find<TextBlock>(localized, "PageHeading").Text);
            localized.NavigateTo(SettingsPage.Sounds);
            await SettleAsync();
            Assert.Equal(0, fixture.SoundPreviewCount);
            Find<ComboBox>(localized, "LayoutSoundName").SelectedIndex = 1;
            await presentation.Commands.WaitForIdleAsync();
            Assert.Equal("Glass", fixture.PreviewedSound);
            Assert.Equal(1, fixture.SoundPreviewCount);
            await presentation.Commands.RunAsync(() => fixture.Model.SetInterfaceLanguageAsync(InterfaceLanguage.English));
            await SettleAsync();
            localized = presentation.CurrentSettingsWindow!;
            Assert.Equal(SettingsPage.Sounds, localized.CurrentPage);
            Assert.Equal(fixture.Model.Strings.Get("SoundChoiceGlass"),
                Find<ComboBox>(localized, "LayoutSoundName").SelectedItem?.ToString());
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(1, fixture.SoundPreviewCount);
            Console.WriteLine("PASS: interface language changes immediately, retains the current page and updates the tray.");
        }
        finally
        {
            await presentation.RequestExitAsync();
        }
    }

    private static async Task VerifyThemeAutomationAsync(SettingsWindow window, SettingsFixture fixture)
    {
        var combo = Find<ComboBox>(window, "ThemeChoice");
        var peer = ControlAutomationPeer.CreatePeerForElement(combo);
        string selected = fixture.Model.Strings.Get($"Theme{fixture.LiveSettings.ThemePreference}");
        Assert.Equal(fixture.Model.Strings.Get("Theme"), peer.GetName());
        for (int cycle = 0; cycle < 2; cycle++)
        {
            Assert.Equal(selected, Assert.Single(Assert.IsAssignableFrom<ISelectionProvider>(peer).GetSelection()).GetName());
            Assert.Equal(selected, Assert.IsAssignableFrom<IValueProvider>(peer).Value);
            combo.IsDropDownOpen = true;
            await SettleAsync();
            for (int index = 0; index < 3; index++)
            {
                var item = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(index));
                Assert.Equal(fixture.Model.Strings.Get($"Theme{(ThemePreference)index}"),
                    ControlAutomationPeer.CreatePeerForElement(item).GetName());
            }
            combo.IsDropDownOpen = false;
            await SettleAsync();
        }
        Console.WriteLine($"PASS {fixture.Model.Strings.Culture}: theme automation names on open, close and recreation");
    }

    private async Task VerifyRecreatedSaveErrorAsync(string directory)
    {
        using var fixture = new SettingsFixture(culture: "en");
        var model = fixture.Model;
        var presentation = await DesktopPresentation.StartAsync(this, model, fixture.AppVersion,
            () => Task.CompletedTask);
        try
        {
            var window = presentation.CurrentSettingsWindow!;
            await SettleAsync();
            fixture.RejectSave = true;
            SetCheck(window, "SingleShift", !fixture.LiveSettings.IsSingleShiftEnabled);
            await presentation.Commands.WaitForIdleAsync();
            await presentation.Commands.RunAsync(model.RefreshAsync);
            Assert.Equal(model.Strings.Get("Ready"), model.Message);
            window.Close();
            presentation.ShowSettings(SettingsPage.Updates);
            await SettleAsync();
            var reopened = presentation.CurrentSettingsWindow!;
            Assert.NotSame(window, reopened);
            AssertNotification(reopened, model.Strings.Get("SaveFailed"), NotificationType.Error);
            await CaptureAsync(reopened, directory, "save-error-reopened-en");

            // Смена локали в опубликованном снимке пересоздаёт окно без новой попытки сохранения.
            fixture.LiveSettings.InterfaceLanguage = InterfaceLanguage.Russian;
            await presentation.Commands.RunAsync(model.RefreshAsync);
            await SettleAsync();
            var localized = presentation.CurrentSettingsWindow!;
            Assert.NotSame(reopened, localized);
            Assert.Equal("ru", model.Strings.Culture.TwoLetterISOLanguageName);
            Assert.Equal(model.Strings.Get("Ready"), model.Message);
            AssertNotification(localized, model.Strings.Get("SaveFailed"), NotificationType.Error);
            await CaptureAsync(localized, directory, "save-error-reopened-ru");
            fixture.RejectSave = false;
            var menu = TrayIcon.GetIcons(this)!.Single().Menu!;
            ClickMenu(MenuItem(menu, model.Strings.Get("RetrySave")));
            await presentation.Commands.WaitForIdleAsync();
            await SettleAsync();
            AssertNotification(localized, model.Strings.Get("Saved"));
            Assert.False(model.HasUnsavedChanges);
            Console.WriteLine("PASS: known save error survives reopen and language reconstruction");
        }
        finally
        {
            fixture.RejectSave = false;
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
            "SettingsWindow"
        })
        {
            var window = Assert.IsAssignableFrom<Window>(
                AvaloniaXamlLoader.Load(new Uri($"avares://Laywerty/Views/{resource}.axaml")));
            Assert.NotNull(window.Content);
        }

        foreach (string page in Enum.GetNames<SettingsPage>().Concat(
            new[] { "PersonalWords", "GameDenials", "WordExceptions", "LearnedExceptions" }))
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
        await SettleAsync();
        AssertNotification(presentation.CurrentSettingsWindow!, fixture.Model.Strings.Get("SaveFailed"), NotificationType.Error);
        fixture.RejectSave = false;
        Assert.True(await presentation.Commands.RunAsync(fixture.Model.SaveAsync));
        var window = presentation.CurrentSettingsWindow!;
        window.NavigateTo(SettingsPage.Statistics);
        await SettleAsync();
        Click(window, "ResetStatistics");
        await VerifyWarningAsync(window, fixture, "ResetStatisticsConfirmation", "ResetStatistics");
        int mutations = fixture.MutationCount;
        Assert.True(await presentation.RequestExitAsync());
        await SettleAsync();
        Assert.Empty(OwnedWindows(window));
        Assert.Equal(mutations, fixture.MutationCount);
        Assert.True(exited);
        Console.WriteLine("PASS exit: failed persistence after a pending import leaves retry available");
    }

    private async Task VerifyExitAfterConfirmationAsync()
    {
        using var fixture = new SettingsFixture();
        fixture.LiveSettings.Statistics.AutoSwitchCount = 1800;
        bool exited = false;
        var presentation = await DesktopPresentation.StartAsync(this, fixture.Model, fixture.AppVersion,
            () => { exited = true; return Task.CompletedTask; });
        var window = presentation.CurrentSettingsWindow!;
        window.NavigateTo(SettingsPage.Statistics);
        await SettleAsync();
        int mutations = fixture.MutationCount;
        Click(window, "ResetStatistics");
        var dialog = await VerifyWarningAsync(window, fixture, "ResetStatisticsConfirmation", "ResetStatistics");
        var saveGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.PendingSave = saveGate;
        Click(dialog, "Confirm");
        await SettleAsync();
        Assert.Empty(OwnedWindows(window));
        Assert.Equal(mutations + 1, fixture.MutationCount);
        Assert.True(fixture.Model.IsBusy);
        var exit = presentation.RequestExitAsync();
        try
        {
            Assert.False(exit.IsCompleted);
            Assert.False(exited);
        }
        finally
        {
            saveGate.SetResult(true);
        }
        Assert.True(await exit);
        Assert.True(exited);
        Assert.Equal(mutations + 1, fixture.MutationCount);
        Assert.Equal(0, fixture.Store.Load().Statistics.AutoSwitchCount);
        Console.WriteLine("PASS exit: confirmed command is tracked until persistence completes");
    }

    private static async Task VerifyOverviewStatusAsync(SettingsWindow settings, SettingsFixture fixture,
        string directory, string prefix)
    {
        int mutations = fixture.MutationCount;
        var model = fixture.Model;
        settings.NavigateTo(SettingsPage.Statistics);
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        var runtime = Find<TextBlock>(settings, "OverviewRuntimeStatus");
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Name == "OverviewBackgroundStatus");
        var layout = Find<TextBlock>(settings, "OverviewCurrentLayout");
        var indicator = Find<Border>(settings, "OverviewStatusIndicator");
        Assert.Equal(model.Strings.Culture.TwoLetterISOLanguageName == "ru" ? "Обзор" : "Overview",
            Find<TextBlock>(settings, "PageHeading").Text);

        void VerifyStatus(string runtimeKey)
        {
            Assert.Equal(model.Strings.Get(runtimeKey), runtime.Text);
            Assert.Equal(model.CurrentLayoutStatus, layout.Text);
            Assert.All(new Control[] { runtime, layout, indicator },
                control => Assert.True(control.IsEffectivelyVisible));
            Assert.Equal(mutations, fixture.MutationCount);
        }

        VerifyStatus("RuntimeInactive");
        var inactiveColor = Assert.IsAssignableFrom<ISolidColorBrush>(indicator.Background).Color;
        await CaptureAsync(settings, directory, $"{prefix}-overview-inactive");

        int snapshotReads = fixture.SnapshotReads;
        fixture.IsBackgroundInputActive = true;
        model.NotifyHostCapabilities();
        VerifyStatus("RuntimeActive");
        Assert.Equal(snapshotReads, fixture.SnapshotReads);
        var activeColor = Assert.IsAssignableFrom<ISolidColorBrush>(indicator.Background).Color;
        Assert.NotEqual(inactiveColor, activeColor);
        await CaptureAsync(settings, directory, $"{prefix}-overview-active");

        fixture.CurrentLayout = fixture.Layouts[0];
        await model.RefreshAsync();
        Assert.Equal(fixture.Layouts[0].DisplayName, layout.Text);
        fixture.CurrentLayout = null;
        await model.RefreshAsync();
        Assert.Equal(model.Strings.Get("UnknownLayout"), layout.Text);

        fixture.LiveSettings.IsAutoSwitchEnabled = false;
        await model.RefreshAsync();
        VerifyStatus("RuntimeManualOnly");
        Assert.NotEqual(activeColor, Assert.IsAssignableFrom<ISolidColorBrush>(indicator.Background).Color);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        await CaptureAsync(settings, directory, $"{prefix}-overview-manual");

        fixture.IsBackgroundInputActive = false;
        await model.RefreshAsync();
        VerifyStatus("RuntimeInactive");
        Assert.Equal(inactiveColor, Assert.IsAssignableFrom<ISolidColorBrush>(indicator.Background).Color);

        snapshotReads = fixture.SnapshotReads;
        fixture.UpdateStatus = UpdateStatus.RestartRequired;
        model.NotifyUpdateStatus();
        VerifyStatus("UpdateRuntimeRestartRequired");
        Assert.Equal(snapshotReads, fixture.SnapshotReads);
        Assert.NotEqual(activeColor, Assert.IsAssignableFrom<ISolidColorBrush>(indicator.Background).Color);
        await CaptureAsync(settings, directory, $"{prefix}-overview-restart");
        fixture.IsBackgroundInputActive = true;
        fixture.LiveSettings.IsAutoSwitchEnabled = true;
        await model.RefreshAsync();
        VerifyStatus("UpdateRuntimeRestartRequired");
        Assert.True(model.IsAutoSwitchEnabled);
        Assert.NotEqual(activeColor, Assert.IsAssignableFrom<ISolidColorBrush>(indicator.Background).Color);
        await CaptureAsync(settings, directory, $"{prefix}-overview-restart-active");

        fixture.UpdateStatus = UpdateStatus.Unavailable;
        fixture.IsBackgroundInputActive = false;
        fixture.LiveSettings.IsAutoSwitchEnabled = true;
        fixture.CurrentLayout = fixture.Layouts[2];
        await model.RefreshAsync();
        VerifyStatus("RuntimeInactive");
        settings.NavigateTo(SettingsPage.Layouts);
        await SettleAsync();
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        VerifyStatus("RuntimeInactive");
        Console.WriteLine($"PASS {prefix}: overview runtime, current layout and read-only navigation");
    }

    private static async Task VerifyTransientSaveFeedbackAsync(SettingsWindow settings, SettingsFixture fixture,
        PresentationCommands commands, string directory, string prefix)
    {
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        fixture.RejectSave = true;
        fixture.PendingSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SetCheck(settings, "AutoSwitch", false);
        await SettleAsync();
        Assert.True(Find<TextBlock>(settings, "BusyStatus").IsEffectivelyVisible);
        Assert.Null(settings.FindControl<Button>("RetrySave"));
        await VerifyLargeTextAsync(settings);
        fixture.PendingSave.SetResult(true);
        await commands.WaitForIdleAsync();
        fixture.PendingSave = null;
        await SettleAsync();
        AssertNotification(settings, fixture.Model.Strings.Get("SaveFailed"), NotificationType.Error);
        await Task.Delay(TimeSpan.FromMilliseconds(900));
        await SettleAsync();
        await CaptureAsync(settings, directory, $"{prefix}-save-failed");
        await Task.Delay(TimeSpan.FromSeconds(5));
        await SettleAsync();
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<NotificationCard>(),
            card => !card.IsClosed && !card.IsClosing);
        Assert.True(fixture.Model.HasUnsavedChanges);
        settings.NavigateTo(SettingsPage.About);
        await fixture.Model.RefreshAsync();
        await SettleAsync();
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<NotificationCard>(),
            card => !card.IsClosed && !card.IsClosing);
        Assert.Null(settings.FindControl<Button>("RetrySave"));
        fixture.RejectSave = false;
        int mutations = fixture.MutationCount;
        settings.NavigateTo(SettingsPage.Updates);
        fixture.PendingSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await SettleAsync();
        var retry = commands.RunAsync(fixture.Model.SaveAsync);
        await SettleAsync();
        AssertOrdinaryBusyOnUpdates(settings, fixture);
        await CaptureAsync(settings, directory, $"{prefix}-updates-retry-busy");
        fixture.PendingSave.SetResult(true);
        Assert.True(await retry);
        fixture.PendingSave = null;
        await SettleAsync();
        Assert.Equal(mutations, fixture.MutationCount);
        AssertNotification(settings, fixture.Model.Strings.Get("Saved"));
        Assert.False(fixture.Model.HasUnsavedChanges);
        await CaptureAsync(settings, directory, $"{prefix}-save-recovered");
        bool oldAutoCheck = fixture.LiveSettings.UpdatesAutoCheck;
        fixture.PendingSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SetCheck(settings, "UpdatesAutoCheck", !oldAutoCheck);
        await SettleAsync();
        AssertOrdinaryBusyOnUpdates(settings, fixture);
        await CaptureAsync(settings, directory, $"{prefix}-updates-autosave-busy");
        fixture.PendingSave.SetResult(true);
        await commands.WaitForIdleAsync();
        fixture.PendingSave = null;
        Assert.False(Find<TextBlock>(settings, "BusyStatus").IsVisible);
        SetCheck(settings, "UpdatesAutoCheck", oldAutoCheck);
        await commands.WaitForIdleAsync();
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        SetCheck(settings, "AutoSwitch", true);
        await commands.WaitForIdleAsync();
        Console.WriteLine($"PASS {prefix}: transient save feedback, navigation, retry without mutation");
    }

    private static void AssertOrdinaryBusyOnUpdates(SettingsWindow settings, SettingsFixture fixture)
    {
        Assert.True(Find<TextBlock>(settings, "BusyStatus").IsEffectivelyVisible);
        Assert.Equal(fixture.Model.Strings.Get("Busy"), Find<TextBlock>(settings, "BusyStatus").Text);
        Assert.True(Find<ProgressBar>(settings, "BusyProgress").IsEffectivelyVisible);
        Assert.False(Find<ProgressBar>(settings, "UpdateProgress").IsVisible);
    }

    private static async Task VerifyDestructiveConfirmationFocusAsync(SettingsWindow settings, SettingsFixture fixture,
        PresentationCommands commands, string directory, string prefix)
    {
        settings.NavigateTo(SettingsPage.Statistics);
        await SettleAsync();
        var trigger = Find<Button>(settings, "ResetStatistics");
        Assert.True(trigger.Focus());
        Assert.Equal(1800, fixture.LiveSettings.Statistics.AutoSwitchCount);
        int mutations = fixture.MutationCount;
        Click(settings, "ResetStatistics");
        var dialog = await VerifyWarningAsync(settings, fixture, "ResetStatisticsConfirmation", "ResetStatistics");
        var cancel = Find<Button>(dialog, "CancelConfirmation");
        Assert.Same(cancel, dialog.FocusManager!.GetFocusedElement());
        Assert.Same(settings, dialog.Owner);
        Assert.False(trigger.IsEffectivelyEnabled);
        trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Same(dialog, ConfirmationDialog(settings));
        await CaptureAsync(dialog, directory, $"{prefix}-reset-confirmation");
        cancel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape,
            PhysicalKey = PhysicalKey.Escape, KeyDeviceType = KeyDeviceType.Keyboard });
        await SettleAsync();
        Assert.DoesNotContain(dialog, OwnedWindows(settings));
        Assert.Equal(mutations, fixture.MutationCount);
        Assert.Same(trigger, settings.FocusManager!.GetFocusedElement());
        Assert.Equal(1800, fixture.LiveSettings.Statistics.AutoSwitchCount);
        Click(settings, "ResetStatistics");
        dialog = await VerifyWarningAsync(settings, fixture, "ResetStatisticsConfirmation", "ResetStatistics");
        dialog.Close();
        await SettleAsync();
        Assert.Empty(OwnedWindows(settings));
        Assert.Equal(mutations, fixture.MutationCount);
        Assert.Same(trigger, settings.FocusManager!.GetFocusedElement());
        Click(settings, "ResetStatistics");
        dialog = await VerifyWarningAsync(settings, fixture, "ResetStatisticsConfirmation", "ResetStatistics");
        PressFocusedSpace(dialog, "CancelConfirmation");
        await SettleAsync();
        Assert.Empty(OwnedWindows(settings));
        Assert.Equal(mutations, fixture.MutationCount);
        Assert.Equal(1800, fixture.LiveSettings.Statistics.AutoSwitchCount);
        Click(settings, "ResetStatistics");
        await SettleAsync();
        dialog = ConfirmationDialog(settings);
        ConfirmWithKeyboard(dialog);
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.Equal(mutations + 1, fixture.MutationCount);
        Assert.Equal(0, fixture.LiveSettings.Statistics.AutoSwitchCount);
        Assert.Same(trigger, settings.FocusManager!.GetFocusedElement());

        fixture.LiveSettings.Statistics.AutoSwitchCount = 1800;
        await fixture.Model.RefreshAsync();
        await SettleAsync();
        mutations = fixture.MutationCount;
        Click(settings, "ResetStatistics");
        await SettleAsync();
        dialog = ConfirmationDialog(settings);
        var refreshGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>? refresh = null;
        dialog.Closed += (_, _) =>
        {
            fixture.PendingSnapshotRead = refreshGate;
            refresh = commands.RunAsync(() => fixture.Model.RefreshAsync(preserveMessage: true));
        };
        ConfirmWithKeyboard(dialog);
        await SettleAsync();
        Assert.NotNull(refresh);
        Assert.True(fixture.Model.IsBusy);
        Assert.Same(Find<ListBox>(settings, "Navigation").SelectedItem, settings.FocusManager!.GetFocusedElement());
        refreshGate.SetResult(true);
        Assert.True(await refresh);
        fixture.PendingSnapshotRead = null;
        await commands.WaitForIdleAsync();
        await SettleAsync();
        Assert.Equal(mutations + 1, fixture.MutationCount);
        Assert.Equal(0, fixture.LiveSettings.Statistics.AutoSwitchCount);
        Console.WriteLine($"PASS {prefix}: modal confirmation, Escape, one mutation, restored focus and activation race");
    }

    private static IEnumerable<Window> OwnedWindows(Window owner) =>
        Assert.IsAssignableFrom<IClassicDesktopStyleApplicationLifetime>(Application.Current!.ApplicationLifetime).Windows
            .Where(window => window.Owner == owner);

    private static Window ConfirmationDialog(Window owner) =>
        Assert.Single(OwnedWindows(owner), window => window.Name == "DestructiveConfirmationDialog");

    private static async Task VerifyDesignSystemAsync(SettingsWindow settings)
    {
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        Assert.Equal(28, Find<TextBlock>(settings, "PageHeading").FontSize);
        foreach (var card in settings.GetVisualDescendants().OfType<Border>()
                     .Where(card => card.Classes.Contains("settingCard")))
        {
            Assert.Equal(new CornerRadius(8), card.CornerRadius);
            Assert.True(card.Bounds.Height >= 64);
        }
        foreach (var description in settings.GetVisualDescendants().OfType<TextBlock>()
                     .Where(text => text.Classes.Contains("settingDescription")))
        {
            Assert.Equal(13, description.FontSize);
            var card = description.GetVisualAncestors().OfType<Border>()
                .First(border => border.Classes.Contains("settingCard"));
            if (description.IsEffectivelyVisible)
                Assert.True(Contrast(description.Foreground!, card.Background!) >= 4.5);
        }
        var toggle = Find<ToggleSwitch>(settings, "AutoSwitch");
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(toggle)));
        Assert.Equal("AutoSwitch", AutomationProperties.GetLabeledBy(toggle)?.Tag);
        Assert.Equal(settings.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => Equals(text.Tag, "AutoSwitchDescription")).Text, AutomationProperties.GetHelpText(toggle));
        Assert.True(toggle.Focus(NavigationMethod.Tab));
        await SettleAsync();
        Assert.True(toggle.IsKeyboardFocusWithin);
        Assert.Contains(":focus-visible", toggle.Classes);
        VerifyFocusOutline(settings, toggle);
        settings.NavigateTo(SettingsPage.Interface);
        await SettleAsync();
        var combo = Find<ComboBox>(settings, "ThemeChoice");
        var comboCard = combo.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("settingCard"));
        Assert.True(Contrast(combo.BorderBrush!, comboCard.Background!) >= 3);
        Assert.True(combo.Focus(NavigationMethod.Tab));
        await SettleAsync();
        VerifyFocusOutline(settings, combo);
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        Console.WriteLine("PASS design system: typography, contrast, automation labels and keyboard focus");
    }

    private static void VerifyFocusOutline(SettingsWindow settings, Control control)
    {
        Assert.True(control.IsKeyboardFocusWithin);
        var outline = Find<Border>(settings, "SettingsFocusOutline");
        var inner = Find<Border>(settings, "SettingsFocusInner");
        Assert.True(outline.IsEffectivelyVisible && inner.IsEffectivelyVisible);
        Assert.True(outline.Bounds.Width > 0 && outline.Bounds.Height > 0);
        var outlinePosition = outline.TranslatePoint(default, control)!.Value;
        Assert.True(outlinePosition.X >= -2 && outlinePosition.Y >= -2 &&
                    outlinePosition.X + outline.Bounds.Width <= control.Bounds.Width + 2 &&
                    outlinePosition.Y + outline.Bounds.Height <= control.Bounds.Height + 2);
        Assert.True(outline.BorderThickness.Top >= 2 && inner.BorderThickness.Top >= 1);
        Assert.True(Contrast(outline.BorderBrush!, inner.BorderBrush!) >= 3);
    }

    private static double Contrast(IBrush foreground, IBrush background)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte value)
            {
                double channel = value / 255.0;
                return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }
        double first = Luminance(Assert.IsAssignableFrom<ISolidColorBrush>(foreground).Color);
        double second = Luminance(Assert.IsAssignableFrom<ISolidColorBrush>(background).Color);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    private static async Task VerifyContrastPalettesAsync(SettingsWindow settings, SettingsFixture fixture, string directory, string prefix)
    {
        var originalTheme = settings.RequestedThemeVariant;
        var originalBackground = Assert.IsAssignableFrom<ISolidColorBrush>(settings.Background).Color;
        var originalControls = await ReadPaletteProbeAsync(settings);
        var originalLinks = await ReadSettingLinkColorsAsync(settings);
        var originalAboutLink = await ReadAboutLinkColorsAsync(settings);
        var palettes = new[]
        {
            ("light", new ContrastPalette(Colors.White, Colors.Black, Colors.White, Colors.Black,
                Color.Parse("#000080"), Colors.White, Color.Parse("#595959"))),
            ("dark", new ContrastPalette(Colors.Black, Colors.White, Colors.Black, Colors.White,
                Colors.Yellow, Colors.Black, Color.Parse("#AAAAAA"))),
            ("mixed", new ContrastPalette(Colors.White, Colors.Black, Colors.Black, Colors.White,
                Color.Parse("#000080"), Colors.White, Color.Parse("#757575")))
        };
        foreach (var (name, palette) in palettes)
        {
            PresentationStyle.ApplyContrast(settings, palette);
            settings.NavigateTo(SettingsPage.Statistics);
            await SettleAsync();
            var button = Find<Button>(settings, "ResetStatistics");
            var presenter = button.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(control => control.Name == "PART_ContentPresenter");
            Assert.Equal(palette.Control, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color);
            Assert.Equal(palette.ControlText, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Foreground).Color);
            Assert.True(Contrast(presenter.Foreground!, presenter.Background!) >= 4.5);
            var classes = (IPseudoClasses)button.Classes;
            foreach (string state in new[] { ":pointerover", ":pressed" })
            {
                bool alreadySet = classes.Contains(state);
                classes.Add(state);
                await SettleAsync();
                Assert.Equal(palette.Highlight, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color);
                Assert.Equal(palette.HighlightText, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Foreground).Color);
                if (!alreadySet)
                    classes.Remove(state);
                await SettleAsync();
            }
            Assert.True(button.Focus(NavigationMethod.Tab));
            await SettleAsync();
            VerifyFocusOutline(settings, button);
            var selected = Assert.IsType<ListBoxItem>(Find<ListBox>(settings, "Navigation").SelectedItem);
            var navigationPresenter = selected.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(control => control.Name == "PART_ContentPresenter");
            Assert.Equal(palette.Highlight, Assert.IsAssignableFrom<ISolidColorBrush>(navigationPresenter.Background).Color);
            Assert.Equal(palette.HighlightText, Assert.IsAssignableFrom<ISolidColorBrush>(navigationPresenter.Foreground).Color);
            Assert.True(Contrast(navigationPresenter.Foreground!, navigationPresenter.Background!) >= 4.5);
            Click(settings, "ResetStatistics");
            await SettleAsync();
            var dialog = ConfirmationDialog(settings);
            PresentationStyle.ApplyContrast(dialog, palette);
            await SettleAsync();
            var confirm = Find<Button>(dialog, "Confirm").GetVisualDescendants().OfType<ContentPresenter>()
                .Single(control => control.Name == "PART_ContentPresenter");
            Assert.Equal(palette.Highlight, Assert.IsAssignableFrom<ISolidColorBrush>(confirm.Background).Color);
            Assert.Equal(palette.HighlightText, Assert.IsAssignableFrom<ISolidColorBrush>(confirm.Foreground).Color);
            await CaptureAsync(dialog, directory, $"{prefix}-contrast-{name}-dialog");
            Click(dialog, "CancelConfirmation");
            await SettleAsync();
            settings.NavigateTo(SettingsPage.General);
            await SettleAsync();
            var toggle = Find<ToggleSwitch>(settings, "AutoSwitch");
            var outer = toggle.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "OuterBorder");
            var on = toggle.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "SwitchKnobBounds");
            var offKnob = toggle.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(control => control.Name == "SwitchKnobOff");
            var onKnob = toggle.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(control => control.Name == "SwitchKnobOn");
            Assert.Equal(palette.ControlText, Assert.IsAssignableFrom<ISolidColorBrush>(offKnob.Fill).Color);
            Assert.True(Contrast(offKnob.Fill!, outer.Background!) >= 3);
            Assert.True(Contrast(onKnob.Fill!, on.Background!) >= 3);
            var disabledToggle = Find<ToggleSwitch>(settings, "AutoStart");
            var disabledKnob = disabledToggle.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(control => control.Name == "SwitchKnobOff");
            Assert.Equal(palette.GrayText, Assert.IsAssignableFrom<ISolidColorBrush>(disabledKnob.Fill).Color);
            await CaptureAsync(settings, directory, $"{prefix}-contrast-{name}-overview");
            settings.NavigateTo(SettingsPage.Interface);
            await SettleAsync();
            var combo = Find<ComboBox>(settings, "ThemeChoice");
            var comboBackground = combo.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "Background");
            Assert.Equal(palette.Control, Assert.IsAssignableFrom<ISolidColorBrush>(comboBackground.Background).Color);
            Assert.Equal(palette.ControlText, Assert.IsAssignableFrom<ISolidColorBrush>(combo.Foreground).Color);
            Assert.True(combo.Focus(NavigationMethod.Tab));
            await SettleAsync();
            VerifyFocusOutline(settings, combo);
            combo.IsDropDownOpen = true;
            await SettleAsync();
            var selectedChoice = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(combo.SelectedIndex));
            var choicePresenter = selectedChoice.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(control => control.Name == "PART_ContentPresenter");
            Assert.Equal(palette.Highlight, Assert.IsAssignableFrom<ISolidColorBrush>(choicePresenter.Background).Color);
            Assert.Equal(palette.HighlightText, Assert.IsAssignableFrom<ISolidColorBrush>(choicePresenter.Foreground).Color);
            var preview = selectedChoice.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name is "LightThemePreview" or "DarkThemePreview" && border.IsEffectivelyVisible);
            Assert.Equal(palette.Window, Assert.IsAssignableFrom<ISolidColorBrush>(preview.Background).Color);
            Assert.Equal(palette.WindowText, Assert.IsAssignableFrom<ISolidColorBrush>(preview.BorderBrush).Color);
            combo.IsDropDownOpen = false;
            await SettleAsync();
            await ReadAboutLinkColorsAsync(settings, palette, directory, $"{prefix}-contrast-{name}");
            await ReadSettingLinkColorsAsync(settings, palette, directory, $"{prefix}-contrast-{name}");
            settings.NavigateTo(SettingsPage.Exceptions);
            await SettleAsync();
            Click(settings, "ShowGameDenials");
            await SettleAsync();
            var input = Find<TextBox>(settings, "GameApplication");
            Assert.Equal(palette.Window, Assert.IsAssignableFrom<ISolidColorBrush>(input.Background).Color);
            Assert.Equal(palette.WindowText, Assert.IsAssignableFrom<ISolidColorBrush>(input.Foreground).Color);
            Assert.Equal(palette.Highlight, Assert.IsAssignableFrom<ISolidColorBrush>(input.SelectionBrush).Color);
            Assert.Equal(palette.HighlightText, Assert.IsAssignableFrom<ISolidColorBrush>(input.SelectionForegroundBrush).Color);
            var listSearch = Find<TextBox>(settings, "GameDenialsSearch");
            Assert.Equal(palette.Window, Assert.IsAssignableFrom<ISolidColorBrush>(listSearch.Background).Color);
            Assert.Equal(palette.WindowText, Assert.IsAssignableFrom<ISolidColorBrush>(listSearch.Foreground).Color);
            Assert.Equal(palette.WindowText, Assert.IsAssignableFrom<ISolidColorBrush>(
                Find<TextBlock>(settings, "GameDenialsCount").Foreground).Color);
            Assert.True(input.Focus(NavigationMethod.Tab));
            await SettleAsync();
            VerifyFocusOutline(settings, input);
            var disabled = Find<Button>(settings, "RestoreGameRecognition").GetVisualDescendants().OfType<ContentPresenter>()
                .Single(control => control.Name == "PART_ContentPresenter");
            Assert.Equal(palette.GrayText, Assert.IsAssignableFrom<ISolidColorBrush>(disabled.Foreground).Color);
            Assert.Equal(palette.Control, Assert.IsAssignableFrom<ISolidColorBrush>(disabled.Background).Color);
            await CaptureAsync(settings, directory, $"{prefix}-contrast-{name}-input");
            Assert.True(listSearch.Focus(NavigationMethod.Tab));
            await SettleAsync();
            VerifyFocusOutline(settings, listSearch);
            var installed = fixture.Layouts;
            int mutations = fixture.MutationCount;
            settings.NavigateTo(SettingsPage.Layouts);
            fixture.Layouts = installed.RemoveAt(1);
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            VerifyReadOnlyLayoutValue(settings, fixture, "EnglishLayout", installed[0].DisplayName, palette);
            VerifyReadOnlyLayoutValue(settings, fixture, "RussianLayout", installed[2].DisplayName, palette);
            await CaptureAsync(settings, directory, $"{prefix}-contrast-{name}-layouts-automatic");
            fixture.Layouts = [];
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            VerifyReadOnlyLayoutValue(settings, fixture, "EnglishLayout", fixture.Model.Strings.Get("NoSelection"), palette);
            VerifyReadOnlyLayoutValue(settings, fixture, "RussianLayout", fixture.Model.Strings.Get("NoSelection"), palette);
            await CaptureAsync(settings, directory, $"{prefix}-contrast-{name}-layouts-unavailable");
            fixture.Layouts = installed.RemoveAt(2);
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            VerifyPartialLayoutPair(settings, fixture);
            VerifyReadOnlyLayoutValue(settings, fixture, "RussianLayout", fixture.Model.Strings.Get("NoSelection"), palette);
            await CaptureAsync(settings, directory, $"{prefix}-contrast-{name}-layouts-partial");
            fixture.Layouts = installed;
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            bool autoSwitch = fixture.IsAutoSwitchEnabled;
            fixture.LiveSettings.IsAutoSwitchEnabled = false;
            await fixture.Model.RefreshAsync();
            settings.NavigateTo(SettingsPage.Corrections);
            await SettleAsync();
            var warnings = settings.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && text.Classes.Contains("statusWarning")).ToArray();
            Assert.Equal(4, warnings.Length);
            foreach (var warning in warnings)
            {
                var card = warning.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("settingCard"));
                Assert.Equal(palette.WindowText, Assert.IsAssignableFrom<ISolidColorBrush>(warning.Foreground).Color);
                Assert.Equal(palette.Window, Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color);
                Assert.True(Contrast(warning.Foreground!, card.Background!) >= 4.5);
            }
            await ResetPageScrollAsync(settings);
            await CaptureAsync(settings, directory, $"{prefix}-contrast-{name}-corrections");
            fixture.LiveSettings.IsAutoSwitchEnabled = autoSwitch;
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            Assert.Equal(mutations, fixture.MutationCount);
        }
        PresentationStyle.ApplyContrast(settings, null);
        await SettleAsync();
        Assert.Equal(originalTheme, settings.RequestedThemeVariant);
        Assert.Equal(originalBackground, Assert.IsAssignableFrom<ISolidColorBrush>(settings.Background).Color);
        Assert.DoesNotContain("highContrast", settings.Classes);
        Assert.Equal(originalControls, await ReadPaletteProbeAsync(settings));
        Assert.Equal(originalLinks, await ReadSettingLinkColorsAsync(settings));
        Assert.Equal(originalAboutLink, await ReadAboutLinkColorsAsync(settings));
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        Console.WriteLine($"PASS {prefix}: injected light/dark contrast palettes and restoration");
    }

    private static async Task<Color[]> ReadAboutLinkColorsAsync(SettingsWindow settings, ContrastPalette? palette = null,
        string? directory = null, string? prefix = null)
    {
        settings.NavigateTo(SettingsPage.About);
        await SettleAsync();
        var help = Find<HyperlinkButton>(settings, "AboutHelp");
        help.BringIntoView();
        await SettleAsync();
        var presenter = help.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(control => control.Name == "PART_ContentPresenter");
        var classes = (IPseudoClasses)help.Classes;
        var colors = new List<Color>();
        void ReadColors(Color? expectedBackground, Color? expectedForeground)
        {
            var background = Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color;
            var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Foreground).Color;
            colors.Add(background);
            colors.Add(foreground);
            if (expectedBackground is { } bg && expectedForeground is { } fg)
            {
                Assert.Equal(bg, background);
                Assert.Equal(fg, foreground);
                Assert.True(Contrast(presenter.Foreground!, presenter.Background!) >= 4.5);
            }
        }
        foreach (bool visited in new[] { false, true })
        {
            help.IsVisited = visited;
            foreach (string? state in new string?[] { null, ":pointerover", ":pressed" })
            {
                if (state is not null)
                    classes.Add(state);
                await SettleAsync();
                ReadColors(state is null ? palette?.Window : palette?.Highlight,
                    state is null ? palette?.WindowText : palette?.HighlightText);
                if (visited && state == ":pressed" && directory is not null)
                    await CaptureAsync(settings, directory, $"{prefix}-about-visited-pressed");
                if (state is not null)
                    classes.Remove(state);
            }
        }
        help.IsVisited = false;
        help.IsEnabled = false;
        await SettleAsync();
        ReadColors(palette?.Window, palette?.GrayText);
        help.IsEnabled = true;
        if (palette is not null)
        {
            Assert.True(help.Focus(NavigationMethod.Tab));
            await SettleAsync();
            VerifyFocusOutline(settings, help);
            if (directory is not null)
                await CaptureAsync(settings, directory, $"{prefix}-about");
        }
        return colors.ToArray();
    }

    private static async Task<Color[]> ReadSettingLinkColorsAsync(SettingsWindow settings, ContrastPalette? palette = null,
        string? directory = null, string? prefix = null)
    {
        var colors = new List<Color>();
        foreach (var (page, expectedCount) in new[] { (SettingsPage.Exceptions, 3), (SettingsPage.Learning, 1) })
        {
            settings.NavigateTo(page);
            await SettleAsync();
            var links = settings.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("settingLink")).ToArray();
            Assert.Equal(expectedCount, links.Length);
            foreach (var link in links)
            {
                Assert.True(link.IsEnabled);
                var presenter = link.GetVisualDescendants().OfType<ContentPresenter>()
                    .Single(control => control.Name == "PART_ContentPresenter");
                var texts = link.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)).ToArray();
                Assert.Contains(texts, text => text.Classes.Contains("settingTitle"));
                Assert.Contains(texts, text => text.Classes.Contains("settingDescription"));
                Assert.Contains(texts, text => text.Text == "›");
                var classes = (IPseudoClasses)link.Classes;
                bool originalHover = classes.Contains(":pointerover");
                bool originalPressed = classes.Contains(":pressed");
                try
                {
                    foreach (var (state, hover, pressed) in new[]
                    {
                        ("normal", false, false), ("hover", true, false),
                        ("pressed", false, true), ("hover-pressed", true, true),
                        ("restored", false, false)
                    })
                    {
                        classes.Set(":pointerover", hover);
                        classes.Set(":pressed", pressed);
                        await SettleAsync();
                        var background = Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background);
                        colors.Add(background.Color);
                        if (palette is { } expected)
                            Assert.Equal(hover || pressed ? expected.Highlight : expected.Window, background.Color);
                        foreach (var text in texts)
                        {
                            var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(text.Foreground);
                            colors.Add(foreground.Color);
                            if (palette is { } active)
                            {
                                double contrast = Contrast(foreground, background);
                                Assert.True(contrast >= 4.5,
                                    $"{link.Name} {state}: {text.Text}, {foreground.Color} on {background.Color}, contrast {contrast:F2}");
                                Assert.Equal(hover || pressed ? active.HighlightText : active.WindowText, foreground.Color);
                            }
                        }
                        if (directory is not null && prefix is not null && link == links[0] && state is "hover" or "pressed")
                            await CaptureAsync(settings, directory, $"{prefix}-{page}-link-{state}");
                    }
                }
                finally
                {
                    classes.Set(":pointerover", originalHover);
                    classes.Set(":pressed", originalPressed);
                    await SettleAsync();
                }
            }
        }
        return colors.ToArray();
    }

    private static async Task<Color[]> ReadPaletteProbeAsync(SettingsWindow settings)
    {
        static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
        settings.NavigateTo(SettingsPage.Statistics);
        await SettleAsync();
        var button = Find<Button>(settings, "ResetStatistics");
        var presenter = button.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(control => control.Name == "PART_ContentPresenter");
        var buttonColors = new[] { ColorOf(presenter.Background), ColorOf(presenter.Foreground) };
        settings.NavigateTo(SettingsPage.Interface);
        await SettleAsync();
        var combo = Find<ComboBox>(settings, "ThemeChoice");
        var comboColors = new[] { ColorOf(combo.Background), ColorOf(combo.Foreground), ColorOf(combo.BorderBrush) };
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        var toggle = Find<ToggleSwitch>(settings, "AutoSwitch");
        var knob = toggle.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(control => control.Name == "SwitchKnobOn");
        var toggleColor = ColorOf(knob.Fill);
        settings.NavigateTo(SettingsPage.Exceptions);
        await SettleAsync();
        Click(settings, "ShowGameDenials");
        await SettleAsync();
        var input = Find<TextBox>(settings, "GameApplication");
        return [.. buttonColors, .. comboColors, toggleColor, ColorOf(input.Background), ColorOf(input.Foreground), ColorOf(input.SelectionBrush)];
    }

    private static async Task VerifyCompactLayoutAsync(SettingsWindow settings, string directory, string prefix)
    {
        settings.Width = 640;
        settings.Height = 480;
        await SettleAsync();
        Assert.Equal(640, settings.ClientSize.Width, precision: 0);
        Assert.Equal(480, settings.ClientSize.Height, precision: 0);
        var toggle = Find<ToggleSwitch>(settings, "AutoSwitch");
        var card = toggle.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("settingCard"));
        var description = card.GetVisualDescendants().OfType<TextBlock>().Single(text => Equals(text.Tag, "AutoSwitchDescription"));
        Assert.True(description.TranslatePoint(default, card)!.Value.Y + description.Bounds.Height
                    <= toggle.TranslatePoint(default, card)!.Value.Y);
        foreach (var (width, height) in new[] { (640, 480), (800, 600), (1000, 700) })
        {
            settings.Width = width;
            settings.Height = height;
            foreach (var page in Enum.GetValues<SettingsPage>())
            {
                settings.NavigateTo(page);
                await SettleAsync();
                await VerifyPageLayoutAsync(settings);
                await ResetPageScrollAsync(settings);
                await CaptureAsync(settings, directory, $"{prefix}-{width}x{height}-{page}");
                if (width == 640)
                    await VerifyLargeTextAsync(settings);
                foreach (string child in page switch
                {
                    SettingsPage.Exceptions => new[] { "ShowGameDenials", "ShowWordExceptions", "ShowLearnedExceptions" },
                    SettingsPage.Learning => new[] { "ShowPersonalWords" },
                    _ => Array.Empty<string>()
                })
                {
                    Click(settings, child);
                    await SettleAsync();
                    await VerifyPageLayoutAsync(settings);
                    await ResetPageScrollAsync(settings);
                    await CaptureAsync(settings, directory, $"{prefix}-{width}x{height}-{child}");
                    if (width == 640)
                        await VerifyLargeTextAsync(settings);
                    Click(settings, "ParentBreadcrumb");
                    await SettleAsync();
                }
            }
            Console.WriteLine($"PASS {prefix}: layout {width}x{height}");
        }
        settings.Width = 800;
        settings.Height = 600;
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
    }

    private static async Task ResetPageScrollAsync(SettingsWindow settings)
    {
        var content = (Control)Find<ContentControl>(settings, "PageContent").Content!;
        foreach (var scroll in content.GetLogicalDescendants().OfType<ScrollViewer>())
            scroll.Offset = default;
        await SettleAsync();
    }

    private static async Task VerifyLargeTextAsync(SettingsWindow settings, Func<double, Task>? verify = null)
    {
        var textBlocks = settings.GetLogicalDescendants().OfType<TextBlock>()
            .Concat(settings.GetVisualDescendants().OfType<TextBlock>()).Distinct()
            .Select(text => (Text: text, FontSize: text.FontSize)).ToArray();
        var controls = settings.GetLogicalDescendants().OfType<TemplatedControl>()
            .Concat(settings.GetVisualDescendants().OfType<TemplatedControl>()).Distinct()
            .Select(control => (Control: control, FontSize: control.FontSize)).ToArray();
        try
        {
            foreach (double factor in new[] { 1.5, 2.0 })
            {
                foreach (var (text, fontSize) in textBlocks)
                    text.FontSize = fontSize * factor;
                foreach (var (control, fontSize) in controls)
                    control.FontSize = fontSize * factor;
                await SettleAsync();
                await VerifyPageLayoutAsync(settings);
                if (verify is not null)
                    await verify(factor);
            }
        }
        finally
        {
            foreach (var (text, fontSize) in textBlocks)
                text.FontSize = fontSize;
            foreach (var (control, fontSize) in controls)
                control.FontSize = fontSize;
            await SettleAsync();
            await ResetPageScrollAsync(settings);
        }
    }

    private static async Task VerifyPageLayoutAsync(SettingsWindow settings)
    {
        Control page = Find<ContentControl>(settings, "PageContent");
        var footer = Find<ScrollViewer>(settings, "FooterScroll");
        Assert.True(page.TranslatePoint(new Point(0, page.Bounds.Height), settings)!.Value.Y <=
                    footer.TranslatePoint(default, settings)!.Value.Y + 1);
        Assert.True(page.Bounds.Height >= 100, $"Page viewport {page.Bounds.Height}");
        foreach (var text in settings.GetVisualDescendants().OfType<TextBlock>()
                     .Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text) &&
                         !text.GetVisualAncestors().OfType<NotificationCard>().Any(card => card.IsClosing || card.IsClosed)))
            VerifyTextLayout(text, settings.CurrentPage);
        foreach (var input in page.GetVisualDescendants().OfType<TextBox>().Where(input => input.IsEffectivelyVisible))
        {
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>()
                .Single(presenter => presenter.Name == "PART_TextPresenter");
            Assert.Equal(input.FontSize, presenter.FontSize);
            Assert.True(presenter.Bounds.Height + 1 >= presenter.TextLayout.Height, input.Name);
        }
        foreach (var row in settings.GetVisualDescendants().OfType<SettingRow>())
        {
            var first = row.Children[0];
            var second = row.Children[1];
            if (first.IsEffectivelyVisible && second.IsEffectivelyVisible)
                Assert.True(first.Bounds.Right <= second.Bounds.X + 1 || first.Bounds.Bottom <= second.Bounds.Y + 1);
        }
        foreach (var control in settings.GetLogicalDescendants().OfType<Control>()
                     .Where(control => control.Name is not null && control.IsEffectivelyVisible &&
                         control is Button or ToggleSwitch or ComboBox or TextBox or ListBox).ToArray())
        {
            Assert.True(control.Bounds.Height > 0 && control.Bounds.Width > 0, $"{control.Name} bounds {control.Bounds}");
            Assert.False(string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(control).GetName()), $"{control.Name} automation name");
            if (control is not ListBox && control.GetVisualAncestors().OfType<ScrollViewer>().Any())
            {
                control.BringIntoView();
                await SettleAsync();
                VerifyReachable(control);
            }
        }
        var navigation = Find<ListBox>(settings, "Navigation");
        foreach (var item in navigation.Items.OfType<ListBoxItem>())
        {
            item.BringIntoView();
            await SettleAsync();
            VerifyReachable(item);
        }
        if (navigation.SelectedItem is ListBoxItem selected)
        {
            selected.BringIntoView();
            await SettleAsync();
        }
    }

    private static void VerifyReachable(Control control, Rect? area = null)
    {
        var rect = area ?? new Rect(control.Bounds.Size);
        foreach (var scroll in control.GetVisualAncestors().OfType<ScrollViewer>())
        {
            var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>()
                .Single(presenter => presenter.TemplatedParent == scroll && presenter.Name == "PART_ContentPresenter");
            var position = control.TranslatePoint(rect.TopLeft, viewport)!.Value;
            Assert.True(position.Y >= -1 && position.Y + rect.Height <= viewport.Bounds.Height + 1,
                $"{control.Name} vertical position {position}, bounds {control.Bounds}, viewport {viewport.Bounds}");
            Assert.True(position.X >= -1 && position.X + rect.Width <= viewport.Bounds.Width + 1,
                $"{control.Name} horizontal position {position}, bounds {control.Bounds}, viewport {viewport.Bounds}");
        }
    }

    private static async Task VerifyFilteredListsAsync(string culture, ThemePreference theme, string directory)
    {
        var editor = new ListEditor<DictionaryWordRow>(new ListBox(), new TextBlock(), row => row.Word,
            row => (row.Word, row.Language));
        var first = new DictionaryWordRow("sample", Language.English, 1, 0);
        var second = new DictionaryWordRow("sample", Language.Russian, 0, 1);
        editor.SetItems([first, second]);
        editor.List.SelectedIndex = 1;
        editor.SetItems([second with { AutomaticCount = 2 }, first]);
        Assert.Equal(0, editor.List.SelectedIndex);
        Assert.Equal(second with { AutomaticCount = 2 }, editor.Selected);
        editor.SetFilter(row => row.Language == Language.English);
        Assert.Equal(2, editor.Count);
        Assert.Equal(1, editor.VisibleCount);
        Assert.False(editor.HasSelection);
        editor.SetFilter(null);
        Assert.Equal(2, editor.VisibleCount);
        Assert.False(editor.HasSelection);

        using var fixture = new SettingsFixture(new SwitcherSettings
        {
            ThemePreference = theme,
            WordExceptions = ["alpha", "beta"],
            GameModeDeniedApps = ["alpha.exe", "beta.exe"],
        }, culture);
        fixture.SeedLearning();
        fixture.SeedFilteredLearning();
        fixture.LiveSettings.AutoLearned["sample"] = "hello";
        await fixture.Model.RefreshAsync();
        var commands = new PresentationCommands(fixture.Model);
        var settings = new SettingsWindow(fixture.Model, fixture.AppVersion, commands, () => Task.CompletedTask);
        settings.Show();
        try
        {
            await SettleAsync();
            foreach (var (parent, link, key, query, remove) in new[]
            {
                (SettingsPage.Exceptions, "ShowGameDenials", "GameDenials", "ALPHA", "RestoreGameRecognition"),
                (SettingsPage.Exceptions, "ShowWordExceptions", "WordExceptions", "ALPHA", "RemoveWordException"),
                (SettingsPage.Exceptions, "ShowLearnedExceptions", "LearnedExceptions", "SAMPLE", "RemoveLearnedException"),
                (SettingsPage.Learning, "ShowPersonalWords", "DictionaryEntries", "HELLO", "DeleteWord")
            })
            {
                settings.NavigateTo(parent);
                await SettleAsync();
                Click(settings, link);
                await SettleAsync();
                var list = Find<ListBox>(settings, key + "List");
                int total = list.Items.Count;
                list.SelectedIndex = 0;
                var search = Find<TextBox>(settings, key + "Search");
                Assert.Equal(fixture.Model.Strings.Get("ListSearch"), ControlAutomationPeer.CreatePeerForElement(search).GetName());
                Assert.True(search.Focus(NavigationMethod.Tab));
                search.RaiseEvent(new TextInputEventArgs
                {
                    RoutedEvent = InputElement.TextInputEvent, Text = "no-matching-fixture-entry"
                });
                await SettleAsync();
                Assert.Equal("no-matching-fixture-entry", search.Text);
                Assert.Empty(list.Items);
                Assert.Equal(-1, list.SelectedIndex);
                Assert.False(Find<Button>(settings, remove).IsEnabled);
                Assert.Equal(fixture.Model.Strings.Get("ListNoResults"), Find<TextBlock>(settings, key + "Empty").Text);
                await CaptureAsync(settings, directory, $"{culture}-{theme}-no-results-{key}");
                search.Text = query;
                await SettleAsync();
                Assert.Single(list.Items);
                Assert.Equal(string.Format(fixture.Model.Strings.Culture, fixture.Model.Strings.Get("ListCount"), 1, total),
                    Find<TextBlock>(settings, key + "Count").Text);
                list.SelectedIndex = 0;
                var selected = list.SelectedItem;
                search.Text = "";
                await SettleAsync();
                Assert.Equal(total, list.Items.Count);
                Assert.Equal(selected, list.SelectedItem);
                search.Text = query;
                await SettleAsync();
                await CaptureAsync(settings, directory, $"{culture}-{theme}-filtered-{key}");
                if (key == "GameDenials")
                {
                    var input = Find<TextBox>(settings, "GameApplication");
                    var add = Find<Button>(settings, "DenyGame");
                    Assert.False(add.IsEnabled);
                    input.Text = "manual-draft";
                    int mutations = fixture.MutationCount;
                    int saves = fixture.SaveCount;
                    var picker = Find<Button>(settings, "ChooseGameApplication");
                    var pickerError = Find<TextBlock>(settings, "GamePickerError");
                    foreach (Exception failure in new Exception[] { new Win32Exception(5), new COMException("private picker failure") })
                    {
                        var pending = new TaskCompletionSource<IReadOnlyList<IStorageFile>>();
                        settings.OpenApplicationPicker = _ => pending.Task;
                        Click(settings, "ChooseGameApplication");
                        await SettleAsync();
                        Assert.False(picker.IsEnabled);
                        Assert.False(pickerError.IsVisible);
                        pending.SetException(failure);
                        await SettleAsync();
                        Assert.True(picker.IsEnabled);
                        Assert.True(pickerError.IsVisible);
                        Assert.Equal(fixture.Model.Strings.Get("ApplicationPickerFailed"), pickerError.Text);
                        Assert.Equal("manual-draft", input.Text);
                        Assert.Equal(mutations, fixture.MutationCount);
                        Assert.Equal(saves, fixture.SaveCount);
                        Assert.Equal(new[] { "alpha.exe", "beta.exe" }, fixture.LiveSettings.GameModeDeniedApps.Order());
                        await CaptureAsync(settings, directory, $"{culture}-{theme}-picker-{failure.GetType().Name}");
                    }
                    settings.OpenApplicationPicker = options =>
                    {
                        Assert.False(options.AllowMultiple);
                        Assert.Equal("*.exe", Assert.Single(Assert.Single(options.FileTypeFilter!).Patterns!));
                        return Task.FromResult<IReadOnlyList<IStorageFile>>([]);
                    };
                    Click(settings, "ChooseGameApplication");
                    await SettleAsync();
                    Assert.Equal("manual-draft", input.Text);
                    Assert.Equal(mutations, fixture.MutationCount);
                    Assert.False(pickerError.IsVisible);
                    string testFile = Path.Combine(directory, "fixture-picker.exe");
                    File.WriteAllBytes(testFile, []);
                    settings.OpenApplicationPicker = async _ =>
                    {
                        var file = await settings.StorageProvider.TryGetFileFromPathAsync(testFile);
                        return [Assert.IsAssignableFrom<IStorageFile>(file)];
                    };
                    Click(settings, "ChooseGameApplication");
                    await SettleAsync();
                    Assert.Equal("fixture-picker.exe", input.Text);
                    Assert.Equal(mutations, fixture.MutationCount);
                    Click(settings, "DenyGame");
                    await commands.WaitForIdleAsync();
                    Assert.Contains("fixture-picker.exe", fixture.LiveSettings.GameModeDeniedApps);
                    Assert.Equal("alpha.exe", list.SelectedItem);
                    Click(settings, remove);
                    await commands.WaitForIdleAsync();
                    Assert.DoesNotContain("alpha.exe", fixture.LiveSettings.GameModeDeniedApps);
                    Assert.Contains("beta.exe", fixture.LiveSettings.GameModeDeniedApps);
                    Assert.Empty(list.Items);
                    input.Text = "invalid\0name";
                    Click(settings, "DenyGame");
                    await commands.WaitForIdleAsync();
                    Assert.Equal("invalid\0name", input.Text);
                    Assert.Equal(fixture.Model.Strings.Get("InvalidApplication"), fixture.Model.Message);
                }
                else if (key == "WordExceptions")
                {
                    var input = Find<TextBox>(settings, "NewWordException");
                    Assert.False(Find<Button>(settings, "AddWordException").IsEnabled);
                    input.Text = "bad/word";
                    Click(settings, "AddWordException");
                    await commands.WaitForIdleAsync();
                    Assert.Equal("bad/word", input.Text);
                    Assert.Equal(fixture.Model.Strings.Get("InvalidWordException"), fixture.Model.Message);
                    Click(settings, remove);
                    await commands.WaitForIdleAsync();
                    Assert.DoesNotContain("alpha", fixture.LiveSettings.WordExceptions);
                    Assert.Contains("beta", fixture.LiveSettings.WordExceptions);
                }
                else if (key == "LearnedExceptions")
                {
                    list.SelectedIndex = 0;
                    Click(settings, remove);
                    var dialog = await VerifyWarningAsync(settings, fixture, "DeleteLearnedExceptionConfirmation", "DeleteLearnedException");
                    int saves = fixture.SaveCount;
                    fixture.LiveSettings.AutoLearned.Remove("sample");
                    fixture.LiveSettings.AutoLearned["replacement"] = "hello";
                    await fixture.Model.RefreshAsync();
                    await SettleAsync();
                    Assert.False(dialog.IsVisible);
                    Assert.Equal(total, fixture.LiveSettings.AutoLearned.Count);
                    Assert.Equal("hello", fixture.LiveSettings.AutoLearned["replacement"]);
                    Assert.Equal(saves, fixture.SaveCount);
                    Assert.Empty(list.Items);
                    Assert.False(Find<Button>(settings, remove).IsEnabled);
                    Click(settings, "ClearLearnedExceptions");
                    dialog = await VerifyWarningAsync(settings, fixture, "DeleteLearnedExceptionsConfirmation", "DeleteLearnedExceptions", total);
                    fixture.LiveSettings.AutoLearned["snapshot-change"] = "new";
                    await fixture.Model.RefreshAsync();
                    await SettleAsync();
                    Assert.False(dialog.IsVisible);
                    Assert.Equal(total + 1, fixture.LiveSettings.AutoLearned.Count);
                    Assert.Same(Find<Button>(settings, "ClearLearnedExceptions"), settings.FocusManager!.GetFocusedElement());
                    Click(settings, "ClearLearnedExceptions");
                    dialog = await VerifyWarningAsync(settings, fixture, "DeleteLearnedExceptionsConfirmation", "DeleteLearnedExceptions", total + 1);
                    Click(dialog, "Confirm");
                    await commands.WaitForIdleAsync();
                    await SettleAsync();
                    Assert.Empty(fixture.LiveSettings.AutoLearned);
                    Assert.Equal(fixture.Model.Strings.Get("EmptyList"), Find<TextBlock>(settings, key + "Empty").Text);
                }
                else
                {
                    var language = Find<ComboBox>(settings, "DictionaryLanguage");
                    language.SelectedIndex = 2;
                    await SettleAsync();
                    Assert.Empty(list.Items);
                    Assert.False(Find<Button>(settings, remove).IsEnabled);
                    search.Text = "";
                    await SettleAsync();
                    var russian = Assert.IsType<DictionaryWordRow>(Assert.Single(list.Items));
                    Assert.Equal(Language.Russian, russian.Language);
                    VerifyDictionaryItemName(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0)), russian, fixture);
                    language.SelectedIndex = 1;
                    await SettleAsync();
                    Assert.Equal(total - 1, list.Items.Count);
                    Assert.All(list.Items, item => Assert.Equal(Language.English, Assert.IsType<DictionaryWordRow>(item).Language));
                    search.Text = "PNEUMONO";
                    settings.Width = 640;
                    settings.Height = 480;
                    await SettleAsync();
                    Assert.Single(list.Items);
                    list.SelectedIndex = 0;
                    await VerifyLargeTextAsync(settings, async factor =>
                    {
                        list.ScrollIntoView(0);
                        await SettleAsync();
                        var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
                        VerifyDictionaryItemName(item, Assert.IsType<DictionaryWordRow>(list.Items[0]), fixture);
                        var word = item.GetVisualDescendants().OfType<TextBlock>().Single(text =>
                            text.Text == "pneumonoultramicroscopicsilicovolcanoconiosis");
                        VerifyTextLayout(word, SettingsPage.Learning);
                        word.BringIntoView();
                        await SettleAsync();
                        VerifyReachable(word);
                        if (factor == 2)
                            await CaptureAsync(settings, directory, $"{culture}-{theme}-long-dictionary-word");
                    });
                    settings.Width = 800;
                    settings.Height = 600;
                    search.Text = "HELLO";
                    await SettleAsync();
                    list.SelectedIndex = 0;
                    Click(settings, "DeleteWord");
                    var dialog = await VerifyWarningAsync(settings, fixture, "DeleteWordConfirmation", "DeleteWordAction");
                    int saves = fixture.SaveCount;
                    fixture.ReplaceManualWord("novel", "replacement");
                    await fixture.Model.RefreshAsync();
                    await SettleAsync();
                    Assert.False(dialog.IsVisible);
                    Assert.Equal(total, fixture.Model.Settings!.Vocabulary.Length);
                    Assert.Contains(fixture.Model.Settings.Vocabulary, row => row.Word == "replacement");
                    Assert.Contains(fixture.Model.Settings.Vocabulary, row => row.Word == "hello");
                    Assert.Equal(saves, fixture.SaveCount);
                    Assert.Equal("hello", Assert.IsType<DictionaryWordRow>(list.SelectedItem).Word);
                    Assert.Same(Find<Button>(settings, "DeleteWord"), settings.FocusManager!.GetFocusedElement());
                    Click(settings, "DeleteWord");
                    dialog = await VerifyWarningAsync(settings, fixture, "DeleteWordConfirmation", "DeleteWordAction");
                    Click(dialog, "Confirm");
                    await commands.WaitForIdleAsync();
                    await SettleAsync();
                    Assert.Empty(list.Items);
                    Click(settings, "ClearWords");
                    dialog = await VerifyWarningAsync(settings, fixture, "DeleteWordsConfirmation", "DeleteWordsAction", total - 1);
                    saves = fixture.SaveCount;
                    fixture.ReplaceManualWord("replacement", "substitute");
                    await fixture.Model.RefreshAsync();
                    await SettleAsync();
                    Assert.False(dialog.IsVisible);
                    Assert.Equal(total - 1, fixture.Model.Settings!.Vocabulary.Length);
                    Assert.Contains(fixture.Model.Settings.Vocabulary, row => row.Word == "substitute");
                    Assert.Equal(saves, fixture.SaveCount);
                    Assert.Same(Find<Button>(settings, "ClearWords"), settings.FocusManager!.GetFocusedElement());
                    Click(settings, "ClearWords");
                    dialog = await VerifyWarningAsync(settings, fixture, "DeleteWordsConfirmation", "DeleteWordsAction", total - 1);
                    await CaptureAsync(dialog, directory, $"{culture}-{theme}-filtered-clear-confirmation");
                    Click(dialog, "Confirm");
                    await commands.WaitForIdleAsync();
                    await SettleAsync();
                    Assert.Empty(fixture.Model.Settings!.Vocabulary);
                    Assert.Equal(fixture.Model.Strings.Get("EmptyList"), Find<TextBlock>(settings, key + "Empty").Text);
                }
            }
            Console.WriteLine($"PASS {culture}-{theme}: filtered lists, selection, picker, modal counts and snapshot changes");
        }
        finally
        {
            settings.Close();
        }
        await VerifyPickerCompletionAfterCloseAsync(fixture, commands, directory);
    }

    private static async Task VerifyPickerCompletionAfterCloseAsync(SettingsFixture fixture, PresentationCommands commands, string directory)
    {
        foreach (bool fail in new[] { true, false })
        {
            var settings = new SettingsWindow(fixture.Model, fixture.AppVersion, commands, () => Task.CompletedTask);
            settings.Show();
            try
            {
                settings.NavigateTo(SettingsPage.Exceptions);
                await SettleAsync();
                Click(settings, "ShowGameDenials");
                await SettleAsync();
                var input = Find<TextBox>(settings, "GameApplication");
                var error = Find<TextBlock>(settings, "GamePickerError");
                input.Text = "closing-draft";
                int mutations = fixture.MutationCount;
                int saves = fixture.SaveCount;
                var pending = new TaskCompletionSource<IReadOnlyList<IStorageFile>>();
                settings.OpenApplicationPicker = _ => pending.Task;
                Click(settings, "ChooseGameApplication");
                await SettleAsync();
                Assert.False(Find<Button>(settings, "ChooseGameApplication").IsEnabled);
                IStorageFile? file = fail ? null : Assert.IsAssignableFrom<IStorageFile>(
                    await settings.StorageProvider.TryGetFileFromPathAsync(Path.Combine(directory, "fixture-picker.exe")));
                settings.Close();
                await SettleAsync();
                if (fail)
                    pending.SetException(new COMException("private picker failure after close"));
                else
                    pending.SetResult([file!]);
                await SettleAsync();
                Assert.False(settings.IsVisible);
                Assert.False(error.IsVisible);
                Assert.Equal("closing-draft", input.Text);
                Assert.Equal(mutations, fixture.MutationCount);
                Assert.Equal(saves, fixture.SaveCount);
            }
            finally
            {
                if (settings.IsVisible)
                    settings.Close();
            }
        }
    }

    private static async Task VerifyLegacySoundFocusAfterRefreshAsync()
    {
        using var fixture = new SettingsFixture { CanPreviewSound = true };
        await fixture.Model.RefreshAsync();
        var commands = new PresentationCommands(fixture.Model);
        var window = new SettingsWindow(fixture.Model, fixture.AppVersion, commands);
        window.Show();
        try
        {
            window.NavigateTo(SettingsPage.Sounds);
            await SettleAsync();
            var input = Find<TextBox>(window, "LegacyLayoutSoundName");
            var toggle = Find<ToggleSwitch>(window, "Sound");
            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Glass";
            var refreshGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.PendingSnapshotRead = refreshGate;
            var refresh = commands.RunAsync(fixture.Model.RefreshAsync);
            await SettleAsync();
            Assert.False(input.IsEnabled);
            Assert.NotSame(input, window.FocusManager!.GetFocusedElement());
            Assert.Equal(0, fixture.MutationCount);
            Assert.Equal(0, fixture.SoundPreviewCount);
            fixture.PendingSnapshotRead = null;
            refreshGate.SetResult(true);
            Assert.True(await refresh);
            await SettleAsync();
            Assert.True(input.IsEnabled);
            Assert.Equal("Glass", input.Text);
            Assert.Equal(0, fixture.MutationCount);
            Assert.Equal(0, fixture.SoundPreviewCount);
            Assert.True(toggle.Focus(NavigationMethod.Tab));
            await SettleAsync();
            await commands.WaitForIdleAsync();
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(1, fixture.MutationCount);
            Assert.Equal(1, fixture.SaveCount);
            Assert.Equal(1, fixture.SoundPreviewCount);
            Assert.Equal("Glass", fixture.PreviewedSound);
            await commands.RunAsync(fixture.Model.RefreshAsync);
            Assert.True(input.Focus(NavigationMethod.Tab));
            Assert.True(toggle.Focus(NavigationMethod.Tab));
            await SettleAsync();
            Assert.Equal(1, fixture.MutationCount);
            Assert.Equal(1, fixture.SaveCount);
            Assert.Equal(1, fixture.SoundPreviewCount);
            Console.WriteLine("PASS legacy sound draft: host refresh takes focus, next focus change applies once");
        }
        finally
        {
            fixture.PendingSnapshotRead?.TrySetResult(true);
            window.Close();
        }
    }

    private static async Task VerifySoundSelectionDuringStopAsync()
    {
        using var fixture = new SettingsFixture
        {
            CanPreviewSound = true,
            SoundChoices = [new("Pop", "SoundChoicePop"), new("Glass", "SoundChoiceGlass")]
        };
        var model = fixture.Model;
        await model.RefreshAsync();
        var messages = new List<string>();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.Message))
                messages.Add(model.Message);
        };
        var commands = new PresentationCommands(model);
        var window = new SettingsWindow(model, fixture.AppVersion, commands);
        var applySnapshotGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopSnapshotGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Show();
        try
        {
            window.NavigateTo(SettingsPage.Sounds);
            await SettleAsync();
            fixture.PendingSnapshotRead = applySnapshotGate;
            Find<ComboBox>(window, "LayoutSoundName").SelectedIndex = 1;
            await SettleAsync();
            Assert.True(model.IsBusy);
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(1, fixture.MutationCount);
            Assert.Equal(1, fixture.SaveCount);
            // Остановка сохранит тот же снимок, но её публикация будет завершена позже.
            fixture.PendingSnapshotRead = stopSnapshotGate;
            var stop = model.StopAsync().AsTask();
            await SettleAsync();
            Assert.False(stop.IsCompleted);
            Assert.Equal(2, fixture.SaveCount);
            applySnapshotGate.SetResult(true);
            await commands.WaitForIdleAsync();
            Assert.True(model.IsBusy);
            Assert.False(stop.IsCompleted);
            Assert.Equal(1, fixture.SoundPreviewCount);
            Assert.Equal("Glass", fixture.PreviewedSound);
            Assert.Equal(model.Strings.Get("SoundPreviewed"), model.Message);
            stopSnapshotGate.SetResult(true);
            Assert.True(await stop);
            Assert.False(model.IsBusy);
            Assert.False(model.HasUnsavedChanges);
            Assert.Equal("Glass", model.Settings?.LayoutSoundName);
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(1, fixture.MutationAttemptCount);
            Assert.Equal(1, fixture.MutationCount);
            Assert.Equal(2, fixture.SaveCount);
            Assert.Equal(1, fixture.SoundPreviewCount);
            Assert.Equal(model.Strings.Get("SoundPreviewed"), model.Message);
            Assert.DoesNotContain(model.Strings.Get("Busy"), messages);
            Assert.False(model.MessageIsFailure);
            Console.WriteLine("PASS sound selection: concurrent stop preserves one mutation, one preview and success");
        }
        finally
        {
            applySnapshotGate.TrySetResult(true);
            stopSnapshotGate.TrySetResult(true);
            fixture.PendingSnapshotRead = null;
            window.Close();
        }
    }

    private static async Task VerifyLegacySoundFocusAsync(string directory)
    {
        using var fixture = new SettingsFixture { CanPreviewSound = true };
        await fixture.Model.RefreshAsync();
        var commands = new PresentationCommands(fixture.Model);
        var window = new SettingsWindow(fixture.Model, fixture.AppVersion, commands);
        window.Show();
        try
        {
            window.NavigateTo(SettingsPage.Sounds);
            await SettleAsync();
            var input = Find<TextBox>(window, "LegacyLayoutSoundName");
            var toggle = Find<ToggleSwitch>(window, "Sound");
            Assert.Equal(0, fixture.SoundPreviewCount);
            int previews = 0;
            async Task CheckSavedAsync(string value, int mutations, int saves)
            {
                await SettleAsync();
                await commands.WaitForIdleAsync();
                await SettleAsync();
                Assert.Equal(value, fixture.Store.Load().LayoutSoundName);
                Assert.Equal(mutations + 1, fixture.MutationCount);
                Assert.Equal(saves + 1, fixture.SaveCount);
                Assert.Equal(++previews, fixture.SoundPreviewCount);
                Assert.Equal(value, fixture.PreviewedSound);
            }
            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Glass";
            await SettleAsync();
            Assert.Equal(0, fixture.SoundPreviewCount);
            Assert.Equal("Pop", fixture.LiveSettings.LayoutSoundName);
            int mutations = fixture.MutationCount;
            int saves = fixture.SaveCount;
            Assert.True(toggle.Focus(NavigationMethod.Tab));
            await CheckSavedAsync("Glass", mutations, saves);

            foreach (NavigationMethod method in new[] { NavigationMethod.Tab, NavigationMethod.Pointer })
            {
                Assert.True(input.Focus(NavigationMethod.Tab));
                input.Text = method == NavigationMethod.Tab ? "Ping" : "Basso";
                mutations = fixture.MutationCount;
                saves = fixture.SaveCount;
                await SettleAsync();
                Assert.Equal(mutations, fixture.MutationCount);
                Assert.Equal(saves, fixture.SaveCount);
                Assert.Equal(previews, fixture.SoundPreviewCount);
                Assert.True(toggle.Focus(method));
                await CheckSavedAsync(method == NavigationMethod.Tab ? "Ping" : "Basso", mutations, saves);
            }
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "PreviewSound" or "ApplyLegacySound");
            await CaptureAsync(window, directory, "legacy-sound-applied");
            mutations = fixture.MutationCount;
            saves = fixture.SaveCount;
            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Basso";
            Assert.True(toggle.Focus(NavigationMethod.Tab));
            await SettleAsync();
            Assert.Equal(previews, fixture.SoundPreviewCount);
            Assert.Equal(mutations, fixture.MutationCount);
            Assert.Equal(saves, fixture.SaveCount);

            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "";
            input.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, PhysicalKey = PhysicalKey.Enter,
                KeyDeviceType = KeyDeviceType.Keyboard
            });
            await commands.WaitForIdleAsync();
            Assert.Equal(fixture.Model.Strings.Get("InvalidSound"), fixture.Model.Message);
            Assert.Equal(mutations, fixture.MutationCount);
            Assert.Equal(saves, fixture.SaveCount);
            Assert.Equal(previews, fixture.SoundPreviewCount);

            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Ping";
            fixture.PendingSoundPreview = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var currentNavigation = Assert.IsType<ListBoxItem>(Find<ListBox>(window, "Navigation").SelectedItem);
            Assert.True(currentNavigation.Focus(NavigationMethod.Tab));
            window.NavigateTo(SettingsPage.Sounds);
            await SettleAsync();
            Assert.True(fixture.Model.IsBusy);
            Assert.Equal(mutations + 1, fixture.MutationCount);
            Assert.Equal(saves + 1, fixture.SaveCount);
            fixture.PendingSoundPreview.SetResult(true);
            fixture.PendingSoundPreview = null;
            await CheckSavedAsync("Ping", mutations, saves);
            Assert.Equal(SettingsPage.Sounds, window.CurrentPage);
            await CaptureAsync(window, directory, "legacy-sound-current-navigation-saved");

            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Glass";
            mutations = fixture.MutationCount;
            saves = fixture.SaveCount;
            fixture.PendingSoundPreview = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.NavigateTo(SettingsPage.Interface);
            await SettleAsync();
            Assert.True(fixture.Model.IsBusy);
            Assert.Equal(mutations + 1, fixture.MutationCount);
            fixture.PendingSoundPreview.SetResult(true);
            fixture.PendingSoundPreview = null;
            await CheckSavedAsync("Glass", mutations, saves);
            window.NavigateTo(SettingsPage.Sounds);
            await SettleAsync();
            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Click";
            mutations = fixture.MutationCount;
            saves = fixture.SaveCount;
            input.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, PhysicalKey = PhysicalKey.Enter,
                KeyDeviceType = KeyDeviceType.Keyboard
            });
            await CheckSavedAsync("Click", mutations, saves);
            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Pop";
            mutations = fixture.MutationCount;
            saves = fixture.SaveCount;
            Assert.True(toggle.Focus(NavigationMethod.Pointer));
            await CheckSavedAsync("Pop", mutations, saves);
            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Ping";
            mutations = fixture.MutationCount;
            saves = fixture.SaveCount;
            window.Close();
            await CheckSavedAsync("Ping", mutations, saves);
            Assert.False(window.IsVisible);
            window = new SettingsWindow(fixture.Model, fixture.AppVersion, commands);
            window.Show();
            window.NavigateTo(SettingsPage.Sounds);
            await SettleAsync();
            input = Find<TextBox>(window, "LegacyLayoutSoundName");
            Assert.Equal(previews, fixture.SoundPreviewCount);
            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Basso";
            mutations = fixture.MutationCount;
            saves = fixture.SaveCount;
            fixture.PendingSoundPreview = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Close();
            await SettleAsync();
            Assert.False(window.IsVisible);
            Assert.Equal(mutations + 1, fixture.MutationCount);
            Assert.Equal(saves + 1, fixture.SaveCount);
            fixture.PendingSoundPreview.SetResult(true);
            fixture.PendingSoundPreview = null;
            await CheckSavedAsync("Basso", mutations, saves);
            Assert.False(window.IsVisible);
            Console.WriteLine("PASS legacy sound input: focus, automatic preview, navigation, Enter and close");
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    private async Task VerifyLegacySoundExitAsync(string directory)
    {
        using var fixture = new SettingsFixture { CanPreviewSound = true };
        int shutdowns = 0;
        var presentation = await DesktopPresentation.StartAsync(this, fixture.Model, fixture.AppVersion,
            () => { shutdowns++; return Task.CompletedTask; }, showSettingsOnStart: false);
        try
        {
            presentation.ShowSettings(SettingsPage.Sounds);
            await SettleAsync();
            var window = presentation.CurrentSettingsWindow!;
            var input = Find<TextBox>(window, "LegacyLayoutSoundName");
            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Glass";
            int mutations = fixture.MutationCount;
            int attempts = fixture.MutationAttemptCount;
            int saves = fixture.SaveCount;
            fixture.PendingSnapshotRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var refresh = presentation.Commands.RunAsync(fixture.Model.RefreshAsync);
            fixture.RejectMutation = true;
            await SettleAsync();
            Task<bool> exit = presentation.RequestExitAsync();
            Assert.True(presentation.Commands.IsClosing);
            Assert.False(exit.IsCompleted);
            Assert.Equal(mutations, fixture.MutationCount);
            window.Close();
            Assert.True(window.IsVisible);
            fixture.PendingSnapshotRead.SetResult(true);
            fixture.PendingSnapshotRead = null;
            await refresh;
            Assert.False(await exit);
            await SettleAsync();
            Assert.False(presentation.Commands.IsClosing);
            Assert.Same(window, presentation.CurrentSettingsWindow);
            Assert.True(window.IsVisible);
            Assert.Equal(SettingsPage.Sounds, window.CurrentPage);
            Assert.True(input.IsEffectivelyVisible && input.IsEnabled);
            Assert.Equal("Glass", input.Text);
            Assert.Equal("Pop", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(mutations, fixture.MutationCount);
            Assert.Equal(attempts + 1, fixture.MutationAttemptCount);
            Assert.Equal(0, fixture.SoundPreviewCount);
            Assert.Equal(saves + 1, fixture.SaveCount);
            Assert.False(fixture.Model.HasUnsavedChanges);
            Assert.Equal(0, shutdowns);
            AssertNotification(window, fixture.Model.Strings.Get("OperationFailed"), NotificationType.Error);
            await CaptureAsync(window, directory, "legacy-sound-exit-rejected");
            fixture.RejectMutation = false;
            Assert.True(await presentation.RequestExitAsync());
            Assert.Equal(1, shutdowns);
            Assert.Equal(mutations + 1, fixture.MutationCount);
            Assert.Equal(attempts + 2, fixture.MutationAttemptCount);
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(1, fixture.SoundPreviewCount);
            Assert.Equal("Glass", fixture.PreviewedSound);
            Assert.Null(presentation.CurrentSettingsWindow);
            Console.WriteLine("PASS legacy sound input: rejected accepted melody keeps exit available for a single successful retry");
        }
        finally
        {
            fixture.PendingSnapshotRead?.TrySetResult(true);
            fixture.RejectMutation = false;
            if (!presentation.Commands.IsClosing)
                await presentation.RequestExitAsync();
        }
    }

    private async Task VerifyLegacySoundSaveRetryAsync()
    {
        using var fixture = new SettingsFixture { CanPreviewSound = true };
        var presentation = await DesktopPresentation.StartAsync(this, fixture.Model, fixture.AppVersion,
            () => Task.CompletedTask, showSettingsOnStart: false);
        try
        {
            presentation.ShowSettings(SettingsPage.Sounds);
            await SettleAsync();
            var window = presentation.CurrentSettingsWindow!;
            var input = Find<TextBox>(window, "LegacyLayoutSoundName");
            Assert.True(input.Focus(NavigationMethod.Tab));
            input.Text = "Glass";
            int mutations = fixture.MutationCount;
            fixture.RejectSave = true;
            Assert.False(await presentation.RequestExitAsync());
            Assert.False(presentation.Commands.IsClosing);
            Assert.True(fixture.Model.HasUnsavedChanges);
            Assert.Equal("Glass", fixture.LiveSettings.LayoutSoundName);
            Assert.Equal(mutations + 1, fixture.MutationCount);
            await SettleAsync();
            AssertNotification(window, fixture.Model.Strings.Get("SaveFailed"), NotificationType.Error);
            Assert.Equal(0, fixture.SoundPreviewCount);
            fixture.RejectSave = false;
            Assert.True(await presentation.RequestExitAsync());
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(mutations + 1, fixture.MutationCount);
            Assert.Equal(0, fixture.SoundPreviewCount);
            Console.WriteLine("PASS legacy sound input: persistence retry does not repeat the applied mutation");
        }
        finally
        {
            fixture.RejectSave = false;
            if (!presentation.Commands.IsClosing)
                await presentation.RequestExitAsync();
        }
    }

    private static async Task VerifySecondaryPagesAsync(string culture, ThemePreference theme, string directory)
    {
        using var fixture = new SettingsFixture(new SwitcherSettings
        {
            ThemePreference = theme,
            UpdatesAutoCheck = true,
            Statistics = new Statistics { AutoSwitchCount = 1800 }
        }, culture)
        {
            SoundChoices = [new("Pop", "SoundChoicePop"), new("Glass", "SoundChoiceGlass"), new("None", "SoundChoiceNone")]
        };
        await fixture.Model.RefreshAsync();
        var commands = new PresentationCommands(fixture.Model);
        var window = new SettingsWindow(fixture.Model, fixture.AppVersion, commands);
        window.Show();
        try
        {
            window.NavigateTo(SettingsPage.Statistics);
            await SettleAsync();
            Assert.Equal(1800L.ToString("N0", fixture.Model.Strings.Culture),
                Find<TextBlock>(window, "AutoSwitchCountValue").Text);
            Assert.Equal("2", Find<TextBlock>(window, "AutoSwitchCountHours").Text);
            Assert.Equal("0", Find<TextBlock>(window, "TypoFixCountValue").Text);
            Assert.Equal("0", Find<TextBlock>(window, "TypoFixCountHours").Text);
            Assert.Contains(fixture.Model.Strings.Get("UnknownValue"), Find<TextBlock>(window, "FirstLaunchState").Text);
            Assert.Equal(1800L.ToString("N0", fixture.Model.Strings.Culture),
                Find<TextBlock>(window, "TotalEventsValue").Text);
            Assert.Equal("2", Find<TextBlock>(window, "TotalHoursValue").Text);
            window.NavigateTo(SettingsPage.Updates);
            await SettleAsync();
            Assert.Contains(fixture.AppVersion.ToString(), Find<TextBlock>(window, "UpdateVersion").Text);
            Assert.Contains(fixture.Model.Strings.Get("UnknownValue"), Find<TextBlock>(window, "UpdateLastCheck").Text);
            Assert.False(Find<Button>(window, "CheckUpdates").IsVisible);
            fixture.LiveSettings.UpdatesLastCheckAt = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
            await commands.RunAsync(fixture.Model.RefreshAsync);
            Assert.Contains(fixture.LiveSettings.UpdatesLastCheckAt.Value.ToLocalTime().ToString("g", fixture.Model.Strings.Culture),
                Find<TextBlock>(window, "UpdateLastCheck").Text);
            fixture.RunningUpdateVersion = "1.2.3";
            fixture.UpdateStatus = UpdateStatus.Checking;
            await commands.RunAsync(fixture.Model.RefreshAsync);
            Assert.Contains("1.2.3", Find<TextBlock>(window, "UpdateVersion").Text);
            Assert.True(Find<ProgressBar>(window, "UpdateProgress").IsVisible);
            Assert.False(Find<Button>(window, "CheckUpdates").IsVisible);
            fixture.UpdateStatus = UpdateStatus.Failed;
            fixture.LiveSettings.UpdatesLastFailureAt = fixture.LiveSettings.UpdatesLastCheckAt.Value.AddDays(1);
            fixture.CanCheckForUpdates = true;
            await commands.RunAsync(fixture.Model.RefreshAsync);
            Assert.False(Find<ProgressBar>(window, "UpdateProgress").IsVisible);
            Assert.True(Find<Button>(window, "CheckUpdates").IsVisible);
            Assert.Contains(fixture.Model.Strings.Get("UpdateFailed"), Find<SelectableTextBlock>(window, "UpdateState").Text);
            Assert.Contains(fixture.LiveSettings.UpdatesLastCheckAt.Value.ToLocalTime().ToString("g", fixture.Model.Strings.Culture),
                Find<TextBlock>(window, "UpdateLastCheck").Text);
            await CaptureAsync(window, directory, $"{culture}-{theme}-updates-last-success");
            var automaticCheck = fixture.LiveSettings.UpdatesLastCheckAt.Value.AddDays(2);
            fixture.UpdateStatus = UpdateStatus.NoNewerRelease;
            Assert.True(Find<ToggleSwitch>(window, "UpdatesAutoCheck").IsChecked);
            int updateCalls = fixture.UpdateCalls;
            await fixture.UpdateSettingsAsync(settings =>
            {
                settings.UpdatesLastCheckAt = automaticCheck;
                settings.UpdatesLastFailureAt = null;
            });
            await SettleAsync();
            Assert.Equal(SettingsPage.Updates, window.CurrentPage);
            Assert.Equal(updateCalls, fixture.UpdateCalls);
            Assert.Contains(automaticCheck.ToLocalTime().ToString("g", fixture.Model.Strings.Culture),
                Find<TextBlock>(window, "UpdateLastCheck").Text);
            Assert.Contains(fixture.Model.Strings.Get("UpdateNoNewerRelease"), Find<SelectableTextBlock>(window, "UpdateState").Text);
            await CaptureAsync(window, directory, $"{culture}-{theme}-updates-automatic-success");
            window.NavigateTo(SettingsPage.Sounds);
            await SettleAsync();
            Assert.Equal(0, fixture.SoundPreviewCount);
            var description = Find<TextBlock>(window, "SoundDescription");
            Assert.False(description.IsEffectivelyVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "PreviewSound" or "ApplyLegacySound");
            Assert.Equal(fixture.Model.SoundStatus, Find<TextBlock>(window, "SoundState").Text);
            Assert.True(Find<TextBlock>(window, "SoundState").IsVisible);
            var soundPicker = Find<ComboBox>(window, "LayoutSoundName");
            Assert.True(soundPicker.IsEnabled);
            Assert.Contains(fixture.Model.SoundStatus, AutomationProperties.GetHelpText(soundPicker));
            soundPicker.SelectedIndex = 1;
            await commands.WaitForIdleAsync();
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(0, fixture.SoundPreviewCount);
            fixture.CanPreviewSound = true;
            await commands.RunAsync(fixture.Model.RefreshAsync);
            Assert.False(Find<TextBlock>(window, "SoundState").IsVisible);
            Assert.DoesNotContain(fixture.Model.SoundStatus, AutomationProperties.GetHelpText(soundPicker));
            Assert.Equal(0, fixture.SoundPreviewCount);
            soundPicker.SelectedIndex = 0;
            await commands.WaitForIdleAsync();
            Assert.Equal("Pop", fixture.Store.Load().LayoutSoundName);
            Assert.Equal("Pop", fixture.PreviewedSound);
            Assert.Equal(1, fixture.SoundPreviewCount);
            int mutations = fixture.MutationCount;
            int saves = fixture.SaveCount;
            soundPicker.SelectedIndex = 0;
            await commands.RunAsync(fixture.Model.RefreshAsync);
            await commands.WaitForIdleAsync();
            Assert.Equal(mutations, fixture.MutationCount);
            Assert.Equal(saves, fixture.SaveCount);
            Assert.Equal(1, fixture.SoundPreviewCount);
            fixture.RejectMutation = true;
            soundPicker.SelectedIndex = 1;
            await commands.WaitForIdleAsync();
            Assert.Equal(0, soundPicker.SelectedIndex);
            Assert.Equal(1, fixture.SoundPreviewCount);
            Assert.Equal(fixture.Model.Strings.Get("OperationFailed"), fixture.Model.Message);
            fixture.RejectMutation = false;
            fixture.RejectSave = true;
            soundPicker.SelectedIndex = 1;
            await commands.WaitForIdleAsync();
            Assert.Equal(1, fixture.SoundPreviewCount);
            Assert.Equal(fixture.Model.Strings.Get("SaveFailed"), fixture.Model.Message);
            await SettleAsync();
            AssertNotification(window, fixture.Model.Strings.Get("SaveFailed"), NotificationType.Error);
            fixture.RejectSave = false;
            Assert.True(await commands.RunAsync(fixture.Model.SaveAsync));
            Assert.Equal(mutations + 1, fixture.MutationCount);
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(1, fixture.SoundPreviewCount);
            soundPicker.SelectedIndex = 2;
            await commands.WaitForIdleAsync();
            Assert.Equal("None", fixture.Store.Load().LayoutSoundName);
            Assert.Equal("None", fixture.PreviewedSound);
            Assert.Equal(2, fixture.SoundPreviewCount);
            soundPicker.SelectedIndex = 1;
            await commands.WaitForIdleAsync();
            Assert.Equal("Glass", fixture.PreviewedSound);
            Assert.Equal(3, fixture.SoundPreviewCount);
            await fixture.UpdateSettingsAsync(settings => settings.LayoutSoundName = "Pop");
            await SettleAsync();
            Assert.Equal(0, soundPicker.SelectedIndex);
            Assert.Equal(3, fixture.SoundPreviewCount);
            await CaptureAsync(window, directory, $"{culture}-{theme}-sound-choices");
            fixture.PendingSoundPreview = new(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.PendingSoundPreview.SetResult(false);
            soundPicker.SelectedIndex = 1;
            await commands.WaitForIdleAsync();
            fixture.PendingSoundPreview = null;
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.False(fixture.Model.HasUnsavedChanges);
            Assert.Equal(4, fixture.SoundPreviewCount);
            window.NavigateTo(SettingsPage.Interface);
            await SettleAsync();
            var choice = Find<ComboBox>(window, "ThemeChoice");
            foreach (var (selector, key) in new[]
            {
                (choice, "Theme"),
                (Find<ComboBox>(window, "InterfaceLanguageChoice"), "InterfaceLanguage")
            })
            {
                var row = selector.GetVisualAncestors().OfType<SettingRow>().First();
                Assert.DoesNotContain(row.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Classes.Contains("settingDescription"));
                var peer = ControlAutomationPeer.CreatePeerForElement(selector);
                Assert.Equal(fixture.Model.Strings.Get(key), peer.GetName());
                Assert.Equal(fixture.Model.Strings.Get(key), peer.GetLabeledBy()!.GetName());
                Assert.True(string.IsNullOrEmpty(peer.GetHelpText()));
            }
            choice.SelectedIndex = 0;
            await commands.WaitForIdleAsync();
            Assert.Equal(ThemePreference.System, fixture.Store.Load().ThemePreference);
            Assert.Equal(ThemeVariant.Default, window.RequestedThemeVariant);
            await SettleAsync();
            var themePeer = ControlAutomationPeer.CreatePeerForElement(choice);
            Assert.Equal(fixture.Model.Strings.Get("Theme"), themePeer.GetName());
            Assert.Equal(fixture.Model.Strings.Get("ThemeSystem"),
                Assert.Single(Assert.IsAssignableFrom<ISelectionProvider>(themePeer).GetSelection()).GetName());
            Assert.Equal(fixture.Model.Strings.Get("ThemeSystem"), Assert.IsAssignableFrom<IValueProvider>(themePeer).Value);
            await CaptureAsync(window, directory, $"{culture}-{theme}-theme-system-preview");
            choice.IsDropDownOpen = true;
            await SettleAsync();
            for (int index = 0; index < 3; index++)
            {
                var item = Assert.IsType<ComboBoxItem>(choice.ContainerFromIndex(index));
                Assert.Equal(fixture.Model.Strings.Get($"Theme{(ThemePreference)index}"),
                    ControlAutomationPeer.CreatePeerForElement(item).GetName());
                var previews = item.GetVisualDescendants().OfType<Border>()
                    .Where(border => border.Name is "LightThemePreview" or "DarkThemePreview" && border.IsEffectivelyVisible)
                    .ToArray();
                Assert.Equal(index == 0 ? 2 : 1, previews.Length);
            }
            choice.IsDropDownOpen = false;
            choice.SelectedIndex = theme == ThemePreference.Dark ? 2 : 1;
            await commands.WaitForIdleAsync();
            Assert.Equal(theme, fixture.Store.Load().ThemePreference);
            window.NavigateTo(SettingsPage.About);
            await SettleAsync();
            Assert.NotNull(Find<Image>(window, "AboutLogo").Source);
            Assert.Equal("https://github.com/skodapilot/Laywerty#readme",
                Find<HyperlinkButton>(window, "AboutHelp").NavigateUri?.AbsoluteUri);
            Console.WriteLine($"PASS {culture}-{theme}: secondary pages, previews, statistics and update metadata");
        }
        finally { window.Close(); }
    }

    private static async Task VerifyLongListsAsync(string culture, ThemePreference theme, string directory)
    {
        string[] words = Enumerable.Range(0, 120).Select(index => $"sample{index:D3}").ToArray();
        using var fixture = new SettingsFixture(new SwitcherSettings
        {
            ThemePreference = theme,
            ActiveLayoutIds = ["us", "ru"],
            WordExceptions = words.ToHashSet(),
            GameModeDeniedApps = words.Select(word => $"{word}.exe").ToImmutableHashSet(),
            AutoLearned = words.ToDictionary(word => word, _ => "пример"),
            Statistics = new Statistics { AutoSwitchCount = long.MaxValue, TypoFixCount = long.MaxValue }
        }, culture);
        fixture.SeedLongLearning();
        await fixture.Model.RefreshAsync();
        var commands = new PresentationCommands(fixture.Model);
        var settings = new SettingsWindow(fixture.Model, fixture.AppVersion, commands, () => Task.CompletedTask);
        settings.Show();
        try
        {
            settings.NavigateTo(SettingsPage.Statistics);
            foreach (var (width, height) in new[] { (1000, 700), (800, 600), (640, 480) })
            {
                settings.Width = width;
                settings.Height = height;
                await SettleAsync();
                await VerifyLargeTextAsync(settings, async factor =>
                {
                    var value = Find<TextBlock>(settings, "AutoSwitchCountValue");
                    value.BringIntoView();
                    await SettleAsync();
                    VerifyReachable(value);
                    Assert.Equal(long.MaxValue.ToString("N0", fixture.Model.Strings.Culture), value.Text);
                    var total = Find<TextBlock>(settings, "TotalEventsValue");
                    total.BringIntoView();
                    await SettleAsync();
                    VerifyReachable(total);
                    Assert.Equal((2m * long.MaxValue).ToString("N0", fixture.Model.Strings.Culture), total.Text);
                    var hours = Find<TextBlock>(settings, "AutoSwitchCountHours");
                    hours.BringIntoView();
                    await SettleAsync();
                    VerifyReachable(hours);
                    Assert.Equal((long.MaxValue / 900).ToString("N0", fixture.Model.Strings.Culture), hours.Text);
                    if (factor == 2.0)
                        await CaptureAsync(settings, directory, $"{culture}-{theme}-{width}x{height}-long-statistics");
                });
            }
            foreach (var (parent, link, listName, remove) in new[]
            {
                (SettingsPage.Exceptions, "ShowGameDenials", "GameDenialsList", "RestoreGameRecognition"),
                (SettingsPage.Exceptions, "ShowWordExceptions", "WordExceptionsList", "RemoveWordException"),
                (SettingsPage.Exceptions, "ShowLearnedExceptions", "LearnedExceptionsList", "RemoveLearnedException"),
                (SettingsPage.Learning, "ShowPersonalWords", "DictionaryEntriesList", "DeleteWord")
            })
            {
                settings.NavigateTo(parent);
                await SettleAsync();
                Click(settings, link);
                await SettleAsync();
                var list = Find<ListBox>(settings, listName);
                Assert.Equal(listName == "DictionaryEntriesList" ? 27 : 120, list.Items.Count);
                int lastIndex = list.Items.Count - 1;
                list.SelectedIndex = lastIndex;
                foreach (var (width, height) in new[] { (640, 480), (1000, 700), (800, 600), (640, 480) })
                {
                    settings.Width = width;
                    settings.Height = height;
                    await SettleAsync();
                    Assert.Equal(lastIndex, list.SelectedIndex);
                    if (listName == "DictionaryEntriesList" && width == 640 && height == 480)
                    {
                        var action = Find<Button>(settings, remove);
                        var viewport = Find<ScrollViewer>(settings, "ListPageScroll");
                        viewport.Offset = default;
                        await SettleAsync();
                        var bottom = action.TranslatePoint(new Point(0, action.Bounds.Height), viewport);
                        Assert.NotNull(bottom);
                        Assert.InRange(bottom.Value.Y, 0, viewport.Bounds.Height);
                    }
                    await VerifyLastListEntryAsync(settings, list, lastIndex, remove, fixture);
                }
                await CaptureAsync(settings, directory, $"{culture}-{theme}-long-{listName}");
                await VerifyLargeTextAsync(settings, async factor =>
                {
                    await VerifyLastListEntryAsync(settings, list, lastIndex, remove, fixture);
                    if (factor == 2.0)
                        await CaptureAsync(settings, directory, $"{culture}-{theme}-long-large-{listName}");
                });
                if (listName == "DictionaryEntriesList")
                {
                    foreach (int index in new[] { 0, lastIndex, 0, lastIndex })
                    {
                        list.ScrollIntoView(index);
                        await SettleAsync();
                        VerifyDictionaryItemName(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index)),
                            Assert.IsType<DictionaryWordRow>(list.Items[index]), fixture);
                        Assert.Equal(lastIndex, list.SelectedIndex);
                    }
                }
                Click(settings, "ParentBreadcrumb");
                await SettleAsync();
            }
            Assert.Equal(0, fixture.MutationCount);
            Console.WriteLine($"PASS {culture}-{theme}: long lists, last-item focus, resize and actions");
        }
        finally
        {
            settings.Close();
        }
    }

    private static async Task VerifyLastListEntryAsync(SettingsWindow settings, ListBox list, int index, string remove, SettingsFixture fixture)
    {
        Assert.Equal(index, list.SelectedIndex);
        list.ScrollIntoView(index);
        await SettleAsync();
        var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
        item.BringIntoView();
        await SettleAsync();
        Assert.True(item.Focus(NavigationMethod.Tab));
        await SettleAsync();
        if (list.Items[index] is DictionaryWordRow row)
            VerifyDictionaryItemName(item, row, fixture);
        VerifyReachable(item);
        VerifyFocusOutline(settings, item);
        var removeButton = Find<Button>(settings, remove);
        Assert.True(removeButton.IsEnabled);
        removeButton.BringIntoView();
        await SettleAsync();
        Assert.True(removeButton.Focus(NavigationMethod.Tab));
        await SettleAsync();
        VerifyReachable(removeButton);
        VerifyFocusOutline(settings, removeButton);
        Assert.Equal(index, list.SelectedIndex);
    }

    private static void VerifyTextLayout(TextBlock text, SettingsPage page)
    {
        var width = Math.Max(0, text.Bounds.Width - text.Padding.Left - text.Padding.Right);
        var height = Math.Max(0, text.Bounds.Height - text.Padding.Top - text.Padding.Bottom);
        using var layout = new TextLayout(text.Text!, new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
            text.FontSize, text.Foreground, textAlignment: text.TextAlignment, textWrapping: text.TextWrapping,
            maxWidth: width, maxHeight: double.PositiveInfinity);
        Assert.True(height + 1 >= layout.Height && width + 1 >= layout.Width,
            $"Clipped text on {page}: {text.Text} (allocated {width}x{height}, required {layout.Width}x{layout.Height})");
    }

    private static async Task CapturePagesAsync(SettingsWindow settings, string directory, string prefix)
    {
        foreach (var page in Enum.GetValues<SettingsPage>())
        {
            settings.NavigateTo(page);
            await CaptureAsync(settings, directory, $"{prefix}-{page}");
            AssertHeadingAlignment(settings, "PageHeading");
            foreach (var selector in settings.GetVisualDescendants().OfType<ComboBox>()
                .Where(control => control.Classes.Contains("settingControl") && control.IsEffectivelyVisible))
            foreach (var text in selector.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)))
                Assert.True(text.Bounds.Height + 1 >= text.TextLayout.Height);
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "ExportBackup" or "ImportBackup");
            if (page == SettingsPage.About)
            {
                Assert.NotNull(Find<Image>(settings, "AboutLogo").Source);
                Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "AboutExternalState");
            }
            VerifySettingsBackdrop(settings);
        }
        settings.Width = settings.MinWidth;
        settings.Height = settings.MinHeight;
        settings.NavigateTo(SettingsPage.General);
        await CaptureAsync(settings, directory, $"{prefix}-compact-overview");
        var splitShift = Find<ToggleSwitch>(settings, "SplitShift");
        var splitShiftCard = splitShift.GetVisualAncestors().OfType<Border>()
            .First(border => border.Classes.Contains("group"));
        var overviewScroll = splitShiftCard.GetVisualAncestors().OfType<ScrollViewer>().First();
        splitShiftCard.BringIntoView();
        await SettleAsync();
        var splitShiftPosition = splitShiftCard.TranslatePoint(default, overviewScroll)!.Value;
        Assert.True(splitShiftPosition.Y >= 0 &&
            splitShiftPosition.Y + splitShiftCard.Bounds.Height <= overviewScroll.Bounds.Height);
        await CaptureAsync(settings, directory, $"{prefix}-compact-overview-hotkeys");
        overviewScroll.Offset = default;
        settings.NavigateTo(SettingsPage.Corrections);
        await CaptureAsync(settings, directory, $"{prefix}-compact");
        VerifySettingsBackdrop(settings);
        var navigation = Find<ListBox>(settings, "Navigation");
        var firstItem = navigation.GetVisualDescendants().OfType<ListBoxItem>()
            .Single(item => Equals(item.Tag, SettingsPage.General));
        Assert.True(firstItem.TranslatePoint(default, navigation)!.Value.Y >= 0,
            "The first navigation item must remain fully visible when the sidebar fits.");
        foreach (var (parent, button, listName) in new[]
        {
            (SettingsPage.Exceptions, "ShowGameDenials", "GameDenialsList"),
            (SettingsPage.Exceptions, "ShowWordExceptions", "WordExceptionsList"),
            (SettingsPage.Exceptions, "ShowLearnedExceptions", "LearnedExceptionsList"),
            (SettingsPage.Learning, "ShowPersonalWords", "DictionaryEntriesList")
        })
        {
            settings.NavigateTo(parent);
            await SettleAsync();
            Click(settings, button);
            await CaptureAsync(settings, directory, $"{prefix}-compact-{listName}");
            AssertHeadingAlignment(settings, "ParentHeading");
            var heading = Find<TextBlock>(settings, "PageHeading");
            Assert.True(heading.Bounds.Height + 1 >= heading.TextLayout.Height);
            var list = Find<ListBox>(settings, listName);
            if (list.IsVisible)
                Assert.True(list.Bounds.Height > 0);
            Click(settings, "ParentBreadcrumb");
            await SettleAsync();
        }
        settings.Width = 790;
        settings.Height = 700;
        await SettleAsync();
        VerifySettingsBackdrop(settings);
    }

    private static void AssertHeadingAlignment(SettingsWindow settings, string headingName)
    {
        var heading = Find<TextBlock>(settings, headingName);
        var card = Find<ContentControl>(settings, "PageContent").GetVisualDescendants().OfType<Control>()
            .First(control => control.IsEffectivelyVisible &&
                (control.Classes.Contains("group") || control.Classes.Contains("settingLink")));
        Assert.Equal(card.TranslatePoint(default, settings)!.Value.X,
            heading.TranslatePoint(default, settings)!.Value.X, precision: 1);
    }

    private static void VerifySettingsBackdrop(SettingsWindow settings)
    {
        var backdrop = Find<Image>(settings, "SettingsBackdrop");
        Assert.NotNull(backdrop.Source);
        Assert.Equal(settings.CurrentPage == SettingsPage.General, backdrop.IsEffectivelyVisible);
        if (!backdrop.IsEffectivelyVisible)
            return;
        Assert.False(backdrop.IsHitTestVisible);
        Assert.InRange(backdrop.Opacity, 0.01, settings.ActualThemeVariant == ThemeVariant.Dark ? 0.15 : 0.25);
        var bottomRight = backdrop.TranslatePoint(new Point(backdrop.Bounds.Width, backdrop.Bounds.Height), settings)!.Value;
        Assert.InRange(settings.ClientSize.Width - bottomRight.X, 0, 24);
        var content = Find<ContentControl>(settings, "PageContent");
        Assert.InRange(Math.Abs(content.TranslatePoint(new Point(0, content.Bounds.Height), settings)!.Value.Y - bottomRight.Y), 0, 1);
    }

    private static async Task VerifyCorrectionsWithoutSnapshotAsync(string culture, ThemePreference theme, string directory)
    {
        using var fixture = new SettingsFixture(new SwitcherSettings
        {
            ThemePreference = theme,
            IsAutoSwitchEnabled = false
        }, culture);
        var commands = new PresentationCommands(fixture.Model);
        var window = new SettingsWindow(fixture.Model, fixture.AppVersion, commands);
        window.RequestedThemeVariant = theme == ThemePreference.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        try
        {
            window.Show();
            window.NavigateTo(SettingsPage.Corrections);
            await SettleAsync();
            Assert.Null(fixture.Model.Settings);
            Assert.False(fixture.Model.IsAutoSwitchEnabled);
            foreach (var (toggleName, warningName, warningKey) in new[]
            {
                ("InstantCorrection", "InstantCorrectionAvailability", "InstantCorrectionRequiresAutoSwitch"),
                ("TypoCorrection", "EnglishTypoCorrectionAvailability", "TypoCorrectionUnavailableEnglish"),
                ("TypoCorrection", "RussianTypoCorrectionAvailability", "TypoCorrectionUnavailableRussian"),
                ("TechnicalVocabulary", "TechnicalVocabularyAvailability", "TechnicalVocabularyUnavailable")
            })
            {
                var toggle = Find<ToggleSwitch>(window, toggleName);
                Assert.False(toggle.IsEnabled);
                Assert.False(Find<TextBlock>(window, warningName).IsEffectivelyVisible);
                Assert.DoesNotContain(fixture.Model.Strings.Get(warningKey),
                    ControlAutomationPeer.CreatePeerForElement(toggle).GetHelpText());
            }
            foreach (string name in new[] { "NumericCorrection", "ShortWordCorrection", "StructuredCorrection" })
                Assert.False(Find<ToggleSwitch>(window, name).IsEnabled);
            await commands.WaitForIdleAsync();
            Assert.Equal(0, fixture.SnapshotReads);
            Assert.Equal(0, fixture.MutationAttemptCount);
            Assert.Equal(0, fixture.MutationCount);
            Assert.Equal(0, fixture.SaveCount);
            await CaptureAsync(window, directory, $"{culture}-{theme}-corrections-without-snapshot");
            Console.WriteLine($"PASS {culture}-{theme}: corrections without snapshot");
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task VerifyCorrectionAvailabilityAsync(SettingsWindow settings, SettingsFixture fixture,
        PresentationCommands commands, string directory, string prefix)
    {
        var strings = fixture.Model.Strings;
        settings.NavigateTo(SettingsPage.Corrections);
        await SettleAsync();
        await ResetPageScrollAsync(settings);
        await CaptureAsync(settings, directory, $"{prefix}-corrections-initial");
        var typo = Find<ToggleSwitch>(settings, "TypoCorrection");
        var technical = Find<ToggleSwitch>(settings, "TechnicalVocabulary");
        var instant = Find<ToggleSwitch>(settings, "InstantCorrection");
        bool previousTechnical = technical.IsChecked == true;
        bool previousInstant = instant.IsChecked == true;
        bool previousAutoSwitch = fixture.IsAutoSwitchEnabled;
        Assert.Null(typo.OnContent);
        Assert.Null(typo.OffContent);
        Assert.False(typo.IsChecked);
        SetCheck(settings, "TypoCorrection", true);
        await commands.WaitForIdleAsync();
        SetCheck(settings, "TechnicalVocabulary", true);
        await commands.WaitForIdleAsync();
        SetCheck(settings, "InstantCorrection", true);
        await commands.WaitForIdleAsync();
        var builtInCorrections = new (string Name, Func<SwitcherSettings, bool> Read)[]
        {
            ("NumericCorrection", s => s.IsNumericCorrectionEnabled),
            ("ShortWordCorrection", s => s.IsShortWordCorrectionEnabled),
            ("StructuredCorrection", s => s.IsStructuredCorrectionEnabled)
        };
        foreach (var (name, read) in builtInCorrections)
        {
            var toggle = Find<ToggleSwitch>(settings, name);
            Assert.Equal(strings.Get(name), ControlAutomationPeer.CreatePeerForElement(toggle).GetName());
            Assert.True(toggle.IsChecked);
            SetCheck(settings, name, false);
            await commands.WaitForIdleAsync();
            Assert.False(read(fixture.Store.Load()));
            Assert.All(builtInCorrections.Where(other => other.Name != name),
                other => Assert.True(other.Read(fixture.LiveSettings)));
            SetCheck(settings, name, true);
            await commands.WaitForIdleAsync();
            Assert.True(read(fixture.Store.Load()));
        }
        int mutations = fixture.MutationCount;

        foreach (bool english in new[] { false, true })
        foreach (bool russian in new[] { false, true })
        foreach (bool terms in new[] { false, true })
        {
            fixture.IsEnglishTypoCorrectionAvailable = english;
            fixture.IsRussianTypoCorrectionAvailable = russian;
            fixture.IsTechnicalVocabularyAvailable = terms;
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            VerifyWarning(typo, "TypoCorrectionUnavailableEnglish", !english);
            VerifyWarning(typo, "TypoCorrectionUnavailableRussian", !russian);
            VerifyWarning(technical, "TechnicalVocabularyUnavailable", !terms);
            Assert.True(typo.IsChecked);
            Assert.True(technical.IsChecked);
            Assert.True(typo.IsEnabled);
            Assert.True(technical.IsEnabled);
            Assert.True(fixture.LiveSettings.IsTypoCorrectionEnabled);
            Assert.True(fixture.LiveSettings.UseTechnicalVocabulary);
            Assert.Equal(mutations, fixture.MutationCount);
            await CaptureAsync(settings, directory, $"{prefix}-corrections-{english}-{russian}-{terms}");
        }

        foreach (bool autoSwitch in new[] { false, true })
        {
            fixture.LiveSettings.IsAutoSwitchEnabled = autoSwitch;
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            VerifyWarning(instant, "InstantCorrectionRequiresAutoSwitch", !autoSwitch);
            Assert.True(instant.IsChecked);
            Assert.True(instant.IsEnabled);
            Assert.True(fixture.LiveSettings.IsInstantCorrectionEnabled);
            Assert.Equal(mutations, fixture.MutationCount);
        }
        Assert.Equal(3, settings.GetVisualDescendants().OfType<TextBlock>()
            .Count(text => text.IsEffectivelyVisible && text.Classes.Contains("sectionTitle")));
        Assert.True(fixture.Store.Load().IsTypoCorrectionEnabled);
        Assert.True(fixture.Store.Load().UseTechnicalVocabulary);
        Assert.True(fixture.Store.Load().IsInstantCorrectionEnabled);

        fixture.IsEnglishTypoCorrectionAvailable = false;
        fixture.IsRussianTypoCorrectionAvailable = false;
        fixture.IsTechnicalVocabularyAvailable = false;
        fixture.LiveSettings.IsAutoSwitchEnabled = false;
        await fixture.Model.RefreshAsync();
        await SettleAsync();
        settings.Width = 640;
        settings.Height = 480;
        await SettleAsync();
        await VerifyLargeTextAsync(settings, async factor =>
        {
            foreach (var warning in settings.GetVisualDescendants().OfType<TextBlock>()
                         .Where(text => text.IsEffectivelyVisible && text.Classes.Contains("statusWarning")))
            {
                warning.BringIntoView();
                await SettleAsync();
                VerifyReachable(warning);
                await CaptureAsync(settings, directory, $"{prefix}-corrections-{warning.Tag}-{factor}");
            }
        });
        settings.Width = 800;
        settings.Height = 600;
        fixture.LiveSettings.IsAutoSwitchEnabled = previousAutoSwitch;
        await fixture.Model.RefreshAsync();
        await SettleAsync();
        SetCheck(settings, "TypoCorrection", false);
        await commands.WaitForIdleAsync();
        SetCheck(settings, "TechnicalVocabulary", previousTechnical);
        await commands.WaitForIdleAsync();
        SetCheck(settings, "InstantCorrection", previousInstant);
        await commands.WaitForIdleAsync();
        Assert.False(fixture.LiveSettings.IsTypoCorrectionEnabled);
        Assert.Equal(previousTechnical, fixture.LiveSettings.UseTechnicalVocabulary);
        Assert.Equal(previousInstant, fixture.LiveSettings.IsInstantCorrectionEnabled);
        Assert.False(fixture.Store.Load().IsTypoCorrectionEnabled);
        Assert.Equal(previousTechnical, fixture.Store.Load().UseTechnicalVocabulary);
        Assert.Equal(previousInstant, fixture.Store.Load().IsInstantCorrectionEnabled);
        mutations = fixture.MutationCount;
        foreach (bool available in new[] { true, false })
        {
            fixture.IsEnglishTypoCorrectionAvailable = available;
            fixture.IsRussianTypoCorrectionAvailable = available;
            fixture.IsTechnicalVocabularyAvailable = available;
            await fixture.Model.RefreshAsync();
            await SettleAsync();
            VerifyWarning(typo, "TypoCorrectionUnavailableEnglish", !available);
            VerifyWarning(typo, "TypoCorrectionUnavailableRussian", !available);
            VerifyWarning(technical, "TechnicalVocabularyUnavailable", !available);
            Assert.False(typo.IsChecked);
            Assert.Equal(previousTechnical, technical.IsChecked);
            Assert.Equal(mutations, fixture.MutationCount);
        }
        settings.NavigateTo(SettingsPage.Learning);
        await SettleAsync();
        var localStorage = Assert.Single(settings.GetVisualDescendants().OfType<TextBlock>(),
            text => Equals(text.Tag, "LearningLocalStorage"));
        Assert.True(localStorage.IsEffectivelyVisible);
        Assert.Equal(strings.Get("LearningLocalStorage"), localStorage.Text);
        var learning = ControlAutomationPeer.CreatePeerForElement(Find<ToggleSwitch>(settings, "Learning"));
        Assert.Contains(localStorage.Text!, learning.GetHelpText());
        await CaptureAsync(settings, directory, $"{prefix}-learning-local-data");
        settings.NavigateTo(SettingsPage.Corrections);
        await SettleAsync();

        Assert.Equal(mutations, fixture.MutationCount);
        Console.WriteLine($"PASS {prefix}: correction availability and saved preferences");

        void VerifyWarning(ToggleSwitch toggle, string key, bool visible)
        {
            var card = toggle.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("settingCard"));
            var warning = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(),
                text => Equals(text.Tag, key));
            Assert.Equal(strings.Get(key), warning.Text);
            Assert.Contains("statusWarning", warning.Classes);
            Assert.Equal(visible, warning.IsEffectivelyVisible);
            var peer = ControlAutomationPeer.CreatePeerForElement(toggle);
            Assert.Equal(strings.Get(toggle.Name!), peer.GetName());
            Assert.Equal(strings.Get(toggle.Name!), peer.GetLabeledBy()!.GetName());
            string help = peer.GetHelpText();
            if (visible)
            {
                Assert.Equal(warning.Text, ControlAutomationPeer.CreatePeerForElement(warning).GetName());
                Assert.Contains(warning.Text!, help);
                Assert.True(Contrast(warning.Foreground!, card.Background!) >= 4.5);
            }
            else
                Assert.DoesNotContain(warning.Text!, help);
        }
    }

    private static async Task VerifyLearningAsync(SettingsWindow settings, SettingsFixture fixture, PresentationCommands commands,
        string directory, string prefix)
    {
        settings.NavigateTo(SettingsPage.Learning);
        await SettleAsync();
        Click(settings, "ShowPersonalWords");
        var desktop = Assert.IsAssignableFrom<IClassicDesktopStyleApplicationLifetime>(Application.Current!.ApplicationLifetime);
        await SettleAsync();
        Assert.Empty(OwnedWindows(settings));
        Assert.DoesNotContain(desktop.Windows, window => window.Name == "DictionaryDialog");
        Assert.Equal(SettingsPage.Learning, settings.CurrentPage);
        Assert.Equal(SettingsPage.Learning, Assert.IsType<ListBoxItem>(Find<ListBox>(settings, "Navigation").SelectedItem).Tag);
        Assert.Equal($"‹ {fixture.Model.Strings.Get("LearningTitle")}", Find<TextBlock>(settings, "ParentHeading").Text);
        Assert.Equal(fixture.Model.Strings.Get("PersonalWords"), Find<TextBlock>(settings, "PageHeading").Text);
        var list = Find<ListBox>(settings, "DictionaryEntriesList");
        PressNavigationMouse(settings, list, PointerUpdateKind.XButton1Pressed);
        await SettleAsync();
        Assert.Equal(fixture.Model.Strings.Get("LearningTitle"), Find<TextBlock>(settings, "PageHeading").Text);
        PressNavigationMouse(settings, Find<Button>(settings, "ShowPersonalWords"), PointerUpdateKind.XButton2Pressed);
        await SettleAsync();
        Assert.Equal(fixture.Model.Strings.Get("PersonalWords"), Find<TextBlock>(settings, "PageHeading").Text);
        Assert.True(list.IsEffectivelyVisible);
        Assert.Equal(3, list.Items.Count);
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<ListBox>(),
            control => control.Name == "LearnedWordsList" || control.Name == "PersonalWordsList");
        var strings = fixture.Model.Strings;
        string manual = strings.Get("VocabularyManualSource");
        string automatic = strings.Get("VocabularyAutomaticSource");
        for (int index = 0; index < list.Items.Count; index++)
        {
            var row = Assert.IsType<DictionaryWordRow>(list.Items[index]);
            list.ScrollIntoView(index);
            await SettleAsync();
            var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
            VerifyDictionaryItemName(item, row, fixture);
            var words = item.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
            Assert.Contains(row.Word, words);
            Assert.Contains(strings.Get("LanguageEnglish"), words);
            Assert.Contains($"{manual}: {row.ManualCount}", words);
            Assert.Contains($"{automatic}: {row.AutomaticCount}", words);
        }
        await CaptureAsync(settings, directory, $"{prefix}-personal-dictionary");
        list.SelectedIndex = 1;
        fixture.RejectSave = true;
        Click(settings, "DeleteWord");
        var deleteDialog = await VerifyWarningAsync(settings, fixture, "DeleteWordConfirmation", "DeleteWordAction");
        Click(deleteDialog, "Confirm");
        await SettleAsync();
        await commands.WaitForIdleAsync();
        await SettleAsync();
        Assert.Equal(2, list.Items.Count);
        Assert.True(fixture.Model.HasUnsavedChanges);
        AssertNotification(settings, fixture.Model.Strings.Get("SaveFailed"), NotificationType.Error);
        fixture.RejectSave = false;
        Assert.True(await commands.RunAsync(fixture.Model.SaveAsync));
        Assert.False(fixture.Model.HasUnsavedChanges);
        Assert.DoesNotContain(fixture.LoadManual().GetSnapshot().Entries, entry => entry.Word == "hello");
        Assert.DoesNotContain(fixture.LoadPersonal().GetLocalWords(), entry => entry.Word == "hello");
        Click(settings, "ClearWords");
        var clearDialog = await VerifyWarningAsync(settings, fixture, "DeleteWordsConfirmation", "DeleteWordsAction", 2);
        await CaptureAsync(clearDialog, directory, $"{prefix}-delete-confirmation");
        Find<Button>(clearDialog, "CancelConfirmation").RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left, KeyModifiers = KeyModifiers.Alt
        });
        Assert.True(Find<Button>(settings, "ParentBreadcrumb").IsVisible);
        Click(clearDialog, "CancelConfirmation");
        await SettleAsync();
        PressHistoryKey(settings, Key.Left);
        await SettleAsync();
        Assert.Empty(OwnedWindows(settings));
        Assert.False(Find<Button>(settings, "ParentBreadcrumb").IsVisible);
        PressHistoryKey(settings, Key.Right);
        await SettleAsync();
        Assert.Equal(2, list.Items.Count);
        Click(settings, "ClearWords");
        await SettleAsync();
        Click(ConfirmationDialog(settings), "Confirm");
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.Empty(fixture.LoadManual().GetSnapshot().Entries);
        Assert.Equal(0, fixture.LoadPersonal().Count);
        Assert.True(Find<TextBlock>(settings, "DictionaryEntriesEmpty").IsVisible);
        Assert.False(Find<ListBox>(settings, "DictionaryEntriesList").IsVisible);
        Click(settings, "ParentBreadcrumb");
        await SettleAsync();
        Click(settings, "ShowPersonalWords");
        await SettleAsync();
        Assert.True(Find<TextBlock>(settings, "DictionaryEntriesEmpty").IsVisible);
        Assert.False(Find<Button>(settings, "ClearWords").IsEnabled);
        Click(settings, "ParentBreadcrumb");
        await SettleAsync();
    }

    private static void VerifyDictionaryItemName(ListBoxItem item, DictionaryWordRow row, SettingsFixture fixture)
    {
        var strings = fixture.Model.Strings;
        string language = strings.Get(row.Language == Language.English ? "LanguageEnglish" : "LanguageRussian");
        string expected = $"{row.Word}, {language}, {strings.Get("VocabularyManualSource")}: {row.ManualCount.ToString(strings.Culture)}, " +
            $"{strings.Get("VocabularyAutomaticSource")}: {row.AutomaticCount.ToString(strings.Culture)}";
        Assert.Equal(expected, ControlAutomationPeer.CreatePeerForElement(item).GetName());
    }

    private static async Task VerifyApplicationAsync(SettingsWindow settings, SettingsFixture fixture,
        PresentationCommands commands, string directory, string prefix, Func<int> exitRequests)
    {
        Assert.DoesNotContain(Enum.GetNames<SettingsPage>(), name => name == "Application");
        Assert.DoesNotContain(Enum.GetNames<SettingsPage>(), name => name == "AutoStart");
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        var autoStartToggle = Find<ToggleSwitch>(settings, "AutoStart");
        Assert.False(autoStartToggle.IsEnabled);
        var autoStartCard = autoStartToggle.GetVisualAncestors().OfType<Border>()
            .First(border => border.Classes.Contains("group"));
        Assert.Contains("unavailable", autoStartCard.Classes);
        var unavailable = Find<TextBlock>(settings, "AutoStartAvailability");
        Assert.True(unavailable.IsEffectivelyVisible);
        Assert.Equal(fixture.Model.Strings.Get("AutoStartUnavailable"), unavailable.Text);
        var disabledCardBorder = Assert.IsAssignableFrom<ISolidColorBrush>(autoStartCard.BorderBrush).Color;
        Assert.Contains(autoStartCard.GetVisualDescendants().OfType<TextBlock>(),
            text => Equals(text.Tag, "AutoStartDescription") && !text.GetVisualAncestors().Contains(autoStartToggle));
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
        Assert.DoesNotContain("unavailable", autoStartCard.Classes);
        Assert.False(unavailable.IsVisible);
        Assert.NotEqual(disabledCardBorder,
            Assert.IsAssignableFrom<ISolidColorBrush>(autoStartCard.BorderBrush).Color);
        Assert.False(Find<ToggleSwitch>(settings, "AutoStart").IsChecked);
        Assert.Contains(autoStartCard.GetVisualDescendants().OfType<TextBlock>(),
            text => Equals(text.Tag, "AutoStartDescription") && !text.GetVisualAncestors().Contains(autoStartToggle));
        await fixture.SetAutoStartAsync(true);
        await commands.RunAsync(fixture.Model.RefreshAsync);
        await SettleAsync();
        Assert.True(Find<ToggleSwitch>(settings, "AutoStart").IsChecked);
        Assert.Contains(autoStartCard.GetVisualDescendants().OfType<TextBlock>(),
            text => Equals(text.Tag, "AutoStartDescription") && !text.GetVisualAncestors().Contains(autoStartToggle));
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
            settings.NavigateTo(SettingsPage.General);
            await SettleAsync();
            Assert.True(Find<ProgressBar>(settings, "BusyProgress").IsEffectivelyVisible);
            settings.NavigateTo(SettingsPage.Updates);
            await SettleAsync();
            Assert.False(Find<ProgressBar>(settings, "BusyProgress").IsVisible);
            Assert.True(Find<ProgressBar>(settings, "UpdateProgress").IsEffectivelyVisible);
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
        Assert.Same(settings, updateConfirmation.Owner);
        Assert.Same(Find<Button>(updateConfirmation, "InstallUpdateLater"), updateConfirmation.FocusManager!.GetFocusedElement());
        Assert.Equal(fixture.Model.Strings.Get("InstallUpdateNow"), Find<Button>(updateConfirmation, "InstallUpdateNow").Content);
        await CaptureAsync(updateConfirmation, directory, $"{prefix}-update-confirmation");
        Click(updateConfirmation, "InstallUpdateLater");
        await SettleAsync();
        Assert.DoesNotContain(desktop.Windows, window => window.Name == "UpdateInstallConfirmationDialog");
        Assert.Equal(0, exitRequests());
        VerifyPreparedUpdate(settings, fixture);
        Assert.Equal(2, fixture.UpdateCalls);
        await CaptureAsync(settings, directory, $"{prefix}-update-prepared-later");
        Click(settings, "Exit");
        await SettleAsync();
        Assert.Equal(1, exitRequests());
        Assert.Equal(2, fixture.UpdateCalls);
        Console.WriteLine($"PASS {prefix}: prepared update install on exit without another download");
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
        Assert.True(Find<TextBlock>(settings, "SoundState").IsVisible);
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
        Assert.True(sound.Focus(NavigationMethod.Tab));
        sound.Text = "Glass";
        int previewMutations = fixture.MutationCount;
        int previewSaves = fixture.SaveCount;
        int previews = fixture.SoundPreviewCount;
        Assert.True(Find<ToggleSwitch>(settings, "Sound").Focus(NavigationMethod.Tab));
        await SettleAsync();
        await commands.WaitForIdleAsync();
        Assert.Equal(fixture.Model.Strings.Get("SoundPreviewed"), fixture.Model.Message);
        Assert.Equal("Glass", fixture.PreviewedSound);
        Assert.Equal("Glass", fixture.LiveSettings.LayoutSoundName);
        Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
        Assert.Equal(previewMutations + 1, fixture.MutationCount);
        Assert.Equal(previewSaves + 1, fixture.SaveCount);
        Assert.Equal(previews + 1, fixture.SoundPreviewCount);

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
        await SettleAsync();
        AssertNotification(settings, fixture.Model.Strings.Get("SaveFailed"), NotificationType.Error);
        fixture.RejectSave = false;
        int mutations = fixture.MutationCount;
        Assert.True(await commands.RunAsync(fixture.Model.SaveAsync));
        Assert.Equal(mutations, fixture.MutationCount);
        Assert.False(fixture.Model.HasUnsavedChanges);
    }

    private static void VerifyPreparedUpdate(SettingsWindow settings, SettingsFixture fixture)
    {
        Assert.True(fixture.Model.UpdateReadyToInstall);
        Assert.Null(fixture.Model.UpdateOfferId);
        Assert.Contains(fixture.Model.Strings.Get("UpdatePrepared"), fixture.Model.UpdatesStatus);
        Assert.Contains(fixture.Model.Strings.Get("UpdatePrepared"),
            Find<SelectableTextBlock>(settings, "UpdateState").Text!);
        foreach (string name in new[] { "CheckUpdates", "InstallUpdate" })
        {
            var button = Find<Button>(settings, name);
            Assert.False(button.IsVisible);
            Assert.False(button.IsEnabled);
        }
    }

    private static async Task VerifyInstallNowAsync(string culture, ThemePreference theme, string directory)
    {
        using var fixture = new SettingsFixture(new SwitcherSettings { ThemePreference = theme }, culture)
        {
            CanCheckForUpdates = true,
            CanInstallUpdate = true,
            UpdateStatus = UpdateStatus.Available,
            OfferedUpdateVersion = "1.2.3",
            UpdateOfferId = "offer-now"
        };
        var commands = new PresentationCommands(fixture.Model);
        await fixture.Model.RefreshAsync();
        int exits = 0;
        var window = new SettingsWindow(fixture.Model, fixture.AppVersion, commands,
            requestExit: () => { exits++; return Task.CompletedTask; });
        try
        {
            window.Show();
            window.NavigateTo(SettingsPage.Updates);
            await SettleAsync();
            Click(window, "InstallUpdate");
            await commands.WaitForIdleAsync();
            await SettleAsync();
            var desktop = Assert.IsAssignableFrom<IClassicDesktopStyleApplicationLifetime>(Application.Current!.ApplicationLifetime);
            var confirmation = Assert.Single(desktop.Windows, dialog => dialog.Name == "UpdateInstallConfirmationDialog");
            Assert.Same(window, confirmation.Owner);
            Assert.Same(Find<Button>(confirmation, "InstallUpdateLater"), confirmation.FocusManager!.GetFocusedElement());
            Assert.Equal(0, exits);
            Assert.Equal(1, fixture.UpdateCalls);
            await CaptureAsync(confirmation, directory, $"{culture}-{theme}-update-confirmation-now");
            Click(confirmation, "InstallUpdateNow");
            await SettleAsync();
            Assert.DoesNotContain(desktop.Windows, dialog => dialog.Name == "UpdateInstallConfirmationDialog");
            Assert.Equal(1, exits);
            Assert.Equal(1, fixture.UpdateCalls);
            VerifyPreparedUpdate(window, fixture);
            Console.WriteLine($"PASS {culture}-{theme}: prepared update install now");
        }
        finally
        {
            window.Close();
        }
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

    private static async Task<Window> VerifyWarningAsync(SettingsWindow settings, SettingsFixture fixture, string warningKey, string actionKey, int? count = null)
    {
        await SettleAsync();
        var strings = fixture.Model.Strings;
        string expected = count is { } total ? string.Format(strings.Culture, strings.Get(warningKey), total) : strings.Get(warningKey);
        var dialog = ConfirmationDialog(settings);
        Assert.Equal(WindowStartupLocation.CenterOwner, dialog.WindowStartupLocation);
        var warning = Find<TextBlock>(dialog, "ConfirmationText");
        var confirm = Find<Button>(dialog, "Confirm");
        var cancel = Find<Button>(dialog, "CancelConfirmation");
        var warningPeer = ControlAutomationPeer.CreatePeerForElement(warning);
        var confirmPeer = ControlAutomationPeer.CreatePeerForElement(confirm);
        var cancelPeer = ControlAutomationPeer.CreatePeerForElement(cancel);
        Assert.Equal(expected, warning.Text);
        Assert.Equal(expected, warningPeer.GetName());
        Assert.Equal(AutomationLiveSetting.Assertive, warningPeer.GetLiveSetting());
        Assert.Same(warning, AutomationProperties.GetLabeledBy(confirm));
        Assert.Same(warningPeer, confirmPeer.GetLabeledBy());
        Assert.Equal($"{strings.Get(actionKey)}: {expected}", confirmPeer.GetName());
        Assert.Equal(strings.Get(actionKey), confirm.Content);
        Assert.Same(warning, AutomationProperties.GetLabeledBy(cancel));
        Assert.Equal($"{strings.Get("Cancel")}: {expected}", cancelPeer.GetName());
        Assert.Same(cancel, dialog.FocusManager!.GetFocusedElement());
        Assert.True(cancelPeer.HasKeyboardFocus());
        Assert.False(confirm.IsDefault);
        Assert.True(Find<Button>(settings, "Exit").IsEnabled);
        return dialog;
    }

    private static void ConfirmWithKeyboard(Window settings)
    {
        Assert.True(settings.FocusManager!.TryMoveFocus(NavigationDirection.Previous, new FindNextElementOptions()));
        PressFocusedSpace(settings, "Confirm");
    }

    private static void PressFocusedSpace(Window settings, string expected)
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
            SettingsPage.Learning, SettingsPage.Sounds, SettingsPage.Interface, SettingsPage.Statistics,
            SettingsPage.Updates, SettingsPage.About
        }, navigation.Items.Cast<ListBoxItem>().Select(item => Assert.IsType<SettingsPage>(item.Tag)));
        Assert.All(navigation.Items.Cast<ListBoxItem>(), item =>
        {
            Assert.True(item.IsEnabled);
            Assert.True(item.Focusable);
        });
    }

    private static async Task VerifySettingsNavigationAsync(SettingsWindow settings, SettingsFixture fixture, string directory, string prefix)
    {
        Assert.Equal(10, Find<ListBox>(settings, "Navigation").Items.Count);
        Assert.Null(settings.FindControl<Button>("OpenSettingsSearch"));
        Assert.Equal(fixture.Model.Strings.Get("General"), Find<TextBlock>(settings, "PageHeading").Text);
        Assert.Null(settings.FindControl<Button>("NavigateBack"));
        Assert.Null(settings.FindControl<Button>("NavigateForward"));
        PressHistoryKey(settings, Key.Left);
        PressHistoryKey(settings, Key.Right);
        Assert.Equal(SettingsPage.General, settings.CurrentPage);
        settings.NavigateTo(SettingsPage.Corrections);
        settings.NavigateTo(SettingsPage.Corrections);
        await SettleAsync();
        Assert.Equal(fixture.Model.Strings.Get("Corrections"), Find<TextBlock>(settings, "PageHeading").Text);
        PressHistoryKey(settings, Key.Left);
        Assert.Equal(SettingsPage.General, settings.CurrentPage);
        PressHistoryKey(settings, Key.Left);
        Assert.Equal(SettingsPage.General, settings.CurrentPage);
        PressHistoryKey(settings, Key.Right);
        Assert.Equal(SettingsPage.Corrections, settings.CurrentPage);
        PressHistoryKey(settings, Key.Left);
        settings.NavigateTo(SettingsPage.Sounds);
        PressHistoryKey(settings, Key.Right);
        Assert.Equal(SettingsPage.Sounds, settings.CurrentPage);
        settings.NavigateTo(SettingsPage.General);
        settings.NavigateTo(SettingsPage.Layouts);
        settings.NavigateTo(SettingsPage.General);
        var installedLayouts = fixture.Layouts;
        fixture.Layouts = installedLayouts.RemoveAt(1);
        await fixture.Model.RefreshAsync();
        await SettleAsync();
        PressHistoryKey(settings, Key.Left);
        Assert.Equal(SettingsPage.Layouts, settings.CurrentPage);
        fixture.Layouts = installedLayouts;
        await fixture.Model.RefreshAsync();
        settings.NavigateTo(SettingsPage.General);
        settings.NavigateTo(SettingsPage.Corrections);
        settings.NavigateTo(SettingsPage.Layouts);
        settings.NavigateTo(SettingsPage.Sounds);
        PressHistoryKey(settings, Key.Left);
        Assert.Equal(SettingsPage.Layouts, settings.CurrentPage);
        fixture.Layouts = installedLayouts.RemoveAt(1);
        await fixture.Model.RefreshAsync();
        await SettleAsync();
        Assert.Equal(SettingsPage.Layouts, settings.CurrentPage);
        Assert.False(Find<TextBlock>(settings, "LayoutPairStatus").IsEffectivelyVisible);
        Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Name == "LayoutChoiceStatus");
        Assert.False(Find<ComboBox>(settings, "EnglishLayout").IsEnabled);
        Assert.False(Find<ComboBox>(settings, "RussianLayout").IsEnabled);
        Assert.False(Find<ComboBox>(settings, "EnglishLayout").IsEffectivelyVisible);
        Assert.False(Find<ComboBox>(settings, "RussianLayout").IsEffectivelyVisible);
        Assert.Equal(2, Find<ComboBox>(settings, "EnglishLayout").Items.Count);
        Assert.Equal(2, Find<ComboBox>(settings, "RussianLayout").Items.Count);
        Assert.Equal(1, Find<ComboBox>(settings, "EnglishLayout").SelectedIndex);
        Assert.Equal(1, Find<ComboBox>(settings, "RussianLayout").SelectedIndex);
        VerifyReadOnlyLayoutValue(settings, fixture, "EnglishLayout", installedLayouts[0].DisplayName);
        VerifyReadOnlyLayoutValue(settings, fixture, "RussianLayout", installedLayouts[2].DisplayName);
        Assert.Equal(fixture.Model.CurrentLayoutStatus, Find<TextBlock>(settings, "LayoutCurrentValue").Text);
        await CaptureAsync(settings, directory, $"{prefix}-layouts-automatic");
        const string longAutomaticName = "Английская раскладка клавиатуры (расширенный вариант)";
        fixture.Layouts = fixture.Layouts.SetItem(0, fixture.Layouts[0] with { DisplayName = longAutomaticName });
        await fixture.Model.RefreshAsync();
        settings.Width = 640;
        settings.Height = 480;
        await SettleAsync();
        await VerifyLargeTextAsync(settings, async factor =>
        {
            VerifyReadOnlyLayoutValue(settings, fixture, "EnglishLayout", longAutomaticName);
            var value = Find<TextBlock>(settings, "EnglishLayoutValue");
            value.BringIntoView();
            await SettleAsync();
            VerifyReachable(value);
            await CaptureAsync(settings, directory, $"{prefix}-layouts-automatic-long-{factor}");
        });
        settings.Width = 800;
        settings.Height = 600;
        int mutations = fixture.MutationCount;
        fixture.Layouts = [];
        await fixture.Model.RefreshAsync();
        await SettleAsync();
        Assert.Equal(SettingsPage.Layouts, settings.CurrentPage);
        Assert.True(Find<TextBlock>(settings, "LayoutPairStatus").IsEffectivelyVisible);
        Assert.Equal(fixture.Model.Strings.Get("LayoutChoiceUnavailable"), Find<TextBlock>(settings, "LayoutPairStatus").Text);
        Assert.False(Find<ComboBox>(settings, "EnglishLayout").IsEnabled);
        Assert.False(Find<ComboBox>(settings, "RussianLayout").IsEnabled);
        Assert.Single(Find<ComboBox>(settings, "EnglishLayout").Items);
        Assert.Single(Find<ComboBox>(settings, "RussianLayout").Items);
        VerifyReadOnlyLayoutValue(settings, fixture, "EnglishLayout", fixture.Model.Strings.Get("NoSelection"));
        VerifyReadOnlyLayoutValue(settings, fixture, "RussianLayout", fixture.Model.Strings.Get("NoSelection"));
        Assert.Equal(mutations, fixture.MutationCount);
        await CaptureAsync(settings, directory, $"{prefix}-layouts-unavailable");
        fixture.Layouts = installedLayouts.RemoveAt(2);
        await fixture.Model.RefreshAsync();
        await SettleAsync();
        VerifyPartialLayoutPair(settings, fixture);
        VerifyReadOnlyLayoutValue(settings, fixture, "RussianLayout", fixture.Model.Strings.Get("NoSelection"));
        Assert.Equal(mutations, fixture.MutationCount);
        await CaptureAsync(settings, directory, $"{prefix}-layouts-partial");
        fixture.Layouts = [];
        await fixture.Model.RefreshAsync();
        await SettleAsync();
        PressHistoryKey(settings, Key.Right);
        Assert.Equal(SettingsPage.Sounds, settings.CurrentPage);
        settings.NavigateTo(SettingsPage.Layouts);
        await SettleAsync();
        Assert.Equal(SettingsPage.Layouts, settings.CurrentPage);
        Assert.Equal(fixture.Model.Strings.Get("LayoutChoiceUnavailable"), Find<TextBlock>(settings, "LayoutPairStatus").Text);
        fixture.Layouts = installedLayouts;
        await fixture.Model.RefreshAsync();
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        var strings = fixture.Model.Strings;
        var navigation = Find<ListBox>(settings, "Navigation");
        VerifyNavigationOrder(navigation);
        var entries = navigation.Items.Cast<ListBoxItem>().ToArray();
        Assert.Equal(strings.Culture.TwoLetterISOLanguageName == "ru" ? "Раскладки" : "Layouts",
            AutomationProperties.GetName(entries[1]));
        Find<TextBlock>(settings, "PageHeading").RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Key = Key.F, KeyModifiers = KeyModifiers.Control
        });
        await SettleAsync();
        Assert.True(Find<ContentControl>(settings, "PageContent").IsEffectivelyVisible);
        Assert.Equal(SettingsPage.General, settings.CurrentPage);
        settings.Width = 640;
        settings.Height = 480;
        await SettleAsync();
        foreach (var entry in entries)
        {
            var label = Assert.IsType<TextBlock>(Assert.IsType<Grid>(entry.Content).Children[1]);
            Assert.Single(label.TextLayout.TextLines);
            navigation.SelectedItem = entry;
            await SettleAsync();
            VerifyReachable(entry);
            Assert.Equal(Assert.IsType<SettingsPage>(entry.Tag), settings.CurrentPage);
            Assert.Equal(label.Text, Find<TextBlock>(settings, "PageHeading").Text);
        }
        navigation.SelectedItem = entries[0];
        await SettleAsync();
        Assert.True(entries[7].Bounds.Y - entries[6].Bounds.Bottom >= 8);
        await CaptureAsync(settings, directory, $"{prefix}-navigation-compact");
        Assert.Equal(mutations, fixture.MutationCount);
        settings.Width = 800;
        settings.Height = 600;
        settings.NavigateTo(SettingsPage.General);
        await SettleAsync();
        Console.WriteLine($"PASS {prefix}: direct navigation, history and read-only layout availability");
    }

    private static void VerifyReadOnlyLayoutValue(SettingsWindow settings, SettingsFixture fixture,
        string key, string expected, ContrastPalette? palette = null)
    {
        var combo = Find<ComboBox>(settings, key);
        var value = Find<TextBlock>(settings, $"{key}Value");
        Assert.False(combo.IsEffectivelyVisible);
        Assert.False(combo.IsEnabled);
        Assert.True(value.IsEffectivelyVisible);
        Assert.Equal(expected, value.Text);
        var peer = ControlAutomationPeer.CreatePeerForElement(value);
        Assert.Equal(expected, peer.GetName());
        Assert.Equal(fixture.Model.Strings.Get(key), peer.GetLabeledBy()!.GetName());
        var card = value.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("group"));
        Assert.True(Contrast(value.Foreground!, card.Background!) >= 4.5);
        if (palette is { } colors)
        {
            Assert.Equal(colors.WindowText, Assert.IsAssignableFrom<ISolidColorBrush>(value.Foreground).Color);
            Assert.Equal(colors.Window, Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color);
        }
        VerifyTextLayout(value, SettingsPage.Layouts);
    }

    private static void VerifyPartialLayoutPair(SettingsWindow settings, SettingsFixture fixture)
    {
        Assert.True(fixture.Model.HasLayoutChoices);
        Assert.False(fixture.Model.HasUsableLayoutPair);
        Assert.True(Find<TextBlock>(settings, "LayoutPairStatus").IsEffectivelyVisible);
        Assert.Equal(fixture.Model.Strings.Get("LayoutChoiceUnavailable"), Find<TextBlock>(settings, "LayoutPairStatus").Text);
        var english = Find<ComboBox>(settings, "EnglishLayout");
        Assert.True(english.IsEffectivelyVisible && english.IsEffectivelyEnabled);
        Assert.Equal(3, english.Items.Count);
        Assert.Equal(1, english.SelectedIndex);
        Assert.False(Find<TextBlock>(settings, "EnglishLayoutValue").IsEffectivelyVisible);
    }

    private static void PressHistoryKey(SettingsWindow settings, Key key)
    {
        Find<TextBlock>(settings, "PageHeading").RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = KeyModifiers.Alt
        });
    }

    private static void PressNavigationMouse(SettingsWindow settings, Control target, PointerUpdateKind kind)
    {
        var pointer = new Pointer(1, PointerType.Mouse, true);
        var properties = new PointerPointProperties(RawInputModifiers.None, kind);
        var args = new PointerPressedEventArgs(target, pointer, settings, new Point(1, 1), 0, properties, KeyModifiers.None);
        target.RaiseEvent(args);
        Assert.True(args.Handled);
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

    private static void AssertNotification(Window window, string message, NotificationType type = NotificationType.Success)
    {
        Assert.Null(window.FindControl<TextBlock>("SaveStatus"));
        Assert.Null(window.FindControl<Button>("RetrySave"));
        var card = Assert.Single(window.GetVisualDescendants().OfType<NotificationCard>(), card =>
            card.Content is INotification notification && notification.Message == message &&
            !card.IsClosed && !card.IsClosing);
        var notification = Assert.IsAssignableFrom<INotification>(card.Content);
        Assert.Null(notification.Title);
        Assert.Equal(type, notification.Type);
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
