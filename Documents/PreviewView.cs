using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using HB.Terminal;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HB.Documents;

/// <summary>
/// Shows the output of a document: rendered HTML (markdown) or a PDF (LaTeX).
/// The same content can be shown docked in the workspace or in a separate window.
/// </summary>
public sealed class PreviewView : ContentControl, IDisposable
{
    private const string HtmlPage = "https://hb.assets/preview.html";
    private const string PdfPage = "https://hb.assets/pdf.html";
    private const string DocumentHost = "hb.docs";
    private const string PdfHost = "hb.preview";

    /// <summary>
    /// The pages of the preview: one shows HTML, the other draws PDFs (with pdf.js); File is a page of
    /// the user's own (a slide deck), loaded from its folder.
    /// </summary>
    private enum Page { None, Html, Pdf, File }

    /// <summary>PDFs are shown from copies kept here, so the compiler can always overwrite its output.</summary>
    public static string PdfFolder { get; } =
        Directory.CreateDirectory(Path.Combine(AppPaths.DataFolder, "preview")).FullName;

    private readonly WebView2 _web = new();
    private CoreWebView2Environment? _environment;
    private readonly TaskCompletionSource _readyTask = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _ready;
    private bool _disposed;
    private Page _page;        // the page that is loaded
    private Page _loadingPage; // the page being navigated to, if any
    private string _html = "";
    private string? _documentFolder;
    private string? _pdf;
    private string? _fileUrl;      // the user's page to show, as its preview URL
    private string? _loadingUrl;   // the user's page being navigated to
    private string? _shownUrl;     // the user's page that is loaded
    private bool _reloadFile;      // the page changed on disk: load it again
    private ulong _loadingNavigation; // the browser's id of the navigation to the page being loaded

    /// <summary>Completes once the browser engine is up and the preview page is loaded (or failed to).</summary>
    public Task Ready => _readyTask.Task;

    public PreviewView()
    {
        _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(22, 22, 22);
        Content = _web;
        Loaded += OnLoaded;
    }

    /// <summary>Shows HTML; images and links resolve against <paramref name="documentFolder"/>.</summary>
    public void ShowHtml(string html, string? documentFolder)
    {
        _pdf = null;
        _fileUrl = null;
        _html = html;
        _documentFolder = documentFolder;
        Apply();
    }

    public void ShowMessage(string text) => ShowHtml($"<p id=\"empty\">{WebUtility.HtmlEncode(text)}</p>", null);

    /// <summary>Shows a PDF that is inside <see cref="PdfFolder"/>.</summary>
    public void ShowPdf(string pdfPath)
    {
        _fileUrl = null;
        _pdf = pdfPath;
        Apply();
    }

    /// <summary>
    /// Runs an HTML page of the user (a slide deck) with its scripts, styles, fonts and images,
    /// which are served from its folder. Showing the same page again reloads it; the page keeps
    /// its place through the URL fragment (#3 for the third slide).
    /// </summary>
    public void ShowFile(string path) => ShowPage(UrlOf(path), Path.GetDirectoryName(path));

    /// <summary>
    /// Runs a page of the app or of the user by URL; relative files it asks for (through the
    /// document host) come from <paramref name="resourceFolder"/>.
    /// </summary>
    public void ShowPage(string url, string? resourceFolder)
    {
        _pdf = null;
        _documentFolder = resourceFolder;
        _reloadFile = url == _fileUrl;
        _fileUrl = url;
        Apply();
    }

    /// <summary>The page asked to go to a slide (the presenter view's thumbnails).</summary>
    public event Action<int>? SlideRequested;

