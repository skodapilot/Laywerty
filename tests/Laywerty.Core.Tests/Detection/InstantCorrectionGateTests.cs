using Laywerty.Core.Detection;

namespace Laywerty.Core.Tests.Detection;

public class InstantCorrectionGateTests
{
    [Fact]
    public void BoundaryConsumesCorrectionExactlyOnce()
    {
        var gate = new InstantCorrectionGate();
        Assert.False(gate.WasCorrected);
        Assert.False(gate.ConsumeIfCorrected());
        gate.MarkCorrected();
        Assert.True(gate.WasCorrected);
        Assert.Null(gate.LandedLanguage);
        gate.MarkLanded(Language.Russian);
        gate.MarkLearnable("en-layout", "ru-layout");
        Assert.Equal(Language.Russian, gate.LandedLanguage);
        Assert.Equal(("en-layout", "ru-layout"), gate.LearnLayouts);
        Assert.True(gate.ConsumeIfCorrected());
        Assert.False(gate.ConsumeIfCorrected());
        Assert.False(gate.WasCorrected);
        Assert.Null(gate.LandedLanguage);
        Assert.Null(gate.LearnLayouts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewWordOrContextInvalidationClearsAllEvidence(bool newWord)
    {
        var gate = new InstantCorrectionGate();
        gate.MarkCorrected();
        gate.MarkLanded(Language.Russian);
        gate.MarkLearnable("en-layout", "ru-layout");
        Assert.True(gate.WasCorrected);
        Assert.Equal(Language.Russian, gate.LandedLanguage);
        Assert.Equal(("en-layout", "ru-layout"), gate.LearnLayouts);
        if (newWord)
            gate.StartNewWord();
        else
            gate.Reset();
        Assert.False(gate.ConsumeIfCorrected());
        Assert.False(gate.WasCorrected);
        Assert.Null(gate.LandedLanguage);
        Assert.Null(gate.LearnLayouts);
    }
}
