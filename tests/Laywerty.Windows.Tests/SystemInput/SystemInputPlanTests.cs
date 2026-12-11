using Laywerty.Windows.SystemInput;

namespace Laywerty.Windows.Tests.SystemInput;

public class SystemInputPlanTests
{
    [Fact]
    public void PlanBackspacesWordPlusSpaceAndReaddsSpace()
    {
        var switchCorrection = new CorrectedWord("Привет", "target-layout", SwitchLayout: true, WasLearned: false);

        SystemInputPlan plan = SystemInputPlan.For(typedWordLength: 5, afterSpace: true, switchCorrection);

        Assert.Equal(6, plan.BackspaceCount);
        Assert.True(plan.TrailingSpace);
    }

    [Fact]
    public void InstantPlanOmitsTrailingSpace()
    {
        var instantCorrection = new CorrectedWord("Привет", "target-layout", SwitchLayout: true, WasLearned: false);

        SystemInputPlan plan = SystemInputPlan.For(typedWordLength: 5, afterSpace: false, instantCorrection);

        Assert.Equal(5, plan.BackspaceCount);
        Assert.False(plan.TrailingSpace);
    }

    [Theory]
    [InlineData("192.168ю1", "192.168.1", 2, ".1")]
    [InlineData("192ю1", "192.1", 2, ".1")]
    [InlineData("ghbdtn", "привет", 6, "привет")]
    public void InstantPlanRetypesOnlyChangedTail(string typed, string replacement, int backspaces, string text)
    {
        var correction = new CorrectedWord(replacement, "layout", SwitchLayout: false, WasLearned: false);

        SystemInputPlan plan = SystemInputPlan.For(typed, prefixLength: 0, afterSpace: false, correction);

        Assert.Equal(backspaces, plan.BackspaceCount);
        Assert.Equal(text, plan.Replacement);
    }

    [Fact]
    public void BoundaryPlanRetypesWholeWord()
    {
        var correction = new CorrectedWord("192.168.1.", "layout", SwitchLayout: false, WasLearned: false);

        SystemInputPlan plan = SystemInputPlan.For("192.168.1ю", prefixLength: 0, afterSpace: true, correction);

        Assert.Equal(11, plan.BackspaceCount);
        Assert.Equal("192.168.1.", plan.Replacement);
        Assert.True(plan.TrailingSpace);
    }

    [Fact]
    public void SameLanguageCorrectionDoesNotSwitchLayout()
    {
        var sameLanguageCorrection = new CorrectedWord("hello", "same-layout", SwitchLayout: false, WasLearned: false);

        SystemInputPlan plan = SystemInputPlan.For(typedWordLength: 5, afterSpace: true, sameLanguageCorrection);

        Assert.False(plan.SwitchLayout);
    }
}