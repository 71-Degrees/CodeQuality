/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

namespace CodeQuality.Quality;

/// <summary>One project under <c>src</c> that holds browser scripts of its own: every script in it at any depth, and every tsconfig.json at any depth.</summary>
internal sealed record ScriptProject(string Project, IReadOnlyList<string> Scripts, IReadOnlyList<string> TsConfigs);

/// <summary>
/// The machine-wide script tools (TypeScript, ESLint, axe-core) that CodeQuality installs into its published copy (<c>quality install</c>,
/// the <c>node</c> folder beside <c>bin</c>), and how they are called against any repo, so no repo needs its own package.json or
/// node_modules (the owner, 2026-11-24). A repo's browser scripts are found, not configured: one that gains a script anywhere under
/// <c>src</c> is checked with no setup. The rule for "a script of our own" is here, once, for the full check and the quick check alike.
/// </summary>
internal static class ScriptTools
{
    /// <summary>The settings every script check shares: nothing emitted, JavaScript read and checked, and <c>--strict false</c> spelled out because
    /// TypeScript 7 turns strict on by default and plain browser scripts carry no type annotations to satisfy it.</summary>
    internal const string BaseTscOptions = "--allowJs --checkJs --noEmit --strict false --target ES2022 --skipLibCheck";

    /// <summary>The compiler settings a script that no tsconfig covers is checked with: the ones CrateDigger's tsconfig set.</summary>
    internal const string DefaultTscOptions = BaseTscOptions + " --lib ES2022,DOM,DOM.Iterable";

    /// <summary>Those scripts are read as ES modules, so an import resolves the way the browser resolves it.</summary>
    internal const string ScriptTscOptions = DefaultTscOptions + " --module ES2022 --moduleResolution bundler";

    /// <summary>TypeScript that no tsconfig covers is checked strictly: it can carry the annotations plain scripts cannot.</summary>
    internal const string TypeScriptTscOptions = "--noEmit --strict --target ES2022 --skipLibCheck --lib ES2022,DOM,DOM.Iterable --module ES2022 --moduleResolution bundler --allowImportingTsExtensions";

    /// <summary>A service worker is checked against the worker's globals, not the page's.</summary>
    internal const string WorkerTscOptions = BaseTscOptions + " --lib ES2022,WebWorker --module ES2022 --moduleResolution bundler";

    private static readonly string[] SkippedDirectories = ["lib", "node_modules", "bin", "obj"];
    private static readonly string[] ScriptExtensions = [".js", ".mjs", ".cjs", ".ts"];
    private static readonly string[] JavaScriptExtensions = [".js", ".mjs", ".cjs"];
    private static readonly string[] TestSuffixes = [".test.js", ".test.mjs", ".test.ts"];
    private static readonly string[] WorkerNames = ["sw.js", "service-worker.js"];

    /// <summary>The installed node folder: beside the running copy (published), else the default published home (a run from source). Null
    /// when neither has TypeScript and ESLint installed.</summary>
    public static string? Locate() => Locate(AppContext.BaseDirectory, Path.Combine(QualityHome.DefaultHome, "node"));

    internal static string? Locate(string baseDirectory, string fallback) =>
        new[] { Path.GetFullPath(Path.Combine(baseDirectory, "..", "node")), fallback }.FirstOrDefault(IsInstalled);

    private static bool IsInstalled(string node) =>
        File.Exists(Path.Combine(node, "node_modules", ".bin", "tsc.cmd")) && File.Exists(Path.Combine(node, "node_modules", ".bin", "eslint.cmd"));

    /// <summary>
    /// Whether a path is a script of our own: under <c>src/&lt;project&gt;</c>, a script extension (.js, .mjs, .cjs, .ts; not a declaration
    /// file), not minified, no skipped folder below the project, and not listed in <c>scriptIgnore</c>. The path is repo-relative.
    /// </summary>
    internal static bool IsOwnScript(string path, IReadOnlyList<string> ignore)
    {
        var normalized = path.Replace('\\', '/');
        var parts = normalized.Split('/');
        if (parts.Length < 3 || !string.Equals(parts[0], "src", StringComparison.OrdinalIgnoreCase) || !IsScriptName(parts[^1]))
        {
            return false;
        }

        return !parts[2..^1].Any(IsSkippedDirectory) && !IsIgnored(normalized, ignore);
    }

    /// <summary>A plain JavaScript file (not TypeScript): the ones the lint and the default type check read.</summary>
    internal static bool IsJavaScript(string path) => JavaScriptExtensions.Any(e => Lower(path).EndsWith(e, StringComparison.Ordinal));

    /// <summary>A script's test file: run with <c>node --test</c>, not type-checked as a page script.</summary>
    internal static bool IsTest(string path) => TestSuffixes.Any(s => Lower(path).EndsWith(s, StringComparison.Ordinal));

    /// <summary>A service worker: a page never loads it as a script, so it gets the worker's globals.</summary>
    internal static bool IsWorker(string path) => WorkerNames.Contains(Lower(path));

