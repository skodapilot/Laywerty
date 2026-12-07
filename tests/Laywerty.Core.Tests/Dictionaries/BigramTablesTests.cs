using Laywerty.Core.Dictionaries;
using Laywerty.Core.Detection;
using Laywerty.Core.Tests.Detection;

namespace Laywerty.Core.Tests.Dictionaries;

public class BigramTablesTests
{
    [Fact]
    public void BigramThresholdUsesDistinctQualifyingWords()
    {
        const string seven = "assess\nmess\ntess\nless\nkiss\nmiss\nmass\n ASSESS \nassess";
        var dictionary = WordDictionary.Load(new StringReader(seven), new StringReader(""));
        Assert.Contains("ss", dictionary.GetPossibleBigrams(Language.English));
        Assert.DoesNotContain("ss", dictionary.GetPlausibleBigrams(Language.English));

        dictionary = WordDictionary.Load(new StringReader(seven + "\npass"), new StringReader(""));
        Assert.Contains("ss", dictionary.GetPlausibleBigrams(Language.English));
        Assert.DoesNotContain("ss", dictionary.GetPossibleBigrams(Language.Russian));
    }

    [Fact]
    public void TwoLetterWordsDoNotWidenBigramTables()
    {
        var dictionary = WordDictionary.Load(new StringReader("cat\ncar\ndog\ndo\nzz\ne\u0301x"), new StringReader("да"));
        Assert.True(dictionary.GetPossibleBigrams(Language.English).SetEquals(["ca", "at", "ar", "do", "og"]));
        Assert.Empty(dictionary.GetPlausibleBigrams(Language.English));
        Assert.Empty(dictionary.GetPossibleBigrams(Language.Russian));
        Assert.Empty(dictionary.GetPlausibleBigrams(Language.Russian));
    }

    [Fact]
    public void BigramsUseWholeGraphemeClusters()
    {
        var dictionary = WordDictionary.Load(new StringReader("a\u0301bc\n𐐨ab"), new StringReader(""));
        Assert.True(dictionary.GetPossibleBigrams(Language.English).SetEquals(["a\u0301b", "bc", "𐐨a", "ab"]));
    }

    [Fact]
    public void ReturnedTablesCannotBeMutated()
    {
        var dictionary = WordDictionary.Load(new StringReader("cat"), new StringReader(""));
        var possible = dictionary.GetPossibleBigrams(Language.English);
        if (possible is ISet<string> mutable)
        {
            Assert.Throws<NotSupportedException>(() => mutable.Add("zz"));
        }
        Assert.True(possible.SetEquals(["ca", "at"]));
        Assert.Empty(dictionary.GetPossibleBigrams((Language)99));
        Assert.Empty(dictionary.GetPlausibleBigrams((Language)99));
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void PinnedCorpusContainsExpectedPossibleAndPlausibleBigrams()
    {
        var dictionary = DetectionFixtures.PinnedDictionary.Value;
        var possible = dictionary.GetPossibleBigrams(Language.English);
        var plausible = dictionary.GetPlausibleBigrams(Language.English);
        foreach (string rare in new[] { "jk", "fj", "jd" })
        {
            Assert.Contains(rare, possible);
            Assert.DoesNotContain(rare, plausible);
        }
        foreach (string common in new[] { "th", "er", "yj" })
        {
            Assert.Contains(common, possible);
            Assert.Contains(common, plausible);
        }
        Assert.True(JunkMeter.IsClean("yjds", Language.English, possible));
        Assert.False(JunkMeter.IsClean("yjds", Language.English, plausible));
    }
}
