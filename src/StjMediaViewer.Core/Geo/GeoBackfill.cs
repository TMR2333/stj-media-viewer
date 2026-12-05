using StjMediaViewer.Core.Abstractions;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.Core.Geo;

/// <summary>一条待回填的素材坐标  [记录]<br/>
/// 参数：素材编号 纬度 经度
/// </summary>
public sealed record GeoAssetPoint(string AssetId, double Latitude, double Longitude);

/// <summary>一次回填的统计  [记录]<br/>
/// 参数：总数 拿到 L5 的条数 只到 L4 没地标的条数 出错的条数
/// </summary>
public sealed record GeoBackfillReport(int Total, int HaveLandmark, int WithoutLandmark, int Failed)
{
    //失败次数为 0 时返回 0
    public bool IsClean => Failed == 0;
}
//注：该类中的 Chunk 和 区块 与Minecraft中的概念相同，均表示地图中的矩阵块，单区块约1km x 1km
/// <summary>
/// 把 素材坐标 变成 地理分组键 批量回填进 asset_geo  [实例类][异步]<br/>
/// 按 1km 查询区块分组，每区块只向接口要一次地标；L3/L4 按区块定，L5 按照片定<br/>
/// 同一个区块第二次运行时不会再发任何请求，重复跑是安全的
/// 应当在获取过地图API提供的POI列表后使用
/// </summary>
public sealed class GeoBackfill
{
    /// <summary>写入 asset_geo 时标记的来源</summary>
    private const string SourceTag = "amap";

    private readonly GeoStore _store;
    private readonly POIHub _hub;
    private readonly IGeocoder _geocoder;

    public GeoBackfill(GeoStore store, POIHub hub, IGeocoder geocoder)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _geocoder = geocoder ?? throw new ArgumentNullException(nameof(geocoder));
    }

    /// <summary>
    /// 跑一次回填  [实例函数][异步]<br/>
    /// 参数：待回填的素材数据集 进度回调 取消令牌<br/>
    /// 给已经入库，但还没有地理分组键的素材回填分类<br/>
    /// 这是该模块的主要实现函数，能够调配类中的函数
    /// 可返回：总回填数 有地标信息的素材数 无地标信息的素材数 失败数
    /// </summary>
    public async Task<GeoBackfillReport> RunAsync(
        IReadOnlyList<GeoAssetPoint> points,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(points);
        await _geocoder.EnsureLoadedAsync(ct).ConfigureAwait(false);

        var total = points.Count;
        var haveLandmark = 0;
        var withoutLandmark = 0;
        var failed = 0;
        var done = 0;

        //按 1km 查询区块分组；组内按素材编号排序，"第一张照片"每次都一样，结果才可复现
        //照片是 WGS-84，接口和地标是 GCJ-02，先统一转成 GCJ 再查再算；写库时仍存原始 WGS
        var gcjPoints = points
            .Select(p =>
            {
                var (gcjLat, gcjLon) = GeoCoordConverter.Wgs84ToGcj02(p.Latitude, p.Longitude);
                return new GeoPoint(p, gcjLat, gcjLon);
            })
            .GroupBy(p => POIHub.GetChunkKey(p.Latitude, p.Longitude), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (var chunk in gcjPoints)
        {
            ct.ThrowIfCancellationRequested();
            var ordered = chunk.OrderBy(p => p.Source.AssetId, StringComparer.Ordinal).ToList();
            var seed = ordered[0];

            try
            {
                var place = _geocoder.Reverse(seed.Source.Latitude, seed.Source.Longitude);
                var cityPath = ResolveCityPath(place);
                var pois = await _hub.GetPoisAsync(seed.Latitude, seed.Longitude, ct).ConfigureAwait(false);
                //跨市护栏用 POI 自带城市的多数值，不用离线库认的城市
                //郊区离线库会认成乡镇(北苏)，拿它去 veto POI 的石家庄市会误杀整批，L3~L5 全丢
                var guardCity = pois.Where(p => !string.IsNullOrWhiteSpace(p.City))
                    .GroupBy(p => p.City!, StringComparer.Ordinal)
                    .OrderByDescending(g => g.Count())
                    .FirstOrDefault()?.Key ?? place?.City;
                var prefix = POILocator.BuildChunkPrefix(cityPath, pois, seed.Latitude, seed.Longitude, guardCity);

                var haveLmInChunk = await WriteChunkAsync(ordered, pois, prefix, guardCity, ct).ConfigureAwait(false);
                haveLandmark += haveLmInChunk;
                withoutLandmark += ordered.Count - haveLmInChunk;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                //记录失败区块并跳过；必须写日志，否则"失败 N 张"永远查不出原因
                Log.Warn($"[geo] 区块 {chunk.Key} 补齐失败（{ordered.Count} 张）：{ex.GetType().Name}: {ex.Message}");
                failed += ordered.Count;
            }

            done += ordered.Count;
            progress?.Report(total == 0 ? 1d : (double)done / total);
        }

        return new GeoBackfillReport(total, haveLandmark, withoutLandmark, failed);
    }

    /// <summary>
    /// 返回离线城市地理分组键的 国家(L0),省份(L1),城市(L2)  [静态函数]<br/>
    /// 参数：离线库反查结果（可为空）<br/>
    /// </summary>
    private static GeoPath ResolveCityPath(GeoPlace? place)
    {
        if (place == null) return GeoPath.Empty;
        return GeoPath.FromSegments([place?.Country, place?.Province, place?.City]);
    }

    /// <summary>
    /// 逐张算自己的 L5 并写库  [实例函数][异步]<br/>
    /// 参数：这一区块的素材（已排序） 地标集 前缀 预期城市 取消令牌<br/>
    /// L4 已在区块前缀里定好，这里只按照片取最近设施当 L5；返回拿到 L5 的条数
    /// </summary>
    private async Task<int> WriteChunkAsync(
        IReadOnlyList<GeoPoint> materialsInChunk,
        IReadOnlyList<POI> poisInChunk,
        GeoPath prefix,
        string? expectedCity,
        CancellationToken ct)
    {
        int l5MaterialCount = 0;
        foreach (var material in materialsInChunk)
        {
            //选型用 GCJ，写库用原始 WGS，地图显示那条路才不用动
            var nearest = POILocator.FindNearest(poisInChunk, material.Latitude, material.Longitude, expectedCity);
            if (nearest != null) l5MaterialCount++;
            var path = POILocator.Compose(prefix, nearest);
            await _store.SetAssetGeoAsync(
                material.Source.AssetId,
                path,
                material.Source.Latitude,
                material.Source.Longitude,
                SourceTag, ct
                );
        }
        return l5MaterialCount;
    }

    /// <summary>原始素材(WGS) + 转换后的查询坐标(GCJ)  [记录]<br/>
    /// 参数：原始素材 GCJ纬度 GCJ经度
    /// </summary>
    private sealed record GeoPoint(GeoAssetPoint Source, double Latitude, double Longitude);
}