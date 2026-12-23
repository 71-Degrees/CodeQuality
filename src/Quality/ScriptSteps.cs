/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using CodeQuality.Common;

namespace CodeQuality.Quality;

/// <summary>One command of the browser-script check, with the label it reports under.</summary>
internal sealed record ScriptStep(string Label, string Command);

/// <summary>
/// What the browser-script check runs for one project: each tsconfig, the scripts and the service workers that no tsconfig covers, eslint over the
/// project folder, and the script tests. Every step has its own label, so a failure names what failed.
/// </summary>
internal static class ScriptSteps
{
    /// <summary>The scripts each tsconfig of the project lists (<c>tsc -p &lt;it&gt; --listFilesOnly</c>, full forward-slash paths). A tsconfig that
    /// does not list its files covers nothing, so its scripts get the default check instead.</summary>
    internal static async Task<IReadOnlySet<string>> CoveredAsync(string root, string node, ScriptProject project)
    {
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tsconfig in project.TsConfigs)
        {
            var (code, output) = await Shell.RunAsync("cmd.exe", $"/c \"\"{ScriptTools.Bin(node, "tsc")}\" -p \"{tsconfig}\" --listFilesOnly\"", root, 300);
            if (code != 0)
            {
                continue;
            }

            foreach (var line in output.Split('\n'))
            {
                var path = line.Trim().Replace('\\', '/');
                if (path.Length > 0)
                {
                    covered.Add(path);
                }
            }
        }

        return covered;
    }

    /// <summary>The steps for one project, in order. Scripts no tsconfig covers are checked with the default settings (modules read as ES modules);
    /// TypeScript strictly; service workers with the worker's globals; the lint runs only where the project has a JavaScript file of its own.</summary>
    internal static IReadOnlyList<ScriptStep> Plan(string root, string node, ScriptProject project, IReadOnlySet<string> covered, ToolConfig config, ResponseFiles responses)
    {
        var name = Path.GetFileName(project.Project);
        var steps = new List<ScriptStep>();
        foreach (var tsconfig in project.TsConfigs)
        {
            steps.Add(new ScriptStep($"typecheck {Relative(root, tsconfig)}", ScriptTools.Tsc(node, $"-p \"{tsconfig}\" --noEmit", [], responses)));
        }

        var types = TypeDeclarations(project.Project);
        var groups = project.Scripts.Where(s => !covered.Contains(Full(s)) && !ScriptTools.IsTest(s)).ToLookup(DefaultCheck);
        foreach (var (label, options) in DefaultChecks.Where(check => groups.Contains(check.Label)))
        {
            steps.Add(new ScriptStep($"typecheck {label} {name}", ScriptTools.Tsc(node, options, types.Concat(groups[label]), responses)));
        }

        if (project.Scripts.Any(ScriptTools.IsJavaScript))
        {
            steps.Add(new ScriptStep($"lint {name}", ScriptTools.EslintCommand(node, root, project, config.ScriptGlobals, config.ScriptIgnore)));
        }

        var tests = project.Scripts.Where(ScriptTools.IsTest).Select(s => Relative(root, s)).ToList();
        if (tests.Count > 0)
        {
            steps.Add(new ScriptStep($"script tests {name}", $"/c node --test {string.Join(' ', tests.Select(t => $"\"{t}\""))}"));
        }

        return steps;
    }

    /// <summary>The checks for scripts that no tsconfig covers, in the order they run. Every such script falls in exactly one, so none is found and then left out.</summary>
    private static readonly (string Label, string Options)[] DefaultChecks =
    [
        ("scripts", ScriptTools.ScriptTscOptions),
        ("TypeScript", ScriptTools.TypeScriptTscOptions),
        ("workers", ScriptTools.WorkerTscOptions),
    ];

    private static string DefaultCheck(string script)
    {
        if (!ScriptTools.IsJavaScript(script))
        {
            return "TypeScript";
        }

        return ScriptTools.IsWorker(script) ? "workers" : "scripts";
    }

    /// <summary>The project's own type declarations (its <c>js-types</c> folder), which every default check reads with its scripts.</summary>
    private static IReadOnlyList<string> TypeDeclarations(string project)
    {
        var folder = Path.Combine(project, "js-types");
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.d.ts").Order(StringComparer.OrdinalIgnoreCase).ToList() : [];
    }

    private static string Full(string path) => Path.GetFullPath(path).Replace('\\', '/');

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path);
}
