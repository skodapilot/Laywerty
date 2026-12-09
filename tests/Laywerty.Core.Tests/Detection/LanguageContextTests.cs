using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Tests.Detection;

public class LanguageContextTests
{
    private const Language En = Language.English;
    private const Language Ru = Language.Russian;

    private static DetectionRequest AmbiguousWord() =>
        DetectionFixtures.FromQwerty("start", Ru, En) with { Region = TextRegion.Prose };

    [Fact]
    public void TwoConsecutiveUncorrectedIncumbentLabelsAreStrongerThanOne()
    {
        var detector = DetectionFixtures.WithWords("start", "ыефке");
        var request = AmbiguousWord();
        DetectionFixtures.Expect(detector, request, true);
        DetectionFixtures.Expect(detector, request with { RecentContext = [new(Ru, false)] }, true);
        DetectionFixtures.Expect(detector, request with { RecentContext = [new(Ru, false), new(Ru, false)] }, false);
        DetectionFixtures.Expect(detector, request with { RecentContext = [new(Ru, false), new(Ru, false), new(Ru, false)] }, false);
    }

    [Fact]
    public void TargetLabelsCannotSupplyMissingScoreGap()
    {
        var detector = DetectionFixtures.WithWords("dnthitve", "втершему");
        var request = DetectionFixtures.FromQwerty("dnthitve", Ru, En) with { Region = TextRegion.Prose };
        DetectionFixtures.Expect(detector, request, false);
        DetectionFixtures.Expect(detector, request with { RecentContext = [new(En, false), new(En, false)] }, false);
    }

    [Fact]
    public void LabelsDoNotCreateMissingWordsOrOverrideShortWordRules()
    {
        var detector = DetectionFixtures.WithWords();
        var request = new DetectionRequest(new("qxat", En), new("привет", Ru), null) { Region = TextRegion.Prose };
        DetectionFixtures.Expect(detector, request with { RecentContext = [new(Ru, false), new(Ru, false)] }, false);
        var shortWord = DetectionFixtures.FromQwerty("vs", En) with { Region = TextRegion.Prose };
        DetectionFixtures.Expect(detector, shortWord with { RecentContext = [new(Ru, false), new(Ru, false)] }, false);
    }

    [Fact]
    public void CorrectedConflictingInvalidAndOversizedLabelsUseBaseline()
    {
        var detector = DetectionFixtures.WithWords("start", "ыефке");
        var request = AmbiguousWord();
        var baseline = detector.Detect(request);
        Assert.True(baseline.ShouldSwitch);
        Assert.Equal(baseline, detector.Detect(request with { RecentContext = [] }));
        Assert.Equal(baseline, detector.Detect(request with { RecentContext = [new(Ru, true), new(Ru, false)] }));
        Assert.Equal(baseline, detector.Detect(request with { RecentContext = [new(En, false), new(Ru, false)] }));
        Assert.Equal(baseline, detector.Detect(request with { RecentContext = [new((Language)99, false), new(Ru, false)] }));
        Assert.Equal(baseline, detector.Detect(request with
        {
            RecentContext = [new(Ru, false), new(Ru, false), new(Ru, false), new(Ru, false)]
        }));
    }

    [Theory]
    [InlineData(TextRegion.Unknown, false)]
    [InlineData(TextRegion.Code, false)]
    [InlineData(TextRegion.Prose, true)]
    public void RecentContextDoesNotAlterNonProseOrTerminalDecisions(TextRegion region, bool terminal)
    {
        var detector = DetectionFixtures.WithWords("start", "ыефке");
        var request = AmbiguousWord() with { Region = region, IsTerminal = terminal };
        Assert.Equal(detector.Detect(request), detector.Detect(request with { RecentContext = [new(Ru, false), new(Ru, false)] }));
    }

    [Fact]
    public void StructuredAndCuratedTokensIgnoreRecentLabels()
    {
        var detector = DetectionFixtures.WithWords("start", "ыефке");
        var request = AmbiguousWord();
        var structured = request with
        {
            Current = request.Current with { Text = request.Current.Text + "::" },
            Alternative = request.Alternative with { Text = request.Alternative.Text + "::" }
        };
        Assert.True(detector.Detect(structured).ShouldSwitch);
        Assert.Equal(detector.Detect(structured), detector.Detect(structured with
        {
            RecentContext = [new(Ru, false), new(Ru, false)]
        }));
        var vocabulary = TechnicalVocabulary.Load(new StringReader(""), new StringReader(""), new StringReader(request.Current.Text));
        DetectionFixtures.Expect(detector, request with
        {
            TechnicalVocabulary = vocabulary, RecentContext = [new(En, false), new(En, false)]
        }, false);
    }

    [Fact]
    public void ChangedDocumentClearsBothScoringAndRecentLabelsBeforeEvaluation()
    {
        var detector = DetectionFixtures.WithWords("start", "ыефке");
        var context = new DetectionContext();
        context.SetContextLanguage(En);
        context.RecordLandedWord(Ru, false, replacingLast: false);
        context.RecordLandedWord(Ru, false, replacingLast: false);
        var request = AmbiguousWord();
        Assert.False(detector.Detect(context.ApplyTo(request, includeRecentContext: true)).ShouldSwitch);
        Assert.Equal(detector.Detect(request), detector.Detect(context.ApplyTo(request)));
        context.ResetContext();
        var fresh = context.ApplyTo(request, includeRecentContext: true);
        Assert.Empty(fresh.RecentContext);
        Assert.Null(fresh.PreviousLanguage);
        Assert.Equal(detector.Detect(request with { PreviousLanguage = null }), detector.Detect(fresh));
    }

    [Fact]
    public void ContextDoesNotBypassManualOnlyConservativeOrInstantPolicy()
    {
        var dictionary = WordDictionary.Load(new StringReader("start"), new StringReader("ыефке"));
        var detector = new LanguageDetector(dictionary);
        var request = AmbiguousWord() with { RecentContext = [new(Ru, false), new(Ru, false)] };
        Assert.False(detector.Detect(request with { Mode = CorrectionMode.ManualOnly }).ShouldSwitch);
        Assert.False(detector.Detect(request with { Mode = CorrectionMode.Conservative }).ShouldSwitch);

        // Оценённый вариант без завершающих символов должен сохраняться, даже когда последние языковые метки
        // приводят к отказу от автоматической коррекции и, следовательно, к другому резервному варианту
        // принудительного исправления.
        var punctuation = AmbiguousWord() with
        {
            Current = new("ыефке.", Ru),
            Alternative = new("startx", En) { TextWithoutTrailingKeys = "start" }
        };
        var cautious = punctuation with { RecentContext = request.RecentContext };
        DetectionFixtures.Expect(detector, punctuation, true, "start.");
        DetectionFixtures.Expect(detector, cautious, false);
        Assert.Equal(new LayoutCandidate("start.", En), detector.SwapTarget(punctuation));
        Assert.Equal(detector.SwapTarget(punctuation), detector.SwapTarget(cautious));
        var instant = new InstantCorrectionAnalyzer(dictionary);
        Assert.Equal(instant.Evaluate(AmbiguousWord()), instant.Evaluate(request));
    }
}
