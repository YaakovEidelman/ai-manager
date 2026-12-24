using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class GitDiffServiceTests
{
    private sealed class FakeGitDiffService : IGitDiffService
    {
        public GitWorkspaceChangesResult Result { get; set; } = new(true, "C:\\repo", "main", []);
        public (IReadOnlyList<DiffLineItem> Lines, string RawDiff) FileDiff { get; set; } = ([], string.Empty);

        public Task<GitWorkspaceChangesResult> LoadChangesAsync(
            string workingDirectory,
            IReadOnlySet<string> chatTouchedPaths,
            CancellationToken ct = default) => Task.FromResult(Result);

        public Task<(IReadOnlyList<DiffLineItem> Lines, string RawDiff)> LoadFileDiffAsync(
            string repoRoot,
            ChangedFileItem file,
            CancellationToken ct = default) => Task.FromResult(FileDiff);
    }

    [Fact]
    public void ParsePorcelainStatus_HandlesModifiedAddedDeletedRenamedAndUntracked()
    {
        var output = string.Join('\n',
        [
            " M src/App.cs",
            "A  src/New.cs",
            " D src/Old.cs",
            "R  src/Before.cs -> src/After.cs",
            "?? notes/todo.txt"
        ]);

        var parsed = GitDiffService.ParsePorcelainStatus(output);
        Assert.Equal(5, parsed.Count);
        Assert.Equal(("src/App.cs", "M", false), parsed[0]);
        Assert.Equal(("src/New.cs", "A", false), parsed[1]);
        Assert.Equal(("src/Old.cs", "D", false), parsed[2]);
        Assert.Equal(("src/After.cs", "R", false), parsed[3]);
        Assert.Equal(("notes/todo.txt", "?", true), parsed[4]);
    }

    [Fact]
    public void ParseNumstat_ParsesAddedAndRemovedCounts()
    {
        var output = "12\t4\tsrc/Main.cs\n-\t-\tassets/logo.png\n";
        var map = GitDiffService.ParseNumstat(output);

        Assert.Equal((12, 4), map["src/Main.cs"]);
        Assert.Equal((0, 0), map["assets/logo.png"]);
    }

    [Fact]
    public void ParseUnifiedDiff_AssignsLineNumbersAndKinds()
    {
        var diff = string.Join('\n',
        [
            "diff --git a/foo.cs b/foo.cs",
            "--- a/foo.cs",
            "+++ b/foo.cs",
            "@@ -10,3 +10,3 @@",
            " line10",
            "-oldLine11",
            "+newLine11",
            " line12"
        ]);

        var lines = GitDiffService.ParseUnifiedDiff(diff);
        Assert.Equal(DiffLineKind.FileHeader, lines[0].Kind);
        Assert.Equal(DiffLineKind.HunkHeader, lines[3].Kind);
        Assert.Equal(DiffLineKind.Context, lines[4].Kind);
        Assert.Equal("10", lines[4].OldLineNumber);
        Assert.Equal("10", lines[4].NewLineNumber);
        Assert.Equal(DiffLineKind.Removed, lines[5].Kind);
        Assert.Equal("11", lines[5].OldLineNumber);
        Assert.Equal(DiffLineKind.Added, lines[6].Kind);
        Assert.Equal("11", lines[6].NewLineNumber);
        Assert.Equal(DiffLineKind.Context, lines[7].Kind);
        Assert.Equal("12", lines[7].OldLineNumber);
        Assert.Equal("12", lines[7].NewLineNumber);
    }

    [Fact]
    public void BuildUntrackedFileDiff_BuildsSyntheticAddedLines()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"ai-mgr-diff-{Guid.NewGuid():N}.txt");
        File.WriteAllText(tempFile, "alpha\nbeta");
        try
        {
            var (lines, raw) = GitDiffService.BuildUntrackedFileDiff("alpha.txt", tempFile);
            Assert.Contains(lines, l => l.Kind == DiffLineKind.Added && l.Text == "+alpha" && l.NewLineNumber == "1");
            Assert.Contains(lines, l => l.Kind == DiffLineKind.Added && l.Text == "+beta" && l.NewLineNumber == "2");
            Assert.Contains("+alpha", raw);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task GitDiffViewModel_FiltersByChatAndLoadsSelectedDiff()
    {
        var copied = string.Empty;
        var fake = new FakeGitDiffService
        {
            Result = new GitWorkspaceChangesResult(
                true,
                "C:\\repo",
                "main",
                [
                    new ChangedFileItem { RelativePath = "src/A.cs", StatusCode = "M", AddedLines = 5, RemovedLines = 2, TouchedInChat = true },
                    new ChangedFileItem { RelativePath = "src/B.cs", StatusCode = "M", AddedLines = 1, RemovedLines = 0, TouchedInChat = false }
                ]),
            FileDiff = ([new DiffLineItem { Kind = DiffLineKind.Added, NewLineNumber = "1", Text = "+hi" }], "+hi")
        };

        var vm = new GitDiffViewModel(fake, s => copied = s);
        var agent = new AgentViewModel(
            new AgentRecord { Name = "Dev", WorkingDirectory = "C:\\repo" },
            _ => { },
            _ => { },
            dispatch: a => a());

        await vm.OpenAsync(agent);
        Assert.True(vm.IsOpen);
        Assert.Equal(2, vm.AllFilesCount);
        Assert.Equal(1, vm.ChatTouchedCount);
        Assert.Equal(2, vm.FilteredFiles.Count);
        Assert.Equal("src/A.cs", vm.SelectedFilePath);

        vm.CopySelectedDiff();
        Assert.Equal("+hi", copied);

        vm.SetFilterMode("chat");
        Assert.Single(vm.FilteredFiles);
        Assert.Equal("src/A.cs", vm.FilteredFiles[0].RelativePath);
    }
}
