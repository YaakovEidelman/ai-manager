using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class PermissionsDashboardViewModel : ObservableObject
{
    private readonly string? _userProfileOverride;
    private readonly Func<AgentViewModel?> _getFallbackAgent;
    private readonly Func<AgentViewModel, Task>? _restartAgentAsync;
    private AgentViewModel? _targetAgent;

    public PermissionsDashboardViewModel(
        string? userProfileOverride = null,
        Func<AgentViewModel?>? getFallbackAgent = null,
        Func<AgentViewModel, Task>? restartAgentAsync = null)
    {
        _userProfileOverride = userProfileOverride;
        _getFallbackAgent = getFallbackAgent ?? (() => null);
        _restartAgentAsync = restartAgentAsync;
    }

    public ObservableCollection<PermissionConflictItem> Conflicts { get; } = [];
    public ObservableCollection<BlockedPermissionItemViewModel> BlockedItems { get; } = [];
    public ObservableCollection<PermissionRuleEntry> ActiveRules { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _title = "permissions";

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScopeProjectLocal))]
    [NotifyPropertyChangedFor(nameof(IsScopeProjectShared))]
    [NotifyPropertyChangedFor(nameof(IsScopeGlobal))]
    [NotifyPropertyChangedFor(nameof(TargetFilePath))]
    private PermissionScopeTarget _targetScope = PermissionScopeTarget.ProjectLocal;

    [ObservableProperty]
    private string _customRuleText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _needsRestartHint;

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool IsScopeProjectLocal => TargetScope == PermissionScopeTarget.ProjectLocal;
    public bool IsScopeProjectShared => TargetScope == PermissionScopeTarget.ProjectShared;
    public bool IsScopeGlobal => TargetScope == PermissionScopeTarget.Global;
    public bool HasConflicts => Conflicts.Count > 0;
    public bool HasBlockedItems => BlockedItems.Count > 0;
    public bool HasActiveRules => ActiveRules.Count > 0;
    public bool CanUseProjectScope => !string.IsNullOrWhiteSpace((_targetAgent ?? _getFallbackAgent())?.WorkingDirectory);
    public string TargetFilePath => ClaudePermissionsService.GetSettingsFilePath(
        TargetScope,
        (_targetAgent ?? _getFallbackAgent())?.WorkingDirectory,
        _userProfileOverride);

    public void Open(AgentViewModel? target)
    {
        AttachAgent(target);
        TargetScope = CanUseProjectScope
            ? PermissionScopeTarget.ProjectLocal
            : PermissionScopeTarget.Global;
        CustomRuleText = string.Empty;
        StatusMessage = string.Empty;
        NeedsRestartHint = false;
        Title = target is not null
            ? $"permissions · {target.HeaderName}"
            : "permissions · global";
        Refresh();
        IsOpen = true;
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        DetachAgent();
    }

    [RelayCommand]
    public void Refresh()
    {
        var target = _targetAgent ?? _getFallbackAgent();
        var projectDir = target?.WorkingDirectory;
        var rules = ClaudePermissionsService.LoadAllRules(projectDir, _userProfileOverride);
        var conflicts = ClaudePermissionsService.DetectConflicts(rules);

        Conflicts.Clear();
        foreach (var conflict in conflicts)
        {
            Conflicts.Add(conflict);
        }

        ActiveRules.Clear();
        foreach (var rule in rules
            .OrderByDescending(r => r.HasConflict)
            .ThenBy(r => r.Kind == PermissionRuleKind.Deny ? 0 : r.Kind == PermissionRuleKind.Ask ? 1 : 2)
            .ThenBy(r => r.Scope)
            .ThenBy(r => r.Rule, StringComparer.OrdinalIgnoreCase))
        {
            ActiveRules.Add(rule);
        }

        BlockedItems.Clear();
        if (target is not null)
        {
            foreach (var blocked in target.BlockedPermissions.OrderByDescending(b => b.Timestamp))
            {
                var deny = rules.FirstOrDefault(r =>
                    r.Kind == PermissionRuleKind.Deny &&
                    ClaudePermissionsService.RuleCovers(r.Rule, blocked.ExactRule));
                var allow = rules.FirstOrDefault(r =>
                    r.Kind == PermissionRuleKind.Allow &&
                    ClaudePermissionsService.RuleCovers(r.Rule, blocked.ExactRule));

                BlockedItems.Add(new BlockedPermissionItemViewModel
                {
                    Record = blocked,
                    ConflictingDenyRule = deny,
                    IsAlreadyAllowed = allow is not null && deny is null
                });
            }
        }

        Summary = $"{ActiveRules.Count} rules · {Conflicts.Count} conflicts · {BlockedItems.Count} blocked";
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(HasBlockedItems));
        OnPropertyChanged(nameof(HasActiveRules));
        OnPropertyChanged(nameof(CanUseProjectScope));
        OnPropertyChanged(nameof(TargetFilePath));
    }

    [RelayCommand]
    public void SetTargetScope(string scope)
    {
        TargetScope = scope?.Trim().ToLowerInvariant() switch
        {
            "project_shared" => CanUseProjectScope ? PermissionScopeTarget.ProjectShared : PermissionScopeTarget.Global,
            "global" => PermissionScopeTarget.Global,
            _ => CanUseProjectScope ? PermissionScopeTarget.ProjectLocal : PermissionScopeTarget.Global
        };
    }

    public void AddRuleToSelectedScope(string rule, PermissionRuleKind kind)
    {
        var clean = rule?.Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            return;
        }

        var path = TargetFilePath;
        var added = ClaudePermissionsService.AddRule(path, kind, clean);
        var kindText = kind == PermissionRuleKind.Allow ? "allow" : kind == PermissionRuleKind.Ask ? "ask" : "deny";
        StatusMessage = added
            ? $"added {kindText} rule: {clean}"
            : $"rule already exists: {clean}";

        if (added && (_targetAgent ?? _getFallbackAgent()) is { IsProcessRunning: true })
        {
            NeedsRestartHint = true;
        }

        Refresh();
    }

    [RelayCommand]
    public void AddCustomAllowRule()
    {
        if (string.IsNullOrWhiteSpace(CustomRuleText))
        {
            return;
        }

        var rule = CustomRuleText;
        CustomRuleText = string.Empty;
        AddRuleToSelectedScope(rule, PermissionRuleKind.Allow);
    }

    [RelayCommand]
    public void AddCustomDenyRule()
    {
        if (string.IsNullOrWhiteSpace(CustomRuleText))
        {
            return;
        }

        var rule = CustomRuleText;
        CustomRuleText = string.Empty;
        AddRuleToSelectedScope(rule, PermissionRuleKind.Deny);
    }

    public void RemoveRule(PermissionRuleEntry entry)
    {
        if (ClaudePermissionsService.RemoveRule(entry.FilePath, entry.Kind, entry.Rule))
        {
            StatusMessage = $"removed {entry.KindLabel} rule: {entry.Rule}";
            if ((_targetAgent ?? _getFallbackAgent()) is { IsProcessRunning: true })
            {
                NeedsRestartHint = true;
            }
        }

        Refresh();
    }

    public void ReplaceConflictWithAllow(PermissionConflictItem conflict)
    {
        ClaudePermissionsService.ReplaceDenyWithAllow(conflict.DenyRule, conflict.AllowRule.Rule, TargetFilePath);
        StatusMessage = $"replaced deny rule {conflict.DenyRule.Rule} with allow {conflict.AllowRule.Rule}";
        if ((_targetAgent ?? _getFallbackAgent()) is { IsProcessRunning: true })
        {
            NeedsRestartHint = true;
        }

        Refresh();
    }

    public void ReplaceBlockedDenyWithAllow(BlockedPermissionItemViewModel item, bool useBroad = false)
    {
        var allowRule = useBroad && item.HasBroadRule ? item.BroadRule! : item.ExactRule;
        if (item.ConflictingDenyRule is not null)
        {
            ClaudePermissionsService.ReplaceDenyWithAllow(item.ConflictingDenyRule, allowRule, TargetFilePath);
            StatusMessage = $"replaced deny rule {item.ConflictingDenyRule.Rule} with allow {allowRule}";
        }
        else
        {
            ClaudePermissionsService.AddRule(TargetFilePath, PermissionRuleKind.Allow, allowRule);
            StatusMessage = $"added allow rule: {allowRule}";
        }

        if ((_targetAgent ?? _getFallbackAgent()) is { IsProcessRunning: true })
        {
            NeedsRestartHint = true;
        }

        Refresh();
    }

    [RelayCommand]
    public async Task ApplyToRunningAgentAsync()
    {
        var target = _targetAgent ?? _getFallbackAgent();
        if (target is null || _restartAgentAsync is null)
        {
            return;
        }

        try
        {
            await _restartAgentAsync(target);
            NeedsRestartHint = false;
            StatusMessage = $"restarted {target.Name} with updated permissions";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    private void AttachAgent(AgentViewModel? agent)
    {
        DetachAgent();
        _targetAgent = agent;
        if (_targetAgent is not null)
        {
            _targetAgent.BlockedPermissionsChanged += OnBlockedPermissionsChanged;
        }
    }

    public void DetachAgent()
    {
        if (_targetAgent is not null)
        {
            _targetAgent.BlockedPermissionsChanged -= OnBlockedPermissionsChanged;
            _targetAgent = null;
        }
    }

    public void ClearIfAgent(AgentViewModel agent)
    {
        if (ReferenceEquals(_targetAgent, agent))
        {
            Close();
        }
    }

    private void OnBlockedPermissionsChanged()
    {
        if (IsOpen)
        {
            Refresh();
        }
    }
}
