# Marquee's own demuxing

Code: `Demuxing/`, `Matroska/`, `MediaFoundation/DemuxerMediaSource`.

Windows' own MKV source drops Dolby Vision and HDR attributes, and fails outright on DV profile
5; its MPEG-TS source knows neither Dolby Vision nor TrueHD. So Marquee demuxes those itself and
feeds Media Foundation through a `MediaStreamSource` (`DemuxerMediaSource`). MP4 stays with
Windows' source, which keeps Dolby Vision.

- **Readers** implement `IDemuxer`, and describe tracks and packets as Matroska would store them
  (`MediaTrack`: Matroska codec IDs and CodecPrivate), so everything downstream is shared.
  `Demuxer.Open` picks one by extension:
  - Matroska: `MatroskaDemuxer`, Marquee's own.
  - Anything else: `FfmpegDemuxer`, libavformat through a custom AVIO over `MediaFile.OpenRead`.
- **`FfmpegDemuxer` specifics:**
  - Tracks are numbered from 1 in FFmpeg's stream order, which is Plex's.
  - MPEG-TS times count from the file's start time, as Plex and FFmpeg players count them.
  - MPEG-TS video stays Annex B, with Annex B parameter sets as its CodecPrivate.
  - Dolby Vision comes from the DOVI descriptor, through `AV_PKT_DATA_DOVI_CONF`.
  - **Dual-layer Dolby Vision** (UHD Blu-ray M2TS): the enhancement layer is its own HEVC stream
    (1080p, PID 0x1015 on discs), whose DOVI descriptor has no base layer and names the base
    layer's PID.
    - libavformat 9 groups the pair (`AV_STREAM_GROUP_PARAMS_DOLBY_VISION`). The base layer takes
      over the profile 7 configuration, and the enhancement stream isn't listed as a track.
    - Each base access unit waits until the enhancement unit with the same PTS has been read,
      then goes out with that unit's RPU (NAL type 62) appended, as Matroska stores P7. The rest
      of the enhancement layer is dropped, as the 8.1 conversion would drop it anyway.
    - A base unit goes without an RPU once the enhancement layer is past it in decode order, or
      after 16 are waiting.
    - The enhancement stream is read only while the base layer is exposed, so the TrueHD Atmos
      reader doesn't buffer it.
  - HDR10's static metadata is only in the stream's SEI, so one keyframe is decoded for it.
  - A PGS display set, one PES per segment in MPEG-TS, is collected into one packet.
  - Seeking searches timestamps, then reads forward to the last keyframe at or before the
    target, widening the window from 1 s to 60 s until one turns up.
- **Chapters** (`IDemuxer.ReadChapters`):
  - Matroska: the default edition's chapters, else the first edition that isn't hidden, as mpv
    picks them. Chapters that are hidden, disabled, nested, or play another file's segment
    (linked ordered chapters) are left out. Each takes its first title.
  - The Chapters element is found before the first cluster, or through the SeekHead when a tool
    wrote it at the end of the file.
  - FFmpeg merges every edition into one list (and needs a ChapterUID), so ffprobe can list
    more chapters than Marquee on a file with several editions.
  - MP4: libavformat's chapters (the chapter track or Nero list). MPEG-TS has none; a disc's
    chapters live in its playlists.
- The Dolby Vision trigger is two attributes:
  - `MF_MT_VIDEO_RENDERER_EXTENSION_PROFILE` = `"dvhe.05"` or `"dvhe.08"` loads the Dolby Vision
    Extensions' video renderer effect. Its manifest registers only `dvhe.05`, `dvhe.08` and
    `dvav.09`.
  - `MF_MT_FORWARD_CUSTOM_NALU = 62` forwards the RPU.
- Video: length-prefixed NAL units become Annex B, with parameter sets before keyframes. HDR
  metadata comes from the Matroska `Colour` element, or the bitstream in MPEG-TS.
- **Profile 7 → 8.1:** `NalConverter` rewrites every RPU NAL unit (type 62) through
  `native/dovi-ffi` and drops enhancement-layer NAL units (type 63). The stream is then requested
  as `dvhe.08`.
  - `native/dovi-ffi` is a Rust cdylib (`marquee_dovi.dll`) over dovi_tool's `dolby_vision`
    crate 3.4.0 (MIT), using `ConversionMode::To81` (mode 2: luma/chroma mapping set to no-op).
  - The P7 base layer is already HDR10 (`BL compat 6`), so mapping is only needed to combine the
    layers.
  - MEL loses nothing. FEL loses the enhancement layer's residual precision, as on any player
    without FEL support.
  - `--dv-info out.txt <video>` reports a file's first RPU, e.g. `7 FEL`, and how many of the
    first 500 frames carry one.
- Audio: how each codec is handed to Media Foundation, and which decoder gets it, is in
  `docs/audio-decoding.md`.
