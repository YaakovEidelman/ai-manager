using AiManager.Controls;
using Xunit;

namespace AiManager.Tests;

public sealed class WorkingMascotTests
{
    [Fact]
    public void WorkingMascot_ConstructsWithLargerGuitarStageAndTogglesIsActive()
    {
        var mascot = new WorkingMascot();
        Assert.True(mascot.Width >= 108);
        Assert.True(mascot.Height >= 52);
        Assert.False(mascot.IsActive);

        mascot.IsActive = true;
        Assert.True(mascot.IsActive);

        mascot.IsActive = false;
        Assert.False(mascot.IsActive);
    }

    [Fact]
    public void ComputeIdlePose_WalksAndPausesCalmlyWithinBounds()
    {
        var walkStart = WorkingMascot.ComputeIdlePose(1.0);
        var walkMid = WorkingMascot.ComputeIdlePose(4.0);
        var paused = WorkingMascot.ComputeIdlePose(9.5);

        Assert.False(walkStart.IsPaused);
        Assert.False(walkMid.IsPaused);
        Assert.True(paused.IsPaused);

        Assert.InRange(walkStart.Cx, 20.0, 80.0);
        Assert.InRange(walkMid.Cx, 20.0, 80.0);
        Assert.InRange(paused.Cx, 20.0, 80.0);

        Assert.InRange(walkStart.GroundY, 40.0, 53.0);
        Assert.InRange(walkMid.GroundY, 40.0, 53.0);
        Assert.InRange(paused.GroundY, 40.0, 53.0);

        Assert.NotEqual(walkStart.Cx, walkMid.Cx);
        Assert.Equal(0, paused.StepPhase);
        Assert.Equal(0, paused.WalkBob);
    }
}
