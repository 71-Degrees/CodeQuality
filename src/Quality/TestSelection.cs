/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using System.Text.RegularExpressions;
using CodeQuality.Common;

namespace CodeQuality.Quality;

/// <summary>The tests worth running for a change: per test project, the test classes to run; and the changed files no test mentions at all.</summary>
internal sealed record TestPlan(IReadOnlyDictionary<string, IReadOnlyList<string>> ClassesByProject, IReadOnlyList<string> NotMentioned)
{
    /// <summary>The functions of the site the change touches (when the site lists its functions): what a person would walk to see the change work.</summary>
    public IReadOnlyList<FeatureFunction> Functions { get; init; } = [];

    /// <summary>Why each selected test class was selected (class name -> the first reason found), so a selection that looks too big can be read instead of guessed at.</summary>
    public IReadOnlyDictionary<string, string> Why { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// A fast guess at which tests a change can break, by name: the types a changed file declares (and a Razor page's own name) are looked for in the test projects' source, and every test
/// class in a file that mentions one is selected; a changed test file selects its own classes. It is a shortcut for small iterations, not a proof - a test that reaches the code only
/// through the running app is not found by name - so the full suite remains the gate before a push.
/// </summary>
internal static partial class TestSelection
{
    /// <summary>Names shorter than this are too common to mean anything when found in a test (Id, Url, Map).</summary>
    private const int MinNameLength = 4;

    /// <summary>The shortest fixed start of a static page's route that a test may be matched on ("/shops" yes, "/{x}" no).</summary>
    private const int MinFixedRoute = 3;

    // The word after the keyword is not always a name: "where T : class where U : ..." and "record struct Point".
    [GeneratedRegex(@"\b(?:class|record|struct|interface|enum)\s+(?!(?:where|class|struct)\b)(?<name>[A-Za-z_]\w*)")]
    private static partial Regex Declaration();

    // Comments and literals, found left to right so a quote inside a comment or a slash pair inside a string is not mistaken for the start of the other. Words in them ("a class that ...") are not declarations.
    [GeneratedRegex(@"""""""[\s\S]*?""""""|@""(?:[^""]|"""")*""|\$?""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])'|/\*[\s\S]*?\*/|//[^\n]*|@\*[\s\S]*?\*@|<!--[\s\S]*?-->")]
    private static partial Regex CommentsAndLiterals();

    /// <summary>The code of a file with its comments and literals blanked; of a Razor file, only its <c>@code</c> block (the markup is prose and tags, and "a class of its own" there is not a class).</summary>
    internal static string CodeOnly(string relativePath, string text)
    {
        var stripped = CommentsAndLiterals().Replace(text, " ");
        if (!relativePath.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
        {
            return stripped;
        }

        var at = stripped.IndexOf("@code", StringComparison.Ordinal);
        return at < 0 ? string.Empty : stripped[at..];
    }

    /// <summary>The type names a C# or Razor file declares; a Razor page or component is also known by its file name. Client markup and script declare none: their pages are found by address.</summary>
    internal static IReadOnlyList<string> DeclaredNames(string relativePath, string text)
    {
        if (relativePath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || relativePath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var names = Declaration().Matches(CodeOnly(relativePath, text)).Select(m => m.Groups["name"].Value).ToList();
        if (relativePath.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
        {
            names.Add(Path.GetFileNameWithoutExtension(relativePath));
        }

        return names.Where(n => n.Length >= MinNameLength).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Test classes among a file's declarations: those in a file that holds at least one test (a [Fact], [Theory] or the site's own variants such as [BrowserFact]).</summary>
    internal static IReadOnlyList<string> TestClasses(string text)
    {
        var code = CommentsAndLiterals().Replace(text, " ");
        return Regex.IsMatch(code, @"\[(?:\w+\.)?\w*(?:Fact|Theory)\b")
            ? Declaration().Matches(code).Select(m => m.Groups["name"].Value).Distinct(StringComparer.Ordinal).ToList()
            : [];
    }

    [GeneratedRegex(@"@page\s+""(?<route>/[^""{]*)")]
    private static partial Regex PageDirective();

    /// <summary>
    /// For a changed Razor component or page: the routes of the pages that show it (the page itself if it has an <c>@page</c>, else the pages that use it as a tag, up to a few levels
    /// up). A test that requests one of those addresses exercises the change even though it never names the component - the usual shape of tests that host the real app.
    /// Routes shorter than 3 characters (the home page) would match nearly anything and are left out.
    /// </summary>
    internal static IReadOnlyList<string> RoutesShowing(string root, IReadOnlyList<string> sourceFolders, string changedRazor)
    {
        var razor = sourceFolders.Select(f => Path.Combine(root, f)).Where(Directory.Exists)
            .SelectMany(f => Directory.EnumerateFiles(f, "*.razor", SearchOption.AllDirectories))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToDictionary(p => p, File.ReadAllText);
        var routes = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<(string Name, int Depth)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileNameWithoutExtension(changedRazor) };
        pending.Enqueue((Path.GetFileNameWithoutExtension(changedRazor), 0));
        foreach (var own in razor.Where(r => Path.GetFullPath(r.Key).EndsWith(changedRazor.Replace('/', Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)))
        {
            AddRoutes(own.Value, routes);
        }

        while (pending.Count > 0)
        {
            var (name, depth) = pending.Dequeue();
            foreach (var (path, text) in razor.Where(r => Regex.IsMatch(r.Value, $@"<{Regex.Escape(name)}[\s/>]")))
            {
                var user = Path.GetFileNameWithoutExtension(path);
                AddRoutes(text, routes);
                if (depth < 3 && seen.Add(user))
                {
                    pending.Enqueue((user, depth + 1));
                }
            }
        }

        return routes.Where(r => r.Length >= 3).OrderBy(r => r, StringComparer.Ordinal).ToList();
    }

    private static void AddRoutes(string razorText, ISet<string> routes)
    {
        foreach (Match match in PageDirective().Matches(razorText))
        {
            routes.Add(match.Groups["route"].Value.TrimEnd('/'));
        }
    }

    /// <summary>Names every web test mentions because it hosts the app (<c>WebApplicationFactory&lt;Program&gt;</c>): found in a test they say nothing about what it covers.</summary>
    private static readonly HashSet<string> Ubiquitous = new(["Program"], StringComparer.Ordinal);

    /// <summary>
    /// The tests for a change, chosen by what the change is about rather than by who happens to mention it. A changed page or component stands for the addresses it draws and a changed C# file for the addresses it
    /// names; the site's function list says which function owns each and which test classes are about it. Types a changed C# file declares still select the tests that name them (unit tests), but a test that only
    /// passes through a page on its way somewhere else (every flow test signs in) is not selected for it. A file that reaches no function and no test is listed, not run for.
    /// </summary>
    internal static TestPlan PlanByFunction(string root, IReadOnlyList<ChangedSource> changed, IReadOnlyList<string> testProjects, IReadOnlyList<string> sourceFolders, FeatureRegistryFile registry, StaticSite? site)
    {
        var wanted = changed.Where(c => !c.IsTest).Select(c => (c.Relative, Text: File.ReadAllText(Path.Combine(root, c.Relative)))).ToList();
        var touched = new List<FeatureFunction>();
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var addressesByFile = wanted.ToDictionary(w => w.Relative, w => AddressesOf(root, sourceFolders, site, w.Relative, w.Text));
        foreach (var (file, addresses) in addressesByFile)
        {
            var owners = FunctionSelection.Owning(registry, addresses, exactFirst: site is not null);
            touched.AddRange(owners);
            if (owners.Any(o => o.Tests.Length > 0))
            {
                reached.Add(file);
            }
        }

        var context = new FunctionContext(
            wanted.Where(w => w.Relative.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .Select(w => (w.Relative, Names: DeclaredNames(w.Relative, w.Text).Where(n => !Ubiquitous.Contains(n)).ToList())).ToList(),
            touched.SelectMany(f => f.Tests).Select(t => t.Split('.')[0]).ToHashSet(StringComparer.Ordinal),
            StaticPageSelection.ScriptClasses(site, changed),
            changed.Where(c => c.IsTest).Select(c => Path.GetFullPath(Path.Combine(root, c.Relative))).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var selection = SelectAcross(testProjects, (path, text, tests) => PickByFunction(path, text, tests, context));
        reached.UnionWith(selection.Hits);
        if (selection.RanScript && site is not null)
        {
            reached.UnionWith(StaticPageSelection.ChangedInFolder(site, changed));
        }

        return new TestPlan(selection.ByProject, wanted.Select(w => w.Relative).Where(f => !reached.Contains(f)).ToList())
        {
            Functions = touched.DistinctBy(f => f.Id).ToList(),
            Why = selection.Why,
        };
    }

    /// <summary>The addresses a changed file stands for: a page its own and the pages that show it (the home page counts), a C# file the routes it names; a static page's files and the pages they draw when a site has static pages.</summary>
    private static IReadOnlyList<string> AddressesOf(string root, IReadOnlyList<string> sourceFolders, StaticSite? site, string relative, string text)
    {
        if (site is not null && StaticPages.InFolder(site.Settings, relative))
        {
            return StaticPageSelection.AddressesFor(site, relative, text);
        }

        if (!relative.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
        {
            var named = FunctionSelection.RoutesNamed(text);
            return site is null ? named : [.. named.Concat(StaticPageSelection.AddressesFor(site, relative, text)).Distinct(StringComparer.Ordinal)];
        }

        var own = PageDirective().Matches(text).Select(m => m.Groups["route"].Value.TrimEnd('/')).Select(r => r.Length == 0 ? "/" : r);
        return [.. own.Concat(RoutesShowing(root, sourceFolders, relative)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The tests for a change. With the site's function list (and the source folders) it is <see cref="PlanByFunction"/>; without it, a test is picked when it names a type the change declares
    /// or a route the change shows. A static page's address is matched by its fixed start when it has a parameter, so a test naming "/shops/5" finds "/shops/{shopId}/manage".
    /// </summary>
    internal static TestPlan Plan(string root, IReadOnlyList<ChangedSource> changed, IReadOnlyList<string> testProjects, IReadOnlyList<string>? sourceFolders = null, FeatureRegistryFile? registry = null, StaticSite? site = null)
    {
        if (registry is not null && sourceFolders is not null)
        {
            return PlanByFunction(root, changed, testProjects, sourceFolders, registry, site);
        }

        var context = new NameContext(
            changed.Where(c => !c.IsTest).Select(c => WantedOf(root, c, sourceFolders, site)).ToList(),
            StaticPageSelection.ScriptClasses(site, changed),
            changed.Where(c => c.IsTest).Select(c => Path.GetFullPath(Path.Combine(root, c.Relative))).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var selection = SelectAcross(testProjects, (path, text, tests) => PickByName(path, text, tests, context));
        if (selection.RanScript && site is not null)
        {
            selection.Hits.UnionWith(StaticPageSelection.ChangedInFolder(site, changed));
        }

        return new TestPlan(selection.ByProject, context.Wanted.Select(w => w.Relative).Where(f => !selection.Hits.Contains(f)).ToList());
    }

    /// <summary>The per-file rule of the function plan: a test file is picked when it names a type a change declares, a function of the site names it, or it runs the script tests, or it was edited.</summary>
    private static FilePick? PickByFunction(string path, string text, IReadOnlyList<string> tests, FunctionContext context)
    {
        var direct = context.Names.Select(n => (n.Relative, Hit: n.Names.FirstOrDefault(name => Mentions(text, name)))).Where(n => n.Hit is not null).ToList();
        var byFunction = tests.FirstOrDefault(context.FunctionTests.Contains);
        var script = tests.Any(context.Scripts.Contains);
        var edited = context.ChangedTests.Contains(Path.GetFullPath(path));
        if (direct.Count == 0 && byFunction is null && !script && !edited)
        {
            return null;
        }

        var reason = direct.Count > 0 ? $"mentions {direct[0].Hit} (from {Path.GetFileName(direct[0].Relative)})"
            : byFunction is not null ? $"named by a function of the site ({byFunction})"
            : script ? "runs the script tests"
            : "the test file itself changed";
        return new FilePick(direct.Select(d => d.Relative).ToList(), script, reason);
    }

    /// <summary>The per-file rule without a function list: a test file is picked when it names a type a change declares, a route it shows, a static page's address, or runs the script tests, or it was edited.</summary>
    private static FilePick? PickByName(string path, string text, IReadOnlyList<string> tests, NameContext context)
    {
        var hits = context.Wanted.Where(w => Matches(text, w)).Select(w => w.Relative).ToList();
        var script = tests.Any(context.Scripts.Contains);
        if (hits.Count == 0 && !script && !context.ChangedTests.Contains(Path.GetFullPath(path)))
        {
            return null;
        }

        return new FilePick(hits, script, hits.Count > 0 ? "names something in a changed file" : script ? "runs the script tests" : "the test file itself changed");
    }

    private static bool Matches(string text, (string Relative, List<string> Names, List<string> Routes, List<string> Static) wanted) =>
        wanted.Names.Any(name => Mentions(text, name))
        || wanted.Routes.Any(route => text.Contains("\"" + route, StringComparison.Ordinal))
        || wanted.Static.Any(route => FixedRouteMentioned(text, route));

    /// <summary>Runs one rule over every test file of every test project, collecting the classes it picks.</summary>
    private static Selection SelectAcross(IEnumerable<string> testProjects, Func<string, string, IReadOnlyList<string>, FilePick?> pick)
    {
        var selection = new Selection();
        foreach (var project in testProjects)
        {
            var classes = new List<string>();
            foreach (var path in TestSources(Path.GetDirectoryName(project)!))
            {
                var text = File.ReadAllText(path);
                var tests = TestClasses(text);
                var chosen = tests.Count == 0 ? null : pick(path, text, tests);
                if (chosen is null)
                {
                    continue;
                }

                classes.AddRange(tests);
                selection.Hits.UnionWith(chosen.Hits);
                selection.RanScript |= chosen.Script;
                foreach (var test in tests)
                {
                    selection.Why.TryAdd(test, chosen.Reason);
                }
            }

            if (classes.Count > 0)
            {
                selection.ByProject[project] = classes.Distinct(StringComparer.Ordinal).ToList();
            }
        }

        return selection;
    }

    /// <summary>What a changed file is matched on in the plan without a function list: the types it declares, the routes it shows (a Razor page), and a static page's addresses.</summary>
    private static (string Relative, List<string> Names, List<string> Routes, List<string> Static) WantedOf(string root, ChangedSource change, IReadOnlyList<string>? sourceFolders, StaticSite? site)
    {
        var text = File.ReadAllText(Path.Combine(root, change.Relative));
        var names = DeclaredNames(change.Relative, text).ToList();
        var routes = sourceFolders is not null && change.Relative.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)
            ? RoutesShowing(root, sourceFolders, change.Relative).ToList()
            : new List<string>();
        var statics = site is null ? new List<string>() : StaticPageSelection.AddressesFor(site, change.Relative, text).ToList();
        return (change.Relative, names, routes, statics);
    }

    /// <summary>Whether a test names a static page's address: its literal route, or for a route with a parameter its fixed start when that start is long enough to be specific.</summary>
    private static bool FixedRouteMentioned(string text, string route)
    {
        var brace = route.IndexOf('{', StringComparison.Ordinal);
        var fixedPart = brace < 0 ? route : route[..brace].TrimEnd('/');
        return fixedPart.Length >= MinFixedRoute && text.Contains("\"" + fixedPart, StringComparison.Ordinal);
    }

    /// <summary>The dotnet test filter that runs just these classes (xunit: <c>FullyQualifiedName~A|FullyQualifiedName~B</c>).</summary>
    /// <remarks>A test's full name is Namespace.Class.Method (Outer+Inner for a nested class), so the class is looked for between its separators: a helper called "Environment" must not run every test that has the word somewhere in its name.</remarks>
    internal static string Filter(IEnumerable<string> classes) => string.Join("|", classes.SelectMany(c => new[] { $"FullyQualifiedName~.{c}.", $"FullyQualifiedName~+{c}." }));

    private static bool Mentions(string text, string name) => Regex.IsMatch(text, $@"\b{Regex.Escape(name)}\b");

    private static IEnumerable<string> TestSources(string projectFolder) =>
        Directory.EnumerateFiles(projectFolder, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>What one test file contributes under a rule: the changed files it reaches, whether it runs the script tests, and why.</summary>
    private sealed record FilePick(IReadOnlyList<string> Hits, bool Script, string Reason);

    /// <summary>The accumulated result of a rule over all test projects.</summary>
    private sealed class Selection
    {
        public Dictionary<string, IReadOnlyList<string>> ByProject { get; } = new();

        public HashSet<string> Hits { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Why { get; } = new(StringComparer.Ordinal);

        public bool RanScript { get; set; }
    }

    /// <summary>The inputs of the function rule.</summary>
    private sealed record FunctionContext(
        IReadOnlyList<(string Relative, List<string> Names)> Names,
        IReadOnlySet<string> FunctionTests,
        IReadOnlySet<string> Scripts,
        IReadOnlySet<string> ChangedTests);

    /// <summary>The inputs of the rule without a function list.</summary>
    private sealed record NameContext(
        IReadOnlyList<(string Relative, List<string> Names, List<string> Routes, List<string> Static)> Wanted,
        IReadOnlySet<string> Scripts,
        IReadOnlySet<string> ChangedTests);
}
