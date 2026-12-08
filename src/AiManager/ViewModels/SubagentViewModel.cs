using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;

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
    }

    public AgentViewModel Parent { get; }
    public string ToolUseId { get; set; }
    public string TaskId { get; set; }
    public int SpawnDepth { get; set; }
    public string? TranscriptFilePath { get; set; }
    public bool IsBackground { get; set; }

    public ObservableCollection<ConversationItem> Items { get; } = [];

    [ObservableProperty]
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

    public string StatusSymbol => Status switch
    {
        AgentStatus.NeedsYou => "\u25cf",
        AgentStatus.Working => "\u25d0",
        _ => "\u2713"
    };

    public bool IsNeedsYou => Status == AgentStatus.NeedsYou;
    public bool IsWorking => Status == AgentStatus.Working;
    public bool IsDone => Status == AgentStatus.Done;
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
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
}
