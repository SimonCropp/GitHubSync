class GitHubNewTreeItem(string parentPath, string mode, string name, string sha, TreeType type) : INewTreeItem
{
    public string Mode => mode;
    public string Path { get; } = $"{parentPath}{name}";
    public string Name => name;
    public string Sha => sha;
    public TreeType Type => type;
}
