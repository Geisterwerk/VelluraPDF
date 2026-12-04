using VelluraPdf.Core;

namespace VelluraPdf.Tests;

/// <summary>Auswertung der GitHub-Antwort „neuestes Release“.</summary>
public sealed class UpdateCheckTests
{
    private static readonly Version Installed = new(0, 7, 0);

    private static string Release(string tag, string url = "https://github.com/Geisterwerk/VelluraPDF/releases/tag/TAG",
        bool draft = false, bool prerelease = false) =>
        $$"""{"tag_name":"{{tag}}","html_url":"{{url.Replace("TAG", tag)}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},"assets":[]}""";

    [Theory]
    [InlineData("v0.8.0", "0.8.0")]
    [InlineData("v0.7.1", "0.7.1")]
    [InlineData("v1.0", "1.0.0")]
    [InlineData("0.10.0", "0.10.0")]
    public void Newer_release_is_reported(string tag, string expected)
    {
        var info = UpdateCheck.Parse(Release(tag), Installed);
        Assert.NotNull(info);
        Assert.Equal(expected, info.VersionText);
        Assert.Equal($"https://github.com/Geisterwerk/VelluraPDF/releases/tag/{tag}", info.Url);
    }

    [Theory]
    [InlineData("v0.7.0")]
    [InlineData("v0.6.9")]
    [InlineData("v0.8.0-beta")]
    [InlineData("neu")]
    public void Same_older_or_odd_versions_are_ignored(string tag) =>
        Assert.Null(UpdateCheck.Parse(Release(tag), Installed));

    [Fact]
    public void Drafts_and_prereleases_are_ignored()
    {
        Assert.Null(UpdateCheck.Parse(Release("v0.9.0", draft: true), Installed));
        Assert.Null(UpdateCheck.Parse(Release("v0.9.0", prerelease: true), Installed));
    }

    [Fact]
    public void Links_only_to_the_projects_release_pages()
    {
        var info = UpdateCheck.Parse(Release("v0.9.0", url: "https://example.com/evil"), Installed);
        Assert.Equal("https://github.com/Geisterwerk/VelluraPDF/releases/latest", info!.Url);
    }

    [Theory]
    [InlineData("https://github.com/Geisterwerk/VelluraPDF/releases/../../andere/x")]
    [InlineData("https://github.com/Geisterwerk/VelluraPDF/releases/tag/%2e%2e/%2e%2e/x")]
    [InlineData("https://github.com/Geisterwerk/VelluraPDF/releases/tag/v1?x=1")]
    [InlineData("https://github.com/Geisterwerk/VelluraPDF/releases/tag/v1#x")]
    [InlineData("https://github.com:8443/Geisterwerk/VelluraPDF/releases/tag/v1")]
    [InlineData("https://nutzer@github.com/Geisterwerk/VelluraPDF/releases/tag/v1")]
    [InlineData("http://github.com/Geisterwerk/VelluraPDF/releases/tag/v1")]
    [InlineData("https://github.com/Geisterwerk/VelluraPDF/releases/download/v1/x.exe")]
    [InlineData("https://github.com/Geisterwerk/VelluraPDF/releases/tag/")]
    public void Tricky_release_links_are_replaced_by_the_release_overview(string url)
    {
        Assert.False(UpdateCheck.IsReleasePage(url));
        var info = UpdateCheck.Parse(Release("v0.9.0", url: url), Installed);
        Assert.Equal("https://github.com/Geisterwerk/VelluraPDF/releases/latest", info!.Url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("kein json")]
    [InlineData("[]")]
    [InlineData("""{"message":"Not Found"}""")]
    public void Broken_answers_are_ignored(string json) => Assert.Null(UpdateCheck.Parse(json, Installed));

    [Fact]
    public void Current_version_comes_from_the_build()
    {
        Assert.True(UpdateCheck.Current > new Version(0, 0, 0));
        Assert.Matches(@"^\d+\.\d+\.\d+$", UpdateCheck.Format(UpdateCheck.Current));
    }
}
