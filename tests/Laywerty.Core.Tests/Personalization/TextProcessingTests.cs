using Laywerty.Core.Personalization;

namespace Laywerty.Core.Tests.Personalization;

public class TextProcessingTests
{
    [Theory]
    [InlineData("ПРивет", false, "Привет")]
    [InlineData("HEllo", false, "Hello")]
    [InlineData("hello", true, "Hello")]
    [InlineData("USA", false, null)]
    [InlineData("US", false, null)]
    [InlineData("iPhone", true, null)]
    [InlineData("hello-world", true, null)]
    [InlineData("Hello", true, null)]
    [InlineData("", true, null)]
    public void SmartCaseOnlySuggestsApplicableReplacement(string word, bool capitalize, string? expected) =>
        Assert.Equal(expected, SmartCaseNormalizer.Normalize(word, capitalize));

    [Theory]
    [InlineData("еж", "ёж")]
    [InlineData("ежик", "ёжик")]
    [InlineData("Ежиком", "Ёжиком")]
    [InlineData("ЕЖИКИ", "ЁЖИКИ")]
    [InlineData("Елка", "Ёлка")]
    [InlineData("береза", "берёза")]
    [InlineData("ребенок", "ребёнок")]
    [InlineData("звезды", "звёзды")]
    [InlineData("пришел", "пришёл")]
    [InlineData("еще", "ещё")]
    [InlineData("серьезно", "серьёзно")]
    [InlineData("hello", null)]
    [InlineData("ёлка", null)]
    [InlineData("все", null)]
    [InlineData("осел", null)]
    [InlineData("", null)]
    public void RestoresYoFromCuratedVocabulary(string word, string? expected) =>
        Assert.Equal(expected, Yoficator.Yoficate(word));

    [Fact]
    public void SentenceCapitalizationRequiresGapAndIsConsumedExactlyOnce()
    {
        var tracker = new SentenceStartTracker();
        tracker.ObserveBoundary(".");
        Assert.False(tracker.ShouldCapitalizeNextWord);
        Assert.False(tracker.ConsumeForWord());
        tracker.ObserveBoundary("!");
        tracker.ObserveEmptyBoundary(false, false);
        tracker.ObserveEmptyBoundary(true, false);
        Assert.True(tracker.ShouldCapitalizeNextWord);
        Assert.True(tracker.ConsumeForWord());
        Assert.False(tracker.ConsumeForWord());
        tracker.ObserveBoundary(" ");
        tracker.ObserveEmptyBoundary(true, false);
        Assert.False(tracker.ConsumeForWord());
    }

    [Fact]
    public void SentenceIntentInvalidatedByDigitsResetAndChangedPunctuation()
    {
        var tracker = new SentenceStartTracker();
        tracker.ObserveBoundary(".");
        tracker.ObserveEmptyBoundary(true, false);
        Assert.False(tracker.ConsumeForWord(leadHasDigit: true));
        tracker.ObserveBoundary(".");
        tracker.ObserveEmptyBoundary(true, true);
        Assert.False(tracker.ConsumeForWord());
        tracker.ObserveBoundary(".");
        tracker.Reset();
        tracker.ObserveEmptyBoundary(true, false);
        Assert.False(tracker.ConsumeForWord());
        tracker.ObserveBoundary("?");
        tracker.ObserveEmptyBoundary(true, false);
        tracker.ReobserveTrailing(",");
        Assert.False(tracker.ConsumeForWord());
        tracker.ObserveBoundary("?");
        tracker.ObserveEmptyBoundary(true, false);
        tracker.ReobserveTrailing(".");
        Assert.True(tracker.ConsumeForWord());
    }
}
