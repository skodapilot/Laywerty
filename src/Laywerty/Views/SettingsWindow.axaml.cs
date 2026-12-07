using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Laywerty.Services;
using Laywerty.ViewModels;
using Laywerty.Core;
using Laywerty.Core.Detection;
using Laywerty.Core.Platform;
using Laywerty.Core.Settings;
using Laywerty.Views.Pages;
using static Laywerty.Views.PresentationStyle;

namespace Laywerty.Views;

public enum SettingsPage { General, Statistics, Layouts, Corrections, Exceptions, Learning, Sounds, Interface, Updates, About }

public partial class SettingsWindow : Window
{
    private static readonly SettingsPage[] NavigationOrder =
    [
        SettingsPage.General, SettingsPage.Layouts, SettingsPage.Corrections, SettingsPage.Exceptions,
        SettingsPage.Learning, SettingsPage.Sounds, SettingsPage.Interface, SettingsPage.Updates,
        SettingsPage.Statistics, SettingsPage.About
    ];

    private readonly SettingsViewModel model = null!;
    private readonly PresentationCommands commands = null!;
    private readonly Dictionary<SettingsPage, UserControl> pages = [];
    private readonly Dictionary<ComboBox, (ChoiceOption[] Options, string? Selected)> choiceSnapshots = [];
    private readonly List<Action> snapshotReaders = [];
    private readonly List<Action> stateReaders = [];
    private readonly Version version = new();
    private readonly WindowNotificationManager? notifications;
    private Func<ValueTask<bool>>? confirmedAction;
    private bool readingSnapshot;
    private bool closed;

    // Предварительный просмотр XAML может создать реальное окно без запуска рабочего режима, загрузки
    // словарей и обращения к пользовательским настройкам.
    public SettingsWindow()
    {
        AvaloniaXamlLoader.Load(this);
        if (Design.IsDesignMode)
        {
            var navigation = Find<ListBox>("Navigation");
            navigation.ItemsSource = NavigationOrder
                .Select(page => CreateNavigationItem(page, page.ToString())).ToArray();
            navigation.SelectedIndex = 0;
        }
    }

    public SettingsWindow(SettingsViewModel model, Version version, PresentationCommands commands,
        Func<Task>? requestExit = null) : this()
    {
        this.model = model;
        this.version = version;
        this.commands = commands;
        DataContext = model;
        notifications = new WindowNotificationManager(this)
        {
            Position = NotificationPosition.TopRight,
            MaxItems = 1
        };

        AutomationProperties.SetName(Find<ProgressBar>("BusyProgress"), S("Busy"));
        Wire("RetrySave", model.SaveAsync);
        if (requestExit is not null)
        {
            var exit = Find<Button>("Exit");
            var exitLabel = Text(S("Exit"));
            exit.Content = NavigationIcons.Create(null, exitLabel);
            exit.IsVisible = true;
            exit.Click += async (_, _) => await requestExit();
            stateReaders.Add(() =>
            {
                exit.IsEnabled = !commands.IsClosing;
                exitLabel.Text = S(model.UpdateRestartRequired ? "ExitToRestart" : "Exit");
                AutomationProperties.SetName(exit, exitLabel.Text);
            });
        }
        Wire("Confirm", ConfirmAsync);
        var cancel = Find<Button>("CancelConfirmation");
        cancel.Content = S("Cancel");
        cancel.Click += (_, _) => ClearConfirmation();

        AddPage(SettingsPage.General, BindGeneral((GeneralPage)Find<ContentControl>("PageContent").Content!));
        AddPage(SettingsPage.Layouts, BuildLayouts());
        AddPage(SettingsPage.Corrections, BuildCorrections());
        AddPage(SettingsPage.Exceptions, BuildExceptions());
        AddPage(SettingsPage.Learning, BuildLearning());
        AddPage(SettingsPage.Sounds, BuildSounds());
        AddPage(SettingsPage.Interface, BuildInterface());
        AddPage(SettingsPage.Updates, BuildUpdates(requestExit));
        AddPage(SettingsPage.Statistics, BuildStatistics());
        AddPage(SettingsPage.About, BuildAbout());

        var nav = Find<ListBox>("Navigation");
        AutomationProperties.SetName(nav, S("SettingsTitle"));
        var navigationItems = NavigationOrder.Select(page => CreateNavigationItem(page, S(PageKey(page)))).ToArray();
        nav.SelectionChanged += (_, _) =>
        {
            if (confirmedAction is not null)
                ClearConfirmation();
            if (nav.SelectedItem is ListBoxItem { Tag: SettingsPage page })
                Find<ContentControl>("PageContent").Content = pages[page];
            ReadBusyProgress();
        };
        stateReaders.Add(() =>
        {
            var visible = navigationItems.Where(item => !Equals(item.Tag, SettingsPage.Layouts) || model.HasLayoutChoices).ToArray();
            if (nav.Items.SequenceEqual(visible))
                return;
            var selected = CurrentPage;
            nav.ItemsSource = visible;
            NavigateTo(selected);
        });
        model.PropertyChanged += ModelChanged;
        commands.ClosingChanged += ReadState;
        Closed += (_, _) =>
        {
            closed = true;
            model.PropertyChanged -= ModelChanged;
            commands.ClosingChanged -= ReadState;
            notifications.CloseAll();
            ClearConfirmation();
        };
        ReadSnapshot();
        ReadState();

    }

