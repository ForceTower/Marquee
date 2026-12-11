# Spatial Sound: TrueHD Atmos objects and surround as speakers

Audio that Marquee decodes and plays itself as Windows Spatial Sound objects, beside either
engine's video. Code: `Marquee.Playback/SpatialAudio/`, `Mpv/MpvClock`, `native/truehd-ffi/`.

## TrueHD Atmos objects

`SpatialAudio/`, `native/truehd-ffi/`.

- **Decoder:** `native/truehd-ffi` is a Rust cdylib (`marquee_truehd.dll`) over the `truehd`
  crate 0.7.2 (Apache-2.0, a reverse-engineered research decoder from github.com/truehdd/truehdd).
  - It decodes presentation 3 one Matroska packet at a time and returns element-major float PCM
    plus metadata events.
  - Channels `0..beds` are bed channels, labelled `L R C LFE Ls Rs Lb Rb Tfl…`; the rest are
    objects.
  - Event time is the access unit's start + `sample_offset` + 32·`block_offset_factor` +
    `evo_sample_offset`. Positions come from `get_damf_pos()`, gain is in whole dB, ramp is in
    samples.
  - Restatements equal to the current target are dropped, so they don't cut ramps short.
  - Every export is wrapped in `catch_unwind`, because corrupt input can panic the crate; a panic
    resets the decoder.
- **Pipeline:**
  - `SpatialPlayback` reads the TrueHD track through its own demuxer on a decode thread.
  - Media Foundation gets a video-only `MediaStreamSource`, opened with
    `DemuxerMediaSource.Open(…, externalAudioTrack)`.
  - mpv plays the track to `ao=null` instead (below).
  - Decoded audio goes into `AtmosStream`, a 4 s ring buffer anchored to the first packet's media
    time.
  - `SpatialAtmosOutput` sends static bed channels to static objects and everything else to
    dynamic `ISpatialAudioObject`s. Dolby Atmos for Headphones endpoints typically offer 128.
  - It plays on the output named in Settings, else Windows' default, follows the player's volume
    and mute, and reports an output that stops taking samples.
- **Sync:** audio follows the video clock. The UI samples `PlaybackSession.Position` every 50 ms
  and the output extrapolates between samples. Drift is absorbed by resampling up to ±0.3%;
  anything over 40 ms is a hard jump. Output latency is estimated at 40 ms, and `[` / `]` shift
  lip-sync by 10 ms.
- **Speed:** the clock carries a rate. The output reads at that rate and, away from 1×,
  time-stretches every element with the same cuts (`TimeStretch`), so the pitch stays. Only
  mpv's clock moves at another speed (Media Foundation's plays on at 1×).
