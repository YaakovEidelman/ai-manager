using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class MarkdownAndAttachmentsTests
{
    [Fact]
    public void MarkdownDocumentParser_ParsesTablesWithAlignmentsEscapesAndSurroundingText()
    {
        var md = """
        Summary before table:

        | Name | Status | Count |
        | :--- | :---: | ---: |
        | `a\|b` | **ok** | 12 |
        | short |
        | extra | two | 3 | 4 |

        After table.
        """;

        var blocks = MarkdownDocumentParser.Parse(md);
        Assert.Equal(3, blocks.Count);
        Assert.Equal("Summary before table:", Assert.IsType<MarkdownParagraphBlock>(blocks[0]).Text);

        var table = Assert.IsType<MarkdownTableBlock>(blocks[1]);
        Assert.Equal(["Name", "Status", "Count"], table.Headers);
        Assert.Equal(
            [MarkdownTableAlignment.Left, MarkdownTableAlignment.Center, MarkdownTableAlignment.Right],
            table.Alignments);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(["`a|b`", "**ok**", "12"], table.Rows[0]);
        Assert.Equal(["short", "", ""], table.Rows[1]);
        Assert.Equal(["extra", "two", "3"], table.Rows[2]);

        Assert.Equal("After table.", Assert.IsType<MarkdownParagraphBlock>(blocks[2]).Text);
    }

    [Fact]
    public void MarkdownDocumentParser_ParsesOuterPipeLessTablesAndPipesInBackticks()
    {
        var md = """
        Col A | Col B
        --- | ---:
        `x | y` | `a\|b`
        """;

        var blocks = MarkdownDocumentParser.Parse(md);
        var table = Assert.IsType<MarkdownTableBlock>(Assert.Single(blocks));
        Assert.Equal(["Col A", "Col B"], table.Headers);
        Assert.Equal([MarkdownTableAlignment.Left, MarkdownTableAlignment.Right], table.Alignments);
        Assert.Single(table.Rows);
        Assert.Equal(["`x | y`", "`a|b`"], table.Rows[0]);
    }

    [Fact]
    public void MarkdownDocumentParser_ParsesFencesHeadingsHrsBlockquotesListsAndImages()
    {
        var md = """
        ###### Level Six

        ~~~diff
        +added
        ```nested
        ~~~

        ```csharp
        var x = 1;

        > [!WARNING] Heads up
        > - [x] done item
        > - [ ] open item

        ---

        1. First
          - Nested bullet
        2) Second

        ![Diagram](<docs/arch diagram.png> "arch")
        """;

        var blocks = MarkdownDocumentParser.Parse(md);

        var heading = Assert.IsType<MarkdownHeadingBlock>(blocks[0]);
        Assert.Equal(6, heading.Level);
        Assert.Equal("Level Six", heading.Text);

        var diffFence = Assert.IsType<MarkdownCodeBlock>(blocks[1]);
        Assert.Equal("diff", diffFence.Language);
        Assert.Equal("+added\n```nested", diffFence.Code);

        var quoteFence = Assert.IsType<MarkdownCodeBlock>(blocks[2]);
        Assert.Equal("csharp", quoteFence.Language);
        Assert.Contains("var x = 1;", quoteFence.Code);

        var blocks2 = MarkdownDocumentParser.Parse("""
        > [!WARNING] Heads up
        > - [x] done item
        > - [ ] open item

        ---

        1. First
          - Nested bullet
        2) Second

        ![Diagram](<docs/arch diagram.png> "arch")
        """);

        Assert.Equal(4, blocks2.Count);

        var quote = Assert.IsType<MarkdownBlockquoteBlock>(blocks2[0]);
        Assert.Equal("WARNING", quote.CalloutKind);
        Assert.Equal(2, quote.Children.Count);
        Assert.Equal("Heads up", Assert.IsType<MarkdownParagraphBlock>(quote.Children[0]).Text);
        var quoteList = Assert.IsType<MarkdownListBlock>(quote.Children[1]);
        Assert.Equal(2, quoteList.Items.Count);
        Assert.True(quoteList.Items[0].IsChecked);
        Assert.False(quoteList.Items[1].IsChecked);

        Assert.IsType<MarkdownHorizontalRuleBlock>(blocks2[1]);

        var list = Assert.IsType<MarkdownListBlock>(blocks2[2]);
        Assert.Equal(3, list.Items.Count);
        Assert.True(list.Items[0].IsOrdered);
        Assert.Equal("1.", list.Items[0].Marker);
        Assert.Equal(0, list.Items[0].IndentLevel);
        Assert.False(list.Items[1].IsOrdered);
        Assert.Equal(1, list.Items[1].IndentLevel);
        Assert.True(list.Items[2].IsOrdered);
        Assert.Equal("2)", list.Items[2].Marker);

        var img = Assert.IsType<MarkdownImageBlock>(blocks2[3]);
        Assert.Equal("Diagram", img.AltText);
        Assert.Equal("docs/arch diagram.png", img.Source);
    }

    [Fact]
    public void InlineLinkParser_SupportsExtendedFormattingWhilePreservingSnakeCaseIdentifiers()
    {
        var segments = InlineLinkParser.ParseMarkdownInlines(
            @"Keep snake_case_identifier and foo__bar__baz, use ***both***, __bold__, _ital_, ~~old~~, \*lit\*, and ![pic](a.png).");

        Assert.DoesNotContain(segments, s => s.Kind != InlineSegmentKind.Text && s.Text.Contains("case", StringComparison.Ordinal));
        Assert.DoesNotContain(segments, s => s.Kind != InlineSegmentKind.Text && s.Text.Contains("bar", StringComparison.Ordinal));
        Assert.Contains(segments, s => s.Kind == InlineSegmentKind.BoldItalic && s.Text == "both");
        Assert.Contains(segments, s => s.Kind == InlineSegmentKind.Bold && s.Text == "bold");
        Assert.Contains(segments, s => s.Kind == InlineSegmentKind.Italic && s.Text == "ital");
        Assert.Contains(segments, s => s.Kind == InlineSegmentKind.Strikethrough && s.Text == "old");
        Assert.Contains(segments, s => s.Kind == InlineSegmentKind.Text && s.Text.Contains("*lit*", StringComparison.Ordinal));
        Assert.Contains(segments, s => s.Kind == InlineSegmentKind.Link && s.Text == "pic" && s.Target == "a.png");
    }

    [Fact]
    public void ClaudeProtocol_And_ConversationBuilder_HandleNonTextAssistantBlocks()
    {
        var json = """
        {
          "type": "assistant",
          "uuid": "msg-1",
          "message": {
            "role": "assistant",
            "content": [
              { "type": "thinking", "thinking": "Step 1: inspect data" },
              { "type": "redacted_thinking", "data": "secret" },
              { "type": "image", "source": { "type": "base64", "media_type": "image/png", "data": "AAAA" } },
              { "type": "image", "source": { "type": "url", "url": "https://example.com/chart.png" } },
              { "type": "document", "title": "Spec", "source": { "type": "text", "media_type": "text/plain", "data": "spec body" } },
              { "type": "web_search_tool_result", "content": [ { "title": "Docs", "url": "https://docs.example.com" } ] },
              { "type": "chart_widget", "values": [1, 2, 3] },
              { "type": "text", "text": "Done." }
            ]
          }
        }
        """;

        var events = ClaudeProtocol.ParseStreamLine(json);
        var attachments = events.OfType<AssistantAttachmentEvent>().ToList();
        Assert.Equal(6, attachments.Count);
        Assert.DoesNotContain(attachments, a => a.Kind == "redacted_thinking");

        var items = new ObservableCollection<ConversationItem>();
        var builder = new ConversationBuilder();
        foreach (var ev in events)
        {
            builder.Apply(items, ev);
        }

        Assert.Equal(7, items.Count);

        var thinking = Assert.IsType<AssistantAttachmentItem>(items[0]);
        Assert.Equal("thinking", thinking.Kind);
        Assert.False(thinking.IsExpanded);
        Assert.Equal("Step 1: inspect data", thinking.TextContent);

        var imgBase64 = Assert.IsType<AssistantAttachmentItem>(items[1]);
        Assert.True(imgBase64.IsImage);
        Assert.True(imgBase64.IsExpanded);
        Assert.Equal("image/png", imgBase64.MediaType);
        Assert.Equal("AAAA", imgBase64.Base64Data);

        var imgUrl = Assert.IsType<AssistantAttachmentItem>(items[2]);
        Assert.True(imgUrl.IsImage);
        Assert.Equal("https://example.com/chart.png", imgUrl.Url);

        var doc = Assert.IsType<AssistantAttachmentItem>(items[3]);
        Assert.Equal("document", doc.Kind);
        Assert.Equal("Spec", doc.Title);
        Assert.Equal("spec body", doc.TextContent);

        var search = Assert.IsType<AssistantAttachmentItem>(items[4]);
        Assert.True(search.IsMarkdownBody);
        Assert.Contains("[Docs](https://docs.example.com)", search.TextContent);

        var custom = Assert.IsType<AssistantAttachmentItem>(items[5]);
        Assert.Equal("chart_widget", custom.Kind);
        Assert.Contains("\"values\"", custom.TextContent);

        var reply = Assert.IsType<AssistantMessageItem>(items[6]);
        Assert.Equal("Done.", reply.Markdown);
    }
}
