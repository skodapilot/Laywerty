using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Tests.Dictionaries;

public class BloomFilterTests
{
    [Fact]
    public void InsertedWordsAreNeverRejected()
    {
        var words = new[] { "hello", "привет", "apple", "яблоко", "cherry" }
            .Concat(Enumerable.Range(0, 1000).Select(index => $"word{index}"))
            .ToArray();
        var bloom = new BloomFilter(words.Length);

        foreach (string word in words)
        {
            bloom.Add(word);
        }

        Assert.All(words, word => Assert.True(bloom.MayContain(word), word));
        Assert.False(bloom.MayContain("zzzzzzzz"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void EmptyFilterRejectsNonmembers(int expectedCount)
    {
        var bloom = new BloomFilter(expectedCount);

        Assert.False(bloom.MayContain("anything"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-0.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidFalsePositiveRatesAreRejected(double rate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BloomFilter(100, rate));
    }
}
