using System.Globalization;
using StjMediaViewer.Core.Abstractions;

namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 高德周边搜索的传输层实现  [实例类][异步]<br/>
/// 只负责拼 URL、限速、发请求，把原始 JSON 原样交回；解析和缓存都不在这里<br/>
/// key 优先级：设置界面里填的（DPAPI 加密落盘）→ 环境变量 STJ_MAP_API_KEY（开发期）→ 抛错<br/>
/// 换服务商只要另写一个 IAroundSearchTransport 实现，本类不用动
/// </summary>
public sealed class AmapAroundSearch : IAroundSearchTransport, IDisposable
{
    /// <summary>key 所在的环境变量名（通用名，不绑服务商）</summary>
    public const string KeyEnvironmentVariable = "STJ_MAP_API_KEY";
    /// <summary>主候选类型：商务住宅 购物 公司企业 风景名胜 科教文化 交通设施 体育休闲 政府机构<br/>
    /// 政府机构(130000)纳入是为了村大队/村委会这类；道路名/路口名(1903xx)不进主池</summary>
    private const string ContainerTypes = "120000|060000|170000|110000|140000|150000|080000|130000";
    /// <summary>搜索半径（米），配合 1km 查询区块，能覆盖区块对角 707 米</summary>
    private const int SearchRadiusMeters = 800;
    /// <summary>两次请求最小间隔（毫秒），v5 的 QPS 更紧，留足余量</summary>
    private const int MinIntervalMs = 400;

    //周边搜索API服务地址（POI 2.0）
    private const string MAP_AROUND_SEARCH_SERVICE_PATH = "https://restapi.amap.com/v5/place/around?";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _key;
    private readonly SemaphoreSlim _pace = new(1, 1);
    private long _lastRequestTicks;

    public AmapAroundSearch(string? key = null, HttpClient? httpClient = null)
    {
        _key = ResolveKey(key);
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    /// <summary>
    /// 从用户设置中建立传输层  [静态函数]<br/>
    /// 参数：设置服务 可选的HttpClient<br/>
    /// key 取自设置里 DPAPI 加密保存的字段，解不出来就退回环境变量
    /// </summary>
    public static AmapAroundSearch FromSettings(ISettingsService settings, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var key = settings.UnprotectSecret(settings.Current.ProtectedMapApiKey);
        return new AmapAroundSearch(key, httpClient);
    }

    /// <summary>
    /// 取一个查询区块的原始响应  [实例函数][异步]<br/>
    /// 参数：纬度 经度 是否只搜容器型 取消令牌
    /// </summary>
    public async Task<string> GetAroundJsonAsync(double latitude, double longitude, bool filterTypes, CancellationToken ct)
    {
        await AwaitTurnAsync(ct).ConfigureAwait(false);
        var url = BuildRequestUrl(_key, latitude, longitude, filterTypes);
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        //HTTP 层失败（404/500/断网）直接抛，交给调用方决定重试；缓存标记不会被写上
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 取地图 APIkey，显式传入优先，否则读环境变量  [静态函数]<br/>
    /// 参数：调用方显式给的 key（可为空）
    /// </summary>
    private static string ResolveKey(string? explicitKey)
    {
        if (!string.IsNullOrWhiteSpace(explicitKey)) return explicitKey.Trim();
        var environmentKey = Environment.GetEnvironmentVariable(KeyEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentKey)) return environmentKey.Trim();
        throw new InvalidOperationException(
            "未配置地图 Web 服务 key，请到「设置 → 地图与定位」里填写，或设置环境变量 " + KeyEnvironmentVariable);
    }

    /// <summary>
    /// 拼周边搜索的请求地址  [静态函数]<br/>
    /// 参数：key 纬度 经度 是否只搜主候选类型<br/>
    /// 传入坐标须已是 GCJ-02；location 是"经度,纬度"，跟读坐标的习惯相反<br/>
    /// show_fields 要 business 和 indoor，才有商圈名和 cpid(父楼)
    /// </summary>
    public static string BuildRequestUrl(string APIkey, double latitude, double longitude, bool filterTypes)
    {
        string requestUrl = MAP_AROUND_SEARCH_SERVICE_PATH +
            "key=" + Uri.EscapeDataString(APIkey) +
            "&location=" + longitude.ToString("0.000000",CultureInfo.InvariantCulture) + "," + latitude.ToString("0.000000", CultureInfo.InvariantCulture) +
            "&radius=" + SearchRadiusMeters.ToString(CultureInfo.InvariantCulture) +
            "&page_size=25&page_num=1&sortrule=weight&show_fields=business,indoor";

        if (filterTypes)
        {
            requestUrl = requestUrl + "&types=" + ContainerTypes;
        }
        return requestUrl;
    }

    /// <summary>地图 poi 文本搜索结果（经纬度为 GCJ-02）</summary>
    public sealed record PlaceSearchHit(string Name, string? Address, double Latitude, double Longitude);

    private const string MAP_TEXT_SEARCH_SERVICE_PATH = "https://restapi.amap.com/v3/place/text?";

    /// <summary>按关键字搜索地点（高级位置编辑用）</summary>
    public async Task<IReadOnlyList<PlaceSearchHit>> SearchPlacesAsync(string keywords, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(keywords)) return Array.Empty<PlaceSearchHit>();
        await AwaitTurnAsync(ct).ConfigureAwait(false);
        var url = MAP_TEXT_SEARCH_SERVICE_PATH +
            "key=" + Uri.EscapeDataString(_key) +
            "&keywords=" + Uri.EscapeDataString(keywords.Trim()) +
            "&offset=10&page=1&extensions=base";
        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var results = new List<PlaceSearchHit>();
        if (!doc.RootElement.TryGetProperty("pois", out var pois) || pois.ValueKind != System.Text.Json.JsonValueKind.Array)
            return results;
        foreach (var poi in pois.EnumerateArray())
        {
            var name = poi.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var addr = poi.TryGetProperty("address", out var a) ? a.GetString() : null;
            var loc = poi.TryGetProperty("location", out var l) ? l.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(loc)) continue;
            var parts = loc.Split(',');
            if (parts.Length != 2) continue;
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)) continue;
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)) continue;
            results.Add(new PlaceSearchHit(name, string.IsNullOrWhiteSpace(addr) ? null : addr, lat, lon));
        }
        return results;
    }

    /// <summary>
    /// 限速：保证两次请求之间至少隔 MinIntervalMs  [实例函数][异步]<br/>
    /// 参数：取消令牌<br/>
    /// 用信号量串行化，避免并发回填把 QPS 打爆
    /// </summary>
    private async Task AwaitTurnAsync(CancellationToken ct)
    {
        await _pace.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = Environment.TickCount64;
            var waitMs = MinIntervalMs - (now - _lastRequestTicks);
            if (waitMs > 0) await Task.Delay((int)waitMs, ct).ConfigureAwait(false);
            _lastRequestTicks = Environment.TickCount64;
        }
        finally { _pace.Release(); }
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
        _pace.Dispose();
    }
}