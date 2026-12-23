using LibGit2Sharp;

static class ForkUpdater
{
    /// <summary>
    /// Commits the updates on top of the target branch of the upstream repository, and pushes that commit to a new branch in the fork.
    /// </summary>
    /// <remarks>
    /// Starts from upstream, since the fork can be behind, or have commits that do not belong in the pull request.
    /// Creates the commit without a working directory, so file modes and line endings are kept as they are in the source.
    /// </remarks>
    public static async Task<string> Push(
        IGitProviderGateway gateway,
        ICredentials credentials,
        string upstreamUrl,
        string forkUrl,
        string targetBranch,
        string branchName,
        string commitMessage,
        IList<Tuple<Parts, IParts>> updates)
    {
        var user = await gateway.GetCurrentUser();
        var signature = new Signature(user.Name, user.Email ?? "hidden@protected.com", DateTimeOffset.Now);

        var directory = Path.Combine(Path.GetTempPath(), $"GitHubSync-{Guid.NewGuid()}");
        try
        {
            var options = new CloneOptions
            {
                IsBare = true,
                BranchName = targetBranch,
                FetchOptions =
                {
                    CredentialsProvider = (_, _, _) => credentials.CreateLibGit2SharpCredentials()
                }
            };

            using var repository = new Repository(Repository.Clone(upstreamUrl, directory, options));
            var parent = repository.Head.Tip;
            var tree = await BuildTree(gateway, repository, parent, updates);
            var commit = repository.ObjectDatabase.CreateCommit(signature, signature, commitMessage, tree, [parent], true);

            var reference = repository.Refs.Add($"refs/heads/{branchName}", commit.Id, true);
            var fork = repository.Network.Remotes.Add("fork", forkUrl);
            repository.Network.Push(
                fork,
                $"{reference.CanonicalName}:{reference.CanonicalName}",
                new PushOptions
                {
                    CredentialsProvider = (_, _, _) => credentials.CreateLibGit2SharpCredentials()
                });

            return commit.Sha;
        }
        finally
        {
            DeleteRepository(directory);
        }
    }

    static async Task<Tree> BuildTree(IGitProviderGateway gateway, Repository repository, Commit parent, IList<Tuple<Parts, IParts>> updates)
    {
        var tree = TreeDefinition.From(parent);

        foreach (var (destination, source) in updates)
        {
            switch (source)
            {
                case Parts {Type: TreeEntryTargetType.Blob} parts:
                    using (var stream = new MemoryStream())
                    {
                        await gateway.DownloadBlob(parts, stream);
                        stream.Position = 0;
                        var blob = repository.ObjectDatabase.CreateBlob(stream);
                        tree.Add(destination.Path!, blob, (Mode) Convert.ToInt32(parts.Mode, 8));
                    }

                    break;

                case Parts.NullParts:
                    tree.Remove(destination.Path!);
                    break;

                default:
                    throw new InvalidOperationException($"Unsupported 'from' type ({source.GetType().FullName}).");
            }
        }

        return repository.ObjectDatabase.CreateTree(tree);
    }

    static void DeleteRepository(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        // Git marks its object files as read only, and Windows does not delete read only files
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(directory, true);
    }
}
