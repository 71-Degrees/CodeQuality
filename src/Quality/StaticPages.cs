/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using System.Text.RegularExpressions;
using CodeQuality.Common;

namespace CodeQuality.Quality;

/// <summary>
/// What the feature map and the quick check know about a site's static pages: the client files (markup and scripts), the C# that maps each page to its address, the pages found,
/// the pages with no address, and the script tests. Null for an app with no <c>staticPages</c> setting.
/// </summary>
internal sealed record StaticSite(
    StaticPageSettings Settings, IReadOnlyDictionary<string, string> Files, IReadOnlyDictionary<string, string> ScriptTests,
    IReadOnlyList<FeatureMap.PageInfo> Pages, IReadOnlyList<string> Unmapped, IReadOnlyList<string> LayoutFiles);

/// <summary>
/// Finds the pages of a static-page site from the code, without running it: a C# statement that maps a page (<c>app.MapStaticPage("/shops", "shops")</c>,
/// <c>MapGet("/x", ...).WithMetadata(new StaticPageFile("x"))</c>) names its address and the page file's name; a page the code does not map plainly takes its address from the
/// settings. Links and imports are read from the files as text. Every function here is pure over text, so the tests need no site.
/// </summary>
internal static partial class StaticPages
{
    // A call that maps an address: Map, MapGet, or a Map...Page helper (MapStaticPage, MapStaffPage<A, B, C>), with any generic arguments. Other verbs (MapPost) are not pages.
    [GeneratedRegex(@"\.(?<method>Map(?:Get)?|Map\w*Page)\b(?:<[^>(;]*>)?\(")]
    private static partial Regex MappingCall();

    // The first argument: a whole string literal or a name (a constant), followed by a comma. An expression ("/x/" + path) does not match, so it is skipped.
    [GeneratedRegex(@"\G\s*(?:""(?<literal>[^""\n]*)""|(?<name>[A-Za-z_][\w.]*))\s*,")]
    private static partial Regex FirstArgument();

    // Every literal or name in the rest of a statement; a name inside a literal is part of the literal, so it is not read twice.
    [GeneratedRegex(@"(?<![\w.])(?:""(?<literal>[^""\n]*)""|(?<name>[A-Za-z_][\w.]*))")]
    private static partial Regex Token();

    [GeneratedRegex(@"\b(?:class|record|struct|interface)\s+(?:class\s+|struct\s+)?(\w+)")]
    private static partial Regex TypeName();

    // The method a mapping statement calls first: ".MapAdminPage(" gives "MapAdminPage".
    [GeneratedRegex(@"\.(\w+)\s*[<(]")]
    private static partial Regex CallName();

    // A script's imports of its own files: "import { x } from '../forms.ts'", "import '../site.ts'". A type-only import is skipped: it has no code at run time.
    [GeneratedRegex(@"^[ \t]*import\s+(?!type\s)(?:[^;'""]*?\bfrom\s*)?['""](?<spec>\.{1,2}/[^'""]+)['""]", RegexOptions.Multiline)]
    private static partial Regex ImportOf();

    // A root-relative link in markup or a script: href="/x", href: '/x' (a template or a quoted value), location.assign('/x'), location.href = '/x'. An interpolation first ("${link.href}") is not a link.
    [GeneratedRegex("""\bhref\s*[:=]\s*["'`](?<target>/[^"'`?#]*)|\blocation\.(?:assign\(|href\s*=)\s*["'`](?<target>/[^"'`?#]*)""")]
    private static partial Regex LinkOf();

    /// <summary>The site's static pages, or null when the app has no <c>staticPages</c> setting.</summary>
    internal static StaticSite? Load(string root, ToolConfig config)
    {
        var settings = config.Features?.StaticPages;
        if (settings is null)
        {
            return null;
        }

        var files = ReadFiles(root, config, settings);
        var pages = Discover(settings, files, ReadCSharp(root, config));
        var layout = settings.Layout.Select(l => FolderOf(settings) + "/" + l).Where(files.ContainsKey).ToList();
        return new StaticSite(settings, files, ReadScriptTests(root, config, settings), pages, Unmapped(settings, files, pages), layout);
    }

    /// <summary>The markup and scripts of the client folder: every .html and .ts, except the script tests and declaration files.</summary>
    internal static Dictionary<string, string> ReadFiles(string root, ToolConfig config, StaticPageSettings settings)
    {
        var tests = Under(settings, settings.Tests);
        var found = FeatureMap.Files(root, [FolderOf(settings)], "*.html", config).Concat(FeatureMap.Files(root, [FolderOf(settings)], "*.ts", config));
        return found
            .Where(f => !f.Relative.StartsWith(tests, StringComparison.Ordinal) && !f.Relative.EndsWith(".d.ts", StringComparison.Ordinal))
            .ToDictionary(f => f.Relative, f => File.ReadAllText(f.Path), StringComparer.Ordinal);
    }

