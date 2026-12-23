/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using System.Text.Json;
using System.Text.RegularExpressions;
using CodeQuality.Common;

namespace CodeQuality.Quality;

/// <summary>One test that mentions a page: which project and file, which test method, and what kind of test it is (unit or web, component, browser, script).</summary>
internal sealed record TestRef(string Project, string File, string Method, string Layer);

/// <summary>One page of the site as the feature map lists it. <see cref="Who"/> is who may open a static page, from its mapping (null when the code does not say).</summary>
internal sealed record PageRow(string Route, string File, string Area, int? Clicks, string? Via, bool Parameters, bool SignedIn, bool Crawled, IReadOnlyList<TestRef> Tests, string? Smoke = null, long SmokeMilliseconds = 0, IReadOnlyList<string>? SmokeProblems = null, string? Who = null);

/// <summary>
/// The first layer of the feature map, worked out from the code alone: every routable page (a Blazor <c>@page</c> or a static page the code maps), how many clicks it takes to reach from the home page by following the links in the markup (the page's own, its layout's and
/// those of the files it uses), which tests mention it, and whether the site crawler would visit it. Pages nothing links to are reported as having no way in - reached by a redirect, a code or a QR, or not at all.
/// </summary>
internal static partial class FeatureMap
{
    [GeneratedRegex("""^@page\s+"([^"]+)"\s*$""", RegexOptions.Multiline)]
    private static partial Regex PageDirective();

    // A link to this site is "/play", "play" or ""; one with a scheme ("https:", "mailto:") or a fragment leaves it and is not a click inside the site.
    [GeneratedRegex("""(?:href\s*=\s*"@\(\$?|href\s*=\s*\$?@?|NavigateTo\(\s*\$?@?)"(?![a-zA-Z][a-zA-Z0-9+.-]*:|#)([^"?#]*)""")]
    private static partial Regex LinkTarget();

    [GeneratedRegex("""<([A-Z][A-Za-z0-9]+)[\s/>]""")]
    private static partial Regex ComponentTag();

    [GeneratedRegex("""^@layout\s+(?:[\w.]*\.)?(\w+)\s*$""", RegexOptions.Multiline)]
    private static partial Regex LayoutDirective();

    [GeneratedRegex("""public\s+(?:async\s+)?(?:Task|void)\s+(\w+)\s*\(""")]
    private static partial Regex TestMethod();

    // A script test's name: test('a shop links to its page', () => ...). The name is the first quoted string after test(.
    [GeneratedRegex("""\btest\(\s*['"`]([^'"`]+)['"`]""")]
    private static partial Regex ScriptTestName();

    /// <summary>The pages, and (when the site keeps a list of its functions) the functions checked against them and against the tests.</summary>
    public static async Task<(IReadOnlyList<PageRow> Pages, FunctionsResult? Functions)> AnalyzeAsync(string root, ToolConfig config)
    {
        var site = StaticPages.Load(root, config);
        var markup = ReadMarkup(root, config, site?.Files);
        var pages = DiscoverPages(markup).Concat(site?.Pages ?? []).ToList();
        var clicks = Depths(pages, markup, site?.LayoutFiles);
        var tests = ReadTests(root, config);
        var allTests = site is null ? tests : tests.Concat(StaticPages.ScriptTestRefs(site)).ToList();
        var skip = string.IsNullOrWhiteSpace(config.Crawl.SkipPattern) ? null : new Regex(config.Crawl.SkipPattern, RegexOptions.IgnoreCase);
        var smoke = PageSmoke.Read(root, config);
        var rows = pages.Select(p => WithSmoke(RowFor(p, clicks, allTests, skip, config), smoke)).OrderBy(r => r.Area, StringComparer.Ordinal).ThenBy(r => r.Route, StringComparer.Ordinal).ToList();
        var registry = FeatureRegistryFile.Load(root, config.Features);
        if (registry is null)
        {
            return (rows, null);
        }

        var resolved = FeatureFunctions.Resolve(registry, rows, FeatureFunctions.IndexTests(tests));
        return (rows, await WithDetailsAsync(root, config, registry, resolved, pages, markup));
    }

    // What is behind each function: what its pages ask for and how that is cached, how often its source changed lately, which docs mention it, whether it touches roles or payments.
    private static async Task<FunctionsResult> WithDetailsAsync(string root, ToolConfig config, FeatureRegistryFile registry, FunctionsResult resolved, IReadOnlyList<PageInfo> pages, IReadOnlyDictionary<string, string> markup)
    {
        var index = new FeatureDetails.MarkupIndex(markup, ComponentsByStem(markup));
        var sources = new FeatureDetails.DetailSources(
            FeatureDetails.ReadClasses(root, config.Features),
            await FeatureDetails.ReadChangesAsync(root, config.Features?.ChurnDays ?? 90),
            FeatureDetails.ReadDocs(root, config.Features),
            config.Release?.SensitivePaths ?? []);
        var corpus = string.Join(Environment.NewLine, markup.Values);
        var byId = registry.Functions.ToDictionary(f => f.Id, f => f);
        var rows = resolved.Functions.Select(r => r with { Details = FeatureDetails.For(byId[r.Id], pages, index, sources, corpus) }).ToList();
        return resolved with { Functions = rows };
    }

