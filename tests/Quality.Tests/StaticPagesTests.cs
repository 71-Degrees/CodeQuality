/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using CodeQuality.Common;

namespace CodeQuality.Quality.Tests;

public sealed class StaticPagesTests
{
    private static StaticPageSettings Settings(Dictionary<string, string>? prefixes = null, Dictionary<string, string>? addresses = null) =>
        new()
        {
            Folder = "client",
            Prefixes = prefixes ?? [],
            Addresses = addresses ?? [],
        };

    private static Dictionary<string, string> Files(params string[] names) =>
        names.ToDictionary(n => "client/pages/" + n + ".html", n => "<h1>" + n + "</h1>", StringComparer.Ordinal);

    [Fact]
    public void NoSettingMeansNoStaticSite()
    {
        Assert.Null(StaticPages.Load(Path.GetTempPath(), new ToolConfig()));
    }

    [Fact]
    public void MappingStatementGivesAddressAndPage()
    {
        var csharp = new Dictionary<string, string>
        {
            ["src/App/Program.cs"] = "app.MapStaticPage(\"/shops\", \"shops\");",
        };

        var pages = StaticPages.Discover(Settings(), Files("shops"), csharp);

        var page = Assert.Single(pages);
        Assert.Equal("/shops", page.Route);
        Assert.Equal("shops", page.Stem);
    }

    [Fact]
    public void PrefixIsAddedForItsMethodOnly()
    {
        var settings = Settings(prefixes: new Dictionary<string, string> { ["MapStaffPage"] = "/shops/{shopId}" });
        var csharp = new Dictionary<string, string>
        {
            ["src/App/Program.cs"] = "app.MapStaffPage<A, B, C>(\"/manage\", \"manage\");\napp.MapStaticPage(\"/about\", \"about\");",
        };

        var routes = StaticPages.Discover(settings, Files("manage", "about"), csharp).Select(p => p.Route).Order().ToList();

        Assert.Equal(["/about", "/shops/{shopId}/manage"], routes);
    }

    [Fact]
    public void ConstantAddressIsResolved()
    {
        var csharp = new Dictionary<string, string>
        {
            ["src/App/Routes.cs"] = "static class Routes { public const string Find = \"/find\"; }",
            ["src/App/Program.cs"] = "app.MapStaticPage(Routes.Find, \"find\");",
        };

        var page = Assert.Single(StaticPages.Discover(Settings(), Files("find"), csharp));
        Assert.Equal("/find", page.Route);
    }

    [Fact]
    public void ConstantOfARecordIsResolved()
    {
        var csharp = new Dictionary<string, string>
        {
            ["src/App/Filter.cs"] = "public sealed record Filter(string Text)\n{\n    public const string PagePath = \"/prospects\";\n}",
            ["src/App/Program.cs"] = "private const string PageName = \"admin-prospects\";\napp.MapAdminPage(Filter.PagePath, PageName, DataAsync);",
        };

        var page = Assert.Single(StaticPages.Discover(Settings(), Files("admin-prospects"), csharp));
        Assert.Equal("/prospects", page.Route);
        Assert.Equal("Admin", StaticPages.WhoOf(page.Mapping!));
    }

    [Fact]
    public void APageHelperMayMapAnAddressEndingInData()
    {
        var csharp = new Dictionary<string, string>
        {
            ["src/App/Program.cs"] = "app.MapSignedInPage(\"/account/data\", \"my-data\", DataAsync);",
        };

        var page = Assert.Single(StaticPages.Discover(Settings(), Files("my-data"), csharp));
        Assert.Equal("/account/data", page.Route);
        Assert.Equal("Signed-in member", StaticPages.WhoOf(page.Mapping!));
    }

    [Fact]
    public void DataEndpointIsNotAPage()
    {
        var csharp = new Dictionary<string, string>
        {
            ["src/App/Program.cs"] = "app.MapGet(\"/shops/data\", () => 1);",
        };

        Assert.Empty(StaticPages.Discover(Settings(), Files("shops"), csharp));
    }

    [Fact]
    public void SettingsAddressIsUsedOnlyWhenNoMappingNamesThePage()
    {
        var settings = Settings(addresses: new Dictionary<string, string>
        {
            ["invite"] = "/invite/{token}",
            ["shops"] = "/shops-from-settings",
        });
        var csharp = new Dictionary<string, string>
        {
            ["src/App/Program.cs"] = "app.MapStaticPage(\"/shops\", \"shops\");",
        };

        var routes = StaticPages.Discover(settings, Files("shops", "invite"), csharp).Select(p => p.Route).Order().ToList();

        Assert.Equal(["/invite/{token}", "/shops"], routes);
    }

    [Fact]
    public void FileOutsidePagesFolderIsNotAPage()
    {
        var files = new Dictionary<string, string> { ["client/site.html"] = "<h1>x</h1>" };
        var csharp = new Dictionary<string, string>
        {
            ["src/App/Program.cs"] = "app.MapStaticPage(\"/site\", \"site\");",
        };

        Assert.Empty(StaticPages.Discover(Settings(), files, csharp));
    }
}
