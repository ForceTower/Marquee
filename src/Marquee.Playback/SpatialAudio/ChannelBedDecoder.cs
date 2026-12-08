using System.Runtime.InteropServices;
using Marquee.Playback.Demuxing;
using Marquee.Playback.Matroska;

namespace Marquee.Playback.SpatialAudio;

/// <summary>
/// Channel-based audio (DD+, AC-3, AAC, DTS, TrueHD's bed, FLAC, Opus) decoded by FFmpeg, as one
/// bed element per channel. <see cref="SpatialAtmosOutput"/> gives each its speaker's static object,
/// so Windows' spatial renderer (Dolby Atmos for Headphones, Windows Sonic) places every channel
/// instead of getting a stereo downmix.
/// </summary>
internal sealed class ChannelBedDecoder : IAtmosDecoder
{
    private readonly FfmpegAudioDecoder _decoder;
    private AtmosElement[]? _layout;
    private ulong _layoutMask;

    public ChannelBedDecoder(MediaTrack track)
    {
        _decoder = new FfmpegAudioDecoder(track.CodecId, track.CodecPrivate, (int)Math.Round(track.SampleRate), track.Channels);
    }

    public AtmosChunk? Decode(ReadOnlySpan<byte> frame)
    {
        byte[] decoded = _decoder.Decode(frame);
        int channels = _decoder.Channels;
        if (decoded.Length == 0 || channels == 0 || _decoder.SampleRate != AtmosStream.SampleRate)
        {
            return null;
        }

        if (_layout is null || _layout.Length != channels || _layoutMask != _decoder.ChannelMask)
        {
            _layout = Elements(_decoder.ChannelMask, channels);
            _layoutMask = _decoder.ChannelMask;
        }

        ReadOnlySpan<float> interleaved = MemoryMarshal.Cast<byte, float>(decoded);
        int frames = interleaved.Length / channels;
        var pcm = new float[frames * channels];
        for (int c = 0; c < channels; c++)
        {
            int offset = c * frames;
            for (int s = 0; s < frames; s++)
            {
                pcm[offset + s] = interleaved[s * channels + c];
            }
        }

        return new AtmosChunk { Elements = _layout, Frames = frames, Pcm = pcm };
    }

    public void Reset() => _decoder.Flush();

    public void Dispose() => _decoder.Dispose();

    /// <summary>
    /// The bed channel names (as <see cref="AtmosMapping"/> knows them) of an FFmpeg channel mask, in
    /// FFmpeg's order. In a 5.1 that has back channels and no side ones (an older layout name for
    /// the same speakers), the back pair are the surrounds and take the side objects, as Windows'
    /// 5.1 speaker layout does.
    /// </summary>
    public static AtmosElement[] Elements(ulong mask, int channels)
    {
        const ulong Back = 0x10 | 0x20, Side = 0x200 | 0x400;
        bool backAreSurrounds = (mask & Back) != 0 && (mask & Side) == 0;
        var elements = new List<AtmosElement>();
        for (int bit = 0; bit < 64 && elements.Count < channels; bit++)
        {
            if ((mask & (1UL << bit)) != 0)
            {
                elements.Add(new AtmosElement(elements.Count, Name(bit, backAreSurrounds)));
            }
        }

        while (elements.Count < channels)
        {
            elements.Add(new AtmosElement(elements.Count, $"ch{elements.Count}"));
        }

        return [.. elements];
    }

    private static string Name(int bit, bool backAreSurrounds) => bit switch
    {
        0 => "L",
        1 => "R",
        2 => "C",
        3 => "LFE",
        4 => backAreSurrounds ? "Ls" : "Lb",
        5 => backAreSurrounds ? "Rs" : "Rb",
        6 => "Lc",
        7 => "Rc",
        8 => "Cs",
        9 => "Ls",
        10 => "Rs",
        11 => "Ts",
        12 => "Tfl",
        13 => "Tfc",
        14 => "Tfr",
        15 => "Tbl",
        16 => "Tbc",
        17 => "Tbr",
        31 => "Lw",
        32 => "Rw",
        33 => "Lss",
        34 => "Rss",
        35 => "LFE2",
        36 => "Tsl",
        37 => "Tsr",
        _ => $"ch{bit}",
    };
}
