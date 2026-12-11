# Audio decoding in the Media Foundation engine

How `DemuxerMediaSource` (`docs/demuxing.md`) hands each audio codec to Media Foundation, and
which decoder ends up with it. Audio that Marquee plays itself, outside Media Foundation (TrueHD
Atmos objects, surround as Spatial Sound speakers), is in `docs/spatial-audio.md`.

- Audio: DD+, AC-3 and AAC pass through compressed, so Windows' Dolby decoder decodes them with
  objects intact. Laced AAC frames are handed over one at a time, as DTS's are. Surround that the
  output would mix down plays outside Media Foundation instead (Surround as Spatial Sound
  speakers, in `docs/spatial-audio.md`).
- **Windows' Dolby decoder settings** (`MediaFoundation/DolbyDecoderSettings`, installed at
  startup):
  - **Defaults:** the "Dolby Digital Plus Decoder MFT" (DD+, DD+ Atmos, AC-3) runs RF mode, with
    dialogue at −20 dBFS and the stream's heavy compression always applied.
  - **How it's configured:** it has no `ICodecAPI`. It reads `CODECAPI_AVDecDDOperationalMode`
    and `CODECAPI_AVDecDDDynamicRangeScaleHigh`/`Low` from its `IMFTransform` attribute store,
    and picks up changes. It prints them ("Parsed attribute …") to stdout, which only a console
    host shows.
  - **The patch:** Windows' player doesn't hand out its decoders, so `DolbyDecoderSettings`
    creates one through `MFTEnumEx`, keeps it alive (pinning the DLL), and patches the class's
    vtable.
    - `SetInputType` (slot 15) and `ProcessMessage` (slot 23, begin streaming) set line mode
      with both scales at 0 on each instance. Every instance shares the vtable.
    - Only decoders whose attribute store holds the operational mode get patched.
  - **Night mode:** RF mode through the same patch is the ready-made "night mode", if it's ever
    wanted.
- **DTS** goes to DTS's own decoder when the user has **DTS Sound Unbound**. Its package
  registers `DTSXDecoder`, a Media Foundation audio decoder for DTS, DTS-HD and DTS:X whose
  outputs include `MFAudioFormat_Float_SpatialObjects`, so DTS:X objects can reach Windows
  Spatial Sound.
  - It links against the `*_app` C++ runtime in the `Microsoft.VCLibs.140.00` framework
    package. An unpackaged process can't resolve those DLLs, so activation fails with
    `0x8007007E`.
  - `Interop/StoreCodecRuntime.cs` preloads the four runtime DLLs by full path at startup,
    after which the playback pipeline picks `DTSXDecoder` by itself (confirmed by
    `DTSXDecoder.dll` loading mid-playback).
  - `DemuxerMediaSource` passes DTS through as `MFAudioFormat_DTS_HD`, splitting laced frames
    into one sample each.
  - Without Sound Unbound, or with `--ffmpeg-dts`, DTS falls back to FFmpeg.
  - Its spatial stream carries DTS's own object metadata, so only a DTS spatial format (Headphone:X,
    DTS:X) takes it.
    - It asks for three metadata formats (`9ddad816-…`, `4e3aa922-…`, `2736caba-…`). DTS
      Headphone:X takes `4e3aa922`.
    - Under Dolby Atmos for Headphones, `IsSpatialAudioStreamAvailable` fails for all three with
      `SPTLAUD_MD_CLNT_E_METADATA_FORMAT_NOT_FOUND`. The decoder then falls back to PCM in the
      endpoint's format.
  - Switching into a DTS:X track mid-stream fails in this decoder (`MF_E_ATTRIBUTENOTFOUND`, the
    picture freezes).
    - So `DemuxerMediaSource.Open(…, firstAudioTrack)` offers the chosen track first, and Media
      Foundation starts with it.
    - The engine reopens, rather than switching, when a track change goes into or out of DTS.
- **TrueHD** has no Windows decoder at all. It's decoded in-process by FFmpeg's libavcodec
  (`Matroska/FfmpegAudioDecoder.cs`) and handed to Media Foundation as float PCM in the real
  channel layout. That gives the lossless 7.1 bed, but no Atmos objects (the same as mpv).
  - `FfmpegAudioDecoder` also decodes DD+, AC-3, AAC, FLAC and Opus, for Spatial Sound speakers.
    AC-3 and DD+ decode without dynamic range compression (`drc_scale` 0, as mpv's
    `ad-lavc-ac3drc=0`). `HasObjects` reads the profile FFmpeg sets after the first frame: DD+
    JOC, TrueHD Atmos, DTS:X.
  - Bindings: FFmpeg.AutoGen 9.0.1.1.
  - Libraries: a BtbN LGPL shared **master** build, pinned by its autobuild release in
    `tools/fetch-ffmpeg.ps1`, which fetches it into `lib/ffmpeg/`. libavformat is for MPEG-TS and
    MP4 subtitles; `FfmpegLibraries` loads them.
    - Master because it decodes DTS:X as 7.1.4 (12 channels). Releases 9.0 and 9.1 decode only
      the 7.1, as FFmpeg 8 did. mpv's own FFmpeg, also master, gets 7.1.4 too.
    - Its libraries keep 9.0's majors (`avcodec-63`, `avformat-63`, `avutil-61`, `swresample-7`),
      which is what the bindings need (`ffmpeg.LibraryVersionMap`). The script refuses a build
      whose majors moved on. BtbN prunes old autobuilds, so pin a newer one when it's gone.
  - These libraries are separate from the FFmpeg statically linked inside libmpv.