    private static ListBoxItem CreateNavigationItem(SettingsPage page, string text) =>
        Label(new ListBoxItem { Content = NavigationIcons.Create(page, Text(text)), Tag = page }, text);

    private static string PageKey(SettingsPage page) => page switch
    {
        SettingsPage.Exceptions => "ExceptionsTitle",
        SettingsPage.Learning => "LearningTitle",
        _ => page.ToString()
    };

    public void NavigateTo(SettingsPage page)
    {
        var nav = Find<ListBox>("Navigation");
        nav.SelectedItem = nav.Items.OfType<ListBoxItem>().FirstOrDefault(item => Equals(item.Tag, page))
            ?? nav.Items.OfType<ListBoxItem>().FirstOrDefault();
    }

    internal SettingsPage CurrentPage =>
        Find<ListBox>("Navigation").SelectedItem is ListBoxItem { Tag: SettingsPage page }
            ? page : SettingsPage.General;

    private void AddPage(SettingsPage page, UserControl content)
    {
        foreach (var control in content.GetLogicalDescendants().OfType<Control>())
        {
            if (control.Tag is not string key)
                continue;
            if (control is TextBlock text)
                text.Text = S(key);
            else if (control is ToggleSwitch toggle)
            {
                toggle.OnContent = Text(S(key));
                toggle.OffContent = Text(S(key));
            }
            else if (control is ContentControl element)
                element.Content = S(key);
        }
        pages.Add(page, content);
    }

    private string S(string key) => model.Strings.Get(key);
    private T Find<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private bool CanEdit => !model.IsBusy && !commands.IsClosing && confirmedAction is null;
    private bool HasSettings => model.Settings is not null;

    private async Task ExecuteAsync(Func<ValueTask<bool>> action)
    {
        await commands.RunAsync(action);
        if (!closed)
        {
            // При отклонении операции снимок публикуется не всегда (например, при отклонении настройки).
            // Восстанавливаем фактическое значение в интерфейсе.
            ReadSnapshot();
            ReadState();
        }
    }

    private void Wire(string name, Func<ValueTask<bool>> action)
    {
        var button = Find<Button>(name);
        button.Content = S(name);
        button.Click += async (_, _) => await ExecuteAsync(action);
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (closed)
            return;
        if (args.PropertyName == nameof(SettingsViewModel.Message) && model.HasCommandMessage)
            notifications?.Show(new Notification(null, model.Message,
                model.MessageIsFailure ? NotificationType.Error : NotificationType.Success,
                TimeSpan.FromSeconds(4)));
        if (args.PropertyName is nameof(SettingsViewModel.Settings) or
            nameof(SettingsViewModel.AvailableLayouts) or nameof(SettingsViewModel.ImportWarnings))
            ReadSnapshot();
        ReadState();
    }

