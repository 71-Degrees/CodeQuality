/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CodeQuality.Common;

namespace CodeQuality.Quality;

/// <summary>What the generator drafted: the functions, the pages set aside as "not a function", and how many pages were already covered by a hand-written entry.</summary>
internal sealed record GeneratedFeatures(IReadOnlyList<FeatureFunction> Functions, IReadOnlyList<string> NotFunctions, int AlreadyCovered);

/// <summary>
/// <c>quality features --generate</c>: drafts <c>quality/features.json</c> from the code alone - no tokens. A function per page group (the pages under one route prefix; a big prefix splits to a page each) named from the
/// page title, who may use it from the <c>[Authorize]</c> attribute, its steps from the real link text on the click path from the home page and the labels and buttons on the page, its tests from the test classes that
/// mention the page. Entries are marked <c>generated</c> so the dashboard can say how much of the list nobody has reviewed. A list that already exists is never rewritten (it has comments and hand-written wording):
/// the drafts for pages it does not cover go to <c>reports/features-proposed.json</c> to copy from.
/// </summary>
internal static partial class FeatureGenerator
{
    private const int LargestGroup = 4;
    private const int MostFormSteps = 4;
    private const int MostTests = 4;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex("""<PageTitle>(.*?)</PageTitle>""", RegexOptions.Singleline)]
    private static partial Regex Title();

    [GeneratedRegex("""<title>(.*?)</title>""", RegexOptions.Singleline)]
    private static partial Regex HtmlTitle();

    [GeneratedRegex("""<h1[^>]*>(.*?)</h1>""", RegexOptions.Singleline)]
    private static partial Regex Heading();

    [GeneratedRegex("""<label\b[^>]*>(.*?)</label>""", RegexOptions.Singleline)]
    private static partial Regex Label();

    [GeneratedRegex("""<button\b[^>]*>(.*?)</button>""", RegexOptions.Singleline)]
    private static partial Regex Button();

    [GeneratedRegex("""@attribute\s+\[Authorize(?:\((?<args>[^)]*)\))?\]""")]
    private static partial Regex Authorize();

    [GeneratedRegex("""<[^>]+>|@\(?[\w.\[\]]+\)?""")]
    private static partial Regex Markup();

    [GeneratedRegex(@"\$\{[^}]*\}")]
    private static partial Regex Interpolation();

    [GeneratedRegex("""^/(error|not-?found|404)\b|/(denied|forbidden)$""", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorRoute();

    internal static async Task<GeneratedFeatures> DraftAsync(string root, ToolConfig config)
    {
        var (rows, _) = await FeatureMap.AnalyzeAsync(root, config);
        var site = StaticPages.Load(root, config);
        var markup = FeatureMap.ReadMarkup(root, config, site?.Files);
        var testSources = FeatureMap.ReadTests(root, config);
        var classes = FeatureFunctions.IndexTests(testSources);
        var existing = FeatureRegistryFile.Load(root, config.Features);
        var covered = new HashSet<string>(existing?.Functions.SelectMany(f => f.Routes).Concat(existing.NotFunctions) ?? [], StringComparer.OrdinalIgnoreCase);
        var notFunctions = rows.Select(r => r.Route).Where(r => ErrorRoute().IsMatch(r) && !covered.Contains(r)).Distinct().ToList();
        var todo = rows.Where(r => !covered.Contains(r.Route) && !notFunctions.Contains(r.Route)).ToList();
        var byRoute = rows.GroupBy(r => r.Route).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var context = new DraftContext(byRoute, markup, classes, testSources.ToDictionary(t => t.File, t => t.Text, StringComparer.Ordinal));
        var ids = new HashSet<string>(existing?.Functions.Select(f => f.Id) ?? [], StringComparer.Ordinal);
        var functions = Groups(todo).Select(group => Draft(group, context, ids)).ToList();
        return new GeneratedFeatures(functions, notFunctions, rows.Count - todo.Count - notFunctions.Count);
    }

    /// <summary>Writes quality/features.json when there is none; otherwise the drafts for uncovered pages go to reports/features-proposed.json. Returns the file written.</summary>
    internal static async Task<(string Path, bool Proposed, GeneratedFeatures Drafted)> WriteAsync(string root, ToolConfig config)
    {
        var drafted = await DraftAsync(root, config);
        var registryPath = Path.Combine(root, config.Features?.Registry ?? "quality/features.json");
        var proposed = File.Exists(registryPath);
        var path = proposed ? Path.Combine(Repo.OutputRoot(root), "reports", "features-proposed.json") : registryPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var body = JsonSerializer.Serialize(new FeatureRegistryFile { NotFunctions = [.. drafted.NotFunctions], Functions = [.. drafted.Functions] }, Json);
        await File.WriteAllTextAsync(path, body + Environment.NewLine);
        return (path, proposed, drafted);
    }

    private sealed record DraftContext(IReadOnlyDictionary<string, PageRow> Rows, IReadOnlyDictionary<string, string> Markup, IReadOnlyList<TestClassInfo> Classes, IReadOnlyDictionary<string, string> TestText);

    /// <summary>Pages under one route prefix are one function while they number no more than the largest group; a bigger prefix gets a function per page.</summary>
    private static IEnumerable<List<PageRow>> Groups(IEnumerable<PageRow> pages)
    {
        foreach (var group in pages.GroupBy(p => p.Route.Trim('/').Split('/')[0].ToLowerInvariant()))
        {
            var members = group.OrderBy(p => p.Clicks ?? int.MaxValue).ThenBy(p => p.Route.Length).ToList();
            if (members.Count <= LargestGroup)
            {
                yield return members;
                continue;
            }

            // Two @page lines on one file are one page reached by two addresses.
            foreach (var sameFile in members.GroupBy(p => p.File))
            {
                yield return [.. sameFile];
            }
        }
    }

    private static FeatureFunction Draft(List<PageRow> group, DraftContext context, HashSet<string> ids)
    {
        var lead = group[0];
        var text = PageText(lead, context);
        var name = NameOf(lead, text);
        return new FeatureFunction
        {
            Id = UniqueId(Slug(group.Count > 1 || lead.Route == "/" ? name : lead.Route), ids),
            Name = name,
            Area = lead.Area,
            Who = WhoOf(lead, text),
            Steps = StepsFor(lead, text, context),
            Routes = [.. group.Select(p => p.Route)],
            Tests = TestsFor(group, context),
            Notes = "Drafted from the code (page title, link text, form labels): check the name, the steps and who may do it.",
            Generated = true,
        };
    }

    /// <summary>
    /// The test classes that mention the group's pages, those named for the page's words first ("AccountFlowTests" for /account/login): a sign-in helper that visits the home page or the login page puts half the suite
    /// on those pages, and the first few are the ones that mean it. The home page itself is named by none, because every test passes through it.
    /// </summary>
    private static string[] TestsFor(List<PageRow> group, DraftContext context)
    {
        if (group.Any(p => p.Route == "/"))
        {
            return [];
        }

        var words = group.SelectMany(p => p.Route.Split('/', '-')).Where(w => w.Length >= 4 && !w.StartsWith('{')).Select(w => w.ToLowerInvariant()).ToList();
        var candidates = group.SelectMany(p => p.Tests).Select(t => t.File).Distinct()
            .SelectMany(file => context.Classes.Where(c => c.File == file && c.Tests.Count > 0)).DistinctBy(c => c.Name).ToList();
        var routes = group.Select(p => p.Route.Split('{')[0]).ToList();
        return [.. candidates
            .OrderByDescending(c => Mentions(context.TestText.GetValueOrDefault(c.File) ?? string.Empty, routes))
            .ThenByDescending(c => words.Any(w => c.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Take(MostTests).Select(c => c.Name)];
    }

    /// <summary>How often a test file names the pages: a class that is about them says their address again and again, one that merely passes through says it once.</summary>
    private static int Mentions(string text, IReadOnlyList<string> routes) => routes.Sum(r => Regex.Count(text, "\"" + Regex.Escape(r)));

    /// <summary>A page's text for its name, steps and who: its markup, and for a static page the script beside it (its templates hold the labels and links).</summary>
    private static string PageText(PageRow page, DraftContext context)
    {
        var markup = context.Markup.GetValueOrDefault(page.File) ?? string.Empty;
        var scripts = StaticPages.UsedBy(page.File, markup, context.Markup).Select(f => context.Markup[f]);
        return string.Join(Environment.NewLine, [markup, .. scripts]);
    }

    private static string NameOf(PageRow page, string text)
    {
        if (page.Route == "/")
        {
            return "The home page";
        }

        // A static page names itself in <title>; a Razor page in <PageTitle>, since an svg inside it has a <title> of its own.
        var titled = page.File.EndsWith(".html", StringComparison.Ordinal) ? HtmlTitle() : Title();
        var candidates = new[] { titled.Match(text), Heading().Match(text) }.Where(m => m.Success).Select(m => Tidy(Plain(m.Groups[1].Value)));
        // A page that shows "Not found" for a missing item is not named for that.
        return candidates.FirstOrDefault(c => c.Length > 0 && !c.AsSpan().ContainsAny("{}$\"") && !c.Equals("Not found", StringComparison.OrdinalIgnoreCase)) ?? Humanise(Path.GetFileNameWithoutExtension(page.File));
    }

    /// <summary>A title like "Strands - MyWave" is "Strands"; one that starts with the site name's dash is nothing.</summary>
    private static string Tidy(string title)
    {
        var dash = title.IndexOf(" - ", StringComparison.Ordinal);
        return (dash > 0 ? title[..dash] : title).TrimStart('-', ' ');
    }

    private static string WhoOf(PageRow page, string text)
    {
        // A static page's who comes from its mapping (the C# that serves it); a Razor page's from its [Authorize] attribute.
        if (page.Who is { } given)
        {
            return given;
        }

        if (Authorize().Match(text) is not { Success: true } auth)
        {
            return page.SignedIn ? "Signed-in member" : "Anyone";
        }

        return auth.Groups["args"].Value.Contains("Admin", StringComparison.OrdinalIgnoreCase) ? "Admin" : "Signed-in member";
    }

    /// <summary>The clicks from the home page (the real link text on each page on the way) and then what the page itself asks for: its labelled fields and its button.</summary>
    private static string[] StepsFor(PageRow page, string text, DraftContext context)
    {
        var steps = new List<string>();
        foreach (var hop in PathTo(page, context))
        {
            steps.Add(hop);
        }

        steps.AddRange(Label().Matches(text).Select(m => Plain(m.Groups[1].Value)).Where(Usable).Distinct().Take(MostFormSteps - 1).Select(l => "Type " + l));
        // The button that sends the form, not the first one on the page (a dialog's "Close" comes first).
        var submit = Button().Matches(text).Where(m => m.Value.Contains("submit", StringComparison.OrdinalIgnoreCase)).Select(m => Plain(m.Groups[1].Value)).FirstOrDefault(Usable);
        if (submit is not null)
        {
            steps.Add("Click " + submit);
        }

        return [.. steps];
    }

    private static IEnumerable<string> PathTo(PageRow page, DraftContext context)
    {
        var hops = new List<string>();
        var current = page;
        while (current.Via is { Length: > 0 } via && via != "-" && hops.Count < 6 && context.Rows.TryGetValue(via, out var parent))
        {
            hops.Insert(0, "Click " + LinkText(context, parent.File, current.Route));
            current = parent;
        }

        return hops;
    }

    /// <summary>The words on the link to <paramref name="route"/>: from the page that links to it, else from the layout or a component that does (the nav menu), else a plain description.</summary>
    private static string LinkText(DraftContext context, string parentFile, string route)
    {
        // A route with a parameter ("/chronicle/{Slug}") is linked as "/chronicle/@x.Slug": match on what comes before the first brace.
        // Links are written with or without the leading slash, and may carry a query or fragment.
        var bare = route.TrimStart('/');
        var brace = bare.IndexOf('{', StringComparison.Ordinal);
        // The address may open a C# interpolation ("@($"account/register?returnUrl=...")"), so it is matched as the start of the value and must end there (a quote, a query, a fragment or an interpolation).
        var target = "\"(?:@\\(\\$\")?/?" + (brace < 0 ? Regex.Escape(bare) + "(?=[\"?#{])" : Regex.Escape(bare[..brace]));
        var link = new Regex("<(?:a|NavLink)\\b[^>]*href\\s*=\\s*" + target + "[^>]*>(.*?)</(?:a|NavLink)>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        var sources = context.Markup.Where(f => f.Key == parentFile).Concat(context.Markup.Where(f => f.Key != parentFile)).Select(f => f.Value);
        var text = sources.SelectMany(s => link.Matches(s).Select(m => Plain(m.Groups[1].Value))).FirstOrDefault(Usable);
        return text ?? "the link to " + route;
    }

    /// <summary>Words a person could look for: not empty, not long, and not what is left of a count like "All (@n)".</summary>
    private static bool Usable(string text) => text.Length is > 0 and <= 40 && !text.Contains("()", StringComparison.Ordinal);

    // A "${...}" is a value a script fills in at run time: it is no words a person reads, so it goes as the tags do.
    private static string Plain(string markup) => Regex.Replace(Markup().Replace(Interpolation().Replace(markup, " "), " "), @"\s+", " ").Trim();

    private static string Humanise(string stem) => Regex.Replace(stem, "(?<=[a-z])(?=[A-Z])", " ").Trim();

    private static string Slug(string text) => Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-') is { Length: > 0 } slug ? slug : "home";

    private static string UniqueId(string slug, HashSet<string> taken)
    {
        var id = slug;
        for (var n = 2; !taken.Add(id); n++)
        {
            id = $"{slug}-{n}";
        }

        return id;
    }
}
