namespace Laywerty.Core.Detection;

/// <summary>Состояние, принадлежащее вызывающей стороне, для мгновенного исправления одного слова.</summary>
public sealed class InstantCorrectionGate
{
    public bool WasCorrected { get; private set; }
    public Language? LandedLanguage { get; private set; }
    public (string Source, string Target)? LearnLayouts { get; private set; }

    public void StartNewWord() => Reset();

    /// <summary>Закрыть порог при фиксации мгновенного исправления.</summary>
    public void MarkCorrected() => WasCorrected = true;

    /// <summary>Записать фактическое попадание при успехе, для последующей границы слова.</summary>
    public void MarkLanded(Language language) => LandedLanguage = language;

    /// <summary>Сохранить пару раскладок, чтобы следующая граница могла изучить всё слово.</summary>
    public void MarkLearnable(string sourceLayoutId, string targetLayoutId) =>
        LearnLayouts = (sourceLayoutId, targetLayoutId);

    /// <summary>Подавить исправление границы ровно один раз, затем очистить порог.</summary>
    public bool ConsumeIfCorrected()
    {
        if (!WasCorrected)
            return false;

        Reset();
        return true;
    }

    public void Reset()
    {
        WasCorrected = false;
        LandedLanguage = null;
        LearnLayouts = null;
    }
}
