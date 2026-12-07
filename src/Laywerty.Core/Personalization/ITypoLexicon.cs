namespace Laywerty.Core.Personalization;

public readonly record struct TypoCandidate(string Word, int Distance, long Frequency);

public interface ITypoLexicon
{
    bool IsAvailable(Language language);
    bool IsKnown(Language language, string word);
    bool IsSuggestionAllowed(Language language, string word);
    IReadOnlyList<TypoCandidate> FindClosest(Language language, string word, int maxEditDistance);
}
