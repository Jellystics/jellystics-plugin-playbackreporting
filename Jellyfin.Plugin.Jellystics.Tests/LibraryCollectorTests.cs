using System.Reflection;
using Jellyfin.Plugin.Jellystics.Collectors;
using Jellyfin.Plugin.Jellystics.Models;
using Jellyfin.Plugin.Jellystics.Storage;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.Jellystics.Tests;

/// <summary>ILibraryManager reduced to what the collector uses: the item events, the item lookup and the collection folders.</summary>
public class LibraryManagerProxy : DispatchProxy
{
    public readonly HashSet<Guid> Existing = new();
    public EventHandler<ItemChangeEventArgs>? Removed;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case "add_ItemRemoved": Removed += (EventHandler<ItemChangeEventArgs>)args![0]!; return null;
            case "remove_ItemRemoved": Removed -= (EventHandler<ItemChangeEventArgs>)args![0]!; return null;
            case "GetItemById" when !targetMethod.IsGenericMethod:
                return Existing.Contains((Guid)args![0]!) ? new Episode { Id = (Guid)args[0]! } : null;
            case "GetCollectionFolders": return new List<Folder>();
            default: return null;
        }
    }
}

public class LibraryCollectorTests
{
    private static readonly Guid Show = Guid.NewGuid(), OtherShow = Guid.NewGuid(), Album = Guid.NewGuid();
    private static readonly Guid Ep1 = Guid.NewGuid(), Ep2 = Guid.NewGuid(), Other = Guid.NewGuid(), Track = Guid.NewGuid();
    private static readonly string Library = Guid.NewGuid().ToString("N");

    private static string N(Guid id) => id.ToString("N");

    private sealed class Rig : IAsyncDisposable
    {
        private readonly TempDb _db = new();
        private readonly WriteQueue _queue = new(NullLogger<WriteQueue>.Instance);
        private readonly ILibraryManager _manager = DispatchProxy.Create<ILibraryManager, LibraryManagerProxy>();
        public readonly TestClock Clock = new();
        public AnnexStore Store { get; private set; } = null!;
        public LibraryManagerProxy Server => (LibraryManagerProxy)(object)_manager;

        public static async Task<Rig> Start()
        {
            var rig = new Rig();
            rig.Store = new AnnexStore(rig._db.Db);
            rig.Store.SetMeta("catalog_snapshot_done", "1");
            await rig._queue.StartAsync(default);
            await new LibraryCollector(rig._manager, rig.Store, rig._queue, rig.Clock, NullLogger<LibraryCollector>.Instance).StartAsync(default);
            rig.Clock.Advance(TimeSpan.FromDays(-1));
            rig.Known(Ep1, "Episode", series: Show);
            rig.Known(Ep2, "Episode", series: Show, kind: "added");
            rig.Known(Other, "Episode", series: OtherShow);
            rig.Known(Track, "Audio", album: Album);
            rig.Clock.Advance(TimeSpan.FromDays(1));
            return rig;
        }

        private void Known(Guid item, string type, Guid? series = null, Guid? album = null, string kind = "present") =>
            Store.UpsertLibrary(new[]
            {
                new LibraryEventRecord
                {
                    Id = (kind == "present" ? "present-" : "add-") + N(item), Kind = kind, At = Clock.UtcNow, ItemId = N(item), ItemType = type,
                    ItemName = type + " name", SeriesId = series is { } s ? N(s) : null, AlbumId = album is { } a ? N(a) : null,
                    LibraryId = Library, RunTimeTicks = 42, SizeBytes = 1000,
                },
            });

        public void Remove(BaseItem item) => Server.Removed!(_manager, new ItemChangeEventArgs { Item = item });

        public async Task<IReadOnlyList<LibraryEventRecord>> Removals()
        {
            await _queue.FlushAsync();
            return Store.LibrarySince(0, 100).Where(e => e.Kind == "removed").ToList();
        }

        public async ValueTask DisposeAsync()
        {
            await _queue.StopAsync(default);
            _db.Dispose();
        }
    }

    private static string[] Ids(IEnumerable<LibraryEventRecord> rows) => rows.Select(r => r.ItemId).Order().ToArray();

    private static string[] Ids(params Guid[] ids) => ids.Select(N).Order().ToArray();

    [Fact]
    public async Task DeletingASeriesRemovesItsKnownEpisodes()
    {
        await using var rig = await Rig.Start();
        rig.Server.Existing.Add(Other);
        rig.Remove(new Series { Id = Show });   // 10.11 reports the series only
        var removed = await rig.Removals();
        Assert.Equal(Ids(Show, Ep1, Ep2), Ids(removed));
        var ep = removed.Single(r => r.ItemId == N(Ep1));
        Assert.Equal(("Episode", "Episode name", N(Show), Library, 42L, 1000L), (ep.ItemType, ep.ItemName, ep.SeriesId, ep.LibraryId, ep.RunTimeTicks!.Value, ep.SizeBytes!.Value));
        Assert.Equal(rig.Clock.UtcNow, ep.At);
    }

    [Fact]
    public async Task DeletingASeasonRemovesOnlyTheEpisodesThatLeftTheLibrary()
    {
        await using var rig = await Rig.Start();
        rig.Server.Existing.Add(Ep2);   // in another season
        rig.Server.Existing.Add(Other);
        rig.Remove(new Season { Id = Guid.NewGuid(), SeriesId = Show });
        Assert.Equal(Ids(Ep1), Ids(await rig.Removals()));
    }

    [Fact]
    public async Task DeletingAnAlbumRemovesItsKnownTracks()
    {
        await using var rig = await Rig.Start();
        rig.Remove(new MusicAlbum { Id = Album });
        Assert.Equal(Ids(Album, Track), Ids(await rig.Removals()));
    }

    [Theory]
    [InlineData(true)]    // 12.x DeleteItem: the children, then the folder
    [InlineData(false)]   // the folder first
    public async Task ChildrenReportedByTheServerAreRemovedOnce(bool childrenFirst)
    {
        await using var rig = await Rig.Start();
        var series = new Series { Id = Show };
        BaseItem[] children = { new Episode { Id = Ep1, SeriesId = Show }, new Episode { Id = Ep2, SeriesId = Show } };
        if (!childrenFirst) rig.Remove(series);
        foreach (var child in children)
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(1));
            rig.Remove(child);
        }

        if (childrenFirst) rig.Remove(series);
        Assert.Equal(Ids(Show, Ep1, Ep2), Ids(await rig.Removals()));
    }

    [Fact]
    public async Task AnEpisodeRemovedWithItsSeriesIsAddedAgainWhenItComesBack()
    {
        await using var rig = await Rig.Start();
        rig.Remove(new Series { Id = Show });
        await rig.Removals();
        rig.Clock.Advance(TimeSpan.FromHours(1));
        rig.Store.UpsertLibrary(new[] { new LibraryEventRecord { Id = "add-" + N(Ep2), Kind = "added", At = rig.Clock.UtcNow, ItemId = N(Ep2) } });   // Ep2 had a live add
        Assert.Equal(new[] { "removed", "added" }, rig.Store.LibrarySince(0, 100).Where(e => e.ItemId == N(Ep2)).Select(e => e.Kind).TakeLast(2));
    }
}
