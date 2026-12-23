class RepoToSync(string owner, string repo, string targetBranch)
{
    public override string ToString() =>
        $"{Owner}/{Repo}/{TargetBranch}";

    public string Owner { get; } = owner;
    public string Repo { get; } = repo;
    public string TargetBranch { get; } = targetBranch;

    // The source of each path in the target
    Dictionary<string, Parts> mappedTargets = new();

    /// <remarks>
    /// Call this for the source that has precedence first. A target path that is already mapped from another source is skipped.
    /// </remarks>
    public Mapper GetMapper(List<SyncItem> syncItems)
    {
        var mapper = new Mapper();

        foreach (var syncItem in syncItems)
        {
            var toPart = new Parts(Owner, Repo, syncItem.Parts.Type, TargetBranch, ApplyTargetPathTemplate(syncItem));

            if (syncItem.ToBeAdded)
            {
                if (TryMapTarget(syncItem.Parts, toPart))
                {
                    mapper.Add(syncItem.Parts, toPart);
                }
            }
            else
            {
                mapper.Remove(toPart);
            }
        }

        return mapper;
    }

    bool TryMapTarget(Parts source, Parts target)
    {
        if (mappedTargets.TryAdd(target.Path!, source))
        {
            return true;
        }

        var existing = mappedTargets[target.Path!];

        // The same file can be included more than once, for example by itself and by its folder.
        // For different sources, the one that was mapped first has precedence
        if (existing.Path == source.Path ||
            existing.Root().Url != source.Root().Url)
        {
            return false;
        }

        throw new InvalidOperationException($"Both '{existing.Path}' and '{source.Path}' of '{source.Owner}/{source.Repository}' are mapped to '{target.Path}' in '{Owner}/{Repo}'. Use a different target path for one of them.");
    }

    static string? ApplyTargetPathTemplate(SyncItem syncItem)
    {
        var target = syncItem.Target;
        var parts = syncItem.Parts;
        if (target == null)
        {
            return parts.Path;
        }

        return target(parts.Owner, parts.Repository, parts.Branch, parts.Path);
    }
}
