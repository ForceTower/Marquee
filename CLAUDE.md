# Marquee

A Windows media player in the spirit of Infuse: a polished library for Plex and local files, with
playback that gets HDR10, HDR10+, Dolby Vision and Dolby Atmos right. Personal project, Windows only.

## What it is

- A **client**: it browses a Plex server and local or network folders, plays media, and syncs watch
  progress back to Plex.
- **Two playback engines, chosen per file:**
  - **libmpv**, the default: plays everything. Every codec and container FFmpeg handles,
    TrueHD/DTS-HD MA, PGS/ASS subtitles. Dolby Vision is applied by libplacebo/libdovi and output as
    HDR10; HDR10+ dynamic metadata feeds libplacebo's tone mapping.
  - **Media Foundation**, for the Dolby-licensed paths only Windows has: real Dolby Vision signalling
    to the display (Dolby Vision Extensions) and DD+ Atmos objects into Windows Spatial Sound
    (Windows' Dolby decoder).
- That combination doesn't exist in any other Windows player. Every Plex-capable client is
  mpv-only, so none of them signals real Dolby Vision or delivers Atmos objects. That gap is why
  this project exists.

## What it isn't

- Not a media server, transcoder or downloader. Plex serves and Sonarr/Radarr acquire; Marquee plays.
- Not cross-platform. It relies on Windows-only pieces on purpose: Media Foundation, Store codec
  extensions, Spatial Sound.
- Not a new decoder or renderer. Decoding and rendering come from libmpv and Media Foundation;
  Marquee's job is the glue, the library and the experience. The one exception is its own MKV
  demuxer (below).
- It never ships Dolby or DTS code. Licensed decoding uses what Windows already has installed.
- No DRM streaming services.

## What it's aiming to be

Infuse-level quality on Windows:

- A beautiful library: artwork, metadata, TMDB matching for local files, continue watching.
- Plex: PIN sign-in, libraries, direct play of the original file (no transcoding when avoidable),
  progress and scrobbling, intro and credits markers.
- Automatic engine choice per file. The user shouldn't need to know there are two engines.
- Display handling: switch HDR on and off, and match the refresh rate to the content.
- Track preferences for multilingual libraries: dual audio, preferred audio and subtitle
  languages, forced subtitles.
- Parked for later: volume stabilization / night mode (mpv audio filters; the Dolby decoder's RF
  mode for Media Foundation, through `DolbyDecoderSettings`).

## Status (2026-12-10)

The real app (`src/Marquee`) exists: Plex PIN sign-in and sync, local folders with TMDB matching, a
SQLite library, the Home / Movies / TV / detail / Sources / Settings screens, and the player on both
engines. `spike/EngineSpike` remains the engine test harness. Engine work proven in the spike
(details and tables in README.md):

- mpv embedded in a WinUI window with its own HDR swap chain.
- Real Dolby Vision through Media Foundation for MP4 **and MKV** (profiles 5 and 8), confirmed on
  the monitor.
- Windows' Dolby decoder emits Atmos objects for JOC tracks.
- TrueHD plays in the Media Foundation engine, decoded in-process with FFmpeg. DTS, DTS-HD MA and
  DTS:X play through DTS Sound Unbound's Windows decoder, with FFmpeg as the fallback. Under Dolby
  Atmos for Headphones that decoder can't reach Spatial Sound (see Surround below).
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
  tone-mapped to SDR, and Dolby Vision profile 5 is reshaped through its RPU. Checked by rendering on DV P5, P7 MEL, P8 MKV and MP4, a UHD M2TS, and SDR H.264, AV1,
  VC-1, MPEG-2 and VP9; confirmed by the user in the app.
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
    DTS spatial format is active.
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

Next: nothing is queued. Still open from above: dual-layer Dolby Vision from a real disc's M2TS,
and night mode (parked).

## The app (`src/Marquee`)

- **Shell:** `Shell/MainWindow` is Mica + the WinUI `TitleBar` control (search box in it) +
  `NavigationView`. Pages live in a `Frame`; Home and Library cache themselves and restore scroll.
  The player is a full-window layer over the shell (`ShowPlayerLayer`), not a page.
- **Look:** the design is a dark graphite / amber canvas ("Nightfall" was the designer's placeholder
  name). `Themes/Palette.xaml` overrides WinUI's own resources (system accent colors, button,
  combo box, nav and expander brushes) so native controls take the palette; `Themes/Styles.xaml`
  holds text and button styles; `Themes/Generic.xaml` the `SettingsCard` template. Icons are Segoe
  Fluent Icons glyphs; the app icon is rendered by `tools/make-icon.ps1`.
- **Data:** `Data/LibraryDatabase.cs`, SQLite via Microsoft.Data.Sqlite at
  `%LOCALAPPDATA%\Marquee\library.db`. One `items` table for movies/shows/seasons/episodes (ids
  `p:{server}:{ratingKey}` for Plex, `f:{hash}` / `fs:{hash}` for files), file versions and cached
  details (cast, streams, chapters, markers) as JSON columns, `matches` for TMDB, `meta` for
  settings and secrets. Plex and TMDB tokens are DPAPI-encrypted (`Data/Secrets.cs`). Schema is
  versioned with `PRAGMA user_version`; migrations are idempotent `CREATE ... IF NOT EXISTS`.
