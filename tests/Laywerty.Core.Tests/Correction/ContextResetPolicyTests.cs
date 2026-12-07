using Laywerty.Core.Correction;
using Laywerty.Core.Detection;
using Laywerty.Core.Tests.Detection;
using static Laywerty.Core.Correction.ContextResetScope;

namespace Laywerty.Core.Tests.Correction;

public class ContextResetPolicyTests
{
    [Theory]
    [InlineData(ContextResetReason.ExternalLayoutChange,
        WordModel | RunAndLead | History | InstantGate | Sentence | DetectorContext | Feedback | Island)]
    [InlineData(ContextResetReason.SecureInput,
        WordModel | RunAndLead | History | AutoLearn | UndoRecord | Sentence | DetectorContext | Feedback | Island)]
    [InlineData(ContextResetReason.Stale, WordModel | RunAndLead | Feedback | Island)]
    [InlineData(ContextResetReason.Backspace, RunAndLead | History | UndoRecord | InstantGate | Feedback | Island)]
    [InlineData(ContextResetReason.NavigationKey,
        WordModel | RunAndLead | History | AutoLearn | UndoRecord | Sentence | DetectorContext | Feedback | Island)]
    [InlineData(ContextResetReason.EditingInvalidated,
        WordModel | RunAndLead | History | AutoLearn | UndoRecord | InstantGate | Sentence | DetectorContext | Feedback | Island)]
    [InlineData(ContextResetReason.Undo, DetectorContext | Feedback | Island)]
    public void ResetMatrixMatchesUpstreamExceptProtectedUndo(ContextResetReason reason, ContextResetScope expected)
    {
        Assert.Equal(expected, ContextResetPolicy.ScopeFor(reason));
    }

    [Fact]
    public void ProtectedResetClearsWordAndDetectionContext()
    {
        var buffer = new InputBuffer();
        var context = new EditContext("field", 1, true, false);
        buffer.Append(new("b", "и", InputUnitKind.Letter), context, new(Language.English, Language.Russian));
        var detectorContext = new DetectionContext();
        detectorContext.RecordLandedWord(Language.Russian, false, replacingLast: false);
        detectorContext.SetContextLanguage(Language.Russian);
        var instantGate = new InstantCorrectionGate();
        instantGate.MarkCorrected();

        ContextResetPolicy.Apply(ContextResetReason.SecureInput, buffer, detectorContext, instantGate);

        Assert.Null(buffer.CurrentWord);
        Assert.Null(buffer.LastCompletedWord);
        Assert.Empty(detectorContext.ContextSlots);
        Assert.Null(detectorContext.PreviousLanguage);
        Assert.True(instantGate.WasCorrected); // Область безопасного входа верхнего уровня сохраняет контрольный порт.
    }

    [Fact]
    public void StaleResetRetainsLatestCompletedWordAndDetectionEvidence()
    {
        var buffer = new InputBuffer();
        var context = new EditContext("field", 1, true, false);
        buffer.Append(new("b", "и", InputUnitKind.Letter), context, new(Language.English, Language.Russian));
        buffer.CompleteWord(context with { Revision = 2 }, new(WordBoundaryKind.PlainSpace, " ", " "));
        var detectorContext = new DetectionContext();
        detectorContext.RecordLandedWord(Language.English, false, replacingLast: false);
        var gate = new InstantCorrectionGate();
        gate.MarkCorrected();

        ContextResetPolicy.Apply(ContextResetReason.Stale, buffer, detectorContext, gate);

        Assert.Equal("b ", buffer.LastCompletedWord!.CreateManualCorrection(DetectionFixtures.WithWords(), detectorContext)!.Original);
        Assert.Single(detectorContext.ContextSlots);
        Assert.True(gate.WasCorrected);
    }

    [Fact]
    public void BackspaceResetRetainsCurrentWordButResetsInstantGate()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("b", "и", InputUnitKind.Letter), new("field", 1, true, false),
            new(Language.English, Language.Russian));
        var gate = new InstantCorrectionGate();
        gate.MarkCorrected();

        ContextResetPolicy.Apply(ContextResetReason.Backspace, buffer, new DetectionContext(), gate);

        Assert.Equal("b", buffer.CurrentWord!.CreateManualCorrection(DetectionFixtures.WithWords(), new())!.Original);
        Assert.False(gate.WasCorrected);
    }
}
