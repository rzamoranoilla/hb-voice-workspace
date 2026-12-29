using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HB.Terminal;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HB.Browser;

/// <summary>
/// The browser window of the app: a web page or a file that Claude (through <c>hb open</c>) or
/// the user wants to look at, with an address bar, back, forward and reload. Logins are kept
/// between runs in the app's own browser profile, and downloads go to the workspace folder.
/// </summary>
public sealed class BrowserWindow : Window
{
    private static readonly string[] MarkdownExtensions = [".md", ".markdown", ".mdown"];

    /// <summary>Rendered markdown pages are written here so that their images, beside the file, can load.</summary>
    private static string RenderFolder { get; } =
        Directory.CreateDirectory(Path.Combine(AppPaths.DataFolder, "browser")).FullName;

    private readonly WebView2 _web = new();
    private readonly TextBox _address = new();
    private readonly Button _back = new() { Content = "←", ToolTip = "Back" };
    private readonly Button _forward = new() { Content = "→", ToolTip = "Forward" };
    private readonly Button _reload = new() { Content = "↻", ToolTip = "Reload" };
    private readonly TextBlock _status = new() { FontSize = 11, Opacity = 0.7, Margin = new Thickness(10, 4, 10, 4), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _pending;
    private bool _disposed;

    /// <summary>Where downloads are saved: the folder of the workspace the page was asked from.</summary>
    public string? DownloadFolder { get; set; }

    /// <summary>Completes when the browser engine is up (or failed to start).</summary>
    public Task Ready => _ready.Task;

    /// <summary>The address shown, as the page reports it.</summary>
    public string CurrentUrl => _web.CoreWebView2?.Source ?? _pending ?? "";

    public BrowserWindow()
    {
        Title = "Browser — HB";
        Width = 1100;
        Height = 850;
        Background = System.Windows.Media.Brushes.Black;

        foreach (var button in new[] { _back, _forward, _reload })
        {
            button.FontSize = 13;
            button.Padding = new Thickness(9, 2, 9, 2);
            button.Margin = new Thickness(0, 0, 4, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
        }
        _back.Click += (_, _) => { if (_web.CoreWebView2?.CanGoBack == true) _web.CoreWebView2.GoBack(); };
        _forward.Click += (_, _) => { if (_web.CoreWebView2?.CanGoForward == true) _web.CoreWebView2.GoForward(); };
        _reload.Click += (_, _) => _web.CoreWebView2?.Reload();

        var open = new Button { Content = "Open in browser ↗", FontSize = 11, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(6, 0, 0, 0),
                                VerticalAlignment = VerticalAlignment.Center, ToolTip = "Open this address in your default browser" };
        open.Click += (_, _) => OpenInDefaultBrowser(CurrentUrl);

        _address.FontSize = 12;
        _address.Padding = new Thickness(6, 3, 6, 3);
        _address.VerticalAlignment = VerticalAlignment.Center;
        _address.ToolTip = "Address: a web page, or a file on this computer. Enter goes there.";
        _address.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Navigate(_address.Text.Trim());
            e.Handled = true;
        };

        var bar = new DockPanel { Margin = new Thickness(8, 6, 8, 6) };
        DockPanel.SetDock(_back, Dock.Left);
        DockPanel.SetDock(_forward, Dock.Left);
        DockPanel.SetDock(_reload, Dock.Left);
        DockPanel.SetDock(open, Dock.Right);
        bar.Children.Add(_back);
        bar.Children.Add(_forward);
        bar.Children.Add(_reload);
        bar.Children.Add(open);
        bar.Children.Add(_address);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(_status);
        _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(22, 22, 22);
        root.Children.Add(_web);
        Content = root;

        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            _disposed = true;
            _ready.TrySetResult();
            _web.Dispose();
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        try
        {
            await _web.EnsureCoreWebView2Async(await WebViewEnvironment.GetAsync());
            if (_disposed) return;
            var core = _web.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = true;
            core.NavigationStarting += (_, args) => { _address.Text = args.Uri; _status.Text = "Loading…"; };
            core.NavigationCompleted += (_, _) =>
            {
                _address.Text = core.Source;
                _back.IsEnabled = core.CanGoBack;
                _forward.IsEnabled = core.CanGoForward;
                _status.Text = "";
            };
            core.DocumentTitleChanged += (_, _) =>
                Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Browser — HB" : core.DocumentTitle + " — HB";
            core.NewWindowRequested += (_, args) =>
            {
                // Links that want a new window open here instead.
                args.Handled = true;
                core.Navigate(args.Uri);
            };
            core.DownloadStarting += OnDownloadStarting;
            _ready.TrySetResult();
            if (_pending != null) Navigate(_pending);
        }
        catch (Exception ex)
        {
            Content = new TextBlock { Text = "The browser could not start: " + ex.Message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
            _ready.TrySetResult();
        }
    }

    /// <summary>Downloads land in the workspace folder, so the files are at hand there; the status line says where.</summary>
    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var folder = DownloadFolder;
        if (folder != null && Directory.Exists(folder))
        {
            var name = Path.GetFileName(e.ResultFilePath);
            var target = Path.Combine(folder, name);
            // A file of that name is kept: the new one gets a number.
            for (int n = 2; File.Exists(target); n++)
                target = Path.Combine(folder, Path.GetFileNameWithoutExtension(name) + $" ({n})" + Path.GetExtension(name));
            e.ResultFilePath = target;
        }
        e.Handled = true; // no download bubble: the status line tells instead
        var operation = e.DownloadOperation;
        _status.Text = $"Downloading {Path.GetFileName(operation.ResultFilePath)}…";
        operation.StateChanged += (_, _) =>
        {
            _status.Text = operation.State switch
            {
                CoreWebView2DownloadState.Completed => $"Saved {operation.ResultFilePath}",
                CoreWebView2DownloadState.Interrupted => $"Download failed: {operation.InterruptReason}",
                _ => _status.Text,
            };
        };
    }

    /// <summary>
    /// Shows a web address or a file: HTML, PDF, images, text as they are; markdown rendered
    /// like the Markdown preview, with its images. Relative files are taken from <paramref name="baseFolder"/>.
    /// </summary>
    public void Show(string target, string? baseFolder = null)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile && uri.Scheme.Length > 1)
        {
            Navigate(uri.AbsoluteUri);
            return;
        }
        var path = uri is { IsFile: true } ? uri.LocalPath : target;
        if (!Path.IsPathRooted(path) && baseFolder != null) path = Path.Combine(baseFolder, path);
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("There is no file " + path, path);
        if (MarkdownExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            path = RenderMarkdown(path);
        Navigate(new Uri(path).AbsoluteUri);
    }

