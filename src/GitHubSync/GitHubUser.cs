using Octokit;

class GitHubUser(User user) : IUser
{
    public string Name
    {
        get
        {
            // The display name is optional
            if (string.IsNullOrWhiteSpace(user.Name))
            {
                return user.Login;
            }

            return user.Name;
        }
    }

    public string? Email => user.Email;
}
