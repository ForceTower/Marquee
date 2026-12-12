using Marquee.Data;
using Marquee.Library;
using Marquee.Playback;
using Marquee.Playback.Interop;
using Marquee.Playback.IO;
using Marquee.Playback.SpatialAudio;
using Marquee.Plex;
using Marquee.Shell;

namespace Marquee.Player;

internal sealed record PlaybackPlan(PlaybackRequest Request, EngineMode Engine, string? Note);

/// <summary>
/// Decides what to play and how: which file, which audio and subtitle tracks, where to start,
/// and which engine. Media Foundation is chosen only when it adds something mpv can't (real Dolby
/// Vision, DD+ Atmos objects, DTS:X objects) and can show the chosen subtitles. TrueHD Atmos
/// objects and surround as Spatial Sound speakers play with either engine, since Marquee plays
/// them itself.
/// </summary>
internal static class PlaybackPlanner
{
    /// <summary>The <c>--subtitle N</c> test flag: the subtitle to start the next plan with, whatever the preferences say.</summary>
    public static int? StartSubtitle { get; set; }

    /// <summary>The <c>--audio N</c> test flag: the audio track to start the next plan with, whatever the preferences say.</summary>
    public static int? StartAudio { get; set; }

    /// <summary>The <c>--start SECONDS</c> test flag: where the next plan starts, whatever the resume point.</summary>
    public static TimeSpan? StartAt { get; set; }

    /// <param name="opened">
    /// A file opened from Explorer that turned out to be this item's: the version it is and the path
    /// it was opened at. It plays from that path, so a Plex item's file doesn't need its server.
    /// </param>
    public static async Task<PlaybackPlan> PlanAsync(MediaItem item, bool resume, EngineMode? engine, TimeSpan? start = null, (MediaVersion Version, string Path)? opened = null)
    {
        var settings = App.Services.Settings.Current;
        var prefs = TrackPreferences.Load(item.Id);
        var version = opened?.Version ?? prefs.PickVersion(item) ?? throw new InvalidOperationException("This item has no playable file.");
        var details = await DetailsLoader.LoadAsync(item);
        var streams = details?.Versions.FirstOrDefault(v => v.Location == version.Location)?.Streams ?? [];

        string location = opened?.Path ?? (version.Location.StartsWith("plex:", StringComparison.Ordinal)
            ? App.Services.Plex.ResolveMedia(version.Location) ?? throw new InvalidOperationException("The Plex server for this item is offline.")
            : version.Location);
        if (!MediaFile.IsUrl(location) && !File.Exists(location))
        {
            throw new FileNotFoundException($"{Path.GetFileName(location)} isn't reachable. Is the drive or share connected?");
        }

        // For an episode the show's choice comes first. The player keeps episodes' choices with the
        // show, so one kept with the episode itself is older.
        var show = item is { Kind: ItemKind.Episode, ShowId: { } showId } ? ShowTrackPreferences.Load(showId) : null;
        int? audio = StartAudio ?? (show?.Audio is { } audioChoice ? MatchAudio(streams, audioChoice) : null) ?? prefs.Audio ?? PickAudio(streams, settings);
        var audioStream = streams.FirstOrDefault(s => s.Kind == StreamKind.Audio && s.Ordinal == audio);
        int? subtitle = StartSubtitle ?? PickSubtitle(streams, settings, prefs, show, audioStream);
        TimeSpan? testStart = StartAt;
        StartAudio = null;
        StartSubtitle = null;
        StartAt = null;

        var externals = new List<(string, string?, string)>();
        int embeddedSubtitles = streams.Count(s => s.Kind == StreamKind.Subtitle && s.Ordinal >= 0);
        if (PlexService.ParseRef(version.Location) is var (serverId, _) && App.Services.Plex.Server(serverId) is { Server.Online: true } server)
        {
            foreach (var external in streams.Where(s => s.Kind == StreamKind.Subtitle && s.ExternalKey is not null))
            {
                externals.Add((Pages.DetailParts.TrackLabel(external), external.LanguageTag, server.MediaUrl(external.ExternalKey!)));
            }
        }

        bool objects = settings.TrueHdAtmosObjects && audioStream is { Codec: "truehd", IsAtmos: true };
        var startAt = start ?? testStart ?? (resume && settings.Resume == ResumeMode.Always && item.InProgress && item.Progress < 0.95
            ? TimeSpan.FromMilliseconds(Math.Max(0, item.PositionMs - 3000))
            : TimeSpan.Zero);

        var request = new PlaybackRequest
        {
            Item = item,
            Version = version,
            Location = location,
            Start = startAt,
            Streams = streams,
            Chapters = details?.Chapters ?? [],
            Markers = details?.Markers ?? [],
            Audio = audio,
            Subtitle = subtitle,
            ExternalSubtitles = externals,
            PlayTrueHdAsObjects = objects,
        };

        bool automatic = engine is null or EngineMode.Automatic && settings.Engine == EngineMode.Automatic;
        bool dtsObjects = automatic && await DtsXObjectsAsync(settings, audioStream);
        var (chosen, note) = engine is { } forced and not EngineMode.Automatic
            ? (forced, null)
            : Route(request, settings, audioStream, dtsObjects);
        return new PlaybackPlan(request, chosen, note);
    }

