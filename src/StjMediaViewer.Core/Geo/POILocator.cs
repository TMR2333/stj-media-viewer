using StjMediaViewer.Core.Import;

namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 地理分组键分配器<br/>
/// 通过提交的坐标计算后输出地理分组键元素  [静态类]<br/>
/// 可返回：区/县(L3)，商圈/道路(L4)，距离最近的地标(L5)，完整地理分组键(L0~L5)
/// </summary>
public static class POILocator
{
    /// <summary>
    /// 获取提交的坐标最近的地标(L5)  [静态函数]<br/>
    /// 参数：候选地标集 维度 经度 预期城市 最大允许的地标定位点偏移值<br/>
    /// 返回 null 就是"这张照片没有楼级归属"，调用方据此把 L5 留空
    /// </summary>
    public static POI? FindNearest(
        IReadOnlyList<POI> candidateLandmarks,
        double latitude,
        double longitude,
        string? expectedCity,
        double maxMeters = 325)
    {
        //最近地标，默认为null
        POI? nerestLandmark = null;
        //最近地标距离
        var minLandmarkDistance = double.MaxValue;
        for (int SUB_nowCandidates = 0; SUB_nowCandidates < candidateLandmarks.Count; SUB_nowCandidates++)
        {
            //当前遍历的候选地标信息，来自"候选地标集"
            POI nowLandmarkInf = candidateLandmarks[SUB_nowCandidates];
            //离线库给"石家庄"、高德给"石家庄市"，精确比较会把每一条都判成跨市，所以用宽松比较
            if (!SameCity(nowLandmarkInf.City, expectedCity))
            {
                continue;
            }
            //当前遍历的候选地标与素材坐标的距离，来自"GeoMath"方法计算
            var landmarkDistance = GeoMath.DistanceMeters(latitude, longitude, nowLandmarkInf.Latitude, nowLandmarkInf.Longitude);
            if (landmarkDistance >= minLandmarkDistance || landmarkDistance > maxMeters) continue;
            else 
            {
                minLandmarkDistance = landmarkDistance;
                nerestLandmark = nowLandmarkInf;
            }
        }
        return nerestLandmark;
    }


    /// <summary>
    /// 判断两个城市名是否指同一个城市  [静态函数]<br/>
    /// 参数：离线库的城市名 地图接口的城市名<br/>
    /// 两边口径不同：离线库是"石家庄"，高德是"石家庄市"；先剥掉行政区后缀再比<br/>
    /// 任一方为空时放行——距离上限已经保证了不会跨市
    /// </summary>
    public static bool SameCity(string? first, string? second)
    {
        var firstCity = TrimCitySuffix(first);
        var secondCity = TrimCitySuffix(second);
        if (firstCity.Length == 0 || secondCity.Length == 0) return true;
        return string.Equals(firstCity, secondCity, StringComparison.Ordinal);
    }

    /// <summary>需要剥掉的行政区划后缀，长的放前面，否则"市"会先把"城市"这类词切坏</summary>
    private static readonly string[] CitySuffixes =
        ["特别行政区", "自治州", "地区", "盟", "市", "县", "区"];

    /// <summary>城市名去掉行政区后缀  [静态函数]<br/>
    /// 参数：原始城市名
    /// </summary>
    private static string TrimCitySuffix(string? city)
    {
        if (string.IsNullOrWhiteSpace(city)) return "";
        var text = city.Trim();
        foreach (var suffix in CitySuffixes)
        {
            //长度必须大于后缀，否则"市"这种名字会被切成空串
            if (text.Length > suffix.Length && text.EndsWith(suffix, StringComparison.Ordinal))
            {
                return text[..^suffix.Length];
            }
        }
        return text;
    }

    /// <summary>
    /// 获取提交的坐标所在的区/县(L3)和道路/商圈(L4)  [静态函数]<br/>
    /// 参数：素材所在城市(L2) 选定坐标的信息(POI)
    /// </summary>
    public static GeoPath BuildChunkPrefix(GeoPath cityPath, POI? chunkPOI)
    {
        if (chunkPOI == null) return cityPath;
        var L3L4Path = cityPath;
        if(chunkPOI.District != null) L3L4Path = L3L4Path.WithNameAt(3, chunkPOI.District);
        if (!string.IsNullOrWhiteSpace(chunkPOI.BusinessArea)) L3L4Path = L3L4Path.WithNameAt(4, chunkPOI.BusinessArea);
        return L3L4Path;
    }

    /// <summary>
    /// 拼合地理分组键前缀(L0~L4)与地标(L5)<br/>
    /// 参数：地理分组键前缀(L0~L4) 地标(L5)<br/>
    /// 如果地标(L5)为空，则只会返回分组键前缀(L0~L4)<br/>
    /// </summary>
    public static GeoPath Compose(GeoPath chunkPrefix, POI? POI) =>
        POI is null ? chunkPrefix : chunkPrefix.WithNameAt(GeoPath.LevelCount - 1, POI.Name);
}