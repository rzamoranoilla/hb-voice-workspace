using System.IO;
using System.Text;
using HB.Automation;

namespace HB.Claude;

/// <summary>
/// The rule file HB writes into every workspace folder, <c>.claude/rules/hb-workspace.md</c>, so
/// that Claude Code started in the folder knows it runs inside HB, what the user does here and
/// what it can ask the app to do (the <c>hb</c> command, Chrome for acting on websites).
/// The file is HB's own: it is written again when the app or the workspace kind changes, so the
/// user's rules belong in other files.
/// </summary>
public static class HbContext
{
    public const string RelativePath = ".claude/rules/hb-workspace.md";
    public const string NotesFile = "hb-web-notes.md";

    private const string Marker = "<!-- Written by HB Voice Workspace ";

    /// <summary>True for the file HB writes, so the library and the user can tell it from their own rules.</summary>
    public static bool IsOwn(string relativePath) =>
        relativePath.Replace('\\', '/').Equals(RelativePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Writes the rule for the workspace when it is missing or was written by another version of
    /// HB or for another kind of workspace. Returns true when the file was written.
    /// </summary>
    public static bool Ensure(Workspace workspace)
    {
        var path = Path.Combine(workspace.Path, RelativePath);
        var wanted = Build(workspace);
        try
        {
            if (File.Exists(path))
            {
                var current = File.ReadAllText(path);
                if (current == wanted) return false;
                if (!current.StartsWith(Marker, StringComparison.Ordinal)) return false; // the user's own file: left alone
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, wanted, new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The text of the rule for a workspace of this kind.</summary>
    public static string Build(Workspace workspace)
    {
        var kind = WorkspaceTemplate.All.FirstOrDefault(t => t.Id == workspace.Options.Template)?.Name ?? "Default";
        var transcript = workspace.Name + ".md";
        var s = new StringBuilder();
        s.Append(Marker).Append(HbServer.AppVersion).Append(" for a ").Append(kind).Append(" workspace. HB writes it again when it is updated: ")
         .Append("keep your own rules in other files of .claude/rules/ or in CLAUDE.md. -->\n");
        s.Append("# This folder is a workspace of HB Voice Workspace\n\n");
        s.Append("You are running in a PowerShell terminal inside **HB Voice Workspace** (HB), a Windows desktop program the user works in. ")
         .Append("HB shows, side by side, a list of workspaces (folders), the work area of the selected one, and a transcriber that turns the user's ")
         .Append("speech into text. The user opened this folder as a **").Append(kind).Append(" workspace**; the terminal you run in belongs to it.\n\n");

        s.Append("## What the user does here\n\n");
        s.Append("- The user often dictates instead of typing: a request may read like speech, with misheard words. Ask when a word makes no sense.\n");
        s.Append("- Dictations are saved to `").Append(transcript).Append("` in this folder, one entry per utterance with its time. ")
         .Append("When the user refers to what they said or dictated, read that file. Do not rewrite it.\n");
        s.Append("- The user's spoken notes about this folder (what it is for, what to remember: an experiment, its settings) are in `")
         .Append(Workspace.NotesFileName).Append("`, dictated with the Note button. Read it at the start when it exists; it says what the folder is about. ")
         .Append("Do not rewrite it either; add to it only when asked.\n");
        s.Append(KindNotes(workspace));
        s.Append('\n');

        s.Append("## What HB can do for you: the `hb` command\n\n");
        s.Append("The terminal has an `hb` command that talks to the running HB (it is on the PATH; `hb help` lists it):\n\n");
        s.Append("- `hb open <url or file>` shows a web page, or a file of this folder, in HB's own browser window, where the user reads and scrolls it. ")
         .Append("Files: HTML, PDF, images, text, and Markdown (rendered). Relative paths are taken from the current directory.\n");
        s.Append("- `hb say \"<text>\"` reads a short text aloud with the user's chosen voice.\n");
        s.Append("- `hb status` prints the workspace this terminal belongs to and HB's version.\n\n");
        s.Append("Use `hb open` whenever something is worth the user's eyes rather than a description: a page you found while searching the web, ")
         .Append("documentation, a PDF, a picture or a report you produced, a rendered Markdown file. Say in one line what you opened and why. ")
         .Append("Downloads made in that window are saved into this folder. The window keeps the user's logins between runs, ")
         .Append("but it is for looking: you cannot click or type in it.\n\n");

        s.Append("## Acting on websites: logins, forms, clicks (web apps such as Onshape)\n\n");
        s.Append("- To act on a website (log in, fill forms, click through an app, export a file), use Claude Code's Chrome integration: ")
         .Append("start the session with `claude --chrome`, or type `/chrome` in a running session. HB's Claude ▾ menu starts it that way. ")
         .Append("It drives the user's own Google Chrome (the Claude in Chrome extension, version 1.0.36 or later, must be installed and signed in ")
         .Append("to the same Claude account), in a tab group of this session, with the sites the user is already signed into. ")
         .Append("There is no second agent in the browser: you are the one acting, so everything you learn there stays in this conversation.\n");
        s.Append("- The user handles login pages and CAPTCHAs; ask before anything that changes, sends, buys or deletes something.\n");
        s.Append("- Bring results into this folder: files exported or downloaded from a site, data you read from pages. Tell the user the path, ")
         .Append("and open the result with `hb open` when it is a page, a picture or a document.\n");
        s.Append("- Keep a record in `").Append(NotesFile).Append("` in this folder: for each site, what was asked, what you did, the names and links ")
         .Append("of the things you made or fetched (a model, a document, an export), and what is still to do. Read it at the start of a session ")
         .Append("that touches a website, so that the work goes on from where it stopped even when the previous conversation is gone. ")
         .Append("`claude --continue` reopens the last conversation of this folder (also in the Claude ▾ menu).\n\n");

        s.Append("## Writing for this user\n\n");
        s.Append("- Keep answers short and concrete; the user reads them in a narrow terminal next to the transcriber.\n");
        s.Append("- Give paths of files you created, so the user can find them in HB's file browser or Explorer.\n");
        return s.ToString();
    }

    private static string KindNotes(Workspace workspace) => workspace.Options.Template switch
    {
        WorkspaceTemplate.MarkdownId =>
            "- The work area is a Markdown editor with a file browser and a live preview of the open file. Files you write or change here " +
            "appear in the editor and the preview at once; the file open in the editor is reloaded when you change it.\n",
        WorkspaceTemplate.LatexId =>
            "- The work area is a LaTeX editor with a file browser and the compiled PDF (MiKTeX, `latexmk`). The main .tex file is compiled " +
            "automatically after each change, so edits you make to any .tex, .bib or image file of the document rebuild the PDF. Compilation " +
            "errors show under the editor; the PDF is in a `.latex-build` folder (do not edit it).\n",
        WorkspaceTemplate.SlidesId =>
            "- The work area is the editor of an HTML slide deck (`index.html` with `<section class=\"slide\">` elements at 1920×1080 inside " +
            "`<div id=\"stage\">`, run by `deck.js`, with shader backgrounds through `data-shader` attributes) and the running deck under it, " +
            "reloaded after each change. The deck is designed in Paper (paper.design); the Paper ▾ button imports its artboards. Do not edit " +
            "deck.js, lens.js, paper-shaders.js or fonts.js. The PDF button over the preview exports the deck; Present ▶ runs it full screen.\n",
        WorkspaceTemplate.WebsiteId =>
            "- The work area is the editor of a website (HTML, CSS, JavaScript) with the site running under it, reloaded after each saved " +
            "change, at full, laptop, tablet or phone width. The page shown is the HTML file open in the editor, or the last page shown " +
            "while a stylesheet or script is open. Files you write here show in the preview at once; changes under node_modules are ignored.\n",
        WorkspaceTemplate.CadId =>
            "- The work area is the editor of parametric CAD models written in **OpenSCAD** (`.scad` files, millimetres, Z up) with the " +
            "model turning in 3D under it, rebuilt after each saved change (OpenSCAD is installed; HB runs `openscad -o .cad-build\\<name>.stl`; " +
            "errors show under the editor, warnings in the status line). The models are for 3D printing and for cases and devices: write " +
            "them parametric (named parameters at the top, `$fn` for smoothness, print tolerances such as 0.2–0.3 mm of play), and keep " +
            "the walls, floors and lips printable. `main.scad` is the main model; the Model ▾ button exports it as STL, 3MF, OBJ or OFF " +
            "into the folder (OpenSCAD cannot write STEP; for Onshape, import the STL or 3MF, or rebuild the part there). Never edit " +
            "the `.cad-build` folder. An STL or OBJ clicked in the file browser is shown in the viewer too.\n" +
            "- **OpenGL**: `view_opengl.py` in the folder is a native OpenGL viewer (Python, pyglet, numpy; GLSL 3.30 shaders with " +
            "lighting and triplanar textures) that the Run ▾ button starts with the compiled mesh: `py view_opengl.py .cad-build\\main.stl`. " +
            "When the user asks for renders, materials, textures, animations or any OpenGL program for a model, start from that script or " +
            "write a new one beside it, and run it with `py` (the Python launcher; `python` alone is the Store alias and does not work). " +
            "`--snapshot out.png` renders one frame to a file: use it to check your work and show the result with `hb open out.png`. " +
            "Its libraries are installed with `py -m pip install pyglet numpy` (also in the Run ▾ menu).\n",
        WorkspaceTemplate.SshId =>
            "- The work area is a set of PowerShell terminals; this workspace also has a connection bar to log in to another device over " +
            "SSH, and an SFTP window to move files to and from it.\n",
        _ =>
            "- The work area is a set of PowerShell terminals opened in this folder (tabs over the terminal).\n",
    };
}
