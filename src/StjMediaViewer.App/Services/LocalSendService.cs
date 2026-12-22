using CommunityToolkit.Mvvm.ComponentModel;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.LocalSend;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using StjMediaViewer.Core.Write;

namespace StjMediaViewer.App.Services;

/// <summary>
/// LocalSend 远程导入 / 素材网址分享的应用层封装：
/// 负责按设置启停接收服务、接收后复用本地导入管线入素材库（或临时素材库），
/// 以及把选中的部分素材（含 XMP 边车）通过明文 HTTP 分享下载链接。
/// </summary>
public sealed partial class LocalSendService : ObservableObject
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LocalSendMediaServer? _server;
    private LocalSendDiscovery? _discovery;
    private LocalSendShareServer? _share;

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusText = "远程导入未启用";
    [ObservableProperty] private string _addressText = "";
    [ObservableProperty] private string _aliasText = "";
    [ObservableProperty] private string _pinText = "无 PIN";
    [ObservableProperty] private string _receivedText = "还没有收到文件";
    [ObservableProperty] private string _peerText = "";

    /// <summary>收到并入库完成时触发（UI 线程）。</summary>
    public event Action? Received;
    public event Action? StateChanged;

    public string InboxRoot => Path.Combine(StjMediaViewer.Core.Settings.AppPaths.AppDataDirectory, "LocalSend", "Inbox");

    public LocalSendShareServer? ActiveShare => _share;
    public string ShareUrl => _share?.PageUrl ?? "";
    public string ShareBaseUrl => _share?.BaseUrl ?? "";

    public static string ResolveAlias()
    {
        var alias = AppServices.Settings.Current.LocalSend.Alias;
        if (!string.IsNullOrWhiteSpace(alias)) return alias.Trim();
        try
        {
            var user = Environment.UserName;
            if (!string.IsNullOrWhiteSpace(user)) return user;
        }
        catch { }
        return "STJ Media Viewer";
    }

    public static int ResolvePort()
    {
        var port = AppServices.Settings.Current.LocalSend.Port;
        return port is >= 1024 and <= 65535 ? port : LocalSendJson.DefaultPort;
    }

    public static string? ResolvePin()
    {
        var pin = AppServices.Settings.Current.LocalSend.Pin;
        return string.IsNullOrWhiteSpace(pin) ? null : pin.Trim();
    }

    public async Task StartIfEnabledAsync()
    {
        if (AppServices.IsDemoMode) return;
        if (!AppServices.Settings.Current.LocalSend.Enabled)
        {
            OnUi(() => { IsRunning = false; StatusText = "远程导入未启用"; AddressText = ""; });
            return;
        }
        await StartAsync().ConfigureAwait(false);
    }

    public async Task StartAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            StopInternal();
            var settings = AppServices.Settings.Current.LocalSend;
            var alias = ResolveAlias();
            var port = ResolvePort();
            var pin = ResolvePin();
            var certDir = Path.Combine(StjMediaViewer.Core.Settings.AppPaths.AppDataDirectory, "LocalSend");
            try
            {
                var server = new LocalSendMediaServer(alias, port, pin, InboxRoot, certDir);
                server.BatchCompleted += OnBatchCompleted;
                server.PeerRegistered += OnPeerRegistered;
                server.Start();
                var discovery = new LocalSendDiscovery(() => server.BuildInfo(announce: true));
                discovery.PeerDiscovered += OnPeerDiscovered;
                discovery.Start();
                _server = server;
                _discovery = discovery;
                var ip = LocalSendNet.GetPreferredLanIp();
                OnUi(() =>
                {
                    IsRunning = true;
                    StatusText = "远程导入运行中";
                    AddressText = $"https://{ip}:{server.Port}";
                    AliasText = alias;
                    PinText = pin is null ? "无 PIN（局域网内可直接发送）" : $"PIN {pin}";
                    PeerText = "";
                });
                Log.Info($"[localsend] 远程导入已启动 https://{ip}:{server.Port} alias={alias}");
            }
            catch (Exception ex)
            {
                StopInternal();
                Log.Warn("[localsend] 启动失败", ex);
                OnUi(() => { IsRunning = false; StatusText = "启动失败：" + ex.Message; AddressText = ""; });
            }
            StateChanged?.Invoke();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Stop()
    {
        _gate.Wait();
        try
        {
            StopInternal();
            OnUi(() => { IsRunning = false; StatusText = "远程导入已停止"; AddressText = ""; });
            StateChanged?.Invoke();
        }
        finally { _gate.Release(); }
    }

    public async Task RestartAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { StopInternal(); }
        finally { _gate.Release(); }
        if (AppServices.Settings.Current.LocalSend.Enabled)
            await StartAsync().ConfigureAwait(false);
        else
            OnUi(() => { IsRunning = false; StatusText = "远程导入未启用"; AddressText = ""; });
    }

    private void StopInternal()
    {
        try { _discovery?.Dispose(); } catch { }
        _discovery = null;
        if (_server is not null)
        {
            _server.BatchCompleted -= OnBatchCompleted;
            _server.PeerRegistered -= OnPeerRegistered;
            try { _server.Dispose(); } catch { }
        }
        _server = null;
    }

    // ==================================================================================
    //  接收 → 自动入库（或临时素材库），复用本地导入的选项与管线
    // ==================================================================================
    private void OnPeerRegistered(LocalSendDeviceInfo info, string ip)
        => OnUi(() => PeerText = $"发现设备：{info.Alias}（{ip}）");

    private void OnPeerDiscovered(LocalSendDeviceInfo info, string ip)
        => OnUi(() => PeerText = $"发现设备：{info.Alias}（{ip}）");

    private void OnBatchCompleted(LocalSendIncomingBatch batch)
    {
        _ = Task.Run(async () =>
        {
            try { await IngestAsync(batch).ConfigureAwait(false); }
            catch (Exception ex)
            {
                Log.Warn("[localsend] 接收后入库失败", ex);
                OnUi(() => { ReceivedText = "接收成功但入库失败：" + ex.Message; });
            }
        });
    }

    private async Task IngestAsync(LocalSendIncomingBatch batch)
    {
        var files = batch.Files
            .Where(f => string.IsNullOrWhiteSpace(f.Error)
                        && !string.IsNullOrWhiteSpace(f.FinalPath)
                        && File.Exists(f.FinalPath))
            .ToList();
        if (files.Count == 0) return;

        var sessionDir = Path.GetDirectoryName(files[0].FinalPath)!;
        var vm = ImportViewModel.Shared;
        var destination = vm.DestinationRoot;
        if (string.IsNullOrWhiteSpace(destination))
        {
            try
            {
                var libs = await AppServices.Library.GetLibrariesAsync().ConfigureAwait(false);
                destination = libs.FirstOrDefault()?.Path ?? "";
            }
            catch { }
        }
        if (string.IsNullOrWhiteSpace(destination))
            destination = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

        bool useTemp = AppServices.Settings.Current.LocalSend.ReceiveToTempLibrary || vm.UseTempLibrary;
        TempLibraryInfo? tempInfo = null;
        string targetRoot;
        if (useTemp)
        {
            tempInfo = await AppServices.TempLibraries.CreateAsync(destination, "LocalSend").ConfigureAwait(false);
            targetRoot = tempInfo.RootPath;
        }
        else
        {
            targetRoot = destination;
        }

        var options = new ImportOptions
        {
            DestinationRoot = targetRoot,
            SubfolderTemplate = string.IsNullOrWhiteSpace(vm.SubfolderTemplate) ? null : vm.SubfolderTemplate,
            GeoClusterRadiusMeters = vm.GeoRadiusMeters > 0 ? vm.GeoRadiusMeters : 500,
            CopyInsteadOfMove = vm.CopyInsteadOfMove,
            IncludeSidecars = vm.IncludeSidecars,
            SkipExisting = vm.SkipExisting,
            VerifyAfterCopy = vm.VerifyAfterCopy,
            StrictVerify = vm.StrictVerify,
            IndexAfterCopy = vm.IndexAfterCopy,
        };

        var plan = await AppServices.Import.BuildPlanAsync(sessionDir, options).ConfigureAwait(false);
        foreach (var group in plan.Groups) group.IsSelected = true;
        var report = await AppServices.Import.ExecuteAsync(plan).ConfigureAwait(false);

        if (tempInfo is not null)
        {
            try
            {
                var roots = await AppServices.Library.GetLibrariesAsync().ConfigureAwait(false);
                var tempRoot = roots.FirstOrDefault(r => string.Equals(r.Id, tempInfo.Id, StringComparison.OrdinalIgnoreCase));
                if (tempRoot is not null)
                    await AppServices.Library.ScanLibraryAsync(tempRoot, AppServices.NewScanOptions()).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Warn("[localsend] 临时库扫描失败", ex); }
        }

        // 清理每会话的接收暂存目录
        try
        {
            if (Directory.Exists(sessionDir) && sessionDir.StartsWith(InboxRoot, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(sessionDir, recursive: true);
        }
        catch (Exception ex) { Log.Warn("[localsend] 清理接收暂存失败", ex); }

        var copied = report.FilesCopied + report.FilesSkipped;
        var sender = string.IsNullOrWhiteSpace(batch.Sender.Alias) ? batch.SenderIp : batch.Sender.Alias;
        Log.Info($"[localsend] 接收 {files.Count} 个文件（复制 {report.FilesCopied}，跳过 {report.FilesSkipped}）→ {targetRoot}");
        OnUi(() =>
        {
            ReceivedText = $"已接收来自 {sender} 的 {files.Count} 个文件（入库 {copied}）→ " +
                           (tempInfo is not null ? "临时素材库 " + tempInfo.Name : targetRoot);
            Received?.Invoke();
            AppEvents.RaiseLibraryContentChanged();
            AppEvents.SetStatus($"LocalSend 接收完成：{files.Count} 个文件 · 入库 {copied} 个");
            if (tempInfo is not null) Views.ShellPage.Current?.OpenTempLibrary(tempInfo);
        });
    }

    // ==================================================================================
    //  选中素材网址分享（Reverse Download API + XMP 边车）
    // ==================================================================================
    public async Task<LocalSendShareServer?> StartShareAsync(IReadOnlyList<MediaAsset> assets, CancellationToken ct = default)
    {
        if (assets.Count == 0)
        {
            AppEvents.SetError("请先选择要分享的素材");
            return null;
        }

        StopShare();
        var items = new List<LocalSendShareItem>();
        var includeXmp = AppServices.Settings.Current.LocalSend.ShareIncludeXmp;
        foreach (var asset in assets)
        {
            if (string.IsNullOrWhiteSpace(asset.FullPath) || !File.Exists(asset.FullPath)) continue;
            items.Add(new LocalSendShareItem
            {
                Path = asset.FullPath,
                DisplayName = asset.FileName,
                Category = asset.Kind == MediaKind.Video ? "视频" : "图片",
            });
            if (!includeXmp) continue;
            try
            {
                var xmpPath = XmpWriter.ResolveSidecarPath(asset);
                if (!File.Exists(xmpPath))
                    await AppServices.Xmp.WriteSidecarAsync(asset, ct).ConfigureAwait(false);
                if (File.Exists(xmpPath))
                    items.Add(new LocalSendShareItem
                    {
                        Path = xmpPath,
                        DisplayName = Path.GetFileName(xmpPath),
                        Category = "XMP",
                    });
            }
            catch (Exception ex) { Log.Warn($"[localsend] 生成 XMP 边车失败：{asset.FileName}", ex); }
        }

        if (items.Count == 0)
        {
            AppEvents.SetError("所选素材都不存在");
            return null;
        }

        try
        {
            var server = new LocalSendShareServer(
                ResolveAlias(), ResolvePin(), _server?.Fingerprint ?? "stj-share", 0);
            server.StateChanged += () => StateChanged?.Invoke();
            server.Start(items);
            _share = server;
            StateChanged?.Invoke();
            Log.Info($"[localsend] 分享已启动：{server.PageUrl}（{items.Count} 个文件）");
            return server;
        }
        catch (Exception ex)
        {
            Log.Warn("[localsend] 启动分享失败", ex);
            AppEvents.SetError("启动分享失败：" + ex.Message);
            return null;
        }
    }

    public void StopShare()
    {
        if (_share is null) return;
        try { _share.Dispose(); } catch { }
        _share = null;
        StateChanged?.Invoke();
    }

    private static void OnUi(Action action)
    {
        try
        {
            var queue = App.MainWindow?.DispatcherQueue;
            if (queue is null || queue.HasThreadAccess) action();
            else queue.TryEnqueue(() => { try { action(); } catch (Exception ex) { Log.Warn("[localsend] UI 更新失败", ex); } });
        }
        catch (Exception ex) { Log.Warn("[localsend] 派发 UI 失败", ex); }
    }
}
