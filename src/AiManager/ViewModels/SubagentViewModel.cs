using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AiManager.Models;
using AiManager.Services;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class SubagentViewModel : ObservableObject
{
    private readonly ConversationBuilder _builder = new(acceptSubagentEvents: true);
    private bool _transcriptLoaded;

    public SubagentViewModel(
        AgentViewModel parent,
        string toolUseId,
        string taskId,
        string name,
        string subagentType,
        int spawnDepth,
        string? transcriptFilePath = null)
    {
        Parent = parent;
        ToolUseId = toolUseId;
        TaskId = taskId;
        _name = string.IsNullOrWhiteSpace(name) ? subagentType : name;
        _subagentType = string.IsNullOrWhiteSpace(subagentType) ? "Agent" : subagentType;
        SpawnDepth = Math.Max(1, spawnDepth);
        TranscriptFilePath = transcriptFilePath;
        Items.CollectionChanged += OnItemsCollectionChanged;
    }

    public AgentViewModel Parent { get; }
    public string ToolUseId { get; set; }
    public string TaskId { get; set; }
    public int SpawnDepth { get; set; }
    public string? TranscriptFilePath { get; set; }
    public bool IsBackground { get; set; }

    public ObservableCollection<ConversationItem> Items { get; } = [];
    public ObservableCollection<UserMessageDotViewModel> UserMessageDots { get; } = [];
    public bool HasUserMessageDots => UserMessageDots.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderName))]
    [NotifyPropertyChangedFor(nameof(HeaderNameTooltip))]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    private string _subagentType;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusSymbol))]
    [NotifyPropertyChangedFor(nameof(IsNeedsYou))]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyPropertyChangedFor(nameof(IsDone))]
    private AgentStatus _status = AgentStatus.Working;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    private string? _summary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusSymbol))]
    private bool _hasPendingQuestion;

    public string StatusSymbol => Status switch
    {
        AgentStatus.NeedsYou => HasPendingQuestion ? "?" : "\u25cf",
        AgentStatus.Working => "\u25d0",
        _ => "\u2713"
    };

    public bool IsNeedsYou => Status == AgentStatus.NeedsYou;
    public bool IsWorking => Status == AgentStatus.Working;
    public bool IsDone => Status == AgentStatus.Done;
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
    public string HeaderName => AgentViewModel.FormatHeaderName(Name);
    public string? HeaderNameTooltip => AgentViewModel.IsHeaderNameTruncated(Name) ? Name : null;
    public string HeaderSubtitle => $"{SubagentType} \u00b7 child of {Parent.Name}";
    public Thickness IndentMargin => new(SpawnDepth > 1 ? 10 : 0, 0, 0, 0);

    public event Action<SubagentViewModel>? ConversationUpdated;

    public void ApplyEvent(ClaudeEvent ev)
    {
        _transcriptLoaded = true;
        _builder.Apply(Items, ev);
        ConversationUpdated?.Invoke(this);
    }

    public void EnsureTranscriptLoaded()
    {
        if (_transcriptLoaded || Items.Count > 0)
        {
            _transcriptLoaded = true;
            return;
        }

        if (string.IsNullOrWhiteSpace(TranscriptFilePath) || !File.Exists(TranscriptFilePath))
        {
            return;
        }

        _transcriptLoaded = true;
        TranscriptLoader.LoadFromFile(TranscriptFilePath, Items, _builder);
        ConversationUpdated?.Invoke(this);
    }

    [RelayCommand]
    private Task StopAsync()
    {
        if (string.IsNullOrWhiteSpace(TaskId))
        {
            return Task.CompletedTask;
        }

        return Parent.StopTaskAsync(TaskId);
    }

    public void SetActiveUserMessageIndex(int index)
    {
        foreach (var dot in UserMessageDots)
        {
            dot.IsActive = dot.Index == index;
        }
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UserMessageDots.Clear();
        var idx = 1;
        foreach (var item in Items)
        {
            if (item is UserMessageItem userMsg && !userMsg.IsSystemNotice)
            {
                UserMessageDots.Add(new UserMessageDotViewModel(idx++, userMsg));
            }
        }

        if (UserMessageDots.Count > 0)
        {
            UserMessageDots[^1].IsActive = true;
        }

        OnPropertyChanged(nameof(HasUserMessageDots));
    }
}
