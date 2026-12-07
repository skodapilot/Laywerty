using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Laywerty.ViewModels;
using Laywerty.Views;

namespace Laywerty;

/// <summary>Нативные элементы управления системной панели Avalonia для одной и той же активной модели
/// представления.</summary>
public sealed class TrayController : IDisposable
{
    private readonly SettingsViewModel model;
    private readonly PresentationCommands commands;
    private readonly TrayIcons icons;
    private readonly TrayIcon icon;
    private readonly Dictionary<(string Legend, RuntimeBadge Badge), WindowIcon> layoutIcons = [];
    private readonly Dictionary<NativeMenuItem, string> localizedItems = [];
    private readonly NativeMenuItem automatic;
    private readonly NativeMenuItem retry;
    private readonly NativeMenuItem exit;
    private (string Legend, RuntimeBadge Badge)? lastIcon;

    private enum RuntimeBadge { Inactive, Active, Manual }

    public TrayController(Application application, PresentationCommands commands,
        Action<SettingsPage> showSettings, Func<Task> requestExit)
    {
        this.commands = commands;
        model = commands.Model;
        foreach (string legend in new[] { "EN", "RU", "—" })
        foreach (var badge in Enum.GetValues<RuntimeBadge>())
            layoutIcons.Add((legend, badge), CreateIcon(legend, badge));

        automatic = Command("AutoSwitch", () => model.SetToggleAsync(SettingToggle.AutoSwitch, !model.IsAutoSwitchEnabled));
        automatic.ToggleType = MenuItemToggleType.CheckBox;
        retry = Command("RetrySave", model.SaveAsync);
        exit = Action("Exit", async () => await requestExit());
        var menu = new NativeMenu();
        foreach (var item in new NativeMenuItemBase[]
        {
            automatic,
            new NativeMenuItemSeparator(), Action("ShowSettings", () => showSettings(SettingsPage.General))
        })
            menu.Items.Add(item);
        menu.Items.Add(retry);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exit);

        icon = new TrayIcon { Menu = menu, IsVisible = false };
        icon.Clicked += (_, _) => showSettings(SettingsPage.General);
        icons = TrayIcon.GetIcons(application) ?? new TrayIcons();
        TrayIcon.SetIcons(application, icons);
        icons.Add(icon);
        model.PropertyChanged += ModelChanged;
        commands.ClosingChanged += ReadState;
        ReadState();
        icon.IsVisible = true;
    }

    private string S(string key) => model.Strings.Get(key);

    private NativeMenuItem Action(string key, Action execute)
    {
        var item = new NativeMenuItem { Header = S(key) };
        localizedItems.Add(item, key);
        item.Click += (_, _) => execute();
        return item;
    }

    private NativeMenuItem Command(string key, Func<ValueTask<bool>> execute) =>
        Action(key, async () => await commands.RunAsync(execute));

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SettingsViewModel.Strings))
            foreach (var (item, key) in localizedItems)
                item.Header = S(key);
        ReadState();
    }

    private void ReadState()
    {
        string legend = PresentationStyle.LayoutLegend(model);
        var badge = !model.IsBackgroundInputActive ? RuntimeBadge.Inactive :
            model.IsAutoSwitchEnabled ? RuntimeBadge.Active : RuntimeBadge.Manual;
        var iconKey = (legend, badge);
        if (iconKey != lastIcon)
        {
            icon.Icon = layoutIcons[iconKey];
            lastIcon = iconKey;
        }
        icon.ToolTipText = $"{legend} — {S(model.IsAutoSwitchEnabled ? "TrayModeAutomatic" : "TrayModeManual")}";
        bool ready = !model.IsBusy && !commands.IsClosing;
        automatic.IsEnabled = ready && model.Settings is not null;
        automatic.IsChecked = model.IsAutoSwitchEnabled;
        retry.IsVisible = model.HasUnsavedChanges;
        retry.IsEnabled = ready;
        exit.IsEnabled = !commands.IsClosing;
    }

    private static WindowIcon CreateIcon(string legend, RuntimeBadge badge)
    {
        // Верхнее обозначение клавиши показывает только подтверждённую раскладку. Отдельный нижний индикатор
        // использует контрастное изображение и геометрические метки, позволяющие различать три состояния даже
        // без цвета.
        using var bitmap = new RenderTargetBitmap(new PixelSize(32, 32));
        using (var drawing = bitmap.CreateDrawingContext())
        {
            drawing.DrawRectangle(Brushes.Black, new Pen(Brushes.White, 1),
                new Rect(1, 1, 30, 30), 6, 6);
            var text = new FormattedText(legend, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 16, Brushes.White);
            drawing.DrawText(text, new Point((32 - text.Width) / 2, (19 - text.Height) / 2));

            var badgeColor = badge switch
            {
                RuntimeBadge.Inactive => Color.Parse("#FF685F"),
                RuntimeBadge.Active => Color.Parse("#30D158"),
                _ => Color.Parse("#FF9F0A")
            };
            drawing.DrawRectangle(new SolidColorBrush(badgeColor), null, new Rect(5, 19, 22, 10), 3, 3);
            var ink = new Pen(Brushes.Black, 3);
            switch (badge)
            {
                case RuntimeBadge.Active:
                    drawing.DrawLine(ink, new Point(10, 23), new Point(14, 27));
                    drawing.DrawLine(ink, new Point(14, 27), new Point(22, 21));
                    break;
                case RuntimeBadge.Manual:
                    drawing.DrawLine(ink, new Point(11, 24), new Point(21, 24));
                    break;
                case RuntimeBadge.Inactive:
                    drawing.DrawLine(ink, new Point(12, 21), new Point(20, 27));
                    drawing.DrawLine(ink, new Point(20, 21), new Point(12, 27));
                    break;
            }
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        return new WindowIcon(stream);
    }

    public void Dispose()
    {
        model.PropertyChanged -= ModelChanged;
        commands.ClosingChanged -= ReadState;
        icons.Remove(icon);
        icon.Dispose();
    }
}