- **Plex:** `Plex/PlexService` (PIN sign-in, `plex.tv/api/v2/resources`, a connection chosen by
  probing local → remote → relay), `PlexServerApi` (paged listings, metadata, timeline, scrobble),
  `PlexMapper` (JSON → rows). Image references are stored as `plex:{server}:{path}` and resolved
  to the server's photo transcoder at display time, so a server changing address breaks nothing.
  Direct play is the part URL plus the token; Marquee's readers read it through `HttpRangeStream`.
- **Sync:** `Library/LibrarySync` runs a full Plex pass (types 1–4) and On Deck at startup and
  every 30 min, rescans watched folders on change (debounced), then `TmdbMatcher` matches local
  items. A rescan re-applies stored matches without calling TMDB; manual matches are locked.
  Local artwork next to the files beats TMDB's.
- **Player:** `Player/PlaybackPlanner` picks the version, audio (preferred language → Atmos →
  lossless → channels), subtitles (off / forced-only / always), resume point and engine.
  Automatic routing uses Media Foundation only when it adds something (real DV, DD+ Atmos
  objects, DTS:X objects under a DTS spatial format), plays the container (MKV, MP4, MPEG-TS) and
  can show the chosen subtitles. TrueHD Atmos objects and surround as speakers play with either
  engine (`Player/SpatialChoice` decides for both).
  - **Fallback to mpv** (`PlayerView.FallBackToMpvAsync`): it covers three Media Foundation
    failures, each followed by a message saying mpv plays the file (and Dolby Vision shows as HDR10):
    - `OpenAsync` throws.
    - `Failed` fires while playing: `MediaFailed`, which a reader error also raises through
      `NotifyError`.
    - A reopen for an audio track change fails.
  - mpv starts at the position of the last settled tick, or the request's start if Media Foundation
    failed while opening; a failed Media Foundation reports 0. The Media Foundation engine is
    unloaded (`Unload`), dropping its reader and Spatial Sound playback.
  - `IPlayerEngine.Failed` means the file stopped playing; subtitle problems are `Warning`.
  - Media Foundation can fail a few ms *after* `MediaOpened` (H.264 High 10: `DecodingError`
    0x80004005), while `OpenEngineAsync` is still finishing. So opens are counted, and one an engine
    change has overtaken leaves the player alone. `MediaFailed` also fires several times per
    failure, some after the source is cleared.
  `MpvEngine` and `MediaFoundationEngine` implement
  `IPlayerEngine`; `PlayerView` runs a 50 ms tick, reports Plex timeline/progress every 10 s,
  scrobbles at 90 % or the final credits, shows skip-intro/credits from markers and counts down
  to the next episode. Those two (`Prompts` in `PlayerControls`) show by themselves for 5 s when
  they come up, controls hidden or not, then only with the controls (Settings → Pop up skip and up
  next; off, up next holds the controls up instead).
  - Skip intros / credits automatically jump a marker only when playback runs into it, never after
    a seek into it. Markers wait until the engine reports a position near where it opened, since
    mpv can report the previous file's for a moment. An episode's final credits start the next one,
    if it plays automatically.
  - At an episode's very end, Settings → When an episode ends plays the next one or returns to the
    show's page. That holds even after up next was cancelled: Cancel only stops the credits
    countdown. After a show's last episode the player always returns to the show.
  - The user's star rating (`RatingControl`, Plex's 0–10 `userRating`) syncs through `/:/rate`;
    local items keep theirs across rescans.
  - **Track choices:** audio or subtitles picked in a movie are kept with the movie, by ordinal.
    Picked in an episode, they're kept for the whole show (`Library/ShowTrackPreferences`,
    `show-tracks:{showId}` in `meta`), so the next episode and any later one play the same kind of
    track.
    - A choice is stored as what the track is, not where it sits, because episode files order
      their tracks differently (a season from another release, for one).
    - Each episode gets the track in that language most like it: the same name first (a release
      can flag its forced track in one episode and not the next), then forced or not, the regional
      variant (pt-BR and pt share a language key), codec and channels.
    - Subtitles off stays off. Without a match, the episode's own older choice applies, then the
      settings.
- **Chapters:** both engines read the file's own: mpv's chapter list, or in Media Foundation
  `IDemuxer.ReadChapters` (the playback demuxer for MKV and MPEG-TS, the libavformat header read for
  MP4).
  - A Plex item whose chapters Plex names keeps Plex's list.
  - Otherwise the file's chapters are used, each with Plex's thumbnail at the same index.
  - A file whose chapters can't be read plays without them.
- **Seek previews** (`Player/SeekPreviews`, the card in `PlayerControls`): while the pointer skims a
  seek bar (or drags its thumb), a card above it shows the picture, the time and the chapter.
  - `SeekPreviews` opens a `FrameThumbnailer` on a thread of its own once the engine has opened
    the file. It decodes only the newest position asked for, so skimming shows the latest picture
    it can get to.
  - The last 48 pictures are kept, keyed by keyframe (MKV cues) or by 2 s bucket.
  - The card is 288 DIPs wide (176 in the mini player), and pictures are decoded at that width
    times the display scale.
  - While it shows, the full player's controls don't auto-hide.
  - A file with no pictures (MKV without cues, unsupported codec) gets the time only.
