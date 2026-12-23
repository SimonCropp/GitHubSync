public class ManualSyncItem(TreeEntryTargetType type, string path, ResolveTarget? target)
{
    public TreeEntryTargetType Type { get; } = type;
    public string Path { get; } = path;
    public ResolveTarget? Target { get; } = target;
}
