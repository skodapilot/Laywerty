using System.Globalization;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Tests.Detection;

namespace Laywerty.Core.Tests.Dictionaries;

public class TechnicalVocabularyTests
{
    private const Language En = Language.English;
    private const Language Ru = Language.Russian;

    internal static TechnicalVocabulary LoadSupplement()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        using var english = File.OpenText(Path.Combine(directory, "technical-en.txt"));
        using var russian = File.OpenText(Path.Combine(directory, "technical-ru.txt"));
        using var protectedTerms = File.OpenText(Path.Combine(directory, "technical-protected.txt"));
        return TechnicalVocabulary.Load(english, russian, protectedTerms);
    }

    private static TechnicalVocabulary Vocabulary(string english = "", string russian = "", string protectedTerms = "") =>
        TechnicalVocabulary.Load(new StringReader(english), new StringReader(russian), new StringReader(protectedTerms));

    [Fact]
    public void MembershipIsExactCaseInsensitiveAndLanguageScoped()
    {
        var vocabulary = Vocabulary("  nullability  \r\nNULLABILITY\n\n \n", "  архитектура\nАРХИТЕКТУРА\nёлка\n");

        Assert.True(vocabulary.Contains(En, "NULLABILITY"));
        Assert.True(vocabulary.Contains(Ru, "Архитектура"));
        Assert.True(vocabulary.Contains(Ru, "ЁЛКА"));
        Assert.False(vocabulary.Contains(Ru, "елка"));
        Assert.False(vocabulary.Contains(En, "nullabil"));
        Assert.False(vocabulary.Contains(En, "nullability "));
        Assert.False(vocabulary.Contains(Ru, "архитектуры"));
        Assert.False(vocabulary.Contains(En, "архитектура"));
        Assert.False(vocabulary.Contains(Ru, "nullability"));
        Assert.False(vocabulary.Contains((Language)42, "nullability"));
        Assert.False(vocabulary.Contains(En, ""));
        Assert.False(vocabulary.Contains(Ru, " "));
    }

    [Fact]
    public void ProtectionIsExactAndNeverSupplementaryLanguageEvidence()
    {
        var vocabulary = Vocabulary("async\nnameof\n", "LINQ\n", "\n async \nASYNC\nnameof\nLINQ\ngit\ndotnet\n");

        foreach (string token in new[] { "Async", "nameof", "LINQ", "git", "dotnet" })
        {
            Assert.True(vocabulary.IsProtected(token), token);
            Assert.False(vocabulary.Contains(En, token), token);
            Assert.False(vocabulary.Contains(Ru, token), token);
        }

        Assert.False(vocabulary.IsProtected("asyn"));
        Assert.False(vocabulary.IsProtected("asyncValue"));
        Assert.False(vocabulary.IsProtected("async."));
        Assert.False(vocabulary.IsProtected(""));
        Assert.False(vocabulary.IsProtected(" "));
    }

    [Fact]
    public void EmptyListsHaveNoEvidence()
    {
        var vocabulary = Vocabulary();
        Assert.False(vocabulary.Contains(En, "refactoring"));
        Assert.False(vocabulary.Contains(Ru, "разработка"));
        Assert.False(vocabulary.IsProtected("async"));
    }

    [Fact]
    public void MembershipDoesNotDependOnCurrentCulture()
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var vocabulary = Vocabulary("INTEROPERABILITY", protectedTerms: "LINQ");
            Assert.True(vocabulary.Contains(En, "interoperability"));
            Assert.True(vocabulary.IsProtected("linq"));
            Assert.False(vocabulary.IsProtected("lınq"));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData("архитектура", Ru)]
    [InlineData("конфигурация", Ru)]
    [InlineData("асинхронность", Ru)]
    [InlineData("произвольный", Ru)]
    [InlineData("разработка", Ru)]
    [InlineData("deserialization", En)]
    [InlineData("interoperability", En)]
    [InlineData("nullability", En)]
    [InlineData("refactoring", En)]
    public void SupplementaryWordsProvideDictionaryGradeBoundaryEvidence(string word, Language language)
    {
        var currentLanguage = language == En ? Ru : En;
        var vocabulary = LoadSupplement();
        var detector = DetectionFixtures.WithWords();
        string keys = DetectionFixtures.UnshiftedKeysFor(word, language)!;
        var input = DetectionFixtures.FromQwerty(keys, currentLanguage, currentLanguage, terminal: true);

        Assert.True(vocabulary.Contains(language, word));
        DetectionFixtures.Expect(detector, input, false);
        DetectionFixtures.Expect(detector, input with { TechnicalVocabulary = vocabulary }, true, word);
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void SupplementClosesPinnedGapsInBothLayouts()
    {
        var dictionary = DetectionFixtures.PinnedDictionary.Value;
        var vocabulary = LoadSupplement();
        var detector = new LanguageDetector(dictionary);
        foreach (var (word, language) in new[]
        {
            ("архитектура", Ru), ("конфигурация", Ru), ("асинхронность", Ru), ("произвольный", Ru),
            ("разработка", Ru), ("deserialization", En), ("interoperability", En), ("nullability", En), ("refactoring", En)
        })
        {
            var other = language == En ? Ru : En;
            Assert.False(dictionary.Contains(language, word), word);
            Assert.False(detector.IsDictionaryWord(word, language), word);
            string keys = DetectionFixtures.UnshiftedKeysFor(word, language)!;
            var wrong = DetectionFixtures.FromQwerty(keys, other, other);
            var right = DetectionFixtures.FromQwerty(keys, language, language);
            DetectionFixtures.Expect(detector, wrong with { TechnicalVocabulary = vocabulary }, true, word);
            DetectionFixtures.Expect(detector, right with { TechnicalVocabulary = vocabulary }, false, word);
        }
    }

    [Fact]
    public void SupplementSelectsPeeledProjectionAndPreservesCaseAndPunctuation()
    {
        var detector = DetectionFixtures.WithWords();
        // Используйте буквальное явное чтение для неподчинённой последовательности ключей.
        var input = new DetectionRequest(new("Hfphf,jnrf.", En),
            new("Разработкаюю", Ru) { TextWithoutTrailingKeys = "Разработка" }, null)
        {
            AllowInferredTrailingKeyPeeling = false,
            TechnicalVocabulary = LoadSupplement()
        };
        DetectionFixtures.Expect(detector, input, true, "Разработка.");
    }

    [Fact]
    public void SupplementaryOnlyEvidencePreservesLiteralPunctuationWhenBothProjectionsHaveSameCore()
    {
        var detector = DetectionFixtures.WithWords();
        var input = DetectionFixtures.FromQwerty("Deserialization/", Ru, terminal: true);
        Assert.EndsWith(".", input.Current.Text);
        DetectionFixtures.Expect(detector, input, false);
        DetectionFixtures.Expect(detector, input with { TechnicalVocabulary = LoadSupplement() }, true, "Deserialization.");
    }

    [Fact]
    public void BaseDictionaryProjectionTiesKeepLegacyBehaviorWithSupplementEnabled()
    {
        var detector = DetectionFixtures.WithWords("deserialization");
        var input = DetectionFixtures.FromQwerty("Deserialization/", Ru, terminal: true);
        DetectionFixtures.Expect(detector, input, true, "Deserialization/");
        Assert.Equal(detector.Detect(input), detector.Detect(input with { TechnicalVocabulary = LoadSupplement() }));
    }

    [Fact]
    public void SupplementaryIncumbentBlocksJunkOverride()
    {
        // Цель с высокой частотой и только n-граммами превосходит даже предоставленного кандидата, чья
        // запрещённая пара имеет -50 баллов.
        string plausible = string.Join('\n', Enumerable.Range('a', 8).Select(c => "there" + (char)c));
        var detector = DetectionFixtures.WithWords(plausible);
        var input = new DetectionRequest(new("льъы", Ru), new("there", En), null);
        DetectionFixtures.Expect(detector, input, true);
        var enabled = input with { TechnicalVocabulary = Vocabulary(russian: "льъы") };
        DetectionFixtures.Expect(detector, enabled, false);
        Assert.Equal(En, detector.Detect(enabled).ContextLanguage);
    }

    [Fact]
    public void DualAttestedWordsRetainNativeContext()
    {
        var detector = DetectionFixtures.WithWords("here", "");
        var input = DetectionFixtures.FromQwerty("here", Ru, Ru) with
        {
            TechnicalVocabulary = Vocabulary(russian: "руку")
        };
        DetectionFixtures.Expect(detector, input, false);
        DetectionFixtures.Expect(detector, input with { PreviousLanguage = En }, true, "here");
    }

    [Fact]
    public void SupplementDoesNotOverrideClosedShortWordLists()
    {
        var detector = DetectionFixtures.WithWords();
        var vocabulary = Vocabulary("vs\nyf\nzx\nq", "щл\nй");
        foreach (var input in new[]
        {
            DetectionFixtures.FromQwerty("vs", En, Ru),
            DetectionFixtures.FromQwerty("vs", En, En),
            DetectionFixtures.FromQwerty("yf", En, En),
            DetectionFixtures.FromQwerty("ok", En),
            DetectionFixtures.FromQwerty("zx", Ru),
            DetectionFixtures.FromQwerty("q", En),
            DetectionFixtures.FromQwerty("q", Ru)
        })
        {
            Assert.Equal(detector.Detect(input), detector.Detect(input with { TechnicalVocabulary = vocabulary }));
        }
    }

    [Fact]
    public void ProtectedCurrentTokenRetainsLiteralTextButAllowsManualConversion()
    {
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var input = new DetectionRequest(new("Nameof.", En),
            new("приветюю", Ru) { TextWithoutTrailingKeys = "привет" }, Ru)
        {
            AllowInferredTrailingKeyPeeling = false
        };
        DetectionFixtures.Expect(detector, input, true, "привет.");
        var enabled = input with { TechnicalVocabulary = LoadSupplement() };
        DetectionFixtures.Expect(detector, enabled, false, "Nameof.");
        Assert.Equal(Ru, detector.Detect(enabled).ContextLanguage);
        Assert.Null(detector.Detect(enabled with { PreviousLanguage = null }).ContextLanguage);
        Assert.Equal(new LayoutCandidate("привет.", Ru), detector.SwapTarget(enabled));
    }

    [Fact]
    public void ProtectedAlternativeDoesNotBecomeDictionaryEvidence()
    {
        var detector = DetectionFixtures.WithWords();
        var input = DetectionFixtures.FromQwerty("nameof", Ru, terminal: true);
        var vocabulary = Vocabulary("nameof", protectedTerms: "nameof");
        DetectionFixtures.Expect(detector, input, false);
        Assert.Equal(detector.Detect(input), detector.Detect(input with { TechnicalVocabulary = vocabulary }));
    }

    [Fact]
    public void ProtectionDoesNotRemoveExistingBaseDictionaryEvidence()
    {
        var detector = DetectionFixtures.WithWords("async");
        var input = DetectionFixtures.FromQwerty("async", Ru, terminal: true);
        DetectionFixtures.Expect(detector, input, true, "async");
        DetectionFixtures.Expect(detector, input with { TechnicalVocabulary = LoadSupplement() }, true, "async");
        Assert.True(detector.IsDictionaryWord("async", En));
    }

    [Fact]
    public void RealSupplementDoesNotAddMisspellingsOrProtectedLanguageWords()
    {
        var vocabulary = LoadSupplement();
        foreach (string word in new[] { "helo", "recieve", "definately", "пожалуста", "обновлние" })
        {
            Assert.False(vocabulary.Contains(En, word), word);
            Assert.False(vocabulary.Contains(Ru, word), word);
            Assert.False(vocabulary.IsProtected(word), word);
        }

        foreach (string token in new[] { "async", "nameof", "LINQ", "git", "dotnet" })
        {
            Assert.True(vocabulary.IsProtected(token), token);
            Assert.False(vocabulary.Contains(En, token), token);
            Assert.False(vocabulary.Contains(Ru, token), token);
        }
    }

    [Fact]
    public void SupplementDoesNotAffectInstantEvidence()
    {
        var vocabulary = LoadSupplement();
        var dictionary = WordDictionary.Load(new StringReader(""), new StringReader(""));
        var analyzer = new InstantCorrectionAnalyzer(dictionary);
        foreach (string reading in new[] { "deser", "deserialization", "nameof" })
        {
            var input = DetectionFixtures.FromQwerty(reading, Ru);
            var disabled = analyzer.Evaluate(input);
            Assert.False(disabled.ShouldSwitch);
            Assert.Equal(disabled, analyzer.Evaluate(input with { TechnicalVocabulary = vocabulary }));
        }
    }
}
