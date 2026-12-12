using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Tests.Dictionaries;
using Xunit.Abstractions;

namespace Laywerty.Core.Tests.Detection;

public class InstantCorrectionTests(ITestOutputHelper output)
{
    private const Language En = Language.English;
    private const Language Ru = Language.Russian;

    [Fact]
    public void AmbiguousPrefixDoesNotTriggerInstantCorrection()
    {
        var analyzer = WithWords("ghbdx", "привет");
        Expect(analyzer, DetectionFixtures.FromQwerty("ghbd", En), false, InstantSilenceReason.OwnIsWord);
        Expect(WithWords(russian: "привет"), DetectionFixtures.FromQwerty("ghbd", En), true);
    }

    [Theory]
    [InlineData("qxat")]
    [InlineData("qxate")]
    public void CurrentWordOrPrefixWins(string dictionaryWord)
    {
        // Запрещённый собственный биграмм не должен опровергать точные или префиксные доказательства.
        var input = new DetectionRequest(new("qxat", En), new("привет", Ru), Ru);
        Expect(WithWords(dictionaryWord, "привет"), input, false, InstantSilenceReason.OwnIsWord);
        Expect(WithWords(russian: "привет"), input, true);
    }

    [Fact]
    public void ExactGithubReadingSwitchesDespitePlausibleRussianBigrams()
    {
        string russian = string.Join('\n', Enumerable.Range('а', 8).Select(c => $"{(char)c}пшерги"));
        var analyzer = WithWords("github", russian);

        Expect(analyzer, DetectionFixtures.FromQwerty("githu", Ru, Ru), false, InstantSilenceReason.JunkGate);
        Expect(analyzer, DetectionFixtures.FromQwerty("github", Ru, Ru), true);
    }

    [Theory]
    [InlineData("пшерги")]
    [InlineData("пшергино")]
    public void ExactGithubReadingDoesNotOverrideKnownRussianWordOrPrefix(string russian)
    {
        var analyzer = WithWords("github", russian);

        Expect(analyzer, DetectionFixtures.FromQwerty("github", Ru, Ru), false, InstantSilenceReason.OwnIsWord);
    }

    [Theory]
    [InlineData("qxat")]
    [InlineData("qxate")]
    public void LearnedEvidenceRespectsIncumbent(string dictionaryWord)
    {
        var input = new DetectionRequest(new("qxat", En), new("абвг", Ru), null)
        {
            InstantLearnedWords = Learned(Ru, "абвг")
        };
        Expect(WithWords(dictionaryWord), input, false, InstantSilenceReason.OwnIsWord);
        Expect(WithWords(), input, true, learned: true);
    }

    [Theory]
    [InlineData(3, false, null)]
    [InlineData(4, true, null)]
    [InlineData(20, true, null)]
    [InlineData(21, false, InstantSilenceReason.TooLong)]
    public void PhysicalKeyCountControlsBothLengthGates(int count, bool shouldSwitch, InstantSilenceReason? reason)
    {
        var input = DetectionFixtures.FromQwerty("ghbdtn", En) with { BufferedKeyCount = count };
        Expect(WithWords(russian: "привет"), input, shouldSwitch, reason);
        Expect(WithWords(), input with { InstantLearnedWords = Learned(Ru, "привет") },
            shouldSwitch, reason, learned: shouldSwitch);
    }

    [Fact]
    public void TextOnlyFallbackCountsGraphemesRatherThanCodeUnits()
    {
        var input = new DetectionRequest(new("q\u0301bc", En), new("привет", Ru), null);
        var analyzer = WithWords(russian: "привет");
        Expect(analyzer, input, false);
        Expect(analyzer, input with { BufferedKeyCount = 4 }, true);
        Expect(analyzer, input with { Current = new(new string('q', 21), En) }, false, InstantSilenceReason.TooLong);
    }

    [Theory]
    [InlineData("")]
    [InlineData("NASA")]
    [InlineData("1234")]
    [InlineData("snake_case")]
    public void SkipGatePrecedesLearnedBypass(string current)
    {
        var input = new DetectionRequest(new(current, En), new("привет", Ru), null)
        {
            BufferedKeyCount = 4,
            InstantLearnedWords = Learned(Ru, "привет")
        };
        Expect(WithWords(russian: "привет"), input, false, InstantSilenceReason.ShouldSkip);
    }

