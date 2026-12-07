using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Laywerty.Core;
using Laywerty.Core.Platform;
using Laywerty.Core.Settings;
using Laywerty.ViewModels;
using static Laywerty.Views.PresentationStyle;

namespace Laywerty.Views;

public partial class DictionaryWindow : Window
{
    private readonly SettingsViewModel model = null!;
    private readonly PresentationCommands commands = null!;
    private readonly ListEditor<DictionaryWordRow> entries = null!;
    private readonly WindowNotificationManager notifications = null!;
    private bool confirming;
    private bool closed;

    public DictionaryWindow() => AvaloniaXamlLoader.Load(this);

    internal DictionaryWindow(SettingsViewModel model, PresentationCommands commands) : this()
    {
        this.model = model;
        this.commands = commands;
        Title = S("PersonalWords");
        var description = Find<TextBlock>("Description");
        description.Text = S("PersonalWordsDescription");
        description.IsVisible = true;
        var empty = Find<TextBlock>("DictionaryEntriesEmpty");
        empty.Text = S("EmptyList");
        entries = new ListEditor<DictionaryWordRow>(Label(Find<ListBox>("DictionaryEntriesList"), Title), empty,
            FormatWord,
            row => (row.Word, row.Language));
        entries.List.SelectionChanged += (_, _) => ReadState();

        Wire("DeleteWord", "Remove", async () =>
        {
            if (entries.HasSelection)
            {
                var selected = entries.Selected;
                await ExecuteAsync(() => model.DeleteWordAsync(selected.Word, selected.Language));
            }
        });
        Wire("ClearWords", "RemoveAll", () =>
        {
            AskClear();
            return Task.CompletedTask;
        });
        Wire("Confirm", "Confirm", async () =>
        {
            if (!confirming)
                return;
            ClearConfirmation();
            await ExecuteAsync(model.ClearWordsAsync);
        });
        Wire("CancelConfirmation", "Cancel", () =>
        {
            ClearConfirmation();
            return Task.CompletedTask;
        });
        Wire("RetrySave", "RetrySave", () => ExecuteAsync(model.SaveAsync));
        Find<Button>("CloseDictionary").Content = S("Close");
        Find<Button>("CloseDictionary").Click += (_, _) => Close();

        notifications = new WindowNotificationManager(this) { Position = NotificationPosition.TopRight, MaxItems = 1 };
        model.PropertyChanged += ModelChanged;
        commands.ClosingChanged += ReadState;
        Closed += (_, _) =>
        {
            closed = true;
            model.PropertyChanged -= ModelChanged;
            commands.ClosingChanged -= ReadState;
            entries.SetItems([]);
            notifications.CloseAll();
        };
        ReadSnapshot();
        ReadState();
    }

    private string S(string key) => model.Strings.Get(key);
    private T Find<T>(string name) where T : Control => this.FindControl<T>(name)!;

    private string FormatWord(DictionaryWordRow row)
    {
        string language = S(row.Language == Language.English ? "LanguageEnglish" : "LanguageRussian");
        string text = $"{row.Word} ({language})";
        if (row.ManualCount > 0)
            text += $" [{S("VocabularyManualSource")}: {row.ManualCount.ToString(model.Strings.Culture)}]";
        if (row.AutomaticCount > 0)
            text += $" [{S("VocabularyAutomaticSource")}: {row.AutomaticCount.ToString(model.Strings.Culture)}]";
        return text;
    }

    private void Wire(string name, string label, Func<Task> action)
    {
        var button = Find<Button>(name);
        button.Content = S(label);
        button.Click += async (_, _) => await action();
    }

    private async Task ExecuteAsync(Func<ValueTask<bool>> action)
    {
        await commands.RunAsync(action);
        if (!closed)
        {
            ReadSnapshot();
            ReadState();
        }
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (closed)
            return;
        if (args.PropertyName == nameof(SettingsViewModel.Settings))
            ReadSnapshot();
        if (args.PropertyName == nameof(SettingsViewModel.Message) && model.HasCommandMessage)
            notifications.Show(new Notification(null, model.Message,
                model.MessageIsFailure ? NotificationType.Error : NotificationType.Success, TimeSpan.FromSeconds(4)));
        ReadState();
    }

    private void ReadSnapshot()
    {
        var settings = model.Settings;
        entries.SetItems(settings is null ? [] : settings.Vocabulary);
        Find<TextBlock>("EntryCount").Text = $"{S("EntryCount")}: {entries.Count.ToString(model.Strings.Culture)}";
        ApplyTheme(this, settings?.ThemePreference ?? ThemePreference.System);
    }

    private void ReadState()
    {
        if (closed)
            return;
        bool available = !model.IsBusy && !commands.IsClosing && model.Settings is not null;
        bool canEdit = available && !confirming;
        entries.List.IsEnabled = canEdit;
        Find<Button>("DeleteWord").IsEnabled = canEdit && entries.HasSelection;
        Find<Button>("ClearWords").IsEnabled = canEdit && entries.Count > 0;
        Find<Button>("Confirm").IsEnabled = available && confirming;
        Find<Button>("CancelConfirmation").IsEnabled = confirming;
        var retry = Find<Button>("RetrySave");
        retry.IsVisible = model.HasUnsavedChanges;
        retry.IsEnabled = canEdit;
    }

    private void AskClear()
    {
        confirming = true;
        var text = Find<TextBlock>("ConfirmationText");
        var confirm = Find<Button>("Confirm");
        var cancel = Find<Button>("CancelConfirmation");
        Find<Border>("ConfirmationPanel").IsVisible = true;
        text.Text = S("DeleteWordsConfirmation");
        AutomationProperties.SetLabeledBy(confirm, text);
        AutomationProperties.SetLabeledBy(cancel, text);
        AutomationProperties.SetName(confirm, $"{S("Confirm")}: {text.Text}");
        AutomationProperties.SetName(cancel, $"{S("Cancel")}: {text.Text}");
        ReadState();
        cancel.Focus(NavigationMethod.Tab);
    }

    private void ClearConfirmation()
    {
        confirming = false;
        Find<Border>("ConfirmationPanel").IsVisible = false;
        Find<TextBlock>("ConfirmationText").Text = null;
        foreach (string name in new[] { "Confirm", "CancelConfirmation" })
        {
            var button = Find<Button>(name);
            button.ClearValue(AutomationProperties.LabeledByProperty);
            button.ClearValue(AutomationProperties.NameProperty);
        }
        ReadState();
    }
}
