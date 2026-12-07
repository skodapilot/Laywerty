using System.Collections.Immutable;

namespace Laywerty.Core.Correction;

public enum GameEvidence
{
    LongRun,
    HeldKeys
}

/// <summary>
/// Заключительные решения сессии из явного применения и классификаций активности.
/// Вызовы сериализуются вызывающим методом и используют отсчет времени по одному монотонному часам.
/// Только <see cref="DeniedApps"/> предназначен для сохранения в хранилище.
/// </summary>
public sealed class GameModePolicy(IEnumerable<string>? deniedApps = null)
{
    private static readonly TimeSpan DeactivationTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ProseWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DoubleShiftReleaseWindow = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan QuietExit = TimeSpan.FromSeconds(20);
    private const int ProseWordThreshold = 2;
    private const int ProseWordMinLength = 4;

    private enum Mode
    {
        Unknown,
        DeclaredGame,
        BehavioralGame,
        Typing
    }

    private sealed class AppState
    {
        public Mode Mode { get; set; }
        public bool IsDeclared { get; set; }
        public bool IsTerminal { get; set; }
        public int ProseWordCount { get; set; }
        public TimeSpan? ProseWindowStart { get; set; }
        public TimeSpan? DeactivatedAt { get; set; }
        public TimeSpan? LastBlockedDoubleShiftAt { get; set; }
        public TimeSpan? LastClueAt { get; set; }
        public bool IsGame => Mode is Mode.DeclaredGame or Mode.BehavioralGame;

        public void ResetProse()
        {
            ProseWordCount = 0;
            ProseWindowStart = null;
        }

        public void LeaveGame()
        {
            Mode = Mode.Typing;
            ResetProse();
            LastBlockedDoubleShiftAt = null;
        }

        public bool IsQuiet(TimeSpan now) =>
            Mode == Mode.BehavioralGame && LastClueAt is { } clue && now - clue > QuietExit;

        public void LapseIfQuiet(TimeSpan now)
        {
            if (IsQuiet(now))
                LeaveGame();
        }

        public bool IsExpired(TimeSpan now) =>
            DeactivatedAt is { } deactivated && now - deactivated > DeactivationTtl;
    }

    private readonly Dictionary<string, AppState> states = new(StringComparer.Ordinal);
    private string? currentAppId;

    private AppState? CurrentState => currentAppId is not null ? states.GetValueOrDefault(currentAppId) : null;

    /// <summary>Позволяет только активные запросы; отслеживание активности продолжается, пока
    /// отключено.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Неизменяемый снимок постоянных отказов пользователя, независимо от решений сессии.</summary>
    public ImmutableHashSet<string> DeniedApps { get; private set; } =
        deniedApps?.ToImmutableHashSet(StringComparer.Ordinal) ?? ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    /// <summary>
    /// Записать метаданные явной активации и деактивировать предыдущее приложение, если оно отличается.
    /// Объявление вступает в режим игры немедленно; отказ переопределяет все распознавание.
    /// </summary>
    public void Activate(string appId, bool isDeclaredGame, bool isTerminal, TimeSpan now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        if (currentAppId is not null && currentAppId != appId)
            Deactivate(currentAppId, now);

        currentAppId = appId;
        foreach (string expired in states.Where(entry => entry.Value.IsExpired(now)).Select(entry => entry.Key).ToArray())
            states.Remove(expired);

        if (DeniedApps.Contains(appId))
            return;

        if (!states.TryGetValue(appId, out var state))
        {
            state = new AppState();
            states.Add(appId, state);
        }

        state.DeactivatedAt = null;
        state.IsDeclared = isDeclaredGame;
        state.IsTerminal = isTerminal;
        if (isDeclaredGame)
        {
            state.Mode = Mode.DeclaredGame;
            state.ResetProse();
        }
    }

    /// <summary>Запустить TTL, когда это приложение покидает передний план.</summary>
    public void Deactivate(string appId, TimeSpan now)
    {
        if (states.TryGetValue(appId, out var state) && state.DeactivatedAt is null)
            state.DeactivatedAt = now;
        if (currentAppId == appId)
            currentAppId = null;
    }

    /// <summary>Забыть решение сессии немедленно, сохранив любой постоянный отказ.</summary>
    public void Terminate(string appId)
    {
        states.Remove(appId);
        if (currentAppId == appId)
            currentAppId = null;
    }

