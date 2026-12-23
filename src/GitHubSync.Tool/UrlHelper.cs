static class UrlHelper
{
    public static string GetCompany(string url) =>
        Segments(url).First();

    public static string GetProject(string url)
    {
        var project = Segments(url).Last();
        if (project.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            return project.Substring(0, project.Length - ".git".Length);
        }

        return project;
    }

    static string[] Segments(string url) =>
        new Uri(url).AbsolutePath.Trim('/').Split('/');
}