    internal static Dictionary<string, string> ReadCSharp(string root, ToolConfig config) =>
        FeatureMap.Files(root, config.SourceFolders, "*.cs", config).ToDictionary(f => f.Relative, f => File.ReadAllText(f.Path), StringComparer.Ordinal);

    private static Dictionary<string, string> ReadScriptTests(string root, ToolConfig config, StaticPageSettings settings) =>
        FeatureMap.Files(root, [Under(settings, settings.Tests).TrimEnd('/')], "*.test.ts", config)
            .ToDictionary(f => f.Relative, f => File.ReadAllText(f.Path), StringComparer.Ordinal);

    // ---- where the folders are ----

    /// <summary>The client folder with forward slashes and no trailing slash, as the relative paths the scan reports.</summary>
    internal static string FolderOf(StaticPageSettings settings) => settings.Folder.Replace('\\', '/').Trim('/');

    private static string Under(StaticPageSettings settings, string sub) => FolderOf(settings) + "/" + sub.Trim('/') + "/";

    /// <summary>Whether a changed file is inside the client folder.</summary>
    internal static bool InFolder(StaticPageSettings settings, string relative) =>
        relative.StartsWith(FolderOf(settings) + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a changed file is client markup or script (the page files, shared modules, the layout, the script tests).</summary>
    internal static bool IsClientFile(StaticPageSettings settings, string relative) =>
        InFolder(settings, relative) && (relative.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".ts", StringComparison.OrdinalIgnoreCase));

