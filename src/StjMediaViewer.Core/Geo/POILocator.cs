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
            //停车场/公交站这类噪音离得再近也不当 L5
            if (IsNoise(nowLandmarkInf)) continue;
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
    /// 铺区块前缀(L0~L4)：一个区块选一个容器地标当 L4  [静态函数]<br/>
    /// 参数：城市前缀(L0~L2) 区块候选集 种子纬度 种子经度 预期城市<br/>
    /// 同区块照片共享 L4 才会合并；容器优先级 交通枢纽>商场>公共地标>生活区
    /// </summary>
    public static GeoPath BuildChunkPrefix(
        GeoPath cityPath,
        IReadOnlyList<POI> candidates,
        double latitude,
        double longitude,
        string? expectedCity)
    {
        var container = FindContainer(candidates, latitude, longitude, expectedCity);
        var representative = container ?? FindNearest(candidates, latitude, longitude, expectedCity, 325325325);
        if (representative == null) return cityPath;

        var path = cityPath;
        if (representative.District != null) path = path.WithNameAt(3, representative.District);

        //没有容器才退到商圈，且必须有名有实，避免翟营/中山这类大片区
        var l4 = container?.Name;
        if (l4 == null && !string.IsNullOrWhiteSpace(representative.BusinessArea) &&
            candidates.Any(p => p.Name == representative.BusinessArea))
        {
            l4 = representative.BusinessArea;
        }
        if (l4 != null) path = path.WithNameAt(4, l4);
        return path;
    }

    /// <summary>
    /// 选区块的容器地标  [静态函数]<br/>
    /// 参数：候选集 纬度 经度 预期城市<br/>
    /// 先比优先级(交通>商场>公共>生活区)，同级取最近；小场馆/噪音不算容器
    /// </summary>
    public static POI? FindContainer(
        IReadOnlyList<POI> candidates,
        double latitude,
        double longitude,
        string? expectedCity)
    {
        POI? best = null;
        var bestRank = int.MaxValue;
        var bestDistance = double.MaxValue;
        foreach (var poi in candidates)
        {
            if (IsNoise(poi) || !SameCity(poi.City, expectedCity)) continue;
            var rank = ContainerRank(poi);
            if (rank == 0) continue;
            var distance = GeoMath.DistanceMeters(latitude, longitude, poi.Latitude, poi.Longitude);
            if (rank < bestRank || (rank == bestRank && distance < bestDistance))
            {
                best = poi;
                bestRank = rank;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>
    /// 是不是不该当名字的噪音  [静态函数]<br/>
    /// 参数：地标<br/>
    /// 停车场/公交站/出租车/上下客区/地铁出入口/纯公司，离得再近也不取
    /// </summary>
    public static bool IsNoise(POI poi)
    {
        foreach (var code in TypeCodes(poi))
        {
            if (code.StartsWith("1507") || code.StartsWith("1509") ||
                code.StartsWith("1511") || code.StartsWith("1514") ||
                code.StartsWith("150501") || code.StartsWith("1702")) return true;
        }
        return false;
    }

    /// <summary>
    /// 容器优先级，1 最高  [静态函数]<br/>
    /// 参数：地标<br/>
    /// 1 交通枢纽本体 2 公共地标 3 商场/商业街 4 生活区/楼宇 0 不是容器<br/>
    /// 运动场馆/影剧院这类小场馆只当 L5，不当容器；站点子设施(非00结尾)也不算
    /// </summary>
    public static int ContainerRank(POI poi)
    {
        var rank = 0;
        foreach (var code in TypeCodes(poi))
        {
            int now;
            if ((code.StartsWith("1501") || code.StartsWith("1502") || code.StartsWith("1503") ||
                 code.StartsWith("1504") || code.StartsWith("1505") || code.StartsWith("1506") ||
                 code.StartsWith("1512")) && code.EndsWith("00")) now = 1;
            else if (code.StartsWith("1101") || code.StartsWith("1102") || code.StartsWith("1401") ||
                     code.StartsWith("1402") || code.StartsWith("1403") || code.StartsWith("1404") ||
                     code.StartsWith("1405") || code.StartsWith("1406") || code.StartsWith("1906")) now = 2;
            else if (code.StartsWith("0601") || code.StartsWith("0610")) now = 3;
            else if (code.StartsWith("1203") || code.StartsWith("1201") || code.StartsWith("1202")) now = 4;
            else now = 0;
            if (now >= 1 && (rank == 0 || now < rank)) rank = now;
        }
        return rank;
    }

    /// <summary>复合 typecode 拆成单段  [静态函数]<br/>参数：地标</summary>
    private static IEnumerable<string> TypeCodes(POI poi)
    {
        if (string.IsNullOrEmpty(poi.TypeCode)) yield break;
        foreach (var code in poi.TypeCode.Split('|', StringSplitOptions.RemoveEmptyEntries))
            yield return code;
    }

    /// <summary>
    /// 拼合地理分组键前缀(L0~L4)与地标(L5)<br/>
    /// 参数：地理分组键前缀(L0~L4) 地标(L5)<br/>
    /// 如果地标(L5)为空，则只会返回分组键前缀(L0~L4)<br/>
    /// </summary>
    public static GeoPath Compose(GeoPath chunkPrefix, POI? POI) =>
        POI is null ? chunkPrefix : chunkPrefix.WithNameAt(GeoPath.LevelCount - 1, POI.Name);
}