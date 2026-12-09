using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Tests.Dictionaries;

namespace Laywerty.Core.Tests.Detection;

public class SpellingEvidenceTests
{
    private static DetectionRequest Request(string current = "ghbdtn", string alternative = "привет") =>
        new(new(current, Language.English), new(alternative, Language.Russian), null)
        {
            Region = TextRegion.Prose,
            Mode = CorrectionMode.Conservative
        };

    [Theory]
    [InlineData(SpellingReading.Unavailable, SpellingReading.KnownWord)]
    [InlineData(SpellingReading.KnownWord, SpellingReading.Unavailable)]
    [InlineData(SpellingReading.Unavailable, SpellingReading.Unavailable)]
    [InlineData((SpellingReading)99, SpellingReading.KnownWord)]
    [InlineData(SpellingReading.Unknown, (SpellingReading)99)]
    public void IncompleteEvidencePreservesEntireBaseline(SpellingReading current, SpellingReading alternative)
    {
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var request = Request();
        Assert.True(detector.Detect(request).ShouldSwitch);
        Assert.Equal(detector.Detect(request),
            detector.Detect(request with { SpellingEvidence = new(current, alternative) }));
    }

    [Theory]
    [InlineData(CorrectionMode.Inherit)]
    [InlineData(CorrectionMode.Contextual)]
    [InlineData(CorrectionMode.Conservative)]
    public void RecognizedIncumbentPreventsSwitchEvenIfBothReadingsAreKnown(CorrectionMode mode)
    {
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var request = Request() with { Mode = mode };
        Assert.True(detector.Detect(request).ShouldSwitch);
        foreach (var target in new[] { SpellingReading.KnownWord, SpellingReading.Unknown, SpellingReading.PlausibleMisspelling })
        {
            DetectionFixtures.Expect(detector, request with
            {
                SpellingEvidence = new(SpellingReading.KnownWord, target)
            }, false);
        }
    }

    [Theory]
    [InlineData(CorrectionMode.Inherit)]
    [InlineData(CorrectionMode.Contextual)]
    [InlineData(CorrectionMode.Conservative)]
    public void ExactRecognitionMayFillAnOutOfVocabularyGap(CorrectionMode mode)
    {
        var detector = DetectionFixtures.WithWords();
        var request = Request("Ghbdtn!", "Привет!") with
        {
            Mode = mode,
            PreviousLanguage = Language.English,
            SpellingEvidence = new(SpellingReading.Unknown, SpellingReading.KnownWord)
        };
        Assert.False(detector.Detect(request with { SpellingEvidence = null }).ShouldSwitch);
        DetectionFixtures.Expect(detector, request, true, "Привет!");
    }

    [Theory]
    [InlineData(SpellingReading.Unknown)]
    [InlineData(SpellingReading.PlausibleMisspelling)]
    public void WeakTypoEvidenceDoesNotCreateACorrection(SpellingReading current)
    {
        var request = Request() with { SpellingEvidence = new(current, SpellingReading.PlausibleMisspelling) };
        var detector = DetectionFixtures.WithWords();
        Assert.Equal(detector.Detect(request with { SpellingEvidence = null }), detector.Detect(request));
        DetectionFixtures.Expect(DetectionFixtures.WithWords("ghbdtn", "привет"), request, false);
    }

    [Fact]
    public void RetainedTypoLayoutCorrectionKeepsSpellingCaseAndPunctuation()
    {
        var detector = DetectionFixtures.WithWords(english: "recieve");
        var request = new DetectionRequest(new("Кусшуму!", Language.Russian), new("Recieve!", Language.English), null)
        {
            Region = TextRegion.Prose,
            Mode = CorrectionMode.Conservative,
            SpellingEvidence = new(SpellingReading.Unknown, SpellingReading.PlausibleMisspelling)
        };
        DetectionFixtures.Expect(detector, request, true, "Recieve!");
        Assert.Equal("Recieve!", detector.SwapTarget(request)!.Text);
    }

