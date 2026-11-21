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
            if (!string.IsNullOrEmpty(expectedCity) && !string.Equals(nowLandmarkInf.City, expectedCity, StringComparison.Ordinal))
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