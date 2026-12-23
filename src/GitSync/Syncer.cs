class Syncer(
    IGitProviderGateway gateway,
    ICredentials credentials,
    Action<string> log)
{
    internal async Task<Mapper> Diff(Mapper input)
    {
        Guard.AgainstNull(input);
        var outMapper = new Mapper();

        foreach (var kvp in input.ToBeAddedOrUpdatedEntries)
        {
            var source = kvp.Key;

            log($"Diff - Analyze {source.Type} source '{source.Url}'.");

            var richSource = await EnrichWithShas(source, true);

            foreach (var destination in kvp.Value)
            {
                log($"Diff - Analyze {source.Type} target '{destination.Url}'.");

                var richDestination = await EnrichWithShas(destination, false);

                var sourceSha = richSource.Sha!;
                if (sourceSha == richDestination.Sha &&
                    richSource.Mode == richDestination.Mode)
                {
                    log($"Diff - No sync required. Matching sha ({sourceSha.Substring(0, 7)}) between target '{destination.Url}' and source '{source.Url}.");

                    continue;
                }

                log(string.Format("Diff - {4} required. Non-matching sha ({0} vs {1}) between target '{2}' and source '{3}.",
                    sourceSha.Substring(0, 7), richDestination.Sha?.Substring(0, 7) ?? "NULL", destination.Url, source.Url, richDestination.Sha == null ? "Creation" : "Updation"));

                outMapper.Add(richSource, richDestination);
            }
        }

        foreach (var p in input.ToBeRemovedEntries)
        {
            outMapper.Remove(p);
        }

        return outMapper;
    }

    internal async Task<bool> CanSynchronize(RepositoryInfo targetRepository, SyncOutput expectedOutput, string pullRequestTitle)
    {
        if (expectedOutput is SyncOutput.CreatePullRequest or SyncOutput.MergePullRequest)
        {
            var hasOpenPullRequests = await gateway.HasOpenPullRequests(targetRepository.Owner, targetRepository.Repository, pullRequestTitle);
            if (hasOpenPullRequests)
            {
                log("Cannot create pull request, there is an existing open pull request, close or merge that first");
                return false;
            }
        }

        return true;
    }

    internal async Task<IReadOnlyList<UpdateResult>> Sync(
        Mapper diff,
        SyncOutput expectedOutput,
        string branchName,
        string commitMessage,
        string pullRequestTitle,
        IEnumerable<string>? labelsToApplyOnPullRequests = null,
        string? description = null,
        bool skipCollaboratorCheck = false)
    {
        Guard.AgainstNull(diff);
        Guard.AgainstNull(expectedOutput);
        var labels = labelsToApplyOnPullRequests?.ToArray() ?? [];

        if (labels.Length != 0 &&
            expectedOutput != SyncOutput.CreatePullRequest)
        {
            throw new($"Labels can only be applied in '{SyncOutput.CreatePullRequest}' mode.");
        }

        var t = diff.Transpose();

        var results = new List<UpdateResult>();

        foreach (var updatesPerOwnerRepositoryBranch in t.Values)
        {
            var updates = await ProcessUpdates(expectedOutput, updatesPerOwnerRepositoryBranch, labels, description, skipCollaboratorCheck, branchName, pullRequestTitle, commitMessage);
            results.Add(updates);
        }

        return results;
    }

    async Task<UpdateResult> ProcessUpdates(
        SyncOutput expectedOutput,
        IList<Tuple<Parts, IParts>> updatesPerOwnerRepositoryBranch,
        string[] labels,
        string? description,
        bool skipCollaboratorCheck,
        string branchName,
        string pullRequestTitle,
        string commitMessage)
    {
        var root = updatesPerOwnerRepositoryBranch.First().Item1.Root();

        string commitSha;
        IRepository? fork = null;

        var isCollaborator = skipCollaboratorCheck ||
                             await gateway.IsCollaborator(root.Owner, root.Repository);
        if (isCollaborator)
        {
            commitSha = await ProcessUpdatesInTargetRepository(root, updatesPerOwnerRepositoryBranch, commitMessage);
        }
        else
        {
            log("User is not a collaborator, need to create a fork");

            if (expectedOutput != SyncOutput.CreatePullRequest)
            {
                throw new NotSupportedException($"User is not a collaborator, sync output '{expectedOutput}' is not supported, only creating PRs is supported");
            }

            fork = await gateway.Fork(root.Owner, root.Repository);
            commitSha = await ForkUpdater.Push(
                gateway,
                credentials,
                $"https://github.com/{root.Owner}/{root.Repository}",
                fork.CloneUrl,
                root.Branch,
                branchName,
                commitMessage,
                updatesPerOwnerRepositoryBranch);
        }

        if (expectedOutput == SyncOutput.CreateCommit)
        {
            return new($"https://github.com/{root.Owner}/{root.Repository}/commit/{commitSha}", commitSha, null, null);
        }

        if (expectedOutput == SyncOutput.CreateBranch)
        {
            branchName = await gateway.CreateBranch(root.Owner, root.Repository, branchName, commitSha);
            return new($"https://github.com/{root.Owner}/{root.Repository}/compare/{UrlSanitize(root.Branch)}...{UrlSanitize(branchName)}", commitSha, branchName, null);
        }

        if (expectedOutput is SyncOutput.CreatePullRequest or SyncOutput.MergePullRequest)
        {
            var merge = expectedOutput == SyncOutput.MergePullRequest;
            var prSourceBranch = branchName;

            if (fork == null)
            {
                await gateway.CreateBranch(root.Owner, root.Repository, branchName, commitSha);
            }
            else
            {
                // Never auto-merge
                merge = false;

                prSourceBranch = $"{fork.Owner.Login}:{branchName}";
            }

            var prNumber = await gateway.CreatePullRequest(root.Owner, root.Repository, prSourceBranch, root.Branch, pullRequestTitle, merge, description);

            if (isCollaborator && labels.Length != 0)
            {
                await gateway.ApplyLabels(root.Owner, root.Repository, prNumber, labels);
            }

            return new($"https://github.com/{root.Owner}/{root.Repository}/pull/{prNumber}", commitSha, branchName, prNumber);
        }

        throw new NotSupportedException();
    }

    async Task<string> ProcessUpdatesInTargetRepository(Parts root, IList<Tuple<Parts, IParts>> updatesPerOwnerRepositoryBranch, string commitMessage)
    {
        var tt = new TargetTree(root);

        foreach (var change in updatesPerOwnerRepositoryBranch)
        {
            var source = change.Item2;
            var destination = change.Item1;

            switch (source)
            {
                case Parts toAddOrUpdate:
                    tt.Add(destination, toAddOrUpdate);
                    break;

                case Parts.NullParts _:
                    tt.Remove(destination);
                    break;

                default:
                    throw new InvalidOperationException($"Unsupported 'from' type ({source.GetType().FullName}).");
            }
        }

        var btt = await BuildTargetTree(tt);

        var parentCommit = await gateway.RootCommitFrom(root);

        var commitSha = await gateway.CreateCommit(btt, root.Owner, root.Repository, parentCommit.Sha, root.Branch, commitMessage);
        return commitSha;
    }

    static string UrlSanitize(string branch) =>
        branch.Replace("/", ";");

    async Task<string> BuildTargetTree(TargetTree tt)
    {
        var treeFrom = await gateway.TreeFrom(tt.Current, false);

        INewTree newTree;
        if (treeFrom == null)
        {
            newTree = gateway.CreateNewTree(tt.Current.Path);
        }
        else
        {
            var destinationParentTree = treeFrom.Item2;
            newTree = BuildNewTreeFrom(destinationParentTree);
        }

        foreach (var st in tt.SubTreesToUpdate.Values)
        {
            RemoveTreeItemFrom(newTree, st.Current.Name!);
            var sha = await BuildTargetTree(st);

            if (string.Equals(sha, TargetTree.EmptyTreeSha, StringComparison.OrdinalIgnoreCase))
            {
                // Resulting tree contains no items
                continue;
            }

            newTree.Tree.Add(
                "040000",
                st.Current.Name!,
                sha,
                TreeType.Tree);
        }

        foreach (var l in tt.LeavesToDrop.Values)
        {
            RemoveTreeItemFrom(newTree, l.Name!);
        }

        foreach (var l in tt.LeavesToCreate.Values)
        {
            var destination = l.Item1;
            var source = l.Item2;

            RemoveTreeItemFrom(newTree, destination.Name!);

            await SyncLeaf(source, destination);

            switch (source.Type)
            {
                case TreeEntryTargetType.Blob:
                    newTree.Tree.Add(
                        source.Mode!,
                        destination.Name!,
                        source.Sha!,
                        TreeType.Blob);
                    break;

                case TreeEntryTargetType.Tree:
                    newTree.Tree.Add(
                        "040000",
                        destination.Name!,
                        source.Sha!,
                        TreeType.Tree);
                    break;

                default:
                    throw new NotSupportedException();
            }
        }

        if (newTree.Tree.Count == 0)
        {
            return TargetTree.EmptyTreeSha;
        }

        return await gateway.CreateTree(newTree, tt.Current.Owner, tt.Current.Repository);
    }

    Task SyncLeaf(Parts source, Parts destination)
    {
        var sourceSha = source.Sha!;
        var shortSha = sourceSha.Substring(0, 7);
        switch (source.Type)
        {
            case TreeEntryTargetType.Blob:
                log($"Sync - Determine if Blob '{shortSha}' requires to be created in '{destination.Owner}/{destination.Repository}'.");
                return SyncBlob(source.Owner, source.Repository, sourceSha, destination.Owner, destination.Repository);
            case TreeEntryTargetType.Tree:
                log($"Sync - Determine if Tree '{shortSha}' requires to be created in '{destination.Owner}/{destination.Repository}'.");
                return SyncTree(source, destination.Owner, destination.Repository);
            default:
                throw new NotSupportedException();
        }
    }

    static void RemoveTreeItemFrom(INewTree tree, string name)
    {
        var existing = tree.Tree.SingleOrDefault(_ => _.Name == name);

        if (existing == null)
        {
            return;
        }

        tree.Tree.Remove(existing);
    }

    INewTree BuildNewTreeFrom(ITreeResponse destinationParentTree)
    {
        var newTree = gateway.CreateNewTree(destinationParentTree.Path);

        foreach (var treeItem in destinationParentTree.Tree)
        {
            newTree.Tree.Add(
                treeItem.Mode,
                treeItem.Name,
                treeItem.Sha,
                treeItem.Type);
        }

        return newTree;
    }

    async Task SyncBlob(string sourceOwner, string sourceRepository, string sha, string destinationOwner, string destinationRepository)
    {
        if (gateway.IsKnownBy<IBlob>(sha, destinationOwner, destinationRepository))
        {
            return;
        }

        await gateway.FetchBlob(sourceOwner, sourceRepository, sha);
        await gateway.CreateBlob(destinationOwner, destinationRepository, sha);
    }

    async Task SyncTree(Parts source, string destinationOwner, string destinationRepository)
    {
        var sourceSha = source.Sha!;

        if (gateway.IsKnownBy<ITreeResponse>(sourceSha, destinationOwner, destinationRepository))
        {
            return;
        }

        var treeFrom = await gateway.TreeFrom(source, true);

        if (treeFrom == null)
        {
            return;
        }

        var newTree = gateway.CreateNewTree(source.Path ?? string.Empty);

        foreach (var i in treeFrom.Item2.Tree)
        {
            var value = i.Type;
            switch (value)
            {
                case TreeType.Blob:
                    await SyncBlob(source.Owner, source.Repository, i.Sha, destinationOwner, destinationRepository);
                    break;

                case TreeType.Tree:
                    await SyncTree(treeFrom.Item1.Combine(TreeEntryTargetType.Tree, i.Name, i.Sha, i.Mode), destinationOwner, destinationRepository);
                    break;

                case TreeType.Commit:
                    // A submodule. There is no content to copy, only the reference
                    break;

                default:
                    throw new NotSupportedException();
            }

            newTree.Tree.Add(i.Mode, i.Name, i.Sha, value);
        }

        // ReSharper disable once RedundantAssignment
        var sha = await gateway.CreateTree(newTree, destinationOwner, destinationRepository);

        Debug.Assert(sourceSha == sha);
    }

    async Task<Parts> EnrichWithShas(Parts part, bool throwsIfNotFound)
    {
        var outPart = part;

        switch (part.Type)
        {
            case TreeEntryTargetType.Tree:
                var t = await gateway.TreeFrom(part, throwsIfNotFound);
                if (t != null)
                {
                    outPart = t.Item1;
                }

                break;

            case TreeEntryTargetType.Blob:
                var b = await gateway.BlobFrom(part, throwsIfNotFound);
                if (b != null)
                {
                    outPart = b.Item1;
                }

                break;

            default:
                throw new NotSupportedException();
        }

        return outPart;
    }
}