    /// <summary>Runs JavaScript in the page; null when the browser is not up or the page refused.</summary>
    public async Task<string?> RunScriptAsync(string script)
    {
        if (!_ready || _disposed || _web.CoreWebView2 is not { } core) return null;
        try { return await core.ExecuteScriptAsync(script); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Calls a DevTools protocol method on the page (screenshots, screen emulation); null when it failed.</summary>
    public async Task<string?> DevToolsAsync(string method, string parametersJson)
    {
        if (!_ready || _disposed || _web.CoreWebView2 is not { } core) return null;
        try { return await core.CallDevToolsProtocolMethodAsync(method, parametersJson); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return null;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        try
        {
            _environment = await WebViewEnvironment.GetAsync();
            await _web.EnsureCoreWebView2Async(_environment);
            if (_disposed) return; // closed while the browser was starting
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping("hb.assets",
                Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(PdfHost, PdfFolder, CoreWebView2HostResourceAccessKind.Allow);
            // Images and links of the document are served from its folder by hand: a folder
            // mapping changed after the page has loaded is not seen by that page.
            core.AddWebResourceRequestedFilter($"https://{DocumentHost}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnDocumentResourceRequested;
            core.WebMessageReceived += OnWebMessage;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                OpenInBrowser(args.Uri);
            };
            _ready = true;
            Apply();
        }
        catch (Exception ex)
        {
            Content = new TextBlock
            {
                Text = "The preview could not start: " + ex.Message,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(16),
            };
            _readyTask.TrySetResult();
        }
    }

    private void Apply()
    {
        // A view that was disposed (its window closed, its workspace stopped) can still be asked
        // to show something by work that was already under way, e.g. a compile that finishes.
        if (!_ready || _disposed || _web.CoreWebView2 is not { } core) return;

        var wanted = _pdf != null ? Page.Pdf : _fileUrl != null ? Page.File : Page.Html;
        if (wanted == Page.File)
        {
            if (_page != Page.File || _shownUrl != _fileUrl)
            {
                if (_loadingPage != Page.File || _loadingUrl != _fileUrl)
                {
                    _loadingPage = Page.File;
                    _loadingUrl = _fileUrl;
                    core.Navigate(_fileUrl!);
                }
                _reloadFile = false;
            }
            else if (_reloadFile)
            {
                _reloadFile = false;
                core.Reload();
            }
            return;
        }

        if (_page != wanted)
        {
            // The content is posted when the page has loaded.
            if (_loadingPage != wanted)
            {
                _loadingPage = wanted;
                _loadingUrl = null;
                core.Navigate(wanted == Page.Pdf ? PdfPage : HtmlPage);
            }
            return;
        }

        if (_pdf != null)
            core.PostWebMessageAsJson(JsonSerializer.Serialize(
                new { pdf = $"https://{PdfHost}/{Uri.EscapeDataString(Path.GetFileName(_pdf))}" }));
        else
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { html = _html }));
    }

    /// <summary>The page sends the text the user selected with the mouse, to be copied, or a slide to go to.</summary>
    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            var root = message.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type)) return;
            switch (type.GetString())
            {
                case "copy" when root.TryGetProperty("text", out var text):
                    SelectToCopy.TryCopy(text.GetString() ?? "");
                    break;
                case "slide" when root.TryGetProperty("index", out var index) && index.TryGetInt32(out var n):
                    SlideRequested?.Invoke(n);
                    break;
            }
        }
        catch (JsonException) { }
    }

    /// <summary>Answers a request for <c>https://hb.docs/…</c> with the file of that name in the document folder.</summary>
    private void OnDocumentResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_environment == null) return;
        var path = ResolveDocumentFile(e.Request.Uri);
        if (path == null)
        {
            e.Response = _environment.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");
            return;
        }
        try
        {
            // The whole file is read now: the stream is consumed after this handler returns, and a
            // file the user is replacing must not be held open meanwhile.
            // The presenter page (on the app's host) reads the deck to list its slides: allow that origin.
            var stream = new MemoryStream(File.ReadAllBytes(path));
            e.Response = _environment.CreateWebResourceResponse(stream, 200, "OK",
                $"Content-Type: {ContentTypeOf(path)}\nCache-Control: no-store\nAccess-Control-Allow-Origin: *");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            e.Response = _environment.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");
        }
    }

    /// <summary>
    /// The preview URL of a file on disk: the whole path in one percent-encoded segment, which
    /// <see cref="ResolveDocumentFile"/> takes back as is (also for ../ and UNC paths).
    /// </summary>
    public static string UrlOf(string path) => $"https://{DocumentHost}/{Uri.EscapeDataString(path)}";

    private string? ResolveDocumentFile(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return null;
        var relative = Uri.UnescapeDataString(parsed.AbsolutePath).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        if (relative.Length == 0) return null;
        try
        {
            string path;
            if (Path.IsPathRooted(relative)) path = Path.GetFullPath(relative);
            else if (_documentFolder != null) path = Path.GetFullPath(Path.Combine(_documentFolder, relative));
            else return null;
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string ContentTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".svg" => "image/svg+xml",
        ".ico" => "image/x-icon",
        ".avif" => "image/avif",
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".ogg" or ".opus" => "audio/ogg",
        ".pdf" => "application/pdf",
        ".css" => "text/css",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".woff2" => "font/woff2",
        ".woff" => "font/woff",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".txt" or ".md" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_loadingPage == Page.None) return;
        // Only the navigation to the page being loaded counts: the one before it, cut short when
        // the next page was asked for while it was still loading, ends with this event too, and
        // taking that for ours would post the content to a page about to be replaced.
        if (e.NavigationId != _loadingNavigation) return;
        _page = _loadingPage;
        _shownUrl = _page == Page.File ? _loadingUrl : null;
        _loadingPage = Page.None;
        _loadingUrl = null;
        _readyTask.TrySetResult();
        Apply();
    }

    /// <summary>
    /// The preview only shows its own pages, and the user's page while that is on: web links open
    /// in the default browser instead.
    /// </summary>
    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (e.Uri.StartsWith(HtmlPage, StringComparison.OrdinalIgnoreCase) ||
            e.Uri.StartsWith(PdfPage, StringComparison.OrdinalIgnoreCase))
        {
            RememberIfOurs(e);
            return;
        }
        if ((_loadingPage == Page.File || _page == Page.File) &&
            Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && (uri.Host == DocumentHost || uri.Host == "hb.assets"))
        {
            RememberIfOurs(e);
            return; // the deck or the presenter page, or a move inside it (another slide)
        }
        e.Cancel = true;
        OpenInBrowser(e.Uri);
    }

    /// <summary>Keeps the id of the navigation that loads the page asked for, to tell its completion apart.</summary>
    private void RememberIfOurs(CoreWebView2NavigationStartingEventArgs e)
    {
        // The user's page: any allowed navigation while it is being loaded (the browser may spell
        // its address differently from the one asked for). The app's pages: their own address.
        var expected = _loadingPage switch
        {
            Page.Html => HtmlPage,
            Page.Pdf => PdfPage,
            Page.File => "",
            _ => null,
        };
        if (expected != null && e.Uri.StartsWith(expected, StringComparison.OrdinalIgnoreCase))
            _loadingNavigation = e.NavigationId;
    }

    private static void OpenInBrowser(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || parsed.Host == DocumentHost) return;
        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return;
        try { Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ready = false;
        _readyTask.TrySetResult();
        _web.Dispose();
    }
}

/// <summary>A separate window for the preview, e.g. to keep it on another screen.</summary>
public sealed class PreviewWindow : Window
{
    public PreviewWindow()
    {
        Title = "Preview";
        Width = 900;
        Height = 1000;
        Content = View;
        Closed += (_, _) => View.Dispose();
    }

    public PreviewView View { get; } = new();
}
