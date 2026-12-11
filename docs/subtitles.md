# Subtitles in the Media Foundation engine

Code: `Marquee.Playback/Subtitles/`, `Player/SubtitleOverlay`. This is mpv's approach without
mpv's code:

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
  `PresentationClock` (see the sync notes in `docs/spatial-audio.md`).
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

## libass

**libass** 0.17.5 renders ASS/SSA subtitles (and SRT converted to ASS) for the Media Foundation
engine. It's separate from the libass inside libmpv.

- `tools/build-libass.ps1` builds one `lib/libass/libass.dll` with meson + MSVC. FreeType,
  FriBidi, HarfBuzz and libunibreak are pinned meson wraps, linked in statically.
- Fonts come from the DirectWrite provider (no fontconfig); the assembly is on (nasm).
- libunibreak provides `ASS_FEATURE_WRAP_UNICODE` (Unicode line breaking). It's on for converted
  text, so Japanese and Chinese lines without spaces wrap. ASS scripts keep VSFilter's breaking
  at spaces, which they're authored for.
- It's built without iconv, so input must be UTF-8.
- P/Invoke lives in `Subtitles/LibAss.cs`.
