using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace HB.Automation;

/// <summary>
/// One request from the <c>hb</c> command, typed in a terminal of the app (by the user or by
/// Claude Code), to the running app: a command, its arguments and the folder it was run in.
/// </summary>
public sealed record HbRequest(string Command, string[] Args, string Cwd);

/// <summary>The app's answer: whether the command was done, and a line to print.</summary>
public sealed record HbReply(bool Ok, string Message);

/// <summary>
/// The <c>hb</c> command line: <c>HB.exe --cli …</c> (through hb.cmd beside it) connects to the
/// named pipe of the app instance that started the terminal (HB_PIPE), sends the request and
/// prints the answer. Runs before any WPF code, so it is quick.
/// </summary>
public static class HbCli
{
    /// <summary>The environment variable, set for the terminals of the app, that names its pipe.</summary>
    public const string PipeVariable = "HB_PIPE";

    public const string Usage =
        "hb: talk to the HB Voice Workspace this terminal runs in.\n" +
        "  hb open <url or file>   show a web page, or a file of the folder (html, pdf, image, markdown, text),\n" +
        "                          in the browser window of HB, where the user can read and scroll it\n" +
        "  hb say <text>           read the text aloud with the selected voice\n" +
        "  hb status               the workspace this terminal belongs to and the version of HB\n" +
        "  hb help                 this text";

    public static int Run(string[] args)
    {
        var command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
        if (command is "help" or "-h" or "--help" or "/?")
        {
            Console.WriteLine(Usage);
            return 0;
        }
        var pipe = Environment.GetEnvironmentVariable(PipeVariable);
        if (string.IsNullOrEmpty(pipe))
        {
            Console.Error.WriteLine("hb: this terminal was not started by HB Voice Workspace (HB_PIPE is not set).");
            return 2;
        }
        var request = new HbRequest(command, args.Skip(1).ToArray(), Directory.GetCurrentDirectory());
        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
            client.Connect(3000);
            var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(request));
            var reader = new StreamReader(client, Encoding.UTF8);
            var line = reader.ReadLine();
            var reply = line == null ? null : JsonSerializer.Deserialize<HbReply>(line);
            if (reply == null)
            {
                Console.Error.WriteLine("hb: no answer from HB Voice Workspace.");
                return 1;
            }
            if (reply.Ok) Console.WriteLine(reply.Message);
            else Console.Error.WriteLine("hb: " + reply.Message);
            return reply.Ok ? 0 : 1;
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine("hb: HB Voice Workspace did not answer; is the program still running?");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine("hb: " + ex.Message);
            return 1;
        }
    }
}
