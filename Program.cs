using HB.Automation;

namespace HB;

/// <summary>
/// The entry point: <c>HB.exe --cli …</c> is the <c>hb</c> command of the terminals (it talks
/// to the running app and exits); anything else starts the app itself.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--cli") return HbCli.Run(args.Skip(1).ToArray());
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
