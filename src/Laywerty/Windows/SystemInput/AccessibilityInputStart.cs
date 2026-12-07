using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using static Interop.UIAutomationClient.TextPatternRangeEndpoint;
using static Interop.UIAutomationClient.TextUnit;

namespace Laywerty.Windows.SystemInput;

/// <summary>Проверяет позицию ввода в доступном текстовом поле по границам диапазонов UI Automation.</summary>
internal static class AccessibilityInputStart
{
    private const int EditControlType = 50004;
    private const int ControlTypeProperty = 30003;
    private const int HasKeyboardFocusProperty = 30008;
    private const int IsPasswordProperty = 30019;
    private const int TextPatternId = 10014;
    private const uint TimeoutMilliseconds = 75;

    public static bool IsAtStart(uint processId, int typedLength, bool allowBeforeLastCharacter = false)
        => typedLength > 0 && InspectEdit(processId, typedLength, allowBeforeLastCharacter);

    public static bool IsNonPasswordEdit(uint processId) => InspectEdit(processId, null, false);

    private static bool InspectEdit(uint processId, int? typedLength, bool allowBeforeLastCharacter)
    {
        if (!OperatingSystem.IsWindows())
            return false;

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
            if (focus is null || focus.CurrentProcessId != processId)
                return false;

            var element = focus;
            if (focus.CurrentControlType != EditControlType)
            {
                var edit = Own(automation.CreatePropertyCondition(ControlTypeProperty, EditControlType));
                var hasFocus = Own(automation.CreatePropertyCondition(HasKeyboardFocusProperty, true));
                if (edit is null || hasFocus is null)
                    return false;
                var condition = Own(automation.CreateAndCondition(edit, hasFocus));
                if (condition is null)
                    return false;
                element = Own(focus.FindFirst(TreeScope.TreeScope_Descendants, condition));
            }

            if (element is null || element.CurrentProcessId != processId ||
                element.CurrentControlType != EditControlType || element.CurrentHasKeyboardFocus == 0 ||
                element.GetCurrentPropertyValueEx(IsPasswordProperty, 1) is not false)
                return false;

            if (typedLength is null)
            {
                var focusedEdit = Own(automation.GetFocusedElement());
                return element.CurrentIsEnabled != 0 && element.CurrentHasKeyboardFocus != 0 && focusedEdit is not null &&
                    (automation.CompareElements(element, focusedEdit) != 0 || automation.CompareElements(focus, focusedEdit) != 0);
            }

            int length = typedLength.Value;
            if (Own(element.GetCurrentPattern(TextPatternId)) is not IUIAutomationTextPattern pattern)
                return false;
            var selection = Own(pattern.GetSelection());
            if (selection is null || selection.Length != 1)
                return false;

            var caret = Own(selection.GetElement(0));
            var document = Own(pattern.DocumentRange);
            if (caret is null || document is null ||
                caret.CompareEndpoints(TextPatternRangeEndpoint_Start, caret, TextPatternRangeEndpoint_End) != 0)
                return false;

            // Событие первого символа или завершающего пробела может прийти до обновления позиции курсора.
            // Пустое поле подтверждается обоими концами диапазона, без запроса текста.
            bool emptyBeforeCharacter = allowBeforeLastCharacter && length == 1 &&
                caret.CompareEndpoints(TextPatternRangeEndpoint_Start, document, TextPatternRangeEndpoint_Start) == 0 &&
                caret.CompareEndpoints(TextPatternRangeEndpoint_End, document, TextPatternRangeEndpoint_End) == 0;

            // Перемещается только локальный диапазон, не курсор пользователя.
            if (!emptyBeforeCharacter)
            {
                int moved = caret.MoveEndpointByUnit(TextPatternRangeEndpoint_Start, TextUnit_Character, -length);
                bool atExpectedPosition = moved == -length ||
                    (allowBeforeLastCharacter && length > 1 && moved == -(length - 1));
                if (!atExpectedPosition ||
                    caret.CompareEndpoints(TextPatternRangeEndpoint_Start, document, TextPatternRangeEndpoint_Start) != 0)
                    return false;
            }

            var focused = Own(automation.GetFocusedElement());
            return focused is not null && element.CurrentHasKeyboardFocus != 0 &&
                (automation.CompareElements(element, focused) != 0 || automation.CompareElements(focus, focused) != 0);
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            while (references.TryPop(out object? reference))
                if (Marshal.IsComObject(reference))
                    Marshal.ReleaseComObject(reference);
        }
    }
}
