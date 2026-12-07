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

    [Fact]
    public void SameLanguageCorrectionDoesNotSwitchLayout()
    {
        var sameLanguageCorrection = new CorrectedWord("hello", "same-layout", SwitchLayout: false, WasLearned: false);

        SystemInputPlan plan = SystemInputPlan.For(typedWordLength: 5, afterSpace: true, sameLanguageCorrection);

        Assert.False(plan.SwitchLayout);
    }
}