    private static (EngineMode, string?) Route(PlaybackRequest r, AppSettings settings, StreamInfo? audio, bool dtsObjects)
    {
        if (settings.Engine != EngineMode.Automatic)
        {
            return (settings.Engine, null);
        }

        string container = (r.Version.Container ?? MediaFile.Extension(r.Location).TrimStart('.')).ToLowerInvariant();
        var video = r.Streams.FirstOrDefault(s => s.Kind == StreamKind.Video);
        string? codec = video?.Codec ?? r.Version.VideoCodec;
        bool mfCanPlay = MediaFoundationEngine.PlaysContainer(container) && codec is "hevc" or "h264";
        if (!mfCanPlay)
        {
            return (EngineMode.Mpv, null);
        }

        // On a dual-layer Blu-ray the Dolby Vision configuration is on the enhancement layer's stream.
        bool dolbyVision = settings.DolbyVision && r.Streams.Any(s => s.Kind == StreamKind.Video && s.DoviProfile is 5 or 7 or 8);
        bool dolbyObjects = audio is { Codec: "eac3", IsAtmos: true };
        if (!dolbyVision && !dolbyObjects && !dtsObjects)
        {
            return (EngineMode.Mpv, null);
        }

        if (r.Subtitle is int subtitle && !MediaFoundationEngine.CanShow(r, subtitle))
        {
            return (EngineMode.Mpv, dolbyVision
                ? "These subtitles play through mpv, so Dolby Vision is shown as HDR10."
                : "These subtitles play through mpv, so the audio plays without its Atmos or DTS:X objects.");
        }

        return (EngineMode.MediaFoundation, null);
    }

    /// <summary>
    /// Whether the chosen track is DTS:X that DTS Sound Unbound's decoder can play as objects, which
    /// needs a DTS spatial format on the output. Under any other (Dolby Atmos for Headphones, say)
    /// that decoder plays its bed, which mpv plays just as well.
    /// </summary>
    private static async Task<bool> DtsXObjectsAsync(AppSettings settings, StreamInfo? audio)
    {
        if (audio?.IsDtsX != true || !StoreCodecRuntime.HasDtsDecoder)
        {
            return false;
        }

        bool dtsFormat = await Task.Run(() => SpatialBeds.DtsSpatialFormatOn(SpatialChoice.DeviceName(settings)));
        Log.Info($"DTS:X objects: {(dtsFormat ? "yes, a DTS spatial format is on" : "no, the output's spatial format isn't a DTS one")}");
        return dtsFormat;
    }

