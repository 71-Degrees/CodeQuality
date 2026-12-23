/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using CodeQuality.Common;

namespace CodeQuality.Quality.Tests;

/// <summary>What a change to a static page (its markup, its script, a shared module, its C#) selects, and how the map measures clicks between static pages.</summary>
public sealed class StaticPageSelectionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "quality-static-" + Guid.NewGuid().ToString("N"));

    private static readonly FeatureRegistryFile Registry = FeatureRegistryFile.Parse("""
        { "functions": [
          { "id": "shop", "name": "Shop page", "routes": [ "/shops/{Id}" ], "tests": [ "ShopTests" ] },
          { "id": "manage", "name": "Manage a shop", "routes": [ "/shops/{ShopId}/manage" ], "tests": [ "ManageTests" ] },
          { "id": "home", "name": "Home", "routes": [ "/" ], "tests": [] } ] }
        """)!;

    private readonly ToolConfig _config = new()
    {
        SourceFolders = ["src"],
        TestFolders = ["tests"],
        Features = new FeatureSettings
        {
            StaticPages = new StaticPageSettings
            {
                Folder = "src/Web/client",
                Layout = ["layout.html"],
                Prefixes = new Dictionary<string, string> { ["MapStaffPage"] = "/shops/{shopId}/" },
                RunBy = ["ClientContractTests"],
            },
        },
    };

    public StaticPageSelectionTests()
    {
        Write("src/Web/client/layout.html", "<a href=\"/shops\">Shops</a>");
        Write("src/Web/client/forms.ts", "export const send = () => 1;");
        Write("src/Web/client/pages/home.html", "<title>Home</title>");
        Write("src/Web/client/pages/shops.html", "<title>Shops</title>");
        Write("src/Web/client/pages/shops.ts", "const row = `<a href=\"/shops/${shop.id}\">x</a>`;");
        Write("src/Web/client/pages/shop.html", "<title>Shop</title>");
        Write("src/Web/client/pages/shop.ts", "const link = `<a href=\"/shops/${shop.id}/manage\">Manage</a>`;");
        Write("src/Web/client/pages/manage.html", "<title>Manage</title>");
        Write("src/Web/client/pages/manage.ts", "import { send } from '../forms.ts';\nsend();");
        Write("src/Web/client/tests/manage.test.ts", "import '../pages/manage.ts';\ntest('saves the shop', () => {});");
        Write("src/Web/Pages.cs", "class Pages { void Map() { app.MapStaticPage(\"/\", \"home\"); app.MapStaticPage(\"/shops\", \"shops\"); app.MapStaticPage(\"/shops/{Id}\", \"shop\"); } }");
        Write("src/Web/Manage.cs", "class ManageEndpoints { void Map() { app.MapStaffPage<ManageReader, A, B>(\"manage\", \"manage\"); } }");
        Write("src/Web/ManageReader.cs", "class ManageReader { }");
        Write("tests/Web.Tests/Web.Tests.csproj", "<Project />");
        foreach (var name in new[] { "ShopTests", "ManageTests", "ClientContractTests" })
        {
            Write($"tests/Web.Tests/{name}.cs", $"public class {name}\n{{\n    [Fact]\n    public void A() {{ }}\n}}\n");
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string[] Selected(string changed)
    {
        var files = ChangedFiles.Sources([changed], _config, _config.Features!.StaticPages);
        var plan = TestSelection.Plan(_root, files, [Path.Combine(_root, "tests/Web.Tests/Web.Tests.csproj")], ["src"], Registry, StaticPages.Load(_root, _config));
        return plan.ClassesByProject.Values.SelectMany(c => c).Order(StringComparer.Ordinal).ToArray();
    }

    [Theory]
    [InlineData("src/Web/client/pages/manage.html")]
    [InlineData("src/Web/client/pages/manage.ts")]
    [InlineData("src/Web/client/forms.ts")]
    public void AChangedClientFile_SelectsItsPagesFunction_AndTheScriptTests(string changed) =>
        Assert.Equal(["ClientContractTests", "ManageTests"], Selected(changed));

    [Fact]
    public void AChangedScriptTest_RunsTheScriptTestsOnly() =>
        Assert.Equal(["ClientContractTests"], Selected("src/Web/client/tests/manage.test.ts"));

    [Theory]
    [InlineData("src/Web/Manage.cs")]
    [InlineData("src/Web/ManageReader.cs")]
    public void TheCSharpBehindAPage_SelectsThatPagesFunction(string changed) =>
        Assert.Equal(["ManageTests"], Selected(changed));

    [Fact]
    public void ExactTemplateRule_IsOffWithoutStaticPages_SoARazorSiteSelectsAsBefore()
    {
        Assert.Equal(["manage"], FunctionSelection.Owning(Registry, ["/shops/{x}/manage"], exactFirst: true).Select(f => f.Id));
        Assert.Equal(["shop", "manage"], FunctionSelection.Owning(Registry, ["/shops/{x}/manage"]).Select(f => f.Id));
    }

    [Fact]
    public async Task TheMap_CountsClicksThroughLayoutAndScripts_AndListsScriptTests()
    {
        var (pages, _) = await FeatureMap.AnalyzeAsync(_root, _config);
        var byRoute = pages.ToDictionary(p => p.Route);

        Assert.Equal(1, byRoute["/shops"].Clicks);
        Assert.Equal(2, byRoute["/shops/{Id}"].Clicks);
        var manage = byRoute["/shops/{shopId}/manage"];
        Assert.Equal(3, manage.Clicks);
        Assert.Equal("Signed-in member", manage.Who);
        Assert.Contains(manage.Tests, t => t is { Layer: "script", Method: "saves the shop" });
    }
}
