namespace Jellyfin.Plugin.Jellystics.Tests;

/// <summary>
/// The release zips only the plugin dll: everything it references must be provided by the server, in a version at least
/// as high as the one referenced. These are the versions of Jellyfin 10.11.0, the targetAbi the manifest announces.
/// Skipped in the Jellyfin 12 compatibility build (-p:Jellyfin12=true), which is never released.
/// </summary>
public class HostCompatibilityTests
{
#if !JELLYFIN12
    private static readonly Version Jellyfin = new(10, 11, 0, 0);
    private static readonly Version Sqlite = new(9, 0, 10, 0);
    private static readonly Version DotNet = new(9, 0, 10, 0);

    [Fact]
    public void NoReferenceIsNewerThanWhatTheOldestSupportedServerShips()
    {
        var tooNew = typeof(Plugin).Assembly.GetReferencedAssemblies()
            .Where(r => MaxShipped(r.Name!) is not { } max || r.Version > max)
            .Select(r => $"{r.Name} {r.Version}")
            .ToArray();
        Assert.Empty(tooNew);
    }

    /// <summary>Highest version Jellyfin 10.11.0 provides, or null for an assembly the server does not ship at all.</summary>
    private static Version? MaxShipped(string name) => name switch
    {
        "Microsoft.Data.Sqlite" => Sqlite,
        _ when name.StartsWith("MediaBrowser.", StringComparison.Ordinal) || name.StartsWith("Jellyfin.", StringComparison.Ordinal) => Jellyfin,
        _ when name.StartsWith("Microsoft.", StringComparison.Ordinal) || name.StartsWith("System.", StringComparison.Ordinal) => DotNet,
        _ => null,
    };
#endif
}
