using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using StjMediaViewer.App.Services;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Util;
using Windows.ApplicationModel.DataTransfer;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 音效库：扫描音频文件夹 → 波形缩略图 → 点击试听 → 拖到"音效轨道"。
/// 轨道是试听/暂存区，不是多轨编辑器；拖出去到 DAW/剪辑软件仍然走本页的拖拽数据。
/// </summary>
public sealed partial class SoundLibraryPage : Page
{
    public SoundLibraryViewModel ViewModel => SoundLibraryViewModel.Shared;

    public SoundLibraryPage()
    {
        InitializeComponent();
        Unloaded += (_, _) => SoundService.Stop();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
        SoundGrid.ItemsSource = ViewModel.Sounds;
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            ViewModel.AddFolder(folder.Path);
            SoundGrid.ItemsSource = ViewModel.Sounds;
        }
        catch (Exception ex) { Log.Warn("添加音效文件夹失败", ex); }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadAsync();

    private void ClearFolders_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.RemoveAllFolders();
        SoundGrid.ItemsSource = ViewModel.Sounds;
    }

    private void ClearTrack_Click(object sender, RoutedEventArgs e) => ViewModel.ClearTrack();

    private void SoundGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SoundRow row) ViewModel.Play(row);
    }

    private void TrackList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SoundRow row) ViewModel.Play(row);
    }

    private void SoundGrid_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        try
        {
            var rows = e.Items.OfType<SoundRow>().ToList();
            if (rows.Count == 0) { e.Cancel = true; return; }
            var files = new List<Windows.Storage.StorageFile>();
            foreach (var row in rows)
            {
                var file = DragFileCache.Take(row.Item.FullPath);
                if (file is not null) files.Add(file);
            }
            if (files.Count == 0) { e.Cancel = true; return; }
            e.Data.SetStorageItems(files);
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            e.Data.Properties.Description = string.Join(", ", rows.Select(r => r.Name).Take(3));
        }
        catch (Exception ex)
        {
            Log.Warn("拖拽音效失败", ex);
            e.Cancel = true;
        }
    }

    private void TrackList_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems) ||
            e.DataView.Contains(StandardDataFormats.Text))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "加入音效轨道";
        }
    }

    private async void TrackList_Drop(object sender, DragEventArgs e)
    {
        try
        {
            var paths = new List<string>();
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                paths.AddRange(items.OfType<Windows.Storage.StorageFile>().Select(f => f.Path));
            }
            if (paths.Count == 0 && e.DataView.Contains(StandardDataFormats.Text))
            {
                var text = await e.DataView.GetTextAsync();
                paths.AddRange(text.Split('\r', '\n', StringSplitOptions.RemoveEmptyEntries));
            }
            ViewModel.AddToTrack(paths);
        }
        catch (Exception ex) { Log.Warn("音效拖入轨道失败", ex); }
    }
}
