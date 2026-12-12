using Marquee.Data;
using Marquee.Library;
using Marquee.Shell;

namespace Marquee.Player;

internal static class PlayerLauncher
{
    private static int s_latest;

    /// <param name="engine">Force an engine; null lets the planner choose.</param>
    public static void Play(MediaItem item, bool resume, EngineMode? engine = null) =>
        _ = PlayerView.PlayAsync(item, resume, engine);

    /// <summary>
    /// Plays a file opened from Explorer ("Open with") or named on the command line. A file the
    /// library has plays as its item, with the resume point, markers and watch state that come with
    /// it. Any other plays on its own, and nothing is kept about it.
    /// </summary>
    /// <param name="directory">What a relative path is relative to.</param>
    public static async void PlayFile(string path, string directory)
    {
        int turn = ++s_latest;
        try
        {
            var (item, version, full) = await Task.Run(() => Find(Path.GetFullPath(path, directory)));

            // Explorer starts Marquee once per selected file, so several arrive together. Each waits
            // for the start in flight (not for ever: a stalled one gets overtaken), then the last plays.
            await Task.WhenAny(PlayerView.Idle, Task.Delay(TimeSpan.FromSeconds(10)));
            if (turn != s_latest)
            {
                return;
            }

            Log.Info($"Opening {full} as {(item.LibraryId == 0 ? "a file outside the library" : item.Id)}");
            await PlayerView.PlayAsync(item, resume: true, null, (version, full));
        }
        catch (Exception ex)
        {
            Log.Error($"Can't open {path}", ex);
            PlayerView.ShowError(ex is IOException or UnauthorizedAccessException ? ex.Message : $"Can't open {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    private static (MediaItem Item, MediaVersion Version, string Path) Find(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"{file.Name} isn't reachable. Is the drive or share connected?");
        }

        var known = App.Services.Db.FindByFile(file.Name, file.Length);
        var item = known.FirstOrDefault(i => i.Versions.Any(v => string.Equals(v.Location, file.FullName, StringComparison.OrdinalIgnoreCase)))
                   ?? known.FirstOrDefault()
                   ?? FolderScanner.Describe(file.FullName);
        return (item, item.Versions.First(v => LibraryDatabase.IsFile(v, file.Name, file.Length)), file.FullName);
    }
}
