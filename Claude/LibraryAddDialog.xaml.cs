using System.Windows;

namespace HB.Claude;

/// <summary>Picks the contexts and skills to copy into an open workspace.</summary>
public partial class LibraryAddDialog : Window
{
    public LibraryAddDialog(string library, Workspace workspace)
    {
        InitializeComponent();
        Intro.Text = $"Tick the contexts and skills to copy into {workspace.Name}. " +
                     "Their files go into the workspace folder, where Claude reads them.";
        Picker.Load(library);
        Picker.LibraryChanged += folder => LibraryChanged?.Invoke(folder);
    }

    /// <summary>The user chose another library folder in the dialog.</summary>
    public event Action<string>? LibraryChanged;

    public IEnumerable<LibraryVersion> Selected => Picker.Selected;

    private void Add_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
