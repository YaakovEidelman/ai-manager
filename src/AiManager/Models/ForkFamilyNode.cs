using AiManager.ViewModels;
using Avalonia;

namespace AiManager.Models;

public sealed class ForkFamilyNode
{
    public ForkFamilyNode(AgentViewModel agent, int depth, bool isCurrent)
    {
        Agent = agent;
        Depth = Math.Max(0, depth);
        IsCurrent = isCurrent;
    }

    public AgentViewModel Agent { get; }
    public int Depth { get; }
    public bool IsCurrent { get; }
    public bool IsRoot => Depth == 0;
    public Thickness IndentMargin => new(Depth * 16, 0, 0, 0);
    public string Glyph => Depth == 0 ? "\u25c9" : "\u21b3";
    public string RoleLabel => Depth == 0 ? "root" : "fork";
    public string StatusSymbol => Agent.StatusSymbol;
    public bool IsNeedsYou => Agent.IsNeedsYou;
    public bool IsWorking => Agent.IsWorking;
    public string Name => Agent.Name;
    public string FolderShortName => Agent.FolderShortName;
    public bool HasSubagents => Agent.Subagents.Count > 0;
    public string SubagentsBadgeText => Agent.Subagents.Count == 1 ? "1 subagent" : $"{Agent.Subagents.Count} subagents";
}
