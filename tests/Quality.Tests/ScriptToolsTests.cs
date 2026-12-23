/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using CodeQuality.Common;
using CodeQuality.Quality;

namespace CodeQuality.Quality.Tests;

public sealed class ScriptToolsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scripttools-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string Write(string relative, string text = "")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string[] Relative(IEnumerable<string> paths) =>
        paths.Select(p => Path.GetRelativePath(_root, p).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

    private static string[] Sorted(params string[] values) => values.Order(StringComparer.Ordinal).ToArray();

    private static string Full(string path) => Path.GetFullPath(path).Replace('\\', '/');

    [Fact]
    public void FindProjects_FindsScriptsAtAnyDepth_AndLeavesOutLibBinObjNodeModulesMinifiedAndDeclarations()
    {
        Write(@"src\App.Web\wwwroot\js\app.js");
        Write(@"src\App.Web\Components\Layout\X.razor.js");
        Write(@"src\App.Web\client\pages\deep\page.ts");
        Write(@"src\App.Web\client\mod.mjs");
        Write(@"src\App.Web\wwwroot\js\lib\vendor.js");
        Write(@"src\App.Web\Vendor\Lib\v.js");
        Write(@"src\App.Web\bin\Debug\net10.0\x.js");
        Write(@"src\App.Web\obj\x.js");
        Write(@"src\App.Web\node_modules\pkg\i.js");
        Write(@"src\App.Web\wwwroot\js\app.min.js");
        Write(@"src\App.Web\js-types\globals.d.ts");
        Write(@"src\App.Web\Program.cs");

        var project = Assert.Single(ScriptTools.FindProjects(_root, []));

        Assert.Equal(
            Sorted("src/App.Web/Components/Layout/X.razor.js", "src/App.Web/client/mod.mjs", "src/App.Web/client/pages/deep/page.ts", "src/App.Web/wwwroot/js/app.js"),
            Relative(project.Scripts));
    }

    [Fact]
    public void FindProjects_OnlyProjectsWithScriptsOfTheirOwn_AndNoSrcIsEmpty()
    {
        Write(@"src\Plain.Core\Thing.cs");
        Write(@"src\Lib.Only\wwwroot\lib\vendor.js");
        Write(@"src\App.Web\wwwroot\js\app.js");

        var projects = ScriptTools.FindProjects(_root, []);

        Assert.Equal(["App.Web"], projects.Select(p => Path.GetFileName(p.Project)));
        Assert.Empty(ScriptTools.FindProjects(Path.Combine(_root, "nothing"), []));
    }

    [Fact]
    public void FindProjects_EveryTsConfigAtAnyDepth_ExceptInSkippedFolders()
    {
        Write(@"src\App.Web\wwwroot\js\app.js");
        Write(@"src\App.Web\tsconfig.json", "{}");
        Write(@"src\App.Web\client\tsconfig.json", "{}");
        Write(@"src\App.Web\bin\tsconfig.json", "{}");

        var project = Assert.Single(ScriptTools.FindProjects(_root, []));

        Assert.Equal(Sorted("src/App.Web/client/tsconfig.json", "src/App.Web/tsconfig.json"), Relative(project.TsConfigs));
    }

    [Fact]
    public void FindProjects_ScriptIgnore_LeavesOutAFileAndAFolderAndNothingElse()
    {
        Write(@"src\App.Web\wwwroot\js\app.js");
        Write(@"src\App.Web\wwwroot\js\chart.js");
        Write(@"src\App.Web\vendor\map\a.js");
        Write(@"src\App.Web\vendor\map\sub\b.ts");
        Write(@"src\App.Web\vendorish\c.js");

        var project = Assert.Single(ScriptTools.FindProjects(_root, ["src/App.Web/wwwroot/js/chart.js", "/src/App.Web/vendor/"]));

        Assert.Equal(Sorted("src/App.Web/vendorish/c.js", "src/App.Web/wwwroot/js/app.js"), Relative(project.Scripts));
    }

    [Fact]
    public void Plan_CoveredScriptsGoToTheirTsConfig_UncoveredGetTheDefaultCheck_WorkersTheWorkerLib()
    {
        var tsconfig = Write(@"src\App.Web\tsconfig.json", "{}");
        var uncovered = Write(@"src\App.Web\wwwroot\js\a.js");
        var covered = Write(@"src\App.Web\wwwroot\js\c.js");
        var worker = Write(@"src\App.Web\wwwroot\sw.js");
        var test = Write(@"src\App.Web\client\tests\a.test.js");
        Write(@"src\App.Web\js-types\globals.d.ts", "declare const x: number;");
        var project = new ScriptProject(Path.Combine(_root, "src", "App.Web"), [uncovered, covered, worker, test], [tsconfig]);

        using var responses = new ResponseFiles();
        var steps = ScriptSteps.Plan(_root, @"C:\q\node", project, new HashSet<string> { Full(covered) }, new ToolConfig(), responses);

        Assert.Equal(
            [@"typecheck src\App.Web\tsconfig.json", "typecheck scripts App.Web", "typecheck workers App.Web", "lint App.Web", "script tests App.Web"],
            steps.Select(s => s.Label));
        var scripts = steps.Single(s => s.Label == "typecheck scripts App.Web").Command;
        Assert.Contains(ScriptTools.ScriptTscOptions, scripts);
        Assert.Contains(uncovered, scripts);
        Assert.Contains("globals.d.ts", scripts);
        Assert.DoesNotContain(covered, scripts);
        Assert.DoesNotContain("a.test.js", scripts);
        var workers = steps.Single(s => s.Label == "typecheck workers App.Web").Command;
        Assert.Contains("--lib ES2022,WebWorker", workers);
        Assert.Contains(worker, workers);
        Assert.DoesNotContain(uncovered, workers);
        Assert.Contains(@"-p """ + tsconfig + @""" --noEmit", steps[0].Command);
        var tests = steps.Single(s => s.Label == "script tests App.Web").Command;
        Assert.StartsWith("/c node --test", tests);
        Assert.Contains("a.test.js", tests);
    }

    [Fact]
    public void Plan_EveryTsConfigGetsItsOwnStep_AndAProjectWithNoJavaScriptIsNotLinted()
    {
        var top = Write(@"src\App.Web\tsconfig.json", "{}");
        var client = Write(@"src\App.Web\client\tsconfig.json", "{}");
        var page = Write(@"src\App.Web\client\page.ts");
        var project = new ScriptProject(Path.Combine(_root, "src", "App.Web"), [page], [top, client]);

        using var responses = new ResponseFiles();
        var labels = ScriptSteps.Plan(_root, @"C:\q\node", project, new HashSet<string> { Full(page) }, new ToolConfig(), responses).Select(s => s.Label).ToList();

        Assert.Equal([@"typecheck src\App.Web\tsconfig.json", @"typecheck src\App.Web\client\tsconfig.json"], labels);
    }

    [Fact]
    public void Plan_TypeScriptNoTsConfigCovers_IsCheckedStrictly()
    {
        var page = Write(@"src\App.Web\wwwroot\js\page.ts");
        var project = new ScriptProject(Path.Combine(_root, "src", "App.Web"), [page], []);

        using var responses = new ResponseFiles();
        var step = Assert.Single(ScriptSteps.Plan(_root, @"C:\q\node", project, new HashSet<string>(), new ToolConfig(), responses));

        Assert.Equal("typecheck TypeScript App.Web", step.Label);
        Assert.Contains("--strict --target", step.Command);
        Assert.Contains(page, step.Command);
    }

    [Fact]
    public void EslintCommand_SharedConfig_FolderGlobalsAndTheProjectsIgnores()
    {
        Write(@"src\App.Web\vendor\map\a.js");
        var project = new ScriptProject(Path.Combine(_root, "src", "App.Web"), [], []);
        var globals = new Dictionary<string, string> { ["L"] = "readonly", ["app"] = "writable" };

        var command = ScriptTools.EslintCommand(@"C:\q\node", _root, project, globals, ["src/App.Web/vendor", "src/App.Web/wwwroot/js/chart.js", "src/Other/x.js"]);

        Assert.Contains(@"--config ""C:\q\node\eslint.config.mjs""", command);
        Assert.Contains(" --global L --global app:true ", command);
        Assert.Contains("--ignore-pattern \"src/App.Web/vendor/**\"", command);
        Assert.Contains("--ignore-pattern \"src/App.Web/wwwroot/js/chart.js\"", command);
        Assert.DoesNotContain("src/Other/x.js", command);
        Assert.EndsWith("\"src\\App.Web\"\"", command);
    }

    [Fact]
    public void ResponseFiles_ALongList_GoesInAFileThatIsDeletedWithIt_AShortOneStaysInline()
    {
        var files = Enumerable.Range(0, 300).Select(i => $@"C:\some\long\folder\name\number{i:D4}\script-file-with-a-long-name-{i:D4}.js").ToList();

        using var responses = new ResponseFiles();
        var arguments = responses.Arguments(files);

        Assert.StartsWith("@\"", arguments);
        var path = arguments[2..^1];
        Assert.Equal(300, File.ReadAllLines(path).Length);
        responses.Dispose();
        Assert.False(File.Exists(path));
        using var inline = new ResponseFiles();
        Assert.Equal("\"a.js\" \"b.js\"", inline.Arguments(["b.js", "a.js"]));
    }

    [Fact]
    public async Task CoveredAsync_ATsConfigThatDoesNotList_CoversNothing()
    {
        var tsconfig = Write(@"src\App.Web\tsconfig.json", "{}");
        var project = new ScriptProject(Path.Combine(_root, "src", "App.Web"), [], [tsconfig]);

        var covered = await ScriptSteps.CoveredAsync(_root, Path.Combine(_root, "no-such-node"), project);

        Assert.Empty(covered);
    }

    [Fact]
    public void Tsc_RunsTheInstalledCompilerWithTheSettingsAndFiles()
    {
        using var responses = new ResponseFiles();

        var command = ScriptTools.Tsc(@"C:\q\node", "-p \"C:\\r\\tsconfig.json\" --noEmit", [], responses);

        Assert.Equal("/c \"\"C:\\q\\node\\node_modules\\.bin\\tsc.cmd\" -p \"C:\\r\\tsconfig.json\" --noEmit\"", command);
    }

    [Fact]
    public void Locate_PrefersTheCopyBesideTheRunningTool_ThenTheFallback_ElseNull()
    {
        var beside = Path.Combine(_root, "home", "node");
        var fallback = Path.Combine(_root, "fallback", "node");
        var bin = Path.Combine(_root, "home", "bin");
        Directory.CreateDirectory(bin);

        Assert.Null(ScriptTools.Locate(bin, fallback));

        Write(Path.Combine("fallback", "node", "node_modules", ".bin", "tsc.cmd"));
        Write(Path.Combine("fallback", "node", "node_modules", ".bin", "eslint.cmd"));
        Assert.Equal(fallback, ScriptTools.Locate(bin, fallback));

        Write(Path.Combine("home", "node", "node_modules", ".bin", "tsc.cmd"));
        Write(Path.Combine("home", "node", "node_modules", ".bin", "eslint.cmd"));
        Assert.Equal(beside, ScriptTools.Locate(bin, fallback));
    }
}
