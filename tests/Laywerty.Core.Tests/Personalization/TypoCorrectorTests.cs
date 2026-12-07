using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Tests.Personalization;

public sealed class TypoCorrectorTests
{
    private readonly SwitcherSettings settings = new();
    private readonly TestLexicon lexicon = new();
    private readonly IWordDictionary dictionary = WordDictionary.Load(
        new StringReader("colour\ncolor\nasync"), new StringReader("привет\nсегодня\nелка"));

    [Theory]
    [InlineData(Language.Russian, "првиет", "привет")]
    [InlineData(Language.Russian, "пожалуста", "пожалуйста")]
    [InlineData(Language.Russian, "севодня", "сегодня")]
    [InlineData(Language.Russian, "Првиет", "Привет")]
    [InlineData(Language.English, "recieve", "receive")]
    [InlineData(Language.English, "teh", "the")]
    public void CorrectsKnownTypos(Language language, string word, string expected) =>
        Assert.Equal(expected, Correct(word, language));

    [Theory]
    [InlineData(Language.Russian, "привет")]
    [InlineData(Language.Russian, "сегодня")]
    [InlineData(Language.English, "colour")]
    [InlineData(Language.English, "color")]
    [InlineData(Language.English, "books")]
    public void KeepsKnownWords(Language language, string word) =>
        Assert.Null(Correct(word, language));

    [Theory]
    [InlineData("hllo", 1000, 1000, null)]
    [InlineData("hllo", 3999, 1000, null)]
    [InlineData("hllo", 4000, 1000, "hello")]
    [InlineData("teh", 9999, 1000, null)]
    [InlineData("teh", 10000, 1000, "the")]
    public void KeepsAmbiguousTypos(string word, long first, long second, string? expected)
    {
        lexicon.Candidates[word] = word == "teh"
            ? [new("the", 1, first), new("ten", 1, second)]
            : [new("hello", 1, first), new("hallo", 1, second)];

        Assert.Equal(expected, Correct(word, Language.English));
    }

    [Theory]
    [InlineData("userId")]
    [InlineData("test123")]
    [InlineData("API")]
    [InlineData("file.txt")]
    [InlineData("a@b.ru")]
    [InlineData("https://example.com")]
    public void KeepsExceptionsAndStructuredTokens(string word)
    {
        lexicon.Candidates[word.ToLowerInvariant()] = [new("hello", 1, 1000)];
        Assert.Null(Correct(word, Language.English));
    }

    [Theory]
    [InlineData("http", "http")]
    [InlineData("https.", "https")]
    [InlineData("pdf", "pdf")]
    public void DoesNotSpellCorrectCommonAbbreviations(string word, string core)
    {
        lexicon.Candidates[core] = [new("hello", 1, 1000)];
        Assert.Null(Correct(word, Language.English));
    }

    [Fact]
    public void KeepsUserExceptionWithTrailingPunctuation()
    {
        settings.WordExceptions.Add("првиет");
        Assert.Null(Correct("Првиет,", Language.Russian));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("прvет")]
    [InlineData("two words")]
    public void KeepsUnsupportedScriptAndShortWords(string word)
    {
        lexicon.Candidates[word.ToLowerInvariant()] = [new("hello", 1, 1000)];
        Assert.Null(Correct(word, Language.English));
    }

    [Fact]
    public void KeepsWordsLongerThanSupportedLimit()
    {
        string word = new('a', 65);
        lexicon.Candidates[word] = [new("hello", 1, 1000)];
        Assert.Null(Correct(word, Language.English));
    }

    [Theory]
    [InlineData("првиет,", "привет,")]
    [InlineData("Првиет?!", "Привет?!")]
    public void PreservesTrailingPunctuation(string word, string expected) =>
        Assert.Equal(expected, Correct(word, Language.Russian));

    [Fact]
    public void DoesNotReplaceYoOnItsOwn()
    {
        lexicon.Candidates["ежик"] = [new("ёжик", 1, 1000)];
        Assert.Null(Correct("ежик", Language.Russian));
    }

    [Fact]
    public void KeepsWordWhenLexiconUnavailable()
    {
        lexicon.Available = false;
        Assert.Null(Correct("првиет", Language.Russian));
    }

    [Fact]
    public void DiscardsCandidatesNotConfirmedByHunspell()
    {
        lexicon.Candidates["hllo"] = [new("hlloo", 1, 5000), new("hello", 1, 1000)];
        Assert.Equal("hello", Correct("hllo", Language.English));
    }

    private string? Correct(string word, Language language) =>
        new TypoCorrector(lexicon, dictionary).Correct(word, language, new ExceptionsService(settings), false);

    private sealed class TestLexicon : ITypoLexicon
    {
        public bool Available { get; set; } = true;

        public Dictionary<string, TypoCandidate[]> Candidates { get; } = new(StringComparer.Ordinal)
        {
            ["првиет"] = [new("привет", 1, 1000)],
            ["пожалуста"] = [new("пожалуйста", 1, 1000)],
            ["севодня"] = [new("сегодня", 1, 1000)],
            ["recieve"] = [new("receive", 1, 1000)],
            ["teh"] = [new("the", 1, 1000), new("ten", 1, 100)]
        };

        public bool IsAvailable(Language language) => Available;

        public bool IsKnown(Language language, string word) => word.ToLowerInvariant() is
            "привет" or "пожалуйста" or "сегодня" or "receive" or "the" or "ten" or
            "hello" or "hallo" or "books" or "ёжик";

        public bool IsSuggestionAllowed(Language language, string word) => IsKnown(language, word);

        public IReadOnlyList<TypoCandidate> FindClosest(Language language, string word, int maxEditDistance) =>
            Candidates.GetValueOrDefault(word) ?? [];
    }
}
