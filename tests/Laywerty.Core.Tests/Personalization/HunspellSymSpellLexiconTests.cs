using Laywerty.Core.Personalization;

namespace Laywerty.Core.Tests.Personalization;

public sealed class HunspellSymSpellLexiconTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"Laywerty-Spelling-{Guid.NewGuid():N}");

    public HunspellSymSpellLexiconTests()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "ru_RU.aff"), "SET UTF-8\nSFX S Y 1\nSFX S 0 ы .\n");
        File.WriteAllText(Path.Combine(directory, "ru_RU.dic"), "2\nпривет\nстол/S\n");
        WriteEnglish("en_US", "color");
        WriteEnglish("en_GB", "colour");
        File.WriteAllText(Path.Combine(directory, "ru-100k.txt"), "привет 1000\nстолы 100\n");
        File.WriteAllText(Path.Combine(directory, "en-80k.txt"), "color 1000\ncolour 900\n");
    }

    [Fact]
    public void RecognizesInflectedWords()
    {
        ITypoLexicon lexicon = HunspellSymSpellLexicon.Load(directory);

        Assert.True(lexicon.IsAvailable(Language.Russian));
        Assert.True(lexicon.IsKnown(Language.Russian, "столы"));
        Assert.False(lexicon.IsKnown(Language.Russian, "првиет"));
    }

    [Fact]
    public void FindsAdjacentTransposition()
    {
        ITypoLexicon lexicon = HunspellSymSpellLexicon.Load(directory);

        Assert.Equal(new TypoCandidate("привет", 1, 1000),
            Assert.Single(lexicon.FindClosest(Language.Russian, "првиет", 1)));
    }

    [Fact]
    public void KeepsAmericanAndBritishSpellings()
    {
        ITypoLexicon lexicon = HunspellSymSpellLexicon.Load(directory);

        Assert.True(lexicon.IsAvailable(Language.English));
        Assert.True(lexicon.IsKnown(Language.English, "color"));
        Assert.True(lexicon.IsKnown(Language.English, "colour"));
    }

    [Fact]
    public void RejectsUnavailableLanguage()
    {
        File.Delete(Path.Combine(directory, "en_GB.aff"));
        ITypoLexicon lexicon = HunspellSymSpellLexicon.Load(directory);

        Assert.False(lexicon.IsAvailable(Language.English));
        Assert.False(lexicon.IsKnown(Language.English, "color"));
        Assert.Empty(lexicon.FindClosest(Language.English, "colro", 1));
        Assert.True(lexicon.IsAvailable(Language.Russian));
    }

    [Fact]
    public void DoesNotSuggestNoSuggestRootsOrInflections()
    {
        File.WriteAllText(Path.Combine(directory, "en_US.aff"), "SET UTF-8\nNOSUGGEST !\nSFX S Y 1\nSFX S 0 s .\n");
        File.WriteAllText(Path.Combine(directory, "en_US.dic"), "2\ncolor\nslang/!S\n");
        File.WriteAllText(Path.Combine(directory, "en_GB.dic"), "2\ncolour\nslang\n");
        File.WriteAllText(Path.Combine(directory, "en-80k.txt"), "color 1000\ncolour 900\nslang 800\nslangs 700\n");
        ITypoLexicon lexicon = HunspellSymSpellLexicon.Load(directory);

        Assert.True(lexicon.IsKnown(Language.English, "slang"));
        Assert.True(lexicon.IsKnown(Language.English, "slangs"));
        Assert.False(lexicon.IsSuggestionAllowed(Language.English, "slang"));
        Assert.False(lexicon.IsSuggestionAllowed(Language.English, "slangs"));
        Assert.True(lexicon.IsSuggestionAllowed(Language.English, "color"));
        Assert.True(lexicon.IsSuggestionAllowed(Language.English, "colour"));
        Assert.False(lexicon.IsSuggestionAllowed(Language.English, "nonsenseword"));
    }

    private void WriteEnglish(string name, string word)
    {
        File.WriteAllText(Path.Combine(directory, name + ".aff"), "SET UTF-8\n");
        File.WriteAllText(Path.Combine(directory, name + ".dic"), $"1\n{word}\n");
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
