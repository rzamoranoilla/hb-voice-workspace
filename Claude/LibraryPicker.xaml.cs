using System.Windows;
using System.Windows.Controls;

namespace HB.Claude;

/// <summary>A list of the library's items to tick, each with the version to copy.</summary>
public partial class LibraryPicker : UserControl
{
    private List<LibraryItem> _items = new();

    public LibraryPicker()
    {
        InitializeComponent();
    }

    /// <summary>The library folder shown; the owner saves it when <see cref="LibraryChanged"/> fires.</summary>
    public string Library { get; private set; } = ClaudeLibrary.DefaultFolder;

    public event Action<string>? LibraryChanged;

    public void Load(string library)
    {
        Library = library;
        FolderText.Text = library;
        FolderText.ToolTip = library;
        _items = ClaudeLibrary.Load(library);
        ItemList.ItemsSource = _items;
        EmptyHint.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The ticked items with the version chosen for each.</summary>
    public IEnumerable<LibraryVersion> Selected =>
        _items.Where(i => i.IsSelected).Select(i => i.SelectedVersion ?? i.Latest);

    private void Change_Click(object sender, RoutedEventArgs e)
    {
        var folder = ClaudeLibrary.ChooseFolder(Window.GetWindow(this), Library);
        if (folder == null || string.Equals(folder, Library, StringComparison.OrdinalIgnoreCase)) return;
        Load(folder);
        LibraryChanged?.Invoke(folder);
    }

    private void Open_Click(object sender, RoutedEventArgs e) => ClaudeLibrary.OpenFolder(Library);
}
