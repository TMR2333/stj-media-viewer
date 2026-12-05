using StjMediaViewer.Core.Abstractions;
using StjMediaViewer.Core.Models;

namespace StjMediaViewer.GeoLab;

/// <summary>
/// 假的离线地理编码器  [测试替身]<br/>
/// 永远返回同一个城市，用来验证回填的 L0~L2 组装；不读 31701 城市的离线库，跑得快
/// </summary>
public sealed class FakeGeocoder : IGeocoder
{
    private readonly GeoPlace? _place;

    public FakeGeocoder(GeoPlace? place) => _place = place;

    public bool IsReady => true;

    public Task EnsureLoadedAsync(CancellationToken ct = default) => Task.CompletedTask;

    public GeoPlace? Reverse(double latitude, double longitude) => _place;

    public Task<GeoPlace?> ReverseOnlineAsync(double latitude, double longitude, CancellationToken ct = default)
        => Task.FromResult(_place);
}