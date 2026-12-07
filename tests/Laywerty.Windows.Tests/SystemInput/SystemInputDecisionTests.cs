using System.Collections.Immutable;
using Laywerty.Core;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;
using Laywerty.Windows.Layouts;
using Laywerty.Windows.SystemInput;

namespace Laywerty.Windows.Tests.SystemInput;

public class SystemInputDecisionTests
{
    private static readonly LayoutDescriptor Us = new(
        LayoutProjection.UsId, "English (US QWERTY)", Language.English, LayoutSupport.Supported);
    private static readonly LayoutDescriptor Ru = new(
        LayoutProjection.RussianId, "Russian (ЙЦУКЕН)", Language.Russian, LayoutSupport.Supported);

    [Fact]
    public void WrongLayoutWordSwitchesLayoutAndReplacement()
    {
        var fixture = new Fixture();

        CorrectedWord? result = fixture.Decision.EvaluateBoundary("Ghbdtn", Us, Ru, previousLanguage: null);

        Assert.NotNull(result);
        Assert.Equal("Привет", result.Value.Replacement);
        Assert.Equal(LayoutProjection.RussianId, result.Value.TargetLayoutId);
        Assert.True(result.Value.SwitchLayout);
        Assert.False(result.Value.WasLearned);
    }

    [Fact]
    public void CorrectWordReturnsNull()
    {
        var fixture = new Fixture();

        CorrectedWord? result = fixture.Decision.EvaluateBoundary("hello", Us, Ru, previousLanguage: Language.English);

        Assert.Null(result);
    }

    [Theory]
    [InlineData("http", "реез")]
    [InlineData("https", "реезы")]
    [InlineData("HTTP", "РЕЕЗ")]
    [InlineData("pdf", "зва")]
    public void CommonAbbreviationsPreserveCaseAtInputStart(string token, string wrongLayout)
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Settings.IsTypoCorrectionEnabled = true;