    private static string RenderMarkdown(string file)
    {
        var folder = Path.GetDirectoryName(file)!;
        // Images point at their files directly: this window has no document host of its own.
        var body = HB.Documents.DocumentPane.RenderMarkdownHtml(File.ReadAllText(file), folder, p => new Uri(p).AbsoluteUri);
        var html =
            "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>" + WebUtility.HtmlEncode(Path.GetFileName(file)) + "</title>" +
            "<base href=\"" + WebUtility.HtmlEncode(new Uri(folder + Path.DirectorySeparatorChar).AbsoluteUri) + "\">" +
            "<style>body{max-width:860px;margin:0 auto;padding:28px 36px;font-family:'Segoe UI',system-ui,sans-serif;font-size:15px;line-height:1.6;" +
            "background:#161616;color:#E4E4E4}a{color:#7AB8FF}img{max-width:100%}pre{background:#1F1F1F;padding:12px;border-radius:6px;overflow:auto}" +
            "code{font-family:'Cascadia Mono',Consolas,monospace;font-size:13px}table{border-collapse:collapse}td,th{border:1px solid #444;padding:4px 10px}" +
            "blockquote{border-left:3px solid #555;margin:0;padding:0 14px;opacity:.85}</style></head><body>" + body + "</body></html>";
        var rendered = Path.Combine(RenderFolder, Path.GetFileNameWithoutExtension(file) + ".html");
        File.WriteAllText(rendered, html, new UTF8Encoding(false));
        return rendered;
    }

    private void Navigate(string address)
    {
        if (address.Length == 0) return;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme.Length <= 1)
        {
            // Something typed without a scheme: a file that exists, else a web address.
            if (File.Exists(address)) uri = new Uri(Path.GetFullPath(address));
            else if (!Uri.TryCreate("https://" + address, UriKind.Absolute, out uri)) return;
        }
        _pending = uri.AbsoluteUri;
        _address.Text = _pending;
        if (_web.CoreWebView2 is { } core)
        {
            try { core.Navigate(_pending); }
            catch (ArgumentException) { _status.Text = "That address cannot be opened."; }
        }
    }

    private void OpenInDefaultBrowser(string url)
    {
        if (url.Length == 0) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _status.Text = "Could not open the browser: " + ex.Message;
        }
    }

    /// <summary>Brings the window in front of the others, restoring it when minimized.</summary>
    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
    }
}
