namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Конкретный план подстановки, описывающий точные действия для применения <see cref="CorrectedWord"/>:
/// сколько символов удалить клавишей Backspace, какой текст вставить, нужно ли добавить завершающий пробел и
/// следует ли сначала переключить раскладку. Это чистое значение без вызовов Win32 и побочных эффектов.
/// </summary>
/// <remarks>
/// <see cref="TrailingSpace"/> равно true только при коррекции на границе слова, когда введённый
/// пользователем пробел уже удалён и его необходимо восстановить. Мгновенная коррекция внутри слова не
/// добавляет завершающий пробел: пользователь ещё не завершил слово, поэтому пробел был бы лишним.
/// </remarks>
public readonly record struct SystemInputPlan(int BackspaceCount, string Replacement, bool TrailingSpace, bool SwitchLayout)
{
    /// <summary>
    /// Формирует план подстановки для одного исправления. <paramref name="typedWordLength"/> — количество уже
    /// введённых символов, <paramref name="afterSpace"/> указывает, был ли после слова введён пробел. План
    /// удаляет слово и один завершающий пробел, если он был введён, и возвращает пробел только при коррекции
    /// на границе слова.
    /// </summary>
    public static SystemInputPlan For(int typedWordLength, bool afterSpace, CorrectedWord correction)
    {
        int backspaceCount = typedWordLength + (afterSpace ? 1 : 0);
        bool trailingSpace = afterSpace;
        bool switchLayout = correction.SwitchLayout;
        return new SystemInputPlan(backspaceCount, correction.Replacement, trailingSpace, switchLayout);
    }

    /// <summary>
    /// Формирует план для исправления внутри слова, перепечатывая только изменившийся хвост: длинная
    /// подстановка во время быстрого набора искажается в некоторых приложениях.
    /// </summary>
    public static SystemInputPlan For(string typedWord, int prefixLength, bool afterSpace, CorrectedWord correction)
    {
        var plan = For(typedWord.Length + prefixLength, afterSpace, correction);
        if (prefixLength != 0 || afterSpace)
            return plan;
        string replacement = correction.Replacement;
        int common = 0;
        while (common < typedWord.Length && common < replacement.Length && typedWord[common] == replacement[common])
            common++;
        return plan with { BackspaceCount = typedWord.Length - common, Replacement = replacement[common..] };
    }
}