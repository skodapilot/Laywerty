using System.Collections.Frozen;

namespace Laywerty.Core.Dictionaries;

/// <summary>Дополнительная лексика границ, отдельная от базовых индексов словаря.</summary>
public sealed class TechnicalVocabulary
{
    private readonly FrozenSet<string> english;
    private readonly FrozenSet<string> russian;
    private readonly FrozenSet<string> protectedTerms;

    private TechnicalVocabulary(FrozenSet<string> english, FrozenSet<string> russian, FrozenSet<string> protectedTerms)
    {
        this.english = english;
        this.russian = russian;
        this.protectedTerms = protectedTerms;
    }

    public static TechnicalVocabulary Load(TextReader english, TextReader russian, TextReader protectedTerms)
    {
        ArgumentNullException.ThrowIfNull(english);
        ArgumentNullException.ThrowIfNull(russian);
        ArgumentNullException.ThrowIfNull(protectedTerms);

        return new TechnicalVocabulary(ReadWords(english), ReadWords(russian), ReadWords(protectedTerms));
    }

    /// <summary>Точное дополнительное доказательство языка. Защита имеет приоритет над членством.</summary>
    public bool Contains(Language language, string word) =>
        !IsProtected(word) && language switch
        {
            Language.English => english.Contains(word),
            Language.Russian => russian.Contains(word),
            _ => false
        };

    public bool IsProtected(string token) => protectedTerms.Contains(token);

    private static FrozenSet<string> ReadWords(TextReader reader)
    {
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            string word = line.Trim();
            if (word.Length > 0)
                words.Add(word);
        }

        return words.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }
}
