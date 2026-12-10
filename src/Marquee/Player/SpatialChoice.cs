using Marquee.Data;
using Marquee.Playback.Demuxing;
using Marquee.Playback.Matroska;
using Marquee.Playback.SpatialAudio;
using Marquee.Shell;

namespace Marquee.Player;

/// <summary>
/// An audio track Marquee plays itself through Spatial Sound beside an engine's video: TrueHD Atmos
/// as objects, or surround the output would mix down to stereo as one speaker per channel.
/// </summary>
internal sealed record SpatialChoice(MediaTrack Track, Func<IAtmosDecoder> Decoder, string Label)
{
    /// <summary>
    /// How the chosen track plays: through Spatial Sound (a choice), or through the engine, with the
    /// reason when Spatial Sound speakers were considered.
    /// </summary>
    /// <param name="windowsDts">The engine sends DTS to DTS Sound Unbound's decoder (Media Foundation).</param>
    /// <param name="windowsDolby">The engine sends DD+ to Windows' Dolby decoder, which renders DD+ Atmos as objects (Media Foundation).</param>
    public static (SpatialChoice? Choice, string? Reason) For(IDemuxer demuxer, MediaTrack chosen, bool objects, AppSettings settings, bool windowsDts, bool windowsDolby)
    {
        if (objects && chosen.CodecId == "A_TRUEHD")
        {
            return (new(chosen, () => new TrueHdAtmosDecoder(), "TrueHD Atmos objects"), null);
        }

        if (!settings.SurroundInSpatialSound || !IsSurround(chosen.CodecId, chosen.Channels))
        {
            return (null, null);
        }

        var decision = SpatialBeds.Decide(demuxer, chosen, DeviceName(settings), windowsDts, windowsDolby);
        Log.Info($"Spatial Sound speakers for audio #{chosen.Number} ({chosen.CodecId}): {(decision.Use ? "yes" : "no")}, {decision.Reason}");
        return decision.Use
            ? (new(chosen, () => new ChannelBedDecoder(chosen), $"{decision.Layout} as Spatial Sound speakers"), null)
            : (null, decision.Reason);
    }

    /// <summary>The output picked in Settings, by name; null follows Windows' default.</summary>
    public static string? DeviceName(AppSettings settings) => settings.AudioDevice is { Length: > 0 } name ? name : null;

    /// <summary>A track Marquee can decode with more than two channels, or an unknown count (TrueHD often says none).</summary>
    public static bool IsSurround(string codecId, int channels) =>
        FfmpegAudioDecoder.CanDecode(codecId) && channels is 0 or > 2;

    /// <summary>The same, from the library's stream info (Plex's codec names).</summary>
    public static bool IsSurround(StreamInfo stream) =>
        stream.Channels is null or > 2 &&
        stream.Codec is "eac3" or "ac3" or "aac" or "truehd" or "mlp" or "dca" or "dts" or "flac" or "opus";
}
