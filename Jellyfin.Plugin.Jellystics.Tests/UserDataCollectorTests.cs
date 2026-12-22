using System.Reflection;
using Jellyfin.Plugin.Jellystics.Collectors;
using Jellyfin.Plugin.Jellystics.Storage;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.Jellystics.Tests;

/// <summary>IUserDataManager reduced to its event: the collector only subscribes.</summary>
public class UserDataManagerProxy : DispatchProxy
{
    public EventHandler<UserDataSaveEventArgs>? Saved;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == "add_UserDataSaved") Saved += (EventHandler<UserDataSaveEventArgs>)args![0]!;
        else if (targetMethod.Name == "remove_UserDataSaved") Saved -= (EventHandler<UserDataSaveEventArgs>)args![0]!;
        return null;
    }
}

/// <summary>Replays the saves SessionManager makes for one playback (Jellyfin 10.11 and 12.x).</summary>
public class UserDataCollectorTests
{
    private const UserDataSaveReason Start = UserDataSaveReason.PlaybackStart;
    private const UserDataSaveReason Progress = UserDataSaveReason.PlaybackProgress;
    private const UserDataSaveReason Finished = UserDataSaveReason.PlaybackFinished;

    private static async Task<string[]> Record(params (UserDataSaveReason Reason, bool Played)[] saves)
    {
        using var t = new TempDb();
        var store = new AnnexStore(t.Db);
        var queue = new WriteQueue(NullLogger<WriteQueue>.Instance);
        await queue.StartAsync(default);
        var manager = DispatchProxy.Create<IUserDataManager, UserDataManagerProxy>();
        var clock = new TestClock();
        var collector = new UserDataCollector(manager, store, queue, clock, NullLogger<UserDataCollector>.Instance);
        await collector.StartAsync(default);
        var user = Guid.NewGuid();
        var movie = new Movie { Id = Guid.NewGuid() };
        foreach (var (reason, played) in saves)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            ((UserDataManagerProxy)(object)manager).Saved!(manager,
                new UserDataSaveEventArgs { UserId = user, Item = movie, SaveReason = reason, UserData = new UserItemData { Key = "k", Played = played } });
        }

        await queue.FlushAsync();
        var events = store.UserDataSince(0, 100).Select(e => $"{e.Kind}/{e.Reason}").ToArray();
        await queue.StopAsync(default);
        return events;
    }

    [Fact]
    public async Task FirstWatchRecordsOnePlayedWhenProgressCrossesTheThreshold() =>
        Assert.Equal(new[] { "played/PlaybackProgress" },
            await Record((Start, false), (Progress, false), (Progress, true), (Progress, true), (Finished, true)));

    [Fact]
    public async Task StopPastTheThresholdWithoutAProgressRecordsOnePlayed() =>
        Assert.Equal(new[] { "played/PlaybackFinished" }, await Record((Start, false), (Progress, false), (Finished, true)));

    [Fact]
    public async Task RewatchOn1011RecordsUnplayedThenOnePlayed()
    {
        // 10.11 resets Played at the start of a resumable item.
        var events = await Record(
            (UserDataSaveReason.TogglePlayed, true),
            (Start, false), (Progress, false), (Progress, true), (Finished, true));
        Assert.Equal(new[] { "played/TogglePlayed", "unplayed/PlaybackStart", "played/PlaybackProgress" }, events);
    }

    [Fact]
    public async Task RewatchOn12RecordsNothingSinceTheMarkDoesNotChange() =>
        Assert.Equal(new[] { "played/TogglePlayed" }, await Record(
            (UserDataSaveReason.TogglePlayed, true), (Start, true), (Progress, true), (Finished, true)));

    [Fact]
    public async Task ItemMarkedPlayedAtStartRecordsOnePlayed() =>
        Assert.Equal(new[] { "played/PlaybackStart" }, await Record((Start, true), (Progress, true), (Finished, true)));

    [Fact]
    public async Task UnfinishedWatchRecordsNothing() =>
        Assert.Empty(await Record((Start, false), (Progress, false), (Finished, false)));
}
