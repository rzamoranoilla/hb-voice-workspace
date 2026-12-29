using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace HB.Automation;

/// <summary>
/// Listens on a named pipe for the <c>hb</c> command typed in the app's terminals, and hands
/// each request to the main window on the UI thread. The pipe's name is in the environment of
/// the app, which the terminals inherit, so every terminal reaches the instance that opened it.
/// </summary>
public static class HbServer
{
    /// <summary>The pipe of this instance: one per process, so two users' instances do not cross.</summary>
    public static string PipeName { get; } = "HB-" + Environment.ProcessId;

    private static Func<HbRequest, Task<HbReply>>? s_handler;
    private static bool s_started;

    /// <summary>
    /// Makes the terminals able to find this instance: the pipe name, the version and the
    /// <c>hb</c> command (HB.exe itself, found as hb) on the PATH. Called once, before any terminal starts.
    /// </summary>
    public static void PrepareEnvironment()
    {
        Environment.SetEnvironmentVariable(HbCli.PipeVariable, PipeName);
        Environment.SetEnvironmentVariable("HB_VERSION", AppVersion);
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var folder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        if (!path.Split(';').Any(p => string.Equals(p.TrimEnd(Path.DirectorySeparatorChar), folder, StringComparison.OrdinalIgnoreCase)))
            Environment.SetEnvironmentVariable("PATH", folder + ";" + path);
    }

    public static string AppVersion { get; } =
        typeof(HbServer).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    /// <summary>Starts listening (once) and sends the requests to <paramref name="handler"/>, called on the UI thread.</summary>
    public static void Start(Func<HbRequest, Task<HbReply>> handler)
    {
        s_handler = handler;
        if (s_started) return;
        s_started = true;
        _ = Task.Run(ListenAsync);
    }

    private static async Task ListenAsync()
    {
        while (true)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(1000); // the pipe could not be made; try again, the app goes on without it meanwhile
                continue;
            }
            _ = Task.Run(() => ServeAsync(pipe));
        }
    }

    private static async Task ServeAsync(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            try
            {
                var reader = new StreamReader(pipe, Encoding.UTF8);
                var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                HbReply reply;
                HbRequest? request = null;
                try { request = line == null ? null : JsonSerializer.Deserialize<HbRequest>(line); }
                catch (JsonException) { }
                if (request == null) reply = new HbReply(false, "The request could not be read.");
                else reply = await HandleAsync(request);
                var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                await writer.WriteLineAsync(JsonSerializer.Serialize(reply));
                pipe.WaitForPipeDrain();
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    private static async Task<HbReply> HandleAsync(HbRequest request)
    {
        var handler = s_handler;
        var app = Application.Current;
        if (handler == null || app == null) return new HbReply(false, "HB Voice Workspace is not ready.");
        try
        {
            return await await app.Dispatcher.InvokeAsync(() => handler(request));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
        {
            return new HbReply(false, "HB Voice Workspace could not take the command: " + ex.Message);
        }
    }
}
