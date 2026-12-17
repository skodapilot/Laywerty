using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Laywerty.Resources;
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
        SettingsPage.General, SettingsPage.Layouts, SettingsPage.Corrections,
        SettingsPage.Exceptions, SettingsPage.Learning, SettingsPage.Sounds, SettingsPage.Interface,
        SettingsPage.Statistics, SettingsPage.Updates, SettingsPage.About
    ];

    private readonly SettingsViewModel model = null!;
    private readonly PresentationCommands commands = null!;
    private readonly record struct Destination(SettingsPage Root, string? Child = null);

    private readonly Dictionary<Destination, UserControl> pages = [];
    private readonly List<Destination> history = [];
    private int historyIndex = -1;
    private bool synchronizingNavigation;
    private readonly Dictionary<ComboBox, (ChoiceOption[] Options, string? Selected)> choiceSnapshots = [];
    private readonly List<Action> snapshotReaders = [];
    private readonly List<Action> stateReaders = [];
    private readonly Version version = new();
    private readonly WindowNotificationManager? notifications;
    private Window? confirmationDialog;
    private Button? confirmationAccept;
    private Func<bool>? confirmationValid;
    private bool readingSnapshot;
    private bool readingState;
    private bool closed;
    private Func<Task<bool>>? applyLegacySound;
    internal Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>>? OpenApplicationPicker { get; set; }

    // Предварительный просмотр XAML может создать реальное окно без запуска рабочего режима, загрузки
    // словарей и обращения к пользовательским настройкам.
    public SettingsWindow()
    {
        AvaloniaXamlLoader.Load(this);
        Opened += (_, _) =>
        {
            ApplyContrast(this);
            if (Application.Current?.PlatformSettings is { } platform)
            {
                void ColorsChanged(object? sender, Avalonia.Platform.PlatformColorValues values)
                {
                    ApplyContrast(this);
                    if (confirmationDialog is { } dialog)
                        ApplyContrast(dialog);
                }
                platform.ColorValuesChanged += ColorsChanged;
                Closed += (_, _) => platform.ColorValuesChanged -= ColorsChanged;
            }
        };
        if (Design.IsDesignMode)
        {
            var strings = new UiStrings(CultureInfo.GetCultureInfo("en"));
            var navigation = Find<ListBox>("Navigation");
            navigation.ItemsSource = NavigationOrder.Select(page => CreateNavigationItem(page, strings.Get(PageKey(page)))).ToArray();
            navigation.SelectedIndex = 0;
            Find<TextBlock>("PageHeading").Text = strings.Get(PageKey(SettingsPage.General));
        }
    }

    public SettingsWindow(SettingsViewModel model, Version version, PresentationCommands commands,
        Func<Task>? requestExit = null) : this(model, version, commands, requestExit, SettingsPage.General)
    {
    }

    internal SettingsWindow(SettingsViewModel model, Version version, PresentationCommands commands,
        Func<Task>? requestExit, SettingsPage initialPage) : this()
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
        Opened += (_, _) =>
        {
            if (model.SaveError is { } error)
                ShowNotification(error, isFailure: true);
        };
        AutomationProperties.SetName(Find<ProgressBar>("BusyProgress"), S("Busy"));
        Find<TextBlock>("BusyStatus").Text = S("Busy");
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
        AddPage(SettingsPage.General, BindGeneral((GeneralPage)Find<ContentControl>("PageContent").Content!));
        AddPage(SettingsPage.Layouts, BuildLayouts());
        AddPage(SettingsPage.Corrections, BuildCorrections());
        AddPage(SettingsPage.Exceptions, BuildExceptions());
        AddPage(SettingsPage.Exceptions, BuildGameDenials(), "GameDenials");
        AddPage(SettingsPage.Exceptions, BuildWordExceptions(), "WordExceptions");
        AddPage(SettingsPage.Exceptions, BuildLearnedExceptions(), "LearnedExceptions");
        AddPage(SettingsPage.Learning, BuildLearning());
        AddPage(SettingsPage.Learning, BuildPersonalWords(), "PersonalWords");
        AddPage(SettingsPage.Sounds, BuildSounds());
        AddPage(SettingsPage.Interface, BuildInterface());
        AddPage(SettingsPage.Statistics, BuildStatistics());
        AddPage(SettingsPage.Updates, BuildUpdates(requestExit));
        AddPage(SettingsPage.About, BuildAbout());

        var nav = Find<ListBox>("Navigation");
        AutomationProperties.SetName(nav, S("SettingsTitle"));
        Find<Button>("ParentBreadcrumb").Click += (_, _) => NavigateTo(CurrentPage);
        AddHandler(PointerPressedEvent, HandleNavigationPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, HandleNavigationKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        ListBoxItem CreateItem(SettingsPage page)
        {
            var item = CreateNavigationItem(page, S(PageKey(page)));
            item.AddHandler(PointerReleasedEvent, (_, args) =>
            {
                if (args.InitialPressMouseButton == MouseButton.Left && item.IsSelected &&
                    CurrentDestination.Child is not null)
                    NavigateTo(page);
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            item.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Enter && item.IsSelected)
                {
                    NavigateTo(page);
                    args.Handled = true;
                }
            };
            return item;
        }
        nav.SelectionChanged += (_, _) =>
        {
            if (synchronizingNavigation)
                return;
            if (nav.SelectedItem is ListBoxItem { Tag: SettingsPage page })
                NavigateTo(page);
            else
                SelectDestination();
        };
        synchronizingNavigation = true;
        try { nav.ItemsSource = NavigationOrder.Select(CreateItem).ToArray(); }
        finally { synchronizingNavigation = false; }
        NavigateTo(initialPage);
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
        Label(new ListBoxItem
        {
            Content = NavigationIcons.Create(page, Text(text)),
            Tag = page,
            Margin = page == SettingsPage.Statistics ? new Thickness(0, 12, 0, 0) : default
        }, text);

    private static string PageKey(SettingsPage page) => page switch
    {
        SettingsPage.Exceptions => "ExceptionsTitle",
        SettingsPage.Learning => "LearningTitle",
        _ => page.ToString()
    };

    public void NavigateTo(SettingsPage page) => NavigateToDestination(new Destination(page));

    private Destination CurrentDestination => historyIndex >= 0 ? history[historyIndex] : new(SettingsPage.General);

    internal SettingsPage CurrentPage => CurrentDestination.Root;

    internal Task<bool> ApplyLegacySoundAsync() => applyLegacySound?.Invoke() ?? Task.FromResult(true);

    internal void RestoreNavigationFrom(SettingsWindow previous)
    {
        history.Clear();
        history.AddRange(previous.history);
        historyIndex = previous.historyIndex;
        DisplayDestination();
    }

    private void NavigateToDestination(Destination destination)
    {
        if (!pages.ContainsKey(destination))
            destination = new(SettingsPage.General);
        if (historyIndex >= 0 && CurrentDestination == destination)
        {
            DisplayDestination();
            return;
        }
        history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);
        history.Add(destination);
        historyIndex = history.Count - 1;
        DisplayDestination();
    }

    private void GoBack()
    {
        if (historyIndex > 0)
        {
            historyIndex--;
            DisplayDestination();
        }
    }

    private void GoForward()
    {
        if (historyIndex + 1 < history.Count)
        {
            historyIndex++;
            DisplayDestination();
        }
    }

    private void DisplayDestination()
    {
        var destination = CurrentDestination;
        var content = Find<ContentControl>("PageContent");
        bool changed = !ReferenceEquals(content.Content, pages[destination]);
        if (changed && content.Content is SoundsPage)
            _ = ApplyLegacySoundAsync();
        SelectDestination();
        content.Content = pages[destination];
        Find<Image>("SettingsBackdrop").IsVisible = destination.Root == SettingsPage.General;
        var parent = Find<Button>("ParentBreadcrumb");
        parent.IsVisible = destination.Child is not null;
        Find<TextBlock>("ParentHeading").Text = $"‹ {S(PageKey(destination.Root))}";
        AutomationProperties.SetName(parent, $"{S("BackToSection")}: {S(PageKey(destination.Root))}");
        Find<TextBlock>("BreadcrumbChevron").IsVisible = parent.IsVisible;
        Find<TextBlock>("PageHeading").Text = S(destination.Child ?? PageKey(destination.Root));
        if (changed && confirmationDialog is { Name: "DestructiveConfirmationDialog" })
            ClearConfirmation();
        ReadBusyProgress();
    }

    private void SelectDestination()
    {
        var nav = Find<ListBox>("Navigation");
        synchronizingNavigation = true;
        try { nav.SelectedItem = nav.Items.OfType<ListBoxItem>().FirstOrDefault(item => Equals(item.Tag, CurrentPage)); }
        finally { synchronizingNavigation = false; }
    }

    private void HandleNavigationPointer(object? sender, PointerPressedEventArgs args)
    {
        switch (args.GetCurrentPoint(this).Properties.PointerUpdateKind)
        {
            case PointerUpdateKind.XButton1Pressed:
                GoBack();
                args.Handled = true;
                break;
            case PointerUpdateKind.XButton2Pressed:
                GoForward();
                args.Handled = true;
                break;
        }
    }

    private void HandleNavigationKey(object? sender, KeyEventArgs args)
    {
        if (confirmationDialog is not null)
            return;
        if (args.KeyModifiers != KeyModifiers.Alt)
            return;
        switch (args.Key)
        {
            case Key.Left:
                GoBack();
                args.Handled = true;
                break;
            case Key.Right:
                GoForward();
                args.Handled = true;
                break;
        }
    }

    private void AddPage(SettingsPage page, UserControl content, string? child = null)
    {
        foreach (var control in content.GetLogicalDescendants().OfType<Control>())
        {
            if (control.Tag is not string key)
                continue;
            if (control is TextBlock text)
                text.Text = S(key);
            else if (control is ToggleSwitch toggle)
            {
                toggle.OnContent = null;
                toggle.OffContent = null;
            }
            else if (control is Button button && control.Classes.Contains("settingLink"))
                Label(button, S(key));
            else if (control is ContentControl element)
                element.Content = S(key);
        }
        foreach (var row in content.GetLogicalDescendants().OfType<SettingRow>())
        {
            var controls = row.GetLogicalDescendants().OfType<Control>().ToArray();
            var title = controls.OfType<TextBlock>().FirstOrDefault(text => text.Classes.Contains("settingTitle"));
            var descriptions = controls.OfType<TextBlock>().Where(text => text.Classes.Contains("settingDescription")).ToArray();
            foreach (var input in controls.Where(control => control is ToggleSwitch or ComboBox or TextBox))
            {
                if (title is not null)
                    AutomationProperties.SetLabeledBy(input, title);
                if (descriptions.Length > 0)
                    stateReaders.Add(() => AutomationProperties.SetHelpText(input, string.Join(" ",
                        descriptions.Where(text => text.IsVisible).Select(text => text.Text))));
            }
        }
        foreach (var link in content.GetLogicalDescendants().OfType<Button>().Where(button => button.Classes.Contains("settingLink")))
        {
            var texts = link.GetLogicalDescendants().OfType<TextBlock>().ToArray();
            AutomationProperties.SetLabeledBy(link, texts.First(text => text.Classes.Contains("settingTitle")));
            AutomationProperties.SetHelpText(link, texts.First(text => text.Classes.Contains("settingDescription")).Text);
        }
        pages.Add(new Destination(page, child), content);
    }

    private string S(string key) => model.Strings.Get(key);
    private T Find<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private bool CanEdit => !model.IsBusy && !commands.IsClosing && confirmationDialog is null;
    private bool HasSettings => model.Settings is not null;

    private Task ExecuteAsync(Func<ValueTask<bool>> action) =>
        CanEdit ? RunCommandAsync(action) : Task.CompletedTask;

    private async Task RunCommandAsync(Func<ValueTask<bool>> action)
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

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (closed)
            return;
        switch (args.PropertyName)
        {
            case nameof(SettingsViewModel.Message):
                if (model.HasCommandMessage)
                    ShowNotification(model.Message, model.MessageIsFailure);
                break;
            case nameof(SettingsViewModel.Settings):
            case nameof(SettingsViewModel.ImportWarnings):
                // К моменту уведомления о снимке раскладки и возможности уже прочитаны.
                ReadSnapshot();
                ReadState();
                break;
            case nameof(SettingsViewModel.IsBusy):
            case nameof(SettingsViewModel.RuntimeStatus):
                // RuntimeStatus завершает уведомления о состоянии ввода и обновлений.
                ReadState();
                break;
        }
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
        bool previous = readingState;
        readingState = true;
        try
        {
            if (commands.IsClosing || confirmationValid?.Invoke() == false)
                ClearConfirmation();
            ReadBusyProgress();
            if (confirmationAccept is { } accept)
                accept.IsEnabled = !model.IsBusy && !commands.IsClosing;
            foreach (var read in stateReaders)
                read();
        }
        finally { readingState = previous; }
    }

    private void ShowNotification(string message, bool isFailure) =>
        notifications?.Show(new Notification(null, message,
            isFailure ? NotificationType.Error : NotificationType.Success, TimeSpan.FromSeconds(4)));

    private void ReadBusyProgress()
    {
        bool updatePageProgress = CurrentPage == SettingsPage.Updates && model.IsUpdateInProgress;
        bool working = !updatePageProgress && (model.IsBusy || model.IsUpdateInProgress);
        Find<ProgressBar>("BusyProgress").IsVisible = working;
        Find<TextBlock>("BusyStatus").IsVisible = working;
    }

    private async Task Ask(Button trigger, string warning, string actionKey, Func<ValueTask<bool>> action,
        Func<bool>? valid = null, int? count = null)
    {
        if (!CanEdit)
            return;
        await ShowConfirmationAsync("DestructiveConfirmationDialog", actionKey, warning, actionKey,
            "Cancel", "Confirm", "CancelConfirmation", () => RunCommandAsync(action), valid, count);
        RestoreConfirmationFocus(trigger);
    }

    private void ClearConfirmation()
    {
        if (confirmationDialog is { IsVisible: true } dialog)
            dialog.Close(false);
    }

    private void RestoreConfirmationFocus(Button trigger)
    {
        if (closed || commands.IsClosing)
            return;
        if (!trigger.Focus(NavigationMethod.Tab) &&
            Find<ListBox>("Navigation").SelectedItem is ListBoxItem selected)
            selected.Focus(NavigationMethod.Tab);
    }

    private void ConfirmCommand(UserControl page, string name, string warning, string actionKey,
        Func<ValueTask<bool>> action, Func<bool> available)
    {
        var button = Find<Button>(page, name);
        button.Click += async (_, _) => await Ask(button, warning, actionKey, action);
        stateReaders.Add(() => button.IsEnabled = CanEdit && available());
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

    private sealed record ChoiceOption(string? Id, string Label)
    {
        public bool ShowLightPreview => Id != nameof(ThemePreference.Dark);
        public bool ShowDarkPreview => Id != nameof(ThemePreference.Light);
        public override string ToString() => Label;
    }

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
        StateText(page, "OverviewRuntimeStatus", () => model.RuntimeStatus);
        StateText(page, "OverviewCurrentLayout", () => model.CurrentLayoutStatus);
        var indicator = Find<Border>(page, "OverviewStatusIndicator");
        stateReaders.Add(() =>
        {
            indicator.Classes.Set("active", !model.UpdateRestartRequired && model.IsBackgroundInputActive &&
                model.IsAutoSwitchEnabled);
            indicator.Classes.Set("warning", model.UpdateRestartRequired || !model.IsBackgroundInputActive);
        });
        Toggle(page, SettingToggle.AutoSwitch, s => s.IsAutoSwitchEnabled);
        Toggle(page, SettingToggle.AutoStart, s => model.AutoStartState switch
        {
            AutoStartRegistrationState.Registered or AutoStartRegistrationState.DifferentCommand => true,
            AutoStartRegistrationState.Absent => false,
            _ => s.IsAutoStartEnabled
        });
        var autoStartAvailability = Find<TextBlock>(page, "AutoStartAvailability");
        stateReaders.Add(() =>
        {
            autoStartAvailability.IsVisible = !model.IsAutoStartAvailable;
            Find<Border>(page, "AutoStartCard").Classes.Set("unavailable", !model.IsAutoStartAvailable);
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
        string Format(decimal value) => value.ToString("N0", model.Strings.Culture);
        StateText(page, "TotalEventsValue", () => model.Settings is { } settings
            ? Format((decimal)settings.Statistics.AutoSwitchCount + settings.Statistics.TypoFixCount +
                settings.Statistics.ShiftSwitchCount + settings.Statistics.OptionSwitchCount)
            : S("UnknownValue"));
        StateText(page, "TotalHoursValue", () => model.Settings is { } settings
            ? Format((decimal)settings.Statistics.AutoSwitchHours + settings.Statistics.TypoFixHours +
                settings.Statistics.ShiftHours + settings.Statistics.OptionHours)
            : S("UnknownValue"));
        foreach (var (key, count, hours) in new (string, Func<StatisticsSnapshot, long>, Func<StatisticsSnapshot, long>)[]
        {
            ("AutoSwitchCount", s => s.AutoSwitchCount, s => s.AutoSwitchHours),
            ("TypoFixCount", s => s.TypoFixCount, s => s.TypoFixHours),
            ("ShiftSwitchCount", s => s.ShiftSwitchCount, s => s.ShiftHours),
            ("ManualSwitchCount", s => s.OptionSwitchCount, s => s.OptionHours)
        })
        {
            StateText(page, $"{key}Value", () => model.Settings is { } s
                ? Format(count(s.Statistics)) : S("UnknownValue"));
            StateText(page, $"{key}Hours", () => model.Settings is { } s
                ? Format(hours(s.Statistics)) : S("UnknownValue"));
        }
        StateText(page, "FirstLaunchState", () => $"{S("FirstLaunch")}: {model.Settings?.Statistics.FirstLaunchDate?.ToLocalTime().ToString("d", model.Strings.Culture) ?? S("UnknownValue")}");
        ConfirmCommand(page, "ResetStatistics", "ResetStatisticsConfirmation", "ResetStatistics",
            model.ResetStatisticsAsync, () => HasSettings);
        return page;
    }

    private UserControl BuildLayouts()
    {
        var page = new LayoutsPage();
        ComboBox BindLayoutChoice(Language language, string key, Func<string?> selected)
        {
            var combo = Choice(page, key, available: () => model.SelectableLayouts(language).Skip(1).Any());
            var value = Find<TextBlock>(page, $"{key}Value");
            AutomationProperties.SetLabeledBy(value, Find<TextBlock>(page, $"{key}Label"));
            snapshotReaders.Add(() =>
            {
                var options = LayoutOptions(language);
                SetOptions(combo, options, selected(), preserveDraft: false);
                bool canChoose = HasSettings && options.Length > 2;
                combo.IsVisible = canChoose;
                value.IsVisible = !canChoose;
                value.Text = (combo.SelectedItem as ChoiceOption ?? options[0]).Label;
            });
            return combo;
        }
        var english = BindLayoutChoice(Language.English, "EnglishLayout", () => model.SelectedEnglishLayoutId);
        var russian = BindLayoutChoice(Language.Russian, "RussianLayout", () => model.SelectedRussianLayoutId);
        StateText(page, "LayoutCurrentValue", () => model.CurrentLayoutStatus);
        var layoutWarning = Find<TextBlock>(page, "LayoutPairStatus");
        stateReaders.Add(() =>
        {
            layoutWarning.IsVisible = HasSettings && !model.HasUsableLayoutPair;
            if (layoutWarning.IsVisible)
                layoutWarning.Text = S(!model.SelectableLayouts(Language.English).Any() ||
                    !model.SelectableLayouts(Language.Russian).Any() ? "LayoutChoiceUnavailable" : "LayoutPairUnavailable");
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
        Toggle(page, SettingToggle.NumericCorrection, s => s.IsNumericCorrectionEnabled);
        Toggle(page, SettingToggle.ShortWordCorrection, s => s.IsShortWordCorrectionEnabled);
        Toggle(page, SettingToggle.StructuredCorrection, s => s.IsStructuredCorrectionEnabled);
        var instantAvailability = Find<TextBlock>(page, "InstantCorrectionAvailability");
        stateReaders.Add(() => instantAvailability.IsVisible = HasSettings && !model.IsAutoSwitchEnabled);
        Toggle(page, SettingToggle.TypoCorrection, s => s.IsTypoCorrectionEnabled);
        var englishAvailability = Find<TextBlock>(page, "EnglishTypoCorrectionAvailability");
        var russianAvailability = Find<TextBlock>(page, "RussianTypoCorrectionAvailability");
        snapshotReaders.Add(() =>
        {
            englishAvailability.IsVisible = model.Settings is { IsEnglishTypoCorrectionAvailable: false };
            russianAvailability.IsVisible = model.Settings is { IsRussianTypoCorrectionAvailable: false };
        });
        Toggle(page, SettingToggle.TechnicalVocabulary, s => s.UseTechnicalVocabulary);
        var technicalAvailability = Find<TextBlock>(page, "TechnicalVocabularyAvailability");
        snapshotReaders.Add(() =>
        {
            technicalAvailability.IsVisible = model.Settings is { IsTechnicalVocabularyAvailable: false };
        });
        Toggle(page, SettingToggle.SmartCase, s => s.IsSmartCaseEnabled);
        Toggle(page, SettingToggle.Yoficator, s => s.IsYoficatorEnabled);
        return page;
    }

    private UserControl BuildExceptions()
    {
        var page = new ExceptionsPage();
        PageLink(page, "ShowGameDenials", new(SettingsPage.Exceptions, "GameDenials"));
        PageLink(page, "ShowWordExceptions", new(SettingsPage.Exceptions, "WordExceptions"));
        PageLink(page, "ShowLearnedExceptions", new(SettingsPage.Exceptions, "LearnedExceptions"));
        return page;
    }

    private UserControl BuildGameDenials()
    {
        var page = new GameDenialsPage();
        var denied = ListEntries(page, "GameDenials", s => s.GameModeDeniedApps.Order(), app => app);
        var gameApp = Input(page, "BackgroundExclusionApplication", "GameApplication");
        Command(page, "DenyGame", () => model.SetGameDeniedAsync(gameApp.Text ?? "", true),
            () => HasSettings && !string.IsNullOrWhiteSpace(gameApp.Text));
        gameApp.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
                ReadState();
        };
        bool picking = false;
        var pickerError = Find<TextBlock>(page, "GamePickerError");
        ActionButton(page, "ChooseGameApplication", async () =>
        {
            if (closed)
                return;
            picking = true;
            pickerError.IsVisible = false;
            ReadState();
            try
            {
                var options = new FilePickerOpenOptions
                {
                    Title = S("ChooseGameApplication"),
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType(S("BackgroundExclusionApplication")) { Patterns = ["*.exe"] }]
                };
                var selection = await (OpenApplicationPicker?.Invoke(options) ?? StorageProvider.OpenFilePickerAsync(options));
                string? selectedName = null;
                foreach (var file in selection)
                {
                    using (file)
                    {
                        if (!closed)
                        {
                            string name = file.Name;
                            if (Path.GetExtension(name).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                                selectedName = name;
                        }
                    }
                }
                if (!closed && selectedName is not null)
                    gameApp.Text = selectedName;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                NotSupportedException or Win32Exception or COMException)
            {
                if (!closed)
                {
                    pickerError.Text = S("ApplicationPickerFailed");
                    pickerError.IsVisible = true;
                }
            }
            finally
            {
                picking = false;
                if (!closed)
                    ReadState();
            }
        }, () => HasSettings && !picking);
        Command(page, "RestoreGameRecognition", () => model.SetGameDeniedAsync(denied.Selected!, false), () => denied.HasSelection);
        return page;
    }

    private UserControl BuildWordExceptions()
    {
        var page = new WordExceptionsPage();
        var word = Input(page, "Word", "NewWordException");
        var words = ListEntries(page, "WordExceptions", s => s.WordExceptions.Order(), value => value);
        Command(page, "AddWordException", () => model.AddWordExceptionAsync(word.Text ?? ""),
            () => HasSettings && !string.IsNullOrWhiteSpace(word.Text));
        word.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
                ReadState();
        };
        Command(page, "RemoveWordException", () => model.RemoveWordExceptionAsync(words.Selected!), () => words.HasSelection);
        return page;
    }

    private UserControl BuildLearnedExceptions()
    {
        var page = new LearnedExceptionsPage();
        var learned = ListEntries(page, "LearnedExceptions", s => s.AutoLearned.OrderBy(entry => entry.Key),
            entry => $"{entry.Key}  →  {entry.Value}", entry => entry.Key);
        ActionButton(page, "RemoveLearnedException", async () =>
        {
            var selected = learned.Selected;
            int revision = learned.Revision;
            await Ask(Find<Button>(page, "RemoveLearnedException"), "DeleteLearnedExceptionConfirmation",
                "DeleteLearnedException", () => model.RemoveLearnedExceptionAsync(selected.Key),
                () => learned.Revision == revision);
        }, () => learned.HasSelection);
        ConfirmClearList(page, "ClearLearnedExceptions", "DeleteLearnedExceptionsConfirmation", "DeleteLearnedExceptions",
            model.ClearLearnedExceptionsAsync, learned);
        return page;
    }

    private UserControl BuildLearning()
    {
        var page = new LearningPage();
        Toggle(page, SettingToggle.Learning, s => s.IsLearningEnabled);
        PageLink(page, "ShowPersonalWords", new(SettingsPage.Learning, "PersonalWords"));
        return page;
    }

    private void PageLink(UserControl page, string name, Destination destination) =>
        ActionButton(page, name, () => NavigateToDestination(destination), () => HasSettings);

    private UserControl BuildPersonalWords()
    {
        var page = new PersonalWordsPage();
        var language = Choice(page, "DictionaryLanguage");
        language.ItemsSource = new[]
        {
            new ChoiceOption(null, S("AllDictionaryLanguages")),
            new ChoiceOption(nameof(Language.English), S("LanguageEnglish")),
            new ChoiceOption(nameof(Language.Russian), S("LanguageRussian"))
        };
        language.SelectedIndex = 0;
        var entries = ListEntries(page, "DictionaryEntries", s => s.Vocabulary, row => row.Word,
            row => (row.Word, row.Language), labelKey: "PersonalWords",
            additionalFilter: row => SelectedId(language) is not { } id || row.Language.ToString() == id,
            filterControl: language);
        entries.List.ItemTemplate = new FuncDataTemplate<DictionaryWordRow>((row, _) => row is null ? Text() : FormatWord(row));
        entries.List.ContainerPrepared += (_, args) =>
        {
            if (args.Container is ListBoxItem { Content: DictionaryWordRow row } item)
            {
                var (languageName, manual, automatic) = WordDetails(row);
                AutomationProperties.SetName(item, $"{row.Word}, {languageName}, {manual}, {automatic}");
            }
        };
        entries.List.ContainerClearing += (_, args) => args.Container.ClearValue(AutomationProperties.NameProperty);
        ActionButton(page, "DeleteWord", async () =>
        {
            var selected = entries.Selected;
            int revision = entries.Revision;
            await Ask(Find<Button>(page, "DeleteWord"), "DeleteWordConfirmation", "DeleteWordAction",
                () => model.DeleteWordAsync(selected.Word, selected.Language),
                () => entries.Revision == revision);
        }, () => entries.HasSelection);
        ConfirmClearList(page, "ClearWords", "DeleteWordsConfirmation", "DeleteWordsAction", model.ClearWordsAsync, entries);
        return page;
    }

    private Control FormatWord(DictionaryWordRow row)
    {
        var (language, manual, automatic) = WordDetails(row);
        var word = Text(row.Word);
        word.FontWeight = FontWeight.SemiBold;
        var details = new WrapPanel
        {
            ItemSpacing = 12,
            LineSpacing = 2,
            Children =
            {
                Text(language),
                Text(manual),
                Text(automatic)
            }
        };
        return new StackPanel { Spacing = 2, Children = { word, details } };
    }

    private (string Language, string Manual, string Automatic) WordDetails(DictionaryWordRow row) =>
        (S(row.Language == Language.English ? "LanguageEnglish" : "LanguageRussian"),
            $"{S("VocabularyManualSource")}: {row.ManualCount.ToString(model.Strings.Culture)}",
            $"{S("VocabularyAutomaticSource")}: {row.AutomaticCount.ToString(model.Strings.Culture)}");

    private void ConfirmClearList<T>(UserControl page, string name, string warning, string actionKey,
        Func<ValueTask<bool>> action, ListEditor<T> editor)
    {
        ActionButton(page, name, async () =>
        {
            int revision = editor.Revision;
            await Ask(Find<Button>(page, name), warning, actionKey, action,
                () => editor.Revision == revision, editor.Count);
        }, () => editor.Count > 0);
    }

    private UserControl BuildInterface()
    {
        var page = new InterfacePage();
        var theme = LabeledInput<ComboBox>(page, "Theme", "ThemeChoice");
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
            ApplySelection(picker, () => model.SetSoundAndPreviewAsync(SelectedId(picker)!));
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
            string SoundName() => input.Text ?? "";
            bool HasDraft() => model.Settings is { } settings && SoundName() != settings.LayoutSoundName;
            Task<bool>? applyingSound = null;
            Task<bool> ApplySoundInputAsync()
            {
                if (applyingSound is { IsCompleted: false })
                    return applyingSound;
                if (!HasDraft())
                    return Task.FromResult(true);
                if (readingSnapshot || closed || commands.IsClosing)
                    return Task.FromResult(false);
                return applyingSound = CommitSoundInputAsync(SoundName());
            }
            async Task<bool> CommitSoundInputAsync(string name)
            {
                // Принятую при переходе команду учитываем и после закрытия окна.
                bool applied = await commands.RunAsync(async () =>
                {
                    while (model.IsBusy)
                    {
                        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        void ModelIdle(object? sender, PropertyChangedEventArgs args)
                        {
                            if (args.PropertyName == nameof(SettingsViewModel.IsBusy) && !model.IsBusy)
                                idle.TrySetResult();
                        }
                        model.PropertyChanged += ModelIdle;
                        try { await idle.Task; }
                        finally { model.PropertyChanged -= ModelIdle; }
                    }
                    return await model.SetSoundAndPreviewAsync(name);
                });
                if (!closed)
                {
                    ReadSnapshot();
                    ReadState();
                }
                // Ошибка записи после мутации обрабатывается существующим повтором сохранения.
                return applied || model.Settings?.LayoutSoundName == name;
            }
            applyLegacySound = ApplySoundInputAsync;
            void ApplyAfterFocusChange(FocusChangedEventArgs e)
            {
                if (readingState || readingSnapshot || closed || commands.IsClosing || confirmationDialog is not null ||
                    !HasDraft() || e.NewFocusedElement == input)
                    return;
                // Команда отключает редактируемые контролы, поэтому начинаем её после смены фокуса.
                Dispatcher.UIThread.Post(async () =>
                {
                    var focused = FocusManager?.GetFocusedElement();
                    if (focused != input)
                        await ApplySoundInputAsync();
                });
            }
            bool focusLostDuringSync = false;
            input.LostFocus += (_, e) =>
            {
                if (readingState || readingSnapshot)
                    focusLostDuringSync = HasDraft();
                else
                    ApplyAfterFocusChange(e);
            };
            // Обновление хоста может снять фокус при отключении поля; принимаем черновик при следующем переходе.
            GotFocus += (_, e) =>
            {
                if (!focusLostDuringSync || readingState || readingSnapshot || !input.IsEffectivelyVisible)
                    return;
                focusLostDuringSync = false;
                ApplyAfterFocusChange(e);
            };
            Closing += (_, e) =>
            {
                if (commands.IsClosing && HasDraft())
                    e.Cancel = true;
                else
                    _ = ApplySoundInputAsync();
            };
            input.KeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    await ApplySoundInputAsync();
                }
            };
        }
        var description = Find<TextBlock>(page, "SoundDescription");
        description.IsVisible = !hasSoundChoices;
        Toggle(page, SettingToggle.Sound, s => s.IsSoundEnabled);
        StateText(page, "SoundState", () => model.SoundStatus);
        stateReaders.Add(() => Find<TextBlock>(page, "SoundState").IsVisible = !model.CanPreviewSound);
        return page;
    }

    private UserControl BuildUpdates(Func<Task>? requestExit)
    {
        var page = new UpdatesPage();
        StateText(page, "UpdateVersion", () => $"{S("UpdateRunningVersion")}: {model.RunningUpdateVersion ?? version.ToString()}");
        StateText(page, "UpdateLastCheck", () => $"{S("UpdateLastSuccessfulCheck")}: {model.Settings?.UpdatesLastCheckAt?.ToLocalTime().ToString("g", model.Strings.Culture) ?? S("UnknownValue")}");
        StateText(page, "UpdateState", () => model.UpdateStatusDetail);
        Toggle(page, SettingToggle.UpdatesAutoCheck, s => s.UpdatesAutoCheck);
        Command(page, "CheckUpdates", model.CheckForUpdatesAsync, () => model.CanCheckForUpdates);
        var install = ActionButton(page, "InstallUpdate", async () =>
        {
            if (!CanEdit)
                return;
            string? offerId = model.UpdateOfferId;
            if (!await commands.RunAsync(() => model.InstallUpdateAsync(offerId)) || closed || commands.IsClosing)
                return;
            bool installNow = await ShowConfirmationAsync("UpdateInstallConfirmationDialog", "Updates", "InstallUpdateConfirmation",
                "InstallUpdateNow", "InstallUpdateLater", "InstallUpdateNow", "InstallUpdateLater");
            RestoreConfirmationFocus(Find<Button>(page, "InstallUpdate"));
            if (installNow && !closed && !commands.IsClosing && requestExit is not null)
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
            progress.IsVisible = model.IsUpdateInProgress;
            autoCheck.IsVisible = !working;
            check.IsVisible = !working && !commands.IsClosing && model.CanCheckForUpdates;
            install.IsVisible = !working && !commands.IsClosing && model.CanInstallUpdate;
            actions.IsVisible = check.IsVisible || install.IsVisible;
        });
        return page;
    }

    private async Task<bool> ShowConfirmationAsync(string name, string titleKey, string warningKey, string actionKey,
        string cancelKey, string confirmName, string cancelName, Func<Task>? runConfirmed = null,
        Func<bool>? valid = null, int? count = null)
    {
        if (!CanEdit || closed)
            return false;
        string description = count is { } total ? string.Format(model.Strings.Culture, S(warningKey), total) : S(warningKey);
        var warning = Text(description);
        warning.Name = "ConfirmationText";
        AutomationProperties.SetLiveSetting(warning, AutomationLiveSetting.Assertive);
        var now = new Button
        {
            Name = confirmName,
            Content = S(actionKey),
            Classes = { "accent", "settingAction" }
        };
        var later = new Button
        {
            Name = cancelName,
            Content = S(cancelKey),
            IsCancel = true,
            Classes = { "settingAction" }
        };
        AutomationProperties.SetLabeledBy(now, warning);
        AutomationProperties.SetLabeledBy(later, warning);
        AutomationProperties.SetName(now, $"{S(actionKey)}: {description}");
        AutomationProperties.SetName(later, $"{S(cancelKey)}: {description}");
        var buttons = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { now, later }
        };
        var dialog = new Window
        {
            Name = name,
            Title = S(titleKey),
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
                Children = { warning, buttons }
            }
        };
        bool accepted = false;
        Task? execution = null;
        now.Click += (_, _) =>
        {
            if (accepted || model.IsBusy || commands.IsClosing || closed)
                return;
            if (valid?.Invoke() == false)
            {
                dialog.Close(false);
                return;
            }
            accepted = true;
            confirmationValid = null;
            // Команда принимается до восстановления активности окна, которое может запустить обновление состояния.
            execution = runConfirmed?.Invoke();
            if (dialog.IsVisible)
                dialog.Close(true);
        };
        later.Click += (_, _) => dialog.Close(false);
        dialog.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                dialog.Close(false);
            }
        }, RoutingStrategies.Tunnel);
        dialog.Opened += (_, _) =>
        {
            ApplyContrast(dialog);
            later.Focus(NavigationMethod.Tab);
        };
        confirmationDialog = dialog;
        confirmationAccept = now;
        confirmationValid = valid;
        ReadState();
        bool confirmed;
        try
        {
            confirmed = await dialog.ShowDialog<bool>(this);
        }
        finally
        {
            confirmationDialog = null;
            confirmationAccept = null;
            confirmationValid = null;
            if (!closed)
                ReadState();
        }
        if (execution is not null)
            await execution;
        return confirmed;
    }

    private UserControl BuildAbout()
    {
        var page = new AboutPage();
        StateText(page, "VersionText", () => $"{S("Version")} {version}");
        return page;
    }

    private ListEditor<T> ListEntries<T>(UserControl page, string key, Func<SettingsSnapshot, IEnumerable<T>> read,
        Func<T, string> display, Func<T, object?>? identity = null, string? labelKey = null,
        Predicate<T>? additionalFilter = null, ComboBox? filterControl = null)
    {
        var empty = Find<TextBlock>(page, $"{key}Empty");
        var editor = new ListEditor<T>(Label(Find<ListBox>(page, $"{key}List"), S(labelKey ?? key)),
            empty, display, identity ?? (value => value));
        var search = Label(Find<TextBox>(page, $"{key}Search"), S("ListSearch"));
        AutomationProperties.SetLabeledBy(search, Find<TextBlock>(page, $"{key}SearchLabel"));
        var count = Find<TextBlock>(page, $"{key}Count");
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
        void ApplyFilter()
        {
            string query = search.Text?.Trim() ?? "";
            editor.SetFilter(item => display(item).Contains(query, StringComparison.OrdinalIgnoreCase) &&
                (additionalFilter?.Invoke(item) ?? true));
            ReadState();
        }
        search.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
                ApplyFilter();
        };
        if (filterControl is not null)
            filterControl.SelectionChanged += (_, _) => ApplyFilter();
        snapshotReaders.Add(() => editor.SetItems(model.Settings is { } settings ? read(settings) : []));
        stateReaders.Add(() =>
        {
            editor.List.IsEnabled = CanEdit && HasSettings;
            search.IsEnabled = CanEdit && HasSettings;
            count.Text = string.Format(model.Strings.Culture, S("ListCount"), editor.VisibleCount, editor.Count);
            empty.Text = S(editor.Count == 0 ? "EmptyList" : "ListNoResults");
        });
        editor.List.SelectionChanged += (_, _) => ReadState();
        return editor;
    }

}
