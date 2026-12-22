using Jellyfin.Plugin.Jellystics.Models;
using Jellyfin.Plugin.Jellystics.Storage;

namespace Jellyfin.Plugin.Jellystics.Tests;

public class LateCheckpointTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 19, 0, 0, TimeSpan.Zero);

    private static PlayRecord Play(string state, long watched) =>
        new() { Id = "p", UserId = "u", ItemId = "i", StartedAt = T0, LastEventAt = T0, WatchedMs = watched, State = state };

    // A checkpoint snapshot taken just before a stop can be queued after the closed play.
    [Fact]
    public void ACheckpointWrittenAfterTheStopDoesNotReopenThePlay()
    {
        using var t = new TempDb();
        var store = new PlayStore(t.Db);
        store.Upsert(new[] { Play(PlayStates.Closed, 60_000) });
        var version = store.Get("p")!.Version;
        store.Upsert(new[] { Play(PlayStates.Open, 45_000) });
        var play = store.Get("p")!;
        Assert.Equal((PlayStates.Closed, 60_000L, version), (play.State, play.WatchedMs, play.Version));
    }

    [Fact]
    public void OpenAndClosedPlaysAreStillUpdated()
    {
        using var t = new TempDb();
        var store = new PlayStore(t.Db);
        store.Upsert(new[] { Play(PlayStates.Open, 15_000) });
        store.Upsert(new[] { Play(PlayStates.Open, 30_000) });
        Assert.Equal(30_000, store.Get("p")!.WatchedMs);
        store.Upsert(new[] { Play(PlayStates.Closed, 40_000) });
        store.Upsert(new[] { Play(PlayStates.Closed, 41_000) });
        Assert.Equal((PlayStates.Closed, 41_000L), (store.Get("p")!.State, store.Get("p")!.WatchedMs));
    }
}
