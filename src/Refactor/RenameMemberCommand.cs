/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */
using CodeQuality.Common;

namespace CodeQuality.Refactor;

/// <summary>
/// The <c>rename-member</c> command line: renames a property of a type (Album.Id to Album.AlbumId) and every use of it. The declaration is renamed by syntax;
/// then the solution is built, and each error that is a use of the old name is fixed where the compiler points (<see cref="MemberRename"/>), round after round
/// (a project that depends on another only reports once the first one builds), until the build has none left. Razor uses are fixed the same way, at the line
/// the compiler maps back to the .razor file. A dry run shows the declaration it would change; <c>--apply</c> needs a clean tree, so the result is one diff.
/// </summary>
internal static class RenameMemberCommand
{
    public const string Usage = "rename-member --type TYPE --member OLD --to NEW [--keep-json] [--path DIR] [--rounds N] [--apply] [--allow-dirty]   (a dry run unless --apply)";

    private const int DefaultRounds = 8;

    private sealed record RoundResult(int Fixed, IReadOnlyList<string> Unfixed, IReadOnlyList<string> NameOfs);

    public static async Task<int> RunAsync(string[] args)
    {
        var options = new CommandOptions(args);
        if (await CommandSetup.StartAsync(options, Usage, "--type", "--member", "--to") is not { } root)
        {
            return 2;
        }

        var request = new MemberRenameRequest(options.Text("--type"), options.Text("--member"), options.Text("--to"), options.Flag("--keep-json") ? options.Text("--member") : null);
        var config = ToolConfig.Load(root);
        var declaring = CSharpFiles.Under(root, config, CommandSetup.Folders(options, root, ["src"]))
            .Where(file => MemberRename.RenameDeclaration(Utf8File.Read(file).Text, request) is not null)
            .ToList();
        if (declaring.Count == 0)
        {
            Console.Error.WriteLine($"No property or record parameter {request.Member} on a type {request.Type} was found.");
            return 1;
        }

        foreach (var file in declaring)
        {
            Console.WriteLine($"{(options.Flag("--apply") ? "Renaming" : "Would rename")} the declaration in {Path.GetRelativePath(root, file)}");
        }

        if (!options.Flag("--apply"))
        {
            Console.WriteLine("Dry run: nothing was changed. Add --apply to rename the declaration and every use the compiler finds.");
            return 0;
        }

        foreach (var file in declaring)
        {
            var (text, hasBom) = Utf8File.Read(file);
            Utf8File.Write(file, MemberRename.RenameDeclaration(text, request)!, hasBom);
        }

        var rounds = options.Has("--rounds") ? options.Int("--rounds") : DefaultRounds;
        return await FixUsesAsync(root, config.SolutionPath(root), request, declaring.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase), rounds);
    }

    // Build, fix what the compiler names, build again: each round reaches the projects that only compile once the ones they depend on do.
    private static async Task<int> FixUsesAsync(string root, string solution, MemberRenameRequest request, IReadOnlySet<string> declaring, int rounds)
    {
        var total = 0;
        var nameOfs = new List<string>();
        for (var round = 1; round <= rounds; round++)
        {
            Console.WriteLine($"Round {round}: building ...");
            var (_, output) = await Shell.RunAsync("dotnet", $"build \"{solution}\" -nologo -v:q", root);
            var errors = MemberRename.ParseErrors(output);
            var ours = errors.Where(error => MemberRename.Concerns(error, request, declaring)).ToList();
            if (ours.Count == 0)
            {
                return Report(root, total, errors, nameOfs);
            }

            var result = FixRound(ours, request);
            total += result.Fixed;
            nameOfs.AddRange(result.NameOfs.Select(place => Path.GetRelativePath(root, place)));
            Console.WriteLine($"  fixed {result.Fixed} use(s)");
            if (result.Fixed == 0)
            {
                Console.Error.WriteLine("Nothing more could be fixed; these are left for a person:");
                result.Unfixed.ToList().ForEach(place => Console.Error.WriteLine("  " + Path.GetRelativePath(root, place)));
                return 1;
            }
        }

        Console.Error.WriteLine($"Stopped after {rounds} rounds with uses still to fix; run it again with --allow-dirty to carry on.");
        return 1;
    }

    // Each file is edited from its last error to its first, so an edit never moves the position of one still to come.
    private static RoundResult FixRound(IReadOnlyList<BuildError> errors, MemberRenameRequest request)
    {
        var fixedCount = 0;
        var unfixed = new List<string>();
        var nameOfs = new List<string>();
        foreach (var file in errors.GroupBy(error => error.File, StringComparer.OrdinalIgnoreCase))
        {
            var (text, hasBom) = Utf8File.Read(file.Key);
            var isCSharp = file.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
            foreach (var error in file.DistinctBy(e => (e.Line, e.Column)).OrderByDescending(e => e.Line).ThenByDescending(e => e.Column))
            {
                if (MemberRename.IsNameOf(text, error.Line, error.Column))
                {
                    nameOfs.Add($"{file.Key}:{error.Line}");
                }

                var changed = MemberRename.FixAt(text, error.Line, error.Column, request, isCSharp);
                if (changed is null)
                {
                    unfixed.Add($"{file.Key}:{error.Line}:{error.Column} {error.Rule}");
                    continue;
                }

                text = changed;
                fixedCount++;
            }

            Utf8File.Write(file.Key, text, hasBom);
        }

        return new RoundResult(fixedCount, unfixed, nameOfs);
    }

    private static int Report(string root, int total, IReadOnlyList<BuildError> errors, IReadOnlyList<string> nameOfs)
    {
        Console.WriteLine($"Renamed {total} use(s).");
        if (nameOfs.Count > 0)
        {
            Console.WriteLine($"{nameOfs.Count} nameof() use(s) now give the new name; check none of them is a stored key or a wire name:");
            nameOfs.ToList().ForEach(place => Console.WriteLine("  " + place));
        }

        if (errors.Count > 0)
        {
            Console.Error.WriteLine($"The build still has {errors.Count} other error(s), not uses of the renamed member; the first three:");
            errors.Take(3).ToList().ForEach(error => Console.Error.WriteLine($"  {Path.GetRelativePath(root, error.File)}({error.Line},{error.Column}): {error.Rule} {error.Message}"));
            return 1;
        }

        Console.WriteLine("The build is clean. Next: run the tests, review the diff, commit.");
        return 0;
    }
}
