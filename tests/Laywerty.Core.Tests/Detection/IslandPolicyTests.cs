using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Tests.Detection;

public class IslandPolicyTests
{
    private const Language En = Language.English;
    private const Language Ru = Language.Russian;

    [Theory]
    [InlineData(Ru, Ru, false, false, En, false, Ru)]
    [InlineData(En, En, false, false, Ru, false, En)]
    [InlineData(Ru, En, false, true, En, false, null)]
    [InlineData(En, Ru, false, false, En, false, null)]
    [InlineData(Ru, Ru, true, false, En, false, null)]
    [InlineData(Ru, Ru, false, true, En, false, null)]
    [InlineData(Ru, Ru, false, false, Ru, false, null)]
    [InlineData(Ru, Ru, false, false, En, true, null)]
    public void RestoreRequiresTwoCleanWordsInTheSameOtherLanguage(Language older, Language newer,
        bool olderCorrected, bool newerCorrected, Language target, bool terminalSuppressed, Language? expected)
    {
        ContextSlot[] context = [new(older, olderCorrected), new(newer, newerCorrected)];
        Assert.Equal(expected, IslandPolicy.ShouldRestore(context, target, terminalSuppressed));
    }

    [Fact]
    public void InsufficientContextDoesNotRestore()
    {
        Assert.Null(IslandPolicy.ShouldRestore([], En, false));
        Assert.Null(IslandPolicy.ShouldRestore([new(Ru, false)], En, false));
    }

    [Fact]
    public void SingleForeignWordInTerminalRestoresOnlyWhenPreferenceAllows()
    {
        ContextSlot[] prior = [new(En, true), new(Ru, false), new(Ru, false)];
        Assert.Null(IslandPolicy.ShouldRestore(prior, En, isTerminal: true));
        Assert.Equal(Ru, IslandPolicy.ShouldRestore(prior, En, isTerminal: false));
    }

    [Fact]
    public void ContextRingRecordsLandingsNotScoringWinnersAndEvictsOldest()
    {
        var context = new DetectionContext();
        var detector = DetectionFixtures.WithWords("hello\nhere", "привет\nруку");

        void Detect(string keys, Language layout)
        {
            var request = DetectionFixtures.FromQwerty(keys, layout, context.PreviousLanguage);
            context.RecordDetection(detector.Detect(request));
        }

        Assert.Empty(context.ContextSlots);
        Detect("ghbdtn", Ru);
        Assert.Equal(new[] { new ContextSlot(Ru, false) }, context.ContextSlots);
        Detect("here", Ru); // "руку" остаётся, несмотря на победу английского языка по очкам.
        Assert.Equal(En, context.PreviousLanguage);
        Assert.Equal(new[] { new ContextSlot(Ru, false), new ContextSlot(Ru, false) }, context.ContextSlots);
        Detect("ghbdtn", En);
        Assert.Equal(new[] { new ContextSlot(Ru, false), new ContextSlot(Ru, false), new ContextSlot(Ru, true) }, context.ContextSlots);
        Detect("hello", En);
        Assert.Equal(new[] { new ContextSlot(Ru, false), new ContextSlot(Ru, true), new ContextSlot(En, false) }, context.ContextSlots);
        Assert.Equal(4, context.RingWriteCount);
        context.ResetContext();
        Assert.Empty(context.ContextSlots);
        Assert.Null(context.PreviousLanguage);
        Assert.Equal(4, context.RingWriteCount);
    }

    [Fact]
    public void ExplicitLandingCanReplaceLastOrAppendWithoutChangingScoringContext()
    {
        var context = new DetectionContext();
        context.SetContextLanguage(Ru);
        Assert.Empty(context.ContextSlots);
        context.RecordLandedWord(En, true, replacingLast: true);
        Assert.Equal(new[] { new ContextSlot(En, true) }, context.ContextSlots);
        context.RecordLandedWord(Ru, false, replacingLast: false);
        var captured = context.ContextSlots;
        context.RecordLandedWord(En, true, replacingLast: true);
        Assert.Equal(new[] { new ContextSlot(En, true), new ContextSlot(Ru, false) }, captured);
        Assert.Equal(new[] { new ContextSlot(En, true), new ContextSlot(En, true) }, context.ContextSlots);
        Assert.Equal(3, context.RingWriteCount);
        Assert.Equal(Ru, context.PreviousLanguage);
        context.SetContextLanguage(En);
        Assert.Equal(3, context.RingWriteCount);
        Assert.Equal(new[] { new ContextSlot(En, true), new ContextSlot(En, true) }, context.ContextSlots);
    }

    [Fact]
    public void UnrecordedDetectionUpdatesOnlyScoringContext()
    {
        var context = new DetectionContext();
        var detector = DetectionFixtures.WithWords("hello", "привет");
        context.RecordDetection(detector.Detect(DetectionFixtures.FromQwerty("ghbdtn", En)), recordLanding: false);
        Assert.Equal(Ru, context.PreviousLanguage);
        Assert.Empty(context.ContextSlots);
        Assert.Equal(0, context.RingWriteCount);
    }

    [Fact]
    public void InstantEvaluationLeavesPriorContextAndRingUntouchedUntilLanding()
    {
        var context = new DetectionContext();
        context.SetContextLanguage(Ru);
        context.RecordLandedWord(Ru, false, replacingLast: false);
        context.RecordLandedWord(Ru, false, replacingLast: false);
        var dictionary = WordDictionary.Load(new StringReader("word"), new StringReader(""));
        var analyzer = new InstantCorrectionAnalyzer(dictionary);
        var result = analyzer.Evaluate(DetectionFixtures.FromQwerty("word", Ru, context.PreviousLanguage));
        Assert.True(result.ShouldSwitch);
        Assert.Equal(Ru, result.ContextLanguage);
        Assert.Equal(Ru, context.PreviousLanguage);
        Assert.Equal(2, context.RingWriteCount);
        Assert.Equal(Ru, IslandPolicy.ShouldRestore(context.ContextSlots, En, false));

        context.RecordLandedWord(En, true, replacingLast: false);
        // Следующее иностранное слово не восстанавливается: предыдущий остров действительно приземлился на
        // английском и остаётся исправленным слотом.
        Assert.Null(IslandPolicy.ShouldRestore(context.ContextSlots, En, false));
        Assert.Equal(3, context.RingWriteCount);
    }
}
