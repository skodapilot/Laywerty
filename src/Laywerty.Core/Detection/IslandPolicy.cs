namespace Laywerty.Core.Detection;

public static class IslandPolicy
{
    /// <summary>Возвращает язык для восстановления после одного иностранного слова, если есть.</summary>
    /// <param name="context">Ранее попавшиеся слова, старые первыми, исключая только что исправленное
    /// слово.</param>
    /// <param name="target">Язык, в который попало только что исправленное слово.</param>
    /// <param name="isTerminal">Истина только тогда, когда терминал подавляет восстановление острова по
    /// предпочтению.</param>
    public static Language? ShouldRestore(IReadOnlyList<ContextSlot> context, Language target, bool isTerminal)
    {
        if (isTerminal || context.Count < 2)
            return null;

        var older = context[^2];
        var newer = context[^1];
        if (older.Language != newer.Language || older.Corrected || newer.Corrected || older.Language == target)
            return null;

        return older.Language;
    }
}
