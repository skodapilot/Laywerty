using System.Collections.Immutable;
using Laywerty.Core;
using Laywerty.Core.Correction;
using Laywerty.Core.Detection;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;
using Laywerty.Windows.Layouts;

namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Управляет автоматом состояний фоновой обработки ввода: классифицирует каждое преобразованное событие
/// клавиатуры, накапливает слово ограниченной длины и применяет исправление раскладки или слова только при
/// безопасном и уверенном решении для определённой активной пары раскладок. Весь нативный доступ скрыт за
/// <see cref="ISystemInputPlatform"/>; каждое решение принимается синхронно в отдельном обработчике, читающем
/// ограниченный канал событий перехвата. Поэтому низкоуровневый перехват не блокируется, а защита от
/// повторного входа не требуется.
/// </summary>
public sealed class SystemInputCoordinator
{
    private readonly ISystemInputPlatform platform;
    private readonly WindowsLayoutService layouts;
    private volatile SystemInputSnapshot snapshot;
    private readonly TimeProvider clock;
    private readonly long clockOrigin;
    private readonly ShiftGestureState gestures;
    private readonly SystemInputEventClassifier classifier = new();
    private readonly ShiftGestureEventClassifier gestureClassifier = new();
    private readonly KeyboardWordBuffer buffer = new();
    private readonly SentenceStartTracker sentenceStart = new();
    private bool checkInputStart = true;

    private bool active;
    private bool waitingForInputBoundary;
    private static readonly TimeSpan LearningRetention = TimeSpan.FromSeconds(15);
    private ForegroundContext? tracked;
    private LayoutDescriptor? currentLayout;
    private LayoutDescriptor? alternativeLayout;
    private string[]? resolvedLayoutIds;
    private string? expectedCorrectionLayoutId;
    private int revision;
    private int bufferRevision;
    private Language? previousLanguage;
    private Language? previousWordEvidence;
    // Язык последнего словарного слова фразы сохраняется при ручной смене раскладки в том же поле.
    private Language? phraseLanguage;
    private string? pendingShortWord;
    private string pendingShortGap = "";
    private bool pendingShortSentenceStart;
    private bool pendingRussianComma;
    private bool wordContinuous;
    private bool learningWordStartKnown;
    private bool hasFeedbackContext;
    private PendingLearningCorrection? pendingLearning;
    private long learningGeneration;
    private long observedLearningGeneration;

    private sealed record PendingLearningCorrection(LayoutCandidate Original, LayoutCandidate Corrected,
        ForegroundContext Focus, string OriginalLayoutId, string CorrectedLayoutId, bool AfterSpace, TimeSpan At)
    {
        public int Removed { get; set; }
        public int Retyped { get; set; }
        public int DeleteLength => Corrected.Text.Length + (AfterSpace ? 1 : 0);
    }

    public SystemInputCoordinator(ISystemInputPlatform platform, WindowsLayoutService layouts,
        SystemInputSnapshot snapshot, TimeProvider? clock = null)
    {
        this.platform = platform ?? throw new ArgumentNullException(nameof(platform));
        this.layouts = layouts ?? throw new ArgumentNullException(nameof(layouts));
        this.snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        this.clock = clock ?? TimeProvider.System;
        clockOrigin = this.clock.GetTimestamp();
        gestures = new(new GameModePolicy(snapshot.Settings.GameModeDeniedApps) { IsEnabled = false });
    }

    /// <summary>Публикует входные данные для использования с следующего события.</summary>
    public void UpdateSnapshot(SystemInputSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (this.snapshot.Settings.IsLearningEnabled != snapshot.Settings.IsLearningEnabled)
            Interlocked.Increment(ref learningGeneration);
        this.snapshot = snapshot;
    }

    /// <summary>Монотонное прошедшее время с момента создания, взятое из имитированного часов.</summary>
    private TimeSpan Elapsed => clock.GetElapsedTime(clockOrigin);

    /// <summary>Отслеживание активировано и <see cref="OnEvent"/> работает.</summary>
    public bool IsActive => active;

    /// <summary>Срабатывает на рабочем потоке после прохождения проверки отказа для двойного нажатия
    /// Shift.</summary>
    public event EventHandler? ToggleAutoSwitchRequested;

    /// <summary>Срабатывает на рабочем потоке после записи статистики фоновой операцией.</summary>
    public event EventHandler? StatisticsChanged;

    internal Func<BackgroundLearningFeedback, bool>? LearningSink { get; set; }
    internal Func<long, bool>? HasNewerInput { get; set; }

    /// <summary>
    /// Буфер текущего слова, управляемый координатором.
    /// </summary>
    public KeyboardWordBuffer Buffer => buffer;

    /// <summary>
    /// Последний языковой контекст, переданный для принятия решения (доступен тестам). Равен null до первой
    /// коррекции и сбрасывается до null при изменении отслеживаемого идентификатора активного окна.
    /// </summary>
    internal Language? PreviousLanguage => previousLanguage;

    /// <summary>Активирует отслеживание из чистого состояния. Идемпотентно.</summary>
    public void Start()
    {
        if (active)
            return;
        Reset();
        active = true;
    }

