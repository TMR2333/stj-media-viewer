using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.Core.LocalSend;

/// <summary>
/// LocalSend v2 局域网发现：UDP 组播 224.0.0.167:53317 收发 announce 报文。
/// 收到 announce=true 且指纹不同的报文时，按协议回一条 announce=false 的单播响应。
/// </summary>
public sealed class LocalSendDiscovery : IDisposable
{
    private readonly Func<LocalSendDeviceInfo> _infoFactory;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    /// <summary>收到 announce=true 的局域网设备时触发。</summary>
    public event Action<LocalSendDeviceInfo, string>? PeerDiscovered;

    public string? LastError { get; private set; }
    public bool IsRunning => _udp is not null;

    public LocalSendDiscovery(Func<LocalSendDeviceInfo> infoFactory)
    {
        _infoFactory = infoFactory;
    }

    public void Start()
    {
        if (IsRunning) return;
        LastError = null;
        try
        {
            var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, LocalSendJson.DefaultPort));
            udp.MulticastLoopback = false;

            var group = IPAddress.Parse(LocalSendJson.MulticastAddress);
            var joined = false;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                try
                {
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        try
                        {
                            udp.JoinMulticastGroup(group, ua.Address);
                            joined = true;
                        }
                        catch { /* 某些虚拟网卡不支持组播 */ }
                    }
                }
                catch { }
            }
            if (!joined)
            {
                try { udp.JoinMulticastGroup(group); } catch { }
            }

            _udp = udp;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _ = Task.Run(() => ReceiveLoopAsync(udp, ct), CancellationToken.None);
            _ = Task.Run(() => AnnounceLoopAsync(udp, ct), CancellationToken.None);
            Log.Info("[localsend] discovery started on udp://224.0.0.167:53317");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.Warn("[localsend] discovery start failed", ex);
            try { _udp?.Dispose(); } catch { }
            _udp = null;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _udp?.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _udp = null;
        _cts = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    /// <summary>发送一条组播 announce（用于启动/刷新时让局域网里的 LocalSend 发现本机）。</summary>
    public void Announce()
    {
        var udp = _udp;
        if (udp is null) return;
        try
        {
            var info = _infoFactory();
            info.Announce = true;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(info, LocalSendJson.Options);
            udp.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Parse(LocalSendJson.MulticastAddress), LocalSendJson.DefaultPort));
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // 网络抖动忽略
        }
    }

    private async Task AnnounceLoopAsync(UdpClient udp, CancellationToken ct)
    {
        try
        {
            Announce();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (ct.IsCancellationRequested) break;
                Announce();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Warn("[localsend] announce loop failed", ex); }
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }

            try
            {
                var info = JsonSerializer.Deserialize<LocalSendDeviceInfo>(result.Buffer, LocalSendJson.Options);
                if (info is null || string.IsNullOrWhiteSpace(info.Fingerprint)) continue;
                var own = _infoFactory();
                if (string.Equals(info.Fingerprint, own.Fingerprint, StringComparison.OrdinalIgnoreCase)) continue;

                if (info.Announce)
                {
                    var reply = new LocalSendDeviceInfo
                    {
                        Alias = own.Alias,
                        Version = own.Version,
                        DeviceModel = own.DeviceModel,
                        DeviceType = own.DeviceType,
                        Fingerprint = own.Fingerprint,
                        Port = own.Port,
                        Protocol = own.Protocol,
                        Download = own.Download,
                        Announce = false,
                    };
                    var replyBytes = JsonSerializer.SerializeToUtf8Bytes(reply, LocalSendJson.Options);
                    try { await udp.SendAsync(replyBytes, replyBytes.Length, result.RemoteEndPoint).ConfigureAwait(false); }
                    catch { }

                    try { PeerDiscovered?.Invoke(info, result.RemoteEndPoint.Address.ToString()); } catch { }
                }
            }
            catch (JsonException) { }
            catch (Exception ex) { Log.Warn("[localsend] discovery packet failed", ex); }
        }
    }
}
