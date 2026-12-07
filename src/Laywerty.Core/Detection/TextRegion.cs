namespace Laywerty.Core.Detection;

/// <summary>Контекст явно предоставлен вызывающим кодом.</summary>
public enum TextRegion
{
    Unknown,
    Prose,
    Code,
    StringLiteral,
    Command
}