    /// <summary>
    /// Любая классифицированная подсказка достаточна для входа (или повторного входа) в режим игры.
    /// Терминальные приложения никогда не входят в игровой режим через поведенческие доказательства.
    /// </summary>
    public void NoteEvidence(GameEvidence evidence, TimeSpan now)
    {
        if (evidence is not (GameEvidence.LongRun or GameEvidence.HeldKeys))
            throw new ArgumentOutOfRangeException(nameof(evidence));
        if (CurrentState is not { IsTerminal: false } state)
            return;

        state.LapseIfQuiet(now);
        state.ResetProse();
        state.LastClueAt = now;
        if (!state.IsGame)
            state.Mode = state.IsDeclared ? Mode.DeclaredGame : Mode.BehavioralGame;
    }

    /// <summary>Обновить актуальное решение игры, не входя в игровой режим и не сбрасывая текст.</summary>
    public void NoteHeldKey(TimeSpan now)
    {
        if (CurrentState is { IsGame: true } state && !state.IsQuiet(now))
            state.LastClueAt = now;
    }

    /// <summary>
    /// Записать классифицированную границу проза. Слово может быть из любого активного макета;
    /// длина — это количество букв вызывающего метода, исключая окружающие символы.
    /// </summary>
    public void NoteProseWord(bool isDictionaryWord, int length, bool hasHeldKeys, TimeSpan now)
    {
        if (CurrentState is not { } state)
            return;

        // Разрешить тихое истечение до того, как проза изменит режим на ввод.
        state.LapseIfQuiet(now);
        if (!state.IsGame || !isDictionaryWord || length < ProseWordMinLength || hasHeldKeys)
            return;

        if (state.ProseWindowStart is { } start && now - start > ProseWindow)
            state.ResetProse();

        state.ProseWindowStart ??= now;
        state.ProseWordCount++;
        if (state.ProseWordCount >= ProseWordThreshold)
        {
            state.Mode = Mode.Typing;
            state.ResetProse();
        }
    }

    /// <summary>
    /// Вызвать после того, как активный запрос вернул true для главного приложения. Первый двойной жест
    /// блокируется;
    /// второй внутри восьми секунд снимает игровой режим и разрешает жест.
    /// Вне отслеживаемого режима игры этот метод немедленно разрешает жест.
    /// </summary>
    public bool NoteDoubleShiftWhileActive(TimeSpan now)
    {
        if (CurrentState is not { IsGame: true } state)
            return true;

        if (state.LastBlockedDoubleShiftAt is { } previous && now - previous <= DoubleShiftReleaseWindow)
        {
            state.LeaveGame();
            return true;
        }

        state.LastBlockedDoubleShiftAt = now;
        return false;
    }

    public bool IsActive(string? appId, TimeSpan now)
    {
        if (!IsEnabled || appId is null || !states.TryGetValue(appId, out var state))
            return false;

        state.LapseIfQuiet(now);
        return state.IsGame && !state.IsExpired(now);
    }

    public bool IsActiveForFrontmost(TimeSpan now) => IsActive(currentAppId, now);

    /// <summary>
    /// Отсортированные решения сессии, независимо от предпочтений. Тихие решения опущены;
    /// деактивированное состояние обрезается при активации, как в исходном списке.
    /// </summary>
    public ImmutableArray<string> RecognizedGames(TimeSpan now) =>
        states.Where(entry => entry.Value.IsGame && !entry.Value.IsQuiet(now))
            .Select(entry => entry.Key)
            .Order(StringComparer.Ordinal)
            .ToImmutableArray();

    /// <summary>Освободить текущее решение без отказа в будущем распознавании.</summary>
    public void ReleaseFrontmost()
    {
        if (CurrentState is { IsGame: true } state)
            state.LeaveGame();
    }

    /// <summary>Отбросить ожидающий жест освобождения, когда вызывающий метод теряет непрерывность.</summary>
    public void ResetPendingRelease()
    {
        if (CurrentState is { } state)
            state.LastBlockedDoubleShiftAt = null;
    }

    public void Deny(string appId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        DeniedApps = DeniedApps.Add(appId);
        states.Remove(appId);
    }
}
