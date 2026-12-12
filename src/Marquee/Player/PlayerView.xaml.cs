using System.Runtime.InteropServices;
using Marquee.Data;
using Marquee.Library;
using Marquee.Plex;
using Marquee.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Devices.Enumeration;
using Windows.Graphics;
using Windows.Media.Devices;
using Windows.Storage.Pickers;
using WinRT.Interop;
using VirtualKey = Windows.System.VirtualKey;

namespace Marquee.Player;

/// <summary>
/// The full-window player. Runs one engine at a time (mpv or Media Foundation), keeps the
/// controls' view model current, reports progress to Plex and the library, and handles skip
/// markers, the next-episode countdown, full screen and picture-in-picture.
/// </summary>
public sealed partial class PlayerView : UserControl, IPlayerActions
{
    /// <summary>
    /// The one player, kept for the app's lifetime and only hidden when closed: letting it be
    /// collected releases its DispatcherQueueTimers on the finalizer thread, which crashes
    /// CoreMessagingXP with a stowed exception.
    /// </summary>
    private static PlayerView? s_instance;

    private bool _open;

    /// <summary>Set by <c>--mute</c> for unattended tests.</summary>
    public static bool StartMuted { get; set; }

    /// <summary>Set by <c>--speed X</c> for unattended tests.</summary>
    public static double StartSpeed { get; set; } = 1;

    /// <summary>False for test runs (<c>--start</c>), which leave watch progress in the library and on Plex alone.</summary>
    public static bool ReportsProgress { get; set; } = true;

    private readonly PlayerViewModel _vm = new();
    private readonly SeekPreviews _previews;
    private readonly PlayerControls _inline;
    private readonly DispatcherQueueTimer _tick;
    private readonly DispatcherQueueTimer _seekTimer;
    private readonly DispatcherQueueTimer _messageTimer;
    private readonly DispatcherQueueTimer _peekTimer;
    private readonly IntPtr _hwnd;
    private readonly AppSettings _settings = App.Services.Settings.Current;

    private IPlayerEngine? _engine;
    private MpvEngine? _mpv;
    private MediaFoundationEngine? _mf;
    private SubtitleOverlay? _subtitleOverlay;
    private readonly DisplayMatcher _display = new();
    private readonly MiniPlayer _miniPlayer;
    private OverlayWindow? _overlay;
    private PlayerControls? _overlayControls;
    private PlaybackRequest? _request;
    private MediaItem? _next;
    private Marker? _marker;

    /// <summary>The position at the last tick, to tell playing into a marker from seeking into it.</summary>
    private double? _previousMs;

    /// <summary>Where the engine opened. Until it reports a position near there, mpv can still report the previous file's.</summary>
    private double? _openedAtMs;
    private long _settleBy;
    private long _lastSeek;
    private bool _startingNext;
    private bool _upNextCancelled;
    private long _upNextStarted;
    private long _lastActivity = Environment.TickCount64;
    private long _lastReport;
    private string? _lastState;
    private bool _markedWatched;
    private bool _cursorHidden;
    private bool _opening;

    /// <summary>Counts opens, so one an engine change has overtaken (a fallback, F2) leaves the player alone when it finishes.</summary>
    private int _openGeneration;
    private double? _pendingSeek;
    private int _ticks;

