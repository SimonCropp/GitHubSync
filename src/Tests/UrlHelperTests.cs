public class UrlHelperTests
{
    [Fact]
    public Task Company() =>
        Verify(UrlHelper.GetCompany("https://github.com/org/repository"));

    [Fact]
    public Task Project() =>
        Verify(UrlHelper.GetProject("https://github.com/org/repository"));

    [Theory]
    [InlineData("https://github.com/org/repository/")]
    [InlineData("https://github.com/org/repository.git")]
    [InlineData("https://github.com/org/repository?tab=readme")]
    public void Variations(string url)
    {
        Assert.Equal("org", UrlHelper.GetCompany(url));
        Assert.Equal("repository", UrlHelper.GetProject(url));
    }
}
