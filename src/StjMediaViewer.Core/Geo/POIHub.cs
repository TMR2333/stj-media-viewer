using System.Globalization;
using System.Text.Json;

namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 周边搜索的传输层  [接口]<br/>
/// 只负责"发请求、把原始 JSON 拿回来"，解析和缓存都在 <see cref="POIHub"/> 里做<br/>
/// 不绑具体服务商：换一家地图 API 只要另写一个实现，上层一行不用改
/// </summary>
public interface IAroundSearchTransport
{
    /// <summary>
    /// 以坐标为圆心搜周边  [接口方法]<br/>
    /// 参数：纬度 经度 是否只搜"容器型"类型 取消令牌
    /// </summary>
    Task<string> GetAroundJsonAsync(double latitude, double longitude, bool filterTypes, CancellationToken ct);
}


/// <summary>
/// 周边搜索的中枢  [实例类][禁止继承]<br/>
/// 一次查询把一个 1km 区块里的地标全部取回来并永久缓存：先查库、没有再请求、空结果换口径重查<br/>
/// 同一个区块只会真正请求一次，之后永远是本地读
/// </summary>
//注：该类中的 Chunk 与 区块 与Minecraft中的概念相同，均表示地图中的矩阵块，单区块约1km x 1km
public sealed class POIHub
{
    //地理分组键数据的成员变量
    private readonly GeoStore _store;
    //周边搜索成员变量
    private readonly IAroundSearchTransport _transport;

    public POIHub(GeoStore store, IAroundSearchTransport transport)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    /// <summary>
    /// 坐标换算成 1km 区块  [静态函数]<br/>
    /// 参数：纬度 经度<br/>
    /// 经纬度各取 2 位小数（约 1km），形如"38.04,114.51"
    /// </summary>
    public static string GetChunkKey(double latitude, double longitude)
    {
        return latitude.ToString("0.00", CultureInfo.InvariantCulture) + ',' +
               longitude.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 解析地图API周边搜索的回传  [静态函数]<br/>
    /// 参数：地图API原始回传 JSON<br/>
    /// 地图API返回异常会抛出 InvalidOperationException 错误，其余情况会返回空数组
    /// </summary>
    public static IReadOnlyList<POI> ParseAroundResponse(string? json)
    {
        var responsePOIS = new List<POI>();
        if (string.IsNullOrEmpty(json)) return Array.Empty<POI>();
        try
        {
            using var mapPostback = JsonDocument.Parse(json);
            JsonElement postbackRoot = mapPostback.RootElement;
            //根不是对象时 TryGetProperty 也会抛 InvalidOperationException，所以先判类型
            if (postbackRoot.ValueKind != JsonValueKind.Object) return Array.Empty<POI>();
            if (!postbackRoot.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.String || status.GetString() != "1")
            {
                var info = postbackRoot.TryGetProperty("info", out var infoElement) && 
                    infoElement.ValueKind == JsonValueKind.String? infoElement.GetString(): null;
                throw new InvalidOperationException("地图接口返回失败: " + (info ?? "status=" + status.GetString()));
            }
            if (!postbackRoot.TryGetProperty("pois", out var pois) || pois.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<POI>();
            }
            foreach (JsonElement postbackPOI in pois.EnumerateArray())
            {
                if (Str(postbackPOI, "id") == null) continue;
                if (Str(postbackPOI, "name") == null) continue;
                var location = Str(postbackPOI, "location")?.Split(',');
                if (location == null || location.Length < 2) continue;
                double latitude = double.Parse(location[1], CultureInfo.InvariantCulture);
                double longtitude = double.Parse(location[0], CultureInfo.InvariantCulture);

                var responsePOI = new POI(
                    Id: Str(postbackPOI, "id")!,
                    Name: Str(postbackPOI, "name")!,
                    Latitude: latitude,
                    Longitude: longtitude,
                    TypeCode: Str(postbackPOI, "typecode"),
                    TypeName: Str(postbackPOI, "type"),
                    //v5 把 cpid 放进 indoor、business_area 放进 business；v3 是平铺，两种都读
                    Cpid: Str(postbackPOI, "cpid") ?? NestedStr(postbackPOI, "indoor", "cpid"),
                    Parent: Str(postbackPOI, "parent"),
                    Address: Str(postbackPOI, "address"),
                    Province: Str(postbackPOI, "pname"),
                    City: Str(postbackPOI, "cityname"),
                    District: Str(postbackPOI, "adname"),
                    BusinessArea: Str(postbackPOI, "business_area") ?? NestedStr(postbackPOI, "business", "business_area"));
                responsePOIS.Add(responsePOI);
            }
            return responsePOIS;
        }
        catch (JsonException)
        {
            return Array.Empty<POI>();
        }
    }

    /// <summary>
    /// 获取某坐标所在区块的地标  [实例函数][异步]<br/>
    /// 参数：纬度 经度 取消令牌<br/>
    /// 命中缓存直接返回；没查过才请求，空结果换成不带类型过滤再请求一次
    /// </summary>
    public async Task<IReadOnlyList<POI>> GetPoisAsync(double latitude, double longitude, CancellationToken ct = default)
    {
        var chunkKey = GetChunkKey(latitude, longitude);
        if (await _store.IsChunkQueriedAsync(chunkKey, ct))
        {
            return await _store.ListPoisAsync(chunkKey, ct);
        }
        var postbackPOIS_JSON = await _transport.GetAroundJsonAsync(latitude, longitude, true, ct);
        var postbackPOIS = ParseAroundResponse(postbackPOIS_JSON);
        //不再做"空结果换不带类型重查"：查空多半是真没地标，重查只是白耗额度
        await _store.UpsertPoisAsync(chunkKey, postbackPOIS, ct);
        await _store.MarkChunkQueriedAsync(chunkKey, postbackPOIS.Count, ct);
        return postbackPOIS;
    }

    /// <summary>
    /// 取字符串字段，空串和缺失都算 null  [静态函数]<br/>
    /// 参数：JSON对象 字段名
    /// </summary>
    private static string? Str(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) return null;
        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>
    /// 取嵌套对象里的字符串字段  [静态函数]<br/>
    /// 参数：JSON对象 外层字段名 内层字段名<br/>
    /// v5 的 show_fields 把字段塞进子对象，外层不存在或不是对象时返回 null
    /// </summary>
    private static string? NestedStr(JsonElement element, string outer, string name)
    {
        if (!element.TryGetProperty(outer, out var child) || child.ValueKind != JsonValueKind.Object) return null;
        return Str(child, name);
    }
}