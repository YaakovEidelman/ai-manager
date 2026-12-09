using AiManager.Controls;
using Xunit;

namespace AiManager.Tests;

public sealed class WorkingMascotTests
{
    [Fact]
    public void WorkingMascot_ConstructsWithFourPieceBandStageAndTogglesIsActive()
    {
        var mascot = new WorkingMascot();
        Assert.Equal(352, mascot.Width);
        Assert.Equal(64, mascot.Height);
        Assert.False(mascot.IsActive);

        mascot.IsActive = true;
        Assert.True(mascot.IsActive);

        mascot.IsActive = false;
        Assert.False(mascot.IsActive);
    }

    [Fact]
    public void BandStagePositions_KeepGuitaristCenteredWithAllMembersInBounds()
    {
        var mascot = new WorkingMascot();
        var pos = WorkingMascot.BandStagePositions;

        Assert.True(pos.BassX < pos.DrumsX);
        Assert.True(pos.DrumsX < pos.GuitarX);
        Assert.True(pos.GuitarX < pos.KeysX);

        Assert.InRange(Math.Abs(pos.GuitarX - mascot.Width / 2.0), 0.0, 10.0);
        Assert.InRange(pos.BassX, 24.0, mascot.Width - 24.0);
        Assert.InRange(pos.DrumsX, 24.0, mascot.Width - 24.0);
        Assert.InRange(pos.GuitarX, 24.0, mascot.Width - 24.0);
        Assert.InRange(pos.KeysX, 24.0, mascot.Width - 24.0);
    }

    [Fact]
    public void ComputeIdlePose_WalksAndPausesCalmlyInCenterPocket()
    {
        var walkStart = WorkingMascot.ComputeIdlePose(1.0);
        var walkMid = WorkingMascot.ComputeIdlePose(4.0);
        var paused = WorkingMascot.ComputeIdlePose(9.5);

        Assert.False(walkStart.IsPaused);
        Assert.False(walkMid.IsPaused);
        Assert.True(paused.IsPaused);

        Assert.InRange(walkStart.Cx, 155.0, 205.0);
        Assert.InRange(walkMid.Cx, 155.0, 205.0);
        Assert.InRange(paused.Cx, 155.0, 205.0);

        Assert.InRange(walkStart.GroundY, 48.0, 60.0);
        Assert.InRange(walkMid.GroundY, 48.0, 60.0);
        Assert.InRange(paused.GroundY, 48.0, 60.0);

        Assert.NotEqual(walkStart.Cx, walkMid.Cx);
        Assert.Equal(0, paused.StepPhase);
        Assert.Equal(0, paused.WalkBob);
    }
}
