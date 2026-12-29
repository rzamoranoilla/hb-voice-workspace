using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace HB.Documents;

/// <summary>
/// The Website template: the HTML, CSS and JavaScript files of a site in the workspace folder,
/// run in the preview from that folder. A folder without a page starts from the files in
/// <see cref="TemplateFolder"/>.
/// </summary>
public static class WebsiteProject
{
    /// <summary>The files a new site starts from: index.html, styles.css and script.js.</summary>
    public static string TemplateFolder { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "website-template");

    private static readonly string[] PageExtensions = [".html", ".htm"];

    /// <summary>Folders of installed packages and build output: not pages of the site, and far too many files to watch for.</summary>
    private static readonly string[] SkippedFolders = ["node_modules", "dist", "build", ".git"];

    public static bool IsPageFile(string path) =>
        PageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Puts the starter files that are missing into <paramref name="folder"/>; files already there
    /// are never touched. Returns the home page (index.html), existing or new.
    /// </summary>
    public static string Scaffold(string folder)
    {
        Directory.CreateDirectory(folder);
        var source = new DirectoryInfo(TemplateFolder);
        if (!source.Exists) throw new DirectoryNotFoundException("The website template is missing from the installation: " + source.FullName);
        foreach (var file in source.EnumerateFiles())
        {
            var destination = Path.Combine(folder, file.Name);
            if (!File.Exists(destination)) file.CopyTo(destination);
        }
        return Path.Combine(folder, "index.html");
    }

    /// <summary>True when the folder has no HTML page yet, so a new workspace gets the starter files.</summary>
    public static bool NeedsScaffold(string folder)
    {
        try
        {
            return !Directory.EnumerateFiles(folder).Any(IsPageFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The page to show for a workspace: the HTML file being edited, else the page remembered,
    /// else index.html, else the first HTML file of the folder (or of its first level of subfolders).
    /// </summary>
    public static string? FindPage(Workspace workspace, string? openFile)
    {
        if (openFile != null && IsPageFile(openFile) && File.Exists(openFile)) return openFile;
        var remembered = workspace.Options.WebsitePageFile;
        if (remembered != null && File.Exists(remembered)) return remembered;
        var index = Path.Combine(workspace.Path, "index.html");
        if (File.Exists(index)) return index;
        try
        {
            var inRoot = Directory.EnumerateFiles(workspace.Path).Where(IsPageFile)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (inRoot != null) return inRoot;
            // A site made by a generator keeps its pages in a folder such as public/ or src/.
            return Directory.EnumerateDirectories(workspace.Path)
                .Where(d => !SkippedFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase) && !Path.GetFileName(d).StartsWith('.'))
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .SelectMany(d => Directory.EnumerateFiles(d).Where(IsPageFile).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A new .html file starts as a small page that uses the site's stylesheet and script when they exist beside it.</summary>
    public static string NewPageContent(string path)
    {
        if (!IsPageFile(path)) return "";
        var folder = Path.GetDirectoryName(path) ?? "";
        var title = Path.GetFileNameWithoutExtension(path);
        if (title.Length > 0) title = char.ToUpperInvariant(title[0]) + title[1..].Replace('-', ' ').Replace('_', ' ');
        var stylesheet = File.Exists(Path.Combine(folder, "styles.css")) ? "  <link rel=\"stylesheet\" href=\"styles.css\">\r\n" : "";
        var script = File.Exists(Path.Combine(folder, "script.js")) ? "  <script src=\"script.js\"></script>\r\n" : "";
        return
            "<!DOCTYPE html>\r\n<html lang=\"en\">\r\n<head>\r\n  <meta charset=\"utf-8\">\r\n" +
            "  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\r\n" +
            $"  <title>{System.Net.WebUtility.HtmlEncode(title)}</title>\r\n{stylesheet}</head>\r\n<body>\r\n" +
            $"  <main class=\"section\">\r\n    <h1>{System.Net.WebUtility.HtmlEncode(title)}</h1>\r\n    <p>Start writing here.</p>\r\n  </main>\r\n" +
            $"{script}</body>\r\n</html>\r\n";
    }

    /// <summary>Opens the page in the default browser, straight from its file. Returns false when nothing could be opened.</summary>
    public static bool OpenInBrowser(string page)
    {
        try
        {
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
