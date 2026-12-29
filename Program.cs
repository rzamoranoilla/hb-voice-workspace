using HB.Automation;

namespace HB;

/// <summary>
/// The entry point: started with arguments, HB.exe is the <c>hb</c> command of the terminals
/// (<c>hb open …</c>, found on the PATH as HB.exe) and talks to the running app, then exits;
/// started without, it is the app itself.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0) return HbCli.Run(args[0] == "--cli" ? args.Skip(1).ToArray() : args);
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
