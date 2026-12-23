using Octokit;

class GitHubNewTree(string parentPath) : INewTree
{
    public INewTreeItemCollection Tree { get; } = new GitHubNewTreeItemCollection(parentPath);

    internal NewTree ToOctokit()
    {
        var newTree = new NewTree();
        foreach (var item in Tree)
        {
            newTree.Tree.Add(
                new()
                {
                    Mode = item.Mode,
                    Path = item.Name,
                    Sha = item.Sha,
                    Type = item.Type switch
                    {
                        TreeType.Blob => Octokit.TreeType.Blob,
                        TreeType.Tree => Octokit.TreeType.Tree,
                        TreeType.Commit => Octokit.TreeType.Commit,
                        _ => throw new NotSupportedException()
                    }
                });
        }

        return newTree;
    }
}
