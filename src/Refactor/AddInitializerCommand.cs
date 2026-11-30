/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using System.IO;
using System.Text;
using CodeQuality.Common;

namespace CodeQuality.Refactor;

/// <summary>
/// The <c>add-initializer</c> command line: adds <c>Member = Value</c> to every creation of a type that does not already set it (see <see cref="InitializerRewriter"/>). Every file is parsed
/// before any is written, so a syntax error in one file stops the run with nothing changed. A dry run unless <c>--apply</c>.
/// </summary>
internal static class AddInitializerCommand
{
    public const string Usage = "add-initializer --type TYPE --member MEMBER --value \"EXPR\" --path DIR [--path DIR ...] [--apply] [--allow-dirty]   (a dry run unless --apply)";

    private static readonly byte[] Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble();

    private sealed record FileRewrite(string Path, bool HasBom, InitializerRewrite Result);

    public static async Task<int> RunAsync(string[] args)
    {
        var options = new CommandOptions(args);
        if (options.Required("--type", "--member", "--value", "--path") is { } missing)
        {
            Console.Error.WriteLine($"Missing {missing}.{Environment.NewLine}Usage: {Usage}");
            return 2;
        }

        var root = Repo.FindRoot();
        if (!await CommandSetup.TreeIsReadyAsync(options, root))
        {
            return 2;
        }

        var request = new InitializerRequest(options.Text("--type"), options.Text("--member"), options.Text("--value"));
        var config = ToolConfig.Load(root);
        var folders = options.All("--path").Select(path => Path.GetFullPath(path, root)).ToList();
        var rewrites = new List<FileRewrite>();
        foreach (var file in CSharpFiles.Under(root, config, folders))
        {
            try
            {
                rewrites.Add(RewriteFile(file, request));
            }
            catch (InvalidDataException ex)
            {
                Console.Error.WriteLine($"{Path.GetRelativePath(root, file)}: {ex.Message}");
                return 1;
            }
        }

        var apply = options.Flag("--apply");
        if (apply)
        {
            WriteChanged(rewrites);
        }

        Print(root, rewrites, RazorLeft(root, config, folders, request), apply, request);
        return 0;
    }

    /// <summary>Reads one file, keeping its byte-order mark (if any) so writing it back leaves the encoding as it was.</summary>
    private static FileRewrite RewriteFile(string path, InitializerRequest request)
    {
        var bytes = File.ReadAllBytes(path);
        var hasBom = bytes.Take(Bom.Length).SequenceEqual(Bom);
        var start = hasBom ? Bom.Length : 0;
        var text = Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
        return new FileRewrite(path, hasBom, InitializerRewriter.Rewrite(text, request));
    }

    private static void WriteChanged(IEnumerable<FileRewrite> rewrites)
    {
        foreach (var rewrite in rewrites.Where(r => r.Result.Changed > 0))
        {
            File.WriteAllText(rewrite.Path, rewrite.Result.Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: rewrite.HasBom));
        }
    }

    /// <summary>The creations in Razor code blocks: reported only, because the C# parser does not read Razor.</summary>
    private static IReadOnlyList<string> RazorLeft(string root, ToolConfig config, IEnumerable<string> folders, InitializerRequest request) =>
        CSharpFiles.Under(root, config, folders, "*.razor")
            .SelectMany(file => RazorCodeBlocks.CreationLines(File.ReadAllText(file), request.TypeName)
                .Select(line => $"{Path.GetRelativePath(root, file)}:{line}"))
            .ToList();

    private static void Print(string root, IReadOnlyList<FileRewrite> rewrites, IReadOnlyList<string> razorLeft, bool apply, InitializerRequest request)
    {
        foreach (var rewrite in rewrites.Where(r => r.Result.Changed > 0))
        {
            Console.WriteLine($"{(apply ? "Changed" : "Would change")} {rewrite.Result.Changed} in {Path.GetRelativePath(root, rewrite.Path)}");
        }

        var targetTyped = rewrites.SelectMany(r => r.Result.TargetTypedLines
            .Select(line => $"{Path.GetRelativePath(root, r.Path)}:{line}")).ToList();
        Console.WriteLine();
        Console.WriteLine($"{rewrites.Sum(r => r.Result.Changed)} creation(s) {(apply ? "changed" : "would change")}; {rewrites.Sum(r => r.Result.AlreadySet)} already set {request.Member}.");
        Console.WriteLine($"{targetTyped.Count} target-typed new() left to hand (type not resolvable without a semantic model):");
        foreach (var place in targetTyped)
        {
            Console.WriteLine($"  {place}");
        }

        Console.WriteLine($"{razorLeft.Count} creation(s) in Razor @code blocks left to hand:");
        foreach (var place in razorLeft)
        {
            Console.WriteLine($"  {place}");
        }

        Console.WriteLine(apply ? "Next: build, run the tests, review the diff, commit." : "Dry run: nothing was changed. Add --apply to make these changes.");
    }
}
