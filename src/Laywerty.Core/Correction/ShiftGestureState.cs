using System.Collections.Immutable;

namespace Laywerty.Core.Correction;

public enum ShiftGestureEventKind
{
    LeftShiftDown,
    LeftShiftUp,
    RightShiftDown,
    RightShiftUp,
    OtherModifier,
    KeyPressed,
    SuppressBareTap
}

/// <summary>
/// Переход, классифицированный вызывающей стороной. Флаг модификатора обозначает одновременно удерживаемый
/// аналог Command, Control или Alt. OtherModifier также исключает текущий цикл удержания Shift.
/// </summary>
public readonly record struct ShiftGestureEvent(ShiftGestureEventKind Kind, bool HasDisqualifyingModifier = false);

public enum ShiftGestureAction
{
    None,
    SwitchLayout,
    ConvertText,
    ToggleAutoSwitch,
    // Уведомление о первом заблокированном двойном жесте, а не действии редактирования.
    DoubleShiftBlockedByGame
}

public sealed record ShiftGestureOptions(
    bool SingleShiftEnabled = true,
    bool DoubleShiftEnabled = true,
    bool SplitShiftEnabled = true);

/// <summary>
/// Предварительные условия живого действия, предоставленные вызывающей стороной. CanSwitchLayout означает
/// наличие как минимум двух
/// раскладок и установленной текущей раскладки. Ручное преобразование требует отдельно допустимого контекста
/// редактирования и защищенного транзакционного исправления Task 4.
/// </summary>
public sealed record ShiftGestureContext(
    EditContext? EditingContext,
    bool CanSwitchLayout,
    bool ProfileBlocksHotkeys = false,
    bool IsCorrectionPaused = false);

/// <summary>
/// Разрешает явную классификацию жестов в решения о действиях. Вызывающая сторона сериализует вызовы,
/// предоставляет прошедшее время с того же монотонного часовика, что и GameModePolicy, и
/// сбрасывает незавершенные жесты при инвалидации контекста. Здесь не происходит редактирование или
/// переключение раскладки.
/// </summary>
public sealed class ShiftGestureState(GameModePolicy gameMode)
{
    private static readonly TimeSpan MaxTapHold = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan DoubleTapWindow = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan ChordWindow = TimeSpan.FromMilliseconds(500);

    [Flags]
    private enum HeldShift
    {
        None = 0,
        Left = 1,
        Right = 2
    }

    private HeldShift held;
    private TimeSpan firstShiftDownAt;
    private TimeSpan? lastTimestamp;
    private bool cycleDisqualified;
    private bool suppressBareTap;
    private bool chordStarted;
    private bool chordEligible;

    /// <summary>Если не null, вызывающая сторона должна запросить истечение по этому времени.</summary>
    public TimeSpan? PendingTapDeadline { get; private set; }

    /// <summary>
    /// Обрабатывает классифицированное событие по порядку, при необходимости сначала завершает просроченное
    /// одиночное нажатие. Второе отпускание точно на границе срока ещё может завершить двойное нажатие, если
    /// обработчик тайм-аута не сработал.
    /// Решения возвращаются в порядке выполнения; пустой результат означает отсутствие действий. Решение
    /// ConvertText относится только к переданному контексту редактирования.
    /// </summary>
    public ImmutableArray<ShiftGestureAction> Process(
        ShiftGestureEvent input, TimeSpan now, ShiftGestureOptions options, ShiftGestureContext context)
    {
        if (!AcceptTimestamp(now))
            return [];

        var expired = PendingTapDeadline < now ? ExpireTap(now, options, context) : ShiftGestureAction.None;
        var action = ProcessEvent(input, now, options, context);

        if (expired == ShiftGestureAction.None)
            return action == ShiftGestureAction.None ? [] : [action];
        return action == ShiftGestureAction.None ? [expired] : [expired, action];
    }

    /// <summary>
    /// Однократно завершает ожидающее нажатие не ранее установленного срока, используя актуальные настройки и
    /// условия. Вызов до текущего срока не завершает нажатие.
    /// </summary>
    public ImmutableArray<ShiftGestureAction> AdvanceTime(
        TimeSpan now, ShiftGestureOptions options, ShiftGestureContext context)
    {
        if (!AcceptTimestamp(now))
            return [];

        var action = ExpireTap(now, options, context);
        return action == ShiftGestureAction.None ? [] : [action];
    }

    /// <summary>
    /// Отбрасывает незавершённый жест и ожидающее нажатие. Проверка монотонности времени
    /// не зависит от сброса контекста редактирования.
    /// </summary>
    public void Reset()
    {
        held = HeldShift.None;
        PendingTapDeadline = null;
        cycleDisqualified = false;
        suppressBareTap = false;
        chordStarted = false;
        chordEligible = false;
    }

    private bool AcceptTimestamp(TimeSpan now)
    {
        if (lastTimestamp > now)
            return false;
        lastTimestamp = now;
        return true;
    }

