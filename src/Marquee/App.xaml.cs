using Marquee.Data;
using Marquee.Imaging;
using Marquee.Library;
using Marquee.Playback.Interop;
using Marquee.Plex;
using Marquee.Shell;
using Microsoft.UI.Xaml;

namespace Marquee;

internal sealed class AppServices
{
    public AppServices()
    {
        DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Marquee");
        Db = new LibraryDatabase(Path.Combine(DataDirectory, "library.db"));
        Settings = new SettingsStore(Db);
        Plex = new PlexService(Db);
        Images = new ImageCache(Plex, Path.Combine(DataDirectory, "cache", "images"));
        Sync = new LibrarySync(Db, Plex);
    }

    public string DataDirectory { get; }
    public LibraryDatabase Db { get; }
    public SettingsStore Settings { get; }
    public PlexService Plex { get; }
    public ImageCache Images { get; }
    public LibrarySync Sync { get; }
}

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log.Error("Unhandled exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled exception (domain)", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    internal static AppServices Services { get; private set; } = null!;

    internal static MainWindow Window => ((App)Current)._window!;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (Environment.GetCommandLineArgs().Contains(Player.NvidiaOverlay.HelperArgument))
        {
            Environment.Exit(Player.NvidiaOverlay.DisableHook());
        }

        if (!SingleInstance.Claim(Environment.GetCommandLineArgs().Skip(1).ToArray()))
        {
            Environment.Exit(0);
        }

        Log.Info($"Marquee {Plex.PlexClientIdentity.Version} starting");
        try
        {
            Services = new AppServices();
            Log.Info($"Store codec runtime: {StoreCodecRuntime.Preload()}");
            Playback.MediaFoundation.DolbyDecoderSettings.Applied += Log.Info;
            _ = Task.Run(() => Log.Info($"Dolby decoder settings: {Playback.MediaFoundation.DolbyDecoderSettings.Install()}"));
            Player.DisplayMatcher.RestoreLeftovers();
            Theme.ApplyAccent(Services.Settings.Current.Accent);

            var window = _window = new MainWindow();
            window.Closed += (_, _) =>
            {
                SingleInstance.Release();
                Log.Guard("Closing", Player.PlayerView.CloseForExit);
            };
            window.Activate();
            SingleInstance.Listen(WinRT.Interop.WindowNative.GetWindowHandle(window), (arguments, directory) =>
            {
                Log.Info($"A later launch passed on its command line: {string.Join(' ', arguments)}");
                window.DispatcherQueue.TryEnqueue(() => Log.Guard("Later launch", () => window.RunArguments(arguments, directory)));
            });
        }
        catch (Exception ex)
        {
            Log.Error("Startup failed", ex);
            throw;
        }

        _ = Services.Sync.SyncAllAsync();
    }
}