    private PlayerView()
    {
        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(App.Window);
        _miniPlayer = new MiniPlayer(_hwnd, App.Window.AppWindow);
        _miniPlayer.DoubleClicked += () => DispatcherQueue.TryEnqueue(() => Log.Guard("Leave mini player", () =>
        {
            if (_vm.IsCompact)
            {
                ToggleCompact();
            }
        }));
        _previews = new SeekPreviews(DispatcherQueue);
        _inline = new PlayerControls(_vm, this, _previews);
        InlineHost.Child = _inline;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.ControlsVisible))
            {
                UpdateSubtitleReserve();
            }
            else if (e.PropertyName == nameof(PlayerViewModel.IsCompact))
            {
                ApplyVideoFill();
            }
        };
        _vm.Volume = _settings.Volume;
        _vm.IsMuted = StartMuted;
        _vm.Speed = StartSpeed;
        _vm.AudioDelayMs = _settings.AtmosLipSyncMs;

        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(50);
        _tick.Tick += (_, _) => Log.Guard("Player tick", OnTick);

        _seekTimer = DispatcherQueue.CreateTimer();
        _seekTimer.Interval = TimeSpan.FromMilliseconds(150);
        _seekTimer.IsRepeating = false;
        _seekTimer.Tick += (_, _) => Log.Guard("Seek", ApplyPendingSeek);

        _messageTimer = DispatcherQueue.CreateTimer();
        _messageTimer.Interval = TimeSpan.FromSeconds(6);
        _messageTimer.IsRepeating = false;
        _messageTimer.Tick += (_, _) => _vm.Message = null;

        _peekTimer = DispatcherQueue.CreateTimer();
        _peekTimer.Interval = TimeSpan.FromSeconds(5);
        _peekTimer.IsRepeating = false;
        _peekTimer.Tick += (_, _) => _vm.PromptPeeking = false;
    }

    // ---- entry point ----

    /// <summary>The start in flight. Done once it has opened its file, failed, or lost its player to <see cref="Close"/>.</summary>
    private static TaskCompletionSource? s_start;

    /// <summary>
    /// Completes when no start is in flight. An engine opens one file at a time, so a file opened
    /// from Explorer while another is still opening waits for this rather than overlap it.
    /// </summary>
    public static Task Idle => s_start?.Task ?? Task.CompletedTask;

    /// <param name="opened">See <see cref="PlaybackPlanner.PlanAsync"/>.</param>
    public static async Task PlayAsync(MediaItem item, bool resume, EngineMode? engine, (MediaVersion Version, string Path)? opened = null)
    {
        // Run continuations asynchronously: a waiter starts the next file, which mustn't happen inside Close.
        var start = s_start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            PlaybackPlan plan;
            try
            {
                plan = await PlaybackPlanner.PlanAsync(item, resume, engine, opened: opened);
            }
            catch (Exception ex)
            {
                Log.Error($"Can't play {item.Id}", ex);
                ShowError(ex.Message);
                return;
            }

            s_instance ??= new PlayerView();

            // A file opened from Explorer can arrive while something else plays.
            if (s_instance is { _open: true, _engine: { } playing })
            {
                s_instance.ReportProgress(playing.Position, playing.Duration, force: true, "stopped");
            }

            await s_instance.StartAsync(plan);
        }
        finally
        {
            start.TrySetResult();
        }
    }

    /// <summary>An error from outside the player: in the player while it's open (a toast can't show over mpv's video), else as a toast.</summary>
    public static void ShowError(string message)
    {
        if (s_instance is { _open: true } player)
        {
            player.ShowMessage(message);
        }
        else
        {
            App.Window.ShowToast(message, InfoBarSeverity.Error);
        }
    }

    private async Task StartAsync(PlaybackPlan plan)
    {
        var item = plan.Request.Item;
        Log.Info($"Play {item.Id} '{item.Title}' via {plan.Engine} from {plan.Request.Start}, audio {plan.Request.Audio?.ToString() ?? "default"}, subtitle {plan.Request.Subtitle?.ToString() ?? "off"}: {plan.Request.Location.Split('?')[0]}");
        _request = plan.Request;
        _markedWatched = false;
        _upNextCancelled = false;
        _vm.UpNext = null;
        _marker = null;
        _vm.SkipLabel = null;
        EndPeek();
        _vm.Message = null;
        _next = item.Kind == ItemKind.Episode ? App.Services.Db.GetNextEpisode(item) : null;

        _vm.Title = item.Kind == ItemKind.Episode ? item.ShowTitle ?? item.Title : item.Title;
        _vm.Subtitle = item.Kind == ItemKind.Episode
            ? Format.Join(Format.EpisodeCode(item), item.Title)
            : Format.Join(item.Year?.ToString(), Format.Duration(item.DurationMs));
        _vm.Badges = Format.QualityBadges(item, new ItemDetails { Versions = [new VersionDetails(plan.Request.Version.Location, plan.Request.Streams)] })
            .Where(b => b is not ("HEVC" or "H.264")).Take(4).ToList();
        _vm.Chapters = plan.Request.Chapters;
        _vm.Duration = Math.Max(1, (item.DurationMs ?? 0) / 1000.0);
        _vm.Position = plan.Request.Start.TotalSeconds;
        _vm.Buffered = 0;
        _pendingSeek = null;
        _inline.Reset();
        _overlayControls?.Reset();
        PlayerTitleBar.Title = _vm.Title;
        PlayerTitleBar.Subtitle = _vm.Subtitle;

        if (!_open)
        {
            _open = true;
            Log.Info("Player opened");
            App.Window.ShowPlayerLayer(this);
            App.Window.SetTitleBar(PlayerTitleBar);
            App.Window.AppWindow.Changed += OnAppWindowChanged;
            App.Window.Activated += OnWindowActivated;
            MediaDevice.DefaultAudioRenderDeviceChanged += OnDefaultAudioChanged;
            _vm.IsFullScreen = false;
            _vm.IsCompact = false;
            _vm.ShowStatistics = false;
            PlayerTitleBar.Visibility = Visibility.Visible;
            PlayerTitleBar.IsBackButtonVisible = true;
            _tick.Start();
        }

        Root.Focus(FocusState.Programmatic);
        var request = plan.Request;
        _mpvNoSound = false;
        if (plan.Engine == EngineMode.MediaFoundation && await AudioOutputNameAsync() is null)
        {
            request = request with { WithoutSound = true };
            ShowMessage("No audio output, so this plays without sound.");
        }

        await MatchDisplayAsync(request);
        await OpenEngineAsync(plan.Engine, request);
        if (plan.Note is { } note)
        {
            ShowMessage(note);
        }
    }

    /// <summary>Switches HDR and the refresh rate to suit the video (per Settings) before it starts.</summary>
    private async Task MatchDisplayAsync(PlaybackRequest request)
    {
        if (_settings.MatchDynamicRange == DynamicRangeMatching.Off && !_settings.MatchFrameRate)
        {
            return;
        }

        _engine?.Pause();
        _vm.IsBuffering = true;
        var (hdr, frameRate) = await DisplayMatcher.DescribeVideoAsync(request, _settings.MatchFrameRate);
        await _display.ApplyAsync(_hwnd, hdr, frameRate, _settings);
    }

    /// <summary>Closes the player, if it's open, and waits for the display to be put back: the app is exiting.</summary>
    public static void CloseForExit()
    {
        if (s_instance is { } player)
        {
            player.Close();
            player._display.WaitForIdle();
        }
    }

    private async Task OpenEngineAsync(EngineMode kind, PlaybackRequest request)
    {
        int generation = ++_openGeneration;
        _opening = true;
        _openedAtMs = request.Start.TotalMilliseconds;
        _previousMs = null;
        _engine?.Pause();
        _vm.IsBuffering = true;
        ShowControls();

        if (kind == EngineMode.Mpv)
        {
            if (_mpv is null)
            {
                _mpv = new MpvEngine(_hwnd, _settings);
                Hook(_mpv);
                ApplyVideoFill();
            }

            _mf?.Pause();
            _mf?.SelectSubtitle(null);
            MfElement.Visibility = Visibility.Collapsed;
            SubtitleLayer.Visibility = Visibility.Collapsed;
            InlineHost.Visibility = Visibility.Collapsed;
            _engine = _mpv;
            PositionVideo();
            _mpv.ShowVideo(true);
            EnsureOverlay().ShowWithoutActivating();
        }
        else
        {
            if (_mf is null)
            {
                _mf = new MediaFoundationEngine(_settings);
                Hook(_mf);
                MfElement.SetMediaPlayer(_mf.Player);
                var subtitles = _subtitleOverlay ??= new SubtitleOverlay(SubtitleLayer);
                _mf.SubtitlesRendered += subtitles.Show;
            }

            if (_mpv is not null)
            {
                _mpv.Pause();
                _mpv.ShowVideo(false);
            }

            _overlay?.Hide();
            MfElement.Visibility = Visibility.Visible;
            SubtitleLayer.Visibility = Visibility.Visible;
            InlineHost.Visibility = Visibility.Visible;
            _engine = _mf;
            PositionVideo();
        }

        var engine = _engine;
        engine.Volume = _vm.Volume;
        engine.Muted = _vm.IsMuted;
        engine.AudioDelayMs = _vm.AudioDelayMs;
        _vm.CanShowSubtitles = engine.CanShowSubtitles;
        _request = request;
        bool fallBack = false;
        try
        {
            await engine.OpenAsync(request);
            if (generation != _openGeneration)
            {
                return;
            }

            if (engine.Speed != _vm.Speed)
            {
                engine.Speed = _vm.Speed;
            }

            engine.Play();
            _previews.Load(request.Location);
            _vm.EngineText = engine.Description;
            UpdateTracks();
        }
        catch (Exception ex)
        {
            Log.Error($"{kind} open failed", ex);
            if (generation != _openGeneration)
            {
                return;
            }

            fallBack = kind == EngineMode.MediaFoundation && _settings.FallBackToMpv;
            if (!fallBack)
            {
                _vm.IsBuffering = false;
                ShowMessage(ex.Message);
            }
        }
        finally
        {
            if (generation == _openGeneration)
            {
                _opening = false;
                _settleBy = Environment.TickCount64 + 5000;
            }
        }

        if (fallBack)
        {
            await FallBackToMpvAsync(request);
        }
    }

    /// <summary>
    /// Media Foundation couldn't open or play the file, so mpv carries on from the same point, with the
    /// same tracks (Settings → Fall back to mpv). If mpv can't play it either, its error shows.
    /// </summary>
    private async Task FallBackToMpvAsync(PlaybackRequest request)
    {
        try
        {
            Log.Info($"Falling back to mpv at {request.Start}, audio {request.Audio?.ToString() ?? "default"}, subtitle {request.Subtitle?.ToString() ?? "off"}");
            _mf?.Unload();
            bool dolbyVision = _settings.DolbyVision && request.Streams.Any(s => s.Kind == StreamKind.Video && s.DoviProfile is 5 or 7 or 8);
            ShowMessage(dolbyVision
                ? "Media Foundation couldn't play this file, so it plays through mpv, with Dolby Vision shown as HDR10."
                : "Media Foundation couldn't play this file, so it plays through mpv.");
            await OpenEngineAsync(EngineMode.Mpv, request);
        }
        catch (Exception ex)
        {
            Log.Error("Falling back to mpv", ex);
            ShowMessage(ex.Message);
        }
    }

    /// <summary>
    /// Where the engine had got to, for another engine to carry on from: the position at the last
    /// tick once it had settled, else where it opened. A failed Media Foundation reports 0.
    /// </summary>
    private TimeSpan PlayedTo(PlaybackRequest request) =>
        !_opening && _previousMs is { } ms ? TimeSpan.FromMilliseconds(Math.Max(0, ms)) : request.Start;

    private void Hook(IPlayerEngine engine)
    {
        engine.Opened += () =>
        {
            if (engine == _engine)
            {
                _vm.EngineText = engine.Description;
                UpdateTracks();
            }
        };
        engine.TracksChanged += () =>
        {
            if (engine == _engine)
            {
                UpdateTracks();
            }
        };
        engine.Ended += () =>
        {
            if (engine == _engine && !_opening)
            {
                OnEnded();
            }
        };
        engine.Failed += message =>
        {
            if (engine != _engine)
            {
                return;
            }

            Log.Error(message);
            if (engine == _mf && _settings.FallBackToMpv && _request is { } request)
            {
                // Until the open has finished, the engine's track choices are still the last file's.
                _ = FallBackToMpvAsync(_opening ? request : request with
                {
                    Start = PlayedTo(request),
                    Audio = engine.SelectedAudio ?? request.Audio,
                    Subtitle = engine.SelectedSubtitle,
                });
            }
            else
            {
                ShowMessage(message);
            }
        };
        engine.Warning += message =>
        {
            if (engine == _engine)
            {
                Log.Error(message);
                ShowMessage(message);
            }
        };
    }

    private void UpdateTracks()
    {
        if (_engine is not { } engine)
        {
            return;
        }

        bool plexHasNames = _request?.Chapters.Any(c => c.Title is not null) == true;
        if (engine.Chapters.Count > 0 && !plexHasNames)
        {
            _vm.Chapters = engine.Chapters.Select((c, i) => c with { Thumb = _request?.Chapters.ElementAtOrDefault(i)?.Thumb }).ToList();
        }

        _vm.AudioTracks = engine.AudioTracks;
        _vm.SubtitleTracks = engine.SubtitleTracks;
        _vm.SelectedAudio = engine.SelectedAudio;
        _vm.SelectedSubtitle = engine.SelectedSubtitle;
        _vm.EngineText = engine.Description;
    }

    // ---- the 50 ms tick ----

    private void OnTick()
    {
        if (_engine is not { } engine)
        {
            return;
        }

        engine.Tick();
        ReturnActivation();
        if (++_ticks % 5 != 0)
        {
            return;
        }

        UpdateSubtitleReserve();
        var position = _pendingSeek is { } pending ? TimeSpan.FromSeconds(pending) : engine.Position;
        var duration = engine.Duration > TimeSpan.Zero ? engine.Duration : TimeSpan.FromMilliseconds(_request?.Item.DurationMs ?? 0);
        _vm.Duration = Math.Max(1, duration.TotalSeconds);
        _vm.Position = position.TotalSeconds;
        _vm.Buffered = engine.Buffered.TotalSeconds;
        _vm.PositionText = Format.Clock(position);
        _vm.DurationText = Format.Clock(duration);
        _vm.IsPlaying = engine.IsPlaying;
        _vm.IsBuffering = _opening || engine.IsBuffering;
        int chapter = _vm.Chapters.Count(c => c.StartMs <= position.TotalMilliseconds) - 1;
        _vm.ChapterTitle = chapter < 0 ? "" : _vm.Chapters[chapter].Title ?? $"Chapter {chapter + 1}";

        if (Settled(position))
        {
            UpdateMarkers(position, duration);
            UpdateUpNext(position, duration);
            _previousMs = position.TotalMilliseconds;
        }

        ReportProgress(position, duration, force: false);
        DetectPointerMovement();
        AutoHide();
        WatchAudio(engine);
        if (_vm.IsCompact)
        {
            _miniPlayer.FitTo(VideoAspect());
        }

        if (_vm.ShowStatistics && _ticks % 20 == 0)
        {
            _vm.Statistics = string.Join("\n", engine.Statistics().Append(_display.Status).OfType<string>());
        }
    }

    /// <summary>
    /// Whether the position can be trusted for markers and up next: not while opening, nor until the
    /// engine reports a position near where it opened (or 5 s have passed).
    /// </summary>
    private bool Settled(TimeSpan position)
    {
        if (_opening)
        {
            return false;
        }

        if (_openedAtMs is { } start)
        {
            bool atStart = Math.Abs(position.TotalMilliseconds - start) <= 10_000;
            if (!atStart && Environment.TickCount64 < _settleBy)
            {
                return false;
            }

            _openedAtMs = null;
            _previousMs = atStart ? start - 1 : null;
        }

        return true;
    }

    /// <summary>
    /// Playback ran into <paramref name="startMs"/> since the last tick. A seek, a drag or a skip back
    /// into a marker doesn't count, so skipping automatically never fights the user.
    /// </summary>
    private bool PlayedInto(double startMs, double ms) =>
        _previousMs is { } previous && previous < startMs && ms - previous is >= 0 and < 2000
        && _pendingSeek is null && Environment.TickCount64 - _lastSeek > 1500;

    private void UpdateMarkers(TimeSpan position, TimeSpan duration)
    {
        var markers = _request?.Markers ?? [];
        double ms = position.TotalMilliseconds;
        var current = markers.FirstOrDefault(m => ms >= m.StartMs && ms < m.EndMs - 2000 && m.EndMs < duration.TotalMilliseconds - 10_000);
        if (current != _marker)
        {
            _marker = current;
            bool skip = current?.Type switch
            {
                "intro" => _settings.SkipIntros,
                "credits" => _settings.SkipCredits,
                _ => false,
            };
            if (current is not null && skip && PlayedInto(current.StartMs, ms))
            {
                AutoSkip(current);
                current = null;
            }
            else if (current is not null && _settings.PopUpPrompts)
            {
                PeekPrompts();
            }
        }

        _vm.SkipLabel = current?.Type switch
        {
            "intro" => "Skip intro",
            "credits" => "Skip credits",
            "commercial" => "Skip",
            _ => null,
        };
    }

    private void AutoSkip(Marker marker)
    {
        Log.Info($"Skipping the {marker.Type} automatically: {Format.Clock(TimeSpan.FromMilliseconds(marker.StartMs))} to {Format.Clock(TimeSpan.FromMilliseconds(marker.EndMs))}");
        _engine?.Seek(TimeSpan.FromMilliseconds(marker.EndMs));
        ShowMessage(marker.Type == "intro" ? "Skipped the intro" : "Skipped the credits");
    }

    /// <summary>Plex's last credits marker that runs to the end.</summary>
    private Marker? FinalCredits(TimeSpan duration) =>
        _request?.Markers.Where(m => m.Type == "credits" && m.EndMs >= duration.TotalMilliseconds - 10_000).MaxBy(m => m.StartMs);

    /// <summary>The final credits: <see cref="FinalCredits"/>, else the last 30 s.</summary>
    private double CreditsStartMs(TimeSpan duration) => FinalCredits(duration)?.StartMs ?? duration.TotalMilliseconds - 30_000;

    private void UpdateUpNext(TimeSpan position, TimeSpan duration)
    {
        if (_next is null || _upNextCancelled || _startingNext || _settings.AutoPlayNextSeconds <= 0 || duration <= TimeSpan.FromMinutes(1))
        {
            return;
        }

        if (position.TotalMilliseconds < CreditsStartMs(duration))
        {
            _vm.UpNext = null;
            return;
        }

        if (_vm.UpNext is null)
        {
            if (_settings.SkipCredits && FinalCredits(duration) is { } credits && PlayedInto(credits.StartMs, position.TotalMilliseconds))
            {
                Log.Info("Skipping the final credits automatically: on to the next episode");
                PlayUpNext();
                return;
            }

            _vm.UpNext = _next;
            _upNextStarted = Environment.TickCount64;
            if (_settings.PopUpPrompts)
            {
                PeekPrompts();
            }
            else
            {
                ShowControls();
            }
        }

        int left = _settings.AutoPlayNextSeconds - (int)((Environment.TickCount64 - _upNextStarted) / 1000);
        _vm.UpNextSeconds = Math.Max(0, left);
        if (left <= 0 && _engine?.IsPlaying == true)
        {
            PlayUpNext();
        }
    }

    // ---- progress ----

    private void ReportProgress(TimeSpan position, TimeSpan duration, bool force, string? state = null)
    {
        if (!ReportsProgress || _request?.Item is not { } item || duration <= TimeSpan.Zero || _opening)
        {
            return;
        }

        state ??= _engine?.IsPlaying == true ? "playing" : "paused";
        long now = Environment.TickCount64;
        bool due = force || state != _lastState || now - _lastReport > 10_000;
        if (!due)
        {
            return;
        }

        _lastReport = now;
        _lastState = state;
        long positionMs = (long)position.TotalMilliseconds;
        long durationMs = (long)duration.TotalMilliseconds;
        bool watched = position.TotalMilliseconds >= Math.Min(duration.TotalMilliseconds * 0.9, CreditsStartMs(duration));

        if (watched && !_markedWatched)
        {
            _markedWatched = true;
            App.Services.Db.UpdateProgress(item.Id, 0, watched: true);
            _ = ScrobbleAsync(item);
        }
        else if (!_markedWatched && position > TimeSpan.FromSeconds(30))
        {
            App.Services.Db.UpdateProgress(item.Id, positionMs, watched: false);
        }

        if (item.IsPlex && App.Services.Plex.Server(PlexMapper.ServerId(item.Id)) is { Server.Online: true } server)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await server.ReportTimelineAsync(PlexMapper.RatingKey(item.Id)!, state, positionMs, durationMs, CancellationToken.None);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    Log.Info($"Timeline report failed: {ex.Message}");
                }
            });
        }
    }

    private static async Task ScrobbleAsync(MediaItem item)
    {
        if (item.IsPlex && App.Services.Plex.Server(PlexMapper.ServerId(item.Id)) is { Server.Online: true } server)
        {
            try
            {
                await server.ScrobbleAsync(PlexMapper.RatingKey(item.Id)!, true, CancellationToken.None);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Log.Info($"Scrobble failed: {ex.Message}");
            }
        }
    }

    private void OnEnded()
    {
        Log.Info($"Ended at {_engine?.Position} of {_engine?.Duration} ({_engine?.Kind})");
        if (_engine is { } engine)
        {
            ReportProgress(engine.Duration, engine.Duration, force: true, "stopped");
        }

        if (_next is not null && _settings.AtEpisodeEnd == EpisodeEndAction.PlayNext)
        {
            PlayUpNext();
            return;
        }

        var item = _request?.Item;
        Close();
        if (item is { Kind: ItemKind.Episode })
        {
            App.Window.ReturnToShow(item);
        }
    }

    // ---- audio output ----

    private long _stuckSince;
    private TimeSpan _stuckAt;
    private bool _mpvNoSound;
    private long _mpvSoundChangeSince;

    /// <summary>
    /// Media Foundation's clock follows its audio renderer. An output that takes the samples but never
    /// plays them (an S/PDIF port with nothing on it, which Windows makes the default when a headset
    /// switches off) freezes the picture while the engine still says it's playing. Spot that and play
    /// on without sound. mpv plays on by itself when it loses its device; this only tells the user.
    /// </summary>
    private void WatchAudio(IPlayerEngine engine)
    {
        long now = Environment.TickCount64;
        bool settled = engine.IsPlaying && !engine.IsBuffering && !_opening && _pendingSeek is null;
        if (engine == _mpv && settled)
        {
            bool noSound = engine.PlaysWithoutSound;
            if (noSound == _mpvNoSound)
            {
                _mpvSoundChangeSince = 0;
            }
            else if (_mpvSoundChangeSince == 0)
            {
                _mpvSoundChangeSince = now;
            }
            else if (now - _mpvSoundChangeSince > 1500)
            {
                _mpvNoSound = noSound;
                _mpvSoundChangeSince = 0;
                ShowMessage(noSound ? "No audio output, so this plays without sound." : "Sound is back.");
            }
        }

        if (engine != _mf || engine.PlaysWithoutSound || !settled || engine.Position != _stuckAt)
        {
            _stuckAt = engine.Position;
            _stuckSince = now;
        }
        else if (now - _stuckSince > 3000)
        {
            _stuckSince = long.MaxValue;
            PlayWithoutSound();
        }
    }

    private async void PlayWithoutSound()
    {
        try
        {
            string device = await AudioOutputNameAsync() ?? "the audio output";
            Log.Info($"Media Foundation's clock is stuck at {_engine?.Position} with {device}; playing without sound");
            ShowMessage($"No sound from {device}, so this plays without it. Turn on or pick another audio output to get it back.");
            await ReopenAsync(withoutSound: true);
        }
        catch (Exception ex)
        {
            Log.Error("Playing without sound", ex);
        }
    }

    private void OnDefaultAudioChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args)
    {
        if (args.Role == AudioDeviceRole.Default)
        {
            DispatcherQueue.TryEnqueue(RestoreSound);
        }
    }

    /// <summary>
    /// A new default audio output: give it a try if playback lost its sound, and decide again
    /// whether surround plays as Spatial Sound speakers on it.
    /// </summary>
    private async void RestoreSound()
    {
        try
        {
            if (!_open || _engine is not { } engine || await AudioOutputNameAsync() is not { } device)
            {
                return;
            }

            if (engine == _mpv && _mpvNoSound)
            {
                Log.Info($"Audio output changed to {device}; mpv tries sound again");
                await _mpv.RetryAudioAsync(_request?.Audio);
            }
            else if (engine == _mpv && _mpv.OutputMatters && _settings.AudioDevice is not { Length: > 0 })
            {
                Log.Info($"Audio output changed to {device}; deciding again how mpv's audio plays");
                await _mpv.RetryAudioAsync(_request?.Audio);
            }
            else if (engine == _mf && engine.PlaysWithoutSound)
            {
                Log.Info($"Audio output changed to {device}; trying sound again");
                ShowMessage($"Sound is back on {device}.");
                await ReopenAsync(withoutSound: false);
            }
            else if (engine is MediaFoundationEngine { OutputMatters: true } && _settings.AudioDevice is not { Length: > 0 })
            {
                Log.Info($"Audio output changed to {device}; reopening to suit it");
                await ReopenAsync(withoutSound: false);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Restoring sound", ex);
        }
    }

    private async Task ReopenAsync(bool withoutSound)
    {
        if (_engine is { } engine && _request is { } request)
        {
            await OpenEngineAsync(engine.Kind, request with { Start = engine.Position, WithoutSound = withoutSound });
        }
    }

    /// <summary>The output Media Foundation plays on: the one picked in Settings, else Windows' default.</summary>
    private async Task<string?> AudioOutputNameAsync()
    {
        if (_settings.AudioDevice is { Length: > 0 } chosen)
        {
            return chosen;
        }

        string? id = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        try
        {
            return (await DeviceInformation.CreateFromIdAsync(id)).Name;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException)
        {
            return null;
        }
    }

    // ---- controls visibility, cursor ----

    private POINT _lastCursor;

    /// <summary>
    /// Pointer movement over the video, whichever window receives it: mpv's child window and the
    /// overlay's transparent areas don't deliver XAML pointer events, so poll the cursor instead.
    /// </summary>
    private void DetectPointerMovement()
    {
        if (!GetCursorPos(out var cursor) || (cursor.X == _lastCursor.X && cursor.Y == _lastCursor.Y))
        {
            return;
        }

        _lastCursor = cursor;
        if (IsPlayerWindowAt(cursor))
        {
            PointerActivity();
        }
    }

    private bool PointerOverPlayer() => GetCursorPos(out var cursor) && IsPlayerWindowAt(cursor);

    /// <summary>The main window or one it owns (mpv's controls overlay, the cursor blocker).</summary>
    private bool IsPlayerWindowAt(POINT point)
    {
        IntPtr root = GetAncestor(WindowFromPoint(point), GA_ROOT);
        return root == _hwnd || GetWindow(root, GW_OWNER) == _hwnd;
    }

    public void PointerActivity()
    {
        _lastActivity = Environment.TickCount64;
        if (!_vm.ControlsVisible)
        {
            ShowControls();
        }
    }

    private void ShowControls()
    {
        _lastActivity = Environment.TickCount64;
        _vm.ControlsVisible = true;
        SetCursorHidden(false);
    }

    private void AutoHide()
    {
        // Without pop-ups, up next keeps the controls up so its countdown can be seen.
        bool busy = _inline.IsBusy || _overlayControls?.IsBusy == true || !_settings.PopUpPrompts && _vm.UpNext is not null;
        bool idle = _engine?.IsPlaying == true && Environment.TickCount64 - _lastActivity > 3000;

        // Like a browser's picture in picture, the mini player is only the picture unless the pointer is on it.
        bool away = _vm.IsCompact && !PointerOverPlayer();
        if (_vm.ControlsVisible && !busy && (idle || away))
        {
            _vm.ControlsVisible = false;
            SetCursorHidden(true);
        }
    }

    private void SetCursorHidden(bool hidden)
    {
        if (hidden == _cursorHidden)
        {
            return;
        }

        _cursorHidden = hidden;
        _mpv?.SetCursorHidden(hidden);
        if (!hidden)
        {
            _cursorBlocker?.Hide();
        }
        else if (Stage.XamlRoot is not null)
        {
            if (_cursorBlocker is null)
            {
                _cursorBlocker = new CursorBlocker(_hwnd);
                _cursorBlocker.Activity += PointerActivity;
                _cursorBlocker.Pressed += BeginWindowDrag;
            }

            _cursorBlocker.Show(ToScreen(StageBounds()));
        }
    }

    private CursorBlocker? _cursorBlocker;

    /// <summary>
    /// Skip or up next came up: show it for a few seconds, controls hidden or not, then it goes with
    /// the controls. Only with <see cref="AppSettings.PopUpPrompts"/>.
    /// </summary>
    private void PeekPrompts()
    {
        _vm.PromptPeeking = true;
        _peekTimer.Stop();
        _peekTimer.Start();
    }

    private void EndPeek()
    {
        _peekTimer.Stop();
        _vm.PromptPeeking = false;
    }

    private void ShowMessage(string message)
    {
        _vm.Message = message;
        _messageTimer.Stop();
        _messageTimer.Start();
    }

    // ---- window: full screen, compact overlay, the mpv overlay ----

    private OverlayWindow EnsureOverlay()
    {
        if (_overlay is null)
        {
            _overlayControls = new PlayerControls(_vm, this, _previews);
            _overlay = new OverlayWindow(_hwnd, _overlayControls);
            _overlay.Content.AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) => HandleKey(e)), handledEventsToo: true);
        }

        PositionVideo();
        return _overlay;
    }

    /// <summary>
    /// A click on the controls over mpv leaves their window active, so the main window shows as
    /// inactive. Once the press is over, activation goes back, unless a menu is open (its boxes take
    /// typing).
    /// </summary>
    private void ReturnActivation()
    {
        if (_overlay is { IsForeground: true } && _overlayControls?.HasOpenFlyout != true && !MiniPlayer.PrimaryButtonDown())
        {
            SetForegroundWindow(_hwnd);
            Root.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>
    /// Puts mpv's child window over the stage and the controls' overlay window over that, and keeps
    /// the cursor blocker on the stage while the cursor is hidden.
    /// </summary>
    private void PositionVideo()
    {
        if (Stage.XamlRoot is null)
        {
            return;
        }

        var client = StageBounds();
        if (_cursorHidden)
        {
            _cursorBlocker?.Show(ToScreen(client));
        }

        if (_engine == _mpv && _mpv is not null)
        {
            _mpv.SetBounds(client);
            _overlay?.Place(ToScreen(client));
        }
        else if (_engine == _mf && _mf is not null)
        {
            _mf.SetSubtitleArea(client.Width, client.Height);
        }

        UpdateSubtitleReserve();
    }

    /// <summary>While the controls show, bottom subtitles move up above them (with a little air).</summary>
    private void UpdateSubtitleReserve()
    {
        if (_engine is not { } engine || Stage.XamlRoot is null)
        {
            return;
        }

        var controls = engine == _mpv ? _overlayControls : _inline;
        double height = _vm.ControlsVisible && controls is not null ? controls.BottomControlsHeight + 20 : 0;
        engine.SetSubtitleBottomReserve((int)Math.Round(Math.Max(0, height) * Stage.XamlRoot.RasterizationScale));
    }

    /// <summary>The stage in physical pixels, relative to the window's client area.</summary>
    private RectInt32 StageBounds()
    {
        double scale = Stage.XamlRoot.RasterizationScale;
        var origin = Stage.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        return new RectInt32(
            (int)Math.Round(origin.X * scale),
            (int)Math.Round(origin.Y * scale),
            (int)Math.Round(Stage.ActualWidth * scale),
            (int)Math.Round(Stage.ActualHeight * scale));
    }

    private RectInt32 ToScreen(RectInt32 client)
    {
        var topLeft = new POINT { X = client.X, Y = client.Y };
        ClientToScreen(_hwnd, ref topLeft);
        return new RectInt32(topLeft.X, topLeft.Y, client.Width, client.Height);
    }

    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e) => PositionVideo();

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange && !args.DidSizeChange && !args.DidPresenterChange)
        {
            // A move leaves the layout as it is, so mpv's controls can follow a dragged mini player at once.
            PositionVideo();
        }
        else if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange)
        {
            DispatcherQueue.TryEnqueue(PositionVideo);
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated || !_settings.CompactOnFocusLoss)
        {
            return;
        }

        // Activation passing to Marquee's own windows (the controls over mpv, a file picker) isn't
        // leaving the app. Which window took it is known once this event has returned.
        DispatcherQueue.TryEnqueue(() =>
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint process);
            if (process != Environment.ProcessId && _engine?.IsPlaying == true && !_vm.IsCompact && !_vm.IsFullScreen && _open)
            {
                ToggleCompact();
            }
        });
    }

    public void ToggleFullScreen()
    {
        bool on = !_vm.IsFullScreen;
        if (_vm.IsCompact)
        {
            _vm.IsCompact = false;
            _miniPlayer.Exit();
        }

        _vm.IsFullScreen = on;
        App.Window.AppWindow.SetPresenter(on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
        PlayerTitleBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        DispatcherQueue.TryEnqueue(() =>
        {
            PositionVideo();
            Root.Focus(FocusState.Programmatic);
        });
    }

    /// <summary>The mini player: the picture alone in a small always-on-top window (see <see cref="MiniPlayer"/>).</summary>
    public void ToggleCompact()
    {
        bool on = !_vm.IsCompact;
        if (on && _vm.IsFullScreen)
        {
            _vm.IsFullScreen = false;
            App.Window.AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        }

        _vm.IsCompact = on;
        PlayerTitleBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on)
        {
            _miniPlayer.Enter(VideoAspect());
        }
        else
        {
            _miniPlayer.Exit();
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            PositionVideo();
            Root.Focus(FocusState.Programmatic);
        });
    }

    public void BeginWindowDrag()
    {
        if (_vm.IsCompact)
        {
            _miniPlayer.BeginDrag();
        }
    }

    /// <summary>
    /// The mini player is shaped to the video, so filling it crops a pixel at most, where fitting
    /// would leave hairline bars against the rounded corners.
    /// </summary>
    private void ApplyVideoFill()
    {
        MfElement.Stretch = _vm.IsCompact ? Stretch.UniformToFill : Stretch.Uniform;
        _mpv?.SetFill(_vm.IsCompact);
    }

    private double VideoAspect()
    {
        var (width, height) = _engine?.VideoSize ?? (0, 0);
        return width > 0 && height > 0 ? (double)width / height : 0;
    }

    // ---- IPlayerActions ----

    public void TogglePlay()
    {
        if (_engine is not { } engine)
        {
            return;
        }

        if (engine.IsPlaying)
        {
            engine.Pause();
        }
        else
        {
            engine.Play();
        }

        _vm.IsPlaying = !engine.IsPlaying;
        ShowControls();
    }

    public void SeekTo(double seconds, bool final)
    {
        _lastSeek = Environment.TickCount64;
        _openedAtMs = null;
        _pendingSeek = seconds;
        _vm.Position = seconds;
        _vm.PositionText = Format.Clock(TimeSpan.FromSeconds(seconds));
        ShowControls();
        if (final)
        {
            _seekTimer.Stop();
            ApplyPendingSeek();
        }
        else if (!_seekTimer.IsRunning)
        {
            _seekTimer.Start();
        }
    }

    private void ApplyPendingSeek()
    {
        if (_pendingSeek is { } seconds && _engine is { } engine)
        {
            _pendingSeek = null;
            engine.Seek(TimeSpan.FromSeconds(Math.Max(0, seconds)));
        }
    }

    public void SkipBy(double seconds)
    {
        if (_engine is { } engine)
        {
            double target = Math.Clamp((_pendingSeek ?? engine.Position.TotalSeconds) + seconds, 0, Math.Max(0, _vm.Duration - 1));
            SeekTo(target, final: true);
        }
    }

    public void SetVolume(double volume)
    {
        _vm.Volume = volume;
        if (_engine is { } engine)
        {
            engine.Volume = volume;
            if (volume > 0 && engine.Muted)
            {
                engine.Muted = false;
                _vm.IsMuted = false;
            }
        }
    }

    public void ToggleMute()
    {
        _vm.IsMuted = !_vm.IsMuted;
        if (_engine is { } engine)
        {
            engine.Muted = _vm.IsMuted;
        }

        ShowControls();
    }

    public async void SelectAudio(int ordinal)
    {
        if (_engine is not { } engine || _request is null)
        {
            return;
        }

        try
        {
            await engine.SelectAudioAsync(ordinal);
        }
        catch (Exception ex) when (engine.Kind == EngineMode.MediaFoundation)
        {
            // Media Foundation reopens for some track changes (Spatial Sound, DTS), and that can fail.
            Log.Error($"Media Foundation couldn't switch to audio {ordinal}", ex);
            if (engine != _engine || _request is not { } request)
            {
                return;
            }

            if (_settings.FallBackToMpv)
            {
                RememberTrack(request, StreamKind.Audio, ordinal);
                await FallBackToMpvAsync(request with { Start = PlayedTo(request), Audio = ordinal, Subtitle = engine.SelectedSubtitle });
            }
            else
            {
                ShowMessage(ex.Message);
            }

            return;
        }

        _request = _request with { Audio = ordinal, WithoutSound = false, PlayTrueHdAsObjects = _settings.TrueHdAtmosObjects && engine.AudioTracks.ElementAtOrDefault(ordinal)?.IsAtmos == true };
        RememberTrack(_request, StreamKind.Audio, ordinal);
        UpdateTracks();
    }

    public async void SelectSubtitle(int? ordinal)
    {
        if (_engine is not { } engine || _request is null)
        {
            return;
        }

        RememberTrack(_request, StreamKind.Subtitle, ordinal);
        if (ordinal is not int o || engine.CanShowSubtitle(o))
        {
            engine.SelectSubtitle(ordinal);
            UpdateTracks();
            return;
        }

        ShowMessage("These subtitles play through mpv, so Dolby Vision is shown as HDR10.");
        await OpenEngineAsync(EngineMode.Mpv, _request with
        {
            Start = engine.Position,
            Audio = engine.SelectedAudio ?? _request.Audio,
            Subtitle = ordinal,
        });
    }

    /// <summary>
    /// Keeps a track the user picked (null: subtitles off). An episode's goes with its show, as what
    /// the track is, so the show's other episodes play the same kind of track; anything else's, and
    /// a subtitle file loaded in the player, with the item.
    /// </summary>
    private static void RememberTrack(PlaybackRequest request, StreamKind kind, int? ordinal)
    {
        var stream = ordinal is int o ? ShowTrackPreferences.Numbered(request.Streams, kind).FirstOrDefault(t => t.Ordinal == o).Stream : null;
        if (request.Item is { Kind: ItemKind.Episode, ShowId: { } showId } && (stream is not null || ordinal is null))
        {
            var show = ShowTrackPreferences.Load(showId);
            show = kind == StreamKind.Audio
                ? show with { Audio = TrackChoice.Of(stream!) }
                : show with { Subtitle = stream is null ? null : TrackChoice.Of(stream), SubtitlesOff = stream is null };
            show.Save(showId);
            return;
        }

        var prefs = TrackPreferences.Load(request.Item.Id);
        prefs = kind == StreamKind.Audio ? prefs with { Audio = ordinal } : prefs with { Subtitle = ordinal ?? TrackPreferences.SubtitlesOff };
        prefs.Save(request.Item.Id);
    }

    public void JumpToChapter(Chapter chapter) => SeekTo(chapter.StartMs / 1000.0, final: true);

    public void Skip()
    {
        if (_engine is { } engine && _request is not null)
        {
            double ms = engine.Position.TotalMilliseconds;
            if (_request.Markers.FirstOrDefault(m => ms >= m.StartMs && ms < m.EndMs) is { } marker)
            {
                SeekTo(marker.EndMs / 1000.0, final: true);
            }
        }
    }

    public async void PlayUpNext()
    {
        if (_next is not { } next || _startingNext)
        {
            return;
        }

        if (_engine is { } engine)
        {
            ReportProgress(engine.Position, engine.Duration, force: true, "stopped");
        }

        _vm.UpNext = null;
        _startingNext = true;
        try
        {
            var current = App.Services.Db.GetItem(next.Id) ?? next;
            var plan = await PlaybackPlanner.PlanAsync(current, resume: true, null);
            await StartAsync(plan);
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
        finally
        {
            _startingNext = false;
        }
    }

    public void CancelUpNext()
    {
        _upNextCancelled = true;
        _vm.UpNext = null;
    }

    public async void LoadSubtitleFile()
    {
        if (_engine is not { } engine || _request is null)
        {
            return;
        }

        var picker = new FileOpenPicker();
        foreach (string type in new[] { ".srt", ".ass", ".ssa", ".sub", ".sup", ".vtt" })
        {
            picker.FileTypeFilter.Add(type);
        }

        InitializeWithWindow.Initialize(picker, _hwnd);
        if (await picker.PickSingleFileAsync() is not { } file)
        {
            return;
        }

        if (!engine.CanShowSubtitleFile(file.Path))
        {
            ShowMessage("This subtitle file plays through mpv, so Dolby Vision is shown as HDR10.");
            await OpenEngineAsync(EngineMode.Mpv, _request with { Start = engine.Position, Audio = engine.SelectedAudio ?? _request.Audio, Subtitle = null });
        }

        _engine?.AddSubtitleFile(file.Path);
        UpdateTracks();
    }

    public void SetSpeed(double speed)
    {
        _vm.Speed = speed;
        if (_engine is { } engine)
        {
            engine.Speed = speed;
            if (engine.Kind == EngineMode.MediaFoundation && speed != 1)
            {
                // Media Foundation takes the rate and reports it back, but plays on at 1×.
                ShowMessage("Playback speed works with mpv (Switch engine in playback settings)");
            }
        }
    }

    public void SetAudioDelay(int milliseconds)
    {
        _vm.AudioDelayMs = milliseconds;
        if (_engine is { } engine)
        {
            engine.AudioDelayMs = milliseconds;
        }
    }

    public void SetSubtitleDelay(double seconds)
    {
        _vm.SubtitleDelay = seconds;
        _engine?.SetSubtitleDelay(seconds);
    }

    public async void SwitchEngine()
    {
        if (_engine is not { } engine || _request is null)
        {
            return;
        }

        var target = engine.Kind == EngineMode.Mpv ? EngineMode.MediaFoundation : EngineMode.Mpv;
        await OpenEngineAsync(target, _request with
        {
            Start = engine.Position,
            Audio = engine.SelectedAudio ?? _request.Audio,
            Subtitle = engine.SelectedSubtitle,
        });
    }

    public void ToggleStatistics()
    {
        _vm.ShowStatistics = !_vm.ShowStatistics;
        if (_vm.ShowStatistics && _engine is { } engine)
        {
            _vm.Statistics = string.Join("\n", engine.Statistics().Append(_display.Status).OfType<string>());
        }
    }

    public void Close()
    {
        if (!_open)
        {
            return;
        }

        _open = false;
        s_start?.TrySetResult();
        Log.Info($"Player closed at {_engine?.Position}");
        if (_engine is { } engine)
        {
            ReportProgress(engine.Position, engine.Duration > TimeSpan.Zero ? engine.Duration : TimeSpan.FromMilliseconds(_request?.Item.DurationMs ?? 0), force: true, "stopped");
        }

        _tick.Stop();
        _seekTimer.Stop();
        _messageTimer.Stop();
        EndPeek();
        _vm.Message = null;
        _vm.UpNext = null;
        SetCursorHidden(false);
        if (_vm.IsCompact)
        {
            _vm.IsCompact = false;
            _miniPlayer.Exit();
        }

        if (_vm.IsFullScreen)
        {
            App.Window.AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        }

        App.Window.AppWindow.Changed -= OnAppWindowChanged;
        App.Window.Activated -= OnWindowActivated;
        MediaDevice.DefaultAudioRenderDeviceChanged -= OnDefaultAudioChanged;
        App.Services.Settings.Update(s =>
        {
            s.Volume = _vm.Volume;
            s.AtmosLipSyncMs = _vm.AudioDelayMs;
        });

        _overlay?.Close();
        _overlay = null;
        _overlayControls = null;
        _cursorBlocker?.Dispose();
        _cursorBlocker = null;
        MfElement.SetMediaPlayer(null);
        _mf?.Dispose();
        _mf = null;
        _mpv?.Dispose();
        _mpv = null;
        _engine = null;
        _request = null;
        _previews.Unload();
        _display.Restore();
        App.Window.HidePlayerLayer();
        App.Services.Db.NotifyChanged();
    }

    // ---- keyboard ----

    /// <summary>
    /// Player shortcuts, fed from the window's root while the player is open, so they work wherever
    /// focus is (a double-click into full screen, for one, leaves it outside the player).
    /// </summary>
    public static void HandleKey(KeyRoutedEventArgs e)
    {
        if (s_instance is { _open: true } player)
        {
            Log.Guard("Player key", () => player.OnKey(e));
        }
    }

    private void OnKey(KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox or NumberBox or AutoSuggestBox || InPopup(e.OriginalSource as UIElement))
        {
            return;
        }

        bool ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (e.Key)
        {
            case VirtualKey.Space or VirtualKey.K or (VirtualKey)179:
                TogglePlay();
                break;
            case VirtualKey.Left or VirtualKey.J:
                SkipBy(-10);
                break;
            case VirtualKey.Right or VirtualKey.L:
                SkipBy(30);
                break;
            case VirtualKey.Up:
                SetVolume(Math.Min(100, _vm.Volume + 5));
                ShowControls();
                break;
            case VirtualKey.Down:
                SetVolume(Math.Max(0, _vm.Volume - 5));
                ShowControls();
                break;
            case VirtualKey.M:
                ToggleMute();
                break;
            case VirtualKey.F or VirtualKey.F11:
                ToggleFullScreen();
                break;
            case VirtualKey.Escape:
                if (_vm.IsFullScreen)
                {
                    ToggleFullScreen();
                }
                else if (_vm.IsCompact)
                {
                    ToggleCompact();
                }
                else
                {
                    Close();
                }

                break;
            case VirtualKey.N when _next is not null:
                PlayUpNext();
                break;
            case VirtualKey.S when ctrl && shift:
                ToggleStatistics();
                break;
            case (VirtualKey)219:
                ShiftAudio(-10);
                break;
            case (VirtualKey)221:
                ShiftAudio(10);
                break;
            case (VirtualKey)189 or VirtualKey.Subtract:
                ShiftAudio(-1);
                break;
            case (VirtualKey)187 or VirtualKey.Add:
                ShiftAudio(1);
                break;
            case (VirtualKey)190:
                _engine?.StepFrame(forward: true);
                ShowControls();
                break;
            case (VirtualKey)188 when _engine?.Kind == EngineMode.MediaFoundation:
                // Marquee's MKV reader restarts at keyframes, so Media Foundation's step-back
                // lands a whole GOP earlier. mpv steps back exactly.
                ShowMessage("Stepping back a frame works with mpv (Switch engine in playback settings)");
                break;
            case (VirtualKey)188:
                _engine?.StepFrame(forward: false);
                ShowControls();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>
    /// Keys pressed in a menu or a combo box's list belong to it, so Esc closes the menu rather than
    /// the player. They tunnel through the window's root on the way there, like any other key.
    /// </summary>
    private static bool InPopup(UIElement? source)
    {
        if (source?.XamlRoot is not { } root)
        {
            return false;
        }

        var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(root);
        for (DependencyObject? element = source; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (popups.Any(p => p.Child == element))
            {
                return true;
            }
        }

        return false;
    }

    private void ShiftAudio(int milliseconds)
    {
        SetAudioDelay(_vm.AudioDelayMs + milliseconds);
        ShowMessage(_engine?.CanShiftAudio == false
            ? "Audio sync works with mpv, TrueHD Atmos objects and surround played as Spatial Sound speakers"
            : $"Audio sync {_vm.AudioDelayMs:+0;-0;0} ms");
    }

    // Closing removes this title bar from the window, so do it after its event has returned.
    private void PlayerTitleBar_BackRequested(TitleBar sender, object args) => DispatcherQueue.TryEnqueue(() => Log.Guard("Close", Close));

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    private const uint GA_ROOT = 2;
    private const uint GW_OWNER = 4;
}