    /// <summary>The page files: name (file name without .html) to the file's relative path, from the pages folder only.</summary>
    internal static Dictionary<string, string> PageFiles(StaticPageSettings settings, IReadOnlyDictionary<string, string> files)
    {
        var prefix = Under(settings, settings.Pages);
        return files.Keys
            .Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.EndsWith(".html", StringComparison.Ordinal) && !k[prefix.Length..].Contains('/'))
            .ToDictionary(k => k[prefix.Length..^5], k => k, StringComparer.Ordinal);
    }

    // ---- pages and addresses ----

    /// <summary>
    /// The pages the C# maps: one per (address, page) pair, the address with its method's prefix, the mapping statement it was found in. Then the settings' own addresses for
    /// any page no mapping names. A statement ends at its first semicolon; a plain <c>MapGet</c> of an address ending in "/data" is the data
    /// behind a page, not a page (a page helper may map such an address: "/account/data" is a page).
    /// </summary>
    internal static List<FeatureMap.PageInfo> Discover(StaticPageSettings settings, IReadOnlyDictionary<string, string> files, IReadOnlyDictionary<string, string> csharp)
    {
        var pageFiles = PageFiles(settings, files);
        var found = new List<FeatureMap.PageInfo>();
        foreach (var (file, text) in csharp)
        {
            foreach (Match call in MappingCall().Matches(text))
            {
                found.AddRange(MappingsIn(settings, pageFiles, csharp, file, text, call));
            }
        }

        found = found.DistinctBy(p => (p.Route, p.Stem)).ToList();
        foreach (var (page, address) in settings.Addresses)
        {
            if (pageFiles.TryGetValue(page, out var html) && found.TrueForAll(p => p.Stem != page))
            {
                found.Add(new FeatureMap.PageInfo(address, html, FeatureMap.AreaOf(address), address.Contains('{', StringComparison.Ordinal), page));
            }
        }

        return found;
    }

    private static IEnumerable<FeatureMap.PageInfo> MappingsIn(
        StaticPageSettings settings, IReadOnlyDictionary<string, string> pageFiles, IReadOnlyDictionary<string, string> csharp, string file, string text, Match call)
    {
        var argStart = call.Index + call.Length;
        var first = FirstArgument().Match(text, argStart);
        var end = first.Success ? text.IndexOf(';', argStart) : -1;
        if (end < 0)
        {
            yield break;
        }

        var address = ValueOf(first, file, csharp);
        if (address is null)
        {
            yield break;
        }

        var method = call.Groups["method"].Value;
        if (settings.Prefixes.TryGetValue(method, out var prefix))
        {
            address = prefix + address;
        }

        if (address.EndsWith("/data", StringComparison.Ordinal) && !method.EndsWith("Page", StringComparison.Ordinal))
        {
            yield break;
        }

        var statement = text[call.Index..end].Trim();
        var rest = text[(first.Index + first.Length)..end];
        foreach (var page in PagesNamedIn(rest, file, csharp, pageFiles).Distinct(StringComparer.Ordinal))
        {
            yield return new FeatureMap.PageInfo(address, pageFiles[page], FeatureMap.AreaOf(address), address.Contains('{', StringComparison.Ordinal), page, file, statement);
        }
    }

    private static IEnumerable<string> PagesNamedIn(string rest, string file, IReadOnlyDictionary<string, string> csharp, IReadOnlyDictionary<string, string> pageFiles)
    {
        foreach (Match token in Token().Matches(rest))
        {
            var value = token.Groups["literal"].Success ? token.Groups["literal"].Value : ConstantValue(token.Groups["name"].Value, file, csharp);
            if (value is not null && pageFiles.ContainsKey(value))
            {
                yield return value;
            }
        }
    }

    private static string? ValueOf(Match first, string file, IReadOnlyDictionary<string, string> csharp) =>
        first.Groups["literal"].Success ? first.Groups["literal"].Value : ConstantValue(first.Groups["name"].Value, file, csharp);

    /// <summary>A bare name is a constant of the same file; <c>Type.Name</c> is a constant of the file that declares the type.</summary>
    private static string? ConstantValue(string name, string file, IReadOnlyDictionary<string, string> csharp)
    {
        var dot = name.LastIndexOf('.');
        if (dot < 0)
        {
            return csharp.TryGetValue(file, out var here) ? ConstantIn(here, name) : null;
        }

        var cls = name[..dot];
        var constant = name[(dot + 1)..];
        foreach (var text in csharp.Values.Where(t => DeclaresType(t, cls)))
        {
            if (ConstantIn(text, constant) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    private static string? ConstantIn(string text, string name)
    {
        var found = Regex.Match(text, @"const\s+string\s+" + Regex.Escape(name) + @"\s*=\s*""([^""\n]*)""");
        return found.Success ? found.Groups[1].Value : null;
    }

    private static bool DeclaresType(string text, string cls) => TypeName().Matches(text).Any(m => m.Groups[1].Value == cls);

    /// <summary>The page files no address was found for (the settings' addresses already counted).</summary>
    internal static List<string> Unmapped(StaticPageSettings settings, IReadOnlyDictionary<string, string> files, IReadOnlyList<FeatureMap.PageInfo> pages) =>
        PageFiles(settings, files).Keys.Where(page => pages.All(p => p.Stem != page)).OrderBy(p => p, StringComparer.Ordinal).ToList();

    // ---- what a file uses and links to ----

    /// <summary>
    /// The files a markup or script file uses: a page's own script (the <c>.ts</c> beside its <c>.html</c>), a script's imports of its own files (a type-only import is
    /// left out). Only files in <paramref name="files"/> count. The Razor equivalent (component tags) is in FeatureMap.
    /// </summary>
    internal static IReadOnlyList<string> UsedBy(string file, string text, IReadOnlyDictionary<string, string> files)
    {
        if (file.EndsWith(".html", StringComparison.Ordinal))
        {
            var beside = file[..^5] + ".ts";
            return files.ContainsKey(beside) ? [beside] : [];
        }

        if (!file.EndsWith(".ts", StringComparison.Ordinal))
        {
            return [];
        }

        var folder = file[..file.LastIndexOf('/')];
        return ImportOf().Matches(text)
            .Select(m => Resolve(folder, m.Groups["spec"].Value))
            .Where(files.ContainsKey)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>A relative path joined to a "./" or "../" path, with the dots worked out (not the file system).</summary>
    private static string Resolve(string folder, string spec)
    {
        var parts = new List<string>(folder.Split('/'));
        foreach (var part in spec.Split('/'))
        {
            switch (part)
            {
                case ".":
                    break;
                case "..":
                    parts.RemoveAt(parts.Count - 1);
                    break;
                default:
                    parts.Add(part);
                    break;
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>The root-relative addresses a markup or script file links to, as written (with <c>${...}</c> where a value goes).</summary>
    internal static IEnumerable<string> LinkTargets(string text) =>
        LinkOf().Matches(text).Select(m => m.Groups["target"].Value);

    /// <summary>The script tests as test refs (project "client") so the feature map lists them beside the C# tests.</summary>
    internal static IEnumerable<(string Project, string File, string Text)> ScriptTestRefs(StaticSite site) =>
        site.ScriptTests.Select(t => ("client", t.Key, t.Value));

    /// <summary>
    /// Who may open a page, from its mapping statement: an admin page, or a page that needs a signed-in member (staff pages too). Null when the code does not say.
    /// Admin is checked first so an admin page that also requires sign-in reads as admin.
    /// </summary>
    internal static string? WhoOf(string statement)
    {
        var method = CallName().Match(statement).Groups[1].Value;
        if (method.Contains("Admin", StringComparison.Ordinal) || statement.Contains("Policies.Admin", StringComparison.Ordinal))
        {
            return "Admin";
        }

        if (method.Contains("SignedIn", StringComparison.Ordinal) || method.Contains("Staff", StringComparison.Ordinal) || statement.Contains("RequireAuthorization", StringComparison.Ordinal))
        {
            return "Signed-in member";
        }

        return null;
    }
}
