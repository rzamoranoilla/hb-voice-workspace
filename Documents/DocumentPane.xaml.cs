using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.Win32;

namespace HB.Documents;

/// <summary>
/// The Markdown, LaTeX and Slides templates: a file browser that can be minimized, a text editor
/// and the output (rendered markdown, the compiled PDF or the running slide deck), which can also
/// live in its own window. Edits are saved automatically and the output follows them.
/// </summary>
public partial class DocumentPane : UserControl
{
    private static readonly string[] MarkdownExtensions = [".md", ".markdown", ".mdown", ".txt"];
    private static readonly string[] LatexExtensions = [".tex", ".bib", ".sty", ".cls", ".bst", ".txt"];
    private static readonly string[] SlidesExtensions = [".html", ".htm", ".css", ".js", ".json"]; // not .md: the transcript must not reload the deck
    private static readonly string[] WebsiteExtensions = [".html", ".htm", ".css", ".js", ".mjs", ".ts", ".json", ".xml", ".txt"];
    private static readonly string[] CadExtensions = [".scad", ".py", ".dxf", ".csv", ".json", ".txt"]; // meshes are shown, not edited

    /// <summary>What the editor is for; decided by the workspace's template.</summary>
    private enum Mode { Markdown, Latex, Slides, Website, Cad }
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg", ".ico", ".avif"];
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().UseAdvancedExtensions().Use<DisplayMathExtension>().Build();

    private const string NewLatexDocument =
        "\\documentclass{article}\r\n\\usepackage[utf8]{inputenc}\r\n\r\n\\title{Title}\r\n\\author{}\r\n\r\n" +
        "\\begin{document}\r\n\\maketitle\r\n\r\nStart writing here.\r\n\r\n\\end{document}\r\n";

    private enum FileKind { Folder, Document, Image, Pdf, Model, Other }

    private sealed record FileNode(string Path, FileKind Kind);

    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private readonly DispatcherTimer _renderTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private Workspace? _workspace;
    private string? _file;
    private bool _dirty;
    private bool _loadingFile;
    private bool _stopped;

    private PreviewWindow? _window;
    private Action<PreviewView>? _output; // replays the current output on whichever view shows it
    private Action<PreviewView>? _documentOutput; // the document's own output, to come back to after showing another file
    private bool _compiling;
    private bool _compileAgain;
    private string? _shownPdf;
    private string? _shownOtherPdf;

    /// <summary>Raised when something the workspace remembers changed (open file, browser minimized).</summary>
    public event Action? StateChanged;

    /// <summary>Raised when the user asks to open or close the terminal that the main window shows under the transcriber.</summary>
    public event Action? TerminalToggleRequested;

    /// <summary>Raised with a command line to run in that terminal (opening it first), e.g. Claude importing slides.</summary>
    public event Action<string>? TerminalCommandRequested;

    /// <summary>Keeps the terminal button in step with whether the terminal is shown.</summary>
    public void SetTerminalOpen(bool open) =>
        TerminalButton.Content = open ? "Close PowerShell" : "PowerShell";

    /// <summary>Raised by the Note button: the main window records a spoken note about the folder, or stops it.</summary>
    public event Action? NoteRequested;

    private void Note_Click(object sender, RoutedEventArgs e) => NoteRequested?.Invoke();

    /// <summary>Shows on the Note button whether a note is being recorded.</summary>
    public void SetNoteRecording(bool recording) => NoteButton.Content = recording ? "⏹ Stop note" : "🎙 Note";

    /// <summary>Completes when the preview's browser engine is ready to show output.</summary>
    public Task WhenReadyAsync() => (_window?.View ?? DockedPreview).Ready;

    /// <summary>
    /// A stopped workspace keeps its files on view but uses no resources: the editor is read-only,
    /// nothing is rendered or compiled, and the separate preview window is closed.
    /// </summary>
    public void SetStopped(bool stopped)
    {
        if (_stopped == stopped) return;
        _stopped = stopped;
        Editor.IsReadOnly = stopped;
        NewFileButton.IsEnabled = CompileButton.IsEnabled = PopOutButton.IsEnabled = TerminalButton.IsEnabled =
            PresentButton.IsEnabled = PdfButton.IsEnabled = ReloadButton.IsEnabled = ModelButton.IsEnabled = RunButton.IsEnabled = !stopped;
        if (stopped)
        {
            FlushSave();
            ClosePreviewWindow();
            StatusText.Text = "Stopped";
            Present(view => view.ShowMessage(
                "This workspace is stopped: its files are kept and shown here, but nothing is rendered. " +
                "Press ▶ Start to start it again."));
        }
        else
        {
            StatusText.Text = "";
            RefreshOutput();
        }
    }

    public DocumentPane()
    {
        InitializeComponent();
        _saveTimer.Tick += (_, _) =>
        {
            FlushSave();
            if (!IsMarkdownFile) RefreshOutput(); // markdown is rendered as you type
        };
        _renderTimer.Tick += (_, _) => RenderMarkdown();
        _quietTimer.Tick += (_, _) => OnQuiet();
        _treeTimer.Tick += (_, _) =>
        {
            _treeTimer.Stop();
            RefreshTree();
        };
        _presenterTimer.Tick += async (_, _) => await FollowPresentationAsync();
        DockedPreview.SlideRequested += GoToSlide;
        UpdatePreviewPlacement();
        SetTerminalOpen(false);
    }

    private bool IsLatex => _workspace?.IsLatex == true;
    private bool IsSlides => _workspace?.IsSlides == true;
    private bool IsWebsite => _workspace?.IsWebsite == true;
    private bool IsCad => _workspace?.IsCad == true;
    private Mode CurrentMode => IsCad ? Mode.Cad : IsWebsite ? Mode.Website : IsSlides ? Mode.Slides : IsLatex ? Mode.Latex : Mode.Markdown;

    /// <summary>The templates whose output is a running page: the code and the preview can each be hidden.</summary>
    private bool HasPage => IsSlides || IsWebsite || IsCad;

    /// <summary>The files that are edited here and whose change on disk rebuilds the output.</summary>
    private string[] DocumentExtensions => CurrentMode switch
    {
        Mode.Cad => CadExtensions,
        Mode.Website => WebsiteExtensions,
        Mode.Slides => SlidesExtensions,
        Mode.Latex => LatexExtensions,
        _ => MarkdownExtensions,
    };

    /// <summary>
    /// Text files that open in the editor in every kind of workspace (notes, scripts, code), on
    /// top of the kind's own files: a note in a LaTeX folder is edited here, not in another program.
    /// </summary>
    private static readonly string[] EditableExtensions =
    [
        ".md", ".markdown", ".mdown", ".txt", ".tex", ".bib", ".sty", ".cls", ".bst", ".html", ".htm", ".css", ".js", ".mjs", ".ts",
        ".json", ".xml", ".csv", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".log", ".py", ".ps1", ".sh", ".bat", ".cmd", ".r", ".m", ".jl",
    ];

    private static readonly string[] MarkdownOnlyExtensions = [".md", ".markdown", ".mdown"];

    /// <summary>The open file is Markdown: it is rendered as it is typed, whatever the workspace kind.</summary>
    private bool IsMarkdownFile => _file != null && MarkdownOnlyExtensions.Contains(Path.GetExtension(_file), StringComparer.OrdinalIgnoreCase);

    private static bool HasExtension(string? file, params string[] extensions) =>
        file != null && extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Builds the output of the open file. The file's type comes first: Markdown is rendered and a
    /// .tex file compiled in any workspace; a page runs in a Slides or Website workspace as the deck
    /// or the site, elsewhere on its own. Other files leave the output to the workspace kind.
    /// </summary>
    private void RefreshOutput()
    {
        if (IsMarkdownFile) { RenderMarkdown(); return; }
        if (HasExtension(_file, ".tex")) { Compile(); return; }
        if (HasExtension(_file, ".scad")) { ShowModel(); return; }
        if (HasExtension(_file, ".html", ".htm") && CurrentMode is Mode.Markdown or Mode.Latex)
        {
            var page = _file!;
            Present(view => view.ShowFile(page));
            return;
        }
        switch (CurrentMode)
        {
            case Mode.Latex: Compile(); break;
            case Mode.Slides: ShowDeck(); break;
            case Mode.Website: ShowSite(); break;
            case Mode.Cad: ShowModel(); break;
            default:
                if (_file == null || HasExtension(_file, MarkdownExtensions)) RenderMarkdown();
                else ShowPlainText();
                break;
        }
    }

