using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Detection;

/// <summary>
/// Неизменяемое, явно предоставленное определение порога для одного направления раскладки.
/// Числовые диапазоны ограничивают эксперименты; это не калиброванные предустановки чувствительности.
/// </summary>
public sealed record DetectionThresholds
{
    public const int LegacyCollisionGap = 10;
    public const int LegacyIncumbentGap = 25;
    public const int LegacyMinimumBoundaryLength = 4;
    public const int LegacyInstantFloor = 35;
    public const int LegacyInstantMargin = 30;
    public const int LegacyMinimumInstantLength = 4;
    public const int LegacyMaximumInstantLength = 20;

    private static readonly DetectionThresholds EnglishToRussian = new(Language.English, Language.Russian);
    private static readonly DetectionThresholds RussianToEnglish = new(Language.Russian, Language.English);

    public Language Source { get; }
    public Language Target { get; }
    public int CollisionGap { get; }
    public int IncumbentGap { get; }
    /// <summary>Минимальная длина цели для переопределения мусора вне словаря.</summary>
    public int MinimumBoundaryLength { get; }
    public int InstantFloor { get; }
    public int InstantMargin { get; }
    public int MinimumInstantLength { get; }
    public int MaximumInstantLength { get; }

    public DetectionThresholds(Language source, Language target,
        int collisionGap = LegacyCollisionGap, int incumbentGap = LegacyIncumbentGap,
        int minimumBoundaryLength = LegacyMinimumBoundaryLength,
        int instantFloor = LegacyInstantFloor, int instantMargin = LegacyInstantMargin,
        int minimumInstantLength = LegacyMinimumInstantLength, int maximumInstantLength = LegacyMaximumInstantLength)
    {
        if (!Enum.IsDefined(source))
            throw new ArgumentOutOfRangeException(nameof(source));
        if (!Enum.IsDefined(target) || target == source)
            throw new ArgumentOutOfRangeException(nameof(target));
        if (collisionGap is < 5 or > 40)
            throw new ArgumentOutOfRangeException(nameof(collisionGap));
        if (incumbentGap is < 15 or > 60 || incumbentGap < collisionGap)
            throw new ArgumentOutOfRangeException(nameof(incumbentGap));
        if (minimumBoundaryLength is < LegacyMinimumBoundaryLength or > LegacyMaximumInstantLength)
            throw new ArgumentOutOfRangeException(nameof(minimumBoundaryLength));
        if (instantFloor is < 25 or > 100)
            throw new ArgumentOutOfRangeException(nameof(instantFloor));
        if (instantMargin is < 20 or > 100)
            throw new ArgumentOutOfRangeException(nameof(instantMargin));
        if (minimumInstantLength is < LegacyMinimumInstantLength or > LegacyMaximumInstantLength)
            throw new ArgumentOutOfRangeException(nameof(minimumInstantLength));
        if (maximumInstantLength < minimumInstantLength || maximumInstantLength > LegacyMaximumInstantLength)
            throw new ArgumentOutOfRangeException(nameof(maximumInstantLength));

        Source = source;
        Target = target;
        CollisionGap = collisionGap;
        IncumbentGap = incumbentGap;
        MinimumBoundaryLength = minimumBoundaryLength;
        InstantFloor = instantFloor;
        InstantMargin = instantMargin;
        MinimumInstantLength = minimumInstantLength;
        MaximumInstantLength = maximumInstantLength;
    }

    internal static DetectionThresholds LegacyFor(Language source) =>
        source == Language.Russian ? RussianToEnglish : EnglishToRussian;

    internal static DetectionThresholds Resolve(DetectionRequest request)
    {
        if (request.Thresholds is { } thresholds &&
            thresholds.Source == request.Current.Language && thresholds.Target == request.Alternative.Language &&
            !request.IsTerminal && request.Region is TextRegion.Unknown or TextRegion.Prose &&
            !CodeTokenPolicy.IsProtected(request.Current.Text, request.TechnicalVocabulary))
            return thresholds;

        return LegacyFor(request.Current.Language);
    }
}
