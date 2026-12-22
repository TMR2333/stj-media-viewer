using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.Core.LocalSend;

/// <summary>
/// LocalSend v2 接收端（HTTPS，默认 53317）：
/// /info、/register、/prepare-upload、/upload、/cancel。
/// 文件先落到会话临时目录，校验大小与 sha256 后再改名；全部到齐后触发 <see cref="BatchCompleted"/>。
/// </summary>
public sealed class LocalSendMediaServer : IDisposable
{
    private const int MaxPrepareBodyBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan SessionTimeout = TimeSpan.FromMinutes(15);

    private readonly string _inboxRoot;
    private readonly string _certDirectory;
    private readonly object _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private UploadSession? _activeSession;
    private X509Certificate2? _cert;
    private bool _disposed;

    /// <summary>每次会话全部文件接收完成时触发（在线程池线程上，不要在回调里直接碰 UI）。</summary>
    public event Action<LocalSendIncomingBatch>? BatchCompleted;

    /// <summary>对端通过 /register 注册成功时触发。</summary>
    public event Action<LocalSendDeviceInfo, string>? PeerRegistered;

    public string Alias { get; set; }
    public int Port { get; }
    public string? Pin { get; set; }
    public string Fingerprint { get; private set; } = "";
    public bool IsRunning => _listener is not null;
    public string? LastError { get; private set; }

    public LocalSendMediaServer(string alias, int port, string? pin, string inboxRoot, string certDirectory)
    {
        Alias = string.IsNullOrWhiteSpace(alias) ? "STJ Media Viewer" : alias.Trim();
        Port = port;
        Pin = string.IsNullOrWhiteSpace(pin) ? null : pin.Trim();
        _inboxRoot = inboxRoot;
        _certDirectory = certDirectory;
    }

    public LocalSendDeviceInfo BuildInfo(bool announce = false)
    {
        return new LocalSendDeviceInfo
        {
            Alias = Alias,
            Version = LocalSendJson.Version,
            DeviceModel = "Windows",
            DeviceType = "desktop",
            Fingerprint = Fingerprint,
            Port = Port,
            Protocol = "https",
            Download = true,
            Announce = announce,
        };
    }

    public void Start()
    {
        if (IsRunning) return;
        Directory.CreateDirectory(_inboxRoot);
        Directory.CreateDirectory(_certDirectory);
        LastError = null;

        _cert = LoadOrCreateCertificate(_certDirectory);
        Fingerprint = Convert.ToHexString(SHA256.HashData(_cert.RawData)).ToLowerInvariant();

        var listener = new TcpListener(IPAddress.Any, Port);
        listener.Start();
        _listener = listener;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
        Log.Info($"[localsend] receive server started on https://0.0.0.0:{Port} alias={Alias}");
    }

