class GitHubNewTreeItemCollection(string parentPath)
    : List<INewTreeItem>,
        INewTreeItemCollection
{
    public void Add(string mode, string name, string sha, TreeType type) =>
        Add(new GitHubNewTreeItem(parentPath, mode, name, sha, type));
}
