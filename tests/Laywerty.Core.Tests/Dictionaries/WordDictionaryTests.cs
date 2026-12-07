using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Tests.Dictionaries;

public class WordDictionaryTests
{
    [Fact]
    public void BloomPositiveRequiresExactMembership()
    {
        // Это воспроизводимые ложноположительные результаты для внешнего FNV-1a двойного хэширования с одним
        // элементом и частотой словаря 0.005.
        var englishBloom = new BloomFilter(1, 0.005);
        englishBloom.Add("hello");
        Assert.True(englishBloom.MayContain("hello47"));
        var russianBloom = new BloomFilter(1, 0.005);
        russianBloom.Add("привет");
        Assert.True(russianBloom.MayContain("привет16"));

        IWordDictionary dictionary = WordDictionary.Load(new StringReader("hello"), new StringReader("привет"));

        Assert.True(dictionary.Contains(Language.English, "hello"));
        Assert.True(dictionary.Contains(Language.English, "HELLO"));
        Assert.True(dictionary.Contains(Language.Russian, "привет"));
        Assert.True(dictionary.Contains(Language.Russian, "ПРИВЕТ"));
        Assert.False(dictionary.Contains(Language.English, "hellox"));
        Assert.False(dictionary.Contains(Language.Russian, "привето"));
        Assert.False(dictionary.Contains(Language.English, "hello47"));
        Assert.False(dictionary.Contains(Language.Russian, "привет16"));
        Assert.False(dictionary.Contains(Language.English, "привет"));
        Assert.False(dictionary.Contains(Language.Russian, "hello"));
    }

    [Fact]
    public void PrefixLookupMatchesSortedWords()
    {
        IWordDictionary dictionary = WordDictionary.Load(
            new StringReader("zebra\nhello\napple\nhelp\nHELLO\n  HELMET  \n"),
            new StringReader("язык\nпривет\nпрививка\nёлка\n"));

        Assert.True(dictionary.HasPrefix(Language.English, "A"));
        Assert.True(dictionary.HasPrefix(Language.English, "HEL"));
        Assert.True(dictionary.HasPrefix(Language.English, "hello"));
        Assert.True(dictionary.HasPrefix(Language.English, "zebra"));
        Assert.True(dictionary.HasPrefix(Language.Russian, "ПРИВ"));
        Assert.True(dictionary.HasPrefix(Language.Russian, "Ё"));
        Assert.False(dictionary.HasPrefix(Language.English, "hellox"));
        Assert.False(dictionary.HasPrefix(Language.English, "hem"));
        Assert.False(dictionary.HasPrefix(Language.English, "zz"));
        Assert.False(dictionary.HasPrefix(Language.Russian, "привето"));
        Assert.False(dictionary.HasPrefix(Language.Russian, "apple"));
        Assert.False(dictionary.HasPrefix(Language.English, ""));
        Assert.False(dictionary.Contains(Language.English, "hel"));
        Assert.True(dictionary.Contains(Language.English, "helmet"));
        Assert.True(dictionary.Contains(Language.Russian, "ЁЛКА"));
    }

    [Fact]
    public void WordListsIgnoreBlankAndSingleCharacterLines()
    {
        IWordDictionary dictionary = WordDictionary.Load(
            new StringReader(" \r\nA\r\né\r\ne\u0301\r\n😀\r\n  Ab  \r\n"),
            new StringReader(" я \n"));

        Assert.False(dictionary.Contains(Language.English, ""));
        Assert.False(dictionary.Contains(Language.English, "a"));
        Assert.False(dictionary.Contains(Language.English, "é"));
        Assert.False(dictionary.Contains(Language.English, "e\u0301"));
        Assert.False(dictionary.Contains(Language.English, "😀"));
        Assert.True(dictionary.Contains(Language.English, "AB"));
        Assert.False(dictionary.Contains(Language.English, " ab "));
        Assert.False(dictionary.Contains(Language.Russian, "я"));
        Assert.False(dictionary.HasPrefix(Language.Russian, "я"));
    }

    [Fact]
    public void EmptyWordListsAndUnknownLanguageHaveNoMatches()
    {
        IWordDictionary dictionary = WordDictionary.Load(new StringReader(""), new StringReader(""));

        Assert.False(dictionary.Contains(Language.English, "hello"));
        Assert.False(dictionary.HasPrefix(Language.Russian, "пр"));
        Assert.False(dictionary.Contains((Language)42, "hello"));
        Assert.False(dictionary.HasPrefix((Language)42, "he"));
    }
}
