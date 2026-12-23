using System.Text;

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