- **Display matching** (`Player/DisplayMatcher`, `Interop/DisplayControl`), per Settings →
  Playback → Display. It runs before the engine opens and undoes everything when the player closes,
  including when the window closes.
  - **Dynamic range:** off, HDR video turns HDR on (the default), or match each video (also off for
    SDR). HDR is from the library's stream info (DV profile, PQ/HLG transfer).
  - **Frame rate** (off by default): the highest offered refresh rate that's a whole multiple of the
    MKV's frame rate (its DefaultDuration), unless the current one already is.
    - On a 240 Hz monitor: 23.976/29.97/59.94 fps → 119.88 Hz, 25/50 → 100 Hz, and 24/30/60 stay.
  - **Interop:**
    - HDR uses DisplayConfig: device info 15/16 (Windows 11 24H2 HDR state), else 9/10.
    - Refresh rates use the legacy mode API with CDS_FULLSCREEN, as Kodi does. Nothing is saved, and
      restoring means returning to the saved mode.
    - Windows lists integer rates; one below a multiple of 6 (23, 29, 59, 119) is the NTSC
      ×1000/1001 rate.
  - **Crash safety:** a `display-restore` marker in `meta` covers a crash. Windows reverts a
    CDS_FULLSCREEN mode when the process dies anyway; HDR stays changed, and the next start puts it
    back.
  - The statistics overlay shows the display line.
- **Controls over mpv:** XAML can't draw over mpv's child HWND, so the controls live in
  `Player/OverlayWindow`: a borderless, owned, non-activating top-level window kept over the video,
  hosting a second `PlayerControls` bound to the same view model. Over Media Foundation the
  controls are inline. While the controls are auto-hidden, `Player/CursorBlocker` (an invisible
  Win32 window over the stage) hides the mouse cursor.
- **Mini player** (`Player/MiniPlayer`, the picture-in-picture button): the main window itself,
  reshaped. It has no title bar, rounded corners and is always on top; it opens bottom-right or
  where it was last (`MiniPlayer` in settings).
  - The window is sized to the video's aspect and held to it while resizing (`WM_SIZING`
    subclass), and the video fills it (MF `UniformToFill`, mpv `panscan=1`), so no bars show.
  - It drags from anywhere by polling the pointer each frame, because the press can land in the
    main window, mpv's overlay or the cursor blocker. Windows' move loop would Aero Snap it.
  - The controls (`MiniChrome`) show only while the pointer is over it. A double-click returns to
    the full player.
  - `CompactOverlayPresenter` isn't used: it always keeps a title bar.
- **Logs:** `%LOCALAPPDATA%\Marquee\marquee.log` (startup, playback decisions, Marquee's readers,
  errors) and `mpv.log` next to it.

## Tech stack

- C# 14 on .NET 10 (LTS). The SDK (10.0.403) is pinned in `mise.toml`, so inside the repo
  `dotnet` is mise's. The system-wide .NET 9 SDK in Program Files is not used. WinUI 3 via
  Windows App SDK 2.6.4, unpackaged (`WindowsPackageType=None`), self-contained, x64 only.
- App packages: Microsoft.Data.Sqlite and System.Security.Cryptography.ProtectedData 10.0.14,
  CommunityToolkit.Mvvm 8.4.2 (`[ObservableProperty]` on partial properties).
- **libmpv**: `libmpv-2.dll` from shinchiro's `mpv-dev-x86_64-v3` builds. `tools/fetch-libmpv.ps1`
  downloads it into `lib/` (gitignored), and the csproj copies it to the output. P/Invoke lives in
  `Mpv/LibMpv.cs`.
- mpv is embedded with `wid` into a plain Win32 child window (`Interop/VideoHostWindow.cs`), so it
  keeps its own D3D11 swap chain (gpu-next + libplacebo + libdovi) and can output HDR. The cost is
  airspace: XAML can't draw over that window, so popups and overlays must hide it or live elsewhere.
  mpv's own OSD and OSC work. The spike loads the user's `%APPDATA%\mpv\mpv.conf` (`config=yes`).
- **Media Foundation**: WinRT `MediaPlayer` plus WinUI `MediaPlayerElement`. It depends on Store
  packages: HEVC Video Extensions, Dolby Vision Extensions (`DolbyLaboratories.DolbyVisionAccess`)
  and the Dolby Digital Plus decoder (`DolbyLaboratories.DolbyDigitalPlusDecoderOEM`). All of them
  work from the unpackaged app.
- **libass** 0.17.5 renders ASS/SSA subtitles (and SRT converted to ASS) for the Media Foundation
  engine. It's separate from the libass inside libmpv.
  - `tools/build-libass.ps1` builds one `lib/libass/libass.dll` with meson + MSVC. FreeType,
    FriBidi, HarfBuzz and libunibreak are pinned meson wraps, linked in statically.
  - Fonts come from the DirectWrite provider (no fontconfig); the assembly is on (nasm).
  - libunibreak provides `ASS_FEATURE_WRAP_UNICODE` (Unicode line breaking). It's on for converted
    text, so Japanese and Chinese lines without spaces wrap. ASS scripts keep VSFilter's breaking
    at spaces, which they're authored for.
  - It's built without iconv, so input must be UTF-8.
  - P/Invoke lives in `Subtitles/LibAss.cs`.
