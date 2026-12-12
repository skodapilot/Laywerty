using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using static Interop.UIAutomationClient.TextPatternRangeEndpoint;

namespace Laywerty.Windows.SystemInput;

internal static class AccessibilitySelection
{
    private const int IsPasswordProperty = 30019;
    private const int TextPatternId = 10014;
    private const int IsReadOnlyAttribute = 40015;
    private const int MaximumLength = 4096;
    private const uint TimeoutMilliseconds = 75;

    public static SelectionConversionResult Convert(uint processId, Func<string, string?> convert,
        Func<string, bool> replace)
    {
        var references = new Stack<object>();
        T? Own<T>(T? value) where T : class
        {
            if (value is not null)
                references.Push(value);
            return value;
        }

        try
        {
            IUIAutomation2 automation = new CUIAutomation8();
            references.Push(automation);
            automation.ConnectionTimeout = TimeoutMilliseconds;
            automation.TransactionTimeout = TimeoutMilliseconds;

            var focus = Own(automation.GetFocusedElement());
            if (focus is null || focus.CurrentProcessId != processId ||
                focus.CurrentIsPassword != 0 || focus.CurrentIsEnabled == 0)
                return SelectionConversionResult.NotConverted;
            if (Own(focus.GetCurrentPattern(TextPatternId)) is not IUIAutomationTextPattern pattern ||
                pattern.SupportedTextSelection == SupportedTextSelection.SupportedTextSelection_None)
                return SelectionConversionResult.Unavailable;

            var selection = Own(pattern.GetSelection());
            if (selection is null)
                return SelectionConversionResult.SelectionUncertain;
            if (selection.Length > 1)
                return SelectionConversionResult.NotConverted;
            if (selection.Length == 0)
                return SelectionConversionResult.NoSelection;
            var range = Own(selection.GetElement(0));
            if (range is null)
                return SelectionConversionResult.NotConverted;
            if (range.CompareEndpoints(TextPatternRangeEndpoint_Start, range, TextPatternRangeEndpoint_End) == 0)
                return SelectionConversionResult.NoSelection;

            if (focus.GetCurrentPropertyValueEx(IsPasswordProperty, 1) is not false ||
                range.GetAttributeValue(IsReadOnlyAttribute) is not false ||
                Own(range.GetChildren()) is { Length: > 0 })
                return SelectionConversionResult.NotConverted;

            string? text = range.GetText(MaximumLength + 1);
            if (text is null || text.Length is 0 or > MaximumLength ||
                text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029' or '\uFFFC') ||
                convert(text) is not { } replacement)
                return SelectionConversionResult.NotConverted;

            var currentFocus = Own(automation.GetFocusedElement());
            if (currentFocus is null || automation.CompareElements(focus, currentFocus) == 0 ||
                currentFocus.CurrentHasKeyboardFocus == 0 || currentFocus.CurrentIsEnabled == 0 ||
                currentFocus.GetCurrentPropertyValueEx(IsPasswordProperty, 1) is not false)
                return SelectionConversionResult.NotConverted;

            // Повторно проверяем границы и содержимое: окно может сохранить фокус при смене выделения.
            var currentSelection = Own(pattern.GetSelection());
            if (currentSelection is null || currentSelection.Length != 1)
                return SelectionConversionResult.NotConverted;
            var currentRange = Own(currentSelection.GetElement(0));
            if (currentRange is null || range.Compare(currentRange) == 0 ||
                currentRange.GetText(MaximumLength + 1) != text ||
                currentRange.GetAttributeValue(IsReadOnlyAttribute) is not false)
                return SelectionConversionResult.NotConverted;

            return replace(replacement)
                ? SelectionConversionResult.Converted
                : SelectionConversionResult.NotConverted;
        }
        catch (COMException)
        {
            return SelectionConversionResult.SelectionUncertain;
        }
        finally
        {
            while (references.TryPop(out object? reference))
                if (Marshal.IsComObject(reference))
                    Marshal.ReleaseComObject(reference);
        }
    }
}
