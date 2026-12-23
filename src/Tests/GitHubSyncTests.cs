public class GitHubSyncTests
{
    FakeGitHub gitHub = new();

    [Fact]
    public async Task NestedFiles()
    {
        gitHub.AddRepository(
            "source",
            "main",
            new()
            {
                ["readme.md"] = "root readme",
                ["src/readme.md"] = "nested readme",
                [".github/workflows/build.yml"] = "build"
            });
        gitHub.AddRepository("target", "main", new()
        {
            ["keep.txt"] = "keep"
        });

        await AssertSync(
            BuildRepoSync(),
            new()
            {
                ["keep.txt"] = "keep",
                ["readme.md"] = "root readme",
                ["src/readme.md"] = "nested readme",
                [".github/workflows/build.yml"] = "build"
            });
    }

    [Fact]
    public async Task ExistingFiles()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "new",
            ["src/nested/b.txt"] = "new"
        });
        gitHub.AddRepository(
            "target",
            "main",
            new()
            {
                ["a.txt"] = "old",
                ["src/keep.txt"] = "keep",
                ["src/nested/b.txt"] = "old",
                ["src/nested/keep.txt"] = "keep"
            });

        await AssertSync(
            BuildRepoSync(),
            new()
            {
                ["a.txt"] = "new",
                ["src/keep.txt"] = "keep",
                ["src/nested/b.txt"] = "new",
                ["src/nested/keep.txt"] = "keep"
            });
    }

    [Fact]
    public async Task TreesTooLargeToRetrieveAtOnce()
    {
        gitHub.TruncateRecursiveTrees = true;
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "new",
            ["src/nested/b.txt"] = "new"
        });
        gitHub.AddRepository("target", "main", new()
        {
            ["src/nested/b.txt"] = "old",
            ["src/nested/keep.txt"] = "keep"
        });

        await AssertSync(
            BuildRepoSync(),
            new()
            {
                ["a.txt"] = "new",
                ["src/nested/b.txt"] = "new",
                ["src/nested/keep.txt"] = "keep"
            });
    }

    [Fact]
    public async Task Submodules()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "new"
        }, submodule: "sourceModule");
        gitHub.AddRepository("target", "main", new()
        {
            ["keep.txt"] = "keep"
        }, submodule: "targetModule");

        await AssertSync(
            BuildRepoSync(),
            new()
            {
                ["a.txt"] = "new",
                ["keep.txt"] = "keep",
                ["targetModule"] = $"commit {new string('a', 40)}"
            });
    }

    [Fact]
    public async Task IncludeNestedBlob()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "a",
            ["folder/b.txt"] = "b"
        });
        gitHub.AddRepository("target", "main", new()
        {
            ["keep.txt"] = "keep"
        });
        var repoSync = BuildRepoSync(SyncMode.ExcludeAllByDefault);
        repoSync.AddBlob("folder/b.txt");

        await AssertSync(repoSync, new()
        {
            ["keep.txt"] = "keep",
            ["folder/b.txt"] = "b"
        });
    }

    [Theory]
    [InlineData("folder", null, "folder/")]
    [InlineData("folder/", null, "folder/")]
    [InlineData("folder", "other/place", "other/place/")]
    [InlineData("folder", "", "")]
    public async Task IncludeTree(string path, string? target, string expectedPrefix)
    {
        gitHub.AddRepository(
            "source",
            "main",
            new()
            {
                ["a.txt"] = "a",
                ["folder/b.txt"] = "b",
                ["folder/nested/c.txt"] = "c",
                ["folder2/d.txt"] = "d"
            });
        gitHub.AddRepository("target", "main", new()
        {
            ["keep.txt"] = "keep"
        });
        var repoSync = BuildRepoSync(SyncMode.ExcludeAllByDefault);
        repoSync.AddSourceItem(TreeEntryTargetType.Tree, path, target);

        await AssertSync(
            repoSync,
            new()
            {
                ["keep.txt"] = "keep",
                [$"{expectedPrefix}b.txt"] = "b",
                [$"{expectedPrefix}nested/c.txt"] = "c"
            });
    }

    [Fact]
    public async Task IncludeTreeAndBlobInThatTree()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["folder/b.txt"] = "b"
        });
        gitHub.AddRepository("target", "main", new()
        {
            ["keep.txt"] = "keep"
        });
        var repoSync = BuildRepoSync(SyncMode.ExcludeAllByDefault);
        repoSync.AddSourceItem(TreeEntryTargetType.Tree, "folder");
        repoSync.AddBlob("folder/b.txt");
        repoSync.AddBlob("folder/b.txt", "copy.txt");

        await AssertSync(repoSync, new()
        {
            ["keep.txt"] = "keep",
            ["folder/b.txt"] = "b",
            ["copy.txt"] = "b"
        });
    }

    [Fact]
    public async Task ExcludedBlobIsNotChangedInTarget()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "new",
            ["b.txt"] = "new"
        });
        gitHub.AddRepository("target", "main", new()
        {
            ["a.txt"] = "old",
            ["b.txt"] = "old"
        });
        var repoSync = BuildRepoSync();
        repoSync.RemoveBlob("a.txt");

        await AssertSync(repoSync, new()
        {
            ["a.txt"] = "old",
            ["b.txt"] = "new"
        });
    }

    [Fact]
    public async Task ResultHasCreatedBranch()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "new"
        });
        gitHub.AddRepository("target", "main", new()
        {
            ["keep.txt"] = "keep"
        });

        var results = await BuildRepoSync().Sync(branchName: "the-branch");

        Assert.Equal("the-branch", Assert.Single(results).BranchName);
    }

    [Fact]
    public async Task DescriptionOnlyHasSourcesWithChanges()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "new"
        });
        gitHub.AddRepository("unused", "main", new()
        {
            ["b.txt"] = "new"
        });
        gitHub.AddRepository("target", "main", new()
        {
            ["keep.txt"] = "keep"
        });
        var repoSync = BuildRepoSync(SyncMode.ExcludeAllByDefault);
        repoSync.AddSourceRepository("Owner", "unused", "main");
        repoSync.AddBlob("a.txt");

        await repoSync.Sync();

        var body = Assert.Single(gitHub.PullRequestBodies);
        Assert.Contains("* Owner/source", body);
        Assert.DoesNotContain("unused", body);
    }

    [Fact]
    public async Task SourceIsRetrievedOnceForAllTargets()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "a",
            ["folder/b.txt"] = "b"
        });
        gitHub.AddRepository("target", "main", new()
        {
            ["keep.txt"] = "keep"
        });
        gitHub.AddRepository("target2", "main", new()
        {
            ["keep.txt"] = "keep"
        });
        var repoSync = BuildRepoSync();
        repoSync.AddTargetRepository("Owner", "target2", "main");

        var results = await repoSync.Sync();

        Assert.Equal(2, results.Count);
        Assert.Equal(1, gitHub.CountRequests("GET /repos/Owner/source/git/trees/"));
        Assert.Equal(2, gitHub.CountRequests("GET /repos/Owner/source/git/blobs/"));
        Assert.Equal(1, gitHub.CountRequests("GET /repos/Owner/target/git/trees/"));
        Assert.Equal(1, gitHub.CountRequests("GET /repos/Owner/target2/git/trees/"));
    }

    [Fact]
    public async Task MergedChangesAreSeenByTheNextTarget()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "new"
        });
        gitHub.AddRepository("target", "main", new()
        {
            ["a.txt"] = "old"
        });
        var repoSync = BuildRepoSync();
        repoSync.AddTargetRepository("Owner", "target", "main");

        var results = await repoSync.Sync(SyncOutput.MergePullRequest);

        // The second target is the same branch, so there is nothing left to sync
        Assert.Single(results);
        Assert.Equal("new", gitHub.FilesInBranch("target", "main")["a.txt"]);
    }

    RepoSync BuildRepoSync(SyncMode syncMode = SyncMode.IncludeAllByDefault)
    {
        var repoSync = new RepoSync(
            log: _ =>
            {
            },
            syncMode: syncMode,
            defaultCredentials: gitHub);
        repoSync.AddSourceRepository("Owner", "source", "main");
        repoSync.AddTargetRepository("Owner", "target", "main");
        return repoSync;
    }

    async Task AssertSync(RepoSync repoSync, Dictionary<string, string> expected)
    {
        var results = await repoSync.Sync();

        var files = gitHub.FilesInCommit(Assert.Single(results).CommitSha);
        Assert.Equal(
            expected.OrderBy(_ => _.Key, StringComparer.Ordinal),
            files.OrderBy(_ => _.Key, StringComparer.Ordinal));
    }
}
