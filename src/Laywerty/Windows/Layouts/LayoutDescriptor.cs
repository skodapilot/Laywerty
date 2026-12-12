using System.Diagnostics.CodeAnalysis;
using Laywerty.Core;

namespace Laywerty.Windows.Layouts;

public enum LayoutSupport
{
    Supported,
    Unsupported,
    Ambiguous
}

/// <summary>
/// Проверенная проекция раскладки или неподдерживаемая локаль ввода. Только поддерживаемые дескрипторы имеют
/// стабильный идентификатор, подходящий для портативных настроек.
/// </summary>
public sealed record LayoutDescriptor(string? Id, string DisplayName, Language? Language, LayoutSupport Support);

/// <summary>Предоставленная позиция кода Make-1 в основном блоке клавиатуры с явными
/// модификаторами.</summary>
public readonly record struct PhysicalKeyPosition(int ScanCode, bool Shifted = false, bool CapsLock = false);

/// <summary>Чистые проекции стандартных основных блоков клавиатур США, Великобритании и России.</summary>
public static class LayoutProjection
{
    public const string UsId = "windows:us";
    public const string UkId = "windows:uk";
    public const string RussianId = "windows:ru";

    // Клавиша ISO дополнительная (56) и пробел (39) следуют за четырьмя печатными строками.
    internal static ReadOnlySpan<int> ScanCodes =>
    [
        0x29, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D,
        0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x1B,
        0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2B,
        0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x56, 0x39
    ];

    internal sealed record StandardLayout(
        LayoutDescriptor Descriptor, ushort LanguageId, string Unshifted, string Shifted)
    {
        public string CapsLock { get; } = CapsLockProjection(Unshifted, Shifted, false);
        public string ShiftCapsLock { get; } = CapsLockProjection(Unshifted, Shifted, true);

        private static string CapsLockProjection(string lower, string upper, bool shifted)
        {
            var result = new char[lower.Length];
            for (int key = 0; key < result.Length; key++)
                result[key] = shifted != char.IsLetter(lower[key]) ? upper[key] : lower[key];
            return new string(result);
        }
    }

    private static readonly StandardLayout[] Standards =
    [
        new(new(UsId, "English (US QWERTY)", Language.English, LayoutSupport.Supported), 0x0409,
            "`1234567890-=qwertyuiop[]asdfghjkl;'\\zxcvbnm,./\\ ",
            "~!@#$%^&*()_+QWERTYUIOP{}ASDFGHJKL:\"|ZXCVBNM<>?| "),
        new(new(UkId, "English (UK QWERTY)", Language.English, LayoutSupport.Supported), 0x0809,
            "`1234567890-=qwertyuiop[]asdfghjkl;'#zxcvbnm,./\\ ",
            "¬!\"£$%^&*()_+QWERTYUIOP{}ASDFGHJKL:@~ZXCVBNM<>?| "),
        new(new(RussianId, "Russian (ЙЦУКЕН)", Language.Russian, LayoutSupport.Supported), 0x0419,
            "ё1234567890-=йцукенгшщзхъфывапролджэ\\ячсмитьбю.\\ ",
            "Ё!\"№;%:?*()_+ЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭ/ЯЧСМИТЬБЮ,/ ")
    ];

    internal static StandardLayout? Find(string? id) =>
        Standards.SingleOrDefault(layout => layout.Descriptor.Id == id);

    internal static StandardLayout? Match(KeyboardLayoutSnapshot snapshot) =>
        Standards.SingleOrDefault(layout => layout.LanguageId == snapshot.LanguageId &&
            layout.Unshifted == snapshot.Unshifted && layout.Shifted == snapshot.Shifted &&
            layout.CapsLock == snapshot.CapsLock && layout.ShiftCapsLock == snapshot.ShiftCapsLock);

    /// <summary>
    /// Преобразует предоставленный текст по основным блокам без сдвига/с со сдвигом. Символы
    /// вне этих чтений остаются литералами. Исходный символ с несколькими различными возможными целевыми
    /// чтениями приводит к неудаче всего преобразования.
    /// </summary>
    public static bool TryConvertText(string sourceId, string targetId, string text,
        [NotNullWhen(true)] out string? converted) =>
        TryConvertText(sourceId, targetId, text, keepAmbiguousCharacters: false, out converted);

    internal static string? ConvertSelection(string sourceId, string targetId, string text) =>
        TryConvertText(sourceId, targetId, text, keepAmbiguousCharacters: true, out var converted) && converted != text
            ? converted
            : null;

    private static bool TryConvertText(string sourceId, string targetId, string text, bool keepAmbiguousCharacters,
        [NotNullWhen(true)] out string? converted)
    {
        ArgumentNullException.ThrowIfNull(text);
        converted = null;
        var source = Find(sourceId);
        var target = Find(targetId);
        if (source is null || target is null)
            return false;

        char[] result = text.ToCharArray();
        for (int index = 0; index < result.Length; index++)
        {
            char? reading = null;
            for (int key = 0; key < source.Unshifted.Length; key++)
            {
                bool ambiguous = source.Unshifted[key] == text[index] && !TryMergeReading(ref reading, target.Unshifted[key]) ||
                    source.Shifted[key] == text[index] && !TryMergeReading(ref reading, target.Shifted[key]);
                if (!ambiguous)
                    continue;
                if (!keepAmbiguousCharacters)
                    return false;
                reading = null;
                break;
            }
            result[index] = reading ?? text[index];
        }
        converted = new string(result);
        return true;
    }

    private static bool TryMergeReading(ref char? reading, char next)
    {
        if (reading is not null && reading != next)
            return false;
        reading = next;
        return true;
    }

    /// <summary>Отображает явные позиции. Неподдерживаемые позиции завершаются без частичного
    /// результата.</summary>
    public static bool TryProjectPositions(string layoutId, IReadOnlyList<PhysicalKeyPosition> positions,
        [NotNullWhen(true)] out string? text)
    {
        ArgumentNullException.ThrowIfNull(positions);
        text = null;
        var layout = Find(layoutId);
        if (layout is null)
            return false;

        var result = new char[positions.Count];
        for (int index = 0; index < positions.Count; index++)
        {
            var position = positions[index];
            int key = ScanCodes.IndexOf(position.ScanCode);
            if (key < 0)
                return false;

            string projection = (position.Shifted, position.CapsLock) switch
            {
                (false, false) => layout.Unshifted,
                (true, false) => layout.Shifted,
                (false, true) => layout.CapsLock,
                (true, true) => layout.ShiftCapsLock
            };
            result[index] = projection[key];
        }
        text = new string(result);
        return true;
    }
}
