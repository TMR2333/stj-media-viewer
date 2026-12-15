using StjMediaViewer.Core.Models;

namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 地点名归一化：消除「上海 / 上海市」「河北 / 河北省」这类同地不同写法，
/// 以及直辖市缺少省份、国家的情况。所有地点入口（XMP/IPTC、逆地理、手动编辑、历史迁移）共用同一口径。
/// </summary>
public static class PlaceNormalizer
{
    private static readonly HashSet<string> Municipalities = new(StringComparer.Ordinal)
    {
        "北京", "上海", "天津", "重庆",
    };

    private static readonly string[] ProvinceSuffixes =
    {
        "特别行政区", "壮族自治区", "回族自治区", "维吾尔自治区", "自治区", "省", "市",
    };

    public static string? NormalizeCountry(string? value)
    {
        var text = Clean(value);
        if (text is null) return null;
        return text switch
        {
            "中华人民共和国" or "中国大陆" or "China" or "CHN" or "CN" => "中国",
            _ => text,
        };
    }

    public static string? NormalizeProvince(string? value)
    {
        var text = Clean(value);
        if (text is null) return null;
        foreach (var suffix in ProvinceSuffixes)
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal) && text.Length > suffix.Length + 1)
            {
                text = text[..^suffix.Length];
                break;
            }
        }
        return text;
    }

    public static string? NormalizeCity(string? value)
    {
        var text = Clean(value);
        if (text is null) return null;
        foreach (var suffix in new[] { "市", "县" })
        {
            // 保留「芒市」「沙县」这类本身仅两字的名称；只裁剪三字及以上的行政区后缀。
            if (text.EndsWith(suffix, StringComparison.Ordinal) && text.Length > 2)
            {
                text = text[..^suffix.Length];
                break;
            }
        }
        return text;
    }

    public static GeoPlace NormalizePlace(GeoPlace place)
    {
        var country = NormalizeCountry(place.Country);
        var province = NormalizeProvince(place.Province);
        var city = NormalizeCity(place.City);
        var district = NormalizeCity(place.District);
        if (city is not null && Municipalities.Contains(city))
        {
            country ??= "中国";
            province ??= city;
        }
        return place with { Country = country, Province = province, City = city, District = district };
    }

    public static void Normalize(MediaMetadata m)
    {
        m.Country = NormalizeCountry(m.Country);
        m.Province = NormalizeProvince(m.Province);
        m.City = NormalizeCity(m.City);
        FillMunicipality(m);
    }

    public static void Normalize(MediaAsset a)
    {
        a.Country = NormalizeCountry(a.Country);
        a.Province = NormalizeProvince(a.Province);
        a.City = NormalizeCity(a.City);
        FillMunicipality(a);
    }

    public static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : string.Join(' ', parts);
    }

    private static void FillMunicipality(MediaMetadata m)
    {
        if (m.City is null) return;
        if (Municipalities.Contains(m.City))
        {
            m.Country ??= "中国";
            m.Province ??= m.City;
        }
    }

    private static void FillMunicipality(MediaAsset a)
    {
        if (a.City is null) return;
        if (Municipalities.Contains(a.City))
        {
            a.Country ??= "中国";
            a.Province ??= a.City;
        }
    }
}
