using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace HB.Claude;

/// <summary>
/// The user's collection of Claude contexts and skills: a plain folder with one subfolder per item
/// and one dated subfolder per version of it. A version holds the item's files laid out as they go
/// in a project (CLAUDE.md, .claude/skills/NAME/…, .claude/rules/NAME.md…), so the library can also
/// be read and edited with Explorer, and copying a version into a project is a plain file copy.
/// </summary>
public static class ClaudeLibrary
{
    public const string VersionFormat = "yyyy-MM-dd HH.mm.ss";
    private const string ReadMe = "README.txt";

    /// <summary>Where the library lives when the user has not chosen a folder.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "HB Claude Library");

    public static string Resolve(string? setting) => string.IsNullOrWhiteSpace(setting) ? DefaultFolder : setting;

    /// <summary>Reads the items of a library; a folder that does not exist yet is an empty library.</summary>
    public static List<LibraryItem> Load(string library)
    {
        var items = new List<LibraryItem>();
        if (!Directory.Exists(library)) return items;
        foreach (var itemFolder in Directory.GetDirectories(library).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = new LibraryItem(Path.GetFileName(itemFolder), itemFolder);
            var versions = new List<LibraryVersion>();
            foreach (var folder in Directory.GetDirectories(itemFolder))
            {
                // Only folders with files count; the stamp comes from the name when it has the library's form.
                if (!Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any()) continue;
                var name = Path.GetFileName(folder);
                var stamp = DateTime.TryParseExact(name.Length > VersionFormat.Length ? name[..VersionFormat.Length] : name,
                    VersionFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed)
                    ? parsed : Directory.GetLastWriteTime(folder);
                versions.Add(new LibraryVersion(item, folder, stamp));
            }
            if (versions.Count == 0) continue;
            versions.Sort((a, b) => a.Stamp != b.Stamp ? a.Stamp.CompareTo(b.Stamp) : string.CompareOrdinal(a.Folder, b.Folder));
            for (int i = 0; i < versions.Count; i++) versions[i].Number = i + 1;
            versions.Reverse();
            item.SetVersions(versions);
            items.Add(item);
        }
        return items;
    }

    /// <summary>
    /// The Claude pieces a project folder holds: its CLAUDE.md, and the rules, skills, agents and
    /// commands under .claude. Each is what one library item is made of.
    /// </summary>
    public static List<WorkspacePiece> FindPieces(string folder)
    {
        var pieces = new List<WorkspacePiece>();
        if (!Directory.Exists(folder)) return pieces;
        foreach (var file in new[] { "CLAUDE.md", "AGENTS.md" })
            if (File.Exists(Path.Combine(folder, file))) pieces.Add(new WorkspacePiece(file, false, "Context"));
        AddFiles(".claude/rules", "Rule");
        AddFolders(".claude/skills", "Skill");
        AddFiles(".claude/agents", "Agent");
        AddFiles(".claude/commands", "Command");
        return pieces;

        void AddFiles(string relative, string kind)
        {
            var dir = Path.Combine(folder, relative);
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.GetFiles(dir, "*.md").OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
            {
                var piece = relative + "/" + Path.GetFileName(file);
                if (HbContext.IsOwn(piece)) continue; // HB's own rule about the workspace: not something to keep in the library
                pieces.Add(new WorkspacePiece(piece, false, kind));
            }
        }

        void AddFolders(string relative, string kind)
        {
            var dir = Path.Combine(folder, relative);
            if (!Directory.Exists(dir)) return;
            foreach (var sub in Directory.GetDirectories(dir).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
                if (Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories).Any())
                    pieces.Add(new WorkspacePiece(relative + "/" + Path.GetFileName(sub), true, kind));
        }
    }

