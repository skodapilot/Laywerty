using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Tests.Dictionaries;

namespace Laywerty.Core.Tests.Detection;

public class CorrectionModeTests
{
    private static DetectionRequest Request(string current = "ghbdtn", string alternative = "привет") =>
        new(new(current, Language.English), new(alternative, Language.Russian), Language.Russian);

    [Theory]
    [InlineData(CorrectionMode.ManualOnly, TextRegion.Prose, false)]
    [InlineData(CorrectionMode.Conservative, TextRegion.Unknown, true)]
    [InlineData(CorrectionMode.Contextual, TextRegion.Prose, true)]
    [InlineData(CorrectionMode.Contextual, TextRegion.Unknown, false)]
    [InlineData(CorrectionMode.Contextual, TextRegion.Code, false)]
    [InlineData(CorrectionMode.Contextual, TextRegion.StringLiteral, false)]
    [InlineData(CorrectionMode.Contextual, TextRegion.Command, false)]
    [InlineData(CorrectionMode.Inherit, TextRegion.Unknown, true)]
    [InlineData((CorrectionMode)99, TextRegion.Prose, false)]
    [InlineData(CorrectionMode.Inherit, (TextRegion)99, false)]
    public void BoundaryPolicyDoesNotRestrictManualConversion(CorrectionMode mode, TextRegion region, bool switches)
    {
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var request = Request() with { Mode = mode, Region = region };
        DetectionFixtures.Expect(detector, request, switches, switches ? "привет" : "ghbdtn");
        Assert.Equal(new LayoutCandidate("привет", Language.Russian), detector.SwapTarget(request));
    }

    [Fact]
    public void ConservativeRequiresUniqueExactReadingRegardlessOfContext()
    {
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var request = Request() with { Mode = CorrectionMode.Conservative, PreviousLanguage = Language.English };
        DetectionFixtures.Expect(detector, request, true, "привет");
        DetectionFixtures.Expect(DetectionFixtures.WithWords("ghbdtn", "привет"),
            request with { PreviousLanguage = Language.Russian }, false);
        DetectionFixtures.Expect(DetectionFixtures.WithWords(russian: "при"), Request("ghb", "при") with
        {
            Mode = CorrectionMode.Conservative
        }, false);
        DetectionFixtures.Expect(DetectionFixtures.WithWords(), request with
        {
            LearnedWords = new Dictionary<Language, IReadOnlySet<string>> { [Language.Russian] = new HashSet<string> { "привет" } }
        }, false);
    }

    [Fact]
    public void ConservativeProtectsLearnedIncumbentAgainstExactTarget()
    {
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var request = Request() with
        {
            Mode = CorrectionMode.Conservative,
            PreviousLanguage = Language.English,
            LearnedWords = new Dictionary<Language, IReadOnlySet<string>> { [Language.English] = new HashSet<string> { "ghbdtn" } }
        };

        DetectionFixtures.Expect(detector, request, false, "ghbdtn");
        Assert.Equal(Language.English, detector.Detect(request).ContextLanguage);
    }

    [Fact]
    public void ConservativeAbstainsWhenTwoAlternativeWordProjectionsAreExact()
    {
        var detector = DetectionFixtures.WithWords(russian: "привет\nприветю");
        var request = new DetectionRequest(new("ghbdtn.", Language.English),
            new("приветю", Language.Russian) { TextWithoutTrailingKeys = "привет" }, null)
        {
            Mode = CorrectionMode.Conservative
        };
        DetectionFixtures.Expect(detector, request, false, "ghbdtn.");
    }

    [Fact]
    public void ConservativeCountsShortExactProjectionBeforeMinimumLength()
    {
        var detector = DetectionFixtures.WithWords(russian: "мир\nмирю");
        var request = new DetectionRequest(new("vbh.", Language.English),
            new("мирю", Language.Russian) { TextWithoutTrailingKeys = "мир" }, null)
        {
            Mode = CorrectionMode.Conservative
        };

        DetectionFixtures.Expect(detector, request, false, "vbh.");
    }

