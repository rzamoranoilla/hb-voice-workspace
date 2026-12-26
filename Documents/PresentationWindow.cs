using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace HB.Documents;

/// <summary>
/// The deck full screen, with no window frame: on another screen than the main window when there is
/// one (the projector), else on the same. Esc closes it.
/// </summary>
public sealed class PresentationWindow : Window
{
    private readonly PreviewView _view = new();
    private readonly (int Left, int Top, int Right, int Bottom)? _screen;

    public PresentationWindow(string deckPath, Window? owner)
    {
        _screen = Screens.OtherThan(owner);
        Title = "Presentation";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Black;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = _view;
        Closed += (_, _) => _view.Dispose();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        SourceInitialized += (_, _) => PlaceOnScreen();
        Loaded += (_, _) => WindowState = WindowState.Maximized;
        _view.ShowFile(deckPath);
    }

    /// <summary>True when the deck goes to a screen other than the main window's, which then shows the presenter view.</summary>
    public bool OnOtherScreen => _screen != null;

    /// <summary>Shows the deck again after it changed; the deck keeps its slide through the URL.</summary>
    public void Reload(string deckPath) => _view.ShowFile(deckPath);

    /// <summary>
    /// Moves the deck to slide <paramref name="index"/> (0-based) with one transition. A deck
    /// without the deck.js API is put on the slide through its URL and started again.
    /// </summary>
    public Task GoToAsync(int index) => _view.RunScriptAsync(
        "(function(n){ if (window.deck && deck.go) { deck.go(n); return true; }" +
        " location.replace('#' + (n + 1)); if (window.__start) __start(); return false; })(" + index + ")");

    /// <summary>The slide on screen (0-based), or -1 when the deck cannot say.</summary>
    public async Task<int> CurrentSlideAsync()
    {
        var result = await _view.RunScriptAsync(
            "(function(){ if (window.deck && deck.current) return deck.current();" +
            " var n = parseInt((location.hash || '').slice(1), 10); return isNaN(n) ? -1 : n - 1; })()");
        return result != null && int.TryParse(result, out var n) ? n : -1;
    }

    /// <summary>Starts the window on a screen the main window is not on, when the computer has one.</summary>
    private void PlaceOnScreen()
    {
        if (_screen is not { } target) return;
        // The window is put inside that screen and then maximized onto it by Windows.
        var source = PresentationSource.FromVisual(this);
        var toDips = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var corner = toDips.Transform(new Point(target.Left + 40, target.Top + 40));
        Left = corner.X;
        Top = corner.Y;
        Width = 400;
        Height = 300;
    }
}

/// <summary>The screens of the computer, in physical pixels.</summary>
internal static class Screens
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public int Flags;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    /// <summary>The size in pixels of the screen holding <paramref name="window"/> (the primary one without a window).</summary>
    public static (int Width, int Height) PixelSizeOf(Window? window)
    {
        const uint defaultToPrimary = 1, defaultToNearest = 2;
        var handle = window != null ? new WindowInteropHelper(window).Handle : IntPtr.Zero;
        var monitor = MonitorFromWindow(handle, handle == IntPtr.Zero ? defaultToPrimary : defaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            return (info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top);
        return (1920, 1080);
    }

    /// <summary>A screen that does not hold the centre of <paramref name="window"/>; null when there is only one screen.</summary>
    public static (int Left, int Top, int Right, int Bottom)? OtherThan(Window? window)
    {
        var screens = new List<Rect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref Rect _, IntPtr _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info)) screens.Add(info.Monitor);
            return true;
        }, IntPtr.Zero);
        if (screens.Count < 2) return null;

        int x = int.MinValue, y = int.MinValue;
        if (window != null && new WindowInteropHelper(window).Handle is var handle && handle != IntPtr.Zero &&
            GetWindowRect(handle, out var rect))
        {
            x = (rect.Left + rect.Right) / 2;
            y = (rect.Top + rect.Bottom) / 2;
        }
        foreach (var screen in screens)
        {
            bool holdsWindow = x >= screen.Left && x < screen.Right && y >= screen.Top && y < screen.Bottom;
            if (!holdsWindow) return (screen.Left, screen.Top, screen.Right, screen.Bottom);
        }
        return null;
    }
}
