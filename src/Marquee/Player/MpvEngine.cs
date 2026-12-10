using System.Globalization;
using Marquee.Data;
using Marquee.Playback;
using Marquee.Playback.Demuxing;
using Marquee.Playback.Interop;
using Marquee.Playback.Mpv;
using Marquee.Playback.SpatialAudio;
using Marquee.Plex;
using Marquee.Shell;
using Microsoft.UI.Dispatching;
using Windows.Graphics;

namespace Marquee.Player;

/// <summary>
/// libmpv in a Win32 child window (its own D3D11 swap chain, so HDR works). Plays everything;
/// Dolby Vision is tone-mapped to HDR10 by libplacebo. Marquee draws the controls, so mpv's own
/// OSC, OSD and key bindings are off.
///
/// TrueHD Atmos objects, and surround the output would mix down to stereo, play through Spatial
/// Sound as they do with Media Foundation (<see cref="SpatialPlayback"/>). mpv then plays the track
/// to its null audio output, so it times the video against it as usual, and Marquee's output
/// follows that silent output's position (<see cref="MpvClock"/>). After a seek or a start, mpv is
/// held paused until that audio is decoded, as Media Foundation's start is.
/// </summary>
internal sealed class MpvEngine : IPlayerEngine
{
    private static readonly TimeSpan HoldLimit = TimeSpan.FromSeconds(1.5);

    private readonly DispatcherQueue _dispatcher;
    private readonly AppSettings _settings;
    private readonly VideoHostWindow _host;
    private readonly MpvPlayer _mpv;
    private readonly string _defaultAo;
    private List<(string Id, TrackOption Option)> _audio = [];
    private List<(string Id, TrackOption Option)> _subtitles = [];
    private PlaybackRequest? _request;
    private TaskCompletionSource? _loaded;
    private int _openGeneration;
    private TimeSpan _position;
    private TimeSpan _duration;
    private TimeSpan _buffered;
    private bool _paused;
    private bool _userPaused;
    private bool _buffering;
    private int _audioDelay;
    private string _description = "mpv";
    private int _stageHeight;
    private int _subtitleReserve;
    private double _subtitleLift;
    private bool _disposed;

    private SpatialPlayback? _spatial;
    private MpvClock? _clock;
    private string? _spatialLabel;
    private bool _spatialFailed;
    private string? _audioRoute;
    private bool _holding;
    private int _holdGeneration;
    private int _spatialGeneration;
    private int _coverTicks;

    public MpvEngine(IntPtr parentWindow, AppSettings settings)
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _settings = settings;
        _host = new VideoHostWindow(parentWindow);
        string log = Path.Combine(App.Services.DataDirectory, "mpv.log");
        _mpv = new MpvPlayer(_host.Handle, log,
        [
            ("config", settings.LoadMpvConfig ? "yes" : "no"),
            ("osc", "no"),
            ("osd-level", "0"),
            ("input-default-bindings", "no"),
            ("input-vo-keyboard", "no"),
            ("input-cursor", "no"),
            ("cursor-autohide", "no"),
            ("keep-open", "no"),
            ("idle", "yes"),
            ("force-window", "yes"),
            ("vo", "gpu-next"),
            ("gpu-api", "d3d11"),
            ("target-colorspace-hint", "yes"),
            ("sub-auto", "fuzzy"),
            ("cache", "yes"),
            ("demuxer-max-bytes", "512MiB"),
            ("demuxer-readahead-secs", "30"),
            ("network-timeout", "30"),
        ]);
        _mpv.Message += message => Log.Info($"mpv: {message}");
        _mpv.StateChanged += id => Post($"mpv {id}", () => OnStateChanged(id));
        _mpv.FileEnded += error => Post("mpv ended", () =>
        {
            _loaded?.TrySetException(new InvalidOperationException(error ?? "ended"));
            if (error is null)
            {
                Ended?.Invoke();
            }
            else
            {
                Failed?.Invoke($"mpv couldn't play this file: {error}");
            }
        });

        // Marquee's own settings win over mpv.conf, which loads during initialization.
        TrySet("hwdec", settings.HardwareDecoding);
        if (settings.ToneMapping != "auto")
        {
            TrySet("tone-mapping", settings.ToneMapping);
        }