    [Theory]
    [InlineData("user_id2")]
    [InlineData("getUserId")]
    [InlineData("System.Text.Json")]
    [InlineData("std::vector")]
    [InlineData("x86_64")]
    [InlineData("--help")]
    [InlineData("v1.2.3")]
    [InlineData(@"C:\Projects")]
    [InlineData("https://example.invalid")]
    [InlineData("user@example.invalid")]
    [InlineData("HTTP")]
    [InlineData("HTTP,")]
    [InlineData("HTTP:")]
    [InlineData("GHBDTN:")]
    [InlineData("«HTTP»")]
    [InlineData("HTTP…")]
    [InlineData("HTTP—")]
    [InlineData("АПИ:")]
    [InlineData("API2")]
    [InlineData("getUserId.")]
    public void ConservativeProtectsStructuredTokens(string token)
    {
        Assert.True(CodeTokenPolicy.IsProtected(token, null));
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var request = Request(token) with { Mode = CorrectionMode.Conservative };
        DetectionFixtures.Expect(detector, request, false, token);
        Assert.Equal(new LayoutCandidate("привет", Language.Russian), detector.SwapTarget(request));
    }

    [Theory]
    [InlineData("async")]
    [InlineData("await.")]
    [InlineData("foreach")]
    [InlineData("git")]
    [InlineData("linq")]
    [InlineData("msbuild")]
    [InlineData("nuget")]
    [InlineData("stackalloc")]
    [InlineData("typeof:")]
    [InlineData("nameof")]
    [InlineData("Nameof.")]
    [InlineData("(nameof)")]
    [InlineData("dotnet,")]
    public void SupplementProtectsCuratedTokensAgainstOpposingContext(string token)
    {
        var vocabulary = TechnicalVocabularyTests.LoadSupplement();
        Assert.True(CodeTokenPolicy.IsProtected(token, vocabulary));
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var request = Request(token) with { TechnicalVocabulary = vocabulary, Mode = CorrectionMode.Conservative };
        DetectionFixtures.Expect(detector, request, false, token);
        Assert.Equal(new LayoutCandidate("привет", Language.Russian), detector.SwapTarget(request));
    }

    [Fact]
    public void NonmatchingPlainTokenAndPeeledProjectionRemainEligible()
    {
        var vocabulary = TechnicalVocabularyTests.LoadSupplement();
        Assert.False(CodeTokenPolicy.IsProtected("nameofx", vocabulary));
        Assert.False(CodeTokenPolicy.IsProtected("Ghbdtn.", vocabulary));
        var detector = DetectionFixtures.WithWords(russian: "привет");
        DetectionFixtures.Expect(detector, Request("nameofx") with
        {
            Mode = CorrectionMode.Conservative,
            TechnicalVocabulary = vocabulary
        }, true, "привет");
        var request = new DetectionRequest(new("Ghbdtn.", Language.English),
            new("Приветюю", Language.Russian) { TextWithoutTrailingKeys = "Привет" }, null)
        {
            AllowInferredTrailingKeyPeeling = false,
            Mode = CorrectionMode.Conservative
        };
        DetectionFixtures.Expect(detector, request, true, "Привет.");
        Assert.Equal(new LayoutCandidate("Привет.", Language.Russian),
            detector.SwapTarget(request with { Mode = CorrectionMode.ManualOnly }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("!.,")]
    [InlineData("gрbdtn")]
    public void ConservativeDoesNotReplaceUnreadableCurrentText(string current)
    {
        var detector = DetectionFixtures.WithWords(russian: "привет");
        DetectionFixtures.Expect(detector, Request(current) with { Mode = CorrectionMode.Conservative }, false, current);
    }

    [Theory]
    [InlineData(CorrectionMode.ManualOnly, TextRegion.Prose, false)]
    [InlineData(CorrectionMode.Conservative, TextRegion.Prose, false)]
    [InlineData(CorrectionMode.Contextual, TextRegion.Code, false)]
    [InlineData(CorrectionMode.Contextual, TextRegion.Prose, true)]
    [InlineData(CorrectionMode.Inherit, TextRegion.Unknown, true)]
    [InlineData((CorrectionMode)99, TextRegion.Prose, false)]
    public void InstantPolicyRunsBeforeLearnedBypass(CorrectionMode mode, TextRegion region, bool switches)
    {
        var analyzer = new InstantCorrectionAnalyzer(WordDictionary.Load(new StringReader(""), new StringReader("")));
        var request = Request() with
        {
            Mode = mode,
            Region = region,
            InstantLearnedWords = new Dictionary<Language, IReadOnlySet<string>> { [Language.Russian] = new HashSet<string> { "привет" } }
        };
        Assert.Equal(switches, analyzer.Evaluate(request).ShouldSwitch);
    }
}
