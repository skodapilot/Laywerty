namespace Laywerty.Core.Personalization;

/// <summary>Намерение начала предложения получено только из предоставленных классификаций границ.</summary>
public sealed class SentenceStartTracker
{
    private bool sentenceEnded;
    private bool gapAfterEnd;

    public bool ShouldCapitalizeNextWord => sentenceEnded && gapAfterEnd;

    public bool ConsumeForWord(bool leadHasDigit = false)
    {
        bool capitalize = ShouldCapitalizeNextWord && !leadHasDigit;
        Reset();
        return capitalize;
    }

    public void ObserveBoundary(string? trailing)
    {
        if (string.IsNullOrEmpty(trailing))
            return;

        sentenceEnded = ".!?".Contains(trailing[^1]);
        gapAfterEnd = false;
    }

    public void ObserveEmptyBoundary(bool isGap, bool leadHasDigit)
    {
        if (leadHasDigit)
            Reset();
        else if (isGap && sentenceEnded)
            gapAfterEnd = true;
    }

    public void ReobserveTrailing(string? trailing)
    {
        if (string.IsNullOrEmpty(trailing))
            return;

        sentenceEnded = ".!?".Contains(trailing[^1]);
        if (!sentenceEnded)
            gapAfterEnd = false;
    }

    public void Reset()
    {
        sentenceEnded = false;
        gapAfterEnd = false;
    }
}
