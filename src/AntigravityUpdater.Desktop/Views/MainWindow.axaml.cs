using AntigravityUpdater.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace AntigravityUpdater.Desktop.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        PropertyChanged += OnWindowPropertyChanged;
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty || WindowShell is null)
            return;

        var isMaximized = WindowState == WindowState.Maximized;
        WindowShell.CornerRadius = isMaximized ? new CornerRadius(0) : new CornerRadius(16);
        WindowShell.BorderThickness = isMaximized ? new Thickness(0) : new Thickness(1);

        if (MaximizeIcon is not null && RestoreIcon is not null)
        {
            MaximizeIcon.IsVisible = !isMaximized;
            RestoreIcon.IsVisible = isMaximized;
        }

        if (MaximizeButton is not null)
        {
            ToolTip.SetTip(MaximizeButton, isMaximized ? "Restore" : "Maximize");
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if ((e.Key == Key.Q || e.Key == Key.W) && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is Visual visual &&
            visual.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            return;
        }

        BeginMoveDrag(e);
    }

    private void OnResizeEdgePressed(object? sender, PointerPressedEventArgs e)
    {
        if (WindowState != WindowState.Normal ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            sender is not Control { Tag: string edgeTag })
        {
            return;
        }

        if (Enum.TryParse<WindowEdge>(edgeTag, out var edge))
        {
            BeginResizeDrag(edge, e);
        }
    }

    private void OnMinimizeClicked(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeClicked(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void OnQuitClicked(object? sender, RoutedEventArgs e) => Close();

    private async void OnBrowseClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        IStorageFolder? suggestedStart = null;
        if (!string.IsNullOrWhiteSpace(vm.InstallRootPath) && Directory.Exists(vm.InstallRootPath))
        {
            suggestedStart = await StorageProvider.TryGetFolderFromPathAsync(vm.InstallRootPath);
        }

        var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Antigravity Environment Folder",
            AllowMultiple = false,
            SuggestedStartLocation = suggestedStart
        });

        if (selected.Count > 0)
        {
            var localPath = selected[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                vm.InstallRootPath = localPath;
                vm.AppendLog($"Environment path changed to: {localPath}");
            }
        }
    }
}
