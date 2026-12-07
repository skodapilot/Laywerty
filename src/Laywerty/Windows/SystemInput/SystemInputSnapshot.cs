using Laywerty.Core.Settings;
using Laywerty.Core.Detection;

namespace Laywerty.Windows.SystemInput;

/// <summary>Живые входные данные фонового пути: опубликованная копия настроек и решение, построенное на
/// ней.</summary>
public sealed record SystemInputSnapshot(SwitcherSettings Settings, SystemInputDecision Decision);

internal enum BackgroundLearningKind
{
    Reset,
    AutomaticCorrection,
    ManualCorrection,
    RevertedCorrection,
    CompletedWord
}

internal readonly record struct BackgroundLearningFeedback(
    BackgroundLearningKind Kind,
    LayoutCandidate? Original = null,
    LayoutCandidate? Corrected = null,
    bool WasLearned = false);
