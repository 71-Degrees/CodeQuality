/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using CodeQuality.Common;

namespace CodeQuality.Quality;

/// <summary>A source file that changed: its path relative to the repository (forward slashes) and whether it lives in a test folder.</summary>
internal sealed record ChangedSource(string Relative, bool IsTest);

/// <summary>Which source files the working tree changes, for <c>quality quick</c>: what git says differs from HEAD (staged, unstaged and new files), or from a given commit (<c>--since origin/master</c>).</summary>
internal static class ChangedFiles
{
    /// <summary>The files one commit changed (<c>--commit</c>): for judging how much a by-name selection would have run for that change alone.</summary>
    internal static async Task<IReadOnlyList<string>> OfCommitAsync(string root, string commit)
    {
        var diff = await Shell.RunAsync("git", $"diff --name-only --diff-filter=ACMR {Quoted(commit)}^ {Quoted(commit)}", root, 60);
        return diff.Output.Split('\n').Select(line => line.Trim().Replace('\\', '/')).Where(line => line.Length > 0).ToList();
    }

    /// <summary>Paths relative to the repository root, forward slashes. Deleted files are left out (there is nothing to check), renames count as the new name.</summary>
    internal static async Task<IReadOnlyList<string>> FindAsync(string root, string? since)
    {
        var diff = await Shell.RunAsync("git", $"diff --name-only --diff-filter=ACMR {Quoted(since ?? "HEAD")}", root, 60);
        var fresh = await Shell.RunAsync("git", "ls-files --others --exclude-standard", root, 60);
        return diff.Output.Split('\n').Concat(fresh.Output.Split('\n'))
            .Select(line => line.Trim().Replace('\\', '/'))
            .Where(line => line.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The browser scripts among them: the same rule the full check uses (<see cref="ScriptTools.IsOwnScript"/>), so a changed script is checked here exactly when the push would check it.</summary>
    internal static IReadOnlyList<string> BrowserScripts(IEnumerable<string> files, ToolConfig config) =>
        [.. files.Where(f => ScriptTools.IsOwnScript(f, config.ScriptIgnore))];

    /// <summary>
    /// The source files among them that the full scan would also look at: C# and Razor under a source or test folder, and a site's static pages (client HTML and TypeScript under its
    /// client folder, tests there included) when the site has them. A static page is a test file when it lies under the client folder's tests.
    /// </summary>
    internal static IReadOnlyList<ChangedSource> Sources(IEnumerable<string> files, ToolConfig config, StaticPageSettings? staticPages = null)
    {
        var result = new List<ChangedSource>();
        foreach (var file in files)
        {
            if (Smells.IsSkipped(file, config))
            {
                continue;
            }

            if (staticPages is not null && IsStaticFile(file) && StaticPages.InFolder(staticPages, file))
            {
                result.Add(new ChangedSource(file, IsTest: InFolder(file, [StaticPages.FolderOf(staticPages) + "/" + staticPages.Tests])));
                continue;
            }

            var isSource = file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".razor", StringComparison.OrdinalIgnoreCase);
            if (!isSource)
            {
                continue;
            }

            if (InFolder(file, config.TestFolders))
            {
                result.Add(new ChangedSource(file, IsTest: true));
            }
            else if (InFolder(file, config.SourceFolders))
            {
                result.Add(new ChangedSource(file, IsTest: false));
            }
        }

        return result;
    }

    private static bool IsStaticFile(string file) =>
        file.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".ts", StringComparison.OrdinalIgnoreCase);

    private static bool InFolder(string file, IEnumerable<string> folders) =>
        folders.Any(folder => file.StartsWith(folder.Trim('/', '\\') + "/", StringComparison.OrdinalIgnoreCase));

    // A ref comes from the command line; it goes to git as one quoted argument, never as shell text.
    private static string Quoted(string value) => "\"" + value.Replace("\"", string.Empty) + "\"";
}
