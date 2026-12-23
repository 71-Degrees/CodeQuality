/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

namespace CodeQuality.Quality;

/// <summary>
/// One run at a time writes the reports folder. The pre-push gate runs the script check and the smell check side by side, and both write the same files (state, timeline,
/// latest report, dashboard); without turns the second one found a file in use, ended with an error, and the gate reported its passed check as failed (CrateDigger, 2026-12-23).
/// The lock is a file held open, so it also ends when the run that holds it is stopped.
/// </summary>
internal static class ReportLock
{
    internal const string FileName = "quality-reports.lock";

    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(100);

    /// <summary>Waits for the other run to finish writing, at most <paramref name="patience"/>; throws <see cref="TimeoutException"/> after that.</summary>
    internal static async Task<IDisposable> TakeAsync(string folder, TimeSpan patience)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        for (var waited = TimeSpan.Zero; waited < patience; waited += Retry)
        {
            if (TryOpen(path) is { } held)
            {
                return held;
            }

            await Task.Delay(Retry);
        }

        throw new TimeoutException($"Another quality run has been writing {folder} for over {patience.TotalSeconds:0} s.");
    }

    private static FileStream? TryOpen(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;   // held by another run: the caller waits and asks again
        }
    }
}