    [Theory]
    [InlineData("abcder", true, null)] // Соб SCORE = 5; префикс SCORE = 35; разрыв = 30
    [InlineData("abcath", false, InstantSilenceReason.OwnIsWord)] // Соб SCORE = 6
    public void ExactScoreThresholdsAreInclusive(string own, bool shouldSwitch, InstantSilenceReason? reason)
    {
        var input = new DetectionRequest(new(own, En), new("фффф", Ru), En);
        Expect(WithWords(russian: "ффффф"), input, shouldSwitch, reason);
    }

    [Fact]
    public void CandidateMustClearFloorEvenWithPrefixEvidence()
    {
        var input = new DetectionRequest(new("qxat", En), new("цщ", Ru), null) { BufferedKeyCount = 4 };
        // Префикс = 35, запрещённый биграмм = -50.
        Expect(WithWords(russian: "цщаф"), input, false, InstantSilenceReason.BelowFloor);
        // Подтверждённое двухбуквенное слово = 84, запрещённый биграмм = -50.
        Expect(WithWords(russian: "цщ"), input, false, InstantSilenceReason.BelowFloor);
        // Подтверждённое четырёхбуквенное слово = 88, та же пенальти = -50.
        Expect(WithWords(russian: "цщаф"), input with { Alternative = new("цщаф", Ru) }, true);
    }

    [Fact]
    public void CandidateNeedsDictionaryOrPrefixValidationEvenWithHighNGramScore()
    {
        var input = new DetectionRequest(new("qxat", En), new("привет", Ru), null);
        Expect(WithWords(), input, false, InstantSilenceReason.CandidateNotValidated);
        Expect(WithWords(russian: "приветствие"), input, true);
    }

    [Fact]
    public void InstantLearnedEvidenceBypassesJunkGateAndScoreCeilingButBoundaryEvidenceDoesNot()
    {
        // 'ther' — чистый внесловарный вариант: его биграммы встречаются в восьми разных словах, но оно не
        // является ни словом, ни префиксом.
        string english = string.Join('\n', Enumerable.Range('a', 8).Select(c => $"{(char)c}ther"));
        var analyzer = WithWords(english);
        var input = new DetectionRequest(new("ther", En), new("абвг", Ru), Ru);
        var evidence = Learned(Ru, "абвг");
        Expect(analyzer, input with { LearnedWords = evidence }, false, InstantSilenceReason.JunkGate);
        Expect(analyzer, input with { InstantLearnedWords = evidence }, true, learned: true);
        Expect(analyzer, input with { InstantLearnedWords = Learned(En, "абвг") }, false, InstantSilenceReason.JunkGate);

        // При отсутствии правдоподобных пар n-грамм всё ещё превосходят потолок.
        Expect(WithWords(), input, false, InstantSilenceReason.OwnIsWord);
        Expect(WithWords(), input with { InstantLearnedWords = evidence }, true, learned: true);
    }

