/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using System.Text.RegularExpressions;
using CodeQuality.Common;

namespace CodeQuality.Quality;

/// <summary>
/// What a change under a site's static pages (client HTML and TypeScript, and the C# that maps the pages) stands for in the test selection: the addresses it draws, and the script-test
/// classes a change under the client folder must run. A site without a <c>staticPages</c> setting has no static site, so none of this applies to it.
/// </summary>
internal static class StaticPageSelection
{
    /// <summary>
    /// The addresses a changed file stands for. A page's markup or script (or a module a page's script imports, to any depth) stands for that page's address; a C# file stands for the
    /// pages it maps, by the file that maps them or by a type it declares. A layout file or a shared module no page imports stands for no address.
    /// </summary>
    internal static IReadOnlyList<string> AddressesFor(StaticSite site, string relative, string text)
    {
        if (relative.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            var declared = TestSelection.DeclaredNames(relative, text);
            return site.Pages.Where(p => MappedBy(p, relative, declared)).Select(p => p.Route).Distinct(StringComparer.Ordinal).ToList();
        }

        return site.Pages.Where(p => Reaches(site, p, relative)).Select(p => p.Route).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The script-test classes to run: the site's own list, when any changed file lies under the client folder (a test there included), else none.</summary>
    internal static IReadOnlySet<string> ScriptClasses(StaticSite? site, IEnumerable<ChangedSource> changed) =>
        site is not null && ChangedInFolder(site, changed).Count > 0
            ? new HashSet<string>(site.Settings.RunBy, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The changed files that lie under the client folder, tests included.</summary>
    internal static IReadOnlyList<string> ChangedInFolder(StaticSite site, IEnumerable<ChangedSource> changed) =>
        changed.Select(c => c.Relative).Where(f => StaticPages.InFolder(site.Settings, f)).ToList();

    private static bool MappedBy(FeatureMap.PageInfo page, string file, IReadOnlyList<string> declared) =>
        page.MappedIn == file
        || (page.Mapping is { } mapping && declared.Any(name => Regex.IsMatch(mapping, $@"\b{Regex.Escape(name)}\b")));

    /// <summary>Whether a page's markup or script uses the file, directly or through the modules its script imports.</summary>
    private static bool Reaches(StaticSite site, FeatureMap.PageInfo page, string file)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { page.File };
        var pending = new Queue<string>();
        pending.Enqueue(page.File);
        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            if (string.Equals(current, file, StringComparison.Ordinal))
            {
                return true;
            }

            if (!site.Files.TryGetValue(current, out var text))
            {
                continue;
            }

            foreach (var used in StaticPages.UsedBy(current, text, site.Files).Where(seen.Add))
            {
                pending.Enqueue(used);
            }
        }

        return false;
    }
}