- **Subtitles for Media Foundation** (`Marquee.Playback/Subtitles/`, `Player/SubtitleOverlay`).
  This is mpv's approach without mpv's code:
  - **Text:** SRT and WebVTT become ASS events under a 1080p Segoe UI style (`TextSubtitles`).
    - Markup converts: i/b/u/s, font colour and face.
    - `{\an8}` and other override blocks pass through; literal braces are escaped as `\{`.
    - libass renders them, and ASS/SSA, at the overlay's own resolution (`AssRenderer`).
    - As with mpv's defaults, converted text may sit in the black bars and scales with the window,
      not the picture.
  - **Bitmaps:** PGS, VobSub and DVB go through FFmpeg's decoders (`BitmapSubtitleRenderer`).
    - A PGS set can reuse objects from earlier sets in its epoch, so after a jump decoding
      restarts at the last epoch start or acquisition point.
    - A canvas the shape of the video maps onto it. A 1080p canvas over a cropped encode is scaled
      to the video's width and centred, as if the bars were still there.
  - **Packets come through the container's index where it has one** (`Subtitles/SubtitleSources`):
    - MKV: mkvmerge writes a cue entry for every subtitle block, with `CueRelativePosition` (the
      block's offset in its cluster) and `CueDuration`. `MatroskaSubtitleSource` reads exactly the
      blocks from 10 s before to 60 s after the playing time, through its own 16 KB-buffered
      demuxer. So seeks and track switches show lines that are already on screen.
    - MP4: Windows' MP4 source doesn't hand subtitle tracks over, so `SeekingSubtitleSource` reads
      the track through a libavformat demuxer of its own (MP4's sample tables index every
      sample), over the same window. tx3g samples become SubRip-style text with their style runs
      as i/b/u tags (`Demuxing/MovText`), and go through the text path above. Plex calls them
      `mov_text`.
    - Otherwise (MPEG-TS, an MKV without those entries) `TappedSubtitleSource` taps the playback
      demuxer (`IDemuxer.Tap`) and misses lines that began before a seek's keyframe.
  - **Fonts and encodings:** fonts attached to the MKV go to libass. File encodings are detected
    (BOM, strict UTF-8, else Windows-1252), because libass only takes UTF-8.
  - **Timing:** `SubtitlePlayback` renders on its own thread, once per video frame, against the
    `PresentationClock` (see the TrueHD Atmos sync notes).
  - **Drawing:** `SubtitleOverlay` draws the newest frame as `WriteableBitmap`s on a Canvas over
    `MediaPlayerElement`. That's XAML content, so in HDR it shows at Windows' SDR brightness.
  - **Out of the controls' way:** while the controls show, `PlayerView` gives the engine a bottom
    reserve (the bar's height plus 20 DIPs), and bottom subtitles glide above it.
    - libass's line position (mpv's `sub-pos`) moves only plain bottom-aligned events, so signs
      placed with `\pos` and top lines stay put. `AssRenderer.LinePosition` mirrors libass's
      `y2scr_sub`/`y2scr_top` so the lift is just what's needed.
    - PGS images in the lower half shift together.
    - `SubtitlePlayback` eases the reserve, matching the controls' 0.2 s fade.
    - mpv gets an approximate `sub-pos`, eased on the 50 ms tick.
  - **Colours:** Settings → Subtitles sets text and outline colours for plain text (SRT, WebVTT) in
    both engines: the converted style's colours here, `sub-color`/`sub-outline-color` in mpv.
    Styled ASS keeps its own colours; PGS and VobSub are pictures.
  - `EngineSpike --sub-test <folder> [--sub-track N] [--start S] [--sub-reserve PX] <video>` lists
    an MKV, MP4 or MPEG-TS file's subtitle tracks (and an MKV's index coverage), then renders each
    around `--start` to PNGs plus a report, reading them as playback would. Given a
    .srt/.vtt/.ass/.ssa file instead, it renders that file's first cues from `--start`.
    `--sub-reserve` renders as if the controls took that many pixels at the bottom.
- **Marquee's own demuxing** (`Demuxing/`, `Matroska/`, `MediaFoundation/DemuxerMediaSource`).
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
  - Audio: DD+, AC-3 and AAC pass through compressed, so Windows' Dolby decoder decodes them with
    objects intact. Laced AAC frames are handed over one at a time, as DTS's are. Surround that the
    output would mix down plays outside Media Foundation instead (Surround as Spatial Sound
    speakers, below).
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
- **Preview pictures** (`Previews/`): `FrameThumbnailer` decodes keyframes with libavcodec through
  a demuxer of its own, so playback isn't disturbed.
  - **Finding the keyframe:**
    - MKV: the last video cue at or before the time; its `CueRelativePosition` reads just that
      block (`MatroskaDemuxer.ReadPacketAt`).
    - MP4 and MPEG-TS: `FfmpegDemuxer.ReadKeyframe`, the first keyframe from where libavformat's
      timestamp search lands, within about a GOP of the time.
  - **Decoding:** software, slice-threaded on half the cores (at most 8), with the loop filters
    skipped.
  - **Cost over SMB per picture:**
    - MKV: about 40 ms to read and 20–80 ms to decode.
    - M2TS: 200–400 ms.
  - **Colour** (`PreviewPicture`): each output pixel averages a 4×4 grid of its area.
    - SDR goes straight through.
    - PQ and HLG are tone-mapped with BT.2390's roll-off to 100-nit SDR white (as Jellyfin's
      trickplay does; 203 looked dim), then converted to BT.709. The peak is the frame's 99.9th
      percentile.
    - **DV profile 5:** the base layer is IPTPQc2, so it's reshaped first, as libplacebo does it:
      - Each component goes through its polynomial or MMR curve.
      - Then the RPU's matrix (minus its offset) gives non-linear LMS; PQ linearizes it.
      - Then its LMS matrix, followed by the fixed Hunt-Pointer-Estevez LMS→BT.2020 RGB.
    - The RPU comes from libavcodec's `AV_FRAME_DATA_DOVI_METADATA`. FFmpeg.AutoGen doesn't bind
      `dovi_meta.h`, so `Previews/DoviMetadata.cs` declares the structs from FFmpeg 9.0's header.
      Recheck them against the header when FFmpeg's major version changes.