    private static PageRow WithSmoke(PageRow row, IReadOnlyDictionary<string, PageSmokeOutcome> smoke) =>
        smoke.TryGetValue(row.Route, out var found) ? row with { Smoke = found.Outcome, SmokeMilliseconds = found.Milliseconds, SmokeProblems = found.Problems } : row with { Smoke = "not run" };

    private static PageRow RowFor(PageInfo page, Dictionary<string, (int Clicks, string Via)> clicks, IReadOnlyList<(string Project, string File, string Text)> tests, Regex? skip, ToolConfig config)
    {
        clicks.TryGetValue(page.Route, out var reached);
        var signedIn = config.Features?.SignedInPrefixes.Any(p => page.Route.StartsWith(p, StringComparison.OrdinalIgnoreCase)) == true;
        var crawled = reached != default && !page.Parameters && !signedIn && skip?.IsMatch(page.Route) != true;
        var who = page.Mapping is null ? null : StaticPages.WhoOf(page.Mapping);
        return new PageRow(page.Route, page.File, page.Area, reached == default ? null : reached.Clicks, reached == default ? null : reached.Via, page.Parameters, signedIn, crawled, TestsFor(page, tests), Who: who);
    }

    // ---- pages and their links ----

    /// <summary>
    /// One page: its route, its markup file, its area, whether the route has parameters, its name (the Razor component name or the static page's file name). A static page also names
    /// the C# file that maps it and the mapping statement, so the feature map and the selection can follow them.
    /// </summary>
    internal sealed record PageInfo(string Route, string File, string Area, bool Parameters, string Stem, string? MappedIn = null, string? Mapping = null);

    internal static List<PageInfo> DiscoverPages(IReadOnlyDictionary<string, string> markup)
    {
        var pages = new List<PageInfo>();
        foreach (var (file, text) in markup.Where(m => m.Key.EndsWith(".razor", StringComparison.Ordinal)))
        {
            foreach (Match match in PageDirective().Matches(text))
            {
                var route = match.Groups[1].Value;
                pages.Add(new PageInfo(route, file, AreaOf(route), route.Contains('{', StringComparison.Ordinal), Path.GetFileNameWithoutExtension(file)));
            }
        }

        return pages;
    }

    internal static string AreaOf(string route)
    {
        var first = route.Trim('/').Split('/')[0];
        return first.Length == 0 ? "home" : first.Contains('{', StringComparison.Ordinal) ? "home" : first;
    }

    /// <summary>The Razor components by file name, so a component tag can be followed to its file. Static files are not components.</summary>
    internal static Dictionary<string, string> ComponentsByStem(IReadOnlyDictionary<string, string> markup) =>
        markup.Keys.Where(f => f.EndsWith(".razor", StringComparison.Ordinal)).GroupBy(f => Path.GetFileNameWithoutExtension(f)).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    /// <summary>
    /// The markup files a file uses: a Razor file's component tags, a static file's page script or its imports (see <see cref="StaticPages.UsedBy"/>). The one answer both the
    /// feature map's links and the feature details' files are built from.
    /// </summary>
    internal static IReadOnlyList<string> UsedFiles(string file, string text, IReadOnlyDictionary<string, string> markup, IReadOnlyDictionary<string, string> byStem) =>
        file.EndsWith(".razor", StringComparison.Ordinal)
            ? ComponentTag().Matches(text).Select(m => m.Groups[1].Value).Distinct().Where(byStem.ContainsKey).Select(stem => byStem[stem]).ToList()
            : StaticPages.UsedBy(file, text, markup);

    /// <summary>The routes a file links to, directly or through the files it uses. Route parameters become <c>{}</c>.</summary>
    internal static HashSet<string> LinksOf(string file, IReadOnlyDictionary<string, string> markup, IReadOnlyDictionary<string, string> byStem, HashSet<string>? seen = null)
    {
        seen ??= [];
        var links = new HashSet<string>(StringComparer.Ordinal);
        if (!seen.Add(file) || !markup.TryGetValue(file, out var text))
        {
            return links;
        }

        links.UnionWith(LinkTargetsOf(file, text).Select(Normalize));
        foreach (var used in UsedFiles(file, text, markup, byStem))
        {
            links.UnionWith(LinksOf(used, markup, byStem, seen));
        }

        return links;
    }

