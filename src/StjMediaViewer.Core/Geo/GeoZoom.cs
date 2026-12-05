namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 缩放级别与显示层级的换算  [静态类]<br/>
/// 依据米/像素而非原始缩放值，阈值对照：<br/>
///   ≥ 8000 米/像素 → L0 国（100 像素约 400 公里以上）<br/>
///   ≥ 2100  → L1 省<br/>
///   ≥ 200   → L2 市（100 像素约 1~40 公里）<br/>
///   ≥ 15    → L3 区（100 像素约 200 米~1 公里）<br/>
///   ≥ 2.5   → L4 街道（100 像素约 20~200 米）<br/>
///   &lt;2.5 → L5 点位（100 像素不足 20 米）
/// </summary>
public static class GeoZoom
{
    /// <summary>Web 墨卡托投影在赤道、缩放 0 级时每像素对应的地面距离(米)</summary>
    private const double EquatorMetersPerPixel = 156_543.03392d;

    /// <summary>
    /// 求指定纬度、指定缩放级别下每像素对应的地面距离(米)  [静态函数]<br/>
    /// 参数：纬度 缩放级别
    /// </summary>
    public static double MetersPerPixel(double latitude, double zoom) =>
        EquatorMetersPerPixel * Math.Cos(latitude * Math.PI / 180.0) / Math.Pow(2.0, zoom);

    /// <summary>
    /// 求指定坐标处应显示的层级(L0~L5)  [静态函数]<br/>
    /// 参数：纬度 缩放级别
    /// </summary>
    public static int LevelFor(double latitude, double zoom) =>
        LevelForMetersPerPixel(MetersPerPixel(latitude, zoom));

    /// <summary>
    /// 把米/像素换算成层级(L0~L5)  [静态函数]<br/>
    /// 参数：每像素米数<br/>
    /// 阈值见类注释
    /// </summary>
    public static int LevelForMetersPerPixel(double metersPerPixel)
    {
        if (metersPerPixel >= 8000) return 0;
        if (metersPerPixel >= 2100) return 1;
        if (metersPerPixel >= 200) return 2;
        if (metersPerPixel >= 15) return 3;
        if (metersPerPixel >= 2.5) return 4;
        return 5;
    }
}