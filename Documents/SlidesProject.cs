using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace HB.Documents;

/// <summary>
/// The Slides template: an HTML deck in the workspace folder, designed in Paper (paper.design) and
/// run with the deck runtime and the Paper shaders library that ship with the app.
/// </summary>
public static class SlidesProject
{
    /// <summary>The files a new deck starts from: deck.js, lens.js, paper-shaders.js, fonts and an index.html with sample slides.</summary>
    public static string TemplateFolder { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "slides-template");

    private static readonly string[] DeckExtensions = [".html", ".htm"];

    // A Paper file id is a ULID (26 characters, Crockford base32); a page id follows it in links.
    private static readonly Regex PaperLink = new(
        @"(?:^|[/\s])(?<file>[0-9A-HJKMNP-TV-Z]{26})(?:/(?<page>[A-Za-z0-9_-]+))?(?:/[A-Za-z0-9_-]+)?/?(?:[?#].*)?$",
        RegexOptions.Compiled);

    public static bool IsDeckFile(string path) =>
        DeckExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Puts the template files that are missing into <paramref name="folder"/>; files already there
    /// are never touched. Returns the deck page (index.html), existing or new.
    /// </summary>
    public static string Scaffold(string folder)
    {
        Directory.CreateDirectory(folder);
        CopyMissing(new DirectoryInfo(TemplateFolder), folder);
        return Path.Combine(folder, "index.html");
    }

    private static void CopyMissing(DirectoryInfo source, string target)
    {
        if (!source.Exists) throw new DirectoryNotFoundException("The slides template is missing from the installation: " + source.FullName);
        Directory.CreateDirectory(target);
        foreach (var file in source.EnumerateFiles())
        {
            var destination = Path.Combine(target, file.Name);
            if (!File.Exists(destination)) file.CopyTo(destination);
        }
        foreach (var folder in source.EnumerateDirectories())
            CopyMissing(folder, Path.Combine(target, folder.Name));
    }

    /// <summary>True when the folder has no HTML page yet, so a new workspace gets the template files.</summary>
    public static bool NeedsScaffold(string folder)
    {
        try
        {
            return !Directory.EnumerateFiles(folder).Any(IsDeckFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The deck page of a workspace: the HTML file being edited, else the one remembered, else
    /// index.html, else the first HTML file of the folder.
    /// </summary>
    public static string? FindDeck(Workspace workspace, string? openFile)
    {
        if (openFile != null && IsDeckFile(openFile) && File.Exists(openFile)) return openFile;
        var remembered = workspace.Options.SlidesDeckFile;
        if (remembered != null && File.Exists(remembered)) return remembered;
        var index = Path.Combine(workspace.Path, "index.html");
        if (File.Exists(index)) return index;
        try
        {
            return Directory.EnumerateFiles(workspace.Path).Where(IsDeckFile)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---- Paper ----

    /// <summary>
    /// Reads a Paper file id and page id out of a link copied from Paper
    /// (https://app.paper.design/file/ID/PAGE/NODE, paper://file/ID/PAGE) or a bare id.
    /// </summary>
    public static bool TryParsePaperLink(string text, out string fileId, out string? pageId)
    {
        fileId = "";
        pageId = null;
        var match = PaperLink.Match(text.Trim());
        if (!match.Success) return false;
        fileId = match.Groups["file"].Value;
        pageId = match.Groups["page"].Success ? match.Groups["page"].Value : null;
        return true;
    }

    public static string PaperAppUrl(string fileId, string? pageId) =>
        "paper://file/" + fileId + (pageId != null ? "/" + pageId : "");

    public static string PaperWebUrl(string fileId, string? pageId) =>
        "https://app.paper.design/file/" + fileId + (pageId != null ? "/" + pageId : "");

    /// <summary>
    /// Opens the design in the Paper desktop app through its paper:// link; without the app, the
    /// web version opens in the browser instead. Returns false when nothing could be opened.
    /// </summary>
    public static bool OpenInPaper(string fileId, string? pageId, out bool usedBrowser)
    {
        usedBrowser = false;
        if (Start(PaperAppUrl(fileId, pageId))) return true;
        usedBrowser = true;
        return Start(PaperWebUrl(fileId, pageId));
    }

    private static bool Start(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    // ---- Importing the slides with Claude ----

    /// <summary>
    /// What Claude Code is told, in the terminal of the workspace, to bring the artboards of the
    /// Paper file into the deck. One line without quotes, so it travels inside a PowerShell string.
    /// </summary>
    public static string ImportPrompt(string deckPath, string fileId, string? pageId)
    {
        var deck = Path.GetFileName(deckPath);
        var page = pageId != null ? $" and the page id is {pageId}" : "";
        return
            $"Import the slides of the Paper design into the HTML deck {deck} of this folder. The Paper file id is {fileId}{page}. " +
            "Use the Paper MCP tools: open_file or get_basic_info with that fileId lists the artboards; sort them by worldY then worldX " +
            "(top to bottom, left to right); every artboard is one slide of 1920x1080. For each artboard call get_jsx with includeNodeIds " +
            "false, and get_fill_image for image fills, saving the images under assets/ in the deck folder. " +
            $"In {deck}, inside the div with id stage, write one section element with class slide per artboard, in that order, each " +
            "preceded by the comment <!-- paper: ARTBOARD NAME -->. Convert the JSX to plain HTML with inline styles (className becomes " +
            "class, style objects become style attributes with px units, self-closing tags are closed), keeping text, fonts, colours, sizes " +
            "and positions exact, with absolute positioning inside the 1920x1080 section where the layout needs it. A section whose paper " +
            "comment names an artboard of the file is replaced by the new version; sections for artboards that no longer exist and sections " +
            "without a paper comment are kept. A background made with Paper shaders in the design becomes an element with data-shader and " +
            "data-shader-params, as documented at the top of deck.js (same parameters as the React components, colours as CSS strings). " +
            "Do not edit deck.js, lens.js, paper-shaders.js or fonts.js, and keep the script tags at the end of the body as they are. " +
            "When done, list the slides you wrote and anything you could not convert.";
    }

    /// <summary>The PowerShell line that starts Claude Code with the prompt; the prompt has no quotes to escape.</summary>
    public static string ClaudeCommand(string prompt) => "claude '" + prompt.Replace("'", "''") + "'";
}
