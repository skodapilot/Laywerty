using System.Collections.Frozen;
using System.Globalization;

namespace Laywerty.Core.Dictionaries;

internal sealed record BigramTables(IReadOnlySet<string> Possible, IReadOnlySet<string> Plausible)
{
    // Калибровка K=8 из оригинального проекта применяется только к правдоподобию целевого варианта.
    private const int PlausibleMinWords = 8;

    public static BigramTables Build(string[] sortedWords)
    {
        var counts = new Dictionary<string, (int Count, int LastWordIndex)>(StringComparer.Ordinal);
        for (int wordIndex = 0; wordIndex < sortedWords.Length; wordIndex++)
        {
            string word = sortedWords[wordIndex];
            // Нормализованный индекс может содержать дубликаты из списков, предоставленных вызывающим кодом.
            if (wordIndex > 0 && word == sortedWords[wordIndex - 1])
                continue;

            int first = StringInfo.GetNextTextElementLength(word.AsSpan());
            if (first == word.Length ||
                first + StringInfo.GetNextTextElementLength(word.AsSpan(first)) == word.Length)
                continue;

            foreach (string bigram in Enumerate(word))
            {
                // Считать пару только один раз для каждого подходящего слова.
                if (!counts.TryGetValue(bigram, out var entry))
                    counts.Add(bigram, (1, wordIndex));
                else if (entry.LastWordIndex != wordIndex)
                    counts[bigram] = (entry.Count + 1, wordIndex);
            }
        }

        return new BigramTables(
            counts.Keys.ToFrozenSet(StringComparer.Ordinal),
            counts.Where(entry => entry.Value.Count >= PlausibleMinWords)
                .Select(entry => entry.Key).ToFrozenSet(StringComparer.Ordinal));
    }

    internal static IEnumerable<string> Enumerate(string word)
    {
        int start = 0;
        int length = StringInfo.GetNextTextElementLength(word.AsSpan());
        while (start + length < word.Length)
        {
            int nextLength = StringInfo.GetNextTextElementLength(word.AsSpan(start + length));
            yield return word.Substring(start, length + nextLength);
            start += length;
            length = nextLength;
        }
    }
}
