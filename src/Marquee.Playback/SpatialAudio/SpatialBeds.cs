using Marquee.Playback.Demuxing;
using Marquee.Playback.Matroska;

namespace Marquee.Playback.SpatialAudio;

/// <summary>Whether to play a channel-based track as speakers in Spatial Sound, and why; <paramref name="Layout"/> is "5.1" or the like.</summary>
internal sealed record BedDecision(bool Use, string Reason, string? Layout = null);

/// <summary>
/// Decides when Marquee plays channel-based audio (5.1, 7.1) itself, as one static Spatial Sound
/// object per speaker, rather than leaving it to the engine (Media Foundation or mpv).
///
/// A headset endpoint with Dolby Atmos for Headphones or Windows Sonic on can run a stereo mix
/// format and refuse 5.1 and 7.1 in shared mode, so Windows' decoders and renderer, or mpv, mix
/// channel audio down to stereo before the spatial renderer sees it; only object audio reaches it.
/// Static objects don't go through that mix, so each channel is placed as its speaker.
/// </summary>
internal static class SpatialBeds
{
    /// <summary>The track's real layout, from decoding its first frames.</summary>
    private sealed record Layout(int Channels, ulong Mask, int SampleRate, bool HasObjects);

    /// <param name="deviceName">The output the engine plays on, by name; null is Windows' default.</param>
    /// <param name="windowsDts">DTS goes to DTS Sound Unbound's decoder, which can output DTS:X objects.</param>
    /// <param name="windowsDolby">
    /// DD+ goes to Windows' Dolby decoder, which renders DD+ Atmos as objects (Media Foundation).
    /// Without it (mpv), DD+ Atmos is only its channel bed, like any other DD+.
    /// </param>
    public static BedDecision Decide(IDemuxer demuxer, MediaTrack track, string? deviceName, bool windowsDts, bool windowsDolby = true)
    {
        if (!FfmpegAudioDecoder.CanDecode(track.CodecId))
        {
            return new(false, $"{track.CodecId} isn't decoded by Marquee");
        }

        if (track.Channels is > 0 and <= 2)
        {
            return new(false, "stereo");
        }

        if (!FfmpegLibraries.TryLoad(out string? error))
        {
            return new(false, $"FFmpeg libraries unavailable ({error})");
        }

        if (Probe(demuxer, track) is not { } layout)
        {
            return new(false, "no audio decoded from the track's first packets");
        }

        string name = LayoutName(layout.Channels, layout.Mask);
        if (layout.Channels <= 2)
        {
            return new(false, name);
        }

        if (layout.SampleRate != AtmosStream.SampleRate)
        {
            return new(false, $"{layout.SampleRate} Hz; Spatial Sound plays 48 kHz");
        }

        if (layout.HasObjects && track.CodecId == "A_EAC3" && windowsDolby)
        {
            return new(false, "DD+ Atmos: Windows' Dolby decoder renders its objects");
        }

        var (decision, output) = CheckOutput(deviceName, layout.Channels, layout.Mask);
        if (!decision.Use)
        {
            return decision;
        }

        // DTS Sound Unbound's decoder opens its spatial stream with DTS's own object metadata, which
        // only a DTS spatial format takes; under any other it falls back to a stereo mix.
        if (track.CodecId.StartsWith("A_DTS", StringComparison.Ordinal) && windowsDts && output!.DtsSpatialFormat)
        {
            return new(false, $"{SpatialAudioNative.SpatialFormatName(output.SpatialFormat)} is on: DTS Sound Unbound's decoder renders it");
        }

        return new(true, $"{decision.Reason}; playing the {name} {(layout.HasObjects ? "bed " : "")}as speakers in Spatial Sound", name);
    }

    /// <summary>
    /// Whether the output has Spatial Sound on but would mix this layout down (true), with the
    /// reason either way. <paramref name="mask"/> is FFmpeg's channel mask; 0 takes the usual
    /// layout for the channel count.
    /// </summary>
    public static BedDecision OutputNeedsBeds(string? deviceName, int channels, ulong mask = 0) =>
        CheckOutput(deviceName, channels, mask).Decision;

    /// <summary>
    /// Whether the output's spatial format is a DTS one (Headphone:X, DTS:X), the only kind DTS
    /// Sound Unbound's decoder sends DTS:X objects to; under any other, DTS:X plays as its bed.
    /// </summary>
    public static bool DtsSpatialFormatOn(string? deviceName)
    {
        try
        {
            return SpatialAudioNative.DescribeOutput(deviceName, 8, 0x63F)?.DtsSpatialFormat == true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static (BedDecision Decision, SpatialAudioNative.OutputInfo? Output) CheckOutput(string? deviceName, int channels, ulong mask)
    {
        if (mask == 0)
        {
            mask = channels switch
            {
                6 => 0x60F,
                8 => 0x63F,
                _ => (1UL << channels) - 1,
            };
        }

        string name = LayoutName(channels, mask);
        SpatialAudioNative.OutputInfo? output;
        try
        {
            // WAVEFORMATEXTENSIBLE's speaker bits are FFmpeg's, up to top back right.
            output = SpatialAudioNative.DescribeOutput(deviceName, channels, (uint)(mask & 0x3FFFF));
        }
        catch (Exception ex)
        {
            return (new(false, $"couldn't check the audio output ({ex.Message})"), null);
        }

        if (output is null)
        {
            return (new(false, "no audio output"), null);
        }

        if (!output.SpatialSoundOn)
        {
            return (new(false, $"Spatial Sound is off on {output.Name}"), output);
        }

        return output.TakesLayout
            ? (new(false, $"{output.Name} takes {name} as is"), output)
            : (new(true, $"{output.Name} would mix {name} down to stereo"), output);
    }

    /// <summary>"5.1", "7.1", "2.0" from a channel count and whether the mask has an LFE.</summary>
    public static string LayoutName(int channels, ulong mask) =>
        (mask & 0x8) != 0 ? $"{channels - 1}.1" : $"{channels}.0";

    private static Layout? Probe(IDemuxer demuxer, MediaTrack track)
    {
        // TrueHD only starts decoding at a major sync, at most ~128 access units (packets) apart.
        int packets = track.CodecId is "A_TRUEHD" or "A_MLP" ? 160 : 8;
        using var decoder = new FfmpegAudioDecoder(track.CodecId, track.CodecPrivate, (int)Math.Round(track.SampleRate), track.Channels);
        foreach (var packet in demuxer.FirstPackets(track.Number, packets))
        {
            foreach (var frame in packet.Frames())
            {
                if (decoder.Decode(frame.Span).Length > 0)
                {
                    return new Layout(decoder.Channels, decoder.ChannelMask, decoder.SampleRate, decoder.HasObjects);
                }
            }
        }

        return null;
    }
}