    public void Stop()
    {
        lock (_gate)
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            _cts?.Dispose();
            _cts = null;
            if (_activeSession is not null)
            {
                TryDeleteDirectory(_activeSession.Dir);
                _activeSession = null;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        try { _cert?.Dispose(); } catch { }
        _cert = null;
    }

    // ==================================================================================
    //  证书 / 指纹
    // ==================================================================================

    private static X509Certificate2 LoadOrCreateCertificate(string dir)
    {
        const string password = "stj-localsend";
        var pfxPath = Path.Combine(dir, "localsend-cert.pfx");
        if (File.Exists(pfxPath))
        {
            try
            {
                var saved = new X509Certificate2(File.ReadAllBytes(pfxPath), password);
                if (saved.HasPrivateKey) return saved;
                saved.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn("[localsend] 读取已有证书失败，重新生成", ex);
            }
        }

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(
            "CN=STJ Media Viewer LocalSend", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var temp = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        var bytes = temp.Export(X509ContentType.Pfx, password);
        File.WriteAllBytes(pfxPath, bytes);
        return new X509Certificate2(bytes, password);
    }

    // ==================================================================================
    //  TCP / TLS accept
    // ==================================================================================

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }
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
                var network = client.GetStream();
                var remoteIp = NormalizeIp((client.Client.RemoteEndPoint as IPEndPoint)?.Address);

                await using var ssl = new SslStream(network, false);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromMinutes(30));
                try
                {
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = _cert,
                        ClientCertificateRequired = false,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    }, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException or ObjectDisposedException)
                {
                    Log.Warn("[localsend] TLS 握手失败", ex);
                    return;
                }

                var req = await SimpleHttp.ReadRequestAsync(ssl, timeoutCts.Token).ConfigureAwait(false);
                if (req is null) return;
                await HandleRequestAsync(ssl, req, remoteIp, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // 连接中断属于正常情况
            }
            catch (Exception ex)
            {
                Log.Warn("[localsend] 处理请求异常", ex);
            }
        }
    }

    private async Task HandleRequestAsync(Stream stream, SimpleHttpRequest req, string remoteIp, CancellationToken ct)
    {
        var path = req.Path.TrimEnd('/');
        if (path.Length == 0) path = "/";

        switch (path)
        {
            case "/api/localsend/v2/info":
                await SimpleHttp.WriteJsonAsync(stream, 200, BuildInfo(false), ct).ConfigureAwait(false);
                return;
            case "/api/localsend/v2/register":
                await HandleRegisterAsync(stream, req, remoteIp, ct).ConfigureAwait(false);
                return;
            case "/api/localsend/v2/prepare-upload":
                await HandlePrepareUploadAsync(stream, req, remoteIp, ct).ConfigureAwait(false);
                return;
            case "/api/localsend/v2/upload":
                await HandleUploadAsync(stream, req, remoteIp, ct).ConfigureAwait(false);
                return;
            case "/api/localsend/v2/cancel":
                await HandleCancelAsync(stream, req, ct).ConfigureAwait(false);
                return;
            default:
                await SimpleHttp.WriteEmptyAsync(stream, 404, null, ct).ConfigureAwait(false);
                return;
        }
    }

    private async Task HandleRegisterAsync(Stream stream, SimpleHttpRequest req, string remoteIp, CancellationToken ct)
    {
        try
        {
            var body = await req.ReadBodyBytesAsync(MaxPrepareBodyBytes, ct).ConfigureAwait(false);
            var info = JsonSerializer.Deserialize<LocalSendDeviceInfo>(body, LocalSendJson.Options);
            if (info is null || string.IsNullOrWhiteSpace(info.Fingerprint))
            {
                await SimpleHttp.WriteEmptyAsync(stream, 400, null, ct).ConfigureAwait(false);
                return;
            }
            if (!string.Equals(info.Fingerprint, Fingerprint, StringComparison.OrdinalIgnoreCase))
            {
                try { PeerRegistered?.Invoke(info, remoteIp); } catch { }
            }
            await SimpleHttp.WriteJsonAsync(stream, 200, BuildInfo(false), ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await SimpleHttp.WriteEmptyAsync(stream, 400, null, ct).ConfigureAwait(false);
        }
    }

    private bool IsPinValid(SimpleHttpRequest req)
    {
        if (string.IsNullOrEmpty(Pin)) return true;
        var provided = req.QueryValue("pin")?.Trim();
        return string.Equals(provided, Pin, StringComparison.Ordinal);
    }

    private async Task HandlePrepareUploadAsync(Stream stream, SimpleHttpRequest req, string remoteIp, CancellationToken ct)
    {
        if (!IsPinValid(req))
        {
            await SimpleHttp.WriteEmptyAsync(stream, 401, null, ct).ConfigureAwait(false);
            return;
        }

        LocalSendPrepareUploadRequest? body;
        try
        {
            var bytes = await req.ReadBodyBytesAsync(MaxPrepareBodyBytes, ct).ConfigureAwait(false);
            body = JsonSerializer.Deserialize<LocalSendPrepareUploadRequest>(bytes, LocalSendJson.Options);
        }
        catch (JsonException)
        {
            await SimpleHttp.WriteEmptyAsync(stream, 400, null, ct).ConfigureAwait(false);
            return;
        }

        if (body is null || body.Files is null || body.Files.Count == 0 || body.Files.Count > 10000)
        {
            await SimpleHttp.WriteEmptyAsync(stream, 400, null, ct).ConfigureAwait(false);
            return;
        }

        LocalSendPrepareUploadResponse? response = null;
        var status = 200;
        lock (_gate)
        {
            if (_activeSession is not null)
            {
                if (DateTime.UtcNow - _activeSession.LastActivity > SessionTimeout)
                {
                    TryDeleteDirectory(_activeSession.Dir);
                    _activeSession = null;
                }
                else
                {
                    status = 409;
                }
            }

            if (status == 200)
            {
                var sessionId = Guid.NewGuid().ToString("N");
                var sessionDir = Path.Combine(_inboxRoot, sessionId);
                Directory.CreateDirectory(sessionDir);
                var session = new UploadSession
                {
                    Id = sessionId,
                    Sender = body.Info ?? new LocalSendDeviceInfo(),
                    RemoteIp = remoteIp,
                    Dir = sessionDir,
                };

                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var tokens = new Dictionary<string, string>();
                var invalid = false;
                foreach (var (fileId, dto) in body.Files)
                {
                    if (string.IsNullOrWhiteSpace(fileId) || dto is null) continue;
                    if (dto.Size < 0 || dto.Size > 200L * 1024 * 1024 * 1024)
                    {
                        invalid = true;
                        break;
                    }

                    var safeName = MakeUniqueName(SanitizeFileName(dto.FileName), usedNames);
                    var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
                    session.Files[fileId] = new SessionFile
                    {
                        Dto = dto,
                        Token = token,
                        FinalName = safeName,
                        TempName = Guid.NewGuid().ToString("N") + ".part",
                    };
                    tokens[fileId] = token;
                }

                if (invalid || session.Files.Count == 0)
                {
                    TryDeleteDirectory(sessionDir);
                    status = 400;
                }
                else
                {
                    _activeSession = session;
                    response = new LocalSendPrepareUploadResponse { SessionId = sessionId, Files = tokens };
                }
            }
        }

        if (status == 200 && response is not null)
            await SimpleHttp.WriteJsonAsync(stream, 200, response, ct).ConfigureAwait(false);
        else
            await SimpleHttp.WriteEmptyAsync(stream, status == 200 ? 400 : status, null, ct).ConfigureAwait(false);
    }

    private async Task HandleUploadAsync(Stream stream, SimpleHttpRequest req, string remoteIp, CancellationToken ct)
    {
        var sessionId = req.QueryValue("sessionId");
        var fileId = req.QueryValue("fileId");
        var token = req.QueryValue("token");
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(fileId) || string.IsNullOrWhiteSpace(token))
        {
            await SimpleHttp.WriteEmptyAsync(stream, 400, null, ct).ConfigureAwait(false);
            return;
        }

        UploadSession? session;
        SessionFile? file;
        string tempPath;
        string finalPath;
        var errorStatus = 0;
        lock (_gate)
        {
            session = _activeSession;
            if (session is null || !string.Equals(session.Id, sessionId, StringComparison.Ordinal))
            {
                session = null;
                file = null;
                tempPath = finalPath = "";
                errorStatus = 409;
            }
            else if (!session.Files.TryGetValue(fileId, out file) ||
                     !string.Equals(file.Token, token, StringComparison.Ordinal) ||
                     (!string.IsNullOrEmpty(session.RemoteIp) && !string.Equals(session.RemoteIp, remoteIp, StringComparison.Ordinal)))
            {
                file = null;
                tempPath = finalPath = "";
                errorStatus = 403;
            }
            else if (file.Received)
            {
                tempPath = finalPath = "";
                errorStatus = 409;
            }
            else
            {
                tempPath = Path.Combine(session.Dir, file.TempName);
                finalPath = Path.Combine(session.Dir, file.FinalName);
                session.LastActivity = DateTime.UtcNow;
            }
        }

        if (errorStatus != 0 || file is null)
        {
            await SimpleHttp.WriteEmptyAsync(stream, errorStatus == 0 ? 403 : errorStatus, null, ct).ConfigureAwait(false);
            return;
        }
        if (req.ContentLength <= 0 || req.ContentLength != file.Dto.Size)
        {
            await SimpleHttp.WriteEmptyAsync(stream, 400, null, ct).ConfigureAwait(false);
            return;
        }

        long written;
        try
        {
            written = await req.WriteBodyToFileAsync(tempPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            throw;
        }

        if (written != file.Dto.Size)
        {
            TryDeleteFile(tempPath);
            await SimpleHttp.WriteEmptyAsync(stream, 400, null, ct).ConfigureAwait(false);
            return;
        }

        string actualHash;
        try
        {
            await using var fs = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            actualHash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            throw;
        }

        if (!string.IsNullOrWhiteSpace(file.Dto.Sha256) &&
            !string.Equals(actualHash, file.Dto.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(tempPath);
            await SimpleHttp.WriteEmptyAsync(stream, 422, null, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            File.Move(tempPath, finalPath, overwrite: true);
        }
        catch (IOException ex)
        {
            Log.Warn("[localsend] 落盘改名失败", ex);
            TryDeleteFile(tempPath);
            await SimpleHttp.WriteEmptyAsync(stream, 500, null, ct).ConfigureAwait(false);
            return;
        }

        LocalSendIncomingBatch? completed = null;
        lock (_gate)
        {
            file.Received = true;
            file.FinalPath = finalPath;
            file.ActualSha256 = actualHash;
            if (session.Files.Values.All(f => f.Received))
            {
                completed = new LocalSendIncomingBatch
                {
                    SessionId = session.Id,
                    Sender = session.Sender,
                    SenderIp = session.RemoteIp,
                    Files = session.Files.Values.Select(f => new LocalSendIncomingFile
                    {
                        FileId = f.Dto.Id,
                        OriginalName = f.Dto.FileName,
                        FinalPath = f.FinalPath ?? "",
                        TempPath = "",
                        Sha256 = f.ActualSha256,
                        Size = f.Dto.Size,
                    }).ToList(),
                    ReceivedAt = DateTimeOffset.Now,
                };
                _activeSession = null;
            }
        }

        await SimpleHttp.WriteEmptyAsync(stream, 200, null, ct).ConfigureAwait(false);

        if (completed is not null)
        {
            Log.Info($"[localsend] session {completed.SessionId} completed: {completed.Files.Count} files from {completed.Sender.Alias} ({remoteIp})");
            _ = Task.Run(() =>
            {
                try { BatchCompleted?.Invoke(completed); }
                catch (Exception ex) { Log.Warn("[localsend] BatchCompleted handler failed", ex); }
            });
        }
    }

    private async Task HandleCancelAsync(Stream stream, SimpleHttpRequest req, CancellationToken ct)
    {
        var sessionId = req.QueryValue("sessionId");
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            lock (_gate)
            {
                if (_activeSession is not null && string.Equals(_activeSession.Id, sessionId, StringComparison.Ordinal))
                {
                    TryDeleteDirectory(_activeSession.Dir);
                    _activeSession = null;
                }
            }
        }
        await SimpleHttp.WriteEmptyAsync(stream, 200, null, ct).ConfigureAwait(false);
    }

    // ==================================================================================
    //  文件名校验 / 工具
    // ==================================================================================

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>只保留文件名本身：去掉路径分隔符、盘符、控制字符与 Windows 保留名。</summary>
    public static string SanitizeFileName(string? name)
    {
        var raw = (name ?? "").Replace('\\', '/');
        var slash = raw.LastIndexOf('/');
        if (slash >= 0) raw = raw[(slash + 1)..];
        var colon = raw.IndexOf(':');
        if (colon >= 0) raw = raw[(colon + 1)..];

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch < 32 || ch == '<' || ch == '>' || ch == '"' || ch == '|' || ch == '?' || ch == '*')
                sb.Append('_');
            else
                sb.Append(ch);
        }
        var result = sb.ToString().Trim().TrimEnd('.');
        if (result.Length == 0 || result is "." or "..") result = "file";

        var stem = Path.GetFileNameWithoutExtension(result);
        if (ReservedNames.Contains(stem)) result = "_" + result;
        if (result.Length > 180)
        {
            var ext = Path.GetExtension(result);
            if (ext.Length > 20) ext = "";
            result = result[..Math.Max(1, 180 - ext.Length)] + ext;
        }
        return result;
    }

    private static string MakeUniqueName(string name, HashSet<string> used)
    {
        if (used.Add(name)) return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; i < 100000; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (used.Add(candidate)) return candidate;
        }
        return Guid.NewGuid().ToString("N") + ext;
    }

    internal static string NormalizeIp(IPAddress? address)
    {
        if (address is null) return "";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.ToString();
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private sealed class UploadSession
    {
        public string Id { get; init; } = "";
        public LocalSendDeviceInfo Sender { get; init; } = new();
        public string RemoteIp { get; init; } = "";
        public string Dir { get; init; } = "";
        public DateTime UtcCreated { get; } = DateTime.UtcNow;
        public DateTime LastActivity { get; set; } = DateTime.UtcNow;
        public Dictionary<string, SessionFile> Files { get; } = new(StringComparer.Ordinal);
    }

    private sealed class SessionFile
    {
        public LocalSendFileDto Dto { get; init; } = new();
        public string Token { get; init; } = "";
        public string FinalName { get; init; } = "";
        public string TempName { get; init; } = "";
        public bool Received { get; set; }
        public string? FinalPath { get; set; }
        public string? ActualSha256 { get; set; }
    }
}
