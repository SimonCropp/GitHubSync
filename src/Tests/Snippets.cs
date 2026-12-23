public class Snippets
{
    public static async Task SyncPr(ICredentials octokitCredentials)
    {
        #region usage

        // Create a new RepoSync that only syncs the items added below.
        // The default, IncludeAllByDefault, syncs everything.
        var repoSync = new RepoSync(
            log: Console.WriteLine,
            syncMode: SyncMode.ExcludeAllByDefault);

        // Add source repo(s)
        repoSync.AddSourceRepository(new(
            // Valid credentials for the source repo and all target repos
            credentials: octokitCredentials,
            owner: "UserOrOrg",
            repository: "TheSingleSourceRepository",
            branch: "master"));

        // Add item(s), only allowed when SyncMode == ExcludeAllByDefault
        repoSync.AddBlob("sourceFile.txt");
        repoSync.AddBlob("code.cs");
        repoSync.AddSourceItem(TreeEntryTargetType.Tree, "folder");

        // To exclude item(s), only allowed when SyncMode == IncludeAllByDefault
        // repoSync.RemoveBlob("sourceFile.txt");

        // Add target repo(s)
        repoSync.AddTargetRepository(new(
            credentials: octokitCredentials,
            owner: "UserOrOrg",
            repository: "TargetRepo1",
            branch: "master"));

        repoSync.AddTargetRepository(new(
            credentials: octokitCredentials,
            owner: "UserOrOrg",
            repository: "TargetRepo2",
            branch: "master"));

        // Run the sync
        await repoSync.Sync(syncOutput: SyncOutput.MergePullRequest);

        #endregion
    }

    public static async Task SyncCustomMessages(RepoSync repoSync)
    {
        #region customMessages

        await repoSync.Sync(
            pullRequestTitle: "Pull request title",
            branchName: "GitBranchName",
            commitMessage: "Commit message");

        #endregion
    }
}
