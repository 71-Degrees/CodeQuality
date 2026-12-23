/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

namespace CodeQuality.Quality;

/// <summary>
/// The temp files that carry a long tsc file list. tsc reads a response file (<c>@file</c>), so a project with many scripts stays one tsc call,
/// and its scripts still see each other's globals. The files are deleted when the run is disposed.
/// </summary>
internal sealed class ResponseFiles : IDisposable
{
    /// <summary>The longest list passed inline: cmd.exe takes about 8000 characters, and the executable and the settings come first.</summary>
    private const int InlineLimit = 6000;

    private readonly List<string> _paths = [];

    /// <summary>The file arguments of a tsc call: the quoted paths, or <c>@"file"</c> once they would be too long to pass inline.</summary>
    public string Arguments(IEnumerable<string> files)
    {
        var quoted = files.Order(StringComparer.OrdinalIgnoreCase).Select(f => $"\"{f}\"").ToList();
        var inline = string.Join(' ', quoted);
        if (inline.Length <= InlineLimit)
        {
            return inline;
        }

        var path = Path.Combine(Path.GetTempPath(), "quality-tsc-" + Guid.NewGuid().ToString("N") + ".rsp");
        File.WriteAllLines(path, quoted);
        _paths.Add(path);
        return $"@\"{path}\"";
    }

    public void Dispose()
    {
        foreach (var path in _paths)
        {
            File.Delete(path);
        }
    }
}
