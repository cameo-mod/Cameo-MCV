using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace CameoMCV.App;

public partial class MainWindow : Window
{
    private FleetViewModel? _fleet;
    private bool _rebinding;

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

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_fleet is null && DataContext is MainViewModel model)
        {
            _fleet = model.Fleet;
            _fleet.PageChanged += page => Dispatcher.UIThread.Post(() => Rebind(page));
        }
    }

    /// <summary>
    /// Several controls bind straight to a settings object, so the whole window is rebound to show
    /// another server, or the same one after its settings changed underneath.
    /// </summary>
    private void Rebind(MainViewModel page)
    {
        _rebinding = true;
        DataContext = null;
        DataContext = page;
        _rebinding = false;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is MainViewModel model && e.CloseReason == WindowCloseReason.WindowClosing && !model.Fleet.ConfirmClose())
            e.Cancel = true;
        base.OnClosing(e);
    }

    // The settings controls write straight into the profile; this saves it.
    private void OnSettingChanged(object? sender, RoutedEventArgs e)
    {
        if (IsLoaded && !_rebinding && DataContext is MainViewModel model)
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
        Rebind(model);
    }

    private void OnEditServer(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ServerRow row })
        {
            Model.Fleet.Show(row.Server);
            this.FindControl<TabControl>("Tabs")!.SelectedIndex = 0;
        }
    }

    private async void OnAddBuildFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder with an unpacked Cameo build" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            Model.AddBuildFolder(path);
    }

    private async void OnPickLibrary(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for downloaded builds" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            Model.SetLibraryFolder(path);
    }
}
