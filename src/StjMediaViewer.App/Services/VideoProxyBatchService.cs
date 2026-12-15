using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Services;

/// <summary>
/// 视频目录/素材库的「高规格视频」扫描与快速预览代理批量生成。
/// 先扫描（只读索引，不写代理），用户确认后再批量调用 VideoProxyService 生成，可取消。
/// </summary>
public sealed partial class VideoProxyBatchService : ObservableObject
{
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _isBuilding;
    [ObservableProperty] private string _statusText = "还没有扫描";
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private double _percent;
    [ObservableProperty] private string _currentFile = "";

    public ObservableCollection<VideoProxyCandidate> Candidates { get; } = new();

    private CancellationTokenSource? _cts;

    public bool CanScan => !IsScanning && !IsBuilding;
    public bool CanBuild => !IsScanning && !IsBuilding && Candidates.Count > 0;

    partial void OnIsScanningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanScan));
        OnPropertyChanged(nameof(CanBuild));
    }

    partial void OnIsBuildingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanScan));
        OnPropertyChanged(nameof(CanBuild));
    }

    public sealed record VideoProxyCandidate(string Path, string FileName, string Reason, bool HasProxy);

    public static bool IsHighSpec(MediaAsset a)
    {
        var settings = AppServices.Settings.Current.VideoProxy;
        var codec = (a.VideoCodec ?? "").ToUpperInvariant();
        if (codec.Contains("PRODRES") || codec.Contains("PRORES") || codec.Contains("DNX") ||
            codec.Contains("RAW") || codec.Contains("HEVC") || codec.Contains("H265") ||
            codec.Contains("H.265") || codec.Contains("AV1"))
            return true;
        if (a.BitDepth is > 8) return true;
        if (a.IsLog == true) return true;
        var transfer = (a.TransferCharacteristics ?? "").ToUpperInvariant();
        if (transfer.Contains("PQ") || transfer.Contains("HLG")) return true;
        if (settings.HighSpecMinWidth > 0 &&
            (a.Width is > 0 && a.Width >= settings.HighSpecMinWidth ||
             a.Width is > 0 && a.Height is > 0 && (long)a.Width * a.Height >= 8_000_000L))
            return true;
        return false;
    }

    public static string Describe(MediaAsset a)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(a.VideoCodec)) parts.Add(a.VideoCodec!);
        if (a.BitDepth is { } bits) parts.Add($"{bits}-bit");
        if (a.Width is > 0 && a.Height is > 0) parts.Add($"{a.Width}×{a.Height}");
        if (a.IsLog == true) parts.Add("Log");
        var transfer = a.TransferCharacteristics;
        if (!string.IsNullOrWhiteSpace(transfer) &&
            (transfer.Contains("PQ", StringComparison.OrdinalIgnoreCase) ||
             transfer.Contains("HLG", StringComparison.OrdinalIgnoreCase)))
            parts.Add(transfer);
        return parts.Count == 0 ? "高规格" : string.Join(" · ", parts);
    }

    public async Task ScanAsync()
    {
        if (IsScanning || IsBuilding) return;
        IsScanning = true;
        StatusText = "正在扫描素材库中的视频…";
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            var assets = await AppServices.Store.QueryAsync(new AssetQuery
            {
                Kinds = { MediaKind.Video },
                Limit = 1_000_000,
            }, ct).ConfigureAwait(false);
            var proxies = new List<VideoProxyCandidate>();
            int total = 0, missing = 0;
            foreach (var a in assets)
            {
                if (string.IsNullOrWhiteSpace(a.FullPath)) continue;
                total++;
                try { if (!File.Exists(a.FullPath)) { missing++; continue; } } catch { missing++; continue; }
                if (!IsHighSpec(a)) continue;
                bool hasProxy = false;
                try
                {
                    var path = AppServices.VideoProxy.ProxyPathFor(a.FullPath);
                    hasProxy = File.Exists(path) && new FileInfo(path).Length > 4096;
                }
                catch { }
                proxies.Add(new VideoProxyCandidate(a.FullPath, a.FileName, Describe(a), hasProxy));
            }

            if (ct.IsCancellationRequested) return;
            var missingProxy = proxies.Count(p => !p.HasProxy);
            OnUi(() =>
            {
                Candidates.Clear();
                foreach (var p in proxies) Candidates.Add(p);
                SummaryText = $"扫描到 {total} 个视频，其中高规格 {proxies.Count} 个；已有代理 {proxies.Count - missingProxy} 个，还需生成 {missingProxy} 个" +
                              (missing > 0 ? $"（{missing} 个文件不存在已跳过）" : "");
                StatusText = proxies.Count == 0 ? "没有扫描到高规格视频" : "扫描完成，可以批量生成预览代理";
                OnPropertyChanged(nameof(CanBuild));
            });
            Log.Info($"[proxy-batch] 扫描完成 total={total} highSpec={proxies.Count} need={missingProxy}");
        }
        catch (OperationCanceledException)
        {
            OnUi(() => StatusText = "扫描已取消");
        }
        catch (Exception ex)
        {
            Log.Warn("[proxy-batch] 扫描失败", ex);
            OnUi(() => StatusText = "扫描失败：" + ex.Message);
        }
        finally
        {
            IsScanning = false;
        }
    }

    public async Task BuildAsync()
    {
        if (IsBuilding || IsScanning) return;
        if (Candidates.Count == 0)
        {
            OnUi(() => StatusText = "请先扫描高规格视频");
            return;
        }
        if (!AppServices.VideoProxy.IsAvailable)
        {
            OnUi(() => StatusText = "ffmpeg 不可用：请先在「工具链与缓存」里指定 ffmpeg.exe");
            return;
        }
        IsBuilding = true;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var todo = Candidates.Where(c => !c.HasProxy && File.Exists(c.Path)).ToList();
        if (todo.Count == 0)
        {
            OnUi(() => { StatusText = "所有高规格视频都已有预览代理"; IsBuilding = false; });
            return;
        }
        OnUi(() =>
        {
            Percent = 0;
            CurrentFile = "";
            StatusText = $"开始生成预览代理：0/{todo.Count}";
        });
        int ok = 0, fail = 0, index = 0;
        try
        {
            foreach (var candidate in todo)
            {
                ct.ThrowIfCancellationRequested();
                index++;
                var fileName = candidate.FileName;
                OnUi(() => CurrentFile = fileName);
                string? result = null;
                try
                {
                    result = await AppServices.VideoProxy.EnsureProxyAsync(candidate.Path, null, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log.Warn($"[proxy-batch] 生成失败 {candidate.Path}", ex); }
                if (!string.IsNullOrEmpty(result)) ok++; else fail++;
                var done = index;
                OnUi(() =>
                {
                    Percent = done * 100.0 / todo.Count;
                    StatusText = $"正在生成预览代理：{done}/{todo.Count}（成功 {ok}，失败 {fail}）";
                });
            }
            OnUi(() =>
            {
                StatusText = $"代理生成完成：成功 {ok}，失败 {fail}";
                CurrentFile = "";
            });
            await ScanAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            OnUi(() => StatusText = $"生成已取消（成功 {ok}，失败 {fail}）");
        }
        finally
        {
            IsBuilding = false;
        }
    }

    public void Cancel()
    {
        try { _cts?.Cancel(); } catch { }
    }

    private static void OnUi(Action action)
    {
        try
        {
            var queue = App.MainWindow?.DispatcherQueue;
            if (queue is null || queue.HasThreadAccess) action();
            else queue.TryEnqueue(() => action());
        }
        catch { }
    }
}
