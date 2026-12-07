using System.Text.Json.Serialization;
using Laywerty.Core.Detection;

namespace Laywerty.Core.Settings;

/// <summary>Независимые ограничения переключения и ярлыков в явно определенном приложении.</summary>
public sealed record ApplicationProfile(
    [property: JsonRequired] bool BlockAutoSwitch = true,
    [property: JsonRequired] bool BlockInstantCorrection = false,
    [property: JsonRequired] bool BlockHotkeys = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CorrectionMode Mode { get; init; } = CorrectionMode.Inherit;

    [JsonIgnore]
    public bool IsEmpty => !BlockAutoSwitch && !BlockInstantCorrection && !BlockHotkeys && Mode == CorrectionMode.Inherit;
}