    /// <summary>
    /// The preferred language if set, else the track the file marks as default. Within that
    /// language: Atmos first, then lossless, then the most channels.
    /// </summary>
    public static int? PickAudio(IReadOnlyList<StreamInfo> streams, AppSettings settings)
    {
        var audio = streams.Where(s => s.Kind == StreamKind.Audio).ToList();
        if (audio.Count == 0)
        {
            return null;
        }

        string? language = settings.PreferredAudioLanguage is { Length: > 0 } preferred
            ? preferred
            : Language.Key((audio.FirstOrDefault(a => a.Default) ?? audio[0]).LanguageTag);
        var candidates = audio.Where(a => Language.Key(a.LanguageTag) == language).ToList();
        if (candidates.Count == 0)
        {
            candidates = audio;
        }

        return Best(candidates).Ordinal;
    }

    /// <summary>The audio track in its language most like the one picked in another episode, if the file has that language.</summary>
    private static int? MatchAudio(IReadOnlyList<StreamInfo> streams, TrackChoice choice)
    {
        var candidates = streams.Where(s => s.Kind == StreamKind.Audio && choice.SameLanguage(s)).ToList();
        return candidates.Count == 0 ? null : Best(candidates, choice.Likeness).Ordinal;
    }

    private static StreamInfo Best(IEnumerable<StreamInfo> audio, Func<StreamInfo, int>? first = null) => audio
        .OrderByDescending(a => first?.Invoke(a) ?? 0)
        .ThenByDescending(a => a.IsAtmos)
        .ThenByDescending(a => a.Codec is "truehd" || a.Profile?.Contains("ma") == true || a.Codec is "flac" or "pcm")
        .ThenByDescending(a => a.Channels ?? 0)
        .ThenByDescending(a => a.Default)
        .First();

    /// <summary>
    /// The subtitle track most like the one picked in another episode: in its language, and forced
    /// or not as it was unless the name is the same.
    /// </summary>
    private static int? MatchSubtitle(IReadOnlyList<StreamInfo> streams, TrackChoice choice) =>
        ShowTrackPreferences.Numbered(streams, StreamKind.Subtitle)
            .Where(t => choice.SameLanguage(t.Stream) && (t.Stream.Forced == choice.Forced || choice.SameTitle(t.Stream)))
            .OrderByDescending(t => choice.Likeness(t.Stream))
            .ThenByDescending(t => t.Stream.Default)
            .Select(t => (int?)t.Ordinal)
            .FirstOrDefault();

    private static int? PickSubtitle(IReadOnlyList<StreamInfo> streams, AppSettings settings, TrackPreferences prefs, ShowTrackPreferences? show, StreamInfo? audio)
    {
        if (show is { SubtitlesOff: true })
        {
            return null;
        }

        if (show?.Subtitle is { } choice && MatchSubtitle(streams, choice) is int matched)
        {
            return matched;
        }

        if (prefs.Subtitle is int chosen)
        {
            return chosen == TrackPreferences.SubtitlesOff ? null : chosen;
        }

        var subtitles = streams.Where(s => s.Kind == StreamKind.Subtitle && s.Ordinal >= 0).ToList();
        string? audioLanguage = Language.Key(audio?.LanguageTag);
        switch (settings.Subtitles)
        {
            case SubtitleMode.ForcedOnly:
                var forced = subtitles.FirstOrDefault(s => s.Forced && (audioLanguage is null || Language.Key(s.LanguageTag) == audioLanguage));
                return forced?.Ordinal;
            case SubtitleMode.Always:
                string? wanted = settings.PreferredSubtitleLanguage is { Length: > 0 } l ? l : audioLanguage;
                var full = subtitles.FirstOrDefault(s => !s.Forced && Language.Key(s.LanguageTag) == wanted)
                           ?? subtitles.FirstOrDefault(s => !s.Forced);
                return full?.Ordinal;
            default:
                return null;
        }
    }
}
