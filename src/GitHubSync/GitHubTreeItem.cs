using Octokit;

class GitHubTreeItem : ITreeItem
{
    // GitHub returns a path that is relative to the requested tree
    public GitHubTreeItem(TreeItem treeItem, string? requestedTreePath)
    {
        Path = treeItem.Path;
        if (requestedTreePath != null)
        {
            Path = $"{requestedTreePath}/{treeItem.Path}";
        }

        var nameIndex = Path.LastIndexOf('/') + 1;
        Name = Path.Substring(nameIndex);
        ParentPath = Path.Substring(0, Math.Max(nameIndex - 1, 0));

        Mode = treeItem.Mode;
        Sha = treeItem.Sha;
        Type = treeItem.Type.Value switch
        {
            Octokit.TreeType.Blob => TreeType.Blob,
            Octokit.TreeType.Tree => TreeType.Tree,
            Octokit.TreeType.Commit => TreeType.Commit,
            _ => throw new NotSupportedException()
        };
    }

    public string Mode { get; }
    public string Path { get; }
    public string Name { get; }
    public string ParentPath { get; }
    public string Sha { get; }
    public TreeType Type { get; }
}