        Assert.Null(fixture.Decision.EvaluateBoundary(token, Us, Ru, Language.English,
            capitalizeSentenceStart: true));
        Assert.Equal(new CorrectedWord(token, Us.Id, true, false),
            fixture.Decision.EvaluateBoundary(wrongLayout, Ru, Us, Language.Russian,
                capitalizeSentenceStart: true));
        if (token.Length >= InstantCorrectionAnalyzer.MinLength)
            Assert.Equal(new CorrectedWord(token, Us.Id, true, false),
                fixture.Decision.EvaluateInstant(wrongLayout, Ru, Us, Language.Russian,
                    token.Length, capitalizeSentenceStart: true));
    }

    [Theory]
    [InlineData("авиаперелет", "авиаперелёт")]
    [InlineData("Трехзвездочный", "Трёхзвёздочный")]
    [InlineData("все", null)]
    [InlineData("осел", null)]
    [InlineData("трехзвездный", null)]
    [InlineData("авиаперелёт", null)]
    public void YoficatorUsesUnambiguousDictionaryVariants(string word, string? expected)
    {
        var dictionary = WordDictionary.Load(new StringReader("hello"),
            new StringReader("авиаперелёт\nтрёхзвёздочный\nвсе\nвсё\nосел\nосёл\nтрёхзвездный\nтрехзвёздный"));
        var fixture = new Fixture(dictionary);
        fixture.Settings.IsYoficatorEnabled = true;

        CorrectedWord? result = fixture.Decision.EvaluateBoundary(word, Ru, Us, previousLanguage: Language.Russian);

        if (expected is null)
        {
            Assert.Null(result);
            return;
        }

        Assert.Equal(new CorrectedWord(expected, Ru.Id, false, false), result);
    }

    [Fact]
    public void YoficatorDoesNotRestoreWhenDisabled()
    {
        var dictionary = WordDictionary.Load(new StringReader("hello"), new StringReader("авиаперелёт"));
        var fixture = new Fixture(dictionary);
        fixture.Settings.IsYoficatorEnabled = false;

        Assert.Null(fixture.Decision.EvaluateBoundary("авиаперелет", Ru, Us, previousLanguage: Language.Russian));
    }

    [Theory]
    [InlineData("ежик", "Ёжик")]
    [InlineData("ЕЖик", "Ёжик")]
    [InlineData("ежик.", "Ёжик.")]
    [InlineData("ЕЖик,", "Ёжик,")]
    [InlineData("еще", "Ещё")]
    public void SmartCaseAndYoficatorComposeAtSentenceStart(string word, string expected)
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Settings.IsYoficatorEnabled = true;

        Assert.Equal(new CorrectedWord(expected, Ru.Id, false, false),
            fixture.Decision.EvaluateBoundary(word, Ru, Us, Language.Russian, capitalizeSentenceStart: true));
    }

    [Fact]
    public void LearnableInstantWordCanFireBeforeBoundary()
    {
        var fixture = new Fixture();

        CorrectedWord? result = fixture.Decision.EvaluateInstant("ghbdtn", Us, Ru, previousLanguage: null, bufferedKeyCount: 6);

        Assert.NotNull(result);
        Assert.Equal("привет", result.Value.Replacement);
        Assert.Equal(LayoutProjection.RussianId, result.Value.TargetLayoutId);
        Assert.True(result.Value.SwitchLayout);
        Assert.False(result.Value.WasLearned);
    }

    [Fact]
    public void DeclinesWhenPairCannotResolve()
    {
        var fixture = new Fixture();
        // У неоднозначной раскладки нет стабильного идентификатора, поэтому пару отображений нельзя
        // определить, даже если языки различаются.
        var ambiguous = new LayoutDescriptor(null, "English (ambiguous)", Language.English, LayoutSupport.Ambiguous);

        CorrectedWord? result = fixture.Decision.EvaluateBoundary("ghbdtn", ambiguous, Ru, previousLanguage: null);

        Assert.Null(result);
    }

    [Fact]
    public void ManualConvertsWrongLayoutWord()
    {
        var fixture = new Fixture();

        CorrectedWord? result = fixture.Decision.EvaluateManual("Ghbdtn", Us, Ru, previousLanguage: null);

        Assert.NotNull(result);
        Assert.Equal("Привет", result.Value.Replacement);
        Assert.Equal(LayoutProjection.RussianId, result.Value.TargetLayoutId);
        Assert.True(result.Value.SwitchLayout);
        Assert.False(result.Value.WasLearned);
    }

    [Fact]
    public void ManualDeclinesWhenPairCannotResolve()
    {
        var fixture = new Fixture();
        var ambiguous = new LayoutDescriptor(null, "English (ambiguous)", Language.English, LayoutSupport.Ambiguous);

        CorrectedWord? result = fixture.Decision.EvaluateManual("ghbdtn", ambiguous, Ru, previousLanguage: null);

        Assert.Null(result);
    }

    private sealed class Fixture
    {
        public SwitcherSettings Settings { get; } = new()
        {
            ActiveLayoutIds = [LayoutProjection.UsId, LayoutProjection.RussianId]
        };

        public SystemInputDecision Decision { get; }

        public Fixture(IWordDictionary? dictionary = null)
        {
            dictionary ??= new DictionaryFixture();
            Decision = new SystemInputDecision(
                new LanguageDetector(dictionary),
                new InstantCorrectionAnalyzer(dictionary),
                new ExceptionsService(Settings),
                Settings,
                dictionary, new TypoCorrector(new TestTypoLexicon(), dictionary));
        }
    }

    [Fact]
    public void TypoCorrectionRunsOnlyAtBoundaryWhenEnabled()
    {
        var fixture = new Fixture();
        Assert.Null(fixture.Decision.EvaluateBoundary("teh", Us, Ru, Language.English));
        fixture.Settings.IsTypoCorrectionEnabled = true;
        Assert.Null(fixture.Decision.EvaluateInstant("teh", Us, Ru, Language.English, 3));
        Assert.Equal(new CorrectedWord("the", Us.Id, false, false),
            fixture.Decision.EvaluateBoundary("teh", Us, Ru, Language.English));
        Assert.True(fixture.Decision.EvaluateManual("teh", Us, Ru, Language.English)!.Value.SwitchLayout);
    }

    [Fact]
    public void LearnedExceptionProtectsTypoOnlyWhenLearningEnabled()
    {
        var fixture = new Fixture();
        fixture.Settings.IsTypoCorrectionEnabled = true;
        fixture.Settings.IsLearningEnabled = true;
        fixture.Settings.AutoLearned["teh"] = "the";

        Assert.Null(fixture.Decision.EvaluateBoundary("teh", Us, Ru, Language.English));

        fixture.Settings.IsLearningEnabled = false;
        Assert.Equal("the", fixture.Decision.EvaluateBoundary("teh", Us, Ru, Language.English)?.Replacement);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestingWordSwitchesOnlyFromWrongLayout(bool typoCorrectionEnabled)
    {
        string? directory = Environment.GetEnvironmentVariable("LAYWERTY_DICTIONARY_DIRECTORY");
        using TextReader english = directory is null
            ? new StringReader("testing\nhello") : File.OpenText(Path.Combine(directory, "en_US.txt"));
        using TextReader russian = directory is null
            ? new StringReader("привет\nмир") : File.OpenText(Path.Combine(directory, "ru_RU.txt"));
        var fixture = new Fixture(WordDictionary.Load(english, russian));
        fixture.Settings.IsTypoCorrectionEnabled = typoCorrectionEnabled;

        Assert.Equal(new CorrectedWord("testing", Us.Id, true, false),
            fixture.Decision.EvaluateBoundary("еуыештп", Ru, Us, Language.Russian));
        Assert.Null(fixture.Decision.EvaluateBoundary("testing", Us, Ru, Language.Russian));
    }

    [Fact]
    public void TypoCorrectionDoesNotOverrideLayoutDecision()
    {
        var fixture = new Fixture();
        fixture.Settings.IsTypoCorrectionEnabled = true;
        Assert.Equal(new CorrectedWord("привет", Ru.Id, true, false),
            fixture.Decision.EvaluateBoundary("ghbdtn", Us, Ru, null));
    }

    [Fact]
    public void TypoCorrectionDoesNotOverrideExistingLiteralCorrections()
    {
        var dictionary = WordDictionary.Load(new StringReader("hello"), new StringReader("ёлка"));
        var fixture = new Fixture(dictionary);
        fixture.Settings.IsTypoCorrectionEnabled = true;
        fixture.Settings.IsYoficatorEnabled = true;
        Assert.Equal(new CorrectedWord("ёлка", Ru.Id, false, false),
            fixture.Decision.EvaluateBoundary("елка", Ru, Us, Language.Russian));
    }

    private sealed class DictionaryFixture : IWordDictionary
    {
        public bool Contains(Language language, string word) =>
            language == Language.Russian && word is "привет" or "мир" ||
            language == Language.English && word == "hello";

        public bool HasPrefix(Language language, string prefix) =>
            language == Language.Russian && "привет".StartsWith(prefix, StringComparison.Ordinal);

        public IReadOnlySet<string> GetPossibleBigrams(Language language) => ImmutableHashSet<string>.Empty;

        public IReadOnlySet<string> GetPlausibleBigrams(Language language) => language == Language.English
            ? ImmutableHashSet.Create("no", "ov", "ve", "el", "he", "ll", "lo")
            : ImmutableHashSet<string>.Empty;
    }
}

internal sealed class TestTypoLexicon : ITypoLexicon
{
    public bool IsAvailable(Language language) => language is Language.English or Language.Russian;
    public bool IsKnown(Language language, string word) =>
        language == Language.English && word is "the" or "own" || language == Language.Russian && word == "елки";
    public bool IsSuggestionAllowed(Language language, string word) => IsKnown(language, word);
    public IReadOnlyList<TypoCandidate> FindClosest(Language language, string word, int maxEditDistance) =>
        word switch
        {
            "teh" or "ghbdtn" when language == Language.English => [new("the", 1, 1000)],
            "ows" when language == Language.English => [new("own", 1, 1000)],
            "елка" when language == Language.Russian => [new("елки", 1, 1000)],
            _ => []
        };
}
