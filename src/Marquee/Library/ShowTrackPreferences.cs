using System.Text.Json;
using Marquee.Data;

namespace Marquee.Library;

/// <summary>What a picked track is, so the same kind of track can be found in another file.</summary>
/// <param name="Language">The language key (<see cref="Playback.Language.Key"/>); <paramref name="Tag"/> keeps the regional variant.</param>
internal sealed record TrackChoice(string? Language, string? Tag, string? Title, string? Codec, int? Channels, bool Forced, bool External)
{
    public static TrackChoice Of(StreamInfo stream) => new(
        Playback.Language.Key(stream.LanguageTag), stream.LanguageTag, stream.Title, stream.Codec, stream.Channels, stream.Forced, stream.ExternalKey is not null);

    public bool SameLanguage(StreamInfo stream) => Playback.Language.Key(stream.LanguageTag) == Language;

    /// <summary>
    /// A track with the same name is most likely the same track of the same release, even where its
    /// forced flag differs from one episode to the next.
    /// </summary>
    public bool SameTitle(StreamInfo stream) => Title is not null && string.Equals(stream.Title, Title, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How like the picked track a track is, by weight: the same name over the same forced flag,
    /// over the same regional variant ("pt-BR" and "pt" share a language), over codec, channels and
    /// being embedded or a sidecar.
    /// </summary>
    public int Likeness(StreamInfo stream) =>
        (SameTitle(stream) ? 16 : 0)
        + (stream.Forced == Forced ? 8 : 0)
        + (string.Equals(stream.LanguageTag, Tag, StringComparison.OrdinalIgnoreCase) ? 4 : 0)
        + (string.Equals(stream.Codec, Codec, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
        + (stream.Channels == Channels ? 1 : 0)
        + (stream.ExternalKey is not null == External ? 1 : 0);
}

/// <summary>
/// The audio and subtitles last picked in one of a show's episodes, kept for all of its episodes.
/// Episode files don't always order their tracks the same way, so a choice is kept as what the
/// track is (<see cref="TrackChoice"/>) and matched in each file.
/// </summary>
internal sealed record ShowTrackPreferences(TrackChoice? Audio, TrackChoice? Subtitle, bool SubtitlesOff)
{
    public static ShowTrackPreferences Load(string showId)
    {
        try
        {
            return App.Services.Db.GetMeta($"show-tracks:{showId}") is { } json
                ? JsonSerializer.Deserialize<ShowTrackPreferences>(json, LibraryDatabase.Json) ?? new(null, null, false)
                : new(null, null, false);
        }
        catch (JsonException)
        {
            return new(null, null, false);
        }
    }

    public void Save(string showId) =>
        App.Services.Db.SetMeta($"show-tracks:{showId}", JsonSerializer.Serialize(this, LibraryDatabase.Json));

    /// <summary>
    /// A file's tracks of one kind with the ordinals the engines give them: subtitles number Plex's
    /// sidecar files after the embedded tracks.
    /// </summary>
    public static IEnumerable<(StreamInfo Stream, int Ordinal)> Numbered(IReadOnlyList<StreamInfo> streams, StreamKind kind)
    {
        var embedded = streams.Where(s => s.Kind == kind && s.Ordinal >= 0).ToList();
        var sidecars = streams.Where(s => s.Kind == kind && s.ExternalKey is not null);
        return embedded.Select(s => (s, s.Ordinal)).Concat(sidecars.Select((s, i) => (s, embedded.Count + i)));
    }
}
