using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class GitDiffViewModel : ObservableObject
{
    private readonly IGitDiffService _service;
    private readonly Action<string>? _copyToClipboard;
    private readonly List<ChangedFileItem> _allFiles = [];
    private HashSet<string> _chatTouchedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string? _repoRoot;
    private int _loadVersion;
    private int _diffVersion;

    public GitDiffViewModel(IGitDiffService? service = null, Action<string>? copyToClipboard = null)
    {
        _service = service ?? new GitDiffService();
        _copyToClipboard = copyToClipboard;
    }

    public ObservableCollection<ChangedFileItem> FilteredFiles { get; } = [];
    public ObservableCollection<DiffLineItem> SelectedFileDiffLines { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isGitRepo = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorMessage))]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBranchName))]
    private string? _branchName;

    [ObservableProperty]
    private string _workingDirectory = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterChat))]
    private string _filterMode = "all";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFile))]
    [NotifyPropertyChangedFor(nameof(SelectedFilePath))]
    [NotifyPropertyChangedFor(nameof(SelectedFileStats))]
    private ChangedFileItem? _selectedFile;

    [ObservableProperty]
    private string _selectedFileRawDiff = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFiles))]
    private int _allFilesCount;

    [ObservableProperty]
    private int _chatTouchedCount;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    public bool IsFilterAll => string.Equals(FilterMode, "all", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterChat => string.Equals(FilterMode, "chat", StringComparison.OrdinalIgnoreCase);
    public bool HasBranchName => !string.IsNullOrWhiteSpace(BranchName);
    public bool HasErrorMessage => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasFiles => AllFilesCount > 0;
    public bool HasFilteredFiles => FilteredFiles.Count > 0;
    public bool HasSelectedFile => SelectedFile is not null;
    public string SelectedFilePath => SelectedFile?.RelativePath ?? string.Empty;
    public string SelectedFileStats => SelectedFile?.StatsText ?? string.Empty;

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    public async Task OpenAsync(AgentViewModel agent)
    {
        WorkingDirectory = agent.WorkingDirectory;
        _chatTouchedPaths = CollectChatTouchedPaths(agent);
        StatusMessage = string.Empty;
        IsOpen = true;
        await RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (string.IsNullOrWhiteSpace(WorkingDirectory))
        {
            return;
        }

        var version = ++_loadVersion;
        var previousPath = SelectedFile?.RelativePath;
        IsLoading = true;
        ErrorMessage = null;
        StatusMessage = string.Empty;

        try
        {
            var result = await _service.LoadChangesAsync(WorkingDirectory, _chatTouchedPaths);
            if (version != _loadVersion)
            {
                return;
            }

            IsGitRepo = result.IsGitRepo;
            _repoRoot = result.RepoRoot;
            BranchName = result.BranchName;
            ErrorMessage = result.ErrorMessage;

            _allFiles.Clear();
            _allFiles.AddRange(result.Files);
            AllFilesCount = _allFiles.Count;
            ChatTouchedCount = _allFiles.Count(f => f.TouchedInChat);

            var totalAdded = _allFiles.Sum(f => f.AddedLines);
            var totalRemoved = _allFiles.Sum(f => f.RemovedLines);
            SummaryText = _allFiles.Count == 0
                ? "clean working tree"
                : $"{_allFiles.Count} {(_allFiles.Count == 1 ? "file" : "files")} · +{totalAdded} \u2212{totalRemoved}";

            ApplyFilter(previousPath);
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
    }

    [RelayCommand]
    public void SetFilterMode(string mode)
    {
        FilterMode = string.Equals(mode, "chat", StringComparison.OrdinalIgnoreCase) ? "chat" : "all";
        ApplyFilter(SelectedFile?.RelativePath);
    }

    public async Task SelectFileAsync(ChangedFileItem? file)
    {
        foreach (var item in _allFiles)
        {
            item.IsSelected = ReferenceEquals(item, file);
        }

        SelectedFile = file;
        SelectedFileDiffLines.Clear();
        SelectedFileRawDiff = string.Empty;

        if (file is null || string.IsNullOrWhiteSpace(_repoRoot))
        {
            return;
        }

        var version = ++_diffVersion;
        var (lines, rawDiff) = await _service.LoadFileDiffAsync(_repoRoot, file);
        if (version != _diffVersion)
        {
            return;
        }

        SelectedFileRawDiff = rawDiff;
        foreach (var line in lines)
        {
            SelectedFileDiffLines.Add(line);
        }
    }

    [RelayCommand]
    public void CopySelectedDiff()
    {
        if (string.IsNullOrWhiteSpace(SelectedFileRawDiff))
        {
            return;
        }

        _copyToClipboard?.Invoke(SelectedFileRawDiff);
        StatusMessage = "diff copied";
    }

    [RelayCommand]
    public void CopySelectedFilePath()
    {
        if (SelectedFile is null)
        {
            return;
        }

        _copyToClipboard?.Invoke(SelectedFile.RelativePath);
        StatusMessage = "path copied";
    }

    private void ApplyFilter(string? preferredPath = null)
    {
        var query = SearchQuery?.Trim() ?? string.Empty;
        FilteredFiles.Clear();
        foreach (var file in _allFiles)
        {
            if (IsFilterChat && !file.TouchedInChat)
            {
                continue;
            }

            if (query.Length > 0 && !file.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredFiles.Add(file);
        }

        OnPropertyChanged(nameof(HasFilteredFiles));

        var target = !string.IsNullOrWhiteSpace(preferredPath)
            ? FilteredFiles.FirstOrDefault(f => string.Equals(f.RelativePath, preferredPath, StringComparison.OrdinalIgnoreCase))
            : null;
        target ??= FilteredFiles.FirstOrDefault();
        _ = SelectFileAsync(target);
    }

    public static HashSet<string> CollectChatTouchedPaths(AgentViewModel agent)
    {
        var paths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var group in agent.Items.OfType<ToolActivityGroupItem>())
        {
            foreach (var entry in group.Entries)
            {
                if (entry.Category == ToolCategory.Edit && !string.IsNullOrWhiteSpace(entry.FilePath))
                {
                    paths.Add(entry.FilePath);
                }
            }
        }

        return paths;
    }
}
