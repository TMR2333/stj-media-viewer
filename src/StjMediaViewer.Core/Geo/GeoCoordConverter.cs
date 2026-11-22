namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 坐标系转换  [静态类]<br/>
/// 相机 EXIF 里的 GPS 是 WGS-84，高德/腾讯的地图瓦片是 GCJ-02（火星坐标），百度用的是 BD-09，不作转换会导致照片坐标整体偏移<br/>
/// </summary>
public static class GeoCoordConverter
{
    /// <summary>克拉索夫斯基椭球长半轴（米），适用于GCJ-02</summary>
    private const double EllipsoidA = 6378245.0;

    /// <summary>椭球偏心率平方</summary>
    private const double EllipsoidEe = 0.00669342162296594323;

    /// <summary>
    /// 判断是否在中国大陆范围内  [静态函数]<br/>
    /// 参数：纬度 经度<br/>
    /// 范围外不做偏移（GCJ-02 只在中国境内生效）
    /// </summary>
    private static bool OutOfChina(double latitude, double longitude) =>
        longitude < 72.004 || longitude > 137.8347 || latitude < 0.8293 || latitude > 55.8271;

    /// <summary> 纬度偏移量，GCJ-02 规定的拟合公式  [静态函数]</summary>
    private static double TransformLatitude(double x, double y)
    {
        var value = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * Math.Sqrt(Math.Abs(x));
        value += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
        value += (20.0 * Math.Sin(y * Math.PI) + 40.0 * Math.Sin(y / 3.0 * Math.PI)) * 2.0 / 3.0;
        value += (160.0 * Math.Sin(y / 12.0 * Math.PI) + 320.0 * Math.Sin(y * Math.PI / 30.0)) * 2.0 / 3.0;
        return value;
    }

    /// <summary> 经度偏移量，GCJ-02 规定的拟合公式  [静态函数]</summary>
    private static double TransformLongitude(double x, double y)
    {
        var value = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * Math.Sqrt(Math.Abs(x));
        value += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
        value += (20.0 * Math.Sin(x * Math.PI) + 40.0 * Math.Sin(x / 3.0 * Math.PI)) * 2.0 / 3.0;
        value += (150.0 * Math.Sin(x / 12.0 * Math.PI) + 300.0 * Math.Sin(x / 30.0 * Math.PI)) * 2.0 / 3.0;
        return value;
    }

    /// <summary>
    /// WGS-84 转 GCJ-02，适用于高德瓦片  [静态函数]<br/>
    /// 参数：纬度 经度<br/>
    /// 中国境外原值返回；转换可逆（反过来用 GCJ02ToWgs84）
    /// </summary>
    public static (double Latitude, double Longitude) Wgs84ToGcj02(double latitude, double longitude)
    {
        if (OutOfChina(latitude, longitude)) return (latitude, longitude);

        var deltaLatitude = TransformLatitude(longitude - 105.0, latitude - 35.0);
        var deltaLongitude = TransformLongitude(longitude - 105.0, latitude - 35.0);

        var radianLatitude = latitude / 180.0 * Math.PI;
        var magic = Math.Sin(radianLatitude);
        magic = 1 - EllipsoidEe * magic * magic;
        var sqrtMagic = Math.Sqrt(magic);

        deltaLatitude = deltaLatitude * 180.0 / (EllipsoidA * (1 - EllipsoidEe) / (magic * sqrtMagic) * Math.PI);
        deltaLongitude = deltaLongitude * 180.0 / (EllipsoidA / sqrtMagic * Math.Cos(radianLatitude) * Math.PI);

        return (latitude + deltaLatitude, longitude + deltaLongitude);
    }

    /// <summary>
    /// GCJ-02 转回 WGS-84  [静态函数]<br/>
    /// 参数：纬度 经度<br/>
    /// 迭代两次逼近，误差约 1 米
    /// </summary>
    public static (double Latitude, double Longitude) Gcj02ToWgs84(double latitude, double longitude)
    {
        if (OutOfChina(latitude, longitude)) return (latitude, longitude);

        //单步反解只把偏移当成常量，误差能到十几米；迭代三次把残差压到厘米级
        var wgsLatitude = latitude;
        var wgsLongitude = longitude;
        for (var round = 0; round < 3; round++)
        {
            var (gcjLat, gcjLon) = Wgs84ToGcj02(wgsLatitude, wgsLongitude);
            wgsLatitude -= gcjLat - latitude;
            wgsLongitude -= gcjLon - longitude;
        }
        return (wgsLatitude, wgsLongitude);
    }
}