        if (settings.AudioDevice is { Length: > 0 } device)
        {
            TrySet("audio-device", $"wasapi/{device}");
        }

        TrySet("audio-exclusive", settings.ExclusiveAudio ? "yes" : "no");
        TrySet("volume", settings.Volume.ToString(CultureInfo.InvariantCulture));
        TrySet("sub-color", settings.SubtitleColor);
        TrySet("sub-outline-color", settings.SubtitleOutlineColor);
        _defaultAo = _mpv.GetProperty("ao") ?? "";
    }

    public EngineMode Kind => EngineMode.Mpv;
    public string Description => _description;

    /// <summary>While held for Spatial Sound, mpv is paused but playback isn't: it's buffering.</summary>
    public bool IsPlaying => !(_holding ? _userPaused : _paused) && !_buffering;

    public bool IsBuffering => _buffering || _holding;
    public TimeSpan Position => _position;
    public TimeSpan Duration => _duration;
    public TimeSpan Buffered => _buffered;
    public bool CanShowSubtitles => true;

    public bool CanShowSubtitle(int ordinal) => true;

    public bool CanShowSubtitleFile(string path) => true;
    public IReadOnlyList<TrackOption> AudioTracks => _audio.Select(a => a.Option).ToList();
    public IReadOnlyList<TrackOption> SubtitleTracks => _subtitles.Select(s => s.Option).ToList();
    public int? SelectedAudio { get; private set; }
    public int? SelectedSubtitle { get; private set; }
    public IReadOnlyList<Chapter> Chapters { get; private set; } = [];

    public double Volume
    {
        get => double.TryParse(_mpv.GetProperty("volume"), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 100;
        set
        {
            TrySet("volume", Math.Clamp(value, 0, 100).ToString(CultureInfo.InvariantCulture));
            if (_spatial is not null)
            {
                _spatial.Output.Volume = (float)(Math.Clamp(value, 0, 100) / 100);
            }
        }
    }

    public bool Muted
    {
        get => _mpv.GetProperty("mute") == "yes";
        set
        {
            TrySet("mute", value ? "yes" : "no");
            if (_spatial is not null)
            {
                _spatial.Output.Muted = value;
            }
        }
    }

    /// <summary>Audio played through Spatial Sound follows mpv's speed through <see cref="MpvClock"/>.</summary>
    public double Speed
    {
        get => double.TryParse(_mpv.GetProperty("speed"), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ? s : 1;
        set => TrySet("speed", value.ToString(CultureInfo.InvariantCulture));
    }

    public bool CanShiftAudio => true;

    /// <summary>mpv's <c>audio-delay</c>, or Marquee's own output's offset while it plays the audio.</summary>
    public int AudioDelayMs
    {
        get => _audioDelay;
        set
        {
            _audioDelay = value;
            ApplyAudioDelay();
        }
    }

    /// <summary>
    /// Whether a change of audio output could change how the current track plays: it's surround
    /// Marquee can play as Spatial Sound speakers, or Marquee already plays it.
    /// </summary>
    public bool OutputMatters =>
        _spatial is not null ||
        _settings.SurroundInSpatialSound && SelectedAudio is int ordinal && AudioStream(ordinal) is { } stream && SpatialChoice.IsSurround(stream);

    public event Action? Opened;
    public event Action? Ended;
    public event Action<string>? Failed;
    public event Action<string>? Warning;
    public event Action? TracksChanged;

    public VideoHostWindow Host => _host;

    public void SetBounds(RectInt32 bounds)
    {
        _stageHeight = bounds.Height;
        _host.SetBounds(bounds);
    }

    public void ShowVideo(bool visible) => _host.Show(visible);

    /// <summary>Fills the window, cropping what doesn't fit, rather than leaving bars.</summary>
    public void SetFill(bool fill) => TrySet("panscan", fill ? "1" : "0");

    /// <summary>mpv's video window belongs to mpv's thread, so it hides the cursor itself.</summary>
    public void SetCursorHidden(bool hidden) => TrySet("cursor-autohide", hidden ? "always" : "no");

    /// <summary>
    /// mpv plays on without sound when it can't open its audio device, dropping the audio track
    /// ("aid" becomes "no"; Marquee never turns audio off itself).
    /// </summary>
    public bool PlaysWithoutSound =>
        AudioTracks.Count > 0 && (_mpv.GetProperty("aid") is null or "no" || string.IsNullOrEmpty(_mpv.GetProperty("current-ao")) || _spatialFailed);

    public (int Width, int Height) VideoSize =>
        int.TryParse(_mpv.GetProperty("dwidth"), out int width) && int.TryParse(_mpv.GetProperty("dheight"), out int height)
            ? (width, height)
            : (0, 0);

    /// <summary>
    /// Tries the audio device again, for when one has just appeared, or the default has changed:
    /// whether the track plays through Spatial Sound is decided again for the new output.
    /// </summary>
    public async Task RetryAudioAsync(int? ordinal)
    {
        if (OutputMatters)
        {
            await SwitchAudioAsync(SelectedAudio ?? ordinal ?? 0, force: true);
            if (_spatial is not null)
            {
                return;
            }
        }

        if (_mpv.GetProperty("aid") is null or "no")
        {
            await SelectAudioAsync(ordinal ?? 0);
            return;
        }

        try
        {
            _mpv.Command("ao-reload");
        }
        catch (InvalidOperationException ex)
        {
            Log.Info($"mpv: {ex.Message}");
        }
    }

    public async Task OpenAsync(PlaybackRequest request)
    {
        int generation = ++_openGeneration;
        _request = request;
        StopSpatial();
        _audioRoute = null;
        var spatial = request.WithoutSound ? null : await ChooseSpatialAsync(request, request.Audio, request.PlayTrueHdAsObjects);
        if (generation != _openGeneration)
        {
            return;
        }

        // Held paused from the start, so its audio can be decoded before the first frame shows.
        UseSpatialOutput(spatial is not null);
        if (spatial is not null)
        {
            _holding = true;
            ApplyPause();
        }

        _loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mpv.Load(request.Location, request.Start > TimeSpan.Zero ? request.Start : null);
        await _loaded.Task;
        if (spatial is not null && generation == _openGeneration)
        {
            await StartSpatialAsync(spatial, request.Start);
        }
    }

    private void OnStateChanged(LibMpv.EventId id)
    {
        switch (id)
        {
            case LibMpv.EventId.FileLoaded:
                ReadChapters();
                ReadTracks();
                ApplyInitialTracks();
                _loaded?.TrySetResult();
                Opened?.Invoke();
                break;
            case LibMpv.EventId.VideoReconfig or LibMpv.EventId.AudioReconfig:
                UpdateDescription();
                break;
            case LibMpv.EventId.PlaybackRestart:
                FollowRestart();
                break;
        }
    }

    /// <summary>
    /// mpv restarted somewhere Spatial Sound's audio doesn't cover (a seek Marquee didn't ask for,
    /// such as stepping back frame by frame): decode from there.
    /// </summary>
    private void FollowRestart()
    {
        if (_spatial is not { } spatial || _mpv.GetProperty("seeking") == "yes" || Seconds("time-pos") is not { } position || spatial.Covers(position))
        {
            return;
        }

        Log.Info($"Spatial Sound: mpv restarted at {position:hh\\:mm\\:ss\\.fff}, outside the decoded audio; decoding from there");
        SpatialSeek(position);
    }

    private void ReadTracks()
    {
        var audio = new List<(string, TrackOption)>();
        var subtitles = new List<(string, TrackOption)>();
        int count = int.TryParse(_mpv.GetProperty("track-list/count"), out int n) ? n : 0;
        for (int i = 0; i < count; i++)
        {
            string? type = _mpv.GetProperty($"track-list/{i}/type");
            string? id = _mpv.GetProperty($"track-list/{i}/id");
            if (id is null || type is not ("audio" or "sub"))
            {
                continue;
            }

            string? lang = _mpv.GetProperty($"track-list/{i}/lang");
            string? title = _mpv.GetProperty($"track-list/{i}/title");
            string? codec = _mpv.GetProperty($"track-list/{i}/codec");
            bool forced = _mpv.GetProperty($"track-list/{i}/forced") == "yes";
            string language = LanguageName(lang);
            if (type == "audio")
            {
                int ordinal = audio.Count;
                var stream = _request?.Streams.FirstOrDefault(s => s.Kind == StreamKind.Audio && s.Ordinal == ordinal);
                string channels = MediaLabels.Channels(int.TryParse(_mpv.GetProperty($"track-list/{i}/demux-channel-count"), out int ch) ? ch : null);
                string label = stream is not null
                    ? Pages.DetailParts.TrackLabel(stream)
                    : Format.Join(language, MediaLabels.Codec(codec, _mpv.GetProperty($"track-list/{i}/codec-profile")) + channels, Short(title));
                audio.Add((id, new TrackOption(ordinal, label, null, Language.Key(lang), false, stream?.IsAtmos == true)));
            }
            else
            {
                int ordinal = subtitles.Count;
                string label = Format.Join(language, forced ? "Forced" : null, Short(title));
                subtitles.Add((id, new TrackOption(ordinal, label, codec?.ToUpperInvariant(), Language.Key(lang), forced)));
            }
        }

        _audio = audio;
        _subtitles = subtitles;
        SelectedAudio = _audio.FindIndex(a => a.Id == _mpv.GetProperty("aid")) is int ai and >= 0 ? ai : null;
        SelectedSubtitle = _subtitles.FindIndex(s => s.Id == _mpv.GetProperty("sid")) is int si and >= 0 ? si : null;
        TracksChanged?.Invoke();
    }

    private void ReadChapters()
    {
        int count = int.TryParse(_mpv.GetProperty("chapter-list/count"), out int n) ? n : 0;
        var chapters = new List<Chapter>();
        for (int i = 0; i < count; i++)
        {
            long start = (long)((Seconds($"chapter-list/{i}/time") ?? TimeSpan.Zero).TotalMilliseconds);
            string? title = _mpv.GetProperty($"chapter-list/{i}/title");
            chapters.Add(new Chapter(start, 0, string.IsNullOrWhiteSpace(title) ? null : title, null));
        }

        for (int i = 0; i < chapters.Count - 1; i++)
        {
            chapters[i] = chapters[i] with { EndMs = chapters[i + 1].StartMs };
        }

        Chapters = chapters;
    }

    private void ApplyInitialTracks()
    {
        if (_request is null)
        {
            return;
        }

        if (_request.Audio is int audio && audio < _audio.Count)
        {
            TrySet("aid", _audio[audio].Id);
            SelectedAudio = audio;
        }

        foreach (var external in _request.ExternalSubtitles)
        {
            _mpv.Command("sub-add", external.Url, "auto", external.Label, external.Language ?? "");
        }

        if (_request.ExternalSubtitles.Count > 0)
        {
            ReadTracks();
        }

        SelectSubtitle(_request.Subtitle);
    }

    private void UpdateDescription()
    {
        string? hwdec = _mpv.GetProperty("hwdec-current");
        string? gamma = _mpv.GetProperty("video-params/gamma");
        string? dv = _mpv.GetProperty("current-tracks/video/dolby-vision-profile");
        string range = dv is { Length: > 0 } && dv != "0" ? "DV → HDR10" : gamma switch
        {
            "pq" => "HDR10",
            "hlg" => "HLG",
            _ => "",
        };
        _description = Format.Join("mpv", hwdec is null or "no" ? "software" : hwdec, range, _spatialLabel);
    }

    public void Play()
    {
        _userPaused = false;
        ApplyPause();
    }

    public void Pause()
    {
        _userPaused = true;
        ApplyPause();
    }

    /// <summary>mpv's pause: the user's, or Marquee's while it holds the start for Spatial Sound.</summary>
    private void ApplyPause() => TrySet("pause", _userPaused || _holding ? "yes" : "no");

    public void Seek(TimeSpan position)
    {
        _position = position;
        if (_spatial is not null)
        {
            SpatialSeek(position);
        }

        try
        {
            _mpv.Command("seek", position.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture), "absolute");
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void StepFrame(bool forward)
    {
        // mpv pauses after the step.
        _userPaused = true;
        try
        {
            _mpv.Command(forward ? "frame-step" : "frame-back-step");
        }
        catch (InvalidOperationException)
        {
        }
    }

    public Task SelectAudioAsync(int ordinal) => SwitchAudioAsync(ordinal, force: false);

    /// <summary>
    /// Picks an audio track, deciding again whether it plays through Spatial Sound; with
    /// <paramref name="force"/>, restarts Marquee's own playback of it even if nothing changed (a
    /// new output).
    /// </summary>
    private async Task SwitchAudioAsync(int ordinal, bool force)
    {
        if (ordinal >= _audio.Count || _request is not { } request)
        {
            return;
        }

        bool objects = _settings.TrueHdAtmosObjects && AudioStream(ordinal) is { Codec: "truehd", IsAtmos: true };
        var spatial = request.WithoutSound ? null : await ChooseSpatialAsync(request, ordinal, objects);
        if (!ReferenceEquals(request, _request))
        {
            return;
        }

        if (spatial is not null || _spatial is not null || force)
        {
            var position = Position;
            StopSpatial();
            if (spatial is not null)
            {
                _holding = true;
                ApplyPause();
            }

            UseSpatialOutput(spatial is not null);
            TrySet("aid", _audio[ordinal].Id);
            SelectedAudio = ordinal;
            if (spatial is not null)
            {
                await StartSpatialAsync(spatial, position);
            }
        }
        else
        {
            TrySet("aid", _audio[ordinal].Id);
            SelectedAudio = ordinal;
        }

        TracksChanged?.Invoke();
    }

    // ---- Spatial Sound ----

    private StreamInfo? AudioStream(int ordinal) =>
        _request?.Streams.FirstOrDefault(s => s.Kind == StreamKind.Audio && s.Ordinal == ordinal);

    /// <summary>
    /// Whether audio track <paramref name="ordinal"/> plays through Spatial Sound, read through
    /// Marquee's own demuxer. Surround is only checked when the output looks like it would mix the
    /// track down, which saves opening the file in the usual case. DTS:X is always decoded to
    /// check, since its 7.1.4 says 7.1 until it's decoded.
    /// </summary>
    private async Task<SpatialChoice?> ChooseSpatialAsync(PlaybackRequest request, int? ordinal, bool objects)
    {
        if (ordinal is not int wanted)
        {
            return null;
        }

        var stream = request.Streams.FirstOrDefault(s => s.Kind == StreamKind.Audio && s.Ordinal == wanted);
        if (!objects && stream is not { IsDtsX: true })
        {
            if (!_settings.SurroundInSpatialSound || stream is not null && !SpatialChoice.IsSurround(stream))
            {
                return null;
            }

            int channels = stream?.Channels is > 2 and int known ? known : 8;
            var output = await Task.Run(() => SpatialBeds.OutputNeedsBeds(SpatialChoice.DeviceName(_settings), channels));
            if (!output.Use)
            {
                _audioRoute = $"Audio: through mpv ({output.Reason})";
                return null;
            }
        }

        if (!Demuxer.IsMatroska(request.Location) && !FfmpegLibraries.CanDemux)
        {
            return null;
        }

        try
        {
            return await Task.Run(() =>
            {
                using var demuxer = Demuxer.Open(request.Location);
                var tracks = demuxer.Tracks.Where(t => t.Kind == TrackKind.Audio).ToList();
                if (wanted >= tracks.Count)
                {
                    return null;
                }

                var (choice, reason) = SpatialChoice.For(demuxer, tracks[wanted], objects, _settings, windowsDts: false, windowsDolby: false);
                _audioRoute = reason is null ? null : $"Audio: through mpv ({reason})";
                return choice;
            });
        }
        catch (Exception ex)
        {
            Log.Error("Spatial Sound: couldn't read the audio track, so mpv plays it", ex);
            return null;
        }
    }

    /// <summary>mpv's audio goes to its null output while Marquee plays the track, else to the usual one.</summary>
    private void UseSpatialOutput(bool spatial)
    {
        string ao = spatial ? "null" : _defaultAo;
        if (_mpv.GetProperty("ao") != ao)
        {
            TrySet("ao", ao);
            if (!string.IsNullOrEmpty(_mpv.GetProperty("current-ao")))
            {
                TryCommand("ao-reload");
            }
        }

        ApplyAudioDelay();
    }

    private void ApplyAudioDelay()
    {
        if (_spatial is not null)
        {
            _spatial.Output.OffsetMs = _audioDelay;
        }

        bool spatial = _spatial is not null || _mpv.GetProperty("ao") == "null";
        TrySet("audio-delay", (spatial ? 0 : _audioDelay / 1000.0).ToString(CultureInfo.InvariantCulture));
    }

    private async Task StartSpatialAsync(SpatialChoice choice, TimeSpan start)
    {
        string location = _request!.Location;
        int generation = _spatialGeneration;
        var clock = new MpvClock(_mpv);
        clock.Trace += message => Log.Info($"mpv clock: {message}");
        SpatialPlayback spatial;
        try
        {
            spatial = await Task.Run(() => new SpatialPlayback(location, choice.Track.Number, choice.Decoder(), clock.Now, SpatialChoice.DeviceName(_settings)));
        }
        catch (Exception ex)
        {
            clock.Dispose();
            Log.Error("Spatial Sound: couldn't start, so mpv plays the audio", ex);
            UseSpatialOutput(false);
            ReleaseHold();
            return;
        }

        // Disposed, or another file or track took over while this one opened.
        if (_disposed || generation != _spatialGeneration)
        {
            spatial.Dispose();
            clock.Dispose();
            return;
        }

        _clock = clock;
        _spatial = spatial;
        _spatialLabel = choice.Label;
        _spatialFailed = false;
        spatial.Output.OffsetMs = _audioDelay;
        spatial.Output.Muted = Muted;
        spatial.Output.Volume = (float)Math.Clamp(Volume / 100, 0, 1);
        spatial.Failed += message => Post("Spatial Sound failed", () =>
        {
            Log.Error($"Spatial Sound: {message}");
            if (spatial == _spatial)
            {
                _spatialFailed = true;
            }
        });
        spatial.Trace += message => Log.Info($"Spatial Sound: {message}");
        Log.Info($"Spatial Sound: audio #{choice.Track.Number} ({choice.Track.CodecId}) as {choice.Label}, beside mpv's video");
        ApplyAudioDelay();

        // mpv may have been sent elsewhere while the track opened.
        SpatialSeek(Seconds("time-pos") ?? start);
        UpdateDescription();
    }

    /// <summary>The video (re)starts at <paramref name="start"/>: decode the audio from there, holding mpv until it's ready.</summary>
    private void SpatialSeek(TimeSpan start)
    {
        if (_spatial is not { } spatial)
        {
            return;
        }

        int generation = ++_holdGeneration;
        _holding = true;
        ApplyPause();
        _clock?.Stop();
        spatial.OnSeeked(start);
        _ = ReleaseHoldAsync(generation, spatial.WaitUntilReadyAsync(start));
    }

    private async Task ReleaseHoldAsync(int generation, Task ready)
    {
        long held = System.Diagnostics.Stopwatch.GetTimestamp();
        bool timedOut = await Task.WhenAny(ready, Task.Delay(HoldLimit)) != ready;
        if (generation != _holdGeneration || _disposed)
        {
            return;
        }

        Log.Info(timedOut
            ? $"Spatial Sound: audio not ready after {HoldLimit.TotalSeconds} s; mpv plays on"
            : $"Spatial Sound: mpv held {System.Diagnostics.Stopwatch.GetElapsedTime(held).TotalMilliseconds:0} ms for the audio");
        ReleaseHold();
    }

    private void ReleaseHold()
    {
        _holdGeneration++;
        if (_holding)
        {
            _holding = false;
            ApplyPause();
        }
    }

    private void StopSpatial()
    {
        _spatialGeneration++;
        ReleaseHold();
        if (_spatial is { } spatial)
        {
            Log.Info($"Spatial Sound stopped: {spatial.Summary}");
            _spatial = null;
            spatial.Dispose();
        }

        _clock?.Dispose();
        _clock = null;
        _spatialLabel = null;
        _spatialFailed = false;
    }

    public void SelectSubtitle(int? ordinal)
    {
        if (ordinal is int o && o >= 0 && o < _subtitles.Count)
        {
            TrySet("sid", _subtitles[o].Id);
            SelectedSubtitle = o;
        }
        else
        {
            TrySet("sid", "no");
            SelectedSubtitle = null;
        }

        TracksChanged?.Invoke();
    }

    public void AddSubtitleFile(string path)
    {
        try
        {
            _mpv.Command("sub-add", path, "select");
            ReadTracks();
        }
        catch (InvalidOperationException ex)
        {
            Warning?.Invoke($"Couldn't load {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    public void SetSubtitleDelay(double seconds) => TrySet("sub-delay", seconds.ToString(CultureInfo.InvariantCulture));

    public void SetSubtitleBottomReserve(int pixels) => _subtitleReserve = pixels;

    /// <summary>
    /// Eases mpv's <c>sub-pos</c> towards the reserve, a step per tick. mpv's bottom subtitles
    /// already sit <c>sub-margin-y</c> (22 of 720 lines) above the bottom, so they lift by the rest.
    /// </summary>
    private void EaseSubtitlePosition()
    {
        if (_stageHeight <= 0)
        {
            return;
        }

        double goal = Math.Max(0, _subtitleReserve - _stageHeight * 22.0 / 720);
        double lift = Math.Abs(goal - _subtitleLift) < 1 ? goal : _subtitleLift + (goal - _subtitleLift) * 0.5;
        if (lift != _subtitleLift)
        {
            _subtitleLift = lift;
            TrySet("sub-pos", (100 - 100 * lift / _stageHeight).ToString("0.##", CultureInfo.InvariantCulture));
        }
    }

    public IEnumerable<string> Statistics()
    {
        var lines = _mpv.Describe().ToList();
        if (_spatial is { } spatial)
        {
            lines.Add($"Spatial Sound {spatial.Summary}");
        }
        else if (_audioRoute is { } route)
        {
            lines.Add(route);
        }

        return lines;
    }

    public void Tick()
    {
        _position = Seconds("time-pos") ?? _position;
        _duration = Seconds("duration") ?? _duration;
        _buffered = Seconds("demuxer-cache-time") ?? _buffered;
        _paused = _mpv.GetProperty("pause") == "yes";
        _buffering = _mpv.GetProperty("paused-for-cache") == "yes" || _mpv.GetProperty("seeking") == "yes";
        EaseSubtitlePosition();

        // A safety net for any jump Marquee missed: the audio is decoded from wherever the video is.
        if (_spatial is { } spatial && !_holding && !_buffering && ++_coverTicks % 20 == 0 && !spatial.Covers(_position))
        {
            Log.Info($"Spatial Sound: mpv is at {_position:hh\\:mm\\:ss\\.fff}, outside the decoded audio; decoding from there");
            SpatialSeek(_position);
        }
    }

    private TimeSpan? Seconds(string property) =>
        double.TryParse(_mpv.GetProperty(property), NumberStyles.Float, CultureInfo.InvariantCulture, out double s)
            ? TimeSpan.FromSeconds(s)
            : null;

    private bool TrySet(string property, string value)
    {
        try
        {
            _mpv.SetProperty(property, value);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            Log.Info($"mpv: {ex.Message}");
            return false;
        }
    }

    private void TryCommand(params string[] args)
    {
        try
        {
            _mpv.Command(args);
        }
        catch (InvalidOperationException ex)
        {
            Log.Info($"mpv: {ex.Message}");
        }
    }

    /// <summary>
    /// Runs an mpv event on the UI thread, unless the player has closed by then. At the end of a
    /// file mpv reconfigures its video for the idle screen right after "ended", so that event is
    /// still queued when "ended" closes the player and destroys mpv.
    /// </summary>
    private void Post(string context, Action action) =>
        _dispatcher.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                Log.Guard(context, action);
            }
        });

    private static string? Short(string? title) => title is { Length: > 0 and < 40 } t && !t.Contains('.') ? t : null;

    private static string LanguageName(string? tag)
    {
        if (string.IsNullOrEmpty(tag) || tag == "und")
        {
            return "Unknown";
        }

        try
        {
            string name = CultureInfo.GetCultureInfo(Language.Key(tag) ?? tag).NativeName;
            return char.ToUpper(name[0]) + name[1..];
        }
        catch (CultureNotFoundException)
        {
            return tag;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        StopSpatial();
        _mpv.Dispose();
        _host.Dispose();
    }
}
