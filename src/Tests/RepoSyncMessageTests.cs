public class RepoSyncMessageTests
{
    [Fact]
    public async Task Defaults()
    {
        var gateway = new FakeGateway("Source");
        var repoSync = BuildRepoSync(gateway, "main");

        await repoSync.Sync();

        var pullRequest = Assert.Single(gateway.PullRequests);
        Assert.Equal("GitHubSync update - main", pullRequest.Title);
        Assert.Equal("GitHubSync update - main", Assert.Single(gateway.Commits));
        Assert.Matches(@"^GitHubSync-\d{8}-\d{6}$", pullRequest.SourceBranch);
        Assert.Equal(pullRequest.SourceBranch, Assert.Single(gateway.Branches));
    }

    [Fact]
    public async Task Custom()
    {
        var gateway = new FakeGateway("Source");
        var repoSync = BuildRepoSync(gateway, "main");

        await repoSync.Sync(
            pullRequestTitle: "The title",
            branchName: "the-branch",
            commitMessage: "The commit message");

        var pullRequest = Assert.Single(gateway.PullRequests);
        Assert.Equal("The title", pullRequest.Title);
        Assert.Equal("the-branch", pullRequest.SourceBranch);
        Assert.Equal("the-branch", Assert.Single(gateway.Branches));
        Assert.Equal("The commit message", Assert.Single(gateway.Commits));
    }

    [Fact]
    public async Task DefaultsWithMultipleBranchesInSameRepository()
    {
        var gateway = new FakeGateway("Source");
        var repoSync = BuildRepoSync(gateway, "main", "release");

        await repoSync.Sync();

        Assert.Equal(
            ["GitHubSync update - main", "GitHubSync update - release"],
            gateway.PullRequests.Select(_ => _.Title));
    }

    [Fact]
    public async Task ExistingPullRequestWithCustomTitle()
    {
        var gateway = new FakeGateway("Source");
        gateway.PullRequests.Add(new("Target", "main", "existing", "The title"));
        var repoSync = BuildRepoSync(gateway, "main");

        var results = await repoSync.Sync(pullRequestTitle: "The title");

        Assert.Empty(results);
        Assert.Empty(gateway.Commits);
        Assert.Single(gateway.PullRequests);
    }

    static RepoSync BuildRepoSync(FakeGateway gateway, params string[] targetBranches)
    {
        var repoSync = new RepoSync(
            log: _ =>
            {
            },
            defaultCredentials: gateway);
        repoSync.AddSourceRepository("Owner", "Source", "main");
        foreach (var branch in targetBranches)
        {
            repoSync.AddTargetRepository("Owner", "Target", branch);
        }

        return repoSync;
    }
}
