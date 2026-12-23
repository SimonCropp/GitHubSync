public class RepoSync(
    Action<string>? log = null,
    List<string>? labelsToApplyOnPullRequests = null,
    SyncMode? syncMode = SyncMode.IncludeAllByDefault,
    ICredentials? defaultCredentials = null,
    bool skipCollaboratorCheck = false)
{
    Action<string> log = log ?? Console.WriteLine;
    List<ManualSyncItem> manualSyncItems = new();
    List<RepositoryInfo> sources = new();
    List<RepositoryInfo> targets = new();

    /// <summary>
    /// Set to share what is retrieved between multiple instances. The caller is responsible for disposing it.
    /// </summary>
    internal GatewayCache? Gateways { get; init; }

    public void AddBlob(string path, string? target = null) =>
        AddSourceItem(TreeEntryTargetType.Blob, path, target);

    public void RemoveBlob(string path, string? target = null) =>
        RemoveSourceItem(TreeEntryTargetType.Blob, path, target);

    public void AddSourceItem(TreeEntryTargetType type, string path, string? target = null) =>
        AddOrRemoveSourceItem(true, type, path, target);

    public void RemoveSourceItem(TreeEntryTargetType type, string path, string? target = null) =>
        AddOrRemoveSourceItem(false, type, path, target);

    public void AddOrRemoveSourceItem(bool toBeAdded, TreeEntryTargetType type, string path, string? target)
    {
        if (target == null)
        {
            AddOrRemoveSourceItem(toBeAdded, type, path, (ResolveTarget?) null);
            return;
        }

        AddOrRemoveSourceItem(toBeAdded, type, path, (_, _, _, _) => target);
    }

    public void AddOrRemoveSourceItem(bool toBeAdded, TreeEntryTargetType type, string path, ResolveTarget? target)
    {
        Guard.AgainstNullAndEmpty(path);
        //todo
        //Guard.AgainstEmpty(target, nameof(target));

        if (!toBeAdded && type == TreeEntryTargetType.Tree)
        {
            throw new NotSupportedException($"Removing a '{nameof(TreeEntryTargetType.Tree)}' isn't supported.");
        }

        if (toBeAdded && syncMode == SyncMode.IncludeAllByDefault)
        {
            throw new NotSupportedException($"Adding items is not supported when mode is '{syncMode}'");
        }

        if (!toBeAdded && syncMode == SyncMode.ExcludeAllByDefault)
        {
            throw new NotSupportedException($"Removing items is not supported when mode is '{syncMode}'");
        }

        manualSyncItems.Add(new(type, path, target));
    }

    public void AddSourceRepository(RepositoryInfo sourceRepository) =>
        sources.Add(sourceRepository);

    public void AddSourceRepository(string owner, string repository, string branch, ICredentials? credentials = null) =>
        sources.Add(new(OrDefaultCredentials(credentials), owner, repository, branch));

    public void AddTargetRepository(RepositoryInfo targetRepository) =>
        targets.Add(targetRepository);

    public void AddTargetRepository(string owner, string repository, string branch, ICredentials? credentials = null) =>
        targets.Add(new(OrDefaultCredentials(credentials), owner, repository, branch));

    ICredentials OrDefaultCredentials(ICredentials? credentials) =>
        credentials ?? defaultCredentials ?? throw new("defaultCredentials required");

    public Task<SyncContext> CalculateSyncContext(RepositoryInfo targetRepository) =>
        WithGateways(_ => CalculateSyncContext(targetRepository, _));

    async Task<T> WithGateways<T>(Func<GatewayCache, Task<T>> action)
    {
        if (Gateways != null)
        {
            return await action(Gateways);
        }

        using var gateways = new GatewayCache(log);
        return await action(gateways);
    }

    async Task<SyncContext> CalculateSyncContext(RepositoryInfo targetRepository, GatewayCache gateways)
    {
        var syncer = BuildSyncer(targetRepository, gateways);
        var diffs = new List<Mapper>();
        var includedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var descriptionBuilder = new StringBuilder();
        descriptionBuilder.AppendLine("This is an automated synchronization PR.");
        descriptionBuilder.AppendLine();
        descriptionBuilder.AppendLine("The following source template repositories were used:");

        // Note: iterate backwards, later registered sources should override earlier registrations
        for (var i = sources.Count - 1; i >= 0; i--)
        {
            var source = sources[i];
            var displayName = $"{source.Owner}/{source.Repository}";
            var itemsToSync = new List<SyncItem>();

            var gateway = gateways.Get(source.Credentials);
            foreach (var item in await GitProviderGatewayExtensions.GetRecursive(gateway, source.Owner, source.Repository, null, source.Branch))
            {
                if (!includedPaths.Add(item))
                {
                    continue;
                }

                ProcessItem(item, itemsToSync, source);
            }

            var targetRepositoryToSync = new RepoToSync(targetRepository.Owner, targetRepository.Repository, targetRepository.Branch);

            var sourceMapper = targetRepositoryToSync.GetMapper(itemsToSync);
            var diff = await syncer.Diff(sourceMapper);
            if (diff.ToBeAddedOrUpdatedEntries.Any())
            {
                diffs.Add(diff);

                descriptionBuilder.AppendLine($"* {displayName}");
            }
        }

        var finalDiff = new Mapper();

        foreach (var diff in diffs)
        {
            foreach (var item in diff.ToBeAddedOrUpdatedEntries)
            {
                foreach (var value in item.Value)
                {
                    log($"Mapping '{item.Key.Url}' => '{value.Url}'");

                    finalDiff.Add(item.Key, value);
                }
            }
        }

        return new(targetRepository, descriptionBuilder.ToString(), finalDiff);
    }

    Syncer BuildSyncer(RepositoryInfo targetRepository, GatewayCache gateways) =>
        new(gateways.Get(targetRepository.Credentials), targetRepository.Credentials, log);

    // Note: excluded items are left as they are in the target, they are not removed from it
    void ProcessItem(string item, List<SyncItem> itemsToSync, RepositoryInfo source)
    {
        var parts = new Parts(
            source.Owner,
            source.Repository,
            TreeEntryTargetType.Blob,
            source.Branch,
            item);
        var localManualSyncItems = manualSyncItems.Where(_ => IsMatch(_, item)).ToList();

        if (syncMode == SyncMode.ExcludeAllByDefault)
        {
            itemsToSync.AddRange(localManualSyncItems.Select(_ => new SyncItem(parts, true, TargetFor(_, item))));
            return;
        }

        if (syncMode == SyncMode.IncludeAllByDefault &&
            localManualSyncItems.Count == 0)
        {
            itemsToSync.Add(new(parts, true, null));
        }
    }

    static bool IsMatch(ManualSyncItem manualItem, string item)
    {
        if (manualItem.Type == TreeEntryTargetType.Tree)
        {
            return item.StartsWith($"{manualItem.Path.TrimEnd('/')}/", StringComparison.Ordinal);
        }

        return item == manualItem.Path;
    }

    static ResolveTarget? TargetFor(ManualSyncItem manualItem, string item)
    {
        var target = manualItem.Target;
        if (target == null ||
            manualItem.Type != TreeEntryTargetType.Tree)
        {
            return target;
        }

        // The target is the folder, so keep the path of the file inside that folder
        var pathInTree = item.Substring(manualItem.Path.TrimEnd('/').Length + 1);
        return (owner, repository, branch, _) =>
        {
            var targetTree = target(owner, repository, branch, manualItem.Path).Trim('/');
            return $"{targetTree}/{pathInTree}".TrimStart('/');
        };
    }

    public Task<IReadOnlyList<UpdateResult>> Sync(
        SyncOutput syncOutput = SyncOutput.CreatePullRequest,
        string? pullRequestTitle = null,
        string? branchName = null,
        string? commitMessage = null) =>
        WithGateways(_ => Sync(syncOutput, pullRequestTitle, branchName, commitMessage, _));

    async Task<IReadOnlyList<UpdateResult>> Sync(
        SyncOutput syncOutput,
        string? pullRequestTitle,
        string? branchName,
        string? commitMessage,
        GatewayCache gateways)
    {
        var list = new List<UpdateResult>();
        foreach (var targetRepository in targets)
        {
            try
            {
                var targetRepositoryDisplayName = $"{targetRepository.Owner}/{targetRepository.Repository}";

                // Includes the target branch, so that targets in the same repository do not block each other
                var defaultMessage = $"GitHubSync update - {targetRepository.Branch}";
                var targetPullRequestTitle = pullRequestTitle ?? defaultMessage;

                var syncer = BuildSyncer(targetRepository, gateways);
                if (!await syncer.CanSynchronize(targetRepository, syncOutput, targetPullRequestTitle))
                {
                    continue;
                }

                var syncContext = await CalculateSyncContext(targetRepository, gateways);

                if (!syncContext.Diff.ToBeAddedOrUpdatedEntries.Any())
                {
                    log($"Repo {targetRepositoryDisplayName} is in sync");
                    continue;
                }

                var sync = await syncer.Sync(
                    syncContext.Diff,
                    syncOutput,
                    branchName ?? $"GitHubSync-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}",
                    commitMessage ?? defaultMessage,
                    targetPullRequestTitle,
                    labelsToApplyOnPullRequests,
                    syncContext.Description,
                    skipCollaboratorCheck);
                if (sync.Count == 0)
                {
                    log($"Repo {targetRepositoryDisplayName} is in sync");
                    continue;
                }

                var createdSyncBranch = sync[0];
                log($"Pull created for {targetRepositoryDisplayName}, click here to review and pull: {createdSyncBranch}");
                list.Add(createdSyncBranch);
            }
            catch (Exception exception)
            {
                throw new($"Failed to sync Repository:{targetRepository.Repository} Branch:{targetRepository.Branch}", exception);
            }
        }

        return list;
    }
}