    /// <summary>A script or data file in a Markdown workspace: shown as it is, since there is nothing to build from it.</summary>
    private void ShowPlainText()
    {
        if (_stopped) return;
        var html = "<pre>" + WebUtility.HtmlEncode(Editor.Text) + "</pre>";
        Present(view => view.ShowHtml(html, _file == null ? null : Path.GetDirectoryName(_file)));
    }

    /// <summary>Shows the editor for a workspace, reopening the file it had open.</summary>
    public void Show(Workspace workspace)
    {
        if (_workspace != workspace)
        {
            FlushSave();
            ClosePresentation();
            _workspace = workspace;
            _output = _documentOutput = null;
            CompileButton.Visibility = IsLatex || IsCad ? Visibility.Visible : Visibility.Collapsed;
            CompileButton.Content = IsCad ? "Render" : "Compile";
            CompileButton.ToolTip = IsCad ? "Build the model now (it is also rebuilt automatically after each change)"
                                          : "Build the PDF now (it is also built automatically after each change)";
            ModelButton.Visibility = RunButton.Visibility = IsCad ? Visibility.Visible : Visibility.Collapsed;
            PaperButton.Visibility = PresentButton.Visibility = PdfButton.Visibility = IsSlides ? Visibility.Visible : Visibility.Collapsed;
            SiteButton.Visibility = ReloadButton.Visibility = WidthBox.Visibility = BrowserButton.Visibility =
                IsWebsite ? Visibility.Visible : Visibility.Collapsed;
            PageText.Visibility = IsWebsite || IsCad ? Visibility.Visible : Visibility.Collapsed;
            CodeToggleButton.Visibility = PreviewToggleButton.Visibility = PreviewBar.Visibility =
                HasPage ? Visibility.Visible : Visibility.Collapsed;
            PageText.Text = "";
            SelectPreviewWidth(IsWebsite ? workspace.Options.WebsitePreviewWidth : 0);
            UpdateCodeVisibility();
            UpdatePreviewPlacement();
            BuildTree();
            var file = workspace.Options.DocumentFile;
            if (file == null || !File.Exists(file))
                file = IsSlides ? SlidesProject.FindDeck(workspace, null)   // a deck opens on its page
                     : IsWebsite ? WebsiteProject.FindPage(workspace, null) // a site on its home page
                     : IsCad ? CadProject.FindModel(workspace, null)        // a design on its main model
                     : null;
            OpenFile(file);
            StartWatching(workspace.Path);
        }
        UpdateBrowserVisibility();
    }

    /// <summary>Called when another kind of workspace takes the column.</summary>
    public void Leave()
    {
        FlushSave();
        StopWatching();
        ClosePresentation();
        _workspace = null;
    }

    /// <summary>Writes pending edits to disk now instead of waiting for the auto-save.</summary>
    public void FlushSave()
    {
        _saveTimer.Stop();
        if (!_dirty || _file == null) return;
        try
        {
            File.WriteAllText(_file, Editor.Text, new UTF8Encoding(false));
            _savedText = Editor.Text;
            _dirty = false;
            StatusText.Text = $"Saved {DateTime.Now:T}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Not saved: " + ex.Message;
        }
    }

    /// <summary>Reads the file again when something else (the transcriber) wrote to the file being edited.</summary>
    public void ReloadIfOpen(string path)
    {
        if (_file == null || !string.Equals(_file, path, StringComparison.OrdinalIgnoreCase)) return;
        LoadText(_file);
        Editor.CaretIndex = Editor.Text.Length;
        Editor.ScrollToEnd();
    }

    /// <summary>Closes the separate preview and presentation windows, if any, when the app window goes away.</summary>
    public void ClosePreviewWindow()
    {
        _window?.Close();
        ClosePresentation();
    }

    // ---- Files ----

    private void OpenFile(string? path)
    {
        FlushSave();
        if (_outsideEditing) HideOutsideBanner();
        _file = path;
        if (path != null && !LoadText(path)) _file = null;
        if (_file == null) LoadText(null);

        Editor.IsEnabled = _file != null;
        NoFileHint.Visibility = _file == null && !CodeHidden ? Visibility.Visible : Visibility.Collapsed;
        FileNameText.Text = _file == null ? "No file selected" : DisplayName(_file);
        FileNameText.ToolTip = _file;
        ErrorBox.Visibility = Visibility.Collapsed;
        if (_window != null) _window.Title = "Preview — " + FileNameText.Text;

        if (_workspace != null && _workspace.Options.DocumentFile != _file)
        {
            _workspace.Options.DocumentFile = _file;
            StateChanged?.Invoke();
        }

        RefreshOutput();
    }

    private bool LoadText(string? path)
    {
        _loadingFile = true;
        try
        {
            Editor.Text = path == null ? "" : File.ReadAllText(path);
            _savedText = Editor.Text;
            _dirty = false;
            StatusText.Text = "";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Could not open the file: " + ex.Message;
            return false;
        }
        finally
        {
            _loadingFile = false;
        }
    }

    private string DisplayName(string file)
    {
        if (_workspace == null) return file;
        var relative = Path.GetRelativePath(_workspace.Path, file);
        return relative.StartsWith("..") ? file : relative;
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (FindBar.Visibility == Visibility.Visible) UpdateFindCount();
        if (_loadingFile) return;
        _dirty = true;
        StatusText.Text = "Editing…";
        _saveTimer.Stop();
        _saveTimer.Start();
        if (IsMarkdownFile || (CurrentMode == Mode.Markdown && !HasExtension(_file, ".tex", ".html", ".htm")))
        {
            _renderTimer.Stop();
            _renderTimer.Start();
        }
    }

