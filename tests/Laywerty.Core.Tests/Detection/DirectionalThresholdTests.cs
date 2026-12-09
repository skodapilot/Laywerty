using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Tests.Detection;

public class DirectionalThresholdTests
{
    private const Language En = Language.English;
    private const Language Ru = Language.Russian;

    [Theory]
    [InlineData(En, Ru)]
    [InlineData(Ru, En)]
    public void LegacyDefinitionsRetainExactThresholds(Language source, Language target)
    {
        var thresholds = new DetectionThresholds(source, target);
        Assert.Equal(10, thresholds.CollisionGap);
        Assert.Equal(25, thresholds.IncumbentGap);
        Assert.Equal(4, thresholds.MinimumBoundaryLength);
        Assert.Equal(35, thresholds.InstantFloor);
        Assert.Equal(30, thresholds.InstantMargin);
        Assert.Equal(4, thresholds.MinimumInstantLength);
        Assert.Equal(20, thresholds.MaximumInstantLength);
    }

    [Theory]
    [InlineData(0, 25, 4, 35, 30, 4, 20)]
    [InlineData(10, -1, 4, 35, 30, 4, 20)]
    [InlineData(20, 15, 4, 35, 30, 4, 20)]
    [InlineData(10, 25, 3, 35, 30, 4, 20)]
    [InlineData(10, 25, 4, 0, 30, 4, 20)]
    [InlineData(10, 25, 4, 35, -1, 4, 20)]
    [InlineData(10, 25, 4, 35, 30, 3, 20)]
    [InlineData(10, 25, 4, 35, 30, 4, 21)]
    [InlineData(10, 25, 4, 35, 30, 10, 9)]
    [InlineData(int.MaxValue, int.MaxValue, 4, 35, 30, 4, 20)]
    public void InvalidThresholdsCannotBeConstructed(int collision, int incumbent, int minimum,
        int floor, int margin, int instantMinimum, int instantMaximum)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DetectionThresholds(En, Ru,
            collision, incumbent, minimum, floor, margin, instantMinimum, instantMaximum));
    }

    [Theory]
    [InlineData(En, En)]
    [InlineData((Language)99, Ru)]
    [InlineData(Ru, (Language)99)]
    public void InvalidDirectionsCannotBeConstructed(Language source, Language target) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new DetectionThresholds(source, target));

    [Fact]
    public void BoundaryOverrideAppliesOnlyToMatchingDirection()
    {
        var detector = DetectionFixtures.WithWords("fkujkjv");
        var request = DetectionFixtures.FromQwerty("fkujkjv", Ru);
        DetectionFixtures.Expect(detector, request, false);
        DetectionFixtures.Expect(detector, request with { Thresholds = new(Ru, En, collisionGap: 5) }, true);
        Assert.Equal(detector.Detect(request), detector.Detect(request with { Thresholds = new(En, Ru, collisionGap: 5) }));

        // Автоматическое переопределение выбирает представление без завершающих символов, а ручное
        // преобразование должно сохранять прежний резервный вариант принудительного преобразования полного
        // представления.
        var punctuation = request with
        {
            Current = request.Current with { Text = request.Current.Text + "." },
            Alternative = new("fkujkjvx", En) { TextWithoutTrailingKeys = "fkujkjv" }
        };
        var relaxed = punctuation with { Thresholds = new(Ru, En, collisionGap: 5) };
        DetectionFixtures.Expect(detector, punctuation, false);
        DetectionFixtures.Expect(detector, relaxed, true, "fkujkjv.");
        Assert.Equal(new LayoutCandidate("fkujkjvx", En), detector.SwapTarget(punctuation));
        Assert.Equal(detector.SwapTarget(punctuation), detector.SwapTarget(relaxed));
    }

    [Fact]
    public void BoundaryIncumbentGapRemainsInclusiveAndNativeContextRemainsLocked()
    {
        var detector = DetectionFixtures.WithWords("but", "иге");
        var request = DetectionFixtures.FromQwerty("but", Ru, En);
        DetectionFixtures.Expect(detector, request, true);
        DetectionFixtures.Expect(detector, request with { Thresholds = new(Ru, En, incumbentGap: 26) }, false);
        DetectionFixtures.Expect(detector, request with
        {
            Thresholds = new(Ru, En, incumbentGap: 15), PreviousLanguage = Ru
        }, false);
    }

    [Theory]
    [InlineData(TextRegion.Code, false)]
    [InlineData(TextRegion.Command, false)]
    [InlineData(TextRegion.StringLiteral, false)]
    [InlineData(TextRegion.Prose, true)]
    public void NonProseOrTerminalIgnoresMatchingBoundaryOverride(TextRegion region, bool terminal)
    {
        var detector = DetectionFixtures.WithWords("fkujkjv");
        var request = DetectionFixtures.FromQwerty("fkujkjv", Ru) with { Region = region, IsTerminal = terminal };
        DetectionFixtures.Expect(detector, request, false);
        Assert.Equal(detector.Detect(request), detector.Detect(request with { Thresholds = new(Ru, En, collisionGap: 5) }));
    }

    [Fact]
    public void BoundaryOverrideCannotWeakenStructuredOrCuratedProtection()
    {
        var detector = DetectionFixtures.WithWords("fkujkjv");
        var request = DetectionFixtures.FromQwerty("fkujkjv", Ru) with
        {
            Region = TextRegion.Prose, Thresholds = new(Ru, En, collisionGap: 5)
        };
        DetectionFixtures.Expect(detector, request, true);
        var structured = request with
        {
            Current = request.Current with { Text = request.Current.Text + "::" },
            Alternative = request.Alternative with { Text = request.Alternative.Text + "::" }
        };
        Assert.True(CodeTokenPolicy.IsProtected(structured.Current.Text, null));
        DetectionFixtures.Expect(detector, structured, false);
        var vocabulary = TechnicalVocabulary.Load(new StringReader(""), new StringReader(""),
            new StringReader(request.Current.Text));
        DetectionFixtures.Expect(detector, request with { TechnicalVocabulary = vocabulary }, false);
    }

    [Fact]
    public void InstantOverrideAppliesOnlyToMatchingDirectionAndHonorsLength()
    {
        var analyzer = new InstantCorrectionAnalyzer(
            WordDictionary.Load(new StringReader(""), new StringReader("ффффф")));
        var request = new DetectionRequest(new("abcder", En), new("фффф", Ru), En);
        Assert.True(analyzer.Evaluate(request).ShouldSwitch);
        Assert.Equal(InstantSilenceReason.BelowFloor,
            analyzer.Evaluate(request with { Thresholds = new(En, Ru, instantFloor: 36) }).SilenceReason);
        Assert.Equal(InstantSilenceReason.BelowMargin,
            analyzer.Evaluate(request with { Thresholds = new(En, Ru, instantMargin: 31) }).SilenceReason);
        Assert.True(analyzer.Evaluate(request with { Thresholds = new(Ru, En, instantFloor: 36) }).ShouldSwitch);
        Assert.False(analyzer.Evaluate(request with { Thresholds = new(En, Ru, minimumInstantLength: 7) }).ShouldSwitch);
        Assert.Equal(InstantSilenceReason.TooLong,
            analyzer.Evaluate(request with { Thresholds = new(En, Ru, maximumInstantLength: 5) }).SilenceReason);
    }

    [Fact]
    public void LowerInstantThresholdsCannotBypassIncumbentOrValidationGates()
    {
        var request = new DetectionRequest(new("qxat", En), new("привет", Ru), null)
        {
            Thresholds = new(En, Ru, instantFloor: 25, instantMargin: 20)
        };
        var ownPrefix = new InstantCorrectionAnalyzer(
            WordDictionary.Load(new StringReader("qxate"), new StringReader("привет")));
        Assert.Equal(InstantSilenceReason.OwnIsWord, ownPrefix.Evaluate(request).SilenceReason);

        var empty = new InstantCorrectionAnalyzer(WordDictionary.Load(new StringReader(""), new StringReader("")));
        Assert.Equal(InstantSilenceReason.CandidateNotValidated, empty.Evaluate(request).SilenceReason);
        Assert.False(empty.Evaluate(request with { Mode = CorrectionMode.ManualOnly }).ShouldSwitch);
        Assert.False(empty.Evaluate(request with { Mode = CorrectionMode.Contextual, Region = TextRegion.Code }).ShouldSwitch);
    }

    [Fact]
    public void DeliberateInstantLearnedEvidenceStillRequiresConfiguredLength()
    {
        var analyzer = new InstantCorrectionAnalyzer(WordDictionary.Load(new StringReader(""), new StringReader("")));
        var request = new DetectionRequest(new("qxat", En), new("привет", Ru), null)
        {
            Thresholds = new(En, Ru, instantFloor: 100, instantMargin: 100),
            InstantLearnedWords = new Dictionary<Language, IReadOnlySet<string>>
            {
                [Ru] = new HashSet<string> { "привет" }
            }
        };
        Assert.True(analyzer.Evaluate(request).WasLearned);
        Assert.False(analyzer.Evaluate(request with { Thresholds = new(En, Ru, minimumInstantLength: 5) }).ShouldSwitch);
    }

    [Fact]
    public void JunkOverrideMinimumCanOnlyBeRaised()
    {
        string plausible = string.Join('\n', Enumerable.Range('a', 8).Select(c => "ther" + (char)c));
        var detector = DetectionFixtures.WithWords(plausible);
        var request = new DetectionRequest(new("жжжж", Ru), new("ther", En), null);
        DetectionFixtures.Expect(detector, request, true);
        DetectionFixtures.Expect(detector, request with { Thresholds = new(Ru, En, minimumBoundaryLength: 5) }, false);
    }

    [Theory]
    [InlineData(CorrectionMode.ManualOnly, TextRegion.Prose, false)]
    [InlineData(CorrectionMode.Contextual, TextRegion.Code, false)]
    [InlineData(CorrectionMode.Conservative, TextRegion.Prose, true)]
    [InlineData(CorrectionMode.Inherit, TextRegion.Code, true)]
    [InlineData(CorrectionMode.Inherit, TextRegion.Unknown, true)]
    public void AutomaticModeAndRegionPrecedeThresholdOverride(CorrectionMode mode, TextRegion region, bool expected)
    {
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var request = DetectionFixtures.FromQwerty("ghbdtn", En) with
        {
            Mode = mode, Region = region, Thresholds = new(En, Ru, collisionGap: 5, incumbentGap: 15)
        };
        DetectionFixtures.Expect(detector, request, expected);
    }
}
