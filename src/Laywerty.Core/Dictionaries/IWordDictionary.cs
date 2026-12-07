namespace Laywerty.Core.Dictionaries;

public interface IWordDictionary
{
    bool Contains(Language language, string word);
    bool HasPrefix(Language language, string prefix);

    /// <summary>Возвращает однозначный словарный вариант с ё в нижнем регистре, если исходное слово отсутствует.</summary>
    string? FindYoReplacement(string word) => null;

    /// <summary>Неизменяемые пары, появляющиеся в хотя бы одном различных слове словаря из трёх или более
    /// графем.</summary>
    IReadOnlySet<string> GetPossibleBigrams(Language language);

    /// <summary>Неизменяемые пары, появляющиеся в не менее чем восьми различных словах словаря из трёх или
    /// более графем.</summary>
    IReadOnlySet<string> GetPlausibleBigrams(Language language);
}
