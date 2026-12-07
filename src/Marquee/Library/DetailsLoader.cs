using System.Text.Json;
using Marquee.Data;
using Marquee.Plex;
using Marquee.Shell;

namespace Marquee.Library;

/// <summary>
/// Full details (cast, streams, chapters, markers) for an item. Cached in the database; Plex items
/// are refetched when the cache is older than a day or the item changed on the server.
/// </summary>
internal static class DetailsLoader
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    public static ItemDetails? Cached(MediaItem item)
    {
        if (item.DetailsJson is not { } json)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ItemDetails>(json, LibraryDatabase.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<ItemDetails?> LoadAsync(MediaItem item, bool force = false)
    {
        var cached = Cached(item);
        if (!item.IsPlex || (cached is not null && IsFresh(item) && !force))
        {
            return cached;
        }

        string? serverId = PlexMapper.ServerId(item.Id);
        string? ratingKey = PlexMapper.RatingKey(item.Id);
        if (App.Services.Plex.Server(serverId) is not { Server.Online: true } server || ratingKey is null)
        {
            return cached;
        }

        try
        {
            using var doc = await server.GetAsync($"/library/metadata/{ratingKey}?includeChapters=1&includeMarkers=1", CancellationToken.None);
            var json = doc.RootElement.GetProperty("MediaContainer").Arr("Metadata").FirstOrDefault();
            return json.ValueKind == JsonValueKind.Undefined ? cached : Save(item.Id, json, server.Server.Id);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            Log.Error($"Details for {item.Id}", ex);
            return cached;
        }
    }

    /// <summary>
    /// Loads the details of every Plex item whose cache is missing or stale, one request per server
    /// (Plex takes a comma-separated list of rating keys). Returns the ids it saved.
    /// </summary>
    public static async Task<IReadOnlyList<string>> LoadManyAsync(IEnumerable<MediaItem> items)
    {
        var saved = new List<string>();
        foreach (var group in items.Where(i => i.IsPlex && (i.DetailsJson is null || !IsFresh(i))).GroupBy(i => PlexMapper.ServerId(i.Id)))
        {
            if (App.Services.Plex.Server(group.Key) is not { Server.Online: true } server)
            {
                continue;
            }

            foreach (var chunk in group.Chunk(50))
            {
                string keys = string.Join(',', chunk.Select(i => PlexMapper.RatingKey(i.Id)));
                try
                {
                    using var doc = await server.GetAsync($"/library/metadata/{keys}?includeChapters=1&includeMarkers=1", CancellationToken.None);
                    foreach (var json in doc.RootElement.GetProperty("MediaContainer").Arr("Metadata"))
                    {
                        if (json.Str("ratingKey") is { } key)
                        {
                            string id = PlexMapper.ItemId(server.Server.Id, key);
                            Save(id, json, server.Server.Id);
                            saved.Add(id);
                        }
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                {
                    Log.Error($"Details for {chunk.Length} items on {server.Server.Name}", ex);
                }
            }
        }

        return saved;
    }

    private static bool IsFresh(MediaItem item) =>
        item.DetailsAt is { } at && DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(at) < MaxAge;

    private static ItemDetails Save(string id, JsonElement json, string serverId)
    {
        var (details, range, audio) = PlexMapper.ToDetails(json, serverId);
        App.Services.Db.SaveDetails(id, details, range, audio);
        if (json.Arr("Image").FirstOrDefault(i => i.Str("type") == "clearLogo").Str("url") is { } logo)
        {
            App.Services.Db.SaveLogo(id, $"plex:{serverId}:{logo}");
        }

        return details;
    }
}
