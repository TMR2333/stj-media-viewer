namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 地理基础计算  [工具类][静态类]<br/>
/// 可实现：求两点球面距离（米）<br/>
/// 内包含地球半径常量（米）
/// </summary>
public static class GeoMath
{
    /// <summary>地球半径（米），Haversine 公式用球体近似</summary>
    private const double EarthRadiusMeters = 6_371_000d;

    /// <summary>
    /// 两点球面距离(米)  [Haversine 公式]<br/>
    /// 参数：维度A 经度A 维度B 经度B
    /// </summary>
    public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        static double Rad(double deg) => deg * Math.PI / 180.0;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusMeters * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}