class GitHubTreeResponse(string path, IReadOnlyList<ITreeItem> tree) : ITreeResponse
{
    public string Path => path;
    public IReadOnlyList<ITreeItem> Tree => tree;
}
