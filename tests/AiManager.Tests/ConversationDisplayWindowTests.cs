using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class ConversationDisplayWindowTests
{
    private static ObservableCollection<ConversationItem> CreateMessages(int count)
    {
        var items = new ObservableCollection<ConversationItem>();
        for (var i = 0; i < count; i++)
        {
            items.Add(new UserMessageItem { Text = $"msg-{i}" });
        }

        return items;
    }

    [Fact]
    public void ShortChat_ShowsAllItemsImmediately()
    {
        var source = CreateMessages(12);
        using var window = new ConversationDisplayWindow(source);

        Assert.Equal(0, window.StartIndex);
        Assert.Equal(0, window.HiddenCount);
        Assert.False(window.HasHiddenItems);
        Assert.Equal(12, window.VisibleItems.Count);
        Assert.Equal("msg-0", ((UserMessageItem)window.VisibleItems[0]).Text);
        Assert.Equal("msg-11", ((UserMessageItem)window.VisibleItems[^1]).Text);
    }

    [Fact]
    public void LongChat_InitiallyShowsOnlyTailWindow()
    {
        var source = CreateMessages(150);
        using var window = new ConversationDisplayWindow(source);

        Assert.Equal(120, window.StartIndex);
        Assert.Equal(120, window.HiddenCount);
        Assert.True(window.HasHiddenItems);
        Assert.Equal(ConversationDisplayWindow.DefaultInitialTailCount, window.VisibleItems.Count);
        Assert.Equal("msg-120", ((UserMessageItem)window.VisibleItems[0]).Text);
        Assert.Equal("msg-149", ((UserMessageItem)window.VisibleItems[^1]).Text);
    }

    [Fact]
    public void LoadMore_PrependsOlderBatchInOrderAndFiresEvent()
    {
        var source = CreateMessages(150);
        using var window = new ConversationDisplayWindow(source);
        var events = 0;
        window.HiddenCountChanged += () => events++;

        var added = window.LoadMore(40);
        Assert.Equal(40, added);
        Assert.Equal(80, window.StartIndex);
        Assert.Equal(70, window.VisibleItems.Count);
        Assert.Equal("msg-80", ((UserMessageItem)window.VisibleItems[0]).Text);
        Assert.Equal("msg-149", ((UserMessageItem)window.VisibleItems[^1]).Text);
        Assert.Equal(1, events);

        var added2 = window.LoadMore(200);
        Assert.Equal(80, added2);
        Assert.Equal(0, window.StartIndex);
        Assert.False(window.HasHiddenItems);
        Assert.Equal(150, window.VisibleItems.Count);
        Assert.Equal("msg-0", ((UserMessageItem)window.VisibleItems[0]).Text);
        Assert.Equal(2, events);

        Assert.Equal(0, window.LoadMore(10));
    }

    [Fact]
    public void EnsureItemIncluded_ExpandsWindowToTargetWithContext()
    {
        var source = CreateMessages(100);
        using var window = new ConversationDisplayWindow(source);

        var target = source[20];
        Assert.True(window.EnsureItemIncluded(target, contextAbove: 4));
        Assert.Equal(16, window.StartIndex);
        Assert.Contains(target, window.VisibleItems);
        Assert.Equal("msg-16", ((UserMessageItem)window.VisibleItems[0]).Text);

        Assert.False(window.EnsureItemIncluded(target));
    }

    [Fact]
    public void LiveMutations_KeepWindowSynchronizedAndDisposeUnsubscribes()
    {
        var source = CreateMessages(50);
        var window = new ConversationDisplayWindow(source);

        source.Add(new UserMessageItem { Text = "msg-50" });
        Assert.Equal(31, window.VisibleItems.Count);
        Assert.Equal("msg-50", ((UserMessageItem)window.VisibleItems[^1]).Text);

        source.Insert(0, new UserMessageItem { Text = "prepended" });
        Assert.Equal(21, window.StartIndex);
        Assert.Equal(31, window.VisibleItems.Count);

        source.RemoveAt(0);
        Assert.Equal(20, window.StartIndex);

        source.RemoveAt(source.Count - 1);
        Assert.Equal(30, window.VisibleItems.Count);
        Assert.Equal("msg-49", ((UserMessageItem)window.VisibleItems[^1]).Text);

        window.Dispose();
        source.Add(new UserMessageItem { Text = "after-dispose" });
        Assert.Empty(window.VisibleItems);
    }

    [Fact]
    public void ClearSource_ResetsWindowCleanly()
    {
        var source = CreateMessages(80);
        using var window = new ConversationDisplayWindow(source);

        source.Clear();
        Assert.Equal(0, window.StartIndex);
        Assert.False(window.HasHiddenItems);
        Assert.Empty(window.VisibleItems);
    }

    [Fact]
    public void DeferredLoad_ReplaceAll_KeepsDisplayWindowCappedAtTail()
    {
        var source = new BulkObservableCollection<ConversationItem>();
        using var window = new ConversationDisplayWindow(source);
        var tailRebuiltCount = 0;
        window.TailRebuilt += () => tailRebuiltCount++;

        var items = new List<ConversationItem>(200);
        for (var i = 0; i < 200; i++)
        {
            items.Add(new UserMessageItem { Text = $"deferred-{i}" });
        }

        source.ReplaceAll(items);

        Assert.Equal(170, window.StartIndex);
        Assert.Equal(170, window.HiddenCount);
        Assert.True(window.HasHiddenItems);
        Assert.Equal(ConversationDisplayWindow.DefaultInitialTailCount, window.VisibleItems.Count);
        Assert.Equal("deferred-170", ((UserMessageItem)window.VisibleItems[0]).Text);
        Assert.Equal("deferred-199", ((UserMessageItem)window.VisibleItems[^1]).Text);
        Assert.Equal(1, tailRebuiltCount);
    }

    [Fact]
    public void ToolActivityGroupItem_VisibleEntries_IsNullWhenCollapsedAndPopulatedWhenExpanded()
    {
        var group = new ToolActivityGroupItem();
        group.AddOrUpdateEntry(new ToolCallEntry
        {
            ToolUseId = "t1",
            ToolName = "Read",
            Target = "Program.cs",
            Category = ToolCategory.Read
        });

        Assert.False(group.IsExpanded);
        Assert.Null(group.VisibleEntries);

        group.IsExpanded = true;
        Assert.NotNull(group.VisibleEntries);
        Assert.Single(group.VisibleEntries!);

        group.IsExpanded = false;
        Assert.Null(group.VisibleEntries);
    }
}
