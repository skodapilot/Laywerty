using Laywerty.Core.Detection;

namespace Laywerty.Core.Tests.Detection;

public class CorrectionAvalancheGuardTests
{
    [Fact]
    public void ThreeConsecutiveFiresSuppressCorrectionsUntilPhysicalInput()
    {
        var guard = new CorrectionAvalancheGuard();
        Assert.True(guard.CanFire);
        for (int count = 1; count <= 3; count++)
        {
            guard.RecordFired();
            Assert.Equal(count, guard.ConsecutiveWithoutPhysicalInput);
            Assert.Equal(count < 3, guard.CanFire);
        }
        guard.RegisterPhysicalEvent();
        Assert.Equal(0, guard.ConsecutiveWithoutPhysicalInput);
        Assert.True(guard.CanFire);
        guard.RecordFired();
        guard.RegisterPhysicalEvent();
        Assert.Equal(0, guard.ConsecutiveWithoutPhysicalInput);
    }

    [Fact]
    public void ExplicitLimitOverridesDefault()
    {
        var guard = new CorrectionAvalancheGuard(limit: 1);
        Assert.True(guard.CanFire);
        guard.RecordFired();
        Assert.False(guard.CanFire);
        guard.RegisterPhysicalEvent();
        Assert.True(guard.CanFire);
    }
}
