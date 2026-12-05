using StjMediaViewer.Core.Geo;
using StjMediaViewer.Core.Models;
using StjMediaViewer.GeoLab;

//地理分组键逻辑的试验台
//用法： dotnet run --project tools/GeoLab -c Release
//退出码 0 表示全过，1 表示有失败

Console.OutputEncoding = System.Text.Encoding.UTF8;

var passed = 0;
var failed = 0;

//太和电子城在 L5 的分组键前缀，\u001f 是不可见分隔符，打印时看不见
//提成常量为了两处复用：检验 KeyAt 拼接、检验 JSON 往返
const string TaiheKey5 = "中国\u001f河北省\u001f石家庄市\u001f桥西区\u001f湾里庙步行街\u001f太和电子城";

//断言函数
void Check(string name, Func<object?> actual, object? expected)
{
    string got;
    try
    {
        got = actual()?.ToString() ?? "(null)";
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"  FAIL  {name,-34} 抛异常 {ex.GetType().Name}: {ex.Message}");
        return;
    }

    var want = expected?.ToString() ?? "(null)";
    if (got == want)
    {
        passed++;
        Console.WriteLine($"  ok    {name,-34} = {got}");
    }
    else
    {
        failed++;
        Console.WriteLine($"  FAIL  {name,-34} 期望 [{want}] 实际 [{got}]");
    }
}

//测试参数
var taihe = GeoPath.FromSegments("中国", "河北省", "石家庄市", "桥西区", "湾里庙步行街", "太和电子城");
var tianyuan = GeoPath.FromSegments("中国", "河北省", "石家庄市", "桥西区", "湾里庙步行街", "天元名品");
var pinhui = GeoPath.FromSegments("中国", "河北省", "石家庄市", "桥西区", "湾里庙步行街", "品汇大厦");

Console.WriteLine("== GeoPath：基本读写 ==");
Check("深度 Depth", () => taihe.Depth, 6);
Check("L0 国", () => taihe.NameAt(0), "中国");
Check("L2 市", () => taihe.NameAt(2), "石家庄市");
Check("L5 点位", () => taihe.NameAt(5), "太和电子城");
Check("越界 L6 → null", () => taihe.NameAt(6), null);
Check("越界 L-1 → null", () => taihe.NameAt(-1), null);
Check("ToString", () => taihe.ToString(), "中国 / 河北省 / 石家庄市 / 桥西区 / 湾里庙步行街 / 太和电子城");

Console.WriteLine("== GeoPath：分组键前缀（核心）==");
Check("L2 键", () => taihe.KeyAt(2), "中国\u001f河北省\u001f石家庄市");
Check("L4 键", () => taihe.KeyAt(4), "中国\u001f河北省\u001f石家庄市\u001f桥西区\u001f湾里庙步行街");
Check("L5 键带上点位", () => taihe.KeyAt(5), TaiheKey5);
Check("越界键 → null", () => taihe.KeyAt(6), null);

Console.WriteLine("== 同样的分组键前缀 → 同一级合并 / 不同级拆开 ==");
Check("L5：太和 ≠ 天元名品", () => taihe.KeyAt(5) != tianyuan.KeyAt(5), true);
Check("L5：天元 ≠ 品汇大厦", () => tianyuan.KeyAt(5) != pinhui.KeyAt(5), true);
Check("L4：三家同属湾里庙", () => taihe.KeyAt(4) == tianyuan.KeyAt(4), true);
Check("L4：湾里庙 ≠ 万象城", () => taihe.KeyAt(4) != GeoPath.FromSegments("中国", "河北省", "石家庄市", "桥西区", "万象城商圈", "某楼").KeyAt(4), true);

Console.WriteLine("== GeoPath：缺级与容错 ==");
var gap = GeoPath.FromSegments("中国", "河北省", "石家庄市", null, "某某街");
Check("断档时 Depth", () => gap.Depth, 5);
Check("断档的 L4 键写占位符", () => gap.KeyAt(4), "中国\u001f河北省\u001f石家庄市\u001f-\u001f某某街");
    //空级与有值级互换后必须得到不同的键，否则两条不同路径会被并成同一个聚合点
    var gapSwapped = GeoPath.FromSegments("中国", "河北省", "石家庄市", "某某街", null);
    Check("空级互换 → 键不同", () => gap.KeyAt(4) != gapSwapped.KeyAt(4), true);
    //商圈字段经常缺失，L4 为空时 L5 必须仍能分组（真接口实测 business_area 全空）
    Check("L4 为空时 L5 键仍可用", () => gap.KeyAt(5) != null, true);
Check("断档时 L2 键仍然可用", () => gap.KeyAt(2), "中国\u001f河北省\u001f石家庄市");
Check("空 JSON → Empty", () => GeoPath.Parse(null).Depth, 0);
Check("坏 JSON → Empty（不抛）", () => GeoPath.Parse("{这不是 json").Depth, 0);
Check("JSON 往返", () => GeoPath.Parse(taihe.ToJson()).KeyAt(5), TaiheKey5);

Console.WriteLine("== GeoPath：改名（区域覆盖那步要用）==");
var renamed = taihe.WithNameAt(4, "万象城商圈");
Check("改名后 L4", () => renamed.NameAt(4), "万象城商圈");
Check("原对象没被改", () => taihe.NameAt(4), "湾里庙步行街");
Check("改名后 L5 键跟着变", () => renamed.KeyAt(5) != taihe.KeyAt(5), true);

Console.WriteLine("== GeoZoom：米/像素 ==");
const double ShijiazhuangLat = 38.0428;
Check("z13.6 ≈ 9.9 米/像素", () => Math.Round(GeoZoom.MetersPerPixel(ShijiazhuangLat, 13.6), 1), 9.9);
Check("z16.0 ≈ 1.9 米/像素", () => Math.Round(GeoZoom.MetersPerPixel(ShijiazhuangLat, 16.0), 1), 1.9);
Check("纬度越高 米/像素越小", () => GeoZoom.MetersPerPixel(50, 14) < GeoZoom.MetersPerPixel(20, 14), true);

Console.WriteLine("== GeoZoom：缩放落到哪一级 ==");
Check("z4 → 省(1)", () => GeoZoom.LevelFor(ShijiazhuangLat, 4), 1);
Check("z8 → 市(2)", () => GeoZoom.LevelFor(ShijiazhuangLat, 8), 2);
Check("z11 → 区(3)", () => GeoZoom.LevelFor(ShijiazhuangLat, 11), 3);
Check("z13 → 区(3)", () => GeoZoom.LevelFor(ShijiazhuangLat, 13), 3);
Check("z15 → 街道(4)", () => GeoZoom.LevelFor(ShijiazhuangLat, 15), 4);
Check("z17 → 点位(5)", () => GeoZoom.LevelFor(ShijiazhuangLat, 17), 5);
Check("z20 → 点位(5)", () => GeoZoom.LevelFor(ShijiazhuangLat, 20), 5);

