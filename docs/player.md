# The player

Code: `src/Marquee/Player`. `CLAUDE.md` outlines the planner, the two engines and `PlayerView`;
this is the rest. The seek-bar preview card is in `docs/previews.md`.

## Falling back to mpv

`PlayerView.FallBackToMpvAsync` covers three Media Foundation failures, each followed by a message
saying mpv plays the file (and Dolby Vision shows as HDR10):

- `OpenAsync` throws.
- `Failed` fires while playing: `MediaFailed`, which a reader error also raises through
  `NotifyError`.
- A reopen for an audio track change fails.

What happens then:

- mpv starts at the position of the last settled tick, or the request's start if Media Foundation
  failed while opening; a failed Media Foundation reports 0. The Media Foundation engine is
  unloaded (`Unload`), dropping its reader and Spatial Sound playback.
- `IPlayerEngine.Failed` means the file stopped playing; subtitle problems are `Warning`.
- Media Foundation can fail a few ms *after* `MediaOpened` (H.264 High 10: `DecodingError`
  0x80004005), while `OpenEngineAsync` is still finishing. So opens are counted, and one an engine
  change has overtaken leaves the player alone. `MediaFailed` also fires several times per
  failure, some after the source is cleared.

## Markers, up next and ratings

- The skip-intro/credits button and the countdown to the next episode (`Prompts` in
  `PlayerControls`) show by themselves for 5 s when they come up, controls hidden or not, then
  only with the controls (Settings → Pop up skip and up next; off, up next holds the controls up
  instead).
- Skip intros / credits automatically jump a marker only when playback runs into it, never after
  a seek into it. Markers wait until the engine reports a position near where it opened, since
  mpv can report the previous file's for a moment. An episode's final credits start the next one,
  if it plays automatically.
- At an episode's very end, Settings → When an episode ends plays the next one or returns to the
  show's page. That holds even after up next was cancelled: Cancel only stops the credits
  countdown. After a show's last episode the player always returns to the show.
- The user's star rating (`RatingControl`, Plex's 0–10 `userRating`) syncs through `/:/rate`;
  local items keep theirs across rescans.

## Track choices

Audio or subtitles picked in a movie are kept with the movie, by ordinal.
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

## Chapters

Both engines read the file's own: mpv's chapter list, or in Media Foundation
`IDemuxer.ReadChapters` (the playback demuxer for MKV and MPEG-TS, the libavformat header read for
MP4). How the readers find them is in `docs/demuxing.md`.

- A Plex item whose chapters Plex names keeps Plex's list.
- Otherwise the file's chapters are used, each with Plex's thumbnail at the same index.
- A file whose chapters can't be read plays without them.

## Display matching

`Player/DisplayMatcher` and `Interop/DisplayControl`, per Settings → Playback → Display. It runs
before the engine opens and undoes everything when the player closes, including when the window
closes.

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

## Mini player

`Player/MiniPlayer`, the picture-in-picture button: the main window itself, reshaped. It has no
title bar, rounded corners and is always on top; it opens bottom-right or where it was last
(`MiniPlayer` in settings).

- The window is sized to the video's aspect and held to it while resizing (`WM_SIZING`
  subclass), and the video fills it (MF `UniformToFill`, mpv `panscan=1`), so no bars show.
- It drags from anywhere by polling the pointer each frame, because the press can land in the
  main window, mpv's overlay or the cursor blocker. Windows' move loop would Aero Snap it.
- The controls (`MiniChrome`) show only while the pointer is over it. A double-click returns to
  the full player.
- `CompactOverlayPresenter` isn't used: it always keeps a title bar.

## Opening files from Explorer

Marquee is under "Open with" for video files, and in Settings → Apps → Default apps. It never
makes itself the default.

- **Registration:** `tools/register-file-types.ps1`, per user, run by `install.ps1` and undone
  by `uninstall.ps1`. `-Exe` registers another build.
  - A file type per extension (`Marquee.mkv`, …) named in the extension's `OpenWithProgids`,
    `Applications\Marquee.exe` with its `SupportedTypes`, and `RegisteredApplications` pointing
    at `Software\Marquee\Capabilities`.
  - Removal reads the extensions back from `Capabilities\FileAssociations`, so a type a later
    version drops still goes, and leaves other apps' entries alone.
  - Uninstalling runs it under Windows PowerShell 5.1, so the script is ASCII without
    PowerShell 7 syntax.
- **The file:** the command is `"Marquee.exe" "%1"`, and a bare argument is a file to play
  (`MainWindow.RunArguments` → `PlayerLauncher.PlayFile`).
  - A file the library has plays as its item: resume point, markers, track choices, progress to
    Plex. It's found by file name and size (`LibraryDatabase.FindByFile`), since Plex knows the
    file by the server's path. It's read from the path it was opened at, so a Plex item's file
    doesn't need its server.
  - Any other file plays on its own (`FolderScanner.Describe`): named from the file name or a
    "Title (Year)" folder and, for MKV, probed so the planner can route it (Dolby Vision goes to
    Media Foundation). Nothing is kept about it, so it has no resume point.
- **One running copy** (`Shell/SingleInstance`): a later launch hands its command line and
  working directory to the copy already running, over a named pipe, and exits.
  - The mutex and pipe are named after the executable's path, so the installed app and a
    development build each keep to their own copy.
  - The later launch raises the running copy's window itself. Windows gives the foreground to a
    process the user has just started, and refuses one that has been in the background.
  - A running copy that doesn't answer within 10 s leaves the launch to start as usual.
- **Several files at once:** Explorer starts Marquee once per selected file. An engine opens one
  file at a time (three overlapping opens left three readers open in Media Foundation), so each
  file waits for the start in flight (`PlayerView.Idle`) and only the latest plays.
  - Closing the player ends that wait, and it gives up after 10 s: mpv's open never completes
    once the player has closed under it.