    private void ReadSnapshot()
    {
        readingSnapshot = true;
        try
        {
            foreach (var read in snapshotReaders)
                read();
            ApplyTheme(this, model.Settings?.ThemePreference ?? ThemePreference.System);
        }
        finally { readingSnapshot = false; }
    }

    private void ReadState()
    {
        ReadBusyProgress();
        var retry = Find<Button>("RetrySave");
        retry.IsEnabled = CanEdit;
        Find<Button>("Confirm").IsEnabled = !model.IsBusy && !commands.IsClosing && confirmedAction is not null;
        foreach (var read in stateReaders)
            read();
    }

    private void ReadBusyProgress() =>
        Find<ProgressBar>("BusyProgress").IsVisible =
            CurrentPage != SettingsPage.Updates && (model.IsBusy || model.IsUpdateInProgress);

    private void Ask(string warning, Func<ValueTask<bool>> action)
    {
        if (!CanEdit)
            return;
        confirmedAction = action;
        var text = Find<TextBlock>("ConfirmationText");
        var confirm = Find<Button>("Confirm");
        var cancel = Find<Button>("CancelConfirmation");
        string description = S(warning);
        // Отображаем область динамических уведомлений перед публикацией её текста. Объекты автоматизации
        // кнопок также содержат точное предупреждение, включая первоначальный фокус на кнопке отмены, если
        // экранный диктор пропустит изменение области.
        Find<Border>("ConfirmationPanel").IsVisible = true;
        text.Text = description;
        AutomationProperties.SetLabeledBy(confirm, text);
        AutomationProperties.SetLabeledBy(cancel, text);
        AutomationProperties.SetName(confirm, $"{S("Confirm")}: {description}");
        AutomationProperties.SetName(cancel, $"{S("Cancel")}: {description}");
        ReadState();
        cancel.Focus(NavigationMethod.Tab);
    }

    private void ClearConfirmation()
    {
        confirmedAction = null;
        Find<Border>("ConfirmationPanel").IsVisible = false;
        Find<TextBlock>("ConfirmationText").Text = null;
        var confirm = Find<Button>("Confirm");
        var cancel = Find<Button>("CancelConfirmation");
        confirm.ClearValue(AutomationProperties.LabeledByProperty);
        cancel.ClearValue(AutomationProperties.LabeledByProperty);
        confirm.ClearValue(AutomationProperties.NameProperty);
        cancel.ClearValue(AutomationProperties.NameProperty);
        if (!closed)
            ReadState();
    }

    private async ValueTask<bool> ConfirmAsync()
    {
        var action = confirmedAction;
        ClearConfirmation();
        return action is not null && await action();
    }

    private static T Find<T>(UserControl page, string name) where T : Control =>
        page.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing settings control '{name}'.");

    private void StateText(UserControl page, string name, Func<string> read)
    {
        var block = Find<TextBlock>(page, name);
        stateReaders.Add(() => block.Text = read());
    }

    private Button ActionButton(UserControl page, string name, Action action, Func<bool>? available = null)
    {
        var button = Find<Button>(page, name);
        button.Click += (_, _) => action();
        stateReaders.Add(() => button.IsEnabled = CanEdit && (available?.Invoke() ?? true));
        return button;
    }

    private void Command(UserControl page, string name, Func<ValueTask<bool>> action, Func<bool>? available = null)
    {
        var button = Find<Button>(page, name);
        button.Click += async (_, _) => await ExecuteAsync(action);
        stateReaders.Add(() => button.IsEnabled = CanEdit && (available?.Invoke() ?? true));
    }

    private void Toggle(UserControl page, SettingToggle toggle, Func<SettingsSnapshot, bool> read)
    {
        string key = toggle.ToString();
        var control = Label(Find<ToggleSwitch>(page, key), S(key));
        bool synchronizing = false;
        void ReadChecked(bool value)
        {
            synchronizing = true;
            try { control.IsChecked = value; }
            finally { synchronizing = false; }
        }
        snapshotReaders.Add(() => ReadChecked(model.Settings is { } settings && read(settings)));
        stateReaders.Add(() =>
        {
            control.IsEnabled = CanEdit && HasSettings &&
                (toggle != SettingToggle.AutoStart || model.IsAutoStartAvailable);
            if (toggle == SettingToggle.AutoSwitch)
                ReadChecked(model.IsAutoSwitchEnabled);
        });
        control.IsCheckedChanged += async (_, _) =>
        {
            if (!synchronizing && control.IsEnabled)
            {
                bool enabled = control.IsChecked == true;
                await ExecuteAsync(() => model.SetToggleAsync(toggle, enabled));
            }
        };
    }