    [Fact]
    public void LearnedEvidenceMatchesWholeLowercasedCandidateAndPreservesLiteralCase()
    {
        var analyzer = WithWords();
        var input = new DetectionRequest(new("qxat", En), new("Абвг", Ru), null);
        Expect(analyzer, input with { InstantLearnedWords = Learned(Ru, "абвгд") }, false,
            InstantSilenceReason.CandidateNotValidated);
        Expect(analyzer, input with { InstantLearnedWords = Learned(Ru, "абв") }, false,
            InstantSilenceReason.CandidateNotValidated);
        Expect(analyzer, input with { InstantLearnedWords = Learned(Ru, "абвг") }, true, learned: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("cleeх")] // Кириллическая х смешана с латиницей.
    public void InvalidCandidateCannotUseLearnedEvidence(string candidate)
    {
        var input = new DetectionRequest(new("фываю", Ru), new(candidate, En), null)
        {
            InstantLearnedWords = Learned(En, candidate)
        };
        Expect(WithWords(candidate), input, false, InstantSilenceReason.MixedScript);
    }

    [Fact]
    public void SameLayoutIsNotAnAlternative()
    {
        var input = new DetectionRequest(new("qxat", En), new("hello", En), null)
        {
            InstantLearnedWords = Learned(En, "hello")
        };
        Expect(WithWords("hello"), input, false, InstantSilenceReason.CandidateNotValidated);
    }

    [Fact]
    public void OrdinaryPathUsesLiteralReadingWithoutBoundaryPeelingOrContextBias()
    {
        var analyzer = WithWords(russian: "привет");
        var input = DetectionFixtures.FromQwerty("Ghbdtn", En, En, terminal: true);
        Expect(analyzer, input, true);
        Expect(analyzer, input with { PreviousLanguage = Ru }, true);
        Expect(analyzer, input with { PreviousLanguage = null }, true);

        // Даже явно переданное отображение без завершающих символов не может подтвердить полное представление
        // в режиме мгновенной коррекции.
        input = input with { Alternative = new("Привет.", Ru) { TextWithoutTrailingKeys = "Привет" } };
        Expect(analyzer, input, false, InstantSilenceReason.CandidateNotValidated);
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void PinnedExactAlternativeCanCorrectPlausibleButUnknownSourceBeforeSpace()
    {
        var dictionary = DetectionFixtures.PinnedDictionary.Value;
        var analyzer = new InstantCorrectionAnalyzer(dictionary);
        foreach (string word in new[] { "combobox", "hello" })
        {
            var fire = FirstFire(analyzer, word, Ru);
            Assert.NotNull(fire);
            Assert.InRange(fire.Value.Length, 4, word.Length);
            Assert.Equal(word[..fire.Value.Length], fire.Value.Result.Replacement);
        }
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void PinnedGoldenInstantCorrectionsAndIntentionalDeferrals()
    {
        var dictionary = DetectionFixtures.PinnedDictionary.Value;
        var analyzer = new InstantCorrectionAnalyzer(dictionary);
        foreach (var (keys, layout, target) in new (string, Language, string)[]
        {
            ("ghbdtn", En, "привет"),
            ("cgfcb,j", En, "спасибо"),
            ("word", Ru, "word"),
            ("hf,jnf", En, "работа")
        })
        {
            var fire = FirstFire(analyzer, keys, layout);
            Assert.NotNull(fire);
            Assert.InRange(fire.Value.Length, 4, Math.Min(7, keys.Length));
            Assert.Equal(target[..fire.Value.Length], fire.Value.Result.Replacement);
            output.WriteLine($"{keys}: fired at {fire.Value.Length} -> {fire.Value.Result.Replacement}");
        }

        DetectionFixtures.Expect(new LanguageDetector(dictionary), DetectionFixtures.FromQwerty("hello", Ru), true, "hello");

        // Собственный чистый OOV типографская ошибка префикса и поле Bloom ложного положительного результата.
        Assert.Null(FirstFire(analyzer, "tecnm", Ru));
        Assert.Equal("еуст", DetectionFixtures.FromQwerty("tecn", Ru).Current.Text);
        Expect(analyzer, DetectionFixtures.FromQwerty("tecn", Ru), false, InstantSilenceReason.JunkGate);
        Assert.Null(FirstFire(analyzer, "erfposdf", Ru));
        foreach (var (keys, layout) in new[] { ("dp]zhty", Ru), ("pirojki", En) })
            Assert.Null(FirstFire(analyzer, keys, layout));
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void PinnedPlausibleBigramAndLearningRegressions()
    {
        var dictionary = DetectionFixtures.PinnedDictionary.Value;
        var analyzer = new InstantCorrectionAnalyzer(dictionary);
        var clear = DetectionFixtures.FromQwerty("clear", Ru);
        Assert.Equal("сдуфк", clear.Current.Text);
        Assert.True(JunkMeter.IsClean(clear.Current.Text, Ru, dictionary.GetPossibleBigrams(Ru)));
        Assert.False(JunkMeter.IsClean(clear.Current.Text, Ru, dictionary.GetPlausibleBigrams(Ru)));
        Expect(analyzer, clear, true);
        Expect(analyzer, clear with { InstantLearnedWords = Learned(En, "clear") }, true, learned: true);

        var omsk = DetectionFixtures.FromQwerty("jvcr", Ru);
        Assert.Equal("омск", omsk.Current.Text);
        Assert.False(analyzer.Evaluate(omsk with { InstantLearnedWords = Learned(En, "jvcr") }).ShouldSwitch);
        var shortInput = DetectionFixtures.FromQwerty("cle", Ru) with { InstantLearnedWords = Learned(En, "cle") };
        Expect(analyzer, shortInput, false);

        var novy = DetectionFixtures.FromQwerty("yjds", En);
        Assert.True(JunkMeter.IsClean(novy.Current.Text, En, dictionary.GetPossibleBigrams(En)));
        Assert.False(JunkMeter.IsClean(novy.Current.Text, En, dictionary.GetPlausibleBigrams(En)));
        Expect(analyzer, novy, true);

        // Фиктивный фиксированный элемент обучения OOV на границе не получает обходной путь от мгновенных
        // доказательств.
        var boundary = new LanguageDetector(dictionary);
        var blurf = DetectionFixtures.FromQwerty("blurf", Ru);
        var evidence = Learned(En, "blurf");
        DetectionFixtures.Expect(boundary, blurf with { InstantLearnedWords = evidence }, false);
        DetectionFixtures.Expect(boundary, blurf with { LearnedWords = evidence }, true);
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void PinnedNativeWordsNeverFireInstantCorrection()
    {
        string directory = Environment.GetEnvironmentVariable(PinnedCorpusTests.ResourceDirectoryVariable)!;
        var analyzer = new InstantCorrectionAnalyzer(DetectionFixtures.PinnedDictionary.Value);
        foreach (var (file, layout) in new[] { ("en_US.txt", En), ("ru_RU.txt", Ru) })
        {
            string[] words = File.ReadLines(Path.Combine(directory, file))
                .Where(line => line.Length > 0).Take(2000).Select(line => line.Trim())
                .Where(word => word.Length > 0).ToArray();
            Assert.Equal(2000, words.Length);
            int checkedCount = 0;
            var hits = new List<string>();
            foreach (string word in words)
            {
                string? keys = DetectionFixtures.UnshiftedKeysFor(word, layout);
                if (keys == null || keys.Length < 4)
                    continue;
                checkedCount++;
                var fire = FirstFire(analyzer, keys, layout);
                if (fire != null)
                    hits.Add($"{word}: fired at {fire.Value.Length} -> {fire.Value.Result.Replacement}");
            }
            output.WriteLine($"{layout}: {checkedCount} checked, {words.Length - checkedCount} skipped, {hits.Count} false positives.");
            Assert.InRange(checkedCount, 1500, 2000);
            Assert.Empty(hits);
        }
    }

    private static (int Length, DetectionResult Result)? FirstFire(InstantCorrectionAnalyzer analyzer, string keys, Language layout)
    {
        for (int length = 4; length <= keys.Length; length++)
        {
            var input = DetectionFixtures.FromQwerty(keys[..length], layout) with { BufferedKeyCount = length };
            var result = analyzer.Evaluate(input);
            if (result.ShouldSwitch)
                return (length, result);
        }
        return null;
    }

    private static IReadOnlyDictionary<Language, IReadOnlySet<string>> Learned(Language language, string word) =>
        new Dictionary<Language, IReadOnlySet<string>> { [language] = new HashSet<string> { word } };

    private static InstantCorrectionAnalyzer WithWords(string english = "", string russian = "") =>
        new(WordDictionary.Load(new StringReader(english), new StringReader(russian)));

    private static void Expect(InstantCorrectionAnalyzer analyzer, DetectionRequest input, bool shouldSwitch,
        InstantSilenceReason? reason = null, bool learned = false)
    {
        var result = analyzer.Evaluate(input);
        Assert.Equal(shouldSwitch, result.ShouldSwitch);
        var expected = shouldSwitch ? input.Alternative : input.Current;
        Assert.Equal(expected.Language, result.TargetLanguage);
        Assert.Equal(expected.Text, result.Replacement);
        Assert.Equal(reason, result.SilenceReason);
        Assert.Equal(learned, result.WasLearned);
        Assert.Equal(input.PreviousLanguage, result.ContextLanguage);
    }
}
