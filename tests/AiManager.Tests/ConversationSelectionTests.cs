using AiManager.Services;
using Avalonia;
using Xunit;

namespace AiManager.Tests;

public sealed class ConversationSelectionTests
{
    [Fact]
    public void ComputeBlockSelectionRanges_HandlesSingleForwardAndBackwardMultiBlock()
    {
        int[] lengths = [10, 20, 15, 8];

        var singleForward = ConversationSelectionMath.ComputeBlockSelectionRanges(
            lengths.Length,
            1,
            3,
            1,
            12,
            i => lengths[i]);
        Assert.Equal((0, 0), singleForward[0]);
        Assert.Equal((3, 12), singleForward[1]);
        Assert.Equal((0, 0), singleForward[2]);

        var singleBackward = ConversationSelectionMath.ComputeBlockSelectionRanges(
            lengths.Length,
            1,
            12,
            1,
            3,
            i => lengths[i]);
        Assert.Equal((3, 12), singleBackward[1]);

        var down = ConversationSelectionMath.ComputeBlockSelectionRanges(
            lengths.Length,
            0,
            4,
            3,
            5,
            i => lengths[i]);
        Assert.Equal((4, 10), down[0]);
        Assert.Equal((0, 20), down[1]);
        Assert.Equal((0, 15), down[2]);
        Assert.Equal((0, 5), down[3]);

        var up = ConversationSelectionMath.ComputeBlockSelectionRanges(
            lengths.Length,
            3,
            5,
            0,
            4,
            i => lengths[i]);
        Assert.Equal((4, 10), up[0]);
        Assert.Equal((0, 20), up[1]);
        Assert.Equal((0, 15), up[2]);
        Assert.Equal((0, 5), up[3]);

        var clamped = ConversationSelectionMath.ComputeBlockSelectionRanges(
            lengths.Length,
            0,
            -5,
            1,
            999,
            i => lengths[i]);
        Assert.Equal((0, 10), clamped[0]);
        Assert.Equal((0, 20), clamped[1]);
    }

    [Fact]
    public void FindTargetBlock_HandlesInsideMarginsTableCellsAndVerticalGaps()
    {
        var blocks = new[]
        {
            new SelectableBlockLayout(0, new Rect(60, 20, 400, 24), 30),
            new SelectableBlockLayout(1, new Rect(60, 60, 120, 24), 10),
            new SelectableBlockLayout(2, new Rect(190, 60, 120, 24), 10),
            new SelectableBlockLayout(3, new Rect(60, 110, 400, 30), 40)
        };

        var inside = ConversationSelectionMath.FindTargetBlock(blocks, new Point(100, 30), -1);
        Assert.Equal(new BlockTargetHit(0, PointHitKind.Inside), inside);

        var leftMargin = ConversationSelectionMath.FindTargetBlock(blocks, new Point(20, 30), 0);
        Assert.Equal(new BlockTargetHit(0, PointHitKind.LeftOfBlock), leftMargin);

        var rightCell = ConversationSelectionMath.FindTargetBlock(blocks, new Point(350, 70), 1);
        Assert.Equal(new BlockTargetHit(2, PointHitKind.RightOfBlock), rightCell);

        var betweenCells = ConversationSelectionMath.FindTargetBlock(blocks, new Point(182, 70), 1);
        Assert.Equal(new BlockTargetHit(1, PointHitKind.RightOfBlock), betweenCells);

        var aboveAll = ConversationSelectionMath.FindTargetBlock(blocks, new Point(100, 5), 1);
        Assert.Equal(new BlockTargetHit(0, PointHitKind.BeforeBlock), aboveAll);

        var belowAll = ConversationSelectionMath.FindTargetBlock(blocks, new Point(100, 200), 1);
        Assert.Equal(new BlockTargetHit(3, PointHitKind.AfterBlock), belowAll);

        var gapDown = ConversationSelectionMath.FindTargetBlock(blocks, new Point(100, 95), 0);
        Assert.Equal(new BlockTargetHit(2, PointHitKind.AfterBlock), gapDown);

        var gapUp = ConversationSelectionMath.FindTargetBlock(blocks, new Point(100, 95), 3);
        Assert.Equal(new BlockTargetHit(3, PointHitKind.BeforeBlock), gapUp);
    }

    [Fact]
    public void FindWordRange_SelectsWordsWhitespaceAndPunctuationCleanly()
    {
        const string sample = "hello snake_case_id,   world!";

        Assert.Equal((0, 5), ConversationSelectionMath.FindWordRange(sample, 2));
        Assert.Equal((6, 19), ConversationSelectionMath.FindWordRange(sample, 11));
        Assert.Equal((19, 20), ConversationSelectionMath.FindWordRange(sample, 19));
        Assert.Equal((20, 23), ConversationSelectionMath.FindWordRange(sample, 21));
        Assert.Equal((28, 29), ConversationSelectionMath.FindWordRange(sample, 99));
        Assert.Equal((0, 0), ConversationSelectionMath.FindWordRange(string.Empty, 0));
    }

    [Fact]
    public void CombineSelectedChunks_StripsObjectReplacementsAndFormatsRows()
    {
        var combined = ConversationSelectionMath.CombineSelectedChunks(
        [
            ("First paragraph\uFFFC line", false),
            ("\uFFFC", false),
            ("ColA", false),
            ("ColB", true),
            ("Next line", false)
        ]);

        Assert.Equal("First paragraph line\nColA\tColB\nNext line", combined);
    }
}