    private T LabeledInput<T>(UserControl page, string key, string name, Func<bool>? available = null) where T : Control
    {
        var control = Label(Find<T>(page, name), S(key));
        if (page.FindControl<TextBlock>($"{name}Label") is { } label)
            AutomationProperties.SetLabeledBy(control, label);
        stateReaders.Add(() => control.IsEnabled = CanEdit && HasSettings && (available?.Invoke() ?? true));
        return control;
    }

    private TextBox Input(UserControl page, string key, string? name = null) =>
        LabeledInput<TextBox>(page, key, name ?? key);

    private ComboBox Choice(UserControl page, string key, string? name = null, Func<bool>? available = null)
    {
        var combo = LabeledInput<ComboBox>(page, key, name ?? key, available);
        combo.ItemTemplate = new FuncDataTemplate<ChoiceOption>((option, _) => Text(option?.Label));
        return combo;
    }

    private sealed record ChoiceOption(string? Id, string Label);

    private ChoiceOption[] LayoutOptions(Language language) =>
        new[] { new ChoiceOption(null, S("NoSelection")) }.Concat(model.SelectableLayouts(language)
            .Select(layout => new ChoiceOption(layout.Id, layout.DisplayName))).ToArray();

    private void SetOptions(ComboBox combo, ChoiceOption[] choices, string? selected, bool preserveDraft = true)
    {
        var draft = selected;
        if (choiceSnapshots.TryGetValue(combo, out var previous) && previous.Selected == selected)
        {
            if (previous.Options.SequenceEqual(choices))
            {
                if (!preserveDraft && SelectedId(combo) != selected)
                    combo.SelectedItem = previous.Options.FirstOrDefault(choice => choice.Id == selected) ?? previous.Options[0];
                return;
            }
            // Обновление, не связанное с черновиком, не должно удалять допустимый локальный черновик.
            if (preserveDraft)
                draft = SelectedId(combo);
        }
        choiceSnapshots[combo] = (choices, selected);
        combo.ItemsSource = choices;
        combo.SelectedItem = choices.FirstOrDefault(choice => choice.Id == draft) ??
            choices.FirstOrDefault(choice => choice.Id == selected) ?? choices[0];
    }

    private static string? SelectedId(ComboBox combo) => (combo.SelectedItem as ChoiceOption)?.Id;

    private void ApplySelection(ComboBox combo, Func<ValueTask<bool>> apply)
    {
        combo.SelectionChanged += async (_, _) =>
        {
            if (!readingSnapshot && CanEdit && HasSettings && combo.SelectedItem is ChoiceOption)
                await ExecuteAsync(apply);
        };
    }

    private UserControl BindGeneral(GeneralPage page)
    {
        Toggle(page, SettingToggle.AutoSwitch, s => s.IsAutoSwitchEnabled);
        Toggle(page, SettingToggle.AutoStart, s => model.AutoStartState switch
        {
            AutoStartRegistrationState.Registered or AutoStartRegistrationState.DifferentCommand => true,
            AutoStartRegistrationState.Absent => false,
            _ => s.IsAutoStartEnabled
        });
        Toggle(page, SettingToggle.SingleShift, s => s.IsSingleShiftEnabled);
        Toggle(page, SettingToggle.DoubleShift, s => s.IsDoubleShiftEnabled);
        Toggle(page, SettingToggle.SplitShift, s => s.IsSplitShiftEnabled);
        var description = page.GetLogicalDescendants().OfType<TextBlock>()
            .Single(text => Equals(text.Tag, "SingleShiftDescription"));
        snapshotReaders.Add(() => description.Text = model.Settings?.IsDoubleShiftEnabled == true
            ? $"{S("SingleShiftDescription")} {S("SingleShiftDoubleShiftDescription")}"
            : S("SingleShiftDescription"));
        return page;
    }

