# Seek-bar previews

## The card (`Player/SeekPreviews`, shown by `PlayerControls`)

While the pointer skims a seek bar (or drags its thumb), a card above it shows the picture, the
time and the chapter.

- `SeekPreviews` opens a `FrameThumbnailer` on a thread of its own once the engine has opened
  the file. It decodes only the newest position asked for, so skimming shows the latest picture
  it can get to.
- The last 48 pictures are kept, keyed by keyframe (MKV cues) or by 2 s bucket.
- The card is 288 DIPs wide (176 in the mini player), and pictures are decoded at that width
  times the display scale.
- While it shows, the full player's controls don't auto-hide.
- A file with no pictures (MKV without cues, unsupported codec) gets the time only.

## The pictures (`Marquee.Playback/Previews/`)

`FrameThumbnailer` decodes keyframes with libavcodec through a demuxer of its own, so playback
isn't disturbed.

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
