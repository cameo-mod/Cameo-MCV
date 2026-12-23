using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;

namespace CameoMCV.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var version = typeof(MainWindow).Assembly.GetName().Version;
        if (version is { Major: > 1 } or { Minor: > 0 })
            Title = $"Cameo-MCV v{version.ToString(3)}";
        var log = this.FindControl<TextBox>("LogBox")!;
        log.TextChanged += (_, _) => log.CaretIndex = log.Text?.Length ?? 0;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private MainViewModel Model => (MainViewModel)DataContext!;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is MainViewModel model && e.CloseReason == WindowCloseReason.WindowClosing && !model.ConfirmClose())
            e.Cancel = true;
        base.OnClosing(e);
    }

    // The settings controls write straight into the profile; this saves it.
    private void OnSettingChanged(object? sender, RoutedEventArgs e)
    {
        if (IsLoaded && DataContext is MainViewModel model)
            model.Changed();
    }

    private async void OnImportIni(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Pick the old server-config.ini",
            FileTypeFilter = new[] { new FilePickerFileType("Server config") { Patterns = new[] { "*.ini" } } },
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            Import(path);
    }

    public void Import(string path)
    {
        var model = Model;
        model.ImportIni(path);

        // Several controls bind straight to the profile object, which is the same one as before,
        // so rebind the window to show what was imported.
        DataContext = null;
        DataContext = model;
    }

    private async void OnPickLibrary(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for downloaded builds" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            Model.SetLibraryFolder(path);
    }
}