    private UserControl BuildStatistics()
    {
        var page = new StatisticsPage();
        foreach (var (key, count, hours) in new (string, Func<StatisticsSnapshot, long>, Func<StatisticsSnapshot, long>)[]
        {
            ("AutoSwitchCount", s => s.AutoSwitchCount, s => s.AutoSwitchHours),
            ("TypoFixCount", s => s.TypoFixCount, s => s.TypoFixHours),
            ("ShiftSwitchCount", s => s.ShiftSwitchCount, s => s.ShiftHours),
            ("ManualSwitchCount", s => s.OptionSwitchCount, s => s.OptionHours)
        })
        {
            var value = Find<TextBlock>(page, $"{key}Value");
            snapshotReaders.Add(() => value.Text = model.Settings is { } s
                ? $"{count(s.Statistics).ToString("N0", model.Strings.Culture)} / {hours(s.Statistics).ToString("N0", model.Strings.Culture)}"
                : "—");
        }
        StateText(page, "FirstLaunchState", () => $"{S("FirstLaunch")}: {model.Settings?.Statistics.FirstLaunchDate?.ToLocalTime().ToString("d", model.Strings.Culture) ?? "—"}");
        ActionButton(page, "ResetStatistics", () => Ask("ResetStatisticsConfirmation", model.ResetStatisticsAsync), () => HasSettings);
        return page;
    }

    private UserControl BuildLayouts()
    {
        var page = new LayoutsPage();
        var english = Choice(page, "EnglishLayout", available: () => model.SelectableLayouts(Language.English).Skip(1).Any());
        var russian = Choice(page, "RussianLayout", available: () => model.SelectableLayouts(Language.Russian).Skip(1).Any());
        snapshotReaders.Add(() =>
        {
            SetOptions(english, LayoutOptions(Language.English), model.SelectedEnglishLayoutId, preserveDraft: false);
            SetOptions(russian, LayoutOptions(Language.Russian), model.SelectedRussianLayoutId, preserveDraft: false);
        });
        ValueTask<bool> ApplyLayouts() => model.SetActiveLayoutsAsync(SelectedId(english), SelectedId(russian));
        ApplySelection(english, ApplyLayouts);
        ApplySelection(russian, ApplyLayouts);
        return page;
    }

    private UserControl BuildCorrections()
    {
        var page = new CorrectionsPage();
        Toggle(page, SettingToggle.InstantCorrection, s => s.IsInstantCorrectionEnabled);
        Toggle(page, SettingToggle.TypoCorrection, s => s.IsTypoCorrectionEnabled);
        var availability = Find<TextBlock>(page, "TypoCorrectionAvailability");
        snapshotReaders.Add(() =>
        {
            if (model.Settings is not { } settings)
            {
                availability.IsVisible = false;
                return;
            }
            var messages = new List<string>();
            if (!settings.IsEnglishTypoCorrectionAvailable)
                messages.Add(S("TypoCorrectionUnavailableEnglish"));
            if (!settings.IsRussianTypoCorrectionAvailable)
                messages.Add(S("TypoCorrectionUnavailableRussian"));
            availability.Text = string.Join(Environment.NewLine, messages);
            availability.IsVisible = messages.Count > 0;
        });
        Toggle(page, SettingToggle.SmartCase, s => s.IsSmartCaseEnabled);
        Toggle(page, SettingToggle.Yoficator, s => s.IsYoficatorEnabled);
        return page;
    }

