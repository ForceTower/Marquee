using System.Text.Json;

namespace Marquee.Data;

public enum EngineMode
{
    Automatic,
    Mpv,
    MediaFoundation,
}

public enum SubtitleMode
{
    Off,
    ForcedOnly,
    Always,
}

public enum ResumeMode
{
    Always,
    Never,
}

/// <summary>What happens when an episode plays to its very end, whether or not up next was cancelled.</summary>
public enum EpisodeEndAction
{
    PlayNext,

    /// <summary>The player closes onto the show's page.</summary>
    ShowPage,
}

public enum DynamicRangeMatching
{
    Off,

    /// <summary>HDR and Dolby Vision video turn Windows HDR on; other video leaves it as it was.</summary>
    HdrVideo,

    /// <summary>HDR on for HDR video and off for SDR video.</summary>
    EveryVideo,
}

public sealed class AppSettings
{
    public string Accent { get; set; } = "#F5B544";

    public EngineMode Engine { get; set; } = EngineMode.Automatic;

    /// <summary>When Media Foundation can't open or play a file, mpv carries on from the same point.</summary>
    public bool FallBackToMpv { get; set; } = true;
    public bool DolbyVision { get; set; } = true;
    public bool TrueHdAtmosObjects { get; set; } = true;

    /// <summary>
    /// Play 5.1 and 7.1 tracks as Spatial Sound speakers when the output has Spatial Sound on but
    /// would mix them down to stereo (a headset with Dolby Atmos for Headphones, say).
    /// </summary>
    public bool SurroundInSpatialSound { get; set; } = true;
    public string HardwareDecoding { get; set; } = "auto-safe";
    public string ToneMapping { get; set; } = "auto";
    public bool LoadMpvConfig { get; set; } = true;

    /// <summary>Switch the display's HDR to suit the video, and back when playback ends.</summary>
    public DynamicRangeMatching MatchDynamicRange { get; set; } = DynamicRangeMatching.HdrVideo;

    /// <summary>Switch the display to a refresh rate that's a whole multiple of the video's frame rate.</summary>
    public bool MatchFrameRate { get; set; }

    /// <summary>Audio endpoint by name (GUIDs change when Windows re-enumerates devices); null follows Windows.</summary>
    public string? AudioDevice { get; set; }
    public bool ExclusiveAudio { get; set; }
    public double Volume { get; set; } = 100;
    public int AtmosLipSyncMs { get; set; }

    public string PreferredAudioLanguage { get; set; } = "";
    public string PreferredSubtitleLanguage { get; set; } = "";
    public SubtitleMode Subtitles { get; set; } = SubtitleMode.ForcedOnly;

    /// <summary>Plain-text subtitle colours, "#RRGGBB". ASS keeps its own styles; PGS and VobSub are pictures.</summary>
    public string SubtitleColor { get; set; } = "#FFFFFF";
    public string SubtitleOutlineColor { get; set; } = "#000000";

    /// <summary>The up next countdown over the final credits; 0 shows no countdown.</summary>
    public int AutoPlayNextSeconds { get; set; } = 10;

    public EpisodeEndAction AtEpisodeEnd { get; set; } = EpisodeEndAction.PlayNext;

    /// <summary>Jump past an intro marker when playback reaches it.</summary>
    public bool SkipIntros { get; set; }

    /// <summary>Jump past a credits marker when playback reaches it; an episode's final credits go to the next one.</summary>
    public bool SkipCredits { get; set; }

    /// <summary>Skip and up next show by themselves for a few seconds when they come up, not only with the controls.</summary>
    public bool PopUpPrompts { get; set; } = true;

    public ResumeMode Resume { get; set; } = ResumeMode.Always;
    public bool CompactOnFocusLoss { get; set; }

    /// <summary>Where the mini player was last, so it comes back there.</summary>
    public MiniPlayerPlacement? MiniPlayer { get; set; }

    public string MetadataLanguage { get; set; } = "en";
}

/// <summary>The mini player's picture in physical screen pixels; its height follows the video's aspect ratio.</summary>
public sealed record MiniPlayerPlacement(int X, int Y, int Width);

public sealed class SettingsStore
{
    private const string Key = "settings";
    private readonly LibraryDatabase _db;

    public SettingsStore(LibraryDatabase db)
    {
        _db = db;
        Current = TryLoad() ?? new AppSettings();
    }

    public AppSettings Current { get; }

    public event Action? Changed;

    public void Update(Action<AppSettings> change)
    {
        change(Current);
        _db.SetMeta(Key, JsonSerializer.Serialize(Current, LibraryDatabase.Json));
        Changed?.Invoke();
    }

    private AppSettings? TryLoad()
    {
        try
        {
            return _db.GetMeta(Key) is { } json ? JsonSerializer.Deserialize<AppSettings>(json, LibraryDatabase.Json) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
