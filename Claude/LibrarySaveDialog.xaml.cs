using System.ComponentModel;
using System.Windows;

namespace HB.Claude;

/// <summary>
/// Lists the Claude pieces of a workspace folder so the user can save the ones they improved to the
/// library, each as a new version of an item: the one it came from, or a new one under the typed name.
/// </summary>
public partial class LibrarySaveDialog : Window
{
    private readonly string _workspace;
    private readonly IReadOnlyDictionary<string, string> _known;
    private List<LibraryItem> _items = new();
    private readonly List<PieceRow> _rows = new();

    /// <param name="known">Which library item each piece (by its path in the project) was copied from.</param>
    public LibrarySaveDialog(string library, Workspace workspace, IReadOnlyDictionary<string, string> known)
    {
        InitializeComponent();
        _workspace = workspace.Path;
        _known = known;
        Library = library;
        Intro.Text = $"Tick the contexts and skills of {workspace.Name} to save. Each becomes a new version of the " +
                     "item with that name, or a new item. Versions that are already in the library are left out.";
        foreach (var piece in ClaudeLibrary.FindPieces(_workspace))
            _rows.Add(new PieceRow(this, piece, known.GetValueOrDefault(piece.RelativeRoot) ?? DefaultName(workspace, piece)));
        PieceList.ItemsSource = _rows;
        EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = _rows.Count > 0;
        LoadLibrary(library);
    }

    public string Library { get; private set; }

    /// <summary>A CLAUDE.md is named after its workspace; a skill, rule, agent or command after itself.</summary>
    private static string DefaultName(Workspace workspace, WorkspacePiece piece) =>
        piece.Kind == "Context" ? $"{workspace.Name} {(piece.RelativeRoot.StartsWith("AGENTS", StringComparison.OrdinalIgnoreCase) ? "agents" : "context")}" : piece.DefaultName;

    /// <summary>The user chose another library folder in the dialog.</summary>
    public event Action<string>? LibraryChanged;

    /// <summary>The ticked pieces with the item name to save each under.</summary>
    public IEnumerable<(WorkspacePiece Piece, string Name)> Selected =>
        _rows.Where(r => r.IsChecked).Select(r => (r.Piece, r.Name));

    private void LoadLibrary(string library)
    {
        Library = library;
        FolderText.Text = library;
        FolderText.ToolTip = library;
        _items = ClaudeLibrary.Load(library);
        foreach (var row in _rows) row.Refresh(resetCheck: true);
    }

    private LibraryItem? Find(string name) =>
        _items.FirstOrDefault(i => string.Equals(i.Name, ClaudeLibrary.CleanName(name), StringComparison.OrdinalIgnoreCase));

    private void Change_Click(object sender, RoutedEventArgs e)
    {
        var folder = ClaudeLibrary.ChooseFolder(this, Library);
        if (folder == null || string.Equals(folder, Library, StringComparison.OrdinalIgnoreCase)) return;
        LoadLibrary(folder);
        LibraryChanged?.Invoke(folder);
    }

    private void Open_Click(object sender, RoutedEventArgs e) => ClaudeLibrary.OpenFolder(Library);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!Selected.Any())
        {
            MessageBox.Show(this, "Tick at least one piece to save.", "Save to the Claude library", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }

    /// <summary>One piece of the workspace with the name it will be saved under and what that means.</summary>
    public sealed class PieceRow : INotifyPropertyChanged
    {
        private readonly LibrarySaveDialog _owner;
        private string _name;
        private bool _isChecked;

        public PieceRow(LibrarySaveDialog owner, WorkspacePiece piece, string name)
        {
            _owner = owner;
            Piece = piece;
            _name = name;
        }

        public WorkspacePiece Piece { get; }
        public string Kind => Piece.Kind;
        public string Path => Piece.RelativeRoot;
        public string Status { get; private set; } = "";

        /// <summary>True when the latest version in the library already has these files.</summary>
        public bool IsUnchanged { get; private set; }

        public string Name
        {
            get => _name;
            set
            {
                _name = value;
                Refresh(resetCheck: false);
                Notify(nameof(Name));
            }
        }

        public bool IsChecked
        {
            get => _isChecked;
            set { _isChecked = value; Notify(nameof(IsChecked)); }
        }

        /// <summary>Works out what saving under the current name does; with <paramref name="resetCheck"/> ticks the changed pieces.</summary>
        public void Refresh(bool resetCheck)
        {
            var item = _owner.Find(_name);
            IsUnchanged = item != null && ClaudeLibrary.IsUnchanged(_owner._workspace, Piece, item.Latest);
            var origin = _owner._known.GetValueOrDefault(Piece.RelativeRoot);
            Status = item == null
                ? "New item in the library" + (origin != null ? $" (copied from {origin}, which is not in this library)" : "")
                : IsUnchanged
                    ? $"Same as {item.Latest.Label} of {item.Name}: nothing to save"
                    : $"Changed since {item.Latest.Label} of {item.Name}: saved as v{item.Latest.Number + 1}";
            Notify(nameof(Status));
            if (resetCheck) IsChecked = !IsUnchanged;
            else if (IsUnchanged) IsChecked = false;
        }

        private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
