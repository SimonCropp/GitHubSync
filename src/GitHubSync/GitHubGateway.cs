using System.Net;
using Octokit;
using Octokit.Internal;

class GitHubGateway
    : IGitProviderGateway
{
    Action<string> log;
    Dictionary<string, GitHubCommit> commitCachePerOwnerRepositoryBranch = new();
    Dictionary<string, Tuple<Parts, ITreeItem>> blobCachePerPath = new();
    Dictionary<string, Tuple<Parts, ITreeResponse>> treeCachePerPath = new();
    Dictionary<string, HashSet<string>> knownBlobsPerRepository = new();
    Dictionary<string, HashSet<string>> knownTreesPerRepository = new();
    GitHubClient client;
    Func<TimeSpan, Task> delay;
    string blobStoragePath;

    public GitHubGateway(Credentials credentials, IWebProxy? proxy, Action<string> log) :
        this(credentials, () => HttpMessageHandlerFactory.CreateDefault(proxy), log, Task.Delay)
    {
    }

    internal GitHubGateway(Credentials credentials, Func<HttpMessageHandler> buildHandler, Action<string> log, Func<TimeSpan, Task> delay)
    {
        client = ClientFrom(credentials, buildHandler);

        this.log = log;
        this.delay = delay;

        blobStoragePath = Path.Combine(Path.GetTempPath(), $"GitHubSync-{Guid.NewGuid()}");
        Directory.CreateDirectory(blobStoragePath);

        log($"Ctor - Create temp blob storage '{blobStoragePath}'.");
    }

    static GitHubClient ClientFrom(Credentials credentials, Func<HttpMessageHandler> buildHandler)
    {
        var connection = new Connection(
            new("GitHubSync"),
            new HttpClientAdapter(buildHandler));

        return new(connection)
        {
            Credentials = credentials
        };
    }

    public async Task<IUser> GetCurrentUser()
    {
        var currentUser = await client.User.Current();
        return new GitHubUser(currentUser);
    }

    public async Task<bool> IsCollaborator(string owner, string name)
    {
        // Read access is not enough, since the sync pushes to the repository
        var repository = await client.Repository.Get(owner, name);
        return repository.Permissions is {Push: true};
    }

    public async Task<IRepository> Fork(string owner, string name)
    {
        var apiConnection = new ApiConnection(client.Connection);
        var forkClient = new RepositoryForksClient(apiConnection);

        var fork = await forkClient.Create(owner, name, new());

        // GitHub creates a fork in the background, and documents that this can take up to 5 minutes.
        // Until then the fork has no branches, and can not be pushed to
        var timeout = TimeSpan.FromMinutes(5);
        if (!await WaitUntil(() => HasDefaultBranch(fork), timeout, $"fork '{fork.FullName}' to be created"))
        {
            throw new($"The fork '{fork.FullName}' was not ready after {timeout.TotalMinutes} minutes.");
        }

        return new GitHubRepository(fork);
    }

    async Task<bool> HasDefaultBranch(Repository repository)
    {
        try
        {
            await client.Git.Reference.Get(repository.Owner.Login, repository.Name, $"heads/{repository.DefaultBranch}");
            return true;
        }
        catch (ApiException exception)
            when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            // Conflict is returned for a repository that is still empty
            return false;
        }
    }

    async Task<bool> WaitUntil(Func<Task<bool>> condition, TimeSpan timeout, string description)
    {
        var maxInterval = TimeSpan.FromSeconds(10);
        var interval = TimeSpan.FromSeconds(1);
        var waited = TimeSpan.Zero;

        while (!await condition())
        {
            if (waited >= timeout)
            {
                return false;
            }

            log($"Waiting {interval.TotalSeconds} seconds for {description}.");
            await delay(interval);

            waited += interval;
            interval *= 2;
            if (interval > maxInterval)
            {
                interval = maxInterval;
            }
        }

        return true;
    }

    public async Task DownloadBlob(Parts source, Stream targetStream)
    {
        var blob = await BlobFrom(source, true);
        var sha = blob!.Item2.Sha;

        await FetchBlob(source.Owner, source.Repository, sha);

        await using var blobStream = File.OpenRead(Path.Combine(blobStoragePath, sha));
        await blobStream.CopyToAsync(targetStream);
    }

    public async Task<bool> HasOpenPullRequests(string owner, string name, string prTitle)
    {
        var options = new ApiOptions
        {
            PageSize = 100
        };
        var pullRequests = await client.PullRequest.GetAllForRepository(owner, name, options);

        return pullRequests.Any(_ => string.Equals(_.Title, prTitle, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<ICommit> RootCommitFrom(Parts source)
    {
        var orb = $"{source.Owner}/{source.Repository}/{source.Branch}";
        if (commitCachePerOwnerRepositoryBranch.TryGetValue(orb, out var commit))
        {
            return commit;
        }

        log($"API Query - Retrieve reference '{"heads/" + source.Branch}' details from '{source.Owner}/{source.Repository}'.");

        var refBranch = await client.Git.Reference.Get(source.Owner, source.Repository, "heads/" + source.Branch);

        log($"API Query - Retrieve commit '{refBranch.Object.Sha.Substring(0, 7)}' details from '{source.Owner}/{source.Repository}'.");

        commit = new(await client.Git.Commit.Get(source.Owner, source.Repository, refBranch.Object.Sha));

        commitCachePerOwnerRepositoryBranch.Add(orb, commit);
        return commit;
    }

    Tuple<Parts, ITreeItem> AddToPathCache(Parts parts, ITreeItem blobEntry)
    {
        if (blobCachePerPath.TryGetValue(parts.Url, out var blobFrom))
        {
            return blobFrom;
        }

        blobFrom = new(parts, blobEntry);
        blobCachePerPath.Add(parts.Url, blobFrom);
        return blobFrom;
    }

    Tuple<Parts, ITreeResponse> AddToPathCache(Parts parts, ITreeResponse treeEntry)
    {
        if (treeCachePerPath.TryGetValue(parts.Url, out var treeFrom))
        {
            return treeFrom;
        }

        treeFrom = new(parts, treeEntry);
        treeCachePerPath.Add(parts.Url, treeFrom);
        return treeFrom;
    }

    public async Task<Tuple<Parts, ITreeResponse>?> TreeFrom(Parts source, bool throwsIfNotFound)
    {
        Debug.Assert(source.Type == TreeEntryTargetType.Tree);

        if (treeCachePerPath.TryGetValue(source.Url, out var treeResponse))
        {
            return treeResponse;
        }

        string sha;

        if (source.Path == null)
        {
            var commit = await RootCommitFrom(source);

            sha = commit.Tree.Sha;

            log($"API Query - Retrieve all trees of '{sha.Substring(0, 7)}' from '{source.Owner}/{source.Repository}' ({source.Url}).");

            var allTrees = await client.Git.Tree.GetRecursive(source.Owner, source.Repository, sha);
            if (!allTrees.Truncated)
            {
                return AddAllTrees(source, sha, allTrees.Tree);
            }

            log($"'{source.Url}' is too large to retrieve at once. Retrieving each tree when it is needed.");
        }
        else
        {
            var parentTreeResponse = await TreeFrom(source.Parent(), throwsIfNotFound);
            if (parentTreeResponse == null)
            {
                return null;
            }

            var treeItem = parentTreeResponse.Item2.Tree.FirstOrDefault(_ => _.Type == TreeType.Tree && _.Name == source.Name);

            if (treeItem == null)
            {
                if (throwsIfNotFound)
                {
                    throw new($"[{source.Type}: {source.Url}] doesn't exist.");
                }

                return null;
            }

            sha = treeItem.Sha;
        }

        log(string.Format("API Query - Retrieve tree '{0}' ({3}) details from '{1}/{2}'.",
            sha.Substring(0, 7), source.Owner, source.Repository, source.Url));

        var tree = await client.Git.Tree.Get(source.Owner, source.Repository, sha);

        return AddTree(source, source.Path, tree.Sha, tree.Tree.Select(_ => new GitHubTreeItem(_, source.Path)));
    }

    // The items have a path relative to the root, and include the content of all nested trees
    Tuple<Parts, ITreeResponse> AddAllTrees(Parts root, string rootSha, IReadOnlyList<TreeItem> items)
    {
        var itemsPerTree = items
            .Select(_ => new GitHubTreeItem(_, null))
            .ToLookup(_ => _.ParentPath);

        foreach (var tree in items.Where(_ => _.Type.Value == Octokit.TreeType.Tree))
        {
            AddTree(root, tree.Path, tree.Sha, itemsPerTree[tree.Path]);
        }

        return AddTree(root, null, rootSha, itemsPerTree[""]);
    }

    Tuple<Parts, ITreeResponse> AddTree(Parts source, string? path, string sha, IEnumerable<GitHubTreeItem> items)
    {
        var parts = new Parts(source.Owner, source.Repository, TreeEntryTargetType.Tree, source.Branch, path, sha);
        var response = new GitHubTreeResponse(path ?? "", items.ToList());

        var treeFrom = AddToPathCache(parts, response);
        AddToKnown<ITreeResponse>(sha, parts.Owner, parts.Repository);

        foreach (var item in response.Tree)
        {
            switch (item.Type)
            {
                case TreeType.Blob:
                    AddToPathCache(parts.Combine(TreeEntryTargetType.Blob, item.Name, item.Sha, item.Mode), item);
                    AddToKnown<IBlob>(item.Sha, parts.Owner, parts.Repository);
                    break;

                case TreeType.Tree:
                    AddToKnown<ITreeResponse>(item.Sha, parts.Owner, parts.Repository);
                    break;

                case TreeType.Commit:
                    // A submodule. The commit it points to is in another repository
                    break;

                default:
                    throw new NotSupportedException();
            }
        }

        return treeFrom;
    }

    void RemoveFromCache(string owner, string repository, string branch)
    {
        commitCachePerOwnerRepositoryBranch.Remove($"{owner}/{repository}/{branch}");
        RemoveFrom(treeCachePerPath);
        RemoveFrom(blobCachePerPath);

        void RemoveFrom<T>(Dictionary<string, Tuple<Parts, T>> cache)
        {
            foreach (var (url, (parts, _)) in cache.ToList())
            {
                if (parts.Owner == owner &&
                    parts.Repository == repository &&
                    parts.Branch == branch)
                {
                    cache.Remove(url);
                }
            }
        }
    }

    public async Task<Tuple<Parts, ITreeItem>?> BlobFrom(Parts source, bool throwsIfNotFound)
    {
        Debug.Assert(source.Type == TreeEntryTargetType.Blob);

        if (blobCachePerPath.TryGetValue(source.Url, out var blobResponse))
        {
            return blobResponse;
        }

        var parentPart = source.Parent();
        var parentTree = await TreeFrom(parentPart, throwsIfNotFound);

        if (parentTree == null)
        {
            if (throwsIfNotFound)
            {
                throw new($"[{parentPart.Type}: {parentPart.Url}] doesn't exist.");
            }

            return null;
        }

        var sourcePath = source.Path!;

        var blobEntry = parentTree.Item2.Tree.FirstOrDefault(_ => _.Type == TreeType.Blob && _.Name == source.Name);

        if (blobEntry == null)
        {
            if (throwsIfNotFound)
            {
                throw new($"[{source.Type}: {source.Url}] doesn't exist.");
            }

            return null;
        }

        var parts = new Parts(source.Owner, source.Repository, TreeEntryTargetType.Blob, source.Branch, sourcePath, blobEntry.Sha, blobEntry.Mode);

        var blobFrom = AddToPathCache(parts, blobEntry);

        AddToKnown<IBlob>(parts.Sha!, parts.Owner, parts.Repository);

        return blobFrom;
    }

    void AddToKnown<T>(string sha, string owner, string repository)
    {
        var dic = CacheFor<T>();

        var or = owner + "/" + repository;

        if (!dic.TryGetValue(sha, out var l))
        {
            l = [];
            dic.Add(sha, l);
        }

        l.Add(or);
    }

    public bool IsKnownBy<T>(string sha, string owner, string repository)
    {
        var dic = CacheFor<T>();

        if (!dic.TryGetValue(sha, out var l))
        {
            return false;
        }

        var or = owner + "/" + repository;

        return l.Contains(or);
    }

    Dictionary<string, HashSet<string>> CacheFor<T>()
    {
        if (typeof(T) == typeof(IBlob))
        {
            return knownBlobsPerRepository;
        }

        if (typeof(T) == typeof(ITreeResponse))
        {
            return knownTreesPerRepository;
        }

        throw new NotSupportedException();
    }

    public async Task<string> CreateCommit(string treeSha, string owner, string repo, string parentCommitSha, string branch, string commitMessage)
    {
        var newCommit = new NewCommit(commitMessage, treeSha, [parentCommitSha]);

        var createdCommit = await client.Git.Commit.Create(owner, repo, newCommit);

        log(string.Format("API Query - Create commit '{0}' in '{1}/{2}'. -> https://github.com/{1}/{2}/commit/{3}",
            createdCommit.Sha.Substring(0, 7), owner, repo, createdCommit.Sha));

        return createdCommit.Sha;
    }

    public async Task<string> CreateTree(INewTree newTree, string owner, string repo)
    {
        var createdTree = await client.Git.Tree.Create(owner, repo, ((GitHubNewTree) newTree).ToOctokit());

        log($"API Query - Create tree '{createdTree.Sha.Substring(0, 7)}' in '{owner}/{repo}'.");

        AddToKnown<ITreeResponse>(createdTree.Sha, owner, repo);

        return createdTree.Sha;
    }

    public async Task CreateBlob(string owner, string repository, string sha)
    {
        var blobPath = Path.Combine(blobStoragePath, sha);

        var buf = await File.ReadAllBytesAsync(blobPath);
        var base64String = Convert.ToBase64String(buf);

        var newBlob = new NewBlob
        {
            Encoding = EncodingType.Base64,
            Content = base64String
        };

        log($"API Query - Create blob '{sha.Substring(0, 7)}' in '{owner}/{repository}'.");

        // ReSharper disable once RedundantAssignment
        var createdBlob = await client.Git.Blob.Create(owner, repository, newBlob);
        Debug.Assert(sha == createdBlob.Sha);

        AddToKnown<IBlob>(sha, owner, repository);
    }

    public async Task FetchBlob(string owner, string repository, string sha)
    {
        var blobPath = Path.Combine(blobStoragePath, sha);

        if (File.Exists(blobPath))
        {
            return;
        }

        log($"API Query - Retrieve blob '{sha.Substring(0, 7)}' details from '{owner}/{repository}'.");

        var blob = await client.Git.Blob.Get(owner, repository, sha);

        switch (blob.Encoding.Value)
        {
            case EncodingType.Utf8:
                // Must not write a byte order mark, since that changes the content
                await File.WriteAllTextAsync(blobPath, blob.Content);
                break;

            case EncodingType.Base64:
                var buf = Convert.FromBase64String(blob.Content);
                await File.WriteAllBytesAsync(blobPath, buf);
                break;

            default:
                throw new NotSupportedException();
        }
    }

    public async Task<string> CreateBranch(string owner, string repository, string branchName, string commitSha)
    {
        var newRef = new NewReference("refs/heads/" + branchName, commitSha);

        log($"API Query - Create reference '{newRef.Ref}' in '{owner}/{repository}'.");

        var reference = await client.Git.Reference.Create(owner, repository, newRef);
        return reference.Ref.Substring("refs/heads/".Length);
    }

    public async Task<int> CreatePullRequest(
        string owner,
        string repository,
        string branch,
        string targetBranch,
        string title,
        bool merge,
        string? description)
    {
        var newPullRequest = new NewPullRequest(title, branch, targetBranch);

        if (!string.IsNullOrWhiteSpace(description))
        {
            newPullRequest.Body = description;
        }

        var pullRequest = await client.Repository.PullRequest.Create(owner, repository, newPullRequest);
        var prUrl = $"https://github.com/{owner}/{repository}/pull/{pullRequest.Number}";

        log($"API Query - Create pull request '#{pullRequest.Number}' in '{owner}/{repository}'. -> {prUrl}");

        if (merge)
        {
            if (await IsMergeable(owner, repository, pullRequest) == false)
            {
                throw new($"PR not mergeable: {prUrl}");
            }

            log($"API Query - Merge pull request '#{pullRequest.Number}' in '{owner}/{repository}'. -> {prUrl}");
            await client.Repository.PullRequest.Merge(owner, repository, pullRequest.Number, new());

            RemoveFromCache(owner, repository, targetBranch);
        }

        return pullRequest.Number;
    }

    // Null when GitHub did not determine it in time. Then the merge itself has to show if it is possible
    async Task<bool?> IsMergeable(string owner, string repository, PullRequest pullRequest)
    {
        var mergeable = pullRequest.Mergeable;

        // GitHub determines this in the background, so it is usually not known when the pull request has just been created
        await WaitUntil(
            async () =>
            {
                if (mergeable == null)
                {
                    var current = await client.PullRequest.Get(owner, repository, pullRequest.Number);
                    mergeable = current.Mergeable;
                }

                return mergeable != null;
            },
            TimeSpan.FromMinutes(1),
            $"pull request '#{pullRequest.Number}' in '{owner}/{repository}' to be mergeable");

        return mergeable;
    }

    public void Dispose()
    {
        Directory.Delete(blobStoragePath, true);

        log($"Dispose - Remove temp blob storage '{blobStoragePath}'.");
    }

    public async Task<IReadOnlyList<ILabel>> ApplyLabels(string owner, string repository, int issueNumber, string[] labels)
    {
        log(string.Format("API Query - Apply labels '{3}' to request '#{0}' in '{1}/{2}'.", issueNumber, owner, repository, string.Join(", ", labels)));

        var gitLabels = await client.Issue.Labels.AddToIssue(owner, repository, issueNumber, labels);

        return gitLabels.Select(_ => new GitHubLabel(_)).ToList();
    }

    public INewTree CreateNewTree(string? path) =>
        new GitHubNewTree(string.IsNullOrWhiteSpace(path) ? "" : $"{path}/");
}
