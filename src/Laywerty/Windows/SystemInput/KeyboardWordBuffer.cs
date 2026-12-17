using System.Text;

namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Ограниченная, в памяти накопление символов, набранных с момента последней замены слова.
/// Отражает семантику <c>mk::Buffer</c> главной клавиатуры: отслеживает текущее слово,
/// копию для отмены до автоматической замены и состояние отклонённого ввода и границы.
/// Содержимое никогда не сохраняется, не логируется и не сериализуется.
/// </summary>
public sealed class KeyboardWordBuffer
{
    /// <summary>Максимальное количество символов, которое может накопить слово.</summary>
    public const int MaxLength = 64;

    private readonly StringBuilder word = new(MaxLength);
    private string before = "";
    private bool afterSpace;
    private bool automatic;
    private bool rejected;
    private bool startUnknown;

    /// <summary>Накопленное слово или пустая строка, если ничего не набрано.</summary>
    public string Word => word.ToString();

    internal bool IsEmpty => word.Length == 0;

    /// <summary>Копия для отмены до последней автоматической замены.</summary>
    public string Before => before;

    /// <summary>Был введён пробел после <see cref="Word"/>.</summary>
    public bool AfterSpace => afterSpace;

    /// <summary>Буфер находится в состоянии отклонения и игнорирует дальнейший ввод до очистки.</summary>
    public bool Rejected => rejected;

    /// <summary>Последняя замена была автоматической (мгновенной), а не ручной отменой/повтором.</summary>
    public bool Automatic => automatic;

    /// <summary>Слово начато после потери контекста: текст слева от него неизвестен.</summary>
    public bool StartUnknown => startUnknown;

    /// <summary>Начинает новое слово, не зная, что находится слева от курсора.</summary>
    public void RestartUnknown()
    {
        Clear();
        startUnknown = true;
    }

    /// <summary>
    /// Добавляет символ к текущему слову. Если только что был введён пробел-разделитель,
    /// буфер начинается заново; отклонённый буфер игнорирует ввод, а полное слово отклоняется.
    /// </summary>
    public void Append(char c)
    {
        if (afterSpace)
            Clear();
        if (rejected)
            return;
        if (word.Length == MaxLength)
        {
            Reject();
            return;
        }
        word.Append(c);
    }

    /// <summary>Удаляет последний символ или отклоняет буфер, если ничего удалять не нужно.</summary>
    public void Backspace()
    {
        if (rejected)
            return;
        automatic = false;
        if (afterSpace)
        {
            afterSpace = false;
            return;
        }
        if (word.Length > 0)
            word.Length--;
        else
            Reject();
    }

    /// <summary>Отмечает пробел-разделитель после текущего слова или очищает буфер без слова.</summary>
    public void Boundary()
    {
        if (afterSpace || rejected || word.Length == 0)
            Clear();
        else
            afterSpace = true;
    }

    /// <summary>Заменяет текущее слово, сохраняя копию для отмены только при автоматической замене.</summary>
    public void Replace(string replacement, bool automatic)
    {
        before = automatic ? Word : "";
        word.Clear();
        word.Append(replacement);
        this.automatic = automatic;
    }

    /// <summary>Очищает слово и отклоняет буфер до явной очистки.</summary>
    public void Reject()
    {
        Clear();
        rejected = true;
    }

    /// <summary>Сбрасывает буфер в начальное, пустое, непротиворечивое состояние.</summary>
    public void Clear()
    {
        word.Clear();
        before = "";
        afterSpace = false;
        automatic = false;
        rejected = false;
        startUnknown = false;
    }
}