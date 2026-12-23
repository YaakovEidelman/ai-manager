namespace AiManager.Models;

public sealed record ModelOptionInfo(
    string Value,
    string ResolvedModel,
    string DisplayName,
    string Description,
    bool IsOverflow = false,
    bool SupportsEffort = true,
    List<string>? SupportedEffortLevels = null);