- **TrueHD Atmos objects** (`SpatialAudio/`, `native/truehd-ffi/`):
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
- **Surround as Spatial Sound speakers** (`SpatialAudio/SpatialBeds`, `ChannelBedDecoder`;
  Settings → Audio, on by default):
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

## Repo layout

```
src/Marquee/              The app (WinUI 3)
  Shell/                  MainWindow, theme accent, formatting, log
  Pages/                  Home, Library, movie/show detail, Sources, Settings, match dialog
  Controls/               Poster/episode cards (hover lift + glow), episode row, SettingsCard
  Player/                 Planner, engines, PlayerView, PlayerControls, overlay window, cursor blocker,
                          subtitle overlay
  Data/                   SQLite library, models, settings, DPAPI secrets
  Plex/                   plex.tv + Plex Media Server API, JSON mapping
  Library/                Sync, folder scanner, file-name parser, TMDB, details, watch state
  Imaging/                Disk image cache, Img.Source attached property, average color
  Themes/                 Palette (overrides WinUI resources), styles, Generic.xaml
  Assets/                 App icon (generated by tools/make-icon.ps1)
src/Marquee.Playback/     Engine library shared by the app and the spike
  Mpv/                    libmpv P/Invoke, player wrapper, the clock Spatial Sound follows beside mpv
  MediaFoundation/        The MediaStreamSource over Marquee's demuxers, MF diagnostics, the Atmos
                          probe, the presentation clock
  Demuxing/               IDemuxer and its track model, the reader factory, libavformat's demuxer
                          (MPEG-TS, MP4 subtitles), tx3g text
  Matroska/               Marquee's MKV demuxer, FFmpeg audio decoding, DV RPU conversion
  IO/                     File/URL opening, HttpRangeStream for Plex direct play
  Interop/                Win32 child window that hosts mpv; Store codec runtime preload; display
                          HDR state and refresh rate
  SpatialAudio/           Windows Spatial Sound output, TrueHD Atmos and surround-as-speakers
                          playback, the audio trace
  Subtitles/              libass and FFmpeg subtitle renderers, sources, the subtitle thread
  Previews/               Seek-bar pictures: keyframe decoding, SDR conversion, DV P5 reshaping
spike/EngineSpike/        WinUI 3 test harness: both engines, A/B, probes, Atmos lab
  samples.txt             your test files, label|path (gitignored; copy samples.example.txt)
native/truehd-ffi/        Rust C ABI over the truehd crate (TrueHD Atmos)
native/dovi-ffi/          Rust C ABI over the dolby_vision crate (DV RPU conversion)
tools/                    fetch-libmpv.ps1, fetch-ffmpeg.ps1, build-native.ps1, build-libass.ps1,
                          make-icon.ps1
lib/                      libmpv-2.dll, ffmpeg/, truehd/, dovi/, libass/ (gitignored, fetched or built)
mise.toml                 Rust toolchain and libass build tool pins
```

The engine code is `internal`; `Marquee.Playback` grants `InternalsVisibleTo` to `Marquee` and
`EngineSpike`. Its csproj carries the native DLLs, which flow into both outputs.

## Build, run, test

```powershell
mise install                      # .NET SDK, Rust, plus Python/uv/meson/ninja/nasm for libass (mise.toml)
./tools/fetch-libmpv.ps1
./tools/fetch-ffmpeg.ps1
./tools/build-native.ps1          # cargo build → lib/truehd/marquee_truehd.dll, lib/dovi/marquee_dovi.dll
./tools/build-libass.ps1          # meson + MSVC → lib/libass/libass.dll
dotnet build src/Marquee -p:Platform=x64
src/Marquee/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/Marquee.exe
dotnet build spike/EngineSpike -p:Platform=x64
spike/EngineSpike/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/EngineSpike.exe
```

