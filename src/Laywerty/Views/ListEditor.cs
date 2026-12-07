using Avalonia.Controls;
using Avalonia.Controls.Templates;
using static Laywerty.Views.PresentationStyle;

namespace Laywerty.Views;

internal sealed class ListEditor<T>
{
    private readonly TextBlock empty;
    private readonly Func<T, object?> identity;
    private T[] items = [];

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

    public void SetItems(IEnumerable<T> source)
    {
        var next = source.ToArray();
        if (!items.SequenceEqual(next))
        {
            bool hadSelection = HasSelection;
            var selected = hadSelection ? identity(Selected) : null;
            items = next;
            List.ItemsSource = items;
            List.SelectedIndex = hadSelection ? Array.FindIndex(items, item => Equals(identity(item), selected)) : -1;
        }
        empty.IsVisible = items.Length == 0;
        List.IsVisible = items.Length != 0;
    }
}
