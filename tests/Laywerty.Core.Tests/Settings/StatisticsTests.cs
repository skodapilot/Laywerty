using Laywerty.Core.Settings;

namespace Laywerty.Core.Tests.Settings;

public class StatisticsTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task ConcurrentRecordingLosesNoCount()
    {
        var statistics = new Statistics();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 10_000; i++)
            {
                statistics.RecordAutoSwitch();
                statistics.RecordTypoFix();
                statistics.RecordShiftSwitch();
                statistics.RecordOptionSwitch();
            }
        })));

        Assert.Equal(40_000, statistics.AutoSwitchCount);
        Assert.Equal(40_000, statistics.TypoFixCount);
        Assert.Equal(40_000, statistics.ShiftSwitchCount);
        Assert.Equal(40_000, statistics.OptionSwitchCount);
    }

    [Fact]
    public void CountersAreIndependentAndHoursUseUpstreamSecondsWithTruncation()
    {
        var stats = new Statistics();
        for (int index = 0; index < 899; index++)
            stats.RecordAutoSwitch();
        for (int index = 0; index < 1799; index++)
            stats.RecordTypoFix();
        for (int index = 0; index < 3599; index++)
            stats.RecordShiftSwitch();
        for (int index = 0; index < 1799; index++)
            stats.RecordOptionSwitch();

        Assert.Equal(899, stats.AutoSwitchCount);
        Assert.Equal(1799, stats.TypoFixCount);
        Assert.Equal(3599, stats.ShiftSwitchCount);
        Assert.Equal(1799, stats.OptionSwitchCount);
        Assert.Equal(0, stats.AutoSwitchHours);
        Assert.Equal(0, stats.TypoFixHours);
        Assert.Equal(0, stats.ShiftHours);
        Assert.Equal(1, stats.OptionHours);

        stats.RecordAutoSwitch();
        stats.RecordTypoFix();
        stats.RecordShiftSwitch();
        stats.RecordOptionSwitch();
        Assert.Equal(1, stats.AutoSwitchHours);
        Assert.Equal(1, stats.TypoFixHours);
        Assert.Equal(1, stats.ShiftHours);
        Assert.Equal(2, stats.OptionHours);
    }

    [Fact]
    public void FirstLaunchIsLazyAndResetClearsAllCountersAndDate()
    {
        var clock = new Clock();
        var stats = new Statistics();
        Assert.Null(stats.FirstLaunchDate);
        Assert.Equal(DateTimeOffset.UnixEpoch, stats.GetFirstLaunchDate(clock));
        clock.Now += TimeSpan.FromDays(1);
        Assert.Equal(DateTimeOffset.UnixEpoch, stats.GetFirstLaunchDate(clock));
        stats.RecordAutoSwitch();
        stats.RecordTypoFix();
        stats.RecordShiftSwitch();
        stats.RecordOptionSwitch();
        stats.ResetAll();

        Assert.Equal(0, stats.AutoSwitchCount);
        Assert.Equal(0, stats.TypoFixCount);
        Assert.Equal(0, stats.ShiftSwitchCount);
        Assert.Equal(0, stats.OptionSwitchCount);
        Assert.Null(stats.FirstLaunchDate);
        Assert.Equal(clock.Now, stats.GetFirstLaunchDate(clock));
    }
}
