/*
 * ---------------------------------------------------------------------------
 * Copyright © 2026 71 Degrees. All rights reserved.
 * ---------------------------------------------------------------------------
 */

using CodeQuality.Quality;

namespace CodeQuality.Quality.Tests;

/// <summary>Two runs side by side take turns writing the reports folder.</summary>
public sealed class ReportLockTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "report-lock-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task ASecondRun_WaitsUntilTheFirstHasWritten()
    {
        var first = await ReportLock.TakeAsync(_folder, TimeSpan.FromSeconds(5));
        var second = ReportLock.TakeAsync(_folder, TimeSpan.FromSeconds(30));
        await Task.Delay(300);
        Assert.False(second.IsCompleted);

        first.Dispose();
        (await second).Dispose();
    }

    [Fact]
    public async Task ARunThatNeverGetsItsTurn_SaysSo()
    {
        using var first = await ReportLock.TakeAsync(_folder, TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<TimeoutException>(() => ReportLock.TakeAsync(_folder, TimeSpan.FromMilliseconds(300)));
    }
}
