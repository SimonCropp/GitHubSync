using System.Net;

/// <summary>
/// An in-memory <see cref="IGitProviderGateway"/>. The source repository contains a single file, and all target repositories are empty.
/// </summary>
public class FakeGateway(string sourceRepository) :
    IGitProviderGateway,
    ICredentials
{
    const string sha = "0123456789012345678901234567890123456789";

    public List<string> Commits { get; } = [];
    public List<string> Branches { get; } = [];
    public List<PullRequest> PullRequests { get; } = [];

    public record PullRequest(string Repository, string TargetBranch, string SourceBranch, string Title);

    public IGitProviderGateway CreateGateway(IWebProxy? webProxy, Action<string> log) =>
        this;

    public Task<bool> IsCollaborator(string owner, string name) =>
        Task.FromResult(true);

    public Task<bool> HasOpenPullRequests(string owner, string name, string prTitle) =>
        Task.FromResult(PullRequests.Any(_ => _.Repository == name && _.Title == prTitle));

    public Task<ICommit> RootCommitFrom(Parts source) =>
        Task.FromResult<ICommit>(new Commit(sha, new Tree(sha)));

    public Task<Tuple<Parts, ITreeResponse>?> TreeFrom(Parts source, bool throwsIfNotFound)
    {
        if (source.Repository != sourceRepository)
        {
            return Task.FromResult<Tuple<Parts, ITreeResponse>?>(null);
        }

        return Task.FromResult<Tuple<Parts, ITreeResponse>?>(new(source, new TreeResponse("", [NewBlob("file.txt")])));
    }

    public Task<Tuple<Parts, ITreeItem>?> BlobFrom(Parts source, bool throwsIfNotFound)
    {
        if (source.Repository != sourceRepository)
        {
            return Task.FromResult<Tuple<Parts, ITreeItem>?>(null);
        }

        var item = NewBlob(source.Path!);
        var parts = new Parts(source.Owner, source.Repository, source.Type, source.Branch, source.Path, item.Sha, item.Mode);
        return Task.FromResult<Tuple<Parts, ITreeItem>?>(new(parts, item));
    }

    public bool IsKnownBy<T>(string sha, string owner, string repository) =>
        true;

    public Task<string> CreateCommit(string treeSha, string owner, string repo, string parentCommitSha, string branch, string commitMessage)
    {
        Commits.Add(commitMessage);
        return Task.FromResult(sha);
    }

    public Task<string> CreateTree(INewTree newTree, string owner, string repo) =>
        Task.FromResult(sha);

    public Task<string> CreateBranch(string owner, string repository, string branchName, string commitSha)
    {
        Branches.Add(branchName);
        return Task.FromResult(branchName);
    }

    public Task<int> CreatePullRequest(string owner, string repository, string branch, string targetBranch, string title, bool merge, string? description)
    {
        PullRequests.Add(new(repository, targetBranch, branch, title));
        return Task.FromResult(PullRequests.Count);
    }

    public Task<IReadOnlyList<ILabel>> ApplyLabels(string owner, string repository, int issueNumber, string[] labels) =>
        Task.FromResult<IReadOnlyList<ILabel>>([]);

    public INewTree CreateNewTree(string? path) =>
        new NewTree(new NewTreeItems());

    public LibGit2Sharp.Credentials CreateLibGit2SharpCredentials() =>
        throw new NotSupportedException();

    public Task<IUser> GetCurrentUser() =>
        throw new NotSupportedException();

    public Task<IRepository> Fork(string owner, string name) =>
        throw new NotSupportedException();

    public Task DownloadBlob(Parts source, Stream targetStream) =>
        throw new NotSupportedException();

    public Task CreateBlob(string owner, string repository, string sha) =>
        throw new NotSupportedException();

    public Task FetchBlob(string owner, string repository, string sha) =>
        throw new NotSupportedException();

    public void Dispose()
    {
    }

    static TreeItem NewBlob(string path) =>
        new("100644", path, path, sha, TreeType.Blob);

    record Commit(string Sha, ITree Tree) :
        ICommit;

    record Tree(string Sha) :
        ITree;

    record TreeResponse(string Path, IReadOnlyList<ITreeItem> Tree) :
        ITreeResponse;

    record TreeItem(string Mode, string Path, string Name, string Sha, TreeType Type) :
        INewTreeItem;

    record NewTree(INewTreeItemCollection Tree) :
        INewTree;

    class NewTreeItems :
        List<INewTreeItem>,
        INewTreeItemCollection
    {
        public void Add(string mode, string name, string sha, TreeType type) =>
            Add(new TreeItem(mode, name, name, sha, type));
    }
}