    /// <summary>Отключает отслеживание и возвращает чистое состояние.</summary>
    public void Stop()
    {
        active = false;
        Reset();
    }

    internal void OnInputGap()
    {
        Reset();
        waitingForInputBoundary = true;
    }

    /// <summary>
    /// Обрабатывает событие клавиатуры. Текст из целевого окна считывается только для двойного Shift.
    /// </summary>
    public void OnEvent(SystemInputEvent e)
    {
        if (!active || (e.IsInjected && e.IsOwnCorrection))
            return;

        if (waitingForInputBoundary)
        {
            // После пропуска события остаток слова нельзя отличить от нового слова.
            if (classifier.Classify(e) != SystemInputAction.Boundary)
                return;
            waitingForInputBoundary = false;
        }

        var inputs = snapshot;
        if (!inputs.Settings.IsShortWordCorrectionEnabled || !inputs.Settings.IsAutoSwitchEnabled)
        {
            pendingShortWord = null;
            pendingShortGap = "";
            pendingRussianComma = false;
        }
        ObserveLearningConsent();
        if (!inputs.Settings.IsLearningEnabled || e.IsInjected || e.IsPointerAction)
            ResetLearningFeedback();
        if (e.IsPointerAction)
        {
            gestures.Reset();
            ResetShortContext();
            phraseLanguage = null;
            learningWordStartKnown = false;
            expectedCorrectionLayoutId = null;
            buffer.Clear();
            sentenceStart.Reset();
            checkInputStart = true;
            revision++;
            return;
        }

        if (e.IsDown && !e.IsInjected && e.VirtualKey == 0x5A && e.Control && !e.Shift && !e.Alt && !e.Win)
            ConfirmCorrectionUndo(inputs.Settings);

        // Переходы Shift обрабатываются относительно текущего отслеживаемого активного окна. Сначала повторно
        // проверяется идентификатор, чтобы нажатие из одного окна не стало частью ожидающего двойного нажатия
        // другого окна. (Буквенные события KeyPressed исключены: обработка слова уже проверяет контекст через
        // AcquireContext.)
        bool shiftKey = e.VirtualKey is 0xA0 or 0xA1;
        if (shiftKey && !RefreshGestureTarget(inputs.Settings, e.HookShiftTarget))
            return;

        var gesture = gestureClassifier.Classify(e);
        if (gesture is not null)
            DispatchGestures(gestures.Process(gesture.Value,
                e.HookTimestamp is { } timestamp ? clock.GetElapsedTime(clockOrigin, timestamp) : Elapsed,
                BuildGestureOptions(inputs.Settings), BuildGestureContext(inputs.Settings)), inputs, e.HookTimestamp);

        // Клавиши Shift — это только жесты: их собственное нажатие не должно отклонять буфер слова.
        if (shiftKey)
            return;

        switch (classifier.Classify(e, inputs.Settings.IsStructuredCorrectionEnabled &&
            inputs.Settings.IsAutoSwitchEnabled))
        {
            // Внедренные события и отпускание клавиш, а также чистые ctrl/alt комбинации — шум,
            // прерывающий любой поток ввода: продвигаем ревизию, но оставляем буфер.
            case SystemInputAction.Pass:
            case SystemInputAction.Chord:
                if (e.IsDown)
                    ResetShortContext();
                if (e.IsInjected)
                    learningWordStartKnown = false;
                sentenceStart.Reset();
                revision++;
                return;

            case SystemInputAction.CaseModifier:
                return;

            // Delete удаляет текст справа от курсора, слово слева остаётся прежним.
            case SystemInputAction.Reset when e.VirtualKey == 0x2E:
                ResetLearningFeedback();
                return;

            // Случайный модификатор, клавиша навигации/неизвестная клавиша или нажатие с удержанием
            // модификатора отменяют слово.
            case SystemInputAction.Reject:
            case SystemInputAction.Reset:
            case SystemInputAction.LayoutModifier:
                bool windowsLayoutShortcut = e.Win && (e.VirtualKey is 0x5B or 0x5C || e.Space);
                bool controlOrAlt = e.VirtualKey is 0xA2 or 0xA3 or 0xA4 or 0xA5;
                bool atWordStart = buffer.AfterSpace || (!buffer.Rejected && buffer.IsEmpty);
                ResetShortContext();
                if (!controlOrAlt && !windowsLayoutShortcut)
                    phraseLanguage = null;
                if (pendingLearning is not { } pending || pending.Removed != pending.DeleteLength ||
                    pending.Retyped != 0 || !windowsLayoutShortcut)
                    ResetLearningFeedback();
                learningWordStartKnown = false;
                expectedCorrectionLayoutId = null;
                sentenceStart.Reset();
                // Смена раскладки не сдвигает курсор и может быть замечена до событий сочетания.
                if ((controlOrAlt || windowsLayoutShortcut) && atWordStart ||
                    e.Enter && !e.Control && !e.Alt && !e.Win)
                    buffer.Clear();
                else if (!e.Alt && !e.Win && e.VirtualKey is >= 0x21 and <= 0x28)
                    // Двойной Shift может заменить новый ввод, хотя начало слова под курсором неизвестно.
                    buffer.RestartUnknown();
                else
                    buffer.Reject();
                checkInputStart = true;
                revision++;
                return;

            case SystemInputAction.Backspace:
                ResetShortContext();
                if (!AcquireContext(inputs.Settings))
                    return;
                bool removedCorrection = ObserveCorrectionDeletion();
                if (buffer.AfterSpace || buffer.IsEmpty)
                    sentenceStart.Reset();
                buffer.Backspace();
                if (removedCorrection)
                    buffer.Clear();
                if (buffer.Rejected)
                    sentenceStart.Reset();
                bufferRevision = revision;
                return;

            case SystemInputAction.Boundary:
                if (!AcquireContext(inputs.Settings))
                    return;
                buffer.Boundary();
                if (buffer.AfterSpace)
                {
                    bool capitalize = sentenceStart.ConsumeForWord();
                    bool retyped = ConfirmCorrectionRetype(inputs.Settings);
                    if (!retyped && inputs.Settings.IsAutoSwitchEnabled)
                        TryDecide(inputs, e.HookTimestamp, boundary: true, capitalizeSentenceStart: capitalize);
                    if (buffer.AfterSpace && !buffer.Rejected)
                    {
                        sentenceStart.ObserveBoundary(buffer.Word);
                        sentenceStart.ObserveEmptyBoundary(isGap: true, leadHasDigit: false);
                    }
                    checkInputStart = false;
                }
                else
                {
                    ResetShortContext();
                    ResetLearningFeedback();
                }
                learningWordStartKnown = true;
                return;

            case SystemInputAction.Text:
                if (e.Text is not { } ch)
                    return;
                if (!AcquireContext(inputs.Settings))
                    return;
                bool retyping = ObserveCorrectionRetype(ch);
                if (buffer.Rejected && checkInputStart && inputs.Settings.IsSmartCaseEnabled)
                {
                    if (char.IsLetter(ch) && tracked is { } start &&
                        platform.IsAtInputStart(start, 1, allowBeforeLastCharacter: true))
                        buffer.Clear();
                    else
                        checkInputStart = false;
                }
                // Исправление разделителей в числе не зависит от текста слева от курсора.
                if (buffer.Rejected && char.IsAsciiDigit(ch) && inputs.Settings.IsNumericCorrectionEnabled)
                    buffer.RestartUnknown();
                if (buffer.AfterSpace || (!buffer.Rejected && buffer.IsEmpty))
                    wordContinuous = true;
                buffer.Append(ch);
                if (buffer.Rejected)
                {
                    ResetShortContext();
                    sentenceStart.Reset();
                }
                bufferRevision = revision;
                if (!retyping && inputs.Settings.IsInstantCorrectionEnabled && inputs.Settings.IsAutoSwitchEnabled)
                    TryDecide(inputs, e.HookTimestamp, boundary: false, capitalizeSentenceStart: sentenceStart.ShouldCapitalizeNextWord);
                return;
        }
    }

