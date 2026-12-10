namespace Marquee.Playback;

/// <summary>
/// Where the video is: media time, whether it's advancing, and how fast (the playback speed, 1 at
/// normal speed), for whatever plays or draws in step with it outside the engine.
/// </summary>
internal readonly record struct VideoClock(long Ticks, bool Playing, double Rate = 1);
