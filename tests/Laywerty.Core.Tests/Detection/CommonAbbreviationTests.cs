using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Tests.Dictionaries;

namespace Laywerty.Core.Tests.Detection;

public class CommonAbbreviationTests
{
    private const Language En = Language.English;
    private const Language Ru = Language.Russian;

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void ProtocolAbbreviationsSwitchBeforeTheUrlSeparator()
    {
        var dictionary = DetectionFixtures.PinnedDictionary.Value;
        var detector = new LanguageDetector(dictionary);
        var instant = new InstantCorrectionAnalyzer(dictionary);
        foreach (string token in new[] { "http", "https" })
        {
            var input = DetectionFixtures.FromQwerty(token, Ru, Ru);
            DetectionFixtures.Expect(detector, input, true, token);
            var result = instant.Evaluate(input);
            Assert.True(result.ShouldSwitch, $"{input.Current.Text} -> {token}: {result.SilenceReason}");
            Assert.Equal(token, result.Replacement);
        }
    }

    [Theory]
    [InlineData("api")]
    [InlineData("cpu")]
    [InlineData("css")]
    [InlineData("csv")]
    [InlineData("dns")]
    [InlineData("ftp")]
    [InlineData("gif")]
    [InlineData("gpu")]
    [InlineData("hdd")]
    [InlineData("html")]
    [InlineData("imap")]
    [InlineData("jpeg")]
    [InlineData("jpg")]
    [InlineData("json")]
    [InlineData("pdf")]
    [InlineData("png")]
    [InlineData("sql")]
    [InlineData("ssd")]
    [InlineData("uri")]
    [InlineData("url")]
    [InlineData("usb")]
    [InlineData("vpn")]
    [InlineData("xml")]
    [InlineData("http")]
    [InlineData("https")]
    [InlineData("HTTP")]
    [InlineData("wifi")]
    [InlineData("smtp")]
    public void ExactCommonAbbreviationsAreBaseEvidenceWithoutAdditionalVocabulary(string token)
    {
        var detector = DetectionFixtures.WithWords();
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty(token, Ru, Ru), true, token);
        DetectionFixtures.Expect(detector, DetectionFixtures.FromQwerty(token, En, En), false, token);
    }

    [Fact]
    public void InstantAbbreviationDoesNotOverrideCurrentWordOrPrefix()
    {
        var input = DetectionFixtures.FromQwerty("http", Ru, Ru);
        foreach (string russian in new[] { "реез", "реезный" })
        {
            var dictionary = WordDictionary.Load(new StringReader("http"), new StringReader(russian));
            Assert.False(new InstantCorrectionAnalyzer(dictionary).Evaluate(input).ShouldSwitch);
        }
    }

    [Fact]
    public void InstantAbbreviationRequiresExactMatchAndKeepsOrdinaryLengthThreshold()
    {
        var dictionary = WordDictionary.Load(new StringReader(""), new StringReader(""));
        var analyzer = new InstantCorrectionAnalyzer(dictionary);
        Assert.False(analyzer.Evaluate(DetectionFixtures.FromQwerty("httpz", Ru)).ShouldSwitch);
        Assert.False(analyzer.Evaluate(DetectionFixtures.FromQwerty("pdf", Ru)).ShouldSwitch);
        Assert.True(analyzer.Evaluate(DetectionFixtures.FromQwerty("wifi", Ru)).ShouldSwitch);
    }

    [Fact]
    public void CommonAbbreviationKeepsLiteralPunctuationWhenCorrectingLayout()
    {
        var detector = DetectionFixtures.WithWords("http");
        var input = DetectionFixtures.FromQwerty("http/", Ru);
        Assert.Equal("реез.", input.Current.Text);
        DetectionFixtures.Expect(detector, input, true, "http.");
    }
}