    private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FlushSave();
            if (!IsMarkdownFile) RefreshOutput();
            e.Handled = true;
        }
        else if (e.Key == Key.F3 && FindBox.Text.Length > 0)
        {
            Find(backwards: Keyboard.Modifiers == ModifierKeys.Shift);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && FindBar.Visibility == Visibility.Visible)
        {
            CloseFind();
            e.Handled = true;
        }
    }

    // ---- Ctrl+F: find in the editor, filter the file browser ----

    /// <summary>Opens the file filter when the focus is in the file browser, else the editor's find bar.</summary>
    public void ShowFindFor(Visual? focused)
    {
        if (focused != null && BrowserPanel.IsVisible && BrowserPanel.IsAncestorOf(focused)) ShowFileFilter();
        else if (_file != null) ShowFind();
        else ShowFileFilter();
    }

    private FindHighlighter? _highlighter;
    private Brush? _editorSelectionBrush;
    private double _editorSelectionOpacity;

    private void ShowFind()
    {
        if (FindBar.Visibility != Visibility.Visible)
        {
            FindBar.Visibility = Visibility.Visible;
            // Matches are drawn over the text (yellow, the current one orange); the selection of
            // the current match is made orange too, so it reads as one highlight.
            if (_highlighter == null && AdornerLayer.GetAdornerLayer(Editor) is { } layer)
                layer.Add(_highlighter = new FindHighlighter(Editor));
            _editorSelectionBrush = Editor.SelectionBrush;
            _editorSelectionOpacity = Editor.SelectionOpacity;
            Editor.SelectionBrush = FindHighlighter.CurrentBrush;
            Editor.SelectionOpacity = 0.5;
        }
        if (Editor.SelectionLength > 0 && Editor.SelectionLength < 200 && !Editor.SelectedText.Contains('\n'))
            FindBox.Text = Editor.SelectedText;
        FindBox.Focus();
        FindBox.SelectAll();
        UpdateFindCount(Editor.SelectionLength > 0 ? Editor.SelectionStart : null);
    }

    private void CloseFind()
    {
        if (FindBar.Visibility != Visibility.Visible) return;
        FindBar.Visibility = Visibility.Collapsed;
        FindCount.Text = "";
        _highlighter?.Clear();
        Editor.SelectionBrush = _editorSelectionBrush;
        Editor.SelectionOpacity = _editorSelectionOpacity;
        Editor.Focus();
    }

    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFind();
    private void FindNext_Click(object sender, RoutedEventArgs e) => Find();
    private void FindPrevious_Click(object sender, RoutedEventArgs e) => Find(backwards: true);

    /// <summary>Typing searches as you go, from where the last match (or the caret) is.</summary>
    private void FindBox_TextChanged(object sender, TextChangedEventArgs e) => Find(fromSelectionStart: true);

    private void FindBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter or Key.F3:
                Find(backwards: Keyboard.Modifiers == ModifierKeys.Shift);
                break;
            case Key.Escape:
                CloseFind();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Selects the next (or previous) match, wrapping around the document.</summary>
    private void Find(bool backwards = false, bool fromSelectionStart = false)
    {
        var query = FindBox.Text;
        var text = Editor.Text;
        if (query.Length == 0)
        {
            FindCount.Text = "";
            return;
        }
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        int index;
        if (backwards)
        {
            // Matches that end before the current one starts.
            int from = Math.Min(Editor.SelectionStart + query.Length - 2, text.Length - 1);
            index = from >= 0 ? text.LastIndexOf(query, from, comparison) : -1;
            if (index < 0) index = text.LastIndexOf(query, comparison);
        }
        else
        {
            int from = fromSelectionStart ? Editor.SelectionStart : Editor.SelectionStart + Editor.SelectionLength;
            index = from <= text.Length ? text.IndexOf(query, from, comparison) : -1;
            if (index < 0) index = text.IndexOf(query, comparison);
        }
        if (index < 0)
        {
            UpdateFindCount(); // says "No matches" and clears the highlights
            return;
        }
        Editor.Select(index, query.Length);
        Editor.ScrollToLine(Editor.GetLineIndexFromCharacterIndex(index));
        UpdateFindCount(index);
    }

    /// <summary>Counts and highlights the matches: "3 of 12", or "12 matches" when none is selected.</summary>
    private void UpdateFindCount(int? selected = null)
    {
        var query = FindBox.Text;
        if (query.Length == 0 || FindBar.Visibility != Visibility.Visible)
        {
            FindCount.Text = "";
            _highlighter?.Clear();
            return;
        }
        var text = Editor.Text;
        var matches = new List<int>();
        int rank = 0;
        for (int at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); at >= 0 && matches.Count < 10000;
             at = text.IndexOf(query, at + query.Length, StringComparison.OrdinalIgnoreCase))
        {
            matches.Add(at);
            if (at == selected) rank = matches.Count;
        }
        // The selection is the current match only while it still is one (the text may have changed).
        bool current = selected is { } start && rank > 0 && Editor.SelectionStart == start && Editor.SelectionLength == query.Length;
        _highlighter?.Show(matches, query.Length, current ? selected!.Value : -1);
        FindCount.Text = matches.Count == 0 ? "No matches"
            : current ? $"{rank} of {matches.Count}"
            : matches.Count == 1 ? "1 match" : $"{matches.Count} matches";
    }

    private void ShowFileFilter()
    {
        if (_workspace == null) return;
        if (_workspace.Options.DocumentBrowserCollapsed)
        {
            _workspace.Options.DocumentBrowserCollapsed = false;
            UpdateBrowserVisibility();
            StateChanged?.Invoke();
        }
        FileFilterBox.Visibility = Visibility.Visible;
        FileFilterBox.Focus();
        FileFilterBox.SelectAll();
    }

    private void CloseFileFilter()
    {
        FileFilterBox.Visibility = Visibility.Collapsed;
        if (FileFilterBox.Text.Length > 0) FileFilterBox.Text = ""; // rebuilds the tree
        FileTree.Focus();
    }

    private void FileFilter_TextChanged(object sender, TextChangedEventArgs e) => BuildTree();

    private void FileFilter_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                CloseFileFilter();
                break;
            case Key.Enter or Key.Down:
                if (FirstFile(FileTree.Items) is { } first)
                {
                    first.IsSelected = true; // opens it
                    if (e.Key == Key.Down) first.Focus();
                }
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private static TreeViewItem? FirstFile(ItemCollection items)
    {
        foreach (var entry in items)
        {
            if (entry is not TreeViewItem { Tag: FileNode node } item) continue;
            if (node.Kind != FileKind.Folder) return item;
            if (FirstFile(item.Items) is { } inner) return inner;
        }
        return null;
    }

    private void NewFile_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace == null) return;
        var dialog = new SaveFileDialog
        {
            Title = "New file",
            InitialDirectory = _workspace.Path,
            Filter = CurrentMode switch
            {
                Mode.Latex => "LaTeX (*.tex)|*.tex|Markdown note (*.md)|*.md|All files|*.*",
                Mode.Slides => "Slide deck (*.html)|*.html|Stylesheet (*.css)|*.css|Script (*.js)|*.js|Markdown note (*.md)|*.md|All files|*.*",
                Mode.Website => "Web page (*.html)|*.html|Stylesheet (*.css)|*.css|Script (*.js)|*.js|Markdown note (*.md)|*.md|All files|*.*",
                Mode.Cad => "OpenSCAD model (*.scad)|*.scad|Python script (*.py)|*.py|Markdown note (*.md)|*.md|All files|*.*",
                _ => "Markdown (*.md)|*.md|All files|*.*",
            },
            DefaultExt = CurrentMode switch { Mode.Latex => ".tex", Mode.Slides or Mode.Website => ".html", Mode.Cad => ".scad", _ => ".md" },
            FileName = CurrentMode switch { Mode.Latex => "main.tex", Mode.Slides => "deck.html", Mode.Website => "page.html", Mode.Cad => "part.scad", _ => "notes.md" },
            OverwritePrompt = false, // an existing file is opened, never emptied
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            if (!File.Exists(dialog.FileName)) File.WriteAllText(dialog.FileName, NewFileContent(dialog.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Could not create the file: " + ex.Message;
            return;
        }
        BuildTree();
        OpenFile(dialog.FileName);
    }

    private void OpenOther_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open a file",
            Filter = CurrentMode switch
            {
                Mode.Latex => "LaTeX files|*.tex;*.bib;*.sty;*.cls;*.bst|Markdown and text|*.md;*.markdown;*.txt|All files|*.*",
                Mode.Slides => "Deck files|*.html;*.htm;*.css;*.js;*.json|Markdown and text|*.md;*.markdown;*.txt|All files|*.*",
                Mode.Website => "Website files|*.html;*.htm;*.css;*.js;*.mjs;*.ts;*.json;*.xml|Markdown and text|*.md;*.markdown;*.txt|All files|*.*",
                Mode.Cad => "3D design files|*.scad;*.py;*.stl;*.obj;*.csv;*.json|Markdown and text|*.md;*.markdown;*.txt|All files|*.*",
                _ => "Markdown and text|*.md;*.markdown;*.mdown;*.txt|All files|*.*",
            },
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) OpenFile(dialog.FileName);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshTree();

    /// <summary>Reads the folder again, keeping the folders that were open and the selected file.</summary>
    private void RefreshTree()
    {
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectExpanded(FileTree.Items, expanded);
        var selected = (FileTree.SelectedItem as TreeViewItem)?.Tag is FileNode node ? node.Path : null;
        BuildTree();
        Reopen(FileTree.Items, expanded, selected);
    }

    private static void CollectExpanded(ItemCollection items, HashSet<string> expanded)
    {
        foreach (var item in items.OfType<TreeViewItem>())
        {
            if (item.Tag is not FileNode { Kind: FileKind.Folder } node || !item.IsExpanded) continue;
            expanded.Add(node.Path);
            CollectExpanded(item.Items, expanded);
        }
    }

    private static void Reopen(ItemCollection items, HashSet<string> expanded, string? selected)
    {
        foreach (var item in items.OfType<TreeViewItem>())
        {
            if (item.Tag is not FileNode node) continue;
            if (node.Kind == FileKind.Folder && expanded.Contains(node.Path))
            {
                item.IsExpanded = true; // fills the folder
                Reopen(item.Items, expanded, selected);
            }
            else if (selected != null && string.Equals(node.Path, selected, StringComparison.OrdinalIgnoreCase))
                item.IsSelected = true;
        }
    }

    // ---- File browser ----

    private void BrowserToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace == null) return;
        _workspace.Options.DocumentBrowserCollapsed = !_workspace.Options.DocumentBrowserCollapsed;
        UpdateBrowserVisibility();
        StateChanged?.Invoke();
        if (_file != null) Editor.Focus();
    }

    private void UpdateBrowserVisibility()
    {
        bool collapsed = _workspace?.Options.DocumentBrowserCollapsed == true;
        BrowserPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        BrowserToggleButton.Content = collapsed ? "Files ▾" : "Hide files ▴";
    }

    private void BuildTree()
    {
        FileTree.Items.Clear();
        if (_workspace == null) return;
        var filter = FileFilterBox.Text.Trim();
        var root = CreateNode(new FileNode(_workspace.Path, FileKind.Folder), _workspace.Name, lazy: filter.Length == 0);
        if (filter.Length > 0)
        {
            // Only the files whose name contains the filter, inside their (expanded) folders.
            int budget = 5000;
            AddMatching(root, new DirectoryInfo(_workspace.Path), filter, ref budget);
            if (root.Items.Count == 0)
                root.Items.Add(new TreeViewItem { Header = "No file name contains \"" + filter + "\"", IsEnabled = false });
            else if (budget <= 0)
                root.Items.Add(new TreeViewItem { Header = "… (the folder is large: not everything was searched)", IsEnabled = false });
        }
        FileTree.Items.Add(root);
        root.IsExpanded = true;
    }

    /// <summary>Adds to <paramref name="item"/> the files under <paramref name="folder"/> that match; returns whether any did.</summary>
    private bool AddMatching(TreeViewItem item, DirectoryInfo folder, string filter, ref int budget)
    {
        bool any = false;
        try
        {
            foreach (var child in folder.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (IsHidden(child)) continue;
                if (--budget <= 0) return any;
                var node = CreateNode(new FileNode(child.FullName, FileKind.Folder), child.Name, lazy: false);
                if (!AddMatching(node, child, filter, ref budget)) continue;
                node.IsExpanded = true;
                item.Items.Add(node);
                any = true;
            }
            foreach (var file in folder.EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (IsHidden(file)) continue;
                if (--budget <= 0) return any;
                if (!file.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                item.Items.Add(CreateNode(new FileNode(file.FullName, KindOf(file)), file.Name));
                any = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return any;
    }

    /// <summary>A lazy folder node is filled when it is first expanded; a non-lazy one is filled by the caller.</summary>
    private TreeViewItem CreateNode(FileNode node, string name, bool lazy = true)
    {
        var icon = node.Kind switch
        {
            FileKind.Folder => "📁 ",
            FileKind.Document => "📄 ",
            FileKind.Image => "🖼 ",
            FileKind.Pdf => "📕 ",
            _ => "📎 ",
        };
        var item = new TreeViewItem { Header = icon + name, Tag = node };
        if (node.Kind == FileKind.Folder && lazy)
        {
            item.Items.Add(""); // placeholder so the folder can be expanded; filled on first use
            item.Expanded += Folder_Expanded;
        }
        else if (node.Kind == FileKind.Other)
        {
            item.Opacity = 0.6;
            item.ToolTip = "Double-click to open with Windows";
        }
        return item;
    }

    private FileKind KindOf(FileInfo file)
    {
        if (DocumentExtensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase) ||
            EditableExtensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase)) return FileKind.Document;
        if (CadProject.IsMeshFile(file.Name)) return FileKind.Model;
        if (ImageExtensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase)) return FileKind.Image;
        if (file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return FileKind.Pdf;
        return FileKind.Other;
    }

    private void Folder_Expanded(object sender, RoutedEventArgs e)
    {
        var item = (TreeViewItem)sender;
        if (e.OriginalSource != item || item.Items.Count != 1 || item.Items[0] is not string) return;
        item.Items.Clear();
        try
        {
            var folder = new DirectoryInfo(((FileNode)item.Tag).Path);
            foreach (var child in folder.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (IsHidden(child)) continue;
                item.Items.Add(CreateNode(new FileNode(child.FullName, FileKind.Folder), child.Name));
            }
            foreach (var file in folder.EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (IsHidden(file)) continue;
                item.Items.Add(CreateNode(new FileNode(file.FullName, KindOf(file)), file.Name));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsHidden(FileSystemInfo entry) =>
        entry.Name.StartsWith('.') || (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    private void FileTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not TreeViewItem { Tag: FileNode node } || node.Kind == FileKind.Folder) return;
        if (_stopped && node.Kind is FileKind.Image or FileKind.Pdf)
        {
            StatusText.Text = "Start the workspace to view " + Path.GetFileName(node.Path);
            return;
        }
        switch (node.Kind)
        {
            case FileKind.Document:
                if (string.Equals(node.Path, _file, StringComparison.OrdinalIgnoreCase))
                {
                    // Back to the document after looking at another file.
                    if (_documentOutput != null && _output != _documentOutput) Present(_documentOutput);
                }
                else OpenFile(node.Path);
                break;
            case FileKind.Image:
                ShowImage(node.Path);
                break;
            case FileKind.Pdf:
                StatusText.Text = $"Showing {Path.GetFileName(node.Path)}";
                ShowPdf(node.Path, isDocumentOutput: false);
                break;
            case FileKind.Model:
                StatusText.Text = $"Showing {Path.GetFileName(node.Path)}";
                ShowMesh(node.Path, Path.GetFileName(node.Path), isDocumentOutput: false);
                break;
            default:
                StatusText.Text = $"Double-click to open {Path.GetFileName(node.Path)} with Windows";
                break;
        }
    }

    private void FileTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FileTree.SelectedItem is not TreeViewItem { Tag: FileNode { Kind: FileKind.Other } node }) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(node.Path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusText.Text = "Could not open the file: " + ex.Message;
        }
    }

    /// <summary>Shows an image of the workspace in the preview; the next edit brings the document back.</summary>
    private void ShowImage(string path)
    {
        var name = Path.GetFileName(path);
        StatusText.Text = $"Showing {name}";
        var html = $"<p><img src=\"{WebUtility.HtmlEncode(PreviewView.UrlOf(path))}\" alt=\"{WebUtility.HtmlEncode(name)}\"></p>" +
                   $"<p id=\"empty\">{WebUtility.HtmlEncode(name)}</p>";
        var folder = Path.GetDirectoryName(path);
        Present(view => view.ShowHtml(html, folder), isDocumentOutput: false);
    }

    // ---- Output ----

    /// <summary>Sends the output to the view that currently shows it and remembers it for the other one.</summary>
    private void Present(Action<PreviewView> output, bool isDocumentOutput = true)
    {
        _output = output;
        if (isDocumentOutput) _documentOutput = output;
        output(_window?.View ?? DockedPreview);
    }

    private void RenderMarkdown()
    {
        _renderTimer.Stop();
        if (_stopped) return;
        if (_file == null)
        {
            Present(view => view.ShowHtml("", null));
            return;
        }
        var folder = Path.GetDirectoryName(_file)!;
        var html = RenderMarkdownHtml(Editor.Text, folder);
        Present(view => view.ShowHtml(html, folder));
    }

    // An image whose path has spaces, written without the <…> that Markdown requires for it:
    // ![alt](my picture.png). Titles (![alt](x.png "title")) are left alone.
    private static readonly Regex ImageWithSpaces = new(
        @"!\[((?:[^\[\]]|\[[^\]]*\])*)\]\(([^()<>""'\r\n]*?[ \t][^()<>""'\r\n]*?)\)", RegexOptions.Compiled);

    /// <summary>
    /// Renders markdown to HTML with every local image pointing at its file on disk, so that
    /// relative paths (also ../ and backslashes), paths with spaces and absolute paths all show.
    /// </summary>
    public static string RenderMarkdownHtml(string markdown, string folder, Func<string, string>? urlOf = null)
    {
        urlOf ??= PreviewView.UrlOf;
        markdown = ImageWithSpaces.Replace(markdown, "![$1](<$2>)");
        var document = Markdown.Parse(markdown, Pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            if (!link.IsImage || string.IsNullOrWhiteSpace(link.Url)) continue;
            var path = LocalPathOf(link.Url, folder);
            if (path != null) link.Url = urlOf(path);
        }
        return document.ToHtml(Pipeline);
    }

    /// <summary>The file a markdown link points at, or null when it is a web (or data:) URL.</summary>
    private static string? LocalPathOf(string url, string folder)
    {
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var absolute))
            {
                if (absolute.IsFile) return absolute.LocalPath;
                // A drive letter is not a scheme, but Uri can take "c:" for one on short paths.
                if (absolute.Scheme.Length > 1) return null;
            }
            var relative = Uri.UnescapeDataString(url).Replace('/', Path.DirectorySeparatorChar);
            return Path.GetFullPath(Path.Combine(folder, relative));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException)
        {
            return null;
        }
    }

    private void Compile_Click(object sender, RoutedEventArgs e)
    {
        FlushSave();
        if (IsCad) ShowModel();
        else Compile();
    }

    /// <summary>Builds the PDF of the main LaTeX file; changes made meanwhile trigger another build.</summary>
    private async void Compile()
    {
        if (_stopped || _workspace is not { } workspace) return;
        if (_compiling)
        {
            _compileAgain = true;
            return;
        }

        var main = FindMainFile(workspace);
        if (main == null)
        {
            Present(view => view.ShowMessage(
                "Open the main .tex file (the one with \\documentclass) to see its PDF here."));
            return;
        }

        _compiling = true;
        StatusText.Text = $"Compiling {Path.GetFileName(main)}…";
        if (_output == null) Present(view => view.ShowMessage("Compiling…"));
        var result = await LatexCompiler.CompileAsync(main);
        _compiling = false;

        if (_workspace == workspace)
        {
            if (result.Success)
            {
                ErrorBox.Visibility = Visibility.Collapsed;
                StatusText.Text = $"PDF updated {DateTime.Now:T}";
                ShowPdf(result.PdfPath!);
            }
            else
            {
                ErrorBox.Text = result.Errors;
                ErrorBox.Visibility = Visibility.Visible;
                StatusText.Text = "Compilation failed";
            }
        }

        if (_compileAgain)
        {
            _compileAgain = false;
            Compile();
        }
    }

    /// <summary>
    /// The file being edited when it is a whole document; otherwise the last document compiled in
    /// this workspace, so that editing a chapter it includes rebuilds the right PDF.
    /// </summary>
    private string? FindMainFile(Workspace workspace)
    {
        if (_file != null && Path.GetExtension(_file).Equals(".tex", StringComparison.OrdinalIgnoreCase) &&
            Editor.Text.Contains("\\documentclass"))
        {
            if (workspace.Options.LatexMainFile != _file)
            {
                workspace.Options.LatexMainFile = _file;
                StateChanged?.Invoke();
            }
            return _file;
        }
        var saved = workspace.Options.LatexMainFile;
        return saved != null && File.Exists(saved) ? saved : null;
    }

    private void ShowPdf(string pdf, bool isDocumentOutput = true)
    {
        // Each PDF is shown from a fresh copy: the viewer keeps its file open, and the compiler
        // (or the user) must be able to overwrite the original.
        var copy = Path.Combine(PreviewView.PdfFolder, Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            File.Copy(pdf, copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "The PDF could not be shown: " + ex.Message;
            return;
        }
        // The document's copy outlives a PDF looked at from the file browser, so the preview can return to it.
        var previous = isDocumentOutput ? _shownPdf : _shownOtherPdf;
        if (isDocumentOutput) _shownPdf = copy;
        else _shownOtherPdf = copy;
        Present(view => view.ShowPdf(copy), isDocumentOutput);
        if (previous != null)
        {
            try { File.Delete(previous); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // still open in the viewer
        }
    }

    private void Terminal_Click(object sender, RoutedEventArgs e) => TerminalToggleRequested?.Invoke();

    // ---- Slides: the deck in the preview, full screen, and its design in Paper ----

    private PresentationWindow? _presentation;
    private bool _presenterMode; // the deck is on another screen: the preview shows the slides to jump to
    private readonly DispatcherTimer _presenterTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>Runs the deck in the preview (and the presentation window), reloading it when it is already there.</summary>
    private void ShowDeck()
    {
        if (_stopped || _workspace is not { } workspace) return;
        var deck = SlidesProject.FindDeck(workspace, _file);
        if (deck == null)
        {
            Present(view => view.ShowMessage(
                "No HTML page in this folder yet. Paper ▾ › Add the deck files to this folder gives you one to start from."));
            return;
        }
        if (workspace.Options.SlidesDeckFile != deck)
        {
            workspace.Options.SlidesDeckFile = deck;
            StateChanged?.Invoke();
        }
        StatusText.Text = $"Deck reloaded {DateTime.Now:T}";
        _presentation?.Reload(deck);
        if (_presenterMode) ShowPresenter(deck);
        else Present(view => view.ShowFile(deck));
    }

    /// <summary>The presenter view: every slide small, the one on the projector marked, a click jumps there.</summary>
    private void ShowPresenter(string deck) =>
        Present(view => view.ShowPage(PresenterUrl(deck), Path.GetDirectoryName(deck)));

    /// <summary>
    /// The presenter page, served through the document host like the deck itself, so that its
    /// small copies of the deck are of the same origin and its relative files come from the deck folder.
    /// </summary>
    public static string PresenterUrl(string deck) =>
        PreviewView.UrlOf(Path.Combine(AppContext.BaseDirectory, "Assets", "presenter.html")) +
        "?deck=" + Uri.EscapeDataString(PreviewView.UrlOf(deck));

    private void GoToSlide(int index)
    {
        if (_presentation is { } presentation) _ = presentation.GoToAsync(index);
    }

    /// <summary>Marks in the presenter view the slide the projector shows.</summary>
    private async Task FollowPresentationAsync()
    {
        if (_presentation is not { } presentation || !_presenterMode) return;
        int current = await presentation.CurrentSlideAsync();
        if (_presentation != presentation) return;
        await (_window?.View ?? DockedPreview).RunScriptAsync(
            $"window.presenterSetCurrent && presenterSetCurrent({current})");
    }

    // ---- Slides and Website: show or hide the code and the preview ----

    private bool CodeHidden => HasPage && _workspace?.Options.SlidesCodeHidden == true;
    private bool PreviewHidden => HasPage && _workspace?.Options.SlidesPreviewHidden == true && !_presenterMode;

    private void CodeToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        workspace.Options.SlidesCodeHidden = !workspace.Options.SlidesCodeHidden;
        UpdateCodeVisibility();
        StateChanged?.Invoke();
        if (!CodeHidden && _file != null) Editor.Focus();
    }

    private void PreviewToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        workspace.Options.SlidesPreviewHidden = !workspace.Options.SlidesPreviewHidden;
        UpdatePreviewPlacement();
        StateChanged?.Invoke();
    }

    /// <summary>The code editor's row folds away (with its find bar) while the code is hidden.</summary>
    private void UpdateCodeVisibility()
    {
        bool hidden = CodeHidden;
        if (hidden) CloseFind();
        EditorRow.Height = hidden ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        EditorRow.MinHeight = hidden ? 0 : 80;
        Editor.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        NoFileHint.Visibility = _file == null && !hidden ? Visibility.Visible : Visibility.Collapsed;
        CodeToggleButton.Content = hidden ? "Show code" : "Hide code";
    }

    /// <summary>
    /// What a new file starts with: a .tex file as a small document, a .html file as the template
    /// deck (Slides) or a small page (Website); other files start empty.
    /// </summary>
    private string NewFileContent(string path)
    {
        if (Path.GetExtension(path).Equals(".tex", StringComparison.OrdinalIgnoreCase)) return NewLatexDocument;
        if (CadProject.IsModelFile(path)) return CadProject.NewModelContent(path);
        if (CurrentMode == Mode.Website) return WebsiteProject.NewPageContent(path);
        if (CurrentMode != Mode.Slides || !SlidesProject.IsDeckFile(path)) return "";
        var template = Path.Combine(SlidesProject.TemplateFolder, "index.html");
        try { return File.Exists(template) ? File.ReadAllText(template) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    // ---- 3D design: the model compiled with OpenSCAD and shown in the 3D viewer ----

    private const string ViewerPage = "https://hb.assets/cad-viewer.html";
    private string? _lastExport;
    private DateTime _lastExportTime;

    /// <summary>Builds the model with OpenSCAD and shows the mesh; changes made meanwhile trigger another build.</summary>
    private async void ShowModel()
    {
        if (_stopped || _workspace is not { } workspace) return;
        if (_compiling)
        {
            _compileAgain = true;
            return;
        }
        var model = CadProject.FindModel(workspace, _file);
        if (model == null)
        {
            PageText.Text = "";
            Present(view => view.ShowMessage(
                "No OpenSCAD model in this folder yet. New file… makes one, or Model ▾ › Add the starter files to this folder gives you a case to start from."));
            return;
        }
        if (workspace.Options.CadModelFile != model)
        {
            workspace.Options.CadModelFile = model;
            StateChanged?.Invoke();
        }

        _compiling = true;
        StatusText.Text = $"Building {Path.GetFileName(model)}…";
        if (_output == null) Present(view => view.ShowMessage("Building the model…"));
        var result = await CadProject.CompileAsync(model);
        _compiling = false;

        if (_workspace == workspace)
        {
            var warnings = result.Warnings.Length == 0 ? 0 : result.Warnings.Split('\n').Length;
            if (result.Success)
            {
                ErrorBox.Text = result.Warnings;
                ErrorBox.Visibility = warnings > 0 ? Visibility.Visible : Visibility.Collapsed;
                StatusText.Text = $"Model rebuilt {DateTime.Now:T}" + (warnings > 0 ? $" · {warnings} warning{(warnings > 1 ? "s" : "")}" : "");
                ShowMesh(result.OutputPath!, DisplayName(model));
            }
            else
            {
                ErrorBox.Text = result.Errors + (warnings > 0 ? Environment.NewLine + result.Warnings : "");
                ErrorBox.Visibility = Visibility.Visible;
                StatusText.Text = "The model could not be built";
            }
        }

        if (_compileAgain)
        {
            _compileAgain = false;
            ShowModel();
        }
    }

    /// <summary>Shows a mesh in the 3D viewer page, which keeps its camera across rebuilds of the same file.</summary>
    private void ShowMesh(string meshPath, string name, bool isDocumentOutput = true)
    {
        // A fresh query each time: the mesh was just written and the browser must not serve its cache.
        var meshUrl = PreviewView.UrlOf(meshPath) + "?t=" + DateTime.UtcNow.Ticks;
        var url = $"{ViewerPage}?model={Uri.EscapeDataString(meshUrl)}&name={Uri.EscapeDataString(name)}";
        PageText.Text = name;
        PageText.ToolTip = meshPath;
        var folder = Path.GetDirectoryName(meshPath);
        Present(view => view.ShowPage(url, folder), isDocumentOutput);
    }

    private void Model_Click(object sender, RoutedEventArgs e)
    {
        ModelButton.ContextMenu!.PlacementTarget = ModelButton;
        ModelButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        ModelButton.ContextMenu.IsOpen = true;
    }

    private async void ModelExport_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        FlushSave();
        var model = CadProject.FindModel(workspace, _file);
        if (model == null)
        {
            StatusText.Text = "There is no model to export yet.";
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "Export the model",
            InitialDirectory = Path.GetDirectoryName(model),
            Filter = CadProject.ExportFilter,
            DefaultExt = ".stl",
            FileName = Path.GetFileNameWithoutExtension(model) + ".stl",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var target = dialog.FileName;
        _lastExport = target;
        _lastExportTime = DateTime.UtcNow;
        StatusText.Text = $"Exporting {Path.GetFileName(target)}…";
        var result = await CadProject.ExportAsync(model, target);
        _lastExportTime = DateTime.UtcNow;
        if (result.Success)
        {
            StatusText.Text = $"Exported {Path.GetFileName(target)}";
            RefreshTree();
        }
        else
        {
            ErrorBox.Text = result.Errors;
            ErrorBox.Visibility = Visibility.Visible;
            StatusText.Text = "The export failed";
        }
    }

    private async void ModelPicture_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        var view = _window?.View ?? DockedPreview;
        var dialog = new SaveFileDialog
        {
            Title = "Save a picture of the view",
            InitialDirectory = workspace.Path,
            Filter = "PNG picture (*.png)|*.png",
            DefaultExt = ".png",
            FileName = Path.GetFileNameWithoutExtension(CadProject.FindModel(workspace, _file) ?? "model") + ".png",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var json = await view.DevToolsAsync("Page.captureScreenshot", "{\"format\":\"png\"}");
        try
        {
            var data = json == null ? null : JsonDocument.Parse(json).RootElement.GetProperty("data").GetString();
            if (data == null)
            {
                StatusText.Text = "The picture could not be taken.";
                return;
            }
            File.WriteAllBytes(dialog.FileName, Convert.FromBase64String(data));
            StatusText.Text = $"Saved {Path.GetFileName(dialog.FileName)}";
            RefreshTree();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or KeyNotFoundException)
        {
            StatusText.Text = "The picture could not be saved: " + ex.Message;
        }
    }

    private void ModelOpenScad_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        FlushSave();
        var model = CadProject.FindModel(workspace, _file);
        if (model == null)
        {
            StatusText.Text = "There is no model to open yet.";
            return;
        }
        StatusText.Text = CadProject.OpenInOpenScad(model)
            ? $"{Path.GetFileName(model)} opens in OpenSCAD"
            : "OpenSCAD was not found. Install it with: winget install OpenSCAD.OpenSCAD.Nightly";
    }

    private void ModelScaffold_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        try
        {
            var main = CadProject.Scaffold(workspace.Path);
            RefreshTree();
            StatusText.Text = "Starter files added";
            if (_file == null || !CadProject.IsModelFile(_file)) OpenFile(main);
            else RefreshOutput();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "The starter files could not be copied: " + ex.Message;
        }
    }

    private void Run_Click(object sender, RoutedEventArgs e)
    {
        var runnable = _file != null && CadProject.RunCommandFor(_file, null) != null;
        RunFileItem.IsEnabled = runnable;
        RunFileItem.Header = _file == null ? "Run the open file with the model"
            : runnable ? $"Run {Path.GetFileName(_file)} with the model"
            : $"{Path.GetFileName(_file)} cannot be run (open a .py, .ps1, .js or .exe file)";
        RunButton.ContextMenu!.PlacementTarget = RunButton;
        RunButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        RunButton.ContextMenu.IsOpen = true;
    }

    /// <summary>The compiled mesh of the workspace's model, when it has been built.</summary>
    private string? BuiltMesh(Workspace workspace)
    {
        var model = CadProject.FindModel(workspace, _file);
        if (model == null) return null;
        var mesh = CadProject.BuiltMeshPath(model);
        return File.Exists(mesh) ? mesh : null;
    }

    private void RunFile_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace || _file == null) return;
        FlushSave();
        var command = CadProject.RunCommandFor(_file, BuiltMesh(workspace));
        if (command == null)
        {
            StatusText.Text = "This file cannot be run: open a .py, .ps1, .js or .exe file.";
            return;
        }
        TerminalCommandRequested?.Invoke(command);
    }

    private void RunOpenGl_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        FlushSave();
        var script = Path.Combine(workspace.Path, CadProject.OpenGlViewer);
        if (!File.Exists(script))
        {
            try
            {
                File.Copy(Path.Combine(CadProject.TemplateFolder, CadProject.OpenGlViewer), script);
                RefreshTree();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = "The viewer script could not be copied: " + ex.Message;
                return;
            }
        }
        var mesh = BuiltMesh(workspace);
        if (mesh == null)
        {
            StatusText.Text = "Build the model first: the viewer shows its compiled mesh.";
            return;
        }
        TerminalCommandRequested?.Invoke(CadProject.RunCommandFor(script, mesh)!);
    }

    private void RunInstall_Click(object sender, RoutedEventArgs e) =>
        TerminalCommandRequested?.Invoke("py -m pip install pyglet numpy");

    // ---- Website: the site in the preview, its width, and the browser ----

    /// <summary>Runs the site's page in the preview (and the separate window), reloading it when it is already there.</summary>
    private void ShowSite()
    {
        if (_stopped || _workspace is not { } workspace) return;
        var page = WebsiteProject.FindPage(workspace, _file);
        if (page == null)
        {
            PageText.Text = "";
            Present(view => view.ShowMessage(
                "No HTML page in this folder yet. New file… makes one, or Site ▾ › Add the starter files to this folder gives you a small site to start from."));
            return;
        }
        if (workspace.Options.WebsitePageFile != page)
        {
            workspace.Options.WebsitePageFile = page;
            StateChanged?.Invoke();
        }
        PageText.Text = DisplayName(page);
        PageText.ToolTip = page;
        StatusText.Text = $"Page reloaded {DateTime.Now:T}";
        Present(view => view.ShowFile(page));
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        FlushSave();
        ShowSite();
    }

    /// <summary>Picks in the width menu the entry for <paramref name="width"/> (0 = full width) and applies it.</summary>
    private void SelectPreviewWidth(int width)
    {
        foreach (ComboBoxItem item in WidthBox.Items)
        {
            if (item.Tag is string tag && int.TryParse(tag, out var w) && w == width)
            {
                WidthBox.SelectedItem = item; // applies it through the selection event
                return;
            }
        }
        WidthBox.SelectedIndex = 0;
    }

    /// <summary>The width the website preview is shown at, in CSS pixels; 0 for the whole pane.</summary>
    private int PreviewWidth =>
        IsWebsite && WidthBox.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var width) ? width : 0;

    private void WidthBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplyPreviewWidth();
        if (_workspace is not { } workspace || !IsWebsite) return;
        var width = PreviewWidth;
        if (workspace.Options.WebsitePreviewWidth == width) return;
        workspace.Options.WebsitePreviewWidth = width;
        StateChanged?.Invoke();
    }

    /// <summary>
    /// A narrow preview sits centred in the pane, like a phone held up in front of the page. The
    /// width is set outright: the browser control has no size of its own, so a centred one with
    /// only a maximum width would be laid out at zero.
    /// </summary>
    private void ApplyPreviewWidth()
    {
        var width = PreviewWidth;
        DockedPreview.Width = width > 0 ? width : double.NaN;
        DockedPreview.HorizontalAlignment = width > 0 ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
    }

    private void Site_Click(object sender, RoutedEventArgs e)
    {
        SiteButton.ContextMenu!.PlacementTarget = SiteButton;
        SiteButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        SiteButton.ContextMenu.IsOpen = true;
    }

    private void SiteOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        FlushSave();
        var page = WebsiteProject.FindPage(workspace, _file);
        if (page == null)
        {
            StatusText.Text = "There is no page to open yet.";
            return;
        }
        StatusText.Text = WebsiteProject.OpenInBrowser(page)
            ? $"{Path.GetFileName(page)} opens in the browser"
            : "The page could not be opened in the browser.";
    }

    private void SiteFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(workspace.Path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusText.Text = "The folder could not be opened: " + ex.Message;
        }
    }

    private void SiteScaffold_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        try
        {
            var index = WebsiteProject.Scaffold(workspace.Path);
            RefreshTree();
            StatusText.Text = "Starter files added";
            if (_file == null || !WebsiteProject.IsPageFile(_file)) OpenFile(index);
            else RefreshOutput();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "The starter files could not be copied: " + ex.Message;
        }
    }

    private void Present_Click(object sender, RoutedEventArgs e)
    {
        if (_presentation != null)
        {
            ClosePresentation();
            return;
        }
        if (_stopped || _workspace is not { } workspace) return;
        FlushSave();
        var deck = SlidesProject.FindDeck(workspace, _file);
        if (deck == null)
        {
            StatusText.Text = "There is no deck to present yet.";
            return;
        }
        var window = new PresentationWindow(deck, Window.GetWindow(this));
        window.Closed += (_, _) =>
        {
            if (_presentation != window) return;
            _presentation = null;
            _presenterTimer.Stop();
            PresentButton.Content = "Present ▶";
            if (!_presenterMode) return;
            _presenterMode = false;
            UpdatePreviewPlacement();
            if (_workspace != null) ShowDeck(); // the preview goes back to the deck itself
        };
        _presentation = window;
        PresentButton.Content = "End presentation";
        window.Show();
        // With one screen the deck simply takes it; with two, the deck goes to the other screen and
        // the preview here shows every slide, to jump to any of them with one transition.
        if (window.OnOtherScreen)
        {
            _presenterMode = true;
            UpdatePreviewPlacement();
            ShowPresenter(deck);
            _presenterTimer.Start();
            StatusText.Text = "Presenting on the other screen; click a slide here to go to it";
        }
    }

    private void ClosePresentation() => _presentation?.Close();

    private bool _exportingPdf;

    /// <summary>
    /// Saves the deck as a PDF beside it: every slide photographed at the resolution of this screen
    /// (the deck's shape scaled to fill it), so shaders and transitions become still pictures.
    /// </summary>
    private async void Pdf_Click(object sender, RoutedEventArgs e)
    {
        if (_exportingPdf || _stopped || _workspace is not { } workspace) return;
        if (_presenterMode)
        {
            StatusText.Text = "End the presentation first: the preview is showing the presenter view, not the deck.";
            return;
        }
        var deck = SlidesProject.FindDeck(workspace, _file);
        if (deck == null)
        {
            StatusText.Text = "No deck to export: this folder has no HTML page.";
            return;
        }

        _exportingPdf = true;
        PdfButton.IsEnabled = false;
        var path = SlidesPdf.PathFor(deck);
        try
        {
            var view = _window?.View ?? DockedPreview;
            await view.Ready;
            var screen = Screens.PixelSizeOf(Window.GetWindow(this));
            var (width, height) = await SlidesPdf.PageSizeAsync(view, screen.Width, screen.Height);
            var pictures = await SlidesPdf.CaptureSlidesAsync(view, width, height, new Progress<string>(s => StatusText.Text = s));
            await Task.Run(() => SlidesPdf.Write(path, pictures, width, height, Path.GetFileNameWithoutExtension(path)));
            StatusText.Text = $"PDF saved: {Path.GetFileName(path)} — {pictures.Count} slides at {width}×{height}";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Text.Json.JsonException or FormatException or System.ComponentModel.Win32Exception)
        {
            StatusText.Text = File.Exists(path) && ex is System.ComponentModel.Win32Exception
                ? $"PDF saved: {Path.GetFileName(path)}, but no program opens PDF files on this computer."
                : "The PDF could not be made: " + ex.Message;
        }
        finally
        {
            _exportingPdf = false;
            PdfButton.IsEnabled = !_stopped;
        }
    }

    private void Paper_Click(object sender, RoutedEventArgs e)
    {
        var linked = _workspace?.Options.PaperFileId != null;
        PaperLinkItem.Header = linked ? "Link another Paper file…" : "Link a Paper file…";
        PaperButton.ContextMenu!.PlacementTarget = PaperButton;
        PaperButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        PaperButton.ContextMenu.IsOpen = true;
    }

    /// <summary>The linked Paper file, asking for its link first when there is none yet.</summary>
    private bool EnsurePaperFile(out string fileId, out string? pageId)
    {
        fileId = _workspace?.Options.PaperFileId ?? "";
        pageId = _workspace?.Options.PaperPageId;
        if (fileId.Length > 0) return true;
        AskPaperLink();
        fileId = _workspace?.Options.PaperFileId ?? "";
        pageId = _workspace?.Options.PaperPageId;
        return fileId.Length > 0;
    }

    private void AskPaperLink()
    {
        if (_workspace is not { } workspace) return;
        var current = workspace.Options.PaperFileId is { } id
            ? SlidesProject.PaperWebUrl(id, workspace.Options.PaperPageId) : "";
        var answer = HB.Sftp.TextPromptDialog.Ask(Window.GetWindow(this), "Link a Paper file",
            "Paste the link of the Paper file this deck is designed in (Share › Copy link in Paper, or the " +
            "address https://app.paper.design/file/… of the file):", current);
        if (answer == null) return;
        if (!SlidesProject.TryParsePaperLink(answer, out var fileId, out var pageId))
        {
            StatusText.Text = "That is not a Paper link: it should contain /file/ followed by the file id.";
            return;
        }
        workspace.Options.PaperFileId = fileId;
        workspace.Options.PaperPageId = pageId;
        StateChanged?.Invoke();
        StatusText.Text = "Paper file linked";
    }

    private void PaperLink_Click(object sender, RoutedEventArgs e) => AskPaperLink();

    private void PaperOpen_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsurePaperFile(out var fileId, out var pageId)) return;
        if (!SlidesProject.OpenInPaper(fileId, pageId, out var usedBrowser))
            StatusText.Text = "Paper could not be opened. Install it from https://paper.design";
        else
            StatusText.Text = usedBrowser ? "The design opens in the browser (the Paper app is not installed)" : "The design opens in Paper";
    }

    private string? BuildImportPrompt()
    {
        if (_workspace is not { } workspace) return null;
        if (!EnsurePaperFile(out var fileId, out var pageId)) return null;
        FlushSave();
        var deck = SlidesProject.FindDeck(workspace, _file);
        if (deck == null)
        {
            // The import needs the runtime files and a page to write the slides into.
            try
            {
                deck = SlidesProject.Scaffold(workspace.Path);
                RefreshTree();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = "The deck files could not be copied: " + ex.Message;
                return null;
            }
        }
        return SlidesProject.ImportPrompt(deck, fileId, pageId);
    }

    private void PaperImport_Click(object sender, RoutedEventArgs e)
    {
        if (_stopped)
        {
            StatusText.Text = "Start the workspace to import the slides.";
            return;
        }
        if (BuildImportPrompt() is not { } prompt) return;
        TerminalCommandRequested?.Invoke(SlidesProject.ClaudeCommand(prompt));
        StatusText.Text = "Claude is importing the slides in the terminal under the transcriber…";
    }

    private void PaperCopyPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (BuildImportPrompt() is not { } prompt) return;
        try
        {
            Clipboard.SetText(prompt);
            StatusText.Text = "Import instructions copied; paste them to Claude";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            StatusText.Text = "The clipboard is busy; try again";
        }
    }

    private void PaperNewDeck_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not { } workspace) return;
        try
        {
            var index = SlidesProject.Scaffold(workspace.Path);
            RefreshTree();
            StatusText.Text = "Deck files added";
            if (_file == null || !SlidesProject.IsDeckFile(_file)) OpenFile(index);
            else RefreshOutput();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "The deck files could not be copied: " + ex.Message;
        }
    }

    // ---- Changes made outside the editor, e.g. by Claude asked in the terminal ----

    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _quietTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly DispatcherTimer _treeTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private bool _outsideEditing;    // the banner is up: another program is writing the open file
    private bool _rebuildWanted;     // another part of the document changed: render or compile again when quiet
    private int _reloadAttempts;
    private string _savedText = "";  // the text as last read from or written to the file; our own writes are known by it

    private void StartWatching(string folder)
    {
        StopWatching();
        try
        {
            _watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            _watcher.Changed += (_, e) => Dispatcher.BeginInvoke(() => OnFileSystemChange(e.FullPath, nameChanged: false));
            _watcher.Created += (_, e) => Dispatcher.BeginInvoke(() => OnFileSystemChange(e.FullPath, nameChanged: true));
            _watcher.Deleted += (_, e) => Dispatcher.BeginInvoke(() => OnFileSystemChange(e.FullPath, nameChanged: true));
            _watcher.Renamed += (_, e) => Dispatcher.BeginInvoke(() =>
            {
                OnFileSystemChange(e.OldFullPath, nameChanged: true);
                OnFileSystemChange(e.FullPath, nameChanged: true);
            });
            _watcher.Error += (_, _) => Dispatcher.BeginInvoke(RestartTreeTimer);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            _watcher = null; // the folder cannot be watched: editing works, outside changes are not noticed
        }
    }

    private void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
        _quietTimer.Stop();
        _treeTimer.Stop();
        _rebuildWanted = false;
        if (_outsideEditing) HideOutsideBanner();
    }

    private void RestartTreeTimer()
    {
        _treeTimer.Stop();
        _treeTimer.Start();
    }

    /// <summary>A file of the workspace changed on disk (also by our own save, which is told apart).</summary>
    private void OnFileSystemChange(string path, bool nameChanged)
    {
        if (_workspace == null) return;
        var build = Path.DirectorySeparatorChar + LatexCompiler.BuildFolderName;
        if (path.Contains(build + Path.DirectorySeparatorChar) || path.EndsWith(build)) return; // the compiler at work
        var cadBuild = Path.DirectorySeparatorChar + CadProject.BuildFolderName;
        if (path.Contains(cadBuild + Path.DirectorySeparatorChar) || path.EndsWith(cadBuild)) return; // OpenSCAD at work
        if (_lastExport != null && string.Equals(path, _lastExport, StringComparison.OrdinalIgnoreCase) &&
            DateTime.UtcNow - _lastExportTime < TimeSpan.FromSeconds(5)) return; // our own export of the model
        if (path.Contains(Path.DirectorySeparatorChar + "node_modules" + Path.DirectorySeparatorChar)) return; // npm at work

        if (nameChanged) RestartTreeTimer();

        if (_file != null && string.Equals(path, _file, StringComparison.OrdinalIgnoreCase))
        {
            if (nameChanged && !File.Exists(path))
            {
                StatusText.Text = "The file was deleted or renamed outside the editor; it is written again at the next change.";
                return;
            }
            if (!_outsideEditing && SameAsSaved(path)) return; // our own save, or nothing new
            ShowOutsideBanner();
        }
        else if (!nameChanged && IsPartOfDocument(path))
        {
            // A chapter, bibliography or image of the document: the output is rebuilt once things are quiet.
            _rebuildWanted = true;
            _quietTimer.Stop();
            _quietTimer.Start();
        }
    }

    private bool SameAsSaved(string path)
    {
        try { return File.ReadAllText(path) == _savedText; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // still being written
        }
    }

    private bool IsPartOfDocument(string path)
    {
        var extension = Path.GetExtension(path);
        return DocumentExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) ||
               ImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) ||
               (IsCad && CadProject.IsMeshFile(path)); // a mesh the model imports
    }

    private void ShowOutsideBanner()
    {
        _quietTimer.Stop();
        _quietTimer.Start();
        if (_outsideEditing) return;
        _outsideEditing = true;
        _reloadAttempts = 0;
        _saveTimer.Stop(); // keystrokes not saved yet must not be written over the outside changes
        OutsideBannerText.Text = $"Changes are being made to {Path.GetFileName(_file)}…";
        OutsideBanner.Visibility = Visibility.Visible;
        Editor.IsReadOnly = true;
        StatusText.Text = "Changes being made outside the editor…";
    }

    private void HideOutsideBanner()
    {
        _outsideEditing = false;
        OutsideBanner.Visibility = Visibility.Collapsed;
        Editor.IsReadOnly = _stopped;
    }

    /// <summary>No change for a while: the open file is read again and the output rebuilt.</summary>
    private void OnQuiet()
    {
        _quietTimer.Stop();
        bool rebuild = _rebuildWanted;
        _rebuildWanted = false;
        if (_outsideEditing)
        {
            if (!ReloadFromDisk())
            {
                // Still locked by the writer: a little more patience, then the user is told.
                if (++_reloadAttempts < 10)
                {
                    _quietTimer.Start();
                    return;
                }
                StatusText.Text = "The file is kept open by another program; press Refresh when it is done.";
            }
            HideOutsideBanner();
            rebuild = true;
        }
        if (rebuild) RefreshOutput();
    }

    /// <summary>Puts the file's new content in the editor, keeping the place the user was at.</summary>
    private bool ReloadFromDisk()
    {
        if (_file == null) return true;
        string text;
        try { text = File.ReadAllText(_file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        bool droppedEdits = _dirty;
        int caret = Editor.CaretIndex;
        int line = Editor.GetFirstVisibleLineIndex();
        if (text != Editor.Text)
        {
            _loadingFile = true;
            try { Editor.Text = text; }
            finally { _loadingFile = false; }
            Editor.CaretIndex = Math.Min(caret, text.Length);
            if (line >= 0 && line < Editor.LineCount) Editor.ScrollToLine(line);
        }
        _savedText = text;
        _dirty = false;
        _saveTimer.Stop();
        StatusText.Text = droppedEdits
            ? $"Updated from the file {DateTime.Now:T}; keystrokes not yet saved were dropped"
            : $"Updated from the file {DateTime.Now:T}";
        return true;
    }

    // ---- Writing assistants (Grammarly) ----

    /// <summary>The switch is off at every start: the editor is for writing freely, checking is on demand.</summary>
    private void GrammarToggle_Changed(object sender, RoutedEventArgs e)
    {
        bool on = GrammarToggle.IsChecked == true;
        Editor.AssistantsEnabled = on;
        if (_stopped) return;
        StatusText.Text = on ? "Grammarly can check the text" : "";
        // Back to the text: assistants look at a field when it receives the focus.
        if (_file != null) Editor.Focus();
    }

    // ---- Separate preview window ----

    private void PopOut_Click(object sender, RoutedEventArgs e)
    {
        if (_window != null)
        {
            _window.Close();
            return;
        }

        var window = new PreviewWindow { Title = "Preview — " + FileNameText.Text };
        window.View.SlideRequested += GoToSlide;
        window.Closed += (_, _) =>
        {
            _window = null;
            UpdatePreviewPlacement();
            _output?.Invoke(DockedPreview);
        };
        _window = window;
        window.Show();
        UpdatePreviewPlacement();
        _output?.Invoke(window.View);
    }

    /// <summary>While the output is in its own window, or hidden, the editor takes the room it used here.</summary>
    private void UpdatePreviewPlacement()
    {
        bool separate = _window != null;
        bool away = separate || PreviewHidden;
        DockedPreview.Visibility = away ? Visibility.Collapsed : Visibility.Visible;
        PreviewRow.Height = away ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        SplitterRow.Height = new GridLength(away ? 0 : 5);
        PopOutButton.Content = separate ? "Dock preview ⤓" : "Pop out preview ⧉";
        PreviewToggleButton.Content = PreviewHidden ? "Show preview" : "Hide preview";
        PreviewToggleButton.IsEnabled = !separate && !_presenterMode;
    }
}
