using System.Text.Json.Serialization;

namespace Laywerty.Core.Settings;

/// <summary>Агрегировать только локальные счётчики, без текста или истории событий.</summary>
public sealed class Statistics
{
    private long autoSwitchCount;
    private long typoFixCount;
    private long shiftSwitchCount;
    private long optionSwitchCount;

    [JsonRequired]
    public DateTimeOffset? FirstLaunchDate { get; set; }
    [JsonRequired]
    public long AutoSwitchCount
    {
        get => Volatile.Read(ref autoSwitchCount);
        set => Volatile.Write(ref autoSwitchCount, value);
    }
    [JsonRequired]
    public long TypoFixCount
    {
        get => Volatile.Read(ref typoFixCount);
        set => Volatile.Write(ref typoFixCount, value);
    }
    [JsonRequired]
    public long ShiftSwitchCount
    {
        get => Volatile.Read(ref shiftSwitchCount);
        set => Volatile.Write(ref shiftSwitchCount, value);
    }
    [JsonRequired]
    public long OptionSwitchCount
    {
        get => Volatile.Read(ref optionSwitchCount);
        set => Volatile.Write(ref optionSwitchCount, value);
    }

    // Оценка сверху: 4, 2, 1 и 4 секунды соответственно на каждое событие.
    // Разделите на события в час, чтобы усечь дробные часы без переполнения.
    [JsonIgnore]
    public long AutoSwitchHours => Math.Max(0, AutoSwitchCount / 900);
    [JsonIgnore]
    public long TypoFixHours => Math.Max(0, TypoFixCount / 1800);
    [JsonIgnore]
    public long ShiftHours => Math.Max(0, ShiftSwitchCount / 3600);
    [JsonIgnore]
    public long OptionHours => Math.Max(0, OptionSwitchCount / 900);

    public DateTimeOffset GetFirstLaunchDate(TimeProvider timeProvider) =>
        FirstLaunchDate ??= timeProvider.GetUtcNow();

    public void RecordAutoSwitch() => Interlocked.Increment(ref autoSwitchCount);
    public void RecordTypoFix() => Interlocked.Increment(ref typoFixCount);
    public void RecordShiftSwitch() => Interlocked.Increment(ref shiftSwitchCount);
    public void RecordOptionSwitch() => Interlocked.Increment(ref optionSwitchCount);

    public void ResetAll()
    {
        Volatile.Write(ref autoSwitchCount, 0);
        Volatile.Write(ref typoFixCount, 0);
        Volatile.Write(ref shiftSwitchCount, 0);
        Volatile.Write(ref optionSwitchCount, 0);
        FirstLaunchDate = null;
    }
}