    /// <summary>
    /// Управляет истечением времени для машины состояний жестов Shift, запуская ожидающий
    /// единичный переход по двойному нажатию после того, как окно двойного тапа истекло без последующего.
    /// Вызывается хостом при работе с каналом событий, когда он простаивает дольше времени ожидания.
    /// </summary>
    public void AdvanceGestures() => AdvanceGestures(clock.GetTimestamp());

    internal TimeSpan? TimeUntilMaintenance()
    {
        TimeSpan? deadline = gestures.PendingTapDeadline;
        if (pendingLearning is { } pending && (deadline is null || pending.At + LearningRetention < deadline))
            deadline = pending.At + LearningRetention;
        if (deadline is not { } target)
            return null;
        var remaining = target - Elapsed;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    internal void AdvanceGestures(long timestamp)
    {
        if (!active)
            return;
        var inputs = snapshot;
        ObserveLearningConsent();
        var now = clock.GetElapsedTime(clockOrigin, timestamp);
        if (pendingLearning is { } pending && now - pending.At >= LearningRetention)
            ResetLearningFeedback();
        if (gestures.PendingTapDeadline <= now && RefreshGestureTarget(inputs.Settings))
            DispatchGestures(gestures.AdvanceTime(now,
                BuildGestureOptions(inputs.Settings), BuildGestureContext(inputs.Settings)), inputs);
    }

    /// <summary>
    /// Отбрасывает ожидающее нажатие или удерживаемое сочетание, если отслеживаемое активное окно изменилось
    /// либо его больше нельзя определить. Это исключает обработку жеста из одного окна в другом. Аналог
    /// сброса при изменении идентификатора в <see cref="AcquireContext"/> для обработчика таймера.
    /// </summary>
    private bool RefreshGestureTarget(SwitcherSettings settings,
        (nint Window, nint FocusWindow)? observedTarget = null)
    {
        if (platform.GetForegroundContext() is not { } current)
        {
            ResetShortContext();
            ResetLearningFeedback();
            learningWordStartKnown = false;
            expectedCorrectionLayoutId = null;
            gestures.Reset();
            return false;
        }

        if (tracked is not { } prior || !IsSameIdentity(prior, current))
            AdoptContext(current, settings);
        if (observedTarget is null || observedTarget.Value == (current.Window, current.FocusWindow))
            return true;
        gestures.Reset();
        return false;
    }

    /// <summary>
    /// Принимает новый идентификатор активного окна: слово в буфере, определённая пара раскладок, языковой
    /// контекст и текущий жест сбрасываются, кроме слова и языкового контекста при подтверждении
    /// собственной смены раскладки в том же поле.
    /// </summary>
    private void AdoptContext(ForegroundContext current, SwitcherSettings settings)
    {
        // После собственной смены раскладки слово остаётся доступно для продолжения и обратной связи.
        bool keepWord = expectedCorrectionLayoutId is { } expectedLayout &&
            tracked is { } prior && IsSameFocus(prior, current) &&
            revision == bufferRevision && !IsDeclined(current, settings) &&
            layouts.ResolveLayout(current.LayoutHandle)?.Id == expectedLayout;
        if (!keepWord && !IsPendingLearningContext(current, settings))
            ResetLearningFeedback();
        if (tracked is not { } focused || !IsSameFocus(focused, current))
            phraseLanguage = null;
        expectedCorrectionLayoutId = null;
        tracked = current;
        currentLayout = alternativeLayout = null;
        revision++;
        gestures.Reset();
        if (keepWord)
        {
            bufferRevision = revision;
            return;
        }

        learningWordStartKnown = false;
        previousLanguage = null;
        ResetShortContext();
        buffer.Clear();
        sentenceStart.Reset();
        checkInputStart = true;
    }

    /// <summary>Создает настройки жестов Shift из активных флагов настроек.</summary>
    private static ShiftGestureOptions BuildGestureOptions(SwitcherSettings settings) => new(
        settings.IsSingleShiftEnabled,
        settings.IsDoubleShiftEnabled,
        settings.IsSplitShiftEnabled);

    /// <summary>
    /// Разрешает двойной Shift и без отслеживаемого слова: выделение проверяется после завершения жеста.
    /// </summary>
    private ShiftGestureContext BuildGestureContext(SwitcherSettings settings)
    {
        bool canSwitch = tracked is { } activeContext && EnsurePairResolved(activeContext, settings);
        EditContext? editingContext = canSwitch && tracked is { } target
            ? new EditContext($"{target.Window}:{target.ProcessId}:{target.FocusWindow}:{target.LayoutHandle}",
                revision, IsEditable: true, IsProtected: false)
            : null;
        return new ShiftGestureContext(editingContext, canSwitch,
            ProfileBlocksHotkeys: false, IsCorrectionPaused: false);
    }

    /// <summary>Выполняет действия, определенные машиной состояний жестов Shift.</summary>
    private void DispatchGestures(ImmutableArray<ShiftGestureAction> actions, SystemInputSnapshot inputs,
        long? hookTimestamp = null)
    {
        foreach (var action in actions)
        {
            switch (action)
            {
                case ShiftGestureAction.SwitchLayout:
                    if (!AcquireContext(inputs.Settings))
                        return;
                    var alt = alternativeLayout!.Id;
                    if (alt is null)
                        return;
                    if (platform.TrySwitchLayout(alt))
                    {
                        inputs.Settings.Statistics.RecordShiftSwitch();
                        Invalidate();
                        StatisticsChanged?.Invoke(this, EventArgs.Empty);
                    }
                    break;

                case ShiftGestureAction.ConvertText:
                {
                    bool CanApply() => hookTimestamp is not { } timestamp || HasNewerInput?.Invoke(timestamp) != true;
                    ResetShortContext();
                    if (!CanApply() || tracked is not { } gestureTarget || !AcquireContext(inputs.Settings) ||
                        tracked is not { } currentTarget || !IsSameIdentity(gestureTarget, currentTarget))
                        return;
                    if (HandleSelectionConversion(currentTarget, inputs.Settings, CanApply))
                        return;
                    if (buffer.IsEmpty || buffer.Rejected)
                        return;
                    var correction = inputs.Decision.EvaluateManual(
                        buffer.Word, currentLayout!, alternativeLayout!, previousLanguage);
                    if (correction is not { } manual)
                        return;
                    bool learnManual = !buffer.StartUnknown && !manual.IsStructured &&
                        inputs.Settings.IsLearningEnabled && LearningSink is not null &&
                        tracked is { } manualContext && platform.CanLearn(manualContext);
                    if (tracked is not { } manualTarget || platform.GetForegroundContext() is not { } verifiedManual ||
                        !IsSameIdentity(manualTarget, verifiedManual) || IsDeclined(verifiedManual, inputs.Settings))
                        return;
                    var plan = SystemInputPlan.For(buffer.Word, prefixLength: 0, buffer.AfterSpace, manual);
                    if (platform.TryApplyGuardedInput(verifiedManual, plan,
                        manual.SwitchLayout ? manual.TargetLayoutId : null, CanApply))
                    {
                        if (learnManual && currentLayout!.Language is { } source &&
                            alternativeLayout!.Language is { } target)
                        {
                            hasFeedbackContext = LearningSink?.Invoke(new(BackgroundLearningKind.ManualCorrection,
                                new(buffer.Word, source), new(manual.Replacement, target))) == true;
                            pendingLearning = null;
                        }
                        else
                            ResetLearningFeedback();
                        buffer.Replace(manual.Replacement, automatic: false);
                        if (hasFeedbackContext)
                        {
                            expectedCorrectionLayoutId = manual.TargetLayoutId;
                            bufferRevision = revision;
                        }
                        inputs.Settings.Statistics.RecordOptionSwitch();
                        if (manual.SwitchLayout)
                            previousLanguage = alternativeLayout!.Language;
                        currentLayout = null;
                        alternativeLayout = null;
                        StatisticsChanged?.Invoke(this, EventArgs.Empty);
                    }
                    else
                        ResetLearningFeedback();
                    break;
                }

                case ShiftGestureAction.ToggleAutoSwitch:
                    if (!AcquireContext(inputs.Settings))
                        return;
                    ToggleAutoSwitchRequested?.Invoke(this, EventArgs.Empty);
                    break;

                case ShiftGestureAction.None:
                case ShiftGestureAction.DoubleShiftBlockedByGame:
                    break;
            }
        }
    }

    private bool HandleSelectionConversion(ForegroundContext context, SwitcherSettings settings, Func<bool> canApply)
    {
        string source = currentLayout!.Id!;
        string target = alternativeLayout!.Id!;
        var result = platform.ConvertSelection(context, target,
            text => LayoutProjection.ConvertSelection(source, target, text), canApply);
        if (result is SelectionConversionResult.Unavailable or SelectionConversionResult.NoSelection)
            return false;
        if (result == SelectionConversionResult.SelectionUncertain)
            return true;

        ResetLearningFeedback();
        Invalidate();
        previousLanguage = phraseLanguage = null;
        if (result == SelectionConversionResult.Converted)
        {
            settings.Statistics.RecordOptionSwitch();
            StatisticsChanged?.Invoke(this, EventArgs.Empty);
        }
        return true;
    }

    /// <summary>Удаляет пару разрешённых раскладок и очищает буфер слов.</summary>
    private void Invalidate()
    {
        ResetShortContext();
        if (pendingLearning is not { } pending || pending.Removed != pending.DeleteLength || pending.Retyped != 0)
            ResetLearningFeedback();
        learningWordStartKnown = false;
        expectedCorrectionLayoutId = null;
        currentLayout = null;
        alternativeLayout = null;
        buffer.Clear();
        sentenceStart.Reset();
        checkInputStart = true;
    }

    /// <summary>
    /// Перечитывает передний план до изменения слова. Null или изменение
    /// идентичности сбрасывает буфер и увеличивает ревизию; отказанный контекст
    /// отклоняет буфер. Возвращает, может ли продолжиться модификация.
    /// </summary>
    private bool AcquireContext(SwitcherSettings settings)
    {
        var context = platform.GetForegroundContext();
        if (context is not { } current)
        {
            ResetShortContext();
            phraseLanguage = null;
            ResetLearningFeedback();
            learningWordStartKnown = false;
            expectedCorrectionLayoutId = null;
            buffer.Reject();
            sentenceStart.Reset();
            revision++;
            return false;
        }

        if (tracked is not { } prior || !IsSameIdentity(prior, current))
            AdoptContext(current, settings);

        if (IsDeclined(current, settings) || !EnsurePairResolved(current, settings))
        {
            ResetShortContext();
            phraseLanguage = null;
            ResetLearningFeedback();
            learningWordStartKnown = false;
            expectedCorrectionLayoutId = null;
            buffer.Reject();
            sentenceStart.Reset();
            revision++;
            return false;
        }

        tracked = current;
        expectedCorrectionLayoutId = null;
        return true;
    }

    /// <summary>
    /// Принимает решение на границе слова или в режиме мгновенной коррекции и при результате коррекции,
    /// отличном от null, повторно проверяет контекст и ревизию непосредственно перед подстановкой.
    /// </summary>
    private void TryDecide(SystemInputSnapshot inputs, long? hookTimestamp, bool boundary, bool capitalizeSentenceStart = false)
    {
        var context = platform.GetForegroundContext();
        if (context is not { } current || tracked is not { } prior ||
            !IsSameIdentity(prior, current) || revision != bufferRevision)
        {
            ResetShortContext();
            phraseLanguage = null;
            ResetLearningFeedback();
            learningWordStartKnown = false;
            buffer.Reject();
            sentenceStart.Reset();
            return;
        }

        if (!EnsurePairResolved(current, inputs.Settings))
        {
            ResetShortContext();
            phraseLanguage = null;
            ResetLearningFeedback();
            learningWordStartKnown = false;
            buffer.Reject();
            sentenceStart.Reset();
            return;
        }

        var currentDescriptor = currentLayout!;
        var alternativeDescriptor = alternativeLayout!;

        if (boundary && checkInputStart && !capitalizeSentenceStart && inputs.Settings.IsSmartCaseEnabled)
            capitalizeSentenceStart = platform.IsAtInputStart(current, buffer.Word.Length + 1, allowBeforeLastCharacter: true);

        string word = buffer.Word;
        if (buffer.StartUnknown)
        {
            // Без начала слова допустимы только исправления, которым не нужен текст слева.
            CorrectedWord? numeric = inputs.Settings.IsNumericCorrectionEnabled &&
                StructuredTokenCorrection.NumericReplacement(word, currentDescriptor, alternativeDescriptor,
                    terminal: boundary) is { } number
                ? new CorrectedWord(number, currentDescriptor.Id, false, false) { IsStructured = true }
                : null;
            if (numeric is null)
            {
                if (boundary)
                {
                    pendingShortWord = null;
                    pendingShortGap = "";
                    pendingRussianComma = false;
                    previousWordEvidence = null;
                }
                return;
            }
            ApplyCorrection(inputs, current, currentDescriptor, alternativeDescriptor, numeric.Value, boundary,
                capitalizeSentenceStart, word, hookTimestamp);
            return;
        }
        bool neutral = (boundary || pendingShortWord is not null) &&
            inputs.Decision.IsNeutralToken(word, currentDescriptor, alternativeDescriptor);
        CorrectedWord? correction = boundary && wordContinuous && pendingRussianComma
            ? inputs.Decision.EvaluateRussianCommaContinuation(word, currentDescriptor, alternativeDescriptor)
            : null;
        correction ??= boundary && wordContinuous && buffer.Automatic && phraseLanguage == Language.Russian
            ? inputs.Decision.EvaluateSentencePeriod(word, buffer.Before, currentDescriptor, alternativeDescriptor)
            : null;
        correction ??= pendingShortWord is { } pending && wordContinuous && !neutral
            ? inputs.Decision.EvaluateShortPair(pending, word, currentDescriptor, alternativeDescriptor,
                boundary, pendingShortSentenceStart, pendingShortGap)
            : null;
        correction ??= boundary
            ? inputs.Decision.EvaluateBoundary(word, currentDescriptor, alternativeDescriptor, previousLanguage,
                capitalizeSentenceStart, previousWordEvidence)
            : inputs.Decision.EvaluateInstant(word, currentDescriptor, alternativeDescriptor, previousLanguage,
                word.Length, capitalizeSentenceStart);
        if (correction is null && boundary && pendingShortWord is { } beforeTerm && wordContinuous)
            correction = inputs.Decision.EvaluateShortBeforeTerm(beforeTerm, pendingShortGap, word,
                currentDescriptor, alternativeDescriptor, phraseLanguage, pendingShortSentenceStart);

        if (correction is not { } corrected)
        {
            if (boundary)
            {
                pendingRussianComma = wordContinuous &&
                    inputs.Decision.CanDeferRussianComma(word, currentDescriptor, alternativeDescriptor, phraseLanguage);
                // Число или общепринятое латинское обозначение между словами не определяет язык фразы.
                if (pendingShortWord is not null && wordContinuous && pendingShortGap.Length == 0 &&
                    SystemInputDecision.IsShortContextGap(word))
                {
                    pendingShortGap = word + " ";
                    previousWordEvidence = null;
                    return;
                }
                ObservePhrase(inputs.Decision, word, currentDescriptor);
                pendingShortWord = wordContinuous &&
                    inputs.Decision.ShortAlternative(word, currentDescriptor, alternativeDescriptor) is not null
                    ? word : null;
                pendingShortGap = "";
                pendingShortSentenceStart = capitalizeSentenceStart;
                previousWordEvidence = neutral || !wordContinuous ? null :
                    inputs.Decision.WordEvidence(word, currentDescriptor);
                if (inputs.Settings.IsLearningEnabled && LearningSink is not null &&
                    !neutral && pendingShortWord is null && !buffer.Automatic && pendingLearning is null &&
                    (learningWordStartKnown || platform.IsAtInputStart(current, buffer.Word.Length + 1,
                        allowBeforeLastCharacter: true)) &&
                    LayoutProjection.TryConvertText(currentDescriptor.Id!, alternativeDescriptor.Id!,
                        buffer.Word, out string? alternativeWord) && alternativeWord is not null &&
                    platform.CanLearn(current))
                {
                    LearningSink?.Invoke(new(BackgroundLearningKind.CompletedWord,
                        new(buffer.Word, currentDescriptor.Language!.Value),
                        new(alternativeWord, alternativeDescriptor.Language!.Value)));
                }
                if (!neutral)
                    previousLanguage = currentDescriptor.Language;
            }
            return;
        }

        ApplyCorrection(inputs, current, currentDescriptor, alternativeDescriptor, corrected, boundary,
            capitalizeSentenceStart, word, hookTimestamp);
    }

    /// <summary>Повторно проверяет контекст, подставляет исправление и обновляет состояние после него.</summary>
    private void ApplyCorrection(SystemInputSnapshot inputs, ForegroundContext current,
        LayoutDescriptor currentDescriptor, LayoutDescriptor alternativeDescriptor, CorrectedWord corrected,
        bool boundary, bool capitalizeSentenceStart, string word, long? hookTimestamp)
    {
        bool IsStale() => hookTimestamp is { } timestamp && HasNewerInput?.Invoke(timestamp) == true;
        if (IsStale() || corrected.IsStructured && !wordContinuous)
            return;

        if (!boundary && checkInputStart && !capitalizeSentenceStart && corrected.SwitchLayout &&
            !corrected.IsStructured && corrected.PrefixLength == 0 &&
            inputs.Settings.IsSmartCaseEnabled && platform.IsAtInputStart(current, word.Length))
            corrected = corrected with
            {
                Replacement = inputs.Decision.CapitalizeSentence(corrected.Replacement, capitalizeSentenceStart: true)
            };

        bool learnCorrection = !corrected.IsStructured && corrected.PrefixLength == 0 &&
            inputs.Settings.IsLearningEnabled && LearningSink is not null &&
            !string.Equals(word, corrected.Replacement, StringComparison.OrdinalIgnoreCase) &&
            platform.CanLearn(current);
        if (platform.GetForegroundContext() is not { } verified ||
            !IsSameIdentity(current, verified) || IsDeclined(verified, inputs.Settings))
        {
            ResetShortContext();
            phraseLanguage = null;
            ResetLearningFeedback();
            learningWordStartKnown = false;
            buffer.Reject();
            sentenceStart.Reset();
            return;
        }

        var plan = SystemInputPlan.For(word, corrected.PrefixLength, buffer.AfterSpace, corrected);
        bool skippedStaleInput = false;
        if (!platform.TryApplyGuardedInput(verified, plan, plan.SwitchLayout ? corrected.TargetLayoutId : null,
                () => !(skippedStaleInput = IsStale())))
        {
            if (skippedStaleInput)
                return;
            ResetShortContext();
            phraseLanguage = null;
            ResetLearningFeedback();
            learningWordStartKnown = false;
            buffer.Reject();
            sentenceStart.Reset();
            return;
        }

        if (learnCorrection)
        {
            var original = new LayoutCandidate(word, currentDescriptor.Language!.Value);
            var replacement = new LayoutCandidate(corrected.Replacement,
                corrected.SwitchLayout ? alternativeDescriptor.Language!.Value : currentDescriptor.Language!.Value);
            pendingLearning = new(original, replacement, current, currentDescriptor.Id!,
                corrected.TargetLayoutId!, buffer.AfterSpace, Elapsed);
            hasFeedbackContext = LearningSink?.Invoke(new(BackgroundLearningKind.AutomaticCorrection,
                original, replacement, corrected.WasLearned)) == true;
            if (!hasFeedbackContext)
                pendingLearning = null;
        }
        else
            ResetLearningFeedback();
        pendingShortWord = null;
        pendingShortGap = "";
        pendingRussianComma = false;
        buffer.Replace(corrected.LastWord ?? corrected.Replacement, automatic: !boundary);
        if (boundary)
            ObservePhrase(inputs.Decision, buffer.Word,
                corrected.SwitchLayout ? alternativeDescriptor : currentDescriptor);
        expectedCorrectionLayoutId = corrected.SwitchLayout &&
            (!boundary || pendingLearning is not null || corrected.IsStructured || corrected.PrefixLength > 0)
            ? corrected.TargetLayoutId : null;
        if (corrected.SwitchLayout)
        {
            inputs.Settings.Statistics.RecordAutoSwitch();
            if (!corrected.IsStructured)
                previousLanguage = alternativeDescriptor.Language;
        }
        else
        {
            inputs.Settings.Statistics.RecordTypoFix();
            if (!corrected.IsStructured)
                previousLanguage = currentDescriptor.Language;
        }
        previousWordEvidence = corrected.IsStructured ? null :
            inputs.Decision.WordEvidence(buffer.Word, corrected.SwitchLayout ? alternativeDescriptor : currentDescriptor);
        StatisticsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Признаки отклонения отслеживаемого контекста, при которых подстановка не
    /// разрешается.</summary>
    private static bool IsDeclined(ForegroundContext context, SwitcherSettings settings) =>
        context.IsSameProcess || context.IsPasswordField || context.IsElevated ||
        (AppIdentity.Normalize(context.ExecutableName) is { } name && settings.GameModeDeniedApps.Contains(name));

    /// <summary>
    /// Разрешает дескриптор раскладки переднего плана до одного из активных пар,
    /// кешируя разрешённые описания для текущего контекста. Возвращает false, когда
    /// пару невозможно разрешить (отсутствующие/неоднозначные активные раскладки,
    /// неизвестный или непривязанный дескриптор или дескриптор вне активной пары).
    /// </summary>
    private bool EnsurePairResolved(ForegroundContext context, SwitcherSettings settings)
    {
        if (currentLayout is not null && alternativeLayout is not null &&
            resolvedLayoutIds!.SequenceEqual(settings.ActiveLayoutIds))
            return true;

        currentLayout = alternativeLayout = null;
        var active = layouts.ResolveActiveLayouts(settings);
        if (active.Count != 2)
            return false;

        var currentDesc = layouts.ResolveLayout(context.LayoutHandle);
        if (currentDesc is null || currentDesc.Id is null)
            return false;

        var current = active.SingleOrDefault(descriptor => descriptor.Id == currentDesc.Id);
        if (current is null)
            return false;

        currentLayout = current;
        alternativeLayout = active.Single(descriptor => descriptor.Id != current.Id);
        resolvedLayoutIds = settings.ActiveLayoutIds;
        return true;
    }

    private static bool IsSameIdentity(ForegroundContext a, ForegroundContext b) =>
        IsSameFocus(a, b) && a.LayoutHandle == b.LayoutHandle;

    private static bool IsSameFocus(ForegroundContext a, ForegroundContext b) =>
        a.Window == b.Window && a.ProcessId == b.ProcessId &&
        a.FocusWindow == b.FocusWindow;

    private bool IsPendingLearningContext(ForegroundContext current, SwitcherSettings settings)
    {
        if (pendingLearning is not { } pending || !settings.IsLearningEnabled ||
            !IsSameFocus(pending.Focus, current) || IsDeclined(current, settings) ||
            Elapsed - pending.At > TimeSpan.FromSeconds(15))
            return false;

        string? layout = layouts.ResolveLayout(current.LayoutHandle)?.Id;
        return layout == pending.CorrectedLayoutId ||
            (pending.Removed == pending.DeleteLength && layout == pending.OriginalLayoutId);
    }

    private void ConfirmCorrectionUndo(SwitcherSettings settings)
    {
        if (pendingLearning is { Removed: 0 } pending &&
            Elapsed - pending.At <= TimeSpan.FromSeconds(8) &&
            platform.GetForegroundContext() is { } current && IsPendingLearningContext(current, settings) &&
            platform.CanLearn(current))
            LearningSink?.Invoke(new(BackgroundLearningKind.RevertedCorrection, pending.Original, pending.Corrected));
        ResetLearningFeedback();
    }

    private bool ObserveCorrectionDeletion()
    {
        if (pendingLearning is not { } pending || pending.Retyped != 0 ||
            pending.Removed == pending.DeleteLength || Elapsed - pending.At > TimeSpan.FromSeconds(15))
        {
            ResetLearningFeedback();
            return false;
        }
        return ++pending.Removed == pending.DeleteLength;
    }

    private bool ObserveCorrectionRetype(char character)
    {
        if (pendingLearning is { } pending && pending.Removed == pending.DeleteLength &&
            pending.Retyped < pending.Original.Text.Length && Elapsed - pending.At <= TimeSpan.FromSeconds(15) &&
            char.ToUpperInvariant(character) == char.ToUpperInvariant(pending.Original.Text[pending.Retyped]))
        {
            pending.Retyped++;
            return true;
        }
        ResetLearningFeedback();
        return false;
    }

    private bool ConfirmCorrectionRetype(SwitcherSettings settings)
    {
        if (pendingLearning is not { } pending)
            return false;
        if (pending.Removed == pending.DeleteLength && pending.Retyped == pending.Original.Text.Length &&
            string.Equals(buffer.Word, pending.Original.Text, StringComparison.OrdinalIgnoreCase) &&
            platform.GetForegroundContext() is { } current && IsPendingLearningContext(current, settings) &&
            platform.CanLearn(current))
        {
            LearningSink?.Invoke(new(BackgroundLearningKind.RevertedCorrection,
                pending.Original, pending.Corrected));
            ResetLearningFeedback();
            return true;
        }
        // Пробел непосредственно после мгновенной коррекции ещё не является посторонней правкой.
        if (pending is { AfterSpace: false, Removed: 0 } &&
            string.Equals(buffer.Word, pending.Corrected.Text, StringComparison.OrdinalIgnoreCase))
            pendingLearning = pending with { AfterSpace = true };
        else
            ResetLearningFeedback();
        return false;
    }

    private void ResetLearningFeedback()
    {
        pendingLearning = null;
        if (hasFeedbackContext)
        {
            hasFeedbackContext = false;
            LearningSink?.Invoke(new(BackgroundLearningKind.Reset));
        }
    }

    private void ObserveLearningConsent()
    {
        long generation = Interlocked.Read(ref learningGeneration);
        if (generation == observedLearningGeneration)
            return;
        observedLearningGeneration = generation;
        ResetLearningFeedback();
        learningWordStartKnown = false;
    }

    private void Reset()
    {
        waitingForInputBoundary = false;
        ResetShortContext();
        ResetLearningFeedback();
        learningWordStartKnown = false;
        buffer.Clear();
        sentenceStart.Reset();
        checkInputStart = true;
        tracked = null;
        currentLayout = alternativeLayout = null;
        expectedCorrectionLayoutId = null;
        revision = 0;
        bufferRevision = 0;
        previousLanguage = null;
        phraseLanguage = null;
        gestures.Reset();
    }

    private void ObservePhrase(SystemInputDecision decision, string word, LayoutDescriptor layout)
    {
        if (word.Length > 0 && word[^1] is '.' or '!' or '?')
        {
            phraseLanguage = null;
            return;
        }

        string core = word.TrimEnd('.', ',', '!', '?', ':', ';');
        // Латинские обозначения внутри русской фразы не меняют её язык.
        if (phraseLanguage == Language.Russian && layout.Language == Language.English &&
            SystemInputDecision.IsShortContextGap(core))
            return;
        if (decision.WordEvidence(core, layout) is { } language)
            phraseLanguage = language;
    }

    private void ResetShortContext()
    {
        pendingShortWord = null;
        pendingShortGap = "";
        pendingRussianComma = false;
        previousWordEvidence = null;
        pendingShortSentenceStart = false;
        wordContinuous = false;
    }
}
