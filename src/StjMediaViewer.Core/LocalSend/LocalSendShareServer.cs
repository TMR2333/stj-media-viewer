using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.Core.LocalSend;

/// <summary>
/// 素材网址导出：明文 HTTP 分享服务（浏览器友好，不要求自签证书）。
/// 实现 LocalSend v2 的反向下载接口：prepare-download / download，并提供 HTML 索引页。
/// </summary>
public sealed class LocalSendShareServer : IDisposable
{
    private readonly object _gate = new();
    private readonly List<ShareEntry> _entries = new();
    private readonly string _alias;
    private readonly string? _pin;
    private readonly string _fingerprint;
    private readonly int _preferredPort;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public string SessionId { get; } = Guid.NewGuid().ToString("N");
    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;
    public string? LastError { get; private set; }

    public event Action? StateChanged;

    public LocalSendShareServer(string alias, string? pin, string fingerprint, int preferredPort = 0)
    {
        _alias = string.IsNullOrWhiteSpace(alias) ? "STJ Media Viewer" : alias.Trim();
        _pin = string.IsNullOrWhiteSpace(pin) ? null : pin.Trim();
        _fingerprint = fingerprint;
        _preferredPort = preferredPort;
    }

    public string BaseUrl => $"http://{LocalSendNet.GetPreferredLanIp()}:{Port}";
    public string PageUrl => $"{BaseUrl}/?sessionId={SessionId}";

    public sealed class ShareEntry
    {
        public string Id { get; init; } = "";
        public string Path { get; init; } = "";
        public string FileName { get; init; } = "";
        public long Size { get; init; }
        public string FileType { get; init; } = "application/octet-stream";
        public string? Sha256 { get; set; }
        public string? Category { get; init; }
    }

    public IReadOnlyList<ShareEntry> Entries
    {
        get { lock (_gate) return _entries.ToList(); }
    }

