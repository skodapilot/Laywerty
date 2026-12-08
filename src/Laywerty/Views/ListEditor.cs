using Avalonia.Controls;
using Avalonia.Controls.Templates;
using static Laywerty.Views.PresentationStyle;

namespace Laywerty.Views;

internal sealed class ListEditor<T>
{
    private readonly TextBlock empty;
    private readonly Func<T, object?> identity;
    private T[] items = [];
    private T[] visible = [];
    private Predicate<T>? filter;

    public ListEditor(ListBox list, TextBlock empty, Func<T, string> display, Func<T, object?> identity)
    {
        this.identity = identity;
        this.empty = empty;
        List = list;
        List.ItemTemplate = new FuncDataTemplate<T>((value, _) => Text(value is null ? null : display(value)));
    }

    public ListBox List { get; }
    public bool HasSelection => List.SelectedItem is T;
    public T Selected => (T)List.SelectedItem!;
    public int Count => items.Length;
    public int VisibleCount => visible.Length;
    public int Revision { get; private set; }

    public void SetItems(IEnumerable<T> source)
    {
        var next = source.ToArray();
        if (!items.SequenceEqual(next))
        {
            items = next;
            Revision++;
            ApplyFilter();
        }
        UpdateVisibility();
    }

    public void SetFilter(Predicate<T>? predicate)
    {
        filter = predicate;
        ApplyFilter();
        UpdateVisibility();
    }

    private void ApplyFilter()
    {
        var next = filter is null ? items : Array.FindAll(items, filter);
        if (visible.SequenceEqual(next))
            return;
        bool hadSelection = HasSelection;
        var selected = hadSelection ? identity(Selected) : null;
        visible = next;
        List.ItemsSource = visible;
        List.SelectedIndex = hadSelection ? Array.FindIndex(visible, item => Equals(identity(item), selected)) : -1;
    }

    private void UpdateVisibility()
    {
        empty.IsVisible = VisibleCount == 0;
        List.IsVisible = VisibleCount != 0;
    }
}