    private ShiftGestureAction ProcessEvent(ShiftGestureEvent input, TimeSpan now,
        ShiftGestureOptions options, ShiftGestureContext context)
    {
        if (held != HeldShift.None &&
             (input.HasDisqualifyingModifier || input.Kind == ShiftGestureEventKind.OtherModifier))
            cycleDisqualified = true;

        switch (input.Kind)
        {
            case ShiftGestureEventKind.KeyPressed:
                cycleDisqualified = true;
                PendingTapDeadline = null;
                break;
            case ShiftGestureEventKind.SuppressBareTap:
                suppressBareTap = true;
                break;
            case ShiftGestureEventKind.OtherModifier:
                break;
            case ShiftGestureEventKind.LeftShiftDown:
                PressShift(HeldShift.Left, input.HasDisqualifyingModifier, now, options, context);
                break;
            case ShiftGestureEventKind.RightShiftDown:
                PressShift(HeldShift.Right, input.HasDisqualifyingModifier, now, options, context);
                break;
            case ShiftGestureEventKind.LeftShiftUp:
                return ReleaseShift(HeldShift.Left, now, options, context);
            case ShiftGestureEventKind.RightShiftUp:
                return ReleaseShift(HeldShift.Right, now, options, context);
            default:
                throw new ArgumentOutOfRangeException(nameof(input));
        }

        return ShiftGestureAction.None;
    }

    private void PressShift(HeldShift side, bool hasModifier, TimeSpan now,
        ShiftGestureOptions options, ShiftGestureContext context)
    {
        if ((held & side) != 0)
            return; // Повторное событие нажатия не продлевает срок удержания или сочетания клавиш.

        if (held == HeldShift.None)
        {
            firstShiftDownAt = now;
            cycleDisqualified = hasModifier;
            suppressBareTap = false;
            chordStarted = false;
            chordEligible = false;
        }
        else
        {
            // Перекрывающиеся нажатия образуют цикл сочетания клавиш, даже если оно недопустимо. Их
            // отпускания не могут считаться двумя независимыми одиночными нажатиями.
            PendingTapDeadline = null;
            chordEligible = !chordStarted && !cycleDisqualified &&
                now - firstShiftDownAt <= ChordWindow && options.SplitShiftEnabled &&
                !HotkeysBlocked(now, context);
            chordStarted = true;
        }

        held |= side;
    }

    private ShiftGestureAction ReleaseShift(HeldShift side, TimeSpan now,
        ShiftGestureOptions options, ShiftGestureContext context)
    {
        if ((held & side) == 0)
            return ShiftGestureAction.None;

        held &= ~side;
        if (held != HeldShift.None)
            return ShiftGestureAction.None;

        if (chordStarted)
        {
            bool toggle = chordEligible && !cycleDisqualified &&
                options.SplitShiftEnabled && !HotkeysBlocked(now, context);
            return toggle ? ShiftGestureAction.ToggleAutoSwitch : ShiftGestureAction.None;
        }

        if (cycleDisqualified || suppressBareTap || now - firstShiftDownAt >= MaxTapHold)
            return ShiftGestureAction.None;

        return RegisterTap(now, options, context);
    }

    private ShiftGestureAction RegisterTap(TimeSpan now, ShiftGestureOptions options, ShiftGestureContext context)
    {
        if (options.DoubleShiftEnabled)
        {
            if (PendingTapDeadline is not null)
            {
                PendingTapDeadline = null;
                return ResolveDoubleShift(now, context);
            }

            PendingTapDeadline = now + DoubleTapWindow;
            return ShiftGestureAction.None;
        }

        PendingTapDeadline = null;
        return options.SingleShiftEnabled ? ResolveLayoutSwitch(now, context) : ShiftGestureAction.None;
    }

    private ShiftGestureAction ExpireTap(TimeSpan now, ShiftGestureOptions options, ShiftGestureContext context)
    {
        if (PendingTapDeadline is not { } deadline || now < deadline)
            return ShiftGestureAction.None;

        PendingTapDeadline = null;
        return options.SingleShiftEnabled ? ResolveLayoutSwitch(now, context) : ShiftGestureAction.None;
    }

    private bool HotkeysBlocked(TimeSpan now, ShiftGestureContext context) =>
        context.ProfileBlocksHotkeys || gameMode.IsActiveForFrontmost(now);

    private ShiftGestureAction ResolveLayoutSwitch(TimeSpan now, ShiftGestureContext context) =>
        !context.IsCorrectionPaused && !HotkeysBlocked(now, context) && context.CanSwitchLayout
            ? ShiftGestureAction.SwitchLayout
            : ShiftGestureAction.None;

    private ShiftGestureAction ResolveDoubleShift(TimeSpan now, ShiftGestureContext context)
    {
        if (context.IsCorrectionPaused || context.ProfileBlocksHotkeys)
            return ShiftGestureAction.None;

        if (gameMode.IsActiveForFrontmost(now) && !gameMode.NoteDoubleShiftWhileActive(now))
            return ShiftGestureAction.DoubleShiftBlockedByGame;

        // Отпускание в игре доступно даже в приложении без редактирования. Фактическое ручное преобразование
        // должно отдельно удовлетворять контракту явного контекста Task 4.
        return context.EditingContext?.CanEdit == true
            ? ShiftGestureAction.ConvertText
            : ShiftGestureAction.None;
    }
}
