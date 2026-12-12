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
  demuxer (`docs/demuxing.md`).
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

## Status (2026-12-12)

The real app (`src/Marquee`) exists: Plex PIN sign-in and sync, local folders with TMDB matching, a
SQLite library, the Home / Movies / TV / detail / Sources / Settings screens, and the player on both
engines. `spike/EngineSpike` remains the engine test harness.

Proven so far. `docs/status.md` has each entry in full: what was measured, on which kinds of file,
and what the user confirmed on the display or by ear.

- mpv embedded in a WinUI window with its own HDR swap chain.
- Real Dolby Vision through Media Foundation: profiles 5 and 8 in MP4 and MKV, and profile 7 (UHD
  Blu-ray) converted to 8.1 per frame. Confirmed on the display.
- MPEG-TS and Blu-ray M2TS in Media Foundation (2026-11-03), with Dolby Vision, including the
  dual-layer kind discs carry (not yet tried on a real disc's M2TS).
- Atmos objects: DD+'s through Windows' Dolby decoder, and TrueHD's through Marquee's own decoding
  (about 1 ms sync, confirmed by ear), which no other Windows player does.
- In Media Foundation, TrueHD decoded by FFmpeg, and DTS by DTS Sound Unbound's decoder with FFmpeg
  as the fallback.
- Subtitles in Media Foundation (2026-11-03): SRT, WebVTT, ASS/SSA, PGS, VobSub and DVB, embedded
  or as files, and MP4's tx3g text. Subtitles no longer force mpv and HDR10.
- Display handling (2026-11-03): Windows HDR follows the video and the refresh rate matches the
  frame rate, then both are put back.
- Seek-bar previews in both engines (2026-11-03).
- Chapters from the file in Media Foundation (2026-12-06).
- Surround as Spatial Sound speakers (2026-12-08), for an output that would mix 5.1 or 7.1 down to
  stereo. Confirmed by ear.
- Windows' Dolby decoder in line mode, without its default compression (2026-12-08).
- Falling back to mpv when Media Foundation can't open or play a file (2026-12-10).
- TrueHD Atmos objects and surround speakers beside mpv's video (2026-12-10). Measured in sync;
  not yet heard by ear, and lip sync not judged on the display.
- DTS:X as 7.1.4 through Spatial Sound, beside either engine's video (2026-12-10).
- Playback speed for the audio Marquee plays itself, with its pitch kept (2026-12-10). Media
  Foundation ignores the speed, so it works with mpv only.
- Opening files from Explorer (2026-12-12): Marquee is under "Open with" for video files, and a
  later launch hands its file to the copy already running. Not yet clicked in Explorer's menu.

Next: nothing is queued. Still open: dual-layer Dolby Vision from a real disc's M2TS, and night
mode (parked).

## Reference docs

Each subsystem's design, reasons and limits are in `docs/`, kept out of this file so it stays
short. Read the matching one before changing that area:

- `docs/player.md`: the fallback to mpv, skip and up-next prompts, track choices kept per show,
  chapters, display matching, the mini player, opening files from Explorer.
- `docs/demuxing.md`: Marquee's MKV and libavformat readers, `DemuxerMediaSource`, Dolby Vision
  signalling, profile 7 → 8.1, dual-layer M2TS, chapters.
- `docs/audio-decoding.md`: audio in the Media Foundation engine: passthrough, Windows' Dolby
  decoder settings, DTS Sound Unbound, TrueHD and the FFmpeg build.
- `docs/spatial-audio.md`: TrueHD Atmos objects, surround as Spatial Sound speakers, sync against
  either engine's clock, the audio trace, the Atmos lab and probe.
- `docs/subtitles.md`: subtitles in the Media Foundation engine, libass and its build.
- `docs/previews.md`: seek-bar pictures: the card, keyframe decoding, HDR and Dolby Vision colour.
- `docs/status.md`: the test evidence behind each Status entry above.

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
  - `MpvEngine` and `MediaFoundationEngine` implement `IPlayerEngine`. `PlayerView` runs a 50 ms
    tick, reports Plex timeline/progress every 10 s, scrobbles at 90 % or the final credits, shows
    skip-intro/credits from markers and counts down to the next episode.
  - When Media Foundation can't open or play a file, mpv carries on from the same point with the
    same tracks (`PlayerView.FallBackToMpvAsync`; Settings → Fall back to mpv, on by default).
  - A file path on the command line plays that file, which is how Explorer's "Open with" starts
    Marquee (`PlayerLauncher.PlayFile`): as its library item if the library has the file, else
    on its own. Only one copy runs; a later launch hands its command line to it
    (`Shell/SingleInstance`).
  - The rest is in `docs/player.md` and, for the seek-bar card, `docs/previews.md`.
- **Controls over mpv:** XAML can't draw over mpv's child HWND, so the controls live in
  `Player/OverlayWindow`: a borderless, owned, non-activating top-level window kept over the video,
  hosting a second `PlayerControls` bound to the same view model. Over Media Foundation the
  controls are inline. While the controls are auto-hidden, `Player/CursorBlocker` (an invisible
  Win32 window over the stage) hides the mouse cursor.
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
- Native libraries of Marquee's own, each fetched or built into `lib/` and separate from the
  libass and FFmpeg inside libmpv:
  - libass, for subtitles in the Media Foundation engine (`docs/subtitles.md`).
  - An FFmpeg master build with FFmpeg.AutoGen bindings, for audio decoding, MPEG-TS and MP4
    reading, bitmap subtitles and preview pictures (`docs/audio-decoding.md` has the build and why
    it's master).
  - Two Rust cdylibs: `marquee_truehd.dll` for TrueHD Atmos objects (`docs/spatial-audio.md`) and
    `marquee_dovi.dll` for Dolby Vision RPU conversion (`docs/demuxing.md`).

## Repo layout

```
src/Marquee/              The app (WinUI 3)
  Shell/                  MainWindow, single instance, theme accent, formatting, log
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
docs/                     Subsystem reference and the test evidence (see Reference docs above)
tools/                    fetch-libmpv.ps1, fetch-ffmpeg.ps1, build-native.ps1, build-libass.ps1,
                          make-icon.ps1, install.ps1, uninstall.ps1, register-file-types.ps1,
                          new-signing-cert.ps1
lib/                      libmpv-2.dll, ffmpeg/, truehd/, dovi/, libass/ (gitignored, fetched or built)
mise.toml                 .NET SDK, Rust toolchain and libass build tool pins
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
  the best search match), `--play "title"` (resumes it, or a show's next episode), `--mute`, and
  a bare path, which plays that file. Before `--play` or a path: `--audio N` and `--subtitle N`
  start with that audio or subtitle ordinal whatever the preferences say, `--speed X` plays at
  that speed, and `--start SECONDS` starts there and stops progress reporting, so a test run
  doesn't move the resume point in the library or on Plex.
- Unattended app runs: closing the main window (`Process.CloseMainWindow()`) closes the player
  properly, and Spatial Sound playback logs a summary as it stops (`Spatial Sound stopped: … sync,
  resyncs, underruns`). Keys sent with `SendKeys` after `SetForegroundWindow` are often lost:
  Windows refuses the focus change to a background process.
- A second launch of the same exe hands its arguments to the running copy and exits, so flags
  like `--mute` and `--speed` that only apply at startup need a fresh start. The installed app
  and a Debug build don't see each other.
- Seeing the app without clicking: `PrintWindow(hwnd, …, PW_RENDERFULLCONTENT)` captures the main
  window from a **DPI-aware** process (a DPI-unaware one gets a virtualized, cropped rect). It
  doesn't include the mpv overlay window; capture the screen region for that.
- Hovering by `SetCursorPos` reaches whichever window is on top at that point, which is often the
  terminal overlapping the app's bottom edge. Check `WindowFromPoint` first.
- A running Marquee locks its exe; close it before rebuilding. `dotnet` prints in the Windows
  display language, so grep build logs for ` error ` rather than English text.

- EngineSpike CLI: `--engine mpv|mf`, `--start SECONDS`, `--mute`, `--fullscreen`,
  `--exit-after N` (also adds a 3-second position heartbeat), `--probe`, `--native-mkv` (Windows'
  own MKV and MPEG-TS sources instead of Marquee's), `--no-dv`, `--audio-track N`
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
- This file loads into every session, so it holds what any task needs. A subsystem's detail goes
  in its `docs/` file, and a finished feature gets one line under Status here, with its test
  evidence in `docs/status.md`.
- Licensing: Marquee is GPL-3.0 (`LICENSE`), which suits the GPL libmpv build it bundles
  (shinchiro's). `THIRD-PARTY-NOTICES.md` lists the third-party work and its licenses. The separate
  FFmpeg used for audio decoding is an LGPL build. The `truehd` crate is Apache-2.0, but it is a
  reverse-engineered implementation of Dolby's format, so distributing it would be a legal
  question, not a license one.
