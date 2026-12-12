# Status (2026-12-12)

What has been proven so far, with the evidence for each entry: what was measured, on which kinds of
file, what the user confirmed on the display or by ear, and what is still unchecked. `CLAUDE.md`
keeps a one-line version of each entry; how the pieces work is in the other files here.

Engine work proven in the spike (details and tables in README.md):

- mpv embedded in a WinUI window with its own HDR swap chain.
- Real Dolby Vision through Media Foundation for MP4 **and MKV** (profiles 5 and 8), confirmed on
  the monitor.
- Windows' Dolby decoder emits Atmos objects for JOC tracks.
- TrueHD plays in the Media Foundation engine, decoded in-process with FFmpeg. DTS, DTS-HD MA and
  DTS:X play through DTS Sound Unbound's Windows decoder, with FFmpeg as the fallback. Under Dolby
  Atmos for Headphones that decoder can't reach Spatial Sound (see Surround below), and with
  Spatial Sound on and no DTS spatial format, DTS:X's 7.1.4 is decoded by FFmpeg and played as
  speakers instead (see DTS:X as 7.1.4 below).
- **TrueHD Atmos objects play live** (`--truehd-atmos`), which no other Windows player does:
  - TrueHD's object layer is decoded with the `truehd` crate.
  - The objects are rendered as positioned objects through Windows Spatial Sound.
  - Audio is locked to Media Foundation's video clock.
  - Verified on two UHD remuxes: about 1 ms sync, confirmed by ear.
- **Dolby Vision profile 7 (UHD Blu-ray) plays as real Dolby Vision:**
  - Each frame's RPU is converted to 8.1 (dovi_tool mode 2) and the enhancement layer dropped.
  - Tested on 17 P7 remuxes; all convert: 10 MEL (lossless) and 7 FEL (EL precision dropped).
  - Confirmed on a Dolby Vision display, with a correct picture, for both MEL and FEL.
- **Subtitles in the Media Foundation engine** (2026-11-03), so subtitles no longer force mpv and
  HDR10:
  - SRT, WebVTT, ASS/SSA, PGS, VobSub and DVB, embedded or as files.
  - Rendered by libass and FFmpeg's bitmap decoders, as in mpv, into a XAML layer over the video.
  - Checked by rendering frames from real WEB-DLs, UHD remuxes and anime ASS tracks.
  - Confirmed by the user in the installed app, with SRT on a DV P8 WEB-DL and PGS on a DV P7
    remux with TrueHD Atmos objects:
    - Timing is right, including after seeks.
    - The display stays in real Dolby Vision mode with subtitles showing.
    - Bottom lines glide above the controls and back.
- **Display handling** (2026-11-03): Windows HDR follows the video and the refresh rate matches the
  frame rate, then both are put back.
  - Tested in the app: 23.976 fps went to 119.88 Hz and back; with HDR off, Dolby Vision video
    turned it on and closing turned it off.
  - Also tested killing the app mid-playback.
- **MP4 subtitles and MPEG-TS in the Media Foundation engine** (2026-11-03), so neither forces
  mpv any more:
  - MP4's embedded text tracks (tx3g) are read through libavformat while Windows' MP4 source plays
    the rest, so a DV MP4 WEB-DL keeps real Dolby Vision with subtitles on.
  - MPEG-TS and Blu-ray M2TS are demuxed by libavformat into Marquee's `MediaStreamSource`:
    - HDR10 metadata.
    - Dolby Vision from the DOVI descriptor, P7 → 8.1 included.
    - UHD Blu-ray's dual-layer Dolby Vision, with the enhancement layer and its RPUs on a PID of
      their own: the RPUs are merged into the base layer, so it too plays as real Dolby Vision (8.1),
      where mpv shows HDR10.
    - TrueHD Atmos objects.
    - PGS subtitles.
  - Confirmed by the user, one file at a time:
    - A DV P8 MP4 WEB-DL in the app: the display shows Dolby Vision, and the embedded tx3g
      subtitles are in time.
    - A UHD M2TS in the app: TrueHD Atmos objects sound right, in sync.
    - DV P8 and P7 MEL clips remuxed from MKVs into MPEG-TS (with a DOVI descriptor), in the
      spike: Dolby Vision with a correct picture, the P7 one converted to 8.1 per frame.
    - A dual-layer M2TS built from the P7 MEL clip the way discs carry it (the enhancement layer
      unwrapped onto PID 0x1015 with the RPUs, a DOVI descriptor naming the base PID): Dolby
      Vision with a correct picture. Not yet tried on a real disc's M2TS.
  - Also checked by rendering: tx3g italics, and PGS from the M2TS.