    /// <summary>True when the piece's files in the project are byte for byte those of the version.</summary>
    public static bool IsUnchanged(string workspace, WorkspacePiece piece, LibraryVersion version)
    {
        var inProject = piece.Files(workspace).ToDictionary(f => f, f => f, StringComparer.OrdinalIgnoreCase);
        var inVersion = version.Files.ToList();
        if (inVersion.Count != inProject.Count || inVersion.Any(f => !inProject.ContainsKey(f))) return false;
        foreach (var file in inVersion)
        {
            var a = Path.Combine(workspace, file);
            var b = Path.Combine(version.Folder, file);
            if (new FileInfo(a).Length != new FileInfo(b).Length || !File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b))) return false;
        }
        return true;
    }

    /// <summary>
    /// Copies a piece of a project into the library as a new version of the named item. Returns the
    /// version, or null (with <paramref name="unchanged"/> true) when the latest version already has
    /// exactly these files.
    /// </summary>
    public static LibraryVersion? Save(string library, string itemName, string workspace, WorkspacePiece piece, out bool unchanged)
    {
        unchanged = false;
        itemName = CleanName(itemName);
        var itemFolder = Path.Combine(library, itemName);
        var existing = Load(library).FirstOrDefault(i => string.Equals(i.Name, itemName, StringComparison.OrdinalIgnoreCase));
        if (existing != null && IsUnchanged(workspace, piece, existing.Latest))
        {
            unchanged = true;
            return null;
        }
        Directory.CreateDirectory(library);
        WriteReadMe(library);
        var stamp = DateTime.Now;
        var folder = Path.Combine(itemFolder, stamp.ToString(VersionFormat, CultureInfo.InvariantCulture));
        for (int n = 2; Directory.Exists(folder); n++)
            folder = Path.Combine(itemFolder, stamp.ToString(VersionFormat, CultureInfo.InvariantCulture) + $" ({n})");
        foreach (var file in piece.Files(workspace))
        {
            var target = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(workspace, file), target);
        }
        var item = existing ?? new LibraryItem(itemName, itemFolder);
        var version = new LibraryVersion(item, folder, stamp) { Number = (existing?.Latest.Number ?? 0) + 1 };
        return version;
    }

    /// <summary>
    /// Copies a version's files into a project. A file that is already there with other content is
    /// replaced only when <paramref name="replace"/> says so for it. Returns the pieces copied.
    /// </summary>
    public static List<WorkspacePiece> Include(LibraryVersion version, string workspace, Func<string, bool> replace)
    {
        foreach (var file in version.Files)
        {
            var source = Path.Combine(version.Folder, file);
            var target = Path.Combine(workspace, file);
            if (File.Exists(target))
            {
                if (File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(target))) continue;
                if (!replace(file)) continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, true);
        }
        return FindPieces(version.Folder);
    }

    /// <summary>A file name Windows accepts, made from what the user typed.</summary>
    public static string CleanName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) ? '-' : c).ToArray()).TrimEnd('.', ' ');
        return cleaned.Length == 0 ? "Untitled" : cleaned;
    }

    /// <summary>Lets the user pick the library folder; null when they cancel.</summary>
    public static string? ChooseFolder(Window? owner, string current)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the folder of your Claude library",
            InitialDirectory = Directory.Exists(current) ? current : Path.GetDirectoryName(current),
        };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    /// <summary>Opens the library folder in Explorer, creating it the first time.</summary>
    public static void OpenFolder(string library)
    {
        Directory.CreateDirectory(library);
        WriteReadMe(library);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{library}\"") { UseShellExecute = true });
    }

    private static void WriteReadMe(string library)
    {
        var path = Path.Combine(library, ReadMe);
        if (File.Exists(path)) return;
        try
        {
            File.WriteAllText(path,
                "Claude library of HB Voice Workspace\r\n\r\n" +
                "Each folder here is one context or skill; inside it, each dated folder is one version,\r\n" +
                "with the files laid out as they go in a project folder:\r\n" +
                "  CLAUDE.md                      a context (instructions and boundaries for Claude)\r\n" +
                "  .claude/rules/NAME.md          a rule, loaded with CLAUDE.md\r\n" +
                "  .claude/skills/NAME/SKILL.md   a skill (with any files it needs beside it)\r\n" +
                "  .claude/agents/NAME.md         an agent\r\n" +
                "  .claude/commands/NAME.md       a command\r\n\r\n" +
                "HB copies the version you choose into a workspace, and saves a workspace's pieces back\r\n" +
                "as new versions. You can also add, rename or delete folders here by hand.\r\n");
        }
        catch (IOException) { }
    }
}

