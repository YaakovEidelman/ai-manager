using AiManager.Controls;
using AiManager.Models;
using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class UserBubbleTests
{
    [Fact]
    public void ShortPrompt_IsNotCollapsible_DefaultsExpandedWithFullText()
    {
        var item = new UserMessageItem { Text = "Hello, world!" };

        Assert.False(item.IsCollapsible);
        Assert.True(item.IsExpanded);
        Assert.Equal(item.Text, item.DisplayText);
        Assert.Equal(1, item.LineCount);

        item.ToggleExpandedCommand.Execute(null);

        Assert.True(item.IsExpanded);
        Assert.Equal(item.Text, item.DisplayText);
    }

    [Fact]
    public void LongPromptByCharCount_IsCollapsible_StartsExpandedAndTogglesToCollapsedPreview()
    {
        var longText = new string('a', UserMessageItem.CollapseCharThreshold + 50);
        var item = new UserMessageItem { Text = longText };

        Assert.True(item.IsCollapsible);
        Assert.True(item.IsExpanded);
        Assert.Equal(longText, item.DisplayText);
        Assert.Equal("▾", item.ExpandChevron);
        Assert.Equal("collapse long prompt", item.ToggleTooltip);
        Assert.Equal("1 lines", item.CollapsedToggleHint);

        item.ToggleExpandedCommand.Execute(null);

        Assert.False(item.IsExpanded);
        Assert.Equal(item.CollapsedPreviewText, item.DisplayText);
        Assert.True(item.DisplayText.Length < longText.Length);
        Assert.EndsWith("...", item.DisplayText);
        Assert.Equal("▸", item.ExpandChevron);
        Assert.Equal("expand full prompt", item.ToggleTooltip);
        Assert.Equal($"1 lines · {longText.Length:N0} chars", item.CollapsedToggleHint);

        item.ToggleExpandedCommand.Execute(null);

        Assert.True(item.IsExpanded);
        Assert.Equal(longText, item.DisplayText);
    }

    [Fact]
    public void LongPromptByLineCount_UnderCharThreshold_IsCollapsibleAndToggles()
    {
        var lines = Enumerable.Range(1, UserMessageItem.CollapseLineThreshold + 2)
            .Select(i => $"line {i}");
        var text = string.Join("\n", lines);
        Assert.True(text.Length < UserMessageItem.CollapseCharThreshold);

        var item = new UserMessageItem { Text = text };

        Assert.True(item.IsCollapsible);
        Assert.Equal(UserMessageItem.CollapseLineThreshold + 2, item.LineCount);
        Assert.True(item.IsExpanded);
        Assert.Equal(text, item.DisplayText);

        item.ToggleExpandedCommand.Execute(null);

        Assert.False(item.IsExpanded);
        Assert.Equal(item.CollapsedPreviewText, item.DisplayText);
        Assert.EndsWith("...", item.DisplayText);

        item.ToggleExpandedCommand.Execute(null);

        Assert.True(item.IsExpanded);
        Assert.Equal(text, item.DisplayText);
    }

    [Fact]
    public void SystemNotice_NeverCollapsible_EvenWhenExceedingCharThreshold()
    {
        var longNotice = new string('x', UserMessageItem.CollapseCharThreshold + 200);
        var item = new UserMessageItem
        {
            Text = longNotice,
            IsSystemNotice = true
        };

        Assert.False(item.IsCollapsible);
        Assert.True(item.IsExpanded);
        Assert.Equal(longNotice, item.DisplayText);

        item.ToggleExpandedCommand.Execute(null);

        Assert.True(item.IsExpanded);
        Assert.Equal(longNotice, item.DisplayText);
    }

    [Fact]
    public void CollapsedPreviewText_CapsLinesAndChars_AndNormalizesCrLf()
    {
        var multiLineCrLf = string.Join("\r\n", Enumerable.Range(1, 12).Select(i => $"row {i}   "));
        var multiLineItem = new UserMessageItem { Text = multiLineCrLf };

        var multiPreview = multiLineItem.CollapsedPreviewText;
        Assert.DoesNotContain("\r", multiPreview);
        Assert.EndsWith("...", multiPreview);
        var previewLines = multiPreview.Split('\n');
        Assert.Equal(UserMessageItem.CollapsedPreviewMaxLines, previewLines.Length);
        Assert.Equal("row 4...", previewLines[^1]);

        var longLine = new string('z', UserMessageItem.CollapsedPreviewMaxChars + 400);
        var longLineItem = new UserMessageItem { Text = longLine };

        var charPreview = longLineItem.CollapsedPreviewText;
        Assert.EndsWith("...", charPreview);
        Assert.Equal(UserMessageItem.CollapsedPreviewMaxChars + 3, charPreview.Length);
    }

    [Fact]
    public void LinkSelectableTextBlock_NormalizeLineEndings_ConvertsCrLfAndCrToLf()
    {
        Assert.Equal(string.Empty, LinkSelectableTextBlock.NormalizeLineEndings(string.Empty));
        Assert.Equal("a\nb\nc\nd", LinkSelectableTextBlock.NormalizeLineEndings("a\r\nb\rc\nd"));
    }

    [Fact]
    public void LinkSelectableTextBlock_AddsCompactCopyButtonAfterMarkdownAndPlainLinks()
    {
        var mdBlock = new LinkSelectableTextBlock();
        mdBlock.SetInlineRuns(
            [new InlineSegment(InlineSegmentKind.Link, "Docs", "https://example.com/docs")],
            Avalonia.Media.Brushes.Black,
            Avalonia.Media.Brushes.LightGray,
            Avalonia.Media.Brushes.Gray,
            Avalonia.Media.Brushes.Blue);

        var mdCopy = Assert.Single(mdBlock.Inlines!.OfType<Avalonia.Controls.Documents.InlineUIContainer>());
        var mdBtn = Assert.IsType<CopyIconButton>(mdCopy.Child);
        Assert.Equal("https://example.com/docs", mdBtn.CopyText);
        Assert.Equal("copy link", mdBtn.CopyTooltip);
        Assert.True(mdBtn.IsCompact);

        var plainBlock = new LinkSelectableTextBlock
        {
            PlainLinkText = "Visit https://example.com/path for details"
        };

        var plainCopy = Assert.Single(plainBlock.Inlines!.OfType<Avalonia.Controls.Documents.InlineUIContainer>());
        var plainBtn = Assert.IsType<CopyIconButton>(plainCopy.Child);
        Assert.Equal("https://example.com/path", plainBtn.CopyText);
        Assert.Equal("copy link", plainBtn.CopyTooltip);
        Assert.True(plainBtn.IsCompact);
    }
}