    private UserControl BuildExceptions()
    {
        var page = new ExceptionsPage();
        var denied = ListEntries(page, "GameDenials", s => s.GameModeDeniedApps.Order(), app => app);
        var gameApp = Input(page, "BackgroundExclusionApplication", "GameApplication");
        Command(page, "DenyGame", () => model.SetGameDeniedAsync(gameApp.Text ?? "", true), () => HasSettings);
        Command(page, "RestoreGameRecognition", () => model.SetGameDeniedAsync(denied.Selected!, false), () => denied.HasSelection);
        var word = Input(page, "Word", "NewWordException");
        var words = ListEntries(page, "WordExceptions", s => s.WordExceptions.Order(), value => value);
        var learned = ListEntries(page, "LearnedExceptions", s => s.AutoLearned.OrderBy(entry => entry.Key),
            entry => $"{entry.Key}  →  {entry.Value}", entry => entry.Key);
        Command(page, "AddWordException", () => model.AddWordExceptionAsync(word.Text ?? ""), () => HasSettings);
        Command(page, "RemoveWordException", () => model.RemoveWordExceptionAsync(words.Selected!), () => words.HasSelection);
        Command(page, "RemoveLearnedException", () => model.RemoveLearnedExceptionAsync(learned.Selected.Key), () => learned.HasSelection);
        ActionButton(page, "ClearLearnedExceptions", () => Ask("DeleteLearnedExceptionsConfirmation", model.ClearLearnedExceptionsAsync), () => learned.Count > 0);
        return page;
    }

    private UserControl BuildLearning()
    {
        var page = new LearningPage();
        Toggle(page, SettingToggle.Learning, s => s.IsLearningEnabled);
        ActionButton(page, "ShowPersonalWords", () =>
        {
            var window = new DictionaryWindow(model, commands);
            _ = window.ShowDialog(this);
        }, () => HasSettings);
        return page;
    }

    private UserControl BuildInterface()
    {
        var page = new InterfacePage();
        var theme = Choice(page, "Theme", "ThemeChoice");
        var themes = Enum.GetValues<ThemePreference>().Select(value => new ChoiceOption(value.ToString(), S($"Theme{value}"))).ToArray();
        var language = Choice(page, "InterfaceLanguage", "InterfaceLanguageChoice");
        var languages = Enum.GetValues<InterfaceLanguage>()
            .Select(value => new ChoiceOption(value.ToString(), S($"Language{value}"))).ToArray();
        snapshotReaders.Add(() =>
        {
            if (model.Settings is { } settings)
            {
                SetOptions(theme, themes, settings.ThemePreference.ToString(), preserveDraft: false);
                SetOptions(language, languages, settings.InterfaceLanguage.ToString(), preserveDraft: false);
            }
        });
        ApplySelection(theme, () => model.SetThemeAsync(Enum.Parse<ThemePreference>(SelectedId(theme)!)));
        ApplySelection(language, () => model.SetInterfaceLanguageAsync(Enum.Parse<InterfaceLanguage>(SelectedId(language)!)));
        return page;
    }