    /// <summary>开始分享（同一时间只保留一份分享列表；再次调用会替换旧列表）。</summary>
    public void Start(IReadOnlyList<LocalSendShareItem> items)
    {
        if (items is null || items.Count == 0) throw new ArgumentException("没有可分享的文件", nameof(items));

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            _entries.Clear();
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.Path) || !File.Exists(item.Path)) continue;
                var name = MakeUniqueName(SafeName(item.DisplayName, item.Path), usedNames);
                var info = new FileInfo(item.Path);
                _entries.Add(new ShareEntry
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    Path = item.Path,
                    FileName = name,
                    Size = info.Length,
                    FileType = GuessContentType(name),
                    Category = item.Category,
                });
            }
            if (_entries.Count == 0) throw new InvalidOperationException("所选文件都不存在");
        }

        if (_listener is not null) return; // 已在监听，只需替换清单

        TcpListener? listener = null;
        try
        {
            if (_preferredPort > 0)
            {
                try
                {
                    listener = new TcpListener(IPAddress.Any, _preferredPort);
                    listener.Start();
                }
                catch (SocketException)
                {
                    try { listener?.Stop(); } catch { }
                    listener = null;
                }
            }
            if (listener is null)
            {
                listener = new TcpListener(IPAddress.Any, 0);
                listener.Start();
            }
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _listener = listener;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _ = Task.Run(() => AcceptLoopAsync(listener, ct), CancellationToken.None);
            Log.Info($"[localsend] share server started on http://0.0.0.0:{Port} entries={Entries.Count}");
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.Warn("[localsend] share server start failed", ex);
            try { listener?.Stop(); } catch { }
            _listener = null;
            throw;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _listener = null;
        _cts = null;
        lock (_gate) _entries.Clear();
        Log.Info("[localsend] share server stopped");
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }
            _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromMinutes(30));
                var req = await SimpleHttp.ReadRequestAsync(stream, timeoutCts.Token).ConfigureAwait(false);
                if (req is null) return;
                await HandleRequestAsync(stream, req, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
            catch (Exception ex)
            {
                Log.Warn("[localsend] share request failed", ex);
            }
        }
    }

    private async Task HandleRequestAsync(Stream stream, SimpleHttpRequest req, CancellationToken ct)
    {
        var path = req.Path.TrimEnd('/');
        if (path.Length == 0) path = "/";

        if (req.Method == "GET" && (path == "/" || path == "/index.html"))
        {
            await SimpleHttp.WriteTextAsync(stream, 200, "text/html; charset=utf-8", BuildIndexHtml(req.QueryValue("sessionId")), ct).ConfigureAwait(false);
            return;
        }

        if (req.Method == "POST" && path == "/api/localsend/v2/prepare-download")
        {
            await HandlePrepareDownloadAsync(stream, req, ct).ConfigureAwait(false);
            return;
        }

        if (req.Method == "GET" && path == "/api/localsend/v2/download")
        {
            await HandleDownloadAsync(stream, req, ct).ConfigureAwait(false);
            return;
        }

        if (req.Method == "GET" && path == "/api/localsend/v2/info")
        {
            var info = BuildInfo();
            await SimpleHttp.WriteJsonAsync(stream, 200, info, ct).ConfigureAwait(false);
            return;
        }

        await SimpleHttp.WriteEmptyAsync(stream, 404, null, ct).ConfigureAwait(false);
    }

    private LocalSendDeviceInfo BuildInfo()
    {
        return new LocalSendDeviceInfo
        {
            Alias = _alias,
            Version = LocalSendJson.Version,
            DeviceModel = "Windows",
            DeviceType = "desktop",
            Fingerprint = _fingerprint,
            Port = Port,
            Protocol = "http",
            Download = true,
            Announce = false,
        };
    }

    private async Task HandlePrepareDownloadAsync(Stream stream, SimpleHttpRequest req, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_pin))
        {
            var provided = req.QueryValue("pin")?.Trim();
            if (!string.Equals(provided, _pin, StringComparison.Ordinal))
            {
                await SimpleHttp.WriteEmptyAsync(stream, 401, null, ct).ConfigureAwait(false);
                return;
            }
        }

        var sessionId = req.QueryValue("sessionId");
        if (!string.IsNullOrWhiteSpace(sessionId) && !string.Equals(sessionId, SessionId, StringComparison.Ordinal))
        {
            await SimpleHttp.WriteEmptyAsync(stream, 403, null, ct).ConfigureAwait(false);
            return;
        }

        var entries = Entries;
        foreach (var entry in entries)
        {
            if (!string.IsNullOrEmpty(entry.Sha256)) continue;
            try
            {
                await using var fs = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                entry.Sha256 = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 文件被占用/移除时跳过 sha256（协议里是可选项）
            }
        }

        var response = new LocalSendPrepareDownloadResponse
        {
            Info = BuildInfo(),
            SessionId = SessionId,
        };
        foreach (var entry in entries)
        {
            response.Files[entry.Id] = new LocalSendShareFileDto
            {
                Id = entry.Id,
                FileName = entry.FileName,
                Size = entry.Size,
                FileType = entry.FileType,
                Sha256 = entry.Sha256,
            };
        }
        await SimpleHttp.WriteJsonAsync(stream, 200, response, ct).ConfigureAwait(false);
    }

    private async Task HandleDownloadAsync(Stream stream, SimpleHttpRequest req, CancellationToken ct)
    {
        var sessionId = req.QueryValue("sessionId");
        var fileId = req.QueryValue("fileId");
        if (string.IsNullOrWhiteSpace(fileId))
        {
            await SimpleHttp.WriteEmptyAsync(stream, 400, null, ct).ConfigureAwait(false);
            return;
        }
        if (!string.IsNullOrWhiteSpace(sessionId) && !string.Equals(sessionId, SessionId, StringComparison.Ordinal))
        {
            await SimpleHttp.WriteEmptyAsync(stream, 403, null, ct).ConfigureAwait(false);
            return;
        }

        ShareEntry? entry;
        lock (_gate) entry = _entries.FirstOrDefault(e => string.Equals(e.Id, fileId, StringComparison.Ordinal));
        if (entry is null)
        {
            await SimpleHttp.WriteEmptyAsync(stream, 404, null, ct).ConfigureAwait(false);
            return;
        }
        if (!File.Exists(entry.Path))
        {
            await SimpleHttp.WriteEmptyAsync(stream, 404, null, ct).ConfigureAwait(false);
            return;
        }
        await SimpleHttp.WriteFileAsync(stream, 200, entry.FileType, entry.Path,
            SimpleHttp.BuildContentDisposition(entry.FileName), ct).ConfigureAwait(false);
    }

    private string BuildIndexHtml(string? sessionId)
    {
        var sid = string.IsNullOrWhiteSpace(sessionId) ? SessionId : sessionId!;
        var entries = Entries;
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append("<title>").Append(HtmlEscape(_alias)).Append(" · 素材分享</title>");
        sb.Append("<style>body{font-family:system-ui,'Segoe UI',sans-serif;max-width:820px;margin:32px auto;padding:0 16px;color:#1b1b1f;background:#fafafa}");
        sb.Append("h1{font-size:22px;margin:0 0 4px}small{color:#666}a{color:#0b6bcb;text-decoration:none}a:hover{text-decoration:underline}");
        sb.Append("ul{list-style:none;padding:0;margin:20px 0}li{display:flex;justify-content:space-between;align-items:center;gap:12px;padding:12px 14px;background:#fff;border:1px solid #e4e4e7;border-radius:10px;margin-bottom:8px}");
        sb.Append(".meta{color:#777;font-size:12px;white-space:nowrap}.dl{font-weight:600}</style></head><body>");
        sb.Append("<h1>").Append(HtmlEscape(_alias)).Append(" · 素材分享</h1>");
        sb.Append("<small>共 ").Append(entries.Count).Append(" 个文件 · 可直接点击下载（图片与同名 XMP 边车）</small>");
        sb.Append("<ul>");
        foreach (var e in entries)
        {
            var href = $"/api/localsend/v2/download?sessionId={Uri.EscapeDataString(sid)}&fileId={Uri.EscapeDataString(e.Id)}";
            sb.Append("<li><a class=\"dl\" href=\"").Append(href).Append("\" download=\"").Append(HtmlEscape(e.FileName)).Append("\">")
              .Append(HtmlEscape(e.FileName)).Append("</a>");
            sb.Append("<span class=\"meta\">").Append(HtmlEscape(FormatSize(e.Size)))
              .Append(string.IsNullOrEmpty(e.Category) ? "" : " · " + HtmlEscape(e.Category!)).Append("</span></li>");
        }
        sb.Append("</ul></body></html>");
        return sb.ToString();
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.#} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
    }

    private static string HtmlEscape(string s) => s
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("\"", "&quot;").Replace("'", "&#39;");

    private static string SafeName(string displayName, string path)
    {
        var name = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileName(path) : displayName.Trim();
        try { return LocalSendMediaServer.SanitizeFileName(name); }
        catch { return Path.GetFileName(path); }
    }

    private static string MakeUniqueName(string name, HashSet<string> used)
    {
        if (used.Add(name)) return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; i < 10000; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (used.Add(candidate)) return candidate;
        }
        return Guid.NewGuid().ToString("N") + ext;
    }

    public static string GuessContentType(string fileName)
    {
        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".tif" or ".tiff" => "image/tiff",
            ".heic" => "image/heic",
            ".heif" => "image/heif",
            ".avif" => "image/avif",
            ".dng" or ".cr2" or ".cr3" or ".nef" or ".arw" or ".raf" or ".orf" or ".rw2" or ".pef" => "image/x-dcraw",
            ".mp4" or ".m4v" => "video/mp4",
            ".mov" => "video/quicktime",
            ".mkv" => "video/x-matroska",
            ".webm" => "video/webm",
            ".avi" => "video/x-msvideo",
            ".xmp" => "application/rdf+xml",
            ".acr" or ".dop" or ".pp3" => "application/octet-stream",
            ".json" => "application/json",
            ".txt" => "text/plain; charset=utf-8",
            _ => "application/octet-stream",
        };
    }
}

public static class LocalSendNet
{
    /// <summary>取一个最适合分享给局域网设备的 IPv4 地址（优先有网关的网卡）。</summary>
    public static string GetPreferredLanIp()
    {
        try
        {
            string? fallback = null;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address is not null && g.Address.AddressFamily == AddressFamily.InterNetwork);
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.", StringComparison.Ordinal) || ip.StartsWith("127.", StringComparison.Ordinal)) continue;
                    if (hasGateway) return ip;
                    fallback ??= ip;
                }
            }
            return fallback ?? "127.0.0.1";
        }
        catch
        {
            return "127.0.0.1";
        }
    }
}
