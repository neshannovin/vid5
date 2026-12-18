using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using BatchVideoStudio.Services;
using BatchVideoStudio.ViewModels;

namespace BatchVideoStudio;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;
        _vm.Log.CollectionChanged += OnLogChanged;
        Loaded += async (_, _) => await _vm.InitializeAsync();
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && LogList.Items.Count > 0)
        {
            LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_vm.ConfirmClose()) e.Cancel = true;
        base.OnClosing(e);
    }

    private static string[] DroppedPaths(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            ? paths
            : Array.Empty<string>();

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && _vm.IsIdle ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        var paths = DroppedPaths(e);
        if (paths.Length == 0 || !_vm.IsIdle) return;
        await _vm.AddSourcesAsync(MediaTools.ExpandPaths(paths));
    }

    private async void Replacements_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var paths = DroppedPaths(e);
        if (paths.Length == 0 || !_vm.IsIdle) return;
        await _vm.AddReplacementsAsync(MediaTools.ExpandPaths(paths));
    }
}