Console.WriteLine("== GeoStore：建表 + 读写往返（临时库，跑完就删）==");
var dbPath = Path.Combine(Path.GetTempPath(), "geolab-" + Guid.NewGuid().ToString("N")[..8] + ".db");
var store = new GeoStore(dbPath);
try
{
    await store.InitializeAsync();

    await store.SetAssetGeoAsync("asset-1", taihe, 38.04281, 114.51422, "amap");
    var back = await store.TryGetAssetGeoAsync("asset-1");
    Check("读回同一条地理分组键", () => back?.KeyAt(5), TaiheKey5);
    Check("读回的是 GeoPath", () => back is GeoPath, true);

    var missing = await store.TryGetAssetGeoAsync("asset-does-not-exist");
    Check("没查过 → null", () => missing, null);

    await store.SetAssetGeoAsync("asset-1", tianyuan, 38.04282, 114.51423, "manual");
    var overwritten = await store.TryGetAssetGeoAsync("asset-1");
    Check("再写一次会覆盖", () => overwritten?.NameAt(5), "天元名品");
}
catch (Exception ex)
{
    // 建表语句或读写还没写完时，这里会拦截
    failed++;
    Console.WriteLine($"  FAIL  建表 / 读写                          抛异常 {ex.GetType().Name}: {ex.Message}");
}
finally
{
    store.Dispose();
    foreach (var f in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
    {
        try { File.Delete(f); } catch { /* 临时文件，删不掉不影响结果 */ }
    }
}

Console.WriteLine("== L3–L5：一次周边搜索定三级 ==");
try
{
    // 离线库能给到的只有国家 / 省 / 市
    var cityPath = GeoPath.FromSegments("中国", "河北省", "石家庄市");

    var POITaihe = new POI("B0FF1", "太和电子城", 38.04480, 114.51200,
        TypeCode: "060100", Province: "河北省", City: "石家庄市", District: "桥西区", BusinessArea: "湾里庙步行街");
    var POITianyuan = new POI("B0FF2", "天元名品", 38.04550, 114.51330,
        TypeCode: "060100", Province: "河北省", City: "石家庄市", District: "桥西区", BusinessArea: "湾里庙步行街");
    var POIPinhui = new POI("B0FF3", "品汇大厦", 38.04620, 114.51460,
        TypeCode: "120200", Province: "河北省", City: "石家庄市", District: "桥西区", BusinessArea: "湾里庙步行街");
    var POIs = new[] { POITaihe, POITianyuan, POIPinhui };

    var chunkPrefix = POILocator.BuildChunkPrefix(cityPath, POIs, 38.04482, 114.51195, "石家庄市");
    Check("区块前缀 L2 市", () => chunkPrefix.NameAt(2), "石家庄市");
    Check("区块前缀 L3 区", () => chunkPrefix.NameAt(3), "桥西区");
    Check("区块前缀 L4 容器", () => chunkPrefix.NameAt(4), "太和电子城");
    Check("区块前缀没有 L5", () => chunkPrefix.NameAt(5), null);

    // 三张照片，各自贴在自家楼下几米处
    var shot1 = POILocator.FindNearest(POIs, 38.04482, 114.51195, "石家庄市");
    var shot2 = POILocator.FindNearest(POIs, 38.04552, 114.51328, "石家庄市");
    var shot3 = POILocator.FindNearest(POIs, 38.04618, 114.51455, "石家庄市");

    Check("照片1 → 太和电子城", () => shot1?.Name, "太和电子城");
    Check("照片2 → 天元名品", () => shot2?.Name, "天元名品");
    Check("照片3 → 品汇大厦", () => shot3?.Name, "品汇大厦");
    Check("三张照片分到三栋楼", () => new[] { shot1, shot2, shot3 }.Select(a => a?.Name).Distinct().Count(), 3);
    Check("三张照片 L3 相同", () => POILocator.Compose(chunkPrefix, shot1).NameAt(3)
                                == POILocator.Compose(chunkPrefix, shot2).NameAt(3), true);

    var full1 = POILocator.Compose(chunkPrefix, shot1);
    Check("完整分组键 L3", () => full1.NameAt(3), "桥西区");
    Check("完整分组键 L4 地标", () => full1.NameAt(4), "太和电子城");
    Check("完整分组键 L5", () => full1.NameAt(5), "太和电子城");
    Check("完整分组键可读", () => full1.ToString(), "中国 / 河北省 / 石家庄市 / 桥西区 / 太和电子城 / 太和电子城");

    var POIBeijing = new POI("B0FF9", "西单大悦城", 39.91000, 116.37400,
        City: "北京市", District: "西城区", BusinessArea: "西单");
    Check("跨市拦截 → null", () => POILocator.FindNearest(new[] { POIBeijing }, 38.04480, 114.51200, "石家庄市"), null);
    Check("空候选 → null", () => POILocator.FindNearest(Array.Empty<POI>(), 38.04480, 114.51200, "石家庄市"), null);

    // 降级：最近的楼太远就留空L5只显示到商圈
    Check("200 米内仍归属", () => POILocator.FindNearest(new[] { POITaihe }, 38.04660, 114.51200, "石家庄市")?.Name, "太和电子城");
    Check("超过 300 米 → 不归属", () => POILocator.FindNearest(new[] { POITaihe }, 38.04950, 114.51200, "石家庄市"), null);

    var vaguePOI = new POI("B0FFA", "某村口小卖部", 38.20000, 114.30000, City: "石家庄市");
    Check("区/商圈缺失时保留城市级", () => POILocator.BuildChunkPrefix(cityPath, new[] { vaguePOI }, 38.20000, 114.30000, "石家庄市").NameAt(3), null);
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine($"  FAIL  L3–L5 判定                          抛异常 {ex.GetType().Name}: {ex.Message}");
}

Console.WriteLine("== 3b：周边搜索缓存 + 1km 区块 ==");
try
{
    Check("区块键区块式", () => POIHub.GetChunkKey(38.04480, 114.51200), "38.04,114.51");
    Check("1km 内同区块", () => POIHub.GetChunkKey(38.04480, 114.51200) == POIHub.GetChunkKey(38.04495, 114.51205), true);
    Check("跨区块不同键", () => POIHub.GetChunkKey(38.04480, 114.51200) != POIHub.GetChunkKey(38.06400, 114.51200), true);

    //一条完整响应，第二条故意缺 business_area / typecode / address
    const string cannedAroundJson =
        """
        {
          "status": "1",
          "info": "OK",
          "count": "2",
          "pois": [
            {
              "id": "B0FF1",
              "name": "太和电子城",
              "type": "购物服务;商场;购物中心",
              "typecode": "060101",
              "address": "中山西路 18 号",
              "location": "114.5120,38.0448",
              "pname": "河北省",
              "cityname": "石家庄市",
              "adname": "桥西区",
              "business_area": "湾里庙步行街",
              "distance": "12"
            },
            {
              "id": "B0FF2",
              "name": "天元名品",
              "location": "114.5133,38.0455",
              "cityname": "石家庄市",
              "adname": "桥西区"
            }
          ]
        }
        """;

    var parsed = POIHub.ParseAroundResponse(cannedAroundJson);
    Check("解析条数", () => parsed.Count, 2);
    Check("解析名字", () => parsed[0].Name, "太和电子城");
    Check("解析 L3 区县", () => parsed[0].District, "桥西区");
    Check("解析 L4 商圈", () => parsed[0].BusinessArea, "湾里庙步行街");
    Check("解析经纬度（经度在前）",
        () => Math.Abs(parsed[0].Longitude - 114.512) < 1e-9 && Math.Abs(parsed[0].Latitude - 38.0448) < 1e-9, true);
    Check("缺商圈字段 → null", () => parsed[1].BusinessArea, null);
    Check("坏 JSON → 空列表", () => POIHub.ParseAroundResponse("{这不是 json").Count, 0);
    Check("status=0 → 抛异常", () =>
    {
        try { POIHub.ParseAroundResponse("""{"status":"0","info":"INVALID_USER_KEY"}"""); return "没抛"; }
        catch (InvalidOperationException) { return "抛了"; }
    }, "抛了");
    //响应里连 pois 字段都没有（超配额），GetProperty 会抛 KeyNotFoundException
    Check("缺 pois 字段 → 空列表", () => POIHub.ParseAroundResponse("""{"status":"1"}""").Count, 0);
    Check("根不是对象 → 空列表", () => POIHub.ParseAroundResponse("[]").Count, 0);

    var hubDb = Path.Combine(Path.GetTempPath(), "geolab-hub-" + Guid.NewGuid().ToString("N")[..8] + ".db");
    var hubStore = new GeoStore(hubDb);
    await hubStore.InitializeAsync();

    var transport = new FakeAroundTransport(cannedAroundJson, cannedAroundJson);
    var hub = new POIHub(hubStore, transport);

    var first = await hub.GetPoisAsync(38.04480, 114.51200);
    Check("首次取回地标", () => first.Count, 2);
    Check("首次确实请求了", () => transport.Calls, 1);
    Check("首次带类型过滤", () => transport.LastFilterTypes, true);

    var second = await hub.GetPoisAsync(38.04480, 114.51200);
    Check("二次命中缓存不再请求", () => transport.Calls, 1);
    Check("二次结果一致", () => second.Count, 2);

    //换一区块：返回空，不再重查，空结果也缓存
    var emptyThenHits = new FakeAroundTransport("""{"status":"1","pois":[]}""", cannedAroundJson);
    var hub2 = new POIHub(hubStore, emptyThenHits);
    var reduced = await hub2.GetPoisAsync(38.30000, 114.10000);
    var emptyMarked = await hubStore.IsChunkQueriedAsync(POIHub.GetChunkKey(38.30000, 114.10000));
    Check("空结果只查一次", () => emptyThenHits.Calls, 1);
    Check("空结果返回 0 条", () => reduced.Count, 0);
    Check("空结果也标记已查", () => emptyMarked, true);

    hubStore.Dispose();
    foreach (var f in new[] { hubDb, hubDb + "-wal", hubDb + "-shm" })
    {
        try { File.Delete(f); } catch { /* 临时文件，删不掉不影响结果 */ }
    }
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine($"  FAIL  周边搜索缓存                        抛异常 {ex.GetType().Name}: {ex.Message}");
}

Console.WriteLine("== 3c：URL 拼装 + 失败不缓存 ==");
try
{
    //故意用一个含 + & = 的假 key，验证转义；真 key 不要写进任何源码
    const string fakeKey = "test+key&with=specials";
    var urlWithTypes = AmapAroundSearch.BuildRequestUrl(fakeKey, 38.04480, 114.51200, true);
    var urlNoTypes = AmapAroundSearch.BuildRequestUrl(fakeKey, 38.04480, 114.51200, false);

    Check("URL 经度在前", () => urlWithTypes.Contains("location=114.512000,38.044800"), true);
    Check("URL 带类型过滤", () => urlWithTypes.Contains("types=120000"), true);
    Check("URL 不带类型过滤", () => urlNoTypes.Contains("types="), false);
    Check("URL 的 key 已转义", () => urlWithTypes.Contains("key=test%2Bkey%26with%3Dspecials"), true);
    Check("URL 有 key 参数名", () => urlWithTypes.Contains("?key="), true);
    Check("URL 带半径、分页与权重排序",
        () => urlWithTypes.Contains("radius=800")
           && urlWithTypes.Contains("page_size=25")
           && urlWithTypes.Contains("sortrule=weight")
           && urlWithTypes.Contains("show_fields=business,indoor"), true);

    //失败不缓存：传输层抛异常时，区块必须保持"没查过"，否则配额恢复后也不会重查
    var failDb = Path.Combine(Path.GetTempPath(), "geolab-fail-" + Guid.NewGuid().ToString("N")[..8] + ".db");
    var failStore = new GeoStore(failDb);
    await failStore.InitializeAsync();

    var failing = new FailingAroundTransport();
    var failHub = new POIHub(failStore, failing);
    var outcome = "没抛";
    try { await failHub.GetPoisAsync(38.50000, 114.90000); }
    catch (InvalidOperationException) { outcome = "抛了"; }

    Check("接口失败会抛异常", () => outcome, "抛了");
    Check("失败时确实请求过", () => failing.Calls, 1);
    var marked = await failStore.IsChunkQueriedAsync(POIHub.GetChunkKey(38.50000, 114.90000));
    Check("失败不写入查询标记", () => marked, false);

    failStore.Dispose();
    foreach (var f in new[] { failDb, failDb + "-wal", failDb + "-shm" })
    {
        try { File.Delete(f); } catch { /* 临时文件，删不掉不影响结果 */ }
    }
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine($"  FAIL  URL / 失败不缓存                     抛异常 {ex.GetType().Name}: {ex.Message}");
}

//真接口冒烟：只有显式加 --live 且配了 STJ_MAP_API_KEY 才会发出请求
if (args.Contains("--live"))
{
    Console.WriteLine("== 真接口冒烟（不打分，仅供参考）==");
    try
    {
        using var liveTransport = new AmapAroundSearch();
        var liveJson = await liveTransport.GetAroundJsonAsync(38.04480, 114.51200, true, CancellationToken.None);
        var livePois = POIHub.ParseAroundResponse(liveJson);
        Console.WriteLine($"  返回 {livePois.Count} 条");
        foreach (var one in livePois.Take(5))
        {
            Console.WriteLine($"    {one.Name}  {one.District} / {one.BusinessArea}");
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  失败：{ex.GetType().Name}: {ex.Message}");
    }
}

Console.WriteLine("== 回填：坐标 → 地理分组键写库 ==");
try
{
    //三栋地标楼 + 一个挂在 B1 下的商铺(cpid 指向 B1)，坐标按 GCJ-02 给
    const string backfillAroundJson =
        """
        {
          "status": "1",
          "info": "OK",
          "count": "4",
          "pois": [
            { "id": "B1", "name": "太和电子城", "location": "114.5120,38.0448", "typecode": "060101", "pname": "河北省", "cityname": "石家庄市", "adname": "桥西区", "business_area": "湾里庙步行街" },
            { "id": "B2", "name": "天元名品",   "location": "114.5133,38.0455", "typecode": "060101", "pname": "河北省", "cityname": "石家庄市", "adname": "桥西区", "business_area": "湾里庙步行街" },
            { "id": "B3", "name": "品汇大厦",   "location": "114.5146,38.0462", "typecode": "120201", "pname": "河北省", "cityname": "石家庄市", "adname": "桥西区", "business_area": "湾里庙步行街" },
            { "id": "C1", "name": "快印店",     "location": "114.5121,38.0449", "typecode": "060200", "cpid": "B1_SUB_1", "pname": "河北省", "cityname": "石家庄市", "adname": "桥西区", "business_area": "湾里庙步行街" }
          ]
        }
        """;

    var backfillDb = Path.Combine(Path.GetTempPath(), "geolab-back-" + Guid.NewGuid().ToString("N")[..8] + ".db");
    var backfillStore = new GeoStore(backfillDb);
    await backfillStore.InitializeAsync();

    //a1 在 38.04 区块，a2/a3 因为四舍五入落在 38.05 区块 —— 同一条街跨区块是常态，L3/L4 仍应一致
    //所以一共 3 个查询区块，每个要一份响应
    var backfillTransport = new FakeAroundTransport(backfillAroundJson, backfillAroundJson, backfillAroundJson);
    var backfillHub = new POIHub(backfillStore, backfillTransport);
    var shijiazhuang = new GeoPlace("中国", "河北省", "石家庄市", null, 0, "offline");
    var backfill = new GeoBackfill(backfillStore, backfillHub, new FakeGeocoder(shijiazhuang));

    //照片给 WGS-84：由目标 GCJ 位置反解，回填转回 GCJ 后正好对齐地标
    static GeoAssetPoint Wgs(string id, double gcjLat, double gcjLon)
    {
        var (lat, lon) = GeoCoordConverter.Gcj02ToWgs84(gcjLat, gcjLon);
        return new GeoAssetPoint(id, lat, lon);
    }
    var points = new List<GeoAssetPoint>
    {
        Wgs("a1", 38.04482, 114.51195),
        Wgs("a2", 38.04552, 114.51328),
        Wgs("a3", 38.04618, 114.51455),
        Wgs("a4", 38.04490, 114.51210),
        Wgs("b1", 38.30000, 114.10000),
        Wgs("b2", 38.30100, 114.10100),
    };

    var report = await backfill.RunAsync(points);
    Check("回填总数", () => report.Total, 6);
    Check("拿到 L5 的条数", () => report.HaveLandmark, 4);
    Check("只有前缀的条数", () => report.WithoutLandmark, 2);
    Check("没有区块出错", () => report.Failed, 0);
    Check("三个区块各请求一次", () => backfillTransport.Calls, 3);

    var geoA1 = await backfillStore.TryGetAssetGeoAsync("a1");
    var geoA2 = await backfillStore.TryGetAssetGeoAsync("a2");
    var geoA3 = await backfillStore.TryGetAssetGeoAsync("a3");
    var geoA4 = await backfillStore.TryGetAssetGeoAsync("a4");
    var geoB1 = await backfillStore.TryGetAssetGeoAsync("b1");

    Check("a1 的 L2 市", () => geoA1?.NameAt(2), "石家庄市");
    Check("a1 的 L3 区", () => geoA1?.NameAt(3), "桥西区");
    Check("a1 的 L4 地标", () => geoA1?.NameAt(4), "太和电子城");
    Check("a1 的 L5", () => geoA1?.NameAt(5), "太和电子城");
    Check("a2 的 L5", () => geoA2?.NameAt(5), "天元名品");
    Check("a3 的 L5", () => geoA3?.NameAt(5), "品汇大厦");
    Check("a4 的 L5 是商铺", () => geoA4?.NameAt(5), "快印店");
    Check("a4 的 L4 是区块容器", () => geoA4?.NameAt(4), "太和电子城");
    Check("远处照片没有 L5", () => geoB1?.NameAt(5), null);
    Check("远处照片仍有 L3", () => geoB1?.NameAt(3), "桥西区");
    Check("完整分组键可读", () => geoA1?.ToString(), "中国 / 河北省 / 石家庄市 / 桥西区 / 太和电子城 / 太和电子城");

    //再跑一次：区块都查过了，不该再发任何请求
    var secondReport = await backfill.RunAsync(points);
    Check("二次回填不再请求", () => backfillTransport.Calls, 3);
    Check("二次回填结果一致", () => secondReport.HaveLandmark, 4);

    backfillStore.Dispose();
    foreach (var f in new[] { backfillDb, backfillDb + "-wal", backfillDb + "-shm" })
    {
        try { File.Delete(f); } catch { /* 临时文件，删不掉不影响结果 */ }
    }
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine($"  FAIL  回填                               抛异常 {ex.GetType().Name}: {ex.Message}");
}

Console.WriteLine("== 坐标转换：WGS-84 → GCJ-02 ==");
try
{
    //天安门：WGS-84 转 GCJ-02 后应该偏移几百米，方向在东北
    var (tianLat, tianLon) = GeoCoordConverter.Wgs84ToGcj02(39.9087, 116.3975);
    var tianOffset = GeoMath.DistanceMeters(39.9087, 116.3975, tianLat, tianLon);
    Check("天安门偏移落在 300~900 米", () => tianOffset >= 300 && tianOffset <= 900, true);
    Check("天安门往东北偏移", () => tianLat > 39.9087 && tianLon > 116.3975, true);

    //东京在中国境外，必须原值返回，否则整张地图会错位
    var (tokyoLat, tokyoLon) = GeoCoordConverter.Wgs84ToGcj02(35.6812, 139.7671);
    Check("境外坐标不转换", () => tokyoLat == 35.6812 && tokyoLon == 139.7671, true);

    //石家庄：同样的偏移量级
    var (sjzLat, sjzLon) = GeoCoordConverter.Wgs84ToGcj02(38.0428, 114.5120);
    var sjzOffset = GeoMath.DistanceMeters(38.0428, 114.5120, sjzLat, sjzLon);
    Check("石家庄偏移落在 300~900 米", () => sjzOffset >= 300 && sjzOffset <= 900, true);

    //往返：GCJ-02 转回 WGS-84，误差应在一两米内
    var (backLat, backLon) = GeoCoordConverter.Gcj02ToWgs84(sjzLat, sjzLon);
    var backOffset = GeoMath.DistanceMeters(38.0428, 114.5120, backLat, backLon);
    Check("往返误差小于 2 米", () => backOffset < 2.0, true);

    //确定性：同输入必须同输出，否则地图上点会跳
    var (againLat, againLon) = GeoCoordConverter.Wgs84ToGcj02(38.0428, 114.5120);
    Check("同输入同输出", () => againLat == sjzLat && againLon == sjzLon, true);
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine($"  FAIL  坐标转换                           抛异常 {ex.GetType().Name}: {ex.Message}");
}

Console.WriteLine("== 城市名宽松比较（离线库与高德口径不同） ==");
try
{
    Check("石家庄 = 石家庄市", () => POILocator.SameCity("石家庄", "石家庄市"), true);
    Check("北京市 = 北京", () => POILocator.SameCity("北京市", "北京"), true);
    Check("石家庄市 ≠ 保定市", () => POILocator.SameCity("石家庄市", "保定市"), false);
    Check("任一方为空 → 放行", () => POILocator.SameCity(null, "石家庄市"), true);
    Check("名字只有后缀时不切成空串", () => POILocator.SameCity("市", "石家庄市"), false);
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine($"  FAIL  城市名比较                         抛异常 {ex.GetType().Name}: {ex.Message}");
}

//真机探查：打印真实返回的 type / typecode / cpid / parent，用来决定 L4/L5 的命名策略
//用法： $env:STJ_AMAP_KEY="你的key"; dotnet run --project tools\GeoLab -c Release -- --probe
if (args.Contains("--probe"))
{
    Console.WriteLine();
    Console.WriteLine("== 探针：真实 POI 字段 ==");
    var probes = new (string Label, double Lat, double Lon)[]
    {
        ("石家庄站",     38.010372, 114.484285),
        ("博物院",       38.049100, 114.518565),
        ("新百广场",     38.042924, 114.477480),
        ("万达广场",     38.024225, 114.545088),
        ("龙湖星悦荟",   38.016747, 114.563914),
        ("工业遗址公园", 38.057767, 114.563962),
        ("位同",         38.010972, 114.563257),
        ("翟营附近",     38.012302, 114.565614),
    };

    AmapAroundSearch? probeTransport = null;
    try
    {
        probeTransport = new AmapAroundSearch();
    }
    catch (Exception ex)
    {
        Console.WriteLine("  无法建立传输层：" + ex.Message);
    }

    if (probeTransport is not null)
    {
        using (probeTransport)
        {
            foreach (var probe in probes)
            {
                Console.WriteLine();
                Console.WriteLine($"--- {probe.Label}  ({probe.Lat}, {probe.Lon}) ---");
                try
                {
                    var raw = await probeTransport.GetAroundJsonAsync(probe.Lat, probe.Lon, true, CancellationToken.None);
                    var pois = POIHub.ParseAroundResponse(raw);
                    if (pois.Count == 0)
                    {
                        Console.WriteLine("  （带类型过滤后为空）");
                        continue;
                    }

                    var ids = new HashSet<string>(pois.Select(p => p.Id), StringComparer.Ordinal);
                    Console.WriteLine($"  {"名称",-18} {"typecode",-8} {"父楼",-22} {"商圈",-12} type");
                    var linked = 0;
                    foreach (var poi in pois.Take(12))
                    {
                        //cpid 指向的楼是否就在同一批候选里，决定能不能一次请求内归并
                        var hasParentInBatch = poi.Cpid is not null && ids.Contains(poi.Cpid);
                        if (hasParentInBatch) linked++;
                        var parentName = hasParentInBatch
                            ? pois.First(p => p.Id == poi.Cpid).Name
                            : (poi.Cpid is null ? "-" : "(不在本批)");
                        Console.WriteLine($"  {Cut(poi.Name, 18),-18} {poi.TypeCode ?? "-",-8} {Cut(parentName, 22),-22} {Cut(poi.BusinessArea ?? "-", 12),-12} {poi.TypeName ?? "-"}");
                    }
                    Console.WriteLine($"  共 {pois.Count} 条；前 12 条里父楼同批可见 {linked} 条");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  查询失败：" + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }
    }
}

//v5 探查：POI 2.0 用 show_fields 控制返回字段，business_area 与 cpid 都在里面
//用法： $env:STJ_MAP_API_KEY="key"; dotnet run --project tools\GeoLab -c Release -- --probe5
if (args.Contains("--probe5"))
{
    Console.WriteLine();
    Console.WriteLine("== 探针 v5（POI 2.0 / place/around）==");

    var v5key = Environment.GetEnvironmentVariable(AmapAroundSearch.KeyEnvironmentVariable);
    if (string.IsNullOrWhiteSpace(v5key))
    {
        Console.WriteLine("  未设置环境变量 " + AmapAroundSearch.KeyEnvironmentVariable);
    }
    else
    {
        var v5points = new (string Label, double Lat, double Lon)[]
        {
            ("石家庄站",     38.010372, 114.484285),
            ("博物院",       38.049100, 114.518565),
            ("新百广场",     38.042924, 114.477480),
            ("万达广场",     38.024225, 114.545088),
            ("龙湖星悦荟",   38.016747, 114.563914),
            ("工业遗址公园", 38.057767, 114.563962),
            ("位同",         38.010972, 114.563257),
            ("翟营附近",     38.012302, 114.565614),
        };

        //放宽类型：补交通枢纽、科教文化、体育休闲
        //190000 地名地址(道路名/路口名)不进主池，只做兜底，否则会挤掉地标本体
        const string v5Types = "120000|060000|170000|110000|140000|150000|080000";
        using var v5http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        foreach (var v5 in v5points)
        {
            //v5 的 QPS 限制更严，连发会报 CUQPS_HAS_EXCEEDED_THE_LIMIT
            await Task.Delay(400);

            //探针输入按 WGS-84 处理，转 GCJ-02 再查（与生产回填应有的行为一致）
            var (v5GcjLat, v5GcjLon) = GeoCoordConverter.Wgs84ToGcj02(v5.Lat, v5.Lon);

            Console.WriteLine();
            Console.WriteLine($"--- {v5.Label}  WGS({v5.Lat}, {v5.Lon}) → GCJ({v5GcjLat:0.000000}, {v5GcjLon:0.000000}) ---");
            try
            {
                var v5url = "https://restapi.amap.com/v5/place/around?key="
                    + Uri.EscapeDataString(v5key)
                    + "&location=" + v5GcjLon.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)
                    + "," + v5GcjLat.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)
                    + "&radius=2000&sortrule=distance&page_size=25&page_num=1"
                    + "&types=" + v5Types
                    + "&show_fields=business,indoor";

                var v5json = await v5http.GetStringAsync(v5url);
                using var v5doc = System.Text.Json.JsonDocument.Parse(v5json);
                var v5root = v5doc.RootElement;

                if (!v5root.TryGetProperty("status", out var v5status) || v5status.GetString() != "1")
                {
                    Console.WriteLine("  接口失败：" + v5json.Substring(0, Math.Min(200, v5json.Length)));
                    continue;
                }
                if (!v5root.TryGetProperty("pois", out var v5pois) || v5pois.ValueKind != System.Text.Json.JsonValueKind.Array)
                {
                    Console.WriteLine("  没有 pois 字段");
                    continue;
                }

                //先建 id → 名称表，用来把 cpid 翻译成父楼名字
                var v5names = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var item in v5pois.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var idEl) && idEl.ValueKind == System.Text.Json.JsonValueKind.String &&
                        item.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        var idText = idEl.GetString();
                        var nameText = nameEl.GetString();
                        if (!string.IsNullOrEmpty(idText) && !string.IsNullOrEmpty(nameText)) v5names[idText] = nameText;
                    }
                }

                Console.WriteLine($"  {"#",-3} {"距离m",-7} {"名称",-24} {"typecode",-9} {"父楼(cpid 解析)",-16} {"商圈",-10} type");
                var v5total = 0;
                var v5kept = 0;
                var v5noise = 0;
                var v5indoor = 0;
                var v5resolved = 0;
                var v5seen = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var item in v5pois.EnumerateArray())
                {
                    v5total++;

                    string? S(string name)
                    {
                        if (!item.TryGetProperty(name, out var el) || el.ValueKind != System.Text.Json.JsonValueKind.String) return null;
                        var text = el.GetString();
                        return string.IsNullOrWhiteSpace(text) ? null : text;
                    }

                    var cpid = S("cpid");
                    if (cpid is null && item.TryGetProperty("indoor", out var indoor) && indoor.ValueKind == System.Text.Json.JsonValueKind.Object &&
                        indoor.TryGetProperty("cpid", out var indoorCpid) && indoorCpid.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        cpid = indoorCpid.GetString();
                    }
                    var biz = S("business_area");
                    if (biz is null && item.TryGetProperty("business", out var business) && business.ValueKind == System.Text.Json.JsonValueKind.Object &&
                        business.TryGetProperty("business_area", out var bizEl) && bizEl.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        biz = bizEl.GetString();
                    }

                    //噪音直接跳过，不再打印：停车场/公交站/出租车/上下客区/地铁出入口/纯公司
                    var code = S("typecode") ?? "";
                    var noise = code.StartsWith("1509") || code.StartsWith("1507") ||
                                code.StartsWith("1511") || code.StartsWith("1514") ||
                                code.StartsWith("150501") ||
                                code.StartsWith("1702");
                    if (noise) { v5noise++; continue; }

                    //cpid 形如 B01370Y3C6_B0M6J9GSST_2，逐段拆开看哪一段能对上同批 POI 的 id
                    string? parentName = null;
                    if (!string.IsNullOrEmpty(cpid))
                    {
                        v5indoor++;
                        foreach (var piece in cpid.Split('_', StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (v5names.TryGetValue(piece, out var found)) { parentName = found; break; }
                        }
                        if (parentName is not null) v5resolved++;
                    }

                    var name = S("name") ?? "-";
                    v5seen[name] = v5seen.TryGetValue(name, out var dup) ? dup + 1 : 1;

                    //POI 中心点到查询点的实际距离，用来核对"最近"到底是不是真的最近
                    var loc = S("location")?.Split(',');
                    var dist = -1.0;
                    if (loc is { Length: >= 2 } &&
                        double.TryParse(loc[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var plon) &&
                        double.TryParse(loc[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var plat))
                    {
                        dist = GeoMath.DistanceMeters(v5GcjLat, v5GcjLon, plat, plon);
                    }

                    v5kept++;
                    var parentText = parentName ?? (string.IsNullOrEmpty(cpid) ? "(本体)" : "(父楼不在本批)");
                    var distText = dist < 0 ? "-" : dist.ToString("0");
                    Console.WriteLine($"  {v5kept,-3} {distText,-7} {Cut(name, 24),-24} {Cut(code, 9),-9} {Cut(parentText, 16),-16} {Cut(biz ?? "-", 10),-10} {S("type") ?? "-"}");
                }

                Console.WriteLine($"  请求 {v5total} 条，过滤噪音 {v5noise} 条，保留 {v5kept} 条；室内设施 {v5indoor} 条，其中能解析到父楼 {v5resolved} 条");
                var v5dups = v5seen.Where(kv => kv.Value > 1).Select(kv => kv.Key + "×" + kv.Value).ToArray();
                if (v5dups.Length > 0) Console.WriteLine("  重名：" + string.Join("、", v5dups));
            }
            catch (Exception ex)
            {
                Console.WriteLine("  查询失败：" + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}

//逆地理编码探查：看 regeo 返回的 addressComponent 里有没有乡镇/村名
//用法： $env:STJ_MAP_API_KEY="key"; dotnet run --project tools\GeoLab -c Release -- --regeo
if (args.Contains("--regeo"))
{
    Console.WriteLine();
    Console.WriteLine("== 逆地理编码 regeo（寺下村，GCJ 直接用）==");
    var rkey = Environment.GetEnvironmentVariable(AmapAroundSearch.KeyEnvironmentVariable);
    if (string.IsNullOrWhiteSpace(rkey))
    {
        Console.WriteLine("  未设置环境变量 " + AmapAroundSearch.KeyEnvironmentVariable);
    }
    else
    {
        using var rhttp = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var rurl = "https://restapi.amap.com/v3/geocode/regeo?key=" + Uri.EscapeDataString(rkey)
            + "&location=114.820613,38.213053&extensions=all&radius=1000&output=JSON";
        try
        {
            var rjson = await rhttp.GetStringAsync(rurl);
            using var rdoc = System.Text.Json.JsonDocument.Parse(rjson);
            var rroot = rdoc.RootElement;
            var indent = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
            if (rroot.TryGetProperty("regeocode", out var regeo))
            {
                if (regeo.TryGetProperty("addressComponent", out var ac))
                {
                    Console.WriteLine("  addressComponent:");
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(ac, indent));
                }
                if (regeo.TryGetProperty("pois", out var rpois) && rpois.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    Console.WriteLine($"  pois 共 {rpois.GetArrayLength()} 条，前 8：");
                    var n = 0;
                    foreach (var p in rpois.EnumerateArray())
                    {
                        if (n++ >= 8) break;
                        string? F(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
                        Console.WriteLine($"    {F("name")}  |  {F("type")}  |  {F("distance")}m");
                    }
                }
            }
            else
            {
                Console.WriteLine("  原始返回：" + rjson.Substring(0, Math.Min(400, rjson.Length)));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("  失败：" + ex.GetType().Name + ": " + ex.Message);
        }
    }
}

//排查：同一坐标用不同查法，看 place/around 到底能不能搜出寺下村
//用法： $env:STJ_MAP_API_KEY="key"; dotnet run --project tools\GeoLab -c Release -- --why
if (args.Contains("--why"))
{
    Console.WriteLine();
    Console.WriteLine("== 排查 place/around 为何搜不到寺下村（GCJ 114.820613,38.213053）==");
    var wkey = Environment.GetEnvironmentVariable(AmapAroundSearch.KeyEnvironmentVariable);
    if (string.IsNullOrWhiteSpace(wkey))
    {
        Console.WriteLine("  未设置环境变量 " + AmapAroundSearch.KeyEnvironmentVariable);
    }
    else
    {
        using var whttp = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var configs = new (string Label, string Query)[]
        {
            ("types=190108(村庄级)", "&types=190108"),
            ("types=190100(普通地名)", "&types=190100"),
            ("types=190000(地名大类)", "&types=190000"),
            ("不带types", ""),
            ("keywords=寺下村", "&keywords=" + Uri.EscapeDataString("寺下村")),
        };
        foreach (var cfg in configs)
        {
            await Task.Delay(450);
            Console.WriteLine();
            Console.WriteLine($"--- {cfg.Label} ---");
            try
            {
                var wurl = "https://restapi.amap.com/v5/place/around?key=" + Uri.EscapeDataString(wkey)
                    + "&location=114.820613,38.213053&radius=2000&sortrule=distance&page_size=25&page_num=1&show_fields=business,indoor"
                    + cfg.Query;
                var wjson = await whttp.GetStringAsync(wurl);
                using var wdoc = System.Text.Json.JsonDocument.Parse(wjson);
                var wroot = wdoc.RootElement;
                if (!wroot.TryGetProperty("status", out var ws) || ws.GetString() != "1")
                {
                    Console.WriteLine("  接口失败：" + wjson.Substring(0, Math.Min(160, wjson.Length)));
                    continue;
                }
                if (!wroot.TryGetProperty("pois", out var wpois) || wpois.ValueKind != System.Text.Json.JsonValueKind.Array)
                {
                    Console.WriteLine("  无 pois");
                    continue;
                }
                var wcount = wpois.GetArrayLength();
                var hasVillage = false;
                var wn = 0;
                foreach (var p in wpois.EnumerateArray())
                {
                    string? F(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
                    var nm = F("name");
                    if (nm == "寺下村") hasVillage = true;
                    if (wn++ < 6) Console.WriteLine($"    {nm}  |  {F("typecode")}  |  {F("distance")}m");
                }
                Console.WriteLine($"  共 {wcount} 条；含「寺下村」本体：{(hasVillage ? "是" : "否")}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  失败：" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        //再试关键字搜索 place/text（与 around 同属 POI 搜索，共用额度池）
        var textConfigs = new (string Label, string Query)[]
        {
            ("text keywords=寺下村", "&keywords=" + Uri.EscapeDataString("寺下村")),
            ("text keywords=寺下村 types=190108", "&keywords=" + Uri.EscapeDataString("寺下村") + "&types=190108"),
            ("text keywords=寺下村 city=石家庄", "&keywords=" + Uri.EscapeDataString("寺下村") + "&city=" + Uri.EscapeDataString("石家庄")),
        };
        foreach (var cfg in textConfigs)
        {
            await Task.Delay(450);
            Console.WriteLine();
            Console.WriteLine($"--- {cfg.Label} ---");
            try
            {
                var turl = "https://restapi.amap.com/v5/place/text?key=" + Uri.EscapeDataString(wkey)
                    + "&page_size=25&page_num=1&show_fields=business,indoor" + cfg.Query;
                var tjson = await whttp.GetStringAsync(turl);
                using var tdoc = System.Text.Json.JsonDocument.Parse(tjson);
                var troot = tdoc.RootElement;
                if (!troot.TryGetProperty("status", out var ts) || ts.GetString() != "1")
                {
                    Console.WriteLine("  接口失败：" + tjson.Substring(0, Math.Min(160, tjson.Length)));
                    continue;
                }
                if (!troot.TryGetProperty("pois", out var tpois) || tpois.ValueKind != System.Text.Json.JsonValueKind.Array)
                {
                    Console.WriteLine("  无 pois");
                    continue;
                }
                var tcount = tpois.GetArrayLength();
                var hasVillage = false;
                var tn = 0;
                foreach (var p in tpois.EnumerateArray())
                {
                    string? F(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
                    var nm = F("name");
                    if (nm == "寺下村") hasVillage = true;
                    if (tn++ < 8) Console.WriteLine($"    {nm}  |  {F("typecode")}  |  {F("cityname")}{F("adname")}");
                }
                Console.WriteLine($"  共 {tcount} 条；含「寺下村」本体：{(hasVillage ? "是" : "否")}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  失败：" + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}

// dump POI 完整字段，看行政键(乡镇/村)是否藏在 address 或其它字段里
if (args.Contains("--addr"))
{
    Console.WriteLine();
    Console.WriteLine("== POI 完整字段（寺下村，GCJ 直接用）==");
    var akey = Environment.GetEnvironmentVariable(AmapAroundSearch.KeyEnvironmentVariable);
    if (string.IsNullOrWhiteSpace(akey))
    {
        Console.WriteLine("  未设置 key");
    }
    else
    {
        using var ahttp = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var aurl = "https://restapi.amap.com/v5/place/around?key=" + Uri.EscapeDataString(akey)
            + "&location=114.820613,38.213053&radius=1000&sortrule=distance&page_size=10&page_num=1"
            + "&types=090000|140000|130000|190000&show_fields=business,indoor,children,navi";
        try
        {
            var ajson = await ahttp.GetStringAsync(aurl);
            using var adoc = System.Text.Json.JsonDocument.Parse(ajson);
            var indent = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
            if (adoc.RootElement.TryGetProperty("pois", out var apois) && apois.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var an = 0;
                foreach (var p in apois.EnumerateArray())
                {
                    if (an++ >= 3) break;
                    Console.WriteLine($"  --- POI {an} 完整字段 ---");
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(p, indent));
                }
            }
            else Console.WriteLine("  无 pois：" + ajson.Substring(0, Math.Min(200, ajson.Length)));
        }
        catch (Exception ex) { Console.WriteLine("  失败：" + ex.Message); }
    }
}

//用当前生产参数(types/半径/排序)探郊区，看 L3 为何空
if (args.Contains("--l3"))
{
    Console.WriteLine();
    Console.WriteLine("== 生产参数探郊区（GCJ 114.820613,38.213053, radius800 weight）==");
    var l3key = Environment.GetEnvironmentVariable(AmapAroundSearch.KeyEnvironmentVariable);
    if (string.IsNullOrWhiteSpace(l3key))
    {
        Console.WriteLine("  未设置 key");
    }
    else
    {
        using var l3http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        //与 AmapAroundSearch 当前生产配置一致
        var l3url = "https://restapi.amap.com/v5/place/around?key=" + Uri.EscapeDataString(l3key)
            + "&location=114.820613,38.213053&radius=800&sortrule=weight&page_size=25&page_num=1"
            + "&types=120000|060000|170000|110000|140000|150000|080000&show_fields=business,indoor";
        try
        {
            var l3json = await l3http.GetStringAsync(l3url);
            using var l3doc = System.Text.Json.JsonDocument.Parse(l3json);
            var l3root = l3doc.RootElement;
            if (!l3root.TryGetProperty("status", out var l3s) || l3s.GetString() != "1")
            {
                Console.WriteLine("  接口失败：" + l3json.Substring(0, Math.Min(160, l3json.Length)));
            }
            else if (!l3root.TryGetProperty("pois", out var l3pois) || l3pois.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                Console.WriteLine("  无 pois 字段");
            }
            else
            {
                Console.WriteLine($"  共 {l3pois.GetArrayLength()} 条：");
                var l3n = 0;
                foreach (var p in l3pois.EnumerateArray())
                {
                    if (l3n++ >= 12) break;
                    string? F(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
                    Console.WriteLine($"    {F("name")}  |  {F("typecode")}  |  adname={F("adname")}  |  {F("distance")}m");
                }
            }
        }
        catch (Exception ex) { Console.WriteLine("  失败：" + ex.Message); }
    }
}

//真实回填管线复现：原始 EXIF(WGS) → 真接口 → GeoBackfill，看写出的各级
if (args.Contains("--backfill"))
{
    Console.WriteLine();
    Console.WriteLine("== 真实回填复现（寺下村原始 EXIF WGS 38.212733,114.815072）==");
    var bkey = Environment.GetEnvironmentVariable(AmapAroundSearch.KeyEnvironmentVariable);
    if (string.IsNullOrWhiteSpace(bkey))
    {
        Console.WriteLine("  未设置 key");
    }
    else
    {
        var bdb = Path.Combine(Path.GetTempPath(), "geolab-bf-" + Guid.NewGuid().ToString("N")[..8] + ".db");
        var bstore = new GeoStore(bdb);
        await bstore.InitializeAsync();
        try
        {
            using var btransport = new AmapAroundSearch(bkey);
            var bhub = new POIHub(bstore, btransport);
            var bgeocoder = new OfflineGeocoder();
            await bgeocoder.EnsureLoadedAsync();
            Console.WriteLine($"  离线库就绪={bgeocoder.IsReady} 城市数={bgeocoder.CityCount}");

            var bbackfill = new GeoBackfill(bstore, bhub, bgeocoder);
            var bpoints = new List<GeoAssetPoint> { new("test", 38.212733, 114.815072) };
            var breport = await bbackfill.RunAsync(bpoints);
            Console.WriteLine($"  回填报告: 总{breport.Total} 有地标{breport.HaveLandmark} 无地标{breport.WithoutLandmark} 失败{breport.Failed}");

            var bpath = await bstore.TryGetAssetGeoAsync("test");
            Console.WriteLine("  写出的地理分组键:");
            for (var lv = 0; lv < 6; lv++) Console.WriteLine($"    L{lv} = {bpath?.NameAt(lv) ?? "(null)"}");
            Console.WriteLine($"    可读 = {bpath}");

            var (bGcjLat, bGcjLon) = GeoCoordConverter.Wgs84ToGcj02(38.212733, 114.815072);
            var bchunk = POIHub.GetChunkKey(bGcjLat, bGcjLon);
            var bpois = await bstore.ListPoisAsync(bchunk);
            Console.WriteLine($"  区块 {bchunk}（GCJ {bGcjLat:0.000000},{bGcjLon:0.000000}）缓存 POI {bpois.Count} 条，前 6：");
            foreach (var p in bpois.Take(6))
                Console.WriteLine($"    {p.Name}  |  {p.TypeCode}  |  adname={p.District}  |  biz={p.BusinessArea}");
        }
        catch (Exception ex) { Console.WriteLine("  失败：" + ex.GetType().Name + ": " + ex.Message); }
        finally
        {
            bstore.Dispose();
            foreach (var f in new[] { bdb, bdb + "-wal", bdb + "-shm" }) { try { File.Delete(f); } catch { } }
        }
    }
}

static string Cut(string text, int max)
    => text.Length <= max ? text : text[..(max - 1)] + "…";

Console.WriteLine();
Console.WriteLine($"通过 {passed}，失败 {failed}");
return failed == 0 ? 0 : 1;