using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Tests.Personalization;

public sealed class BundledTypoCorrectionTests
{
    private static readonly Lazy<TypoCorrector> Corrector = new(() =>
        new TypoCorrector(HunspellSymSpellLexicon.Load(Path.Combine(AppContext.BaseDirectory, "Spelling")),
            WordDictionary.Load(new StringReader("hello\nreceive\nthe"), new StringReader("привет\nпожалуйста\nсегодня"))));

    [Theory]
    [InlineData(Language.Russian, "првиет", "привет")]
    [InlineData(Language.Russian, "пожалуста", "пожалуйста")]
    [InlineData(Language.Russian, "севодня", "сегодня")]
    [InlineData(Language.Russian, "Првиет,", "Привет,")]
    [InlineData(Language.English, "recieve", "receive")]
    [InlineData(Language.English, "teh", "the")]
    public void CorrectsExamplesWithBundledDictionaries(Language language, string word, string expected)
    {
        Assert.True(Corrector.Value.IsAvailable(language));
        Assert.Equal(expected, Corrector.Value.Correct(word, language, new ExceptionsService(new SwitcherSettings()), false));
    }
}
