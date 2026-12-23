using System.Net;
using System.Text;
using Octokit;

public sealed class GitHubGatewayTests :
    IDisposable
{
    FakeGitHub gitHub = new();
    IGitProviderGateway gateway;

    public GitHubGatewayTests() =>
        gateway = gitHub.CreateGateway(
            null,
            _ =>
            {
            });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CollaboratorRequiresPushAccess(bool canPush)
    {
        gitHub.CanPush = canPush;

        Assert.Equal(canPush, await gateway.IsCollaborator("Owner", "target"));
    }

    [Fact]
    public async Task ForkOwnerIsLogin()
    {
        var fork = await gateway.Fork("Owner", "target");

        Assert.Equal("the-login", fork.Owner.Login);
        Assert.Empty(gitHub.Delays);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task WaitsUntilForkIsCreated(HttpStatusCode status)
    {
        gitHub.UnprocessedForkStatus = status;
        gitHub.RequestsUntilProcessed = 6;

        await gateway.Fork("Owner", "target");

        Assert.Equal([1, 2, 4, 8, 10, 10], gitHub.Delays.Select(_ => _.TotalSeconds));
    }

    [Fact]
    public async Task ForkThatIsNeverCreatedThrows()
    {
        gitHub.RequestsUntilProcessed = int.MaxValue;

        var exception = await Assert.ThrowsAsync<Exception>(() => gateway.Fork("Owner", "target"));

        Assert.Equal("The fork 'the-login/target' was not ready after 5 minutes.", exception.Message);
        Assert.InRange(gitHub.Delays.Sum(_ => _.TotalSeconds), 300, 310);
    }

    [Fact]
    public async Task OtherForkErrorsAreNotRetried()
    {
        gitHub.UnprocessedForkStatus = HttpStatusCode.Forbidden;
        gitHub.RequestsUntilProcessed = 1;

        await Assert.ThrowsAsync<ForbiddenException>(() => gateway.Fork("Owner", "target"));
        Assert.Empty(gitHub.Delays);
    }

    [Fact]
    public async Task UserWithoutDisplayNameUsesLogin()
    {
        var user = await gateway.GetCurrentUser();

        Assert.Equal("the-login", user.Name);
    }

    [Fact]
    public async Task DownloadBlob()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["folder/a b#c.txt"] = "content"
        });
        using var stream = new MemoryStream();

        await gateway.DownloadBlob(new("Owner", "source", TreeEntryTargetType.Blob, "main", "folder/a b#c.txt"), stream);

        Assert.Equal("content", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public async Task DownloadMissingBlobThrows()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["a.txt"] = "content"
        });
        using var stream = new MemoryStream();

        await Assert.ThrowsAsync<Exception>(() => gateway.DownloadBlob(new("Owner", "source", TreeEntryTargetType.Blob, "main", "missing.txt"), stream));
        Assert.Equal(0, stream.Length);
    }

    public void Dispose() =>
        gateway.Dispose();
}
