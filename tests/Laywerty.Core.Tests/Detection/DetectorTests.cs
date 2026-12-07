using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Tests.Dictionaries;

namespace Laywerty.Core.Tests.Detection;

internal static class DetectionFixtures
{
    // Закрепленная карта исследований Swift использует физическую идентичность клавиатуры US QWERTY.
    // Сохраните эту проверку только для тестирования: детектор получает явные показания.
    private const string Qwerty = "qwertyuiop[]asdfghjkl;'zxcvbnm,.`QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>~/?";
    private const string Russian = "йцукенгшщзхъфывапролджэячсмитьбюёЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮЁ.,";

    // Обратная карта корпуса верхнего уровня использует только ключи, способные к написанию букв без Shift.
    internal static string? UnshiftedKeysFor(string word, Language language)
    {
        const int unshiftedCount = 33;
        string alphabet = (language == Language.English ? Qwerty : Russian)[..unshiftedCount];
        if (word.Any(c => !alphabet.Contains(c)))
            return null;
        return new string(word.Select(c => Qwerty[alphabet.IndexOf(c)]).ToArray());
    }

    internal static readonly Lazy<IWordDictionary> PinnedDictionary = new(() =>
    {
        string directory = Environment.GetEnvironmentVariable(PinnedCorpusTests.ResourceDirectoryVariable)!;
        using var english = File.OpenText(Path.Combine(directory, "en_US.txt"));
        using var russian = File.OpenText(Path.Combine(directory, "ru_RU.txt"));
        return WordDictionary.Load(english, russian);
    });

    internal static DetectionRequest FromQwerty(string keys, Language current, Language? previous = null, bool terminal = false)
    {
        string russian = new(keys.Select(key =>
        {
            int index = Qwerty.IndexOf(key);
            return index >= 0 ? Russian[index] : key;
        }).ToArray());
        var en = new LayoutCandidate(keys, Language.English);
        var ru = new LayoutCandidate(russian, Language.Russian);
        return current == Language.English ? new(en, ru, previous, terminal) : new(ru, en, previous, terminal);
    }

    internal static LanguageDetector WithWords(string english = "", string russian = "") =>
        new(WordDictionary.Load(new StringReader(english), new StringReader(russian)));

    internal static void Expect(LanguageDetector detector, DetectionRequest input, bool shouldSwitch, string? replacement = null)
    {
        var result = detector.Detect(input);
        Assert.True(shouldSwitch == result.ShouldSwitch,
            $"'{input.Current.Text}' ({input.Current.Language}) -> '{input.Alternative.Text}' ({input.Alternative.Language}), " +
            $"context {input.PreviousLanguage}: expected switch={shouldSwitch}, got {result}.");
        Assert.Equal(shouldSwitch ? input.Alternative.Language : input.Current.Language, result.TargetLanguage);
        Assert.Equal(replacement ?? (shouldSwitch ? input.Alternative.Text : input.Current.Text), result.Replacement);
    }
}

public class DetectorTests
{
    private const Language En = Language.English;
    private const Language Ru = Language.Russian;

