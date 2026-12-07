using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Laywerty.Views;

internal static class NavigationIcons
{
    public static Grid Create(SettingsPage? page, TextBlock label)
    {
        var icon = new Icon(GetGeometry(page))
        {
            Width = 18,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 1);

        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("18,*"),
            ColumnSpacing = 10,
            Children = { icon, label }
        };
    }

    // Контуры Lucide в исходной системе координат 24 × 24; примитивы SVG преобразованы в пути.
    // https://github.com/lucide-icons/lucide/tree/2f44fd7ca3943a86f73de4416ab316c8261eb232/icons
    // Лицензия: license/Lucide/LICENSE.txt.
    private static Geometry GetGeometry(SettingsPage? page) => Geometry.Parse(page switch
    {
        // settings
        SettingsPage.General =>
            "M9.671 4.136a2.34 2.34 0 0 1 4.659 0 2.34 2.34 0 0 0 3.319 1.915 " +
            "2.34 2.34 0 0 1 2.33 4.033 2.34 2.34 0 0 0 0 3.831 2.34 2.34 0 0 1-2.33 4.033 " +
            "2.34 2.34 0 0 0-3.319 1.915 2.34 2.34 0 0 1-4.659 0 2.34 2.34 0 0 0-3.32-1.915 " +
            "2.34 2.34 0 0 1-2.33-4.033 2.34 2.34 0 0 0 0-3.831A2.34 2.34 0 0 1 6.35 6.051 " +
            "a2.34 2.34 0 0 0 3.319-1.915 M9 12a3 3 0 1 0 6 0a3 3 0 1 0-6 0Z",
        // keyboard
        SettingsPage.Layouts =>
            "M10 8h.01 M12 12h.01 M14 8h.01 M16 12h.01 M18 8h.01 M6 8h.01 M7 16h10 M8 12h.01 " +
            "M4 4H20A2 2 0 0 1 22 6V18A2 2 0 0 1 20 20H4A2 2 0 0 1 2 18V6A2 2 0 0 1 4 4Z",
        // spell-check
        SettingsPage.Corrections => "m20 15-5.5 5.5L12 18 M4 16l6-12 5.115 10.23 M6 12h8",
        // shield-off
        SettingsPage.Exceptions =>
            "m2 2 20 20 M5 5a1 1 0 0 0-1 1v7c0 5 3.5 7.5 7.67 8.94a1 1 0 0 0 .67.01" +
            "c2.35-.82 4.48-1.97 5.9-3.71 M9.309 3.652A12.3 12.3 0 0 0 11.24 2.28" +
            "a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1v7a10 10 0 0 1-.08 1.264",
        // book-open
        SettingsPage.Learning =>
            "M12 5v16 M20.001 19A2 2 0 0 0 22 17V5a2 2 0 0 0-1.999-2L16 3.002A5 5 0 0 0 12 5" +
            "a5 5 0 0 0-4-2H4a2 2 0 0 0-2 2v12a2 2 0 0 0 1.999 2H8a5 5 0 0 1 4 2 5 5 0 0 1 4-2z",
        // volume-2
        SettingsPage.Sounds =>
            "M11 4.702a.705.705 0 0 0-1.203-.498L6.413 7.587A1.4 1.4 0 0 1 5.416 8H3" +
            "a1 1 0 0 0-1 1v6a1 1 0 0 0 1 1h2.416a1.4 1.4 0 0 1 .997.413l3.383 3.384" +
            "A.705.705 0 0 0 11 19.298z M16 9a5 5 0 0 1 0 6 M19.364 18.364a9 9 0 0 0 0-12.728",
        // palette
        SettingsPage.Interface =>
            "M12 22a1 1 0 0 1 0-20 10 9 0 0 1 10 9 5 5 0 0 1-5 5h-2.25a1.75 1.75 0 0 0-1.4 2.8" +
            "l.3.4a1.75 1.75 0 0 1-1.4 2.8z M13 6.5a.5.5 0 1 0 1 0a.5.5 0 1 0-1 0Z " +
            "M17 10.5a.5.5 0 1 0 1 0a.5.5 0 1 0-1 0Z M6 12.5a.5.5 0 1 0 1 0a.5.5 0 1 0-1 0Z " +
            "M8 7.5a.5.5 0 1 0 1 0a.5.5 0 1 0-1 0Z",
        // refresh-cw
        SettingsPage.Updates =>
            "M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8 M21 3v5h-5 " +
            "M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16 M8 16H3v5",
        // chart-no-axes-column
        SettingsPage.Statistics => "M5 21v-6 M12 21V3 M19 21V9",
        // info
        SettingsPage.About => "M2 12a10 10 0 1 0 20 0a10 10 0 1 0-20 0Z M12 16v-4 M12 8h.01",
        // power
        null => "M12 2v10 M18.4 6.6a9 9 0 1 1-12.77.04",
        _ => throw new ArgumentOutOfRangeException(nameof(page))
    });

    private sealed class Icon(Geometry geometry) : Control
    {
        private static readonly StyledProperty<IBrush?> ForegroundProperty =
            TextBlock.ForegroundProperty.AddOwner<Icon>();

        static Icon() => AffectsRender<Icon>(ForegroundProperty);

        public override void Render(DrawingContext context)
        {
            using var transform = context.PushTransform(Matrix.CreateScale(0.75, 0.75));
            var pen = new Pen(GetValue(ForegroundProperty), 2)
            {
                LineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            context.DrawGeometry(null, pen, geometry);
        }
    }
}