- **Seek-bar previews** (2026-11-03): skimming the seek bar shows the picture there, with its time
  and chapter, in both engines. The frames are Marquee's own keyframe decodes, so they don't depend
  on Plex's BIF thumbnails, which a server has only if it's set to generate them. They're
  tone-mapped to SDR, and Dolby Vision profile 5 is reshaped through its RPU. Checked by rendering
  on DV P5, P7 MEL, P8 MKV and MP4, a UHD M2TS, and SDR H.264, AV1, VC-1, MPEG-2 and VP9; confirmed
  by the user in the app.
- **Chapters from the file in the Media Foundation engine** (2026-12-06), as mpv already had them:
  - Marquee's MKV reader reads Matroska chapters, and MP4's come through libavformat.
  - Local files now have chapters in Media Foundation, and so do Plex items whose chapters Plex
    stores without names.
  - Checked against ffprobe on six UHD remux and WEB-DL MKVs, and on synthetic files: several
    editions, chapters at the end of the file, and MP4.
  - Checked in the app over Plex direct play:
    - A DV P7 remux read 17 chapters before its first frame, matching Plex's.
    - An MP4 WEB-DL's tracks and chapters were listed in 190 ms, with its subtitles still shown.
- **Surround as Spatial Sound speakers** (2026-12-08):
  - **The problem:** a headset endpoint with Dolby Atmos for Headphones on can run a stereo mix
    format and refuse 5.1 and 7.1 in shared mode. That's a state, not a fixed property:
    - Switching the endpoint's spatial format away and back made the same endpoint take 5.1 and
      7.1. Windows' own path then hands multichannel to the spatial renderer.
    - What puts an endpoint in the refusing state is unknown. A headset reconnecting is a
      suspect.
  - **In that state,** both engines mixed every channel-based track down to stereo before the
    spatial renderer saw it:
    - mpv asked for 7.1 and got stereo.
    - In Media Foundation, Windows' Dolby decoder (plain DD+, AC-3), DTS Sound Unbound's decoder
      (DTS 5.1) and float PCM 5.1 (as FFmpeg's TrueHD decoding hands over) all ended in a
      2-channel `IAudioClient.Initialize`.
    - Only object audio reached Spatial Sound. This was traced with `--audio-trace`.
  - **The fix:** Marquee decodes such a track with FFmpeg and plays each channel as its speaker's
    static Spatial Sound object, on the TrueHD Atmos pipeline.
    - It's checked each time a file opens, so it's the fallback for that state.
    - When the endpoint takes the layout, the track is left to Windows (as on the endpoint after
      the format switch).
  - **Atmos keeps its objects.** Traced in the spike:
    - A DD+ Atmos track stays with Windows' decoder, which opens a 7.1.4 + 16-object stream.
    - TrueHD Atmos with objects on is unchanged.
  - **DTS:** DTS Sound Unbound's decoder asks for DTS's own object metadata, which Dolby Atmos for
    Headphones refuses (`SPTLAUD_MD_CLNT_E_METADATA_FORMAT_NOT_FOUND`), on DTS 5.1 and DTS:X
    alike. So their bed plays as speakers in the refusing state, and as 7.1 PCM otherwise, unless a
    DTS spatial format is active. From 2026-12-10, DTS:X plays as 7.1.4 speakers in both states
    instead (see DTS:X as 7.1.4 below).
  - **DTS:X objects work only under DTS Headphone:X** (traced). DTS:X Ultra reports
    `LicenseNotValidForAudioEndpoint` on a headset.
    - Under DTS Headphone:X, Windows' Dolby decoder doesn't try for objects, so DD+ Atmos plays
      as 5.1. TrueHD Atmos through Marquee keeps its objects.
    - By ear, DTS:X objects against the 7.1 bed under Dolby were hard to tell apart. So Dolby
      Atmos for Headphones stays the format to use.
  - **Confirmed by the user by ear:**
    - An A/B of a 5.1 stereo downmix against the same 5.1 as speakers: the speakers sound fuller.
    - The app on a DD+ 5.1 WEB-DL dub track.
  - **Checked in the spike:**
    - DD+, AC-3, DTS, AAC, TrueHD and FLAC 5.1.
    - A DTS:X remux's 7.1 bed, as 8 static objects.
    - Sync within about 15 ms at the start, settling to about 1 ms.
- **Windows' Dolby decoder without compression** (2026-12-08):
  - **The problem:** the DD+ decoder Store package's MFT defaults to RF mode with full dynamic
    range compression. That's what it decoded every DD+, DD+ Atmos and AC-3 track in Media
    Foundation with.
  - **Measured** on 8 minutes of a DD+ 5.1 WEB-DL, against line mode with compression at 0:
    - Quiet passages came out about 11 dB louder, and the loudest about 4.5 dB quieter.
    - The integrated loudness moved only 2 dB. EBU loudness range didn't show it, because its
      gate leaves the quiet passages out.
    - Line mode at 0 matched FFmpeg with `drc_scale` 0 to the hundredth of a dB.
  - **The fix:** `DolbyDecoderSettings` patches the decoder class so every instance decodes in line
    mode with no compression, as mpv and Marquee's own decoding do.
    - The decoder's own startup report in Windows' player now reads LINE / 0 / 0.
    - DD+ Atmos still opens its object stream.
- **Falling back to mpv** (2026-12-10): when Media Foundation can't open or play a file, mpv
  carries on from the same point with the same tracks (Settings → Fall back to mpv, on by default).
  Checked in the app, forced to Media Foundation:
  - An H.264 High 10 MKV: Media Foundation fails just after opening, and mpv starts at the
    requested start point.
  - An MKV with 2 MB of random bytes mid-file: Marquee's reader fails 11 s in, and mpv picks up
    at the position on screen, then resyncs past the damage.
  - With the setting off, the error shows as before. A file Media Foundation plays (8-bit H.264;
    a DV P7 remux over Plex in automatic routing) stays on Media Foundation.
- **Spatial Sound beside mpv's video** (2026-12-10): TrueHD Atmos objects and surround as Spatial
  Sound speakers now play with mpv too, so a file without Dolby Vision gets mpv's picture
  (libplacebo scaling, debanding, tone mapping) and its objects or speakers.
  - **How:** mpv plays the same track to its null audio output (`ao=null`) and times the video
    against it as usual. `MpvClock` polls that silent output's `audio-pts`, and Marquee's
    `SpatialPlayback` follows it, as it follows Media Foundation's clock.
  - **Starts and seeks:** mpv is held paused until the audio is decoded, as Media Foundation's
    start gate does.
  - **Routing:** Media Foundation now only gets what only it can do: real Dolby Vision, DD+ Atmos
    objects, and DTS:X objects (only when a DTS spatial format is on). A 1080p SDR remux with
    DTS:X used to go to Media Foundation, which under Dolby Atmos for Headphones only plays its
    7.1 bed; it now goes to mpv.
  - **Checked in the app**, muted, over Plex direct play, on an HDR10 UHD remux with TrueHD
    Atmos (13 objects):
    - The audio was audible 1–3 ms after the first frame, with mpv held 75–390 ms for it.
    - Over 40 s the sync error stayed under 1 ms, with no underruns.
    - Seeks, pause, switching to a dub that plays through mpv and back, and 1.25×, 1.5× and 2×
      all stayed in sync. mpv's output went null → WASAPI 7.1 → null.
    - With the output forced to refuse the layout: an AC-3 5.1 and the DTS:X remux's 7.1 bed
      played as 6 and 8 speakers, within 0.1 ms.
    - Not yet heard by ear, and lip sync not judged on the display.
- **DTS:X as 7.1.4 through Spatial Sound** (2026-12-10): FFmpeg's master build decodes a DTS:X
  track's 7.1.4 (four height channels), and Marquee plays it as 12 Spatial Sound speakers, the
  heights as overhead objects, beside either engine's video.
  - **Before,** a 1080p SDR remux with DTS:X played in mpv, whose FFmpeg decoded 7.1.4. mpv then
    remixed it to mpv.conf's 7.1. Measured with swresample: the top fronts are folded into front
    left/right at −3 dB, and the top backs are dropped entirely.
  - **Checked in the app:**
    - That remux, beside mpv: 12 elements (8 static, 4 dynamic), sync 0.0 ms over 24 s.
    - A DV P8 remux with DTS:X, beside Media Foundation, so Dolby Vision stays: the same, instead
      of DTS Sound Unbound's 7.1.
    - The headset's endpoint reports that it takes 7.1.4 in shared mode. Marquee still plays the
      heights itself, since mpv.conf's `audio-channels=7.1` would fold them.
  - **The new FFmpeg, regression-checked:**
    - Seek previews on DV P5 (reshaping through FFmpeg's RPU structs) and on a UHD M2TS.
    - Subtitles: MP4 tx3g, MKV PGS and M2TS PGS.
    - DV P7 RPU info.
    - Media Foundation playback of the M2TS (TrueHD decoded by FFmpeg), and of DTS:X forced
      through FFmpeg (`--ffmpeg-dts`), which hands Media Foundation 12-channel float PCM and plays.
- **Playback speed for Spatial Sound** (2026-12-10): audio Marquee plays itself follows the
  clock's rate and is time-stretched (`TimeStretch`, WSOLA across all elements), so it keeps its
  pitch. On sine tests the pitch held from 0.5× to 2× with clean splices.
  - Media Foundation itself ignores the speed: the session reports the rate it was given and
    plays on at 1×. That holds for Marquee's source and Windows' MP4 source alike, with or without
    its own audio, and `MaxSupportedPlaybackRate` and the legacy `MediaPlayer.PlaybackRate`
    change nothing. The player says speed works with mpv.
- **Opening files from Explorer** (2026-12-12): Marquee is under "Open with" for 13 video
  extensions, a file path on the command line plays that file, and a later launch hands its file
  to the copy already running. How it works is in `docs/player.md`.
  - **Registration,** checked with `SHAssocEnumHandlers`, the list behind the "Open with" menu:
    Marquee is a recommended handler for .mkv, .mp4, .m2ts and .ts after installing, and gone
    after removal under Windows PowerShell 5.1, with the other apps' entries intact.
  - **Checked in the app,** muted:
    - A DV P8 WEB-DL and a DV P7 remux opened by their network paths were found as their Plex
      items and played from those paths through Media Foundation: the Dolby Vision path (P7
      converted to 8.1), and the remux's TrueHD Atmos as objects.
    - A short clip in no library went to Media Foundation as Dolby Vision, under the name its
      file name gives (a movie from a "Title (Year)" folder, an episode from SxxEyy), from a
      relative path too, and the player closed at its end.
    - Opened through the registered file type (`ShellExecuteEx` with the file type's class), in
      the Debug build and the installed one.
    - A later launch exits in 0.2–0.3 s. With the window minimized, it was restored and took
      the foreground.
    - Three launches at once: one file opened fully, then the last to arrive, and the one
      overtaken before its turn was skipped. Before the wait was added, the three opens
      overlapped.
  - Not yet clicked in Explorer's own menu, and the display's Dolby Vision mode wasn't checked
    for files opened this way.
