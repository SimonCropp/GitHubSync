#if DEBUG

public class DiffTests(ITestOutputHelper output) :
    IDisposable
{
    GatewayCache gateways = new(output.WriteLine);

    Syncer BuildSyncer() =>
        new(gateways.Get(CredentialsHelper.GitHubCredentials), CredentialsHelper.GitHubCredentials, output.WriteLine);

    [Fact]
    public async Task NothingToUpdateWhenSourceBlobAndDestinationBlobHaveTheSameSha()
    {
        var blob = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "blessed-source", "file.txt");

        var map = new Mapper()
            .Add(blob, blob);

        var syncer = BuildSyncer();
        var diff = await syncer.Diff(map);
        await Verify(diff.ToBeAddedOrUpdatedEntries);
    }

    [Fact]
    public async Task CanDetectBlobUpdation()
    {
        var sourceBlob = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "blessed-source", "file.txt");
        var destinationBlob = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "consumer-one", "file.txt");

        var map = new Mapper()
            .Add(sourceBlob, destinationBlob);

        var som = BuildSyncer();
        var diff = await som.Diff(map);
        await Verify(diff.ToBeAddedOrUpdatedEntries);
    }

    [Fact]
    public async Task CanDetectBlobCreation()
    {
        var sourceBlob = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "blessed-source", "new-file.txt");
        var destinationBlob = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "consumer-one", "new-file.txt");

        var map = new Mapper()
            .Add(sourceBlob, destinationBlob);

        var som = BuildSyncer();
        var diff = await som.Diff(map);
        await Verify(diff.ToBeAddedOrUpdatedEntries);
    }

    [Fact]
    public async Task ThrowsWhenSourceBlobDoesNotExist()
    {
        var sourceBlob = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "blessed-source", "IDoNotExist.txt");
        var destinationBlob = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "consumer-one", "file.txt");

        var map = new Mapper()
            .Add(sourceBlob, destinationBlob);

        var syncer = BuildSyncer();
        await Assert.ThrowsAsync<Exception>(async () => await syncer.Diff(map));
    }

    [Fact]
    public async Task NothingToUpdateWhenSourceTreeAndDestinationTreeHaveTheSameSha()
    {
        var tree = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Tree, "blessed-source", "folder");

        var map = new Mapper()
            .Add(tree, tree);

        var syncer = BuildSyncer();
        var diff = await syncer.Diff(map);
        Assert.Empty(diff.ToBeAddedOrUpdatedEntries);
        Assert.Empty(diff.ToBeRemovedEntries);
    }

    [Fact]
    public async Task CanDetectTreeUpdation()
    {
        var sourceTree = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Tree, "blessed-source", "folder");
        var destinationTree = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Tree, "consumer-one", "folder");

        var map = new Mapper()
            .Add(sourceTree, destinationTree);

        var syncer = BuildSyncer();
        var diff = await syncer.Diff(map);
        await Verify(diff.ToBeAddedOrUpdatedEntries);
    }

    [Fact]
    public async Task CanDetectTreeCreation()
    {
        var sourceTree = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Tree, "blessed-source", "folder/sub2");
        var destinationTree = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Tree, "consumer-one", "folder/sub2");

        var map = new Mapper()
            .Add(sourceTree, destinationTree);

        var syncer = BuildSyncer();
        var diff = await syncer.Diff(map);
        await Verify(diff.ToBeAddedOrUpdatedEntries);
    }

    [Fact]
    public async Task ThrowsWhenSourceTreeDoesNotExist()
    {
        var sourceTree = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Tree, "blessed-source", "IDoNotExist/folder/sub2");
        var destinationTree = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Tree, "consumer-one", "folder/sub2");

        var map = new Mapper()
            .Add(sourceTree, destinationTree);

        var syncer = BuildSyncer();
        await Assert.ThrowsAsync<Exception>(async () => await syncer.Diff(map));
    }

    [Fact]
    public async Task CanDetectBlobCreationWhenTargetTreeFolderDoesNotExist()
    {
        var sourceBlob = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "blessed-source", "new-file.txt");
        var destinationBlob = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "consumer-one", "IDoNotExist/MeNeither/new-file.txt");

        var map = new Mapper()
            .Add(sourceBlob, destinationBlob);

        var syncer = BuildSyncer();
        var diff = await syncer.Diff(map);
        await Verify(diff.ToBeAddedOrUpdatedEntries);
    }

    [Fact]
    public async Task OnRemoval_DoesNotThrowWhenBlobDoesNotExistInTargets()
    {
        var destinationBlob1 = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "consumer-one", "new-new-file.txt");
        var destinationBlob2 = new Parts(Client.RepositoryOwner, "GitHubSync.TestRepository", TreeEntryTargetType.Blob, "consumer-one", "IDoNotExist/MeNeither/new-file.txt");

        var map = new Mapper()
            .Remove(destinationBlob1)
            .Remove(destinationBlob2);

        var syncer = BuildSyncer();
        var diff = await syncer.Diff(map);
        await Verify(diff.ToBeRemovedEntries);
    }

    public void Dispose() =>
        gateways.Dispose();
}
#endif
