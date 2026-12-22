using Jellyfin.Plugin.Jellystics.Models;
using Jellyfin.Plugin.Jellystics.Tracking;

namespace Jellyfin.Plugin.Jellystics.Tests;

/// <summary>Clients do not report their playback rate: a steady faster advance of the position must not read as seeking.</summary>
public class PlaybackSpeedTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 19, 0, 0, TimeSpan.Zero);
    private double _t, _pos;
    private readonly PlayTracker _tracker = new(new PlayRecord { Id = "p", UserId = "u", ItemId = "i" }, new PlayEvent(T0, PlayEventKind.Start, 0, false));

    /// <summary>Progress reports every 10 s with the position advancing at <paramref name="rate"/>.</summary>
    private PlaybackSpeedTests Play(double rate, int reports, double every = 10)
    {
        for (var i = 0; i < reports; i++) Report(every, every * rate);
        return this;
    }

    /// <summary>One report <paramref name="seconds"/> after the previous one, the position having moved by <paramref name="moved"/>.</summary>
    private PlaybackSpeedTests Report(double seconds, double moved, bool paused = false)
    {
        _t += seconds;
        _pos += moved;
        _tracker.Apply(new PlayEvent(T0.AddSeconds(_t), PlayEventKind.Progress, (long)(_pos * 10_000_000), paused));
        return this;
    }

    private void AssertSeeks(int count, long skippedMs) => Assert.Equal((count, skippedMs), (_tracker.Record.SeekCount, _tracker.Record.SkippedMs));

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void SteadyFasterPlaybackIsNotSeeking(double rate)
    {
        Play(rate, 60);
        AssertSeeks(0, 0);
        Assert.Equal(600_000, _tracker.Record.WatchedMs);
    }

    [Fact]
    public void JitterInTheReportIntervalIsTolerated()
    {
        for (var i = 0; i < 30; i++) Report(i % 2 == 0 ? 9.6 : 10.4, 20);
        AssertSeeks(0, 0);
    }

    [Fact]
    public void SpeedingUpDuringThePlayIsNotSeeking()
    {
        Play(1, 3).Play(2, 6).Play(1, 3).Play(2, 3);
        AssertSeeks(0, 0);
    }

    [Fact]
    public void ASkipDuringFasterPlaybackStillCounts()
    {
        Play(2, 6).Report(10, 110).Play(2, 3);   // 90 s skipped on top of the 2x advance
        AssertSeeks(1, 90_000);
    }

    [Fact]
    public void ASingleSmallSkipStillCounts()
    {
        Play(1, 3).Report(10, 20).Play(1, 3);   // one "+10 s" button press
        AssertSeeks(1, 10_000);
    }

    [Fact]
    public void ALargeSkipIsNeverTakenForASpeed()
    {
        Play(1, 2).Report(10, 100).Report(10, 100).Play(1, 2);
        AssertSeeks(2, 180_000);
    }

    [Fact]
    public void ASkipAfterSlowingDownAgainStillCounts()
    {
        Play(2, 4).Play(1, 3).Report(10, 20);
        AssertSeeks(1, 10_000);
    }
}
