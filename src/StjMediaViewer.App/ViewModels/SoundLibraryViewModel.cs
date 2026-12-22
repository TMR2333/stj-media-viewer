using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.ViewModels;

/// <summary>音效库一行（波形 + 名称 + 时长）。</summary>
public sealed partial class SoundRow : ObservableObject
{
    public SoundRow(SoundItem item)
    {
        Item = item;
        if (!string.IsNullOrWhiteSpace(item.WaveformPath) && File.Exists(item.WaveformPath))
        {
            var bmp = new BitmapImage();
            bmp.UriSource = new Uri(item.WaveformPath);
            Waveform = bmp;
        }
    }

    public SoundItem Item { get; }
    public string Name => Item.FileName;
    public string DurationText => Item.DurationText;
    public string Folder => Path.GetDirectoryName(Item.FullPath) ?? "";
    public Microsoft.UI.Xaml.Media.ImageSource? Waveform { get; }

    [ObservableProperty] private bool _isPlaying;
}

/// <summary>音效库：扫描文件夹、试听、拖到轨道。</summary>
public sealed partial class SoundLibraryViewModel : ObservableObject
{
    public static SoundLibraryViewModel Shared { get; } = new();

    public ObservableCollection<SoundRow> Sounds { get; } = new();
    public ObservableCollection<SoundRow> Track { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _status = "添加一个音效文件夹开始。";
    [ObservableProperty] private string _foldersText = "";

    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyVisibility => Sounds.Count == 0 && !IsBusy ? Visibility.Visible : Visibility.Collapsed;

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(BusyVisibility));
        OnPropertyChanged(nameof(EmptyVisibility));
    }

    private CancellationTokenSource? _scanCts;
    private int _loadVersion;

    public async Task LoadAsync()
    {
        var version = ++_loadVersion;
        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        IsBusy = true;
        Status = "正在扫描音效…";
        try
        {
            var folders = AppServices.Settings.Current.SoundLibraryFolders;
            FoldersText = folders.Count == 0 ? "还没有添加文件夹" : string.Join(" · ", folders);
            Sounds.Clear();
            var progress = new Progress<SoundItem>(item =>
            {
                if (version != _loadVersion || cts.IsCancellationRequested) return;
                Sounds.Add(new SoundRow(item));
                Status = $"正在扫描音效… 已加载 {Sounds.Count} 个";
            });
            var items = await SoundService.ScanAsync(folders, cts.Token, progress);
            if (version != _loadVersion) return;
            Sounds.Clear();
            foreach (var item in items) Sounds.Add(new SoundRow(item));
            Status = items.Count == 0
                ? (folders.Count == 0 ? "添加一个音效文件夹开始。" : "这些文件夹里没有找到音频文件。")
                : $"共 {items.Count} 个音效" + (SoundService.FfmpegPath is null ? "（未找到 ffmpeg，无法生成波形/时长）" : "");
        }
        catch (OperationCanceledException)
        {
            if (version == _loadVersion) Status = "扫描已取消。";
        }
        catch (Exception ex)
        {
            if (version == _loadVersion) Status = "扫描音效失败：" + ex.Message;
            Log.Warn("扫描音效失败", ex);
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsBusy = false;
                _scanCts = null;
                OnPropertyChanged(nameof(EmptyVisibility));
            }
            cts.Dispose();
        }
    }

    public void AddFolder(string folder)
    {
        var folders = AppServices.Settings.Current.SoundLibraryFolders;
        if (folders.Any(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase))) return;
        folders.Add(folder);
        _ = AppServices.Settings.SaveAsync();
        _ = LoadAsync();
    }

    public void RemoveAllFolders()
    {
        _loadVersion++;
        _scanCts?.Cancel();
        _scanCts = null;
        IsBusy = false;
        AppServices.Settings.Current.SoundLibraryFolders.Clear();
        _ = AppServices.Settings.SaveAsync();
        Sounds.Clear();
        Track.Clear();
        Status = "已清空音效文件夹。";
        OnPropertyChanged(nameof(EmptyVisibility));
    }

    public void StopPreview() => SoundService.Stop();

    public void Play(SoundRow row)
    {
        SoundService.Play(row.Item.FullPath);
        foreach (var s in Sounds) s.IsPlaying = ReferenceEquals(s, row) && SoundService.PlayingPath is not null;
        Status = $"试听：{row.Name}";
    }

    public void AddToTrack(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(path) || !SoundService.IsAudio(path)) continue;
            if (Track.Any(t => string.Equals(t.Item.FullPath, path, StringComparison.OrdinalIgnoreCase))) continue;
            var item = Sounds.FirstOrDefault(s => string.Equals(s.Item.FullPath, path, StringComparison.OrdinalIgnoreCase))
                       ?? new SoundRow(new SoundItem(path, Path.GetFileName(path), 0, null));
            Track.Add(item);
            added++;
        }
        if (added > 0) Status = $"已加到轨道：{added} 个音效（共 {Track.Count} 个）";
    }

    public void ClearTrack()
    {
        Track.Clear();
        Status = "轨道已清空。";
    }
}