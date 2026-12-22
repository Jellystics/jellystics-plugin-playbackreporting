using Jellyfin.Plugin.Jellystics.Models;
using Jellyfin.Plugin.Jellystics.Tracking;

namespace Jellyfin.Plugin.Jellystics.Tests;

/// <summary>Two streams on one device and user (two browser tabs): still one open play, without the two cutting each other up.</summary>
public class TwoStreamsTests
{
    private readonly TestClock _clock = new();
    private readonly PlaySessionRegistry _registry;
    private readonly List<PlayRecord> _closed = new();

    public TwoStreamsTests() => _registry = new PlaySessionRegistry(_clock);

    private void Event(string item, PlayEventKind kind, double position, bool paused = false) =>
        _closed.AddRange(_registry.OnEventNow("session-" + item, "dev|u",
            () => new PlayRecord { Id = Guid.NewGuid().ToString("N"), UserId = "u", ItemId = item },
            new PlayEvent(default, kind, (long)(position * 10_000_000), paused)));

    /// <summary>Advances time in 5 s steps, the given streams reporting in turn every 10 s and the sweeper running every 30 s.</summary>
    private void Run(int seconds, double from, params (string Item, bool Paused)[] streams)
    {
        for (var s = 5; s <= seconds; s += 5)
        {
            _clock.Advance(TimeSpan.FromSeconds(5));
            var index = s / 5 % 2;
            if (index < streams.Length) Event(streams[index].Item, PlayEventKind.Progress, streams[index].Paused ? from : from + s, streams[index].Paused);
            if (s % 30 == 0) _closed.AddRange(_registry.Sweep());
        }
    }

    private void StartBoth()
    {
        Event("music", PlayEventKind.Start, 0);
        Event("movie", PlayEventKind.Start, 0);
    }

    [Fact]
    public void TheNewestStreamKeepsTheDeviceWhileItPlays()
    {
        StartBoth();
        Run(1800, 0, ("music", false), ("movie", false));
        Assert.Equal("music", Assert.Single(_closed).ItemId);   // replaced once, never reopened
        var movie = Assert.Single(_registry.TakeDirtyOpen());
        Assert.Equal("movie", movie.ItemId);
        Assert.InRange(movie.WatchedMs, 1_790_000, 1_800_000);
    }

    [Fact]
    public void AReplacedStreamComesBackOnceTheOtherStops()
    {
        StartBoth();
        Run(60, 0, ("movie", false), ("movie", false));
        Event("movie", PlayEventKind.Stop, 60);
        Run(180, 60, ("music", false), ("music", false));
        Assert.Equal("music", Assert.Single(_registry.TakeDirtyOpen()).ItemId);
    }

    [Theory]
    [InlineData(true)]    // the newer stream is paused
    [InlineData(false)]   // or no longer reports at all (its stop was lost)
    public void APausedOrSilentStreamDoesNotHoldTheDevice(bool paused)
    {
        StartBoth();
        if (paused) Run(300, 0, ("music", false), ("movie", true));
        else Run(240, 0, ("music", false));
        Assert.Equal("music", Assert.Single(_registry.TakeDirtyOpen()).ItemId);
    }

    [Fact]
    public void AThirdStreamAlsoHoldsBackTheFirst()
    {
        StartBoth();
        Event("episode", PlayEventKind.Start, 0);
        Run(600, 0, ("music", false), ("episode", false));
        Assert.Equal(new[] { "music", "movie" }, _closed.Select(p => p.ItemId));
    }
}