    [Fact]
    public void ExactTargetEvidenceDoesNotDisplaceLocalOrLearnedIncumbent()
    {
        var request = Request() with { SpellingEvidence = new(SpellingReading.Unknown, SpellingReading.KnownWord) };
        DetectionFixtures.Expect(DetectionFixtures.WithWords(english: "ghbdtn"), request, false);
        DetectionFixtures.Expect(DetectionFixtures.WithWords(), request with
        {
            LearnedWords = new Dictionary<Language, IReadOnlySet<string>> { [Language.English] = new HashSet<string> { "ghbdtn" } }
        }, false);
        DetectionFixtures.Expect(DetectionFixtures.WithWords(), request with
        {
            SpellingEvidence = new(SpellingReading.PlausibleMisspelling, SpellingReading.KnownWord)
        }, false);
    }

    [Theory]
    [InlineData("ghbdtn", "привет", TextRegion.Unknown, CorrectionMode.Inherit, false)]
    [InlineData("ghbdtn", "привет", TextRegion.Code, CorrectionMode.Conservative, false)]
    [InlineData("ghbdtn", "привет", TextRegion.Command, CorrectionMode.Conservative, false)]
    [InlineData("ghbdtn", "привет", TextRegion.StringLiteral, CorrectionMode.Conservative, false)]
    [InlineData("ghbdtn", "привет", TextRegion.Prose, CorrectionMode.ManualOnly, false)]
    [InlineData("ghbdtn", "привет", TextRegion.Prose, CorrectionMode.Inherit, true)]
    [InlineData("GHBDTN!", "ПРИВЕТ!", TextRegion.Prose, CorrectionMode.Conservative, false)]
    [InlineData("ghbdtn.", "приветю", TextRegion.Prose, CorrectionMode.Conservative, false)]
    [InlineData("ghbd t", "привет", TextRegion.Prose, CorrectionMode.Conservative, false)]
    [InlineData("ghbdtn", "приvet", TextRegion.Prose, CorrectionMode.Conservative, false)]
    [InlineData("ghbdtn", "привёт?", TextRegion.Prose, CorrectionMode.Conservative, false)]
    [InlineData("vbh", "мир", TextRegion.Prose, CorrectionMode.Conservative, false)]
    public void IneligibleEvidenceCannotChangeAnyDecision(string current, string alternative,
        TextRegion region, CorrectionMode mode, bool terminal)
    {
        var detector = DetectionFixtures.WithWords(russian: "привет\nприветю\nмир");
        var request = Request(current, alternative) with { Region = region, Mode = mode, IsTerminal = terminal };
        Assert.False(SpellingEvidence.TryGetWords(request, out _, out _));
        Assert.Equal(detector.Detect(request), detector.Detect(request with
        {
            SpellingEvidence = new(SpellingReading.Unknown, SpellingReading.KnownWord)
        }));
    }

    [Fact]
    public void AmbiguousPeelingAndCuratedProtectionAreIneligible()
    {
        var request = Request("ghbdtn.", "привет.") with
        {
            Alternative = new("привет.", Language.Russian) { TextWithoutTrailingKeys = "приве" }
        };
        Assert.False(SpellingEvidence.TryGetWords(request, out _, out _));
        Assert.False(SpellingEvidence.TryGetWords(Request("async", "фынтс") with
        {
            TechnicalVocabulary = TechnicalVocabularyTests.LoadSupplement()
        }, out _, out _));
        Assert.False(SpellingEvidence.TryGetWords(Request(new string('a', 65), new string('ф', 65)), out _, out _));
    }

    [Fact]
    public void ManualAndInstantDecisionsNeverConsumeSpellingEvidence()
    {
        var dictionary = WordDictionary.Load(new StringReader(""), new StringReader("привет"));
        var detector = new LanguageDetector(dictionary);
        var instant = new InstantCorrectionAnalyzer(dictionary);
        var request = Request() with { Mode = CorrectionMode.Inherit };
        var enabled = request with { SpellingEvidence = new(SpellingReading.KnownWord, SpellingReading.KnownWord) };
        Assert.Equal(detector.SwapTarget(request), detector.SwapTarget(enabled));
        Assert.Equal(instant.Evaluate(request), instant.Evaluate(enabled));
    }
}