    private UserControl BuildSounds()
    {
        var page = new SoundsPage();
        Func<string> soundName;
        bool hasSoundChoices = !model.SoundChoices.IsEmpty;
        var picker = Choice(page, "LayoutSoundName");
        var input = Input(page, "LayoutSoundName", "LegacyLayoutSoundName");
        AutomationProperties.SetLabeledBy(input, Find<TextBlock>(page, "LayoutSoundNameLabel"));
        picker.IsVisible = hasSoundChoices;
        input.IsVisible = !hasSoundChoices;
        if (hasSoundChoices)
        {
            var choices = model.SoundChoices.Select(choice => new ChoiceOption(choice.Name, S(choice.LabelKey))).ToArray();
            snapshotReaders.Add(() =>
            {
                if (model.Settings is not { } settings)
                    return;
                var options = choices.Any(choice => choice.Id == settings.LayoutSoundName) ? choices :
                    choices.Append(new ChoiceOption(settings.LayoutSoundName,
                        string.Format(S("SoundChoiceLegacy"), settings.LayoutSoundName))).ToArray();
                SetOptions(picker, options, settings.LayoutSoundName, preserveDraft: false);
            });
            soundName = () => SelectedId(picker) ?? "";
            ApplySelection(picker, () => model.SetSoundAsync(soundName()));
        }
        else
        {
            string? lastSound = null;
            snapshotReaders.Add(() =>
            {
                if (model.Settings is { } settings && lastSound != settings.LayoutSoundName)
                {
                    lastSound = settings.LayoutSoundName;
                    input.Text = lastSound;
                }
            });
            soundName = () => input.Text ?? "";
            async Task ApplySoundInputAsync()
            {
                if (!readingSnapshot && CanEdit && HasSettings && soundName() != model.Settings!.LayoutSoundName)
                    await ExecuteAsync(() => model.SetSoundAsync(soundName()));
            }
            input.LostFocus += async (_, _) => await ApplySoundInputAsync();
            input.KeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    await ApplySoundInputAsync();
                }
            };
        }
        Find<TextBlock>(page, "SoundDescription").IsVisible = hasSoundChoices;
        Toggle(page, SettingToggle.Sound, s => s.IsSoundEnabled);
        StateText(page, "SoundState", () => model.SoundStatus);
        Command(page, "PreviewSound", () => model.PreviewSoundAsync(soundName()), () => model.CanPreviewSound);
        return page;
    }

    private UserControl BuildUpdates(Func<Task>? requestExit)
    {
        var page = new UpdatesPage();
        StateText(page, "UpdateState", () => model.UpdatesStatus);
        Toggle(page, SettingToggle.UpdatesAutoCheck, s => s.UpdatesAutoCheck);
        Command(page, "CheckUpdates", model.CheckForUpdatesAsync, () => model.CanCheckForUpdates);
        var install = ActionButton(page, "InstallUpdate", async () =>
        {
            string? offerId = model.UpdateOfferId;
            if (!await commands.RunAsync(() => model.InstallUpdateAsync(offerId)) || closed || commands.IsClosing)
                return;
            if (await ConfirmDownloadedUpdateAsync() && requestExit is not null)
                await requestExit();
        }, () => model.CanInstallUpdate);
        var check = Find<Button>(page, "CheckUpdates");
        var progress = Find<ProgressBar>(page, "UpdateProgress");
        var autoCheck = Find<ToggleSwitch>(page, "UpdatesAutoCheck");
        var actions = Find<WrapPanel>(page, "UpdateActions");
        AutomationProperties.SetLabeledBy(progress, Find<SelectableTextBlock>(page, "UpdateState"));
        stateReaders.Add(() =>
        {
            bool working = model.IsBusy || model.IsUpdateInProgress;
            progress.IsVisible = working;
            autoCheck.IsVisible = !working;
            check.IsVisible = !working && !commands.IsClosing && model.CanCheckForUpdates;
            install.IsVisible = !working && !commands.IsClosing && model.CanInstallUpdate;
            actions.IsVisible = check.IsVisible || install.IsVisible;
        });
        return page;
    }

    private async Task<bool> ConfirmDownloadedUpdateAsync()
    {
        var now = new Button
        {
            Name = "InstallUpdateNow",
            Content = S("InstallUpdateNow"),
            Classes = { "accent" },
            IsDefault = true
        };
        var later = new Button
        {
            Name = "InstallUpdateLater",
            Content = S("InstallUpdateLater"),
            IsCancel = true
        };
        var buttons = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { now, later }
        };
        var dialog = new Window
        {
            Name = "UpdateInstallConfirmationDialog",
            Title = S("Updates"),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = ActualThemeVariant,
            Classes = { "switcher" },
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children = { Text(S("InstallUpdateConfirmation")), buttons }
            }
        };
        now.Click += (_, _) => dialog.Close(true);
        later.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }

    private UserControl BuildAbout()
    {
        var page = new AboutPage();
        StateText(page, "VersionText", () => $"{S("Version")} {version}");
        return page;
    }

    private ListEditor<T> ListEntries<T>(UserControl page, string key, Func<SettingsSnapshot, IEnumerable<T>> read,
        Func<T, string> display, Func<T, object?>? identity = null)
    {
        var editor = new ListEditor<T>(Label(Find<ListBox>(page, $"{key}List"), S(key)),
            Find<TextBlock>(page, $"{key}Empty"), display, identity ?? (value => value));
        snapshotReaders.Add(() => editor.SetItems(model.Settings is { } settings ? read(settings) : []));
        stateReaders.Add(() => editor.List.IsEnabled = CanEdit && HasSettings);
        editor.List.SelectionChanged += (_, _) => ReadState();
        return editor;
    }

}