    /// <summary>A scriptIgnore entry as the rule compares it: forward slashes, no leading or trailing slash.</summary>
    internal static string NormalizeEntry(string entry) => entry.Trim().Replace('\\', '/').Trim('/');

    /// <summary>Every project under <c>src</c> that holds at least one script of its own, in name order. Each is walked once: folders named
    /// lib, node_modules, bin or obj are not entered at all, since they are vendored or build output and can be very large.</summary>
    internal static IReadOnlyList<ScriptProject> FindProjects(string root, IReadOnlyList<string> ignore)
    {
        var src = Path.Combine(root, "src");
        if (!Directory.Exists(src))
        {
            return [];
        }

        return Directory.GetDirectories(src)
            .OrderBy(project => Path.GetFileName(project), StringComparer.OrdinalIgnoreCase)
            .Select(project => Describe(root, project, ignore))
            .Where(project => project.Scripts.Count > 0)
            .ToList();
    }

    /// <summary>A tsc call: the given settings, then the files (inline, or in a response file when the list is too long for cmd.exe).</summary>
    internal static string Tsc(string node, string options, IEnumerable<string> files, ResponseFiles responses) =>
        $"/c \"\"{Bin(node, "tsc")}\" {Words(options, responses.Arguments(files))}\"";

    /// <summary>The lint for one project folder with the shared rule set, run from the repo root (ESLint matches a <c>--config</c> file's patterns
    /// against the working folder) and with the repo's page globals as <c>--global</c> flags: <c>writable</c> becomes <c>name:true</c>. The
    /// project's scriptIgnore entries are passed as <c>--ignore-pattern</c>, since ESLint walks the folder itself.</summary>
    internal static string EslintCommand(string node, string root, ScriptProject project, IReadOnlyDictionary<string, string> globals, IReadOnlyList<string> ignore)
    {
        var folder = Path.GetRelativePath(root, project.Project);
        var flags = string.Concat(globals.OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $" --global {g.Key}{(string.Equals(g.Value, "writable", StringComparison.OrdinalIgnoreCase) ? ":true" : string.Empty)}"));
        var inFolder = folder.Replace('\\', '/') + "/";
        var ignores = string.Concat(ignore.Select(NormalizeEntry).Where(e => e.StartsWith(inFolder, StringComparison.OrdinalIgnoreCase))
            .Select(e => $" --ignore-pattern \"{IgnorePattern(root, e)}\""));
        return $"/c \"\"{Bin(node, "eslint")}\" --config \"{Path.Combine(node, "eslint.config.mjs")}\" --no-warn-ignored{flags}{ignores} \"{folder}\"\"";
    }

    /// <summary>axe-core, the crawler's accessibility engine, from the installed tools.</summary>
    public static string? AxePath() => Locate() is { } node ? Path.Combine(node, "node_modules", "axe-core", "axe.min.js") : null;

    /// <summary>The installed tool's command file (<c>.cmd</c>), as cmd.exe runs it.</summary>
    internal static string Bin(string node, string tool) => Path.Combine(node, "node_modules", ".bin", tool + ".cmd");

    private static ScriptProject Describe(string root, string project, IReadOnlyList<string> ignore)
    {
        var files = WalkFiles(project).ToList();
        var scripts = files.Where(f => IsOwnScript(Path.GetRelativePath(root, f), ignore)).ToList();
        var tsconfigs = files.Where(f => string.Equals(Path.GetFileName(f), "tsconfig.json", StringComparison.OrdinalIgnoreCase)).ToList();
        return new ScriptProject(project, scripts, tsconfigs);
    }

    private static IEnumerable<string> WalkFiles(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            yield return file;
        }

        foreach (var sub in Directory.EnumerateDirectories(folder).Where(d => !IsSkippedDirectory(Path.GetFileName(d))))
        {
            foreach (var file in WalkFiles(sub))
            {
                yield return file;
            }
        }
    }

    private static bool IsScriptName(string name)
    {
        var lower = name.ToLowerInvariant();
        return ScriptExtensions.Any(e => lower.EndsWith(e, StringComparison.Ordinal))
            && !lower.EndsWith(".d.ts", StringComparison.Ordinal) && !lower.EndsWith(".min.js", StringComparison.Ordinal) && !lower.EndsWith(".min.mjs", StringComparison.Ordinal);
    }

    private static bool IsSkippedDirectory(string name) => Array.Exists(SkippedDirectories, d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase));

    private static bool IsIgnored(string path, IReadOnlyList<string> ignore) =>
        ignore.Select(NormalizeEntry).Where(e => e.Length > 0).Any(e => path.Equals(e, StringComparison.OrdinalIgnoreCase) || path.StartsWith(e + "/", StringComparison.OrdinalIgnoreCase));

    // ESLint matches its ignore patterns from the repo root; a folder's scripts are all skipped by its ** pattern.
    private static string IgnorePattern(string root, string entry) => Directory.Exists(Path.Combine(root, entry)) ? entry + "/**" : entry;

    private static string Lower(string path) => Path.GetFileName(path).ToLowerInvariant();

    private static string Words(params string[] parts) => string.Join(' ', parts.Where(p => p.Length > 0));
}
