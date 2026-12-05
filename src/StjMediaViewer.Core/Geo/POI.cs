namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 兴趣点(POI)数据类：周边搜索返回的一条结果数据类  [数据类][禁止继承]<br/>
/// 同时提供 L3 区/县(adname)、L4 商圈/道路(business_area)、L5 名称(name)<br/>
/// 以及地图图标的锚点坐标
/// </summary>
/// <param name="Id">地图 POI 编号，跨区块去重依据</param>
/// <param name="Name">名称，即地图上显示的文字(L5)</param>
/// <param name="Latitude">纬度，兼作图标锚点</param>
/// <param name="Longitude">经度，兼作图标锚点</param>
/// <param name="TypeCode">高德分类码(typecode)，仅用于排查</param>
/// <param name="TypeName">高德分类中文三段式(type)，比数字编码稳定，可做档位判断</param>
/// <param name="Cpid">父级建筑物 POI 编号：商铺指向其所在楼，建筑物指向自己</param>
/// <param name="Parent">父 POI 编号，部分结果返回</param>
/// <param name="Address">门牌文本，商圈名缺失时的备选(L4)</param>
/// <param name="Province">省(pname)</param>
/// <param name="City">市(cityname)，跨市拦截据此比对</param>
/// <param name="District">区/县(adname)，对应 L3</param>
/// <param name="BusinessArea">商圈/道路(business_area)，对应 L4</param>
public sealed record POI(
    string Id,
    string Name,
    double Latitude,
    double Longitude,
    string? TypeCode = null,
    string? TypeName = null,
    string? Cpid = null,
    string? Parent = null,
    string? Address = null,
    string? Province = null,
    string? City = null,
    string? District = null,
    string? BusinessArea = null
    );