    [Fact]
    public void CorrectIncumbentWordIsPreserved()
    {
        var detector = DetectionFixtures.WithWords("here\nkey\nbye\nnext", "руку\nлуню\nиную\nтучею");
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("here", Ru, Ru), false);
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("here", Ru, En), true, "here");
        foreach (string word in new[] { "key.", "bye.", "next." })
            DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty(word, En, Ru), false);
    }

    [Theory]
    [InlineData("fkujkjv", "алголом", false, false)] // Новый OOV, разрыв по оценке 9
    [InlineData("fyujkjq", "анголой", false, true)] // Новый OOV, разрыв по оценке 10
    [InlineData("dnthitve", "втершему", true, false)] // Текущий словарь, разрыв по оценке 24
    [InlineData("but", "иге", true, true)] // Текущий словарь, разрыв по оценке 25
    public void ScoreGapsUseExactUpstreamThresholds(string keys, string russian, bool incumbentHit, bool shouldSwitch)
    {
        var detector = DetectionFixtures.WithWords(keys, incumbentHit ? russian : "");
        var input = DetectionFixtures.FromQwerty(keys, Ru, incumbentHit ? En : null);
        Assert.Equal(russian, input.Current.Text);
        DetectionFixtures.Expect(detector, input, shouldSwitch);
    }

    [Fact]
    public void TrailingPunctuationIsPreserved()
    {
        var detector = DetectionFixtures.WithWords(russian: "привет\nтакже\nбот");
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("ghbdtn.", En), true, "привет.");
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("ghbdtn,", En), true, "привет,");
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("ghbdtn", En), true, "привет");
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("nfr;t", En), true, "также");
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty(",jn", En), true, "бот");
        Assert.False(LanguageDetector.ShouldSkip("руддщ"));
    }

    [Fact]
    public void WholeReadingWinsADictionaryScoreTie()
    {
        var detector = DetectionFixtures.WithWords(russian: "длинноеслово\nдлинноесловою");
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("lkbyyjtckjdj.", En), true, "длинноесловою");
    }

    [Theory]
    [InlineData("NASA")]
    [InlineData("XN")]
    [InlineData("12345")]
    [InlineData("0xCAFE")]
    [InlineData("https://example.com")]
    [InlineData("name@example.com")]
    [InlineData("camelCase")]
    [InlineData("PascalCase")]
    [InlineData("snake_case")]
    [InlineData("/model")]
    [InlineData("~/script")]
    [InlineData(".txt")]
    [InlineData(".vjhf")]
    [InlineData(".yfz")]
    [InlineData(".hbcn")]
    [InlineData(".yjif")]
    [InlineData(".ysq")]
    [InlineData(".ut")]
    public void SkippedTokensRemainUnchanged(string text)
    {
        Assert.True(LanguageDetector.ShouldSkip(text));
        // Альтернатива с высокой оценкой не должна обходить порт пропуска.
        var input = new DetectionRequest(new(text, En), new("привет", Ru), En);
        DetectionFixtures.Expect(DetectionFixtures.WithWords(russian: "привет"), input, false);
    }

    [Theory]
    [InlineData("XNj", "ЧТо")]
    [InlineData("GHjdthm", "ПРоверь")]
    [InlineData("Ghbdtn", "Привет")]
    public void LateShiftAndLiteralCaseArePreserved(string keys, string expected)
    {
        Assert.False(LanguageDetector.ShouldSkip(keys));
        DetectionFixtures.Expect(DetectionFixtures.WithWords(russian: "что\nпроверь\nпривет"),
            DetectionFixtures.FromQwerty(keys, En), true, expected);
    }

    [Theory]
    [InlineData("d", En, En, null)]
    [InlineData("d", En, null, "в")]
    [InlineData("b", En, Ru, "и")]
    [InlineData("yf", En, En, "на")]
    [InlineData("yt", En, null, "не")]
    [InlineData("ok", En, null, null)]
    [InlineData("zx", En, null, null)]
    [InlineData("vs", En, En, null)]
    [InlineData("vs", En, Ru, "мы")]
    [InlineData("Vs", En, null, "Мы")]
    [InlineData("vs", En, null, null)]
    [InlineData("kb", En, Ru, "ли")]
    [InlineData("dj", En, Ru, "во")]
    [InlineData("vs", Ru, En, null)]
    [InlineData("of", En, En, null)]
    [InlineData("of", En, Ru, null)]
    [InlineData("of", Ru, null, null)]
    [InlineData("of", Ru, Ru, null)]
    [InlineData("of", Ru, En, "of")]
    [InlineData("he", Ru, Ru, null)]
    [InlineData("he", En, En, null)]
    public void ShortWordsAndConflictPairsUseClosedLists(string keys, Language layout, Language? previous, string? replacement)
    {
        var detector = DetectionFixtures.WithWords("yf\nyt\nzx\nvs\nkb\ndj", "щл");
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty(keys, layout, previous), replacement != null, replacement);
    }

    [Fact]
    public void NeutralConflictPairUsesActualFirstShiftWhenSupplied()
    {
        var detector = DetectionFixtures.WithWords();
        var request = DetectionFixtures.FromQwerty("Vs", En) with { FirstKeyShifted = false };
        DetectionFixtures.Expect(detector, request, false);
        request = DetectionFixtures.FromQwerty("vs", En) with { FirstKeyShifted = true };
        DetectionFixtures.Expect(detector, request, true, "мы");
    }

    [Fact]
    public void MixedScriptAndInterruptedCoresAreRejected()
    {
        var detector = DetectionFixtures.WithWords("don't\nmodel\njen", "привet\nбоут");
        Assert.True(LanguageDetector.IsMixedScript("привet"));
        Assert.False(LanguageDetector.IsMixedScript("привет"));
        Assert.Null(LanguageDetector.Core("model/path"));
        Assert.Null(LanguageDetector.Core("a;b"));
        Assert.Null(LanguageDetector.Core("--flag=value"));
        Assert.Null(LanguageDetector.Core("100$"));
        Assert.Equal("привет", LanguageDetector.Core("(привет.)"));
        DetectionFixtures.Expect(detector, new(new("word", En), new("привet", Ru), null), false);
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty(",jen", Ru), false);
    }

    [Theory]
    [InlineData("привет", Ru)]
    [InlineData("hello", En)]
    [InlineData("привhi", Ru)]
    [InlineData("прivet", En)]
    [InlineData("aя", Ru)]
    [InlineData("12345", null)]
    public void DominantScriptResolvesFromContent(string text, Language? expected) =>
        Assert.Equal(expected, LanguageDetector.DominantScriptLanguage(text));

    [Fact]
    public void NGramAndFrequencyScoresMatchUpstream()
    {
        Assert.Equal(-50, NGramAnalyzer.Score("льъы", Ru));
        Assert.Equal(-50, NGramAnalyzer.Score("ьъ", Ru));
        Assert.Equal(-50, NGramAnalyzer.Score("qxat", En));
        Assert.Equal(18, NGramAnalyzer.Score("the", En));
        Assert.Equal(25, NGramAnalyzer.Score("стол", Ru));
        Assert.Equal(40, NGramAnalyzer.Score("therererere", En));
        Assert.Equal(25, WordFrequency.Bonus("Привет", Ru));
        Assert.Equal(25, WordFrequency.Bonus("HELLO", En));
        Assert.Equal(0, WordFrequency.Bonus("abracadabra", En));
    }

    [Fact]
    public void JunkMeterDistinguishesVowelsAndImpossiblePairs()
    {
        HashSet<string> possible = ["ст", "то", "по", "ов", "ер", "th", "he", "in"];
        Assert.True(JunkMeter.IsJunk("бгв", Ru, possible));
        Assert.False(JunkMeter.IsJunk("сто", Ru, possible));
        Assert.True(JunkMeter.IsClean("сто", Ru, possible));
        Assert.True(JunkMeter.IsJunk("стя", Ru, possible));
        Assert.False(JunkMeter.IsClean("стя", Ru, possible));
        Assert.False(JunkMeter.IsJunk("а", Ru, possible));
        Assert.False(JunkMeter.IsJunk("б", Ru, possible));
        Assert.False(JunkMeter.IsClean("бгв", Ru, possible));
        Assert.True(JunkMeter.IsJunk("tha", En, possible));
        Assert.False(JunkMeter.IsJunk("the", En, possible));
        Assert.True(JunkMeter.IsClean("the", En, possible));
        Assert.False(JunkMeter.IsClean("", En, possible));
    }

    [Fact]
    public void JunkOverrideRequiresPossibleOwnAndPlausibleTarget()
    {
        string plausible = string.Join('\n', Enumerable.Range('a', 8).Select(c => "ther" + (char)c));
        var detector = DetectionFixtures.WithWords(plausible, "абвав");
        var request = new DetectionRequest(new("жжжж", Ru), new("ther", En), null);
        DetectionFixtures.Expect(detector, request, true);
        DetectionFixtures.Expect(detector, request with { PreviousLanguage = Ru }, false);
        DetectionFixtures.Expect(detector, request with { IsTerminal = true }, false);
        DetectionFixtures.Expect(detector, request with { Current = new("абва", Ru) }, false);
        Assert.False(detector.IsCleanReading("абва", Ru));
        DetectionFixtures.Expect(DetectionFixtures.WithWords("thera"), request, false);
        // Подтвержденная цель все еще переключается в терминале.
        DetectionFixtures.Expect(DetectionFixtures.WithWords("ther"), request with { IsTerminal = true }, true);
    }

    [Fact]
    public void JunkOverrideWithoutScoredCandidatesPrefersPeeledPunctuation()
    {
        string words = string.Join('\n', Enumerable.Range('a', 8).Select(c => "acbax" + (char)c));
        var detector = DetectionFixtures.WithWords(words);
        var request = new DetectionRequest(new("жжжж.", Ru), new("acbax", En), null);
        DetectionFixtures.Expect(detector, request, true, "acba.");
        DetectionFixtures.Expect(detector, request with { IsTerminal = true }, false);
    }

    [Fact]
    public void JunkOverrideWithScoredCandidateTriesOtherProjection()
    {
        string words = string.Join('\n', Enumerable.Range('a', 8).Select(c => "ther" + (char)c));
        var detector = DetectionFixtures.WithWords(words);
        var input = new DetectionRequest(new("жжжж.", Ru), new("therz", En), null);
        DetectionFixtures.Expect(detector, input, true, "ther.");
    }

    [Fact]
    public void ExplicitPeeledReadingSupportsUnequalRenderedLengths()
    {
        var detector = DetectionFixtures.WithWords(russian: "привет");
        var input = new DetectionRequest(new("ghbdtn.", En),
            new("приветюю", Ru) { TextWithoutTrailingKeys = "привет" }, null);
        DetectionFixtures.Expect(detector, input, true, "привет.");
        DetectionFixtures.Expect(detector, input with { AllowInferredTrailingKeyPeeling = false }, true, "привет.");
    }

    [Fact]
    public void ExplicitPeeledReadingSupportsMissingOwnHead()
    {
        var detector = DetectionFixtures.WithWords();
        var wholeReading = new LayoutCandidate("ию", Ru);
        var input = new DetectionRequest(new(".", En), wholeReading, Ru);
        // Первая физическая клавиша не произвела текста в текущей раскладке.
        // Без явного заголовка детектор не может вывести, что это была эта клавиша.
        DetectionFixtures.Expect(detector, input, false);
        DetectionFixtures.Expect(detector,
            input with
            {
                Alternative = wholeReading with { TextWithoutTrailingKeys = "и" },
                AllowInferredTrailingKeyPeeling = false
            },
            true, "и.");
    }

    [Fact]
    public void LearnedEvidenceAppliesWithoutVowelsAndRetainsIncumbentLock()
    {
        var detector = DetectionFixtures.WithWords();
        var entries = new Dictionary<Language, IReadOnlySet<string>> { [En] = new HashSet<string> { "bsc", "jy", "q", "bс" } };
        Assert.False(LanguageDetector.LearnedHitApplies("bsc", En, null));
        Assert.True(LanguageDetector.LearnedHitApplies("BSC", En, entries));
        Assert.False(LanguageDetector.LearnedHitApplies("q", En, entries));
        Assert.False(LanguageDetector.LearnedHitApplies("bс", En, entries));
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("bsc", Ru, En), false);
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("bsc", Ru, En) with { LearnedWords = entries }, true, "bsc");
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty("jy", Ru, Ru) with { LearnedWords = entries }, false);
    }

    [Fact]
    public void LearnedEvidenceDoesNotChangeDictionaryOnlyProjectionChoice()
    {
        var detector = DetectionFixtures.WithWords();
        var input = DetectionFixtures.FromQwerty("ghbdtn.", En);
        var evidence = new Dictionary<Language, IReadOnlySet<string>>
        {
            [Ru] = new HashSet<string> { "привет" }
        };
        DetectionFixtures.Expect(detector, input with { LearnedWords = evidence }, false);
        evidence[Ru] = new HashSet<string> { "приветю" };
        DetectionFixtures.Expect(detector, input with { LearnedWords = evidence }, true, "приветю");
    }

    [Theory]
    [InlineData("vs", En, true)]
    [InlineData("мы", Ru, true)]
    [InlineData("ру", Ru, true)]
    [InlineData("a", En, true)]
    [InlineData("q", En, false)]
    [InlineData("bsc", En, false)]
    [InlineData("vs", Ru, false)]
    public void ReservedDisambiguationWordsAreLanguageScoped(string word, Language language, bool expected) =>
        Assert.Equal(expected, LanguageDetector.IsReservedForDisambiguation(word, language));

    [Fact]
    public void ManualTargetUsesScoredDecisionOrForcedWholeReading()
    {
        var detector = DetectionFixtures.WithWords("hello", "привет\nмарже");
        var input = DetectionFixtures.FromQwerty("vfh;t", En);
        Assert.Equal(new LayoutCandidate("марже", Ru), detector.SwapTarget(input));
        Assert.Equal(new LayoutCandidate("vfh;t", En), detector.SwapTarget(input with { Current = input.Alternative, Alternative = input.Current }));
        Assert.Equal(new LayoutCandidate("марже", Ru), detector.SwapTarget(input));
        Assert.Equal(new LayoutCandidate("hello", En), detector.SwapTarget(DetectionFixtures.FromQwerty("hello", Ru)));
        Assert.Equal(new LayoutCandidate("привет.", Ru), detector.SwapTarget(DetectionFixtures.FromQwerty("ghbdtn.", En)));
        Assert.Equal(new LayoutCandidate("руддщ", Ru), detector.SwapTarget(DetectionFixtures.FromQwerty("hello", En)));
        Assert.Null(detector.SwapTarget(new(new("hello", En), new("", Ru), null)));
        Assert.Null(detector.SwapTarget(new(new("hello", En), new("hello", En), null)));
    }

    [Fact]
    public void UnavailableLayoutsAndEmptyRunsStayUnchanged()
    {
        var detector = DetectionFixtures.WithWords("hello", "привет");
        DetectionFixtures.Expect(detector, new(new("hello", En), new("привет", En), Ru), false);
        DetectionFixtures.Expect(detector, new(new("", En), new("", Ru), null), false);
        DetectionFixtures.Expect(detector, new(new("hello", En), new("привет", (Language)99), Ru), false);
        Assert.False(detector.IsDictionaryWord("a", (Language)99));
        Assert.False(detector.IsCleanReading("a", (Language)99));
    }

    [Fact]
    public void ContextResultTracksScoringWinnerEvenWhenSwitchIsBlocked()
    {
        var detector = DetectionFixtures.WithWords("hello\nhere", "руку");
        var result = detector.Detect(DetectionFixtures.FromQwerty("here", Ru, Ru));
        Assert.False(result.ShouldSwitch);
        Assert.Equal(En, result.ContextLanguage);
        Assert.Equal(Ru, detector.Detect(DetectionFixtures.FromQwerty("NASA", En, Ru)).ContextLanguage);
        Assert.Equal(En, detector.Detect(DetectionFixtures.FromQwerty("zx", En)).ContextLanguage);
        Assert.Null(detector.Detect(DetectionFixtures.FromQwerty("NASA", En)).ContextLanguage);
    }

    [Fact]
    public void EqualScoresUseActiveLayoutOrderForContext()
    {
        var detector = DetectionFixtures.WithWords("aba", "фиф");
        var input = DetectionFixtures.FromQwerty("aba", En, Ru);
        var currentFirst = detector.Detect(input);
        Assert.False(currentFirst.ShouldSwitch);
        Assert.Equal(En, currentFirst.ContextLanguage);
        var alternativeFirst = detector.Detect(input with { AlternativeFirst = true });
        Assert.False(alternativeFirst.ShouldSwitch);
        Assert.Equal(Ru, alternativeFirst.ContextLanguage);
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void PinnedBoundaryRegressionFixtures()
    {
        var dictionary = DetectionFixtures.PinnedDictionary.Value;
        var detector = new LanguageDetector(dictionary);
        foreach (var (keys, layout, previous, replacement) in new (string, Language, Language?, string?)[]
        {
            ("ghbdtn.", En, null, "привет."),
            (",jn", En, null, "бот"),
            (",jen", Ru, null, null),
            ("yan", Ru, Ru, null),
            ("model", Ru, Ru, "model"),
            ("here", Ru, Ru, null),
            (",the", Ru, En, null),
            (",fub", Ru, null, null),
            ("cjplfybtv", En, null, "созданием"),
            ("ecvjnhtybt", En, null, "усмотрение"),
            ("hadn", Ru, null, "hadn"),
            ("kinda", Ru, null, "kinda"),
            ("tmp", En, En, null),
            ("don't", En, null, null),
            ("cjplfybtv", En, En, null),
            ("klmnp", En, null, null),
            ("dp]zhty", Ru, null, null),
            ("pirojki", En, null, null),
            ("jgnbvbpbhjdfyyhj", Ru, Ru, null),
            ("ghjghwb", Ru, Ru, null),
            ("XNj", En, null, "ЧТо"),
            ("GHjdthm", En, null, "ПРоверь"),
            ("he", Ru, Ru, null),
            ("he", En, En, null),
            ("what", Ru, Ru, "what"),
            ("what?", Ru, Ru, "what?")
        })
        {
            DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty(keys, layout, previous), replacement != null, replacement);
        }
        Assert.True(dictionary.Contains(En, "clear"));
        Assert.True(dictionary.Contains(Ru, "привет"));
        Assert.True(dictionary.Contains(Ru, "взъярен"));
        Assert.True(dictionary.Contains(En, "pirojki"));
        foreach (string word in new[] { "jgnbvbpbhjdfyyhj", "ghjghwb", "erfposdf" })
            Assert.False(detector.IsDictionaryWord(word, En));
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void LearnedBoundaryBypassUsesExactActiveWordsOnly()
    {
        var dictionary = DetectionFixtures.PinnedDictionary.Value;
        var detector = new LanguageDetector(dictionary);
        // Поиск кандидатов верхнего уровня находит OOV цель и чистое собственное чтение OOV.
        // Этот точный кандидат соответствует обоим предусловиям.
        var input = DetectionFixtures.FromQwerty("blurf", Ru);
        Assert.Equal("идгка", input.Current.Text);
        Assert.False(dictionary.Contains(Ru, input.Current.Text));
        Assert.False(dictionary.HasPrefix(Ru, input.Current.Text));
        Assert.False(dictionary.Contains(En, input.Alternative.Text));
        Assert.False(dictionary.HasPrefix(En, input.Alternative.Text));
        Assert.True(JunkMeter.IsClean(input.Current.Text, Ru, dictionary.GetPossibleBigrams(Ru)));
        DetectionFixtures.Expect(detector, input, false);

        var evidence = new Dictionary<Language, IReadOnlySet<string>>
        {
            [En] = new HashSet<string> { "blurf", "xz", "vmc" }
        };
        foreach (string word in new[] { "blurf", "xz", "vmc" })
            DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty(word, Ru) with { LearnedWords = evidence }, true);
    }
}