- App test flags: `--page home|movies|shows|sources|settings`, `--open "title"` (detail page of
  the best search match), `--play "title"` (resumes it, or a show's next episode), `--mute`.
  Before `--play`: `--audio N` and `--subtitle N` start with that audio or subtitle ordinal
  whatever the preferences say, `--speed X` plays at that speed, and `--start SECONDS` starts
  there and stops progress reporting, so a test run doesn't move the resume point in the library
  or on Plex.
- Unattended app runs: closing the main window (`Process.CloseMainWindow()`) closes the player
  properly, and Spatial Sound playback logs a summary as it stops (`Spatial Sound stopped: … sync,
  resyncs, underruns`). Keys sent with `SendKeys` after `SetForegroundWindow` are often lost:
  Windows refuses the focus change to a background process.
- Seeing the app without clicking: `PrintWindow(hwnd, …, PW_RENDERFULLCONTENT)` captures the main
  window from a **DPI-aware** process (a DPI-unaware one gets a virtualized, cropped rect). It
  doesn't include the mpv overlay window; capture the screen region for that.
- Hovering by `SetCursorPos` reaches whichever window is on top at that point, which is often the
  terminal overlapping the app's bottom edge. Check `WindowFromPoint` first.
- A running Marquee locks its exe; close it before rebuilding. `dotnet` prints in the Windows
  display language, so grep build logs for ` error ` rather than English text.

- CLI: `--engine mpv|mf`, `--start SECONDS`, `--mute`, `--fullscreen`, `--exit-after N` (also adds
  a 3-second position heartbeat), `--probe`, `--native-mkv` (Windows' own MKV and MPEG-TS sources
  instead of Marquee's), `--no-dv`, `--audio-track N`
  (0-based index in Media Foundation's track list), `--ffmpeg-dts`, `--truehd-atmos`,
  `--spatial-beds` (the app's surround-as-speakers decision for the preferred or `--audio-track`
  track), `--audio-trace` (log every audio format the process opens), `--dolby-rf` (leave
  Windows' Dolby decoder at its compressed RF default), then the path. Other modes:
  - `--extract-track N --start S --seconds D --out f.thd <mkv>` writes raw packets, for example a
    TrueHD clip for truehdd.
  - `--sub-test <folder> [--sub-track N] [--start S] [--sub-reserve PX] <video or subtitle file>`
    renders subtitles to PNGs (MKV, MP4 or MPEG-TS).
  - `--preview-test <folder> <video>` renders 12 seek-bar pictures spread over the file into
    `previews.png`, with `report.txt` (keyframe times, colour path, read and decode times).
  - `--atmos-lab x.atmos --bed p2.caf` opens the Atmos lab.
  - `--dv-info out.txt <video>` writes the Dolby Vision configuration, the first RPU (e.g. P7 FEL
    vs MEL) and how many of the first 500 frames carry an RPU, and exits. On a dual-layer M2TS
    that shows the enhancement layer's RPUs reaching the base layer.
  - `--chapter-info out.txt <video>` writes the chapters Marquee's reader finds (MKV, MP4,
    MPEG-TS) with their start, end and title, and exits.
  - `--display-info out.txt` writes each monitor's HDR state, mode, offered rates and the rate each
    common frame rate would get. It changes nothing.
  - `--display-test out.txt` switches the primary monitor for 23.976 fps and back, then HDR off and
    on, logging each step. The screen blanks a few times.
  - `--set-hdr on|off` sets HDR on the primary monitor.
- With `--mute`, Spatial Sound output (TrueHD Atmos, surround as speakers) is silent but still
  decodes and syncs, and the heartbeat logs sync error, rate, resyncs and underruns.
- To see which codecs are really in use, list the running process's loaded modules
  (`(Get-Process -Id <pid>).Modules`): `DTSXDecoder.dll`, `DolbyVisionPlugin.dll`,
  `avcodec-63.dll`, `avformat-63.dll`.
- Keys: F2 swaps engine at the same position and audio language, F3 picks the next audio track,
  F11/Esc toggle full screen.
- Logs: `%LOCALAPPDATA%\Marquee\EngineSpike\spike.log` (everything shown in the status pane) and
  `mpv.log`. For unattended runs use `--mute --exit-after 12` and read the logs.
- Only a human can verify Dolby Vision mode on the display (its own menu or indicator) and audible
  Atmos heights. Ask; don't assume.
- A running spike window locks the exe; close it before rebuilding.

## Environment

Machine-specific details live in `CLAUDE.local.md`, which is gitignored: hardware, network paths,
the media server's address, audio endpoint names. What the code assumes about any setup:

- **Display:** Windows 11 x64 with an HDR, Dolby Vision-capable display. Dolby Vision can work over
  DisplayPort, not only HDMI, and some monitors need it enabled in their own menu. Windows may
  under-report a panel's peak luminance; mpv's `target-peak` corrects that.
- **Spatial audio:** a Windows spatial format (e.g. Dolby Atmos for Headphones via Dolby Access)
  active on the output endpoint. Headset endpoints are often stereo. The spatial renderer places
  objects, static or dynamic, but a shared-mode stream is first mixed to whatever formats the
  endpoint takes.
  - Normally a headset endpoint with a spatial format on takes 5.1 and 7.1 as is, though its mix
    format says stereo.
  - An endpoint can get stuck refusing them, and then 5.1 played the usual way arrives as stereo.
    Re-selecting the spatial format in Windows' sound settings clears that state.
  - WASAPI exclusive mode bypasses the renderer.
- **Audio endpoints:** their GUIDs change when Windows re-enumerates a device, so pin them by name.
- **Media:** UNC paths work everywhere. Mapped drives can hang everything when the SMB redirector
  stalls.
- Debugging: WinDbg's `cdb` is under `C:\Program Files\WindowsApps\Microsoft.WinDbg_*\amd64`.
  Attach non-invasively with `cdb -pv -p <pid> -y C:\nosymbols -c "~*kc 18; qd"`. Downloading from
  the symbol server takes minutes and keeps the target suspended. `dumpbin` ships with VS 2022
  Community.

## Gotchas learned the hard way

- An unreferenced `DispatcherQueueTimer` gets garbage-collected and silently stops firing. Keep
  timers in fields.
- `MediaPlaybackItem(source, startTime)` trims the item: positions become relative and nothing
  before the start is reachable. Seek after `MediaOpened` instead.
- `AudioEncodingProperties.IsSpatial` is false even for Atmos tracks, so it's useless as a check.
- Windows' Dolby decoder compresses DD+ and AC-3 heavily unless told otherwise: RF mode,
  compression 100 (see `DolbyDecoderSettings`). Measuring it with EBU loudness range hides it;
  compare short-term loudness binned by level instead.
- Matroska blocks can lace several audio frames; some DTS-HD MA tracks have 8 per block, and
  mkvmerge's AAC about 6. Windows' Dolby decoders accept the frames concatenated, but FFmpeg's DTS
  decoder and Windows' AAC decoder (raw AAC has no sync words) decode only the first frame of a
  buffer. Feed laced frames one at a time (`MediaPacket.Frames()`), or playback races ahead.
- Windows' AAC decoder rejects an `MFAudioFormat_AAC` type whose `MF_MT_USER_DATA` is just the
  AudioSpecificConfig: it wants the 12 bytes of `HEAACWAVEINFO` after its `WAVEFORMATEX` first
  (`mmreg.h`). The player then drops the audio stream without an error and plays the video silent.
- A TrueHD block is a single 40-sample access unit. Batch the decoded PCM into ~40 ms samples
  instead of handing Media Foundation over a thousand samples a second.
- After a seek, `MediaPlaybackSession` misleads an external audio clock in two ways:
  - It fires "Playing" in response to `Play()` while a deferred `MediaStreamSource.Starting` is
    still holding the start.
  - Once frames flow, it reports the *requested* position (e.g. 10:00.000) for a while, although
    it presents from the keyframe passed to `SetActualStartPosition` (e.g. 9:54.719).
  
  Anchor to the actual start after the start is released, and ignore polled positions for about a
  second. `PresentationClock` does this for anything timed to Media Foundation's video (TrueHD
  Atmos, subtitles); `DemuxerMediaSource` raises `StartReleased` even when no start gate holds it.
- libavformat's MPEG-TS seek (`avformat_seek_file`) is a binary search that reads packets of the
  given stream for their decode timestamps:
  - On a stream set to `AVDISCARD_ALL` it never finds one and reads to the end of the file (minutes
    on a 57 GB M2TS over SMB). `FfmpegDemuxer.SeekTo` enables the stream while it searches.
  - Searching for the first timestamp lands *after* the first keyframe, whose decode time is
    earlier than its presentation time, so the start of the file is a byte seek to 0.
  - MP4 can't byte-seek, and seeking it to `long.MinValue` fails without moving: its seek
    subtracts its PTS offset, which overflows. Seek to the stream's start time instead.
  - Without `avformat_find_stream_info`, MP4's file duration stays unset; the streams' own
    durations are there.
- Blu-ray M2TS quirks:
  - Each PGS segment comes in its own PES packet, and libavformat hands them out one by one;
    collect them into display sets.
  - The TrueHD PID also carries an AC-3 core, which libavformat exposes as a second audio stream
    right after it. Plex lists it too, so ordinals still match.
  - Languages live in the disc's playlists, not the M2TS, so every track is "und".
- Many UHD Blu-ray PGS tracks are authored grey, not white, so they aren't glaring over HDR. mpv
  shows them grey too; that isn't a palette bug.
- A WEB-DL MKV usually carries a "Forced" text track with only a handful of events (signs, foreign
  dialogue), so a forced track that renders nothing at a given minute is normal.
- Media Foundation's `MediaPlaybackSession.PlaybackRate` is accepted and read back, but playback
  stays at 1× in this app, whatever the source. Don't trust the reported rate; measure the position.
- libswresample remixing 7.1.4 to 7.1 (what mpv does under `audio-channels=7.1`) folds the top
  fronts into front left/right at −3 dB and drops the top backs: they're silent.
- Plex and the container call a DTS:X track 7.1; only decoding shows its 7.1.4, and only with a
  recent enough FFmpeg (master after 9.1).
- mpv with `ao=null` still decodes the audio and times the video against it; `audio-pts` is then a
  clean clock for audio played elsewhere. `ao` can be a `loadfile` per-file option or a property
  (with `ao-reload` mid-file). While mpv seeks, `audio-pts` is unavailable and `time-pos` already
  reports the target.
- libmpv's defaults differ from mpv.exe: no config, OSC or input bindings unless they're set before
  `mpv_initialize`. mpv.conf loads *during* `mpv_initialize`, so the app sets its own settings as
  properties afterwards to win over it.
- A transparent WinUI window needs two things: a `SystemBackdrop` that sets a transparent
  `Windows.UI.Composition` color brush, **and** `DwmExtendFrameIntoClientArea(-1)`. The backdrop
  alone leaves the window opaque black; `WS_EX_LAYERED` doesn't help. Transparent areas then pass
  the mouse through, so `PlayerView` polls the cursor (`GetCursorPos` + `WindowFromPoint` →
  `GetAncestor(GA_ROOT)`) to show the controls; `WindowFromPoint` returns the XAML island's child
  window, not the top-level one.
- A borderless `OverlappedPresenter` window doesn't stay borderless: the presenter puts
  `WS_DLGFRAME` back after the styles are stripped, which shrinks the client area and draws a
  white 3-pixel frame (it showed around mpv's video). `OverlayWindow` answers `WM_NCCALCSIZE` itself
  so there's no non-client area whatever the style says.
- `WS_EX_NOACTIVATE` only stops a click from activating `OverlayWindow`. XAML focusing the pressed
  button, or a menu opening, activates it all the same, and the keyboard goes with it. So the
  overlay forwards keys to the player too, and `PlayerView.ReturnActivation` gives activation back
  to the main window once the press is over and no menu is open. Keys pressed in a menu also tunnel
  through the window root's `PreviewKeyDown`, so the player ignores keys from inside open popups;
  otherwise Esc in a menu closed the player.
- mpv's events reach the UI through the dispatcher's queue, so one can run after the player has
  closed. At a file's end mpv reconfigures its video for the idle screen right after end-file, and
  that event is still queued when "ended" closes the player and destroys mpv. A call on a destroyed
  handle doesn't fail: it waits forever for mpv's core thread, and the window froze. `MpvEngine`
  drops queued events once disposed, and `MpvPlayer` refuses its handle after `Dispose`.
- mpv's video window belongs to mpv's thread: `ShowCursor` from the UI thread doesn't hide the cursor
  over it; set mpv's `cursor-autohide` too.
- XAML can't hide the cursor under a still pointer. WinUI sets cursors from its own input thread
  (`Microsoft.InputStateManager`, with a `LiftedDMITCursorRecalculateClass` message window), so
  `ShowCursor`/`SetCursor` from the UI thread are overridden. A `ProtectedCursor` change is only
  honoured on real pointer movement, and every later recalculation (any layout change in the
  controls triggers one) puts the arrow back. That held for a blank `ProtectedCursor` on an overlay
  element, on the window root, and with a `SendInput` nudge. Only a plain Win32 window works:
  `CursorBlocker` lays an invisible (`WS_EX_NOREDIRECTIONBITMAP`, no class cursor) window over the
  stage while the controls are hidden, and the first movement, click or wheel turn removes it.
- NVIDIA's overlay (the NVIDIA app) injects `nvspcap64.dll` into every Direct3D process and takes a
  full-screen video swap chain for a game ("Press Alt+Z" banner). There's no API for it. The
  driver profile setting 0x809D5F60 ("NVIDIA App Overlay - Flags" in Profile Inspector) set to
  0x10000000 keeps the hook out of the executable; checked by the DLL no longer loading. Creating
  the profile and reading the setting work as a normal user, but `NvAPI_DRS_SetSetting` returns
  `NVAPI_INVALID_USER_PRIVILEGE` (-137) without admin. That's why `Player/NvidiaOverlay` runs
  `Marquee.exe --nvidia-overlay-off` elevated from the Settings card.
- Media Foundation's clock follows its audio renderer. An output that accepts samples but never
  plays them freezes the picture at 0:00 while the player still reports Playing, at idle CPU. One
  example is an S/PDIF port with nothing attached, which Windows makes the default when a headset
  switches off. `PlayerView.WatchAudio` spots a clock that's stuck for 3 s and reopens video-only
  (`PlaybackRequest.WithoutSound`). It retries sound when Windows' default output changes or a
  track is picked. mpv drops the audio track itself (`aid=no`) and keeps playing; Marquee only
  says so.
- x:Bind doesn't call a binding function whose argument is null; the target keeps its old value.
  `Visibility="{x:Bind Bind.VisText(ViewModel.Message)}"` left an empty message box on screen
  after the text cleared. Bind visibilities to bools (`HasMessage`, `HasSkip`, `HasThumb`).
- WinUI 3's XAML compiler doesn't support `x:ClassModifier`; XAML classes are public. A record used
  as `x:DataType` gets a generated parameterless activator, so `required` members break the build.
- `ItemsRepeater` children honour `Canvas.ZIndex`, which is how a hovered card lifts above its
  neighbours. A standard `Button` template clips and paints on hover; cards use `CardButtonStyle`.
- Image backdrops fading into the page need a few percent of fully opaque gradient at the edge:
  at 125 % scale the last pixel row otherwise peeks out while scrolling.
- KeyboardAccelerators on a root element show "Ctrl+F"-style tooltips everywhere; set
  `KeyboardAcceleratorPlacementMode="Hidden"`.
- PowerShell unrolls a `byte[]` returned from a function into the pipeline; return `, $bytes`.
- A struct with a `fixed char` buffer, passed to P/Invoke by `ref`, is marshalled as ANSI unless
  the struct says `CharSet = CharSet.Unicode`. `GetMonitorInfoW` then returned a garbled device
  name, so `DisplayControl` passes such structs by pointer.
- Plex: full metadata JSON has keys differing only in case (`guid` and `Guid`), which PowerShell's
  `ConvertFrom-Json` rejects without `-AsHashtable`. `audienceRating` is Rotten Tomatoes' audience
  score out of 10. Audio streams flag Atmos in `profile` ("dolby truehd + dolby atmos") and
  `displayTitle`; video streams carry `DOVIPresent`/`DOVIProfile` and `colorTrc`.
- TMDB has no keyless access. The user supplies a key in Settings → Library (an API key goes in
  `api_key=`, a read access token as a bearer token).

## Conventions

- Write comments only where the logic isn't obvious.
- Never add AI attribution to commits, PRs or anything else: no Co-Authored-By trailers and no
  "generated with" footers.
- Commit only when asked. The repo is public on GitHub (`origin`,
  `git@github.com:ForceTower/Marquee.git`), so commits carry no personal setup: no IPs, paths,
  hardware or endpoint names, real titles or release names. Those live in `CLAUDE.local.md`; describe
  test files by format ("DV P8 MKV WEB-DL", "UHD remux P7 FEL").
- Licensing: Marquee is GPL-3.0 (`LICENSE`), which suits the GPL libmpv build it bundles
  (shinchiro's). `THIRD-PARTY-NOTICES.md` lists the third-party work and its licenses. The separate
  FFmpeg used for audio decoding is an LGPL build. The `truehd` crate is Apache-2.0, but it is a
  reverse-engineered implementation of Dolby's format, so distributing it would be a legal
  question, not a license one.