    // A Razor file's links are its href and NavigateTo values; a static file's are the root-relative addresses in its markup and script.
    private static IEnumerable<string> LinkTargetsOf(string file, string text) =>
        file.EndsWith(".razor", StringComparison.Ordinal) ? LinkTarget().Matches(text).Select(m => m.Groups[1].Value) : StaticPages.LinkTargets(text);

    internal static string Normalize(string path) =>
        "/" + string.Join('/', path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(s => s.StartsWith('@') || s.Contains('{', StringComparison.Ordinal) ? "{}" : s));

    /// <summary>Does a link (with <c>{}</c> where a value goes) lead to this page's route template?</summary>
    internal static bool Leads(string link, string route)
    {
        var a = link.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var b = route.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return a.Length == b.Length && a.Zip(b).All(p => p.First == "{}" || p.Second.StartsWith('{') || string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Clicks from the home page to each page, by breadth-first search over the links, with the page the shortest path comes through. Pages sharing an address
    /// (home and home-mine) pool their links. <paramref name="shared"/> are the layout files every static page is drawn inside.
    /// </summary>
    internal static Dictionary<string, (int Clicks, string Via)> Depths(IReadOnlyList<PageInfo> pages, IReadOnlyDictionary<string, string> markup, IReadOnlyList<string>? shared = null)
    {
        var byStem = ComponentsByStem(markup);
        var linksByPage = pages.GroupBy(p => p.Route).ToDictionary(g => g.Key, g => g.SelectMany(p => PageLinks(p, markup, byStem, shared ?? [])).ToHashSet(StringComparer.Ordinal));
        var depth = new Dictionary<string, (int, string)>(StringComparer.Ordinal);
        if (!linksByPage.ContainsKey("/"))
        {
            return depth;
        }

        depth["/"] = (0, "-");
        var queue = new Queue<string>(["/"]);
        while (queue.Count > 0)
        {
            var from = queue.Dequeue();
            foreach (var target in pages.Select(p => p.Route).Distinct().Where(r => !depth.ContainsKey(r) && linksByPage[from].Any(l => Leads(l, r))))
            {
                depth[target] = (depth[from].Item1 + 1, from);
                queue.Enqueue(target);
            }
        }

        return depth.ToDictionary(d => d.Key, d => (d.Value.Item1, d.Value.Item2), StringComparer.Ordinal);
    }

    private static HashSet<string> PageLinks(PageInfo page, IReadOnlyDictionary<string, string> markup, IReadOnlyDictionary<string, string> byStem, IReadOnlyList<string> shared)
    {
        var links = LinksOf(page.File, markup, byStem);
        if (page.File.EndsWith(".html", StringComparison.Ordinal))
        {
            foreach (var file in shared)
            {
                links.UnionWith(LinksOf(file, markup, byStem));
            }

            return links;
        }

        var layout = LayoutDirective().Match(markup[page.File]) is { Success: true } m ? m.Groups[1].Value : "MainLayout";
        if (byStem.TryGetValue(layout, out var layoutFile))
        {
            links.UnionWith(LinksOf(layoutFile, markup, byStem));
        }

        return links;
    }

    // ---- tests that mention a page ----

    private static List<TestRef> TestsFor(PageInfo page, IReadOnlyList<(string Project, string File, string Text)> tests)
    {
        var isStatic = page.File.EndsWith(".html", StringComparison.Ordinal);
        var found = new List<TestRef>();
        foreach (var (project, file, text) in tests)
        {
            if (!isStatic && LayerOf(project, file) == "script")
            {
                continue;
            }

            var offsets = isStatic ? NamedOffsets(page.Route, text) : RazorOffsets(page, text);
            found.AddRange(offsets.Select(o => new TestRef(project, file, MethodAt(text, file, o), LayerOf(project, file))).Distinct());
            if (isStatic && file.EndsWith(".ts", StringComparison.Ordinal) && ImportsPage(page, text))
            {
                found.AddRange(ScriptTestName().Matches(text).Select(m => new TestRef(project, file, m.Groups[1].Value, "script")));
            }
        }

        return found.Distinct().ToList();
    }

    // A Razor page is named by its route in quotes, and by its component in a tag or typeof or Render.
    private static IEnumerable<int> RazorOffsets(PageInfo page, string text)
    {
        var literal = page.Route.Contains('{', StringComparison.Ordinal) ? "\"" + page.Route[..page.Route.IndexOf('{', StringComparison.Ordinal)] : "\"" + page.Route + "\"";
        var component = new Regex(@"(?:<|typeof\()" + Regex.Escape(page.Stem) + @"[>)]|\bRender<" + Regex.Escape(page.Stem) + ">");
        return IndexesOf(text, literal).Concat(component.Matches(text).Select(m => m.Index)).Distinct();
    }

    // A static page's address as a test writes it, in any quote: the part before a route parameter (so "/shops/{Id}" matches "/shops/"), and for a fixed
    // address also the address followed by /data, the page's data.
    private static IEnumerable<int> NamedOffsets(string route, string text)
    {
        var brace = route.IndexOf('{', StringComparison.Ordinal);
        var head = brace < 0 ? route : route[..brace];
        var needles = new List<string>();
        foreach (var quote in new[] { "\"", "'", "`" })
        {
            needles.Add(quote + head + (brace < 0 ? quote : string.Empty));
            if (brace < 0)
            {
                needles.Add(quote + route + "/data" + quote);
            }
        }

        return needles.SelectMany(n => IndexesOf(text, n)).Distinct();
    }

    // A script test imports its page's script: "../pages/shops.ts". The folder is the page file's own folder, so the match is the same whatever the folder is called.
    private static bool ImportsPage(PageInfo page, string text)
    {
        var folder = page.File.Split('/')[^2];
        return Regex.IsMatch(text, "/" + Regex.Escape(folder) + "/" + Regex.Escape(page.Stem) + @"\.ts['""]");
    }

    private static IEnumerable<int> IndexesOf(string text, string needle)
    {
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            yield return i;
        }
    }

    // The test that holds an offset: the last C# test method, or the last script test, before it.
    private static string MethodAt(string text, string file, int offset)
    {
        var names = file.EndsWith(".ts", StringComparison.Ordinal) ? ScriptTestName().Matches(text[..offset]) : TestMethod().Matches(text[..offset]);
        var last = names.LastOrDefault();
        return last?.Groups[1].Value ?? "(class)";
    }

    internal static string LayerOf(string project, string file) =>
        project.Contains("Browser", StringComparison.OrdinalIgnoreCase) ? "browser"
            : file.EndsWith(".ts", StringComparison.Ordinal) ? "script"
            : file.Contains("/Components/", StringComparison.Ordinal) ? "component"
            : "unit/web";

    // ---- reading the source ----

    /// <summary>The markup of the site: its Razor files, and the static files the caller already read (none for an app without the setting).</summary>
    internal static Dictionary<string, string> ReadMarkup(string root, ToolConfig config, IReadOnlyDictionary<string, string>? staticFiles = null)
    {
        var markup = Files(root, config.SourceFolders, "*.razor", config).ToDictionary(f => f.Relative, f => File.ReadAllText(f.Path), StringComparer.Ordinal);
        foreach (var (file, text) in staticFiles ?? new Dictionary<string, string>(StringComparer.Ordinal))
        {
            markup[file] = text;
        }

        return markup;
    }

    internal static List<(string Project, string File, string Text)> ReadTests(string root, ToolConfig config) =>
        Files(root, config.TestFolders, "*.cs", config).Select(f => (ProjectOf(f.Relative), f.Relative, File.ReadAllText(f.Path))).ToList();

    private static string ProjectOf(string relative)
    {
        var parts = relative.Split('/');
        return parts.Length > 1 ? parts[1] : parts[0];
    }

    internal static IEnumerable<(string Path, string Relative)> Files(string root, string[] folders, string pattern, ToolConfig config)
    {
        foreach (var folder in folders.Select(f => Path.Combine(root, f)).Where(Directory.Exists))
        {
            foreach (var path in Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (!relative.Contains("/obj/", StringComparison.Ordinal) && !relative.Contains("/bin/", StringComparison.Ordinal) && !config.Skipped.Any(s => ("/" + relative).Contains(s, StringComparison.Ordinal)))
                {
                    yield return (path, relative);
                }
            }
        }
    }

    // ---- the page ----

    private static readonly JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string Render(string title, IReadOnlyList<PageRow> rows, FunctionsResult? functions = null)
    {
        var json = JsonSerializer.Serialize(new { generated = DateTime.Now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), pages = rows, functions = functions?.Functions, unassignedPages = functions?.UnassignedPages, unknownRoutes = functions?.UnknownRoutes.Select(u => new { u.Function, u.Route }), unmappedTests = functions?.Unmapped }, CamelCase).Replace("<", "\\u003c", StringComparison.Ordinal);
        return FeatureMapPage.Template.Replace("/*DATA*/", json, StringComparison.Ordinal).Replace("/*TITLE*/", System.Net.WebUtility.HtmlEncode(title), StringComparison.Ordinal);
    }

    public static async Task<string> WriteAsync(string root, ToolConfig config)
    {
        var path = Path.Combine(Repo.OutputRoot(root), "reports", "feature-map.html");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var (pages, functions) = await AnalyzeAsync(root, config);
        File.WriteAllText(path, Render(config.Title(root), pages, functions));
        return path;
    }
}