/// <summary>A context or skill in the library, with its versions newest first.</summary>
public sealed class LibraryItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private LibraryVersion? _selectedVersion;
    private IReadOnlyList<LibraryVersion> _versions = [];

    public LibraryItem(string name, string folder)
    {
        Name = name;
        Folder = folder;
    }

    public string Name { get; }
    public string Folder { get; }
    public IReadOnlyList<LibraryVersion> Versions => _versions;
    public LibraryVersion Latest => _versions[0];

    internal void SetVersions(List<LibraryVersion> versions)
    {
        _versions = versions;
        _selectedVersion = versions[0];
        var pieces = ClaudeLibrary.FindPieces(Latest.Folder);
        Kind = pieces.Count == 0 ? "Files" : pieces.Count == 1 ? pieces[0].Kind : "Set";
        Summary = ReadSummary(pieces);
    }

    public string Kind { get; private set; } = "";
    public string KindText => Versions.Count == 1 ? $"  {Kind}" : $"  {Kind} · {Versions.Count} versions";

    /// <summary>The description of a skill or the first heading or line of a context, to tell items apart.</summary>
    public string Summary { get; private set; } = "";

    /// <summary>Ticked in a picker.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
    }

    /// <summary>The version a picker will copy; the latest unless the user picks another.</summary>
    public LibraryVersion? SelectedVersion
    {
        get => _selectedVersion;
        set { _selectedVersion = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedVersion))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private string ReadSummary(List<WorkspacePiece> pieces)
    {
        var piece = pieces.FirstOrDefault();
        if (piece == null) return string.Join(", ", Latest.Files.Take(3));
        var main = piece.IsFolder
            ? Latest.Files.FirstOrDefault(f => f.EndsWith("/SKILL.md", StringComparison.OrdinalIgnoreCase)) ?? Latest.Files.First()
            : piece.RelativeRoot;
        try
        {
            var lines = File.ReadLines(Path.Combine(Latest.Folder, main)).Take(40).ToList();
            // YAML front matter: the description says what the skill is for.
            var description = lines.FirstOrDefault(l => l.StartsWith("description:", StringComparison.OrdinalIgnoreCase));
            var text = description != null ? description["description:".Length..].Trim().Trim('"', '\'')
                : lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && l != "---" && !l.StartsWith("name:", StringComparison.OrdinalIgnoreCase))?.TrimStart('#', ' ') ?? "";
            if (pieces.Count > 1) text = $"{pieces.Count} pieces · " + text;
            return text.Length > 140 ? text[..140] + "…" : text;
        }
        catch (IOException) { return ""; }
    }
}

/// <summary>One saved state of an item: the folder with its files as they go in a project.</summary>
public sealed class LibraryVersion
{
    public LibraryVersion(LibraryItem item, string folder, DateTime stamp)
    {
        Item = item;
        Folder = folder;
        Stamp = stamp;
    }

    public LibraryItem Item { get; }
    public string Folder { get; }
    public DateTime Stamp { get; }

    /// <summary>1 for the oldest version of the item.</summary>
    public int Number { get; internal set; }

    public string Label => $"v{Number} · {Stamp:g}";

    /// <summary>The files of the version, relative to its folder, with forward slashes.</summary>
    public IEnumerable<string> Files =>
        Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Folder, f).Replace('\\', '/'))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
}

/// <summary>A Claude piece of a project: a file (CLAUDE.md, a rule) or a folder (a skill), by its path in the project.</summary>
public sealed record WorkspacePiece(string RelativeRoot, bool IsFolder, string Kind)
{
    /// <summary>The item name proposed when the piece is saved: the skill or rule name, or the file name.</summary>
    public string DefaultName => IsFolder
        ? Path.GetFileName(RelativeRoot)
        : Kind == "Context" ? RelativeRoot : Path.GetFileNameWithoutExtension(RelativeRoot);

    /// <summary>The files of the piece in a project, relative to the project, with forward slashes.</summary>
    public IEnumerable<string> Files(string workspace)
    {
        if (!IsFolder) return [RelativeRoot];
        var root = Path.Combine(workspace, RelativeRoot);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(workspace, f).Replace('\\', '/'))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
    }
}
