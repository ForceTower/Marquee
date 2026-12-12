using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Marquee.Shell;

/// <summary>
/// Keeps Marquee to one running copy. A later launch (Explorer's "Open with", the Start menu) hands
/// its command line to the copy already running, brings that copy's window forward and exits. The
/// installed app and a development build are different executables, and each keeps to its own copy.
/// </summary>
internal static class SingleInstance
{
    private sealed record Launch(string[] Arguments, string Directory);

    private static readonly string Name = "Marquee-"
        + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((Environment.ProcessPath ?? "").ToLowerInvariant())))[..16]
        + "-" + Process.GetCurrentProcess().SessionId;

    private static Mutex? s_mutex;
    private static bool s_first;
    private static CancellationTokenSource? s_listening;

    /// <summary>
    /// False if a copy that's already running took <paramref name="args"/>, so this one has nothing
    /// left to do. A running copy that doesn't answer leaves this one to start as usual.
    /// </summary>
    public static bool Claim(string[] args)
    {
        s_mutex = new Mutex(false, $@"Local\{Name}", out s_first);
        if (s_first)
        {
            return true;
        }

        var handOff = Task.Run(() => HandOff(args));
        try
        {
            return !(handOff.Wait(TimeSpan.FromSeconds(10)) && handOff.Result);
        }
        catch (AggregateException ex)
        {
            Log.Error("Couldn't reach the Marquee that's already running", ex.InnerException);
            return true;
        }
    }

    private static bool HandOff(string[] args)
    {
        using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        pipe.Connect(5000);
        var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        writer.WriteLine(JsonSerializer.Serialize(new Launch(args, Environment.CurrentDirectory)));

        // Windows lets a process the user has just started take the foreground, and refuses one
        // that's been in the background, so this copy raises the other's window.
        if (nint.TryParse(new StreamReader(pipe).ReadLine(), out nint window))
        {
            if (IsIconic(window))
            {
                ShowWindow(window, SW_RESTORE);
            }

            SetForegroundWindow(window);
        }

        return true;
    }

    /// <summary>
    /// Takes later launches' command lines, each with the directory it was started in.
    /// <paramref name="launched"/> runs on a pool thread.
    /// </summary>
    public static void Listen(IntPtr window, Action<string[], string> launched)
    {
        if (!s_first)
        {
            return;
        }

        var listening = s_listening = new CancellationTokenSource();
        _ = Task.Run(() => ListenAsync(window, launched, listening.Token));
    }

    /// <summary>Stops answering, so a launch during shutdown starts a copy of its own.</summary>
    public static void Release()
    {
        s_listening?.Cancel();
        s_mutex?.Dispose();
        s_mutex = null;
    }

    private static async Task ListenAsync(IntPtr window, Action<string[], string> launched, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("Can't listen for later launches, so each will start a Marquee of its own", ex);
                return;
            }

            using (pipe)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(stop);

                    // A launch that connects and says nothing mustn't hold up the ones after it.
                    using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    patience.CancelAfter(TimeSpan.FromSeconds(5));
                    var reader = new StreamReader(pipe);
                    string? line = await reader.ReadLineAsync(patience.Token);
                    if (line is not null && JsonSerializer.Deserialize<Launch>(line) is { } launch)
                    {
                        launched(launch.Arguments, launch.Directory);
                    }

                    // The launch closes its end once it has read the window, which ends this read.
                    var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                    await writer.WriteLineAsync(window.ToString().AsMemory(), patience.Token);
                    await reader.ReadLineAsync(patience.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException)
                {
                    Log.Error("A later launch's hand-off failed", ex);
                }
            }
        }
    }

    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);
}