- **Beside mpv** (`Mpv/MpvClock`, `MpvEngine`):
  - mpv decodes the same track to `ao=null`, so its own A/V sync times the video as usual, and
    `audio-pts`, what that silent output is playing now, is the clock. It's within about 1 ms of
    a straight line, stops while paused, buffering or seeking, and moves at the speed (with
    display-resample's correction).
  - It's polled every 15 ms on a thread of its own, so the audio thread never waits on mpv's core
    lock.
  - `ao` is set back to mpv.conf's for tracks mpv plays itself, and `ao-reload` switches it
    mid-file. mpv's `audio-delay` stays 0 meanwhile, and the lip-sync shift goes to Marquee's
    output.
  - On a seek, mpv is paused, the clock stopped at once (`MpvClock.Stop`, so a poll from before
    the pause can't restart it), and `SpatialPlayback.OnSeeked` decodes from there. mpv is
    released when the audio is ready, at most 1.5 s later.
  - A restart Marquee didn't ask for (stepping back frame by frame), or any position outside the
    decoded audio (checked every second), seeks the audio there (`SpatialPlayback.Covers`).
  - The log notes each hard resync during playback (how far off, and how long since the output's
    last pass), each jump in `audio-pts` over 20 ms, and any stop mpv makes by itself. One
    unattended run had 5 unexplained resyncs in 3 minutes; later runs had none.
- **Starts and seeks:** audio is audible within about 1 ms of the first video frame. TrueHD can
  only start decoding at a major sync (≤ about 107 ms apart), and positions arrive every 32 ms.
  - `SpatialPlayback` has its own demuxer with a 64 KB buffer, so skipped video blocks don't
    refill a large buffer (MPEG-TS, which can't skip, gets 1 MB).
  - On `Seeked(actualStart)` it decodes from the cue (in MPEG-TS, the major sync) at least
    250 ms earlier (pre-roll).
  - `DemuxerMediaSource.StartGate` defers Media Foundation's `Starting` request until audio has
    been decoded 200 ms past the start point (timeout 1.5 s).
  - The video clock (`MediaFoundation/PresentationClock`, shared with subtitles) runs Held →
    Armed (on `StartReleased`) → Free. In Armed, the next "Playing" anchors it at the actual
    start; if none arrives, it falls back after 300 ms.
- **Track choice:** with TrueHD objects available, a remux's TrueHD (lossless, with objects) beats
  a DD+ Atmos compatibility track for English.

## Surround as Spatial Sound speakers

`SpatialAudio/SpatialBeds`, `ChannelBedDecoder`; Settings → Audio, on by default.

- **Why:** an endpoint can have Spatial Sound on (dynamic objects offered) while its
  shared-mode mix format is stereo and `IsFormatSupported` refuses 5.1/7.1. Windows then mixes
  channel audio to stereo before the spatial renderer, in any player. Static objects bypass that
  mix, one per speaker.
- **When:** `SpatialBeds.Decide` runs when either engine opens a track (mpv checks
  `OutputNeedsBeds` first, so the file isn't opened when the output takes the layout). It says
  yes when all of these hold:
  - FFmpeg decodes the track, and its first frames show more than 2 channels at 48 kHz.
  - It isn't DD+ JOC in Media Foundation, where Windows' decoder renders it as objects. In mpv,
    DD+ JOC is its bed like any other DD+.
  - The output has Spatial Sound on and refuses the layout as is, or the layout has height
    channels (DTS:X's 7.1.4), whatever the output takes. Heights only survive as objects: mpv
    remixes 7.1.4 to mpv.conf's 7.1, and DTS Sound Unbound's decoder hands over 7.1 PCM.
  - For DTS with Sound Unbound in Media Foundation, no DTS spatial format is active.
  - DTS:X says 7.1 until it's decoded, so mpv always decodes its first frames to check, rather
    than asking the output about 7.1 first.
- **Playback:** `ChannelBedDecoder` turns FFmpeg's frames into one bed element per channel,
  labelled from FFmpeg's channel mask, for `SpatialPlayback` and `SpatialAtmosOutput`. That's the
  same pipeline, clock, start gate and lip-sync shift as TrueHD Atmos.
  - A 5.1 with back channels and no side ones uses the side objects, as Windows' 5.1 does.
  - Tops and wides become dynamic objects at their nominal positions.
- **Routing:** no engine is needed for it. Media Foundation does it for MKV and MPEG-TS (MP4
  stays with Windows' source, so its surround mixes down there). mpv does it for anything
  Marquee's readers open (MKV, or libavformat's containers), the track read beside mpv as
  TrueHD Atmos is.
- **Engine changes:**
  - In Media Foundation, picking a track that may want speakers, or leaving them, reopens at the
    same position. mpv switches in place, held for the audio.
  - A change of Windows' default output while the track is surround decides again (unless
    Settings names a device): Media Foundation reopens, mpv switches in place.
  - The statistics say how the audio plays and why.

## Diagnostics

- **Audio trace** (`SpatialAudio/AudioClientTrace`, the spike's `--audio-trace`) patches the
  vtables of AudioSes' `IAudioClient` (Initialize, IsFormatSupported, InitializeSharedAudioStream)
  and `ISpatialAudioClient` (IsAudioObjectFormatSupported, IsSpatialAudioStreamAvailable,
  ActivateSpatialAudioStream). Every instance shares them, so it logs the formats Media
  Foundation's decoders and renderer try and the one they end up with.
- **Atmos lab** (`--atmos-lab x.atmos --bed p2.caf`): plays a truehdd DAMF decode and its 7.1
  downmix sample-locked in one spatial stream, for instant A/B. `T` runs a position test (noise
  circling, then rising overhead).
- **Atmos probe** (`MediaFoundation/AtmosProbe.cs`) drives Windows' DD+ decoder in
  `MFAudioFormat_Float_SpatialObjects` mode with real frames:
  - A JOC track keeps object mode and fails with `E_NOINTERFACE`, because only the audio renderer
    can allocate an `IMFSpatialAudioSample`.
  - Plain DD+ raises a format change and withdraws object output.
  - The MP4 `dec3` JOC flag is unreliable; trust the decoder.
- COM in the probe is called through raw vtable slots. The Windows SDK headers are the source of
  truth for GUIDs and vtable order; look them up rather than recalling them. They're in
  `C:\Program Files (x86)\Windows Kits\10\Include\10.0.26100.0\um`, especially `mfapi.h` and
  `mfspatialaudio.h`.
