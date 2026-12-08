using System.Globalization;
using System.Net;
using System.Text.Json;
using StjMediaViewer.Core.Abstractions;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 高德「逆地理编码」：坐标 → 国家/省/市/区。按经纬度 3 位小数缓存（约 100m 一格），
/// 避免同一片区域的素材重复请求；请求间隔 350ms，接近 QPS 上限但留余量。
/// </summary>
public sealed class AmapReverseGeocode : IDisposable
{
    private const string Endpoint = "https://restapi.amap.com/v3/geocode/regeo?";
    private const int MinIntervalMs = 350;

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string? _key;
    private readonly SemaphoreSlim _pace = new(1, 1);
    private long _lastRequestTicks;
    private readonly Dictionary<string, GeoPlace?> _cache = new(StringComparer.Ordinal);

    public AmapReverseGeocode(string? key, HttpClient? httpClient = null)
    {
        _key = key;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public static AmapReverseGeocode FromSettings(ISettingsService settings, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var key = settings.UnprotectSecret(settings.Current.ProtectedMapApiKey);
        return new AmapReverseGeocode(key, httpClient);
    }

    public async Task<GeoPlace?> ReverseAsync(double latitude, double longitude, CancellationToken ct = default)
    {
        var key = string.IsNullOrWhiteSpace(_key)
            ? Environment.GetEnvironmentVariable("STJ_MAP_API_KEY")
            : _key;
        if (string.IsNullOrWhiteSpace(key)) return null;

        var cacheKey = latitude.ToString("F3", CultureInfo.InvariantCulture) + "," +
                       longitude.ToString("F3", CultureInfo.InvariantCulture);
        lock (_cache)
        {
            if (_cache.TryGetValue(cacheKey, out var hit)) return hit;
        }

        await PaceAsync(ct).ConfigureAwait(false);
        var url = Endpoint +
                  "key=" + WebUtility.UrlEncode(key) +
                  "&location=" + longitude.ToString("F6", CultureInfo.InvariantCulture) + "," +
                                 latitude.ToString("F6", CultureInfo.InvariantCulture) +
                  "&extensions=base&output=json";
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var place = Parse(json);
            lock (_cache) _cache[cacheKey] = place;
            return place;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn($"[amap-regeo] 请求失败 {cacheKey}", ex);
            return null;
        }
    }

    private static GeoPlace? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("status", out var status) && status.GetString() != "1") return null;
            if (!root.TryGetProperty("regeocode", out var regeo)) return null;
            if (!regeo.TryGetProperty("addressComponent", out var comp)) return null;

            var country = TextOf(comp, "country");
            var province = TextOf(comp, "province");
            var city = TextOf(comp, "city");
            var district = TextOf(comp, "district");
            if (string.IsNullOrWhiteSpace(city) && !string.IsNullOrWhiteSpace(province))
                city = province;   // 直辖市 city 字段为空

            if (string.IsNullOrWhiteSpace(country) && string.IsNullOrWhiteSpace(province) &&
                string.IsNullOrWhiteSpace(city)) return null;

            return new GeoPlace(country, province, city, district, 0, "amap");
        }
        catch (Exception ex)
        {
            Log.Warn("[amap-regeo] 解析失败", ex);
            return null;
        }
    }

    /// <summary>city / province 在某些坐标下是数组（返回空数组），统一转成字符串。</summary>
    private static string? TextOf(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Array => el.GetArrayLength() > 0 ? el[0].GetString() : null,
            _ => null,
        };
    }

    private async Task PaceAsync(CancellationToken ct)
    {
        await _pace.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = Environment.TickCount64;
            var wait = MinIntervalMs - (now - Interlocked.Read(ref _lastRequestTicks));
            if (wait > 0) await Task.Delay((int)wait, ct).ConfigureAwait(false);
            Interlocked.Exchange(ref _lastRequestTicks, Environment.TickCount64);
        }
        finally { _pace.Release(); }
    }

    public void Dispose()
    {
        _pace.Dispose();
        if (_ownsHttp) _http.Dispose();
    }
}
