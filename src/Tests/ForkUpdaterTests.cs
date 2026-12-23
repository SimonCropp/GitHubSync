using LibGit2Sharp;
using GitRepository = LibGit2Sharp.Repository;

public sealed class ForkUpdaterTests :
    IDisposable
{
    string directory = Path.Combine(Path.GetTempPath(), $"ForkUpdaterTests-{Guid.NewGuid()}");
    FakeGitHub gitHub = new();
    IGitProviderGateway gateway;

    public ForkUpdaterTests() =>
        gateway = gitHub.CreateGateway(
            null,
            _ =>
            {
            });

    [Fact]
    public async Task PushesUpdatesOnTopOfUpstream()
    {
        gitHub.AddRepository("source", "main", new()
        {
            ["new.txt"] = "line1\r\nline2\r\n",
            ["script.sh"] = "run"
        });
        var upstream = CreateUpstream();
        var fork = GitRepository.Clone(upstream, Path.Combine(directory, "fork"), new()
        {
            IsBare = true
        });
        // The fork is now behind upstream
        var upstreamCommit = Commit(upstream, "later.txt", "later");
        List<Tuple<Parts, IParts>> updates =
        [
            new(Target("new/folder/new.txt"), Source("new.txt", "100644")),
            new(Target("script.sh"), Source("script.sh", "100755")),
            new(Target("remove.txt"), Parts.Empty)
        ];

        // Twice, since a previous run must not get in the way
        await Push(upstream, fork, "first", updates);
        var sha = await Push(upstream, fork, "second", updates);

        using var repository = new GitRepository(fork);
        var commit = repository.Branches["second"].Tip;
        Assert.Equal(sha, commit.Sha);
        Assert.Equal("The message", commit.MessageShort);
        Assert.Equal("the-login", commit.Author.Name);
        Assert.Equal(upstreamCommit, Assert.Single(commit.Parents).Sha);
        Assert.Equal("line1\r\nline2\r\n", commit["new/folder/new.txt"].Target.Peel<Blob>().GetContentText());
        Assert.Equal(Mode.NonExecutableFile, commit["new/folder/new.txt"].Mode);
        Assert.Equal(Mode.ExecutableFile, commit["script.sh"].Mode);
        Assert.Null(commit["remove.txt"]);
        Assert.NotNull(commit["keep.txt"]);
        Assert.NotNull(commit["later.txt"]);
        Assert.NotNull(repository.Branches["first"]);
    }

    Task<string> Push(string upstream, string fork, string branchName, List<Tuple<Parts, IParts>> updates) =>
        ForkUpdater.Push(gateway, gitHub, upstream, fork, "develop", branchName, "The message", updates);

    // Has no master branch
    string CreateUpstream()
    {
        var path = GitRepository.Init(Path.Combine(directory, "upstream"));
        using (var repository = new GitRepository(path))
        {
            repository.Refs.UpdateTarget("HEAD", "refs/heads/develop");
        }

        Commit(path, "keep.txt", "keep");
        Commit(path, "remove.txt", "remove");
        return path;
    }

    static string Commit(string path, string file, string content)
    {
        using var repository = new GitRepository(path);
        File.WriteAllText(Path.Combine(repository.Info.WorkingDirectory, file), content);
        Commands.Stage(repository, file);
        var signature = new Signature("name", "name@example.com", DateTimeOffset.Now);
        return repository.Commit($"Add {file}", signature, signature, new()).Sha;
    }

    static Parts Source(string path, string mode) =>
        new("Owner", "source", TreeEntryTargetType.Blob, "main", path, null, mode);

    static Parts Target(string path) =>
        new("Owner", "target", TreeEntryTargetType.Blob, "develop", path);

    public void Dispose()
    {
        gateway.Dispose();
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(directory, true);
    }
}
