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
Check("z4 → 国(0)", () => GeoZoom.LevelFor(ShijiazhuangLat, 4), 0);
Check("z8 → 省(1)", () => GeoZoom.LevelFor(ShijiazhuangLat, 8), 1);
Check("z11 → 市(2)", () => GeoZoom.LevelFor(ShijiazhuangLat, 11), 2);
Check("z13 → 市(2)", () => GeoZoom.LevelFor(ShijiazhuangLat, 13), 2);
Check("z15 → 区(3)", () => GeoZoom.LevelFor(ShijiazhuangLat, 15), 3);
Check("z17 → 街道(4)", () => GeoZoom.LevelFor(ShijiazhuangLat, 17), 4);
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

    var chunkPrefix = POILocator.BuildChunkPrefix(cityPath, POITaihe);
    Check("区块前缀 L2 市", () => chunkPrefix.NameAt(2), "石家庄市");
    Check("区块前缀 L3 区", () => chunkPrefix.NameAt(3), "桥西区");
    Check("区块前缀 L4 商圈", () => chunkPrefix.NameAt(4), "湾里庙步行街");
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
    Check("完整分组键 L4", () => full1.NameAt(4), "湾里庙步行街");
    Check("完整分组键 L5", () => full1.NameAt(5), "太和电子城");
    Check("完整分组键可读", () => full1.ToString(), "中国 / 河北省 / 石家庄市 / 桥西区 / 湾里庙步行街 / 太和电子城");

    var POIBeijing = new POI("B0FF9", "西单大悦城", 39.91000, 116.37400,
        City: "北京市", District: "西城区", BusinessArea: "西单");
    Check("跨市拦截 → null", () => POILocator.FindNearest(new[] { POIBeijing }, 38.04480, 114.51200, "石家庄市"), null);
    Check("空候选 → null", () => POILocator.FindNearest(Array.Empty<POI>(), 38.04480, 114.51200, "石家庄市"), null);

    // 降级：最近的楼太远就留空L5只显示到商圈
    Check("200 米内仍归属", () => POILocator.FindNearest(new[] { POITaihe }, 38.04660, 114.51200, "石家庄市")?.Name, "太和电子城");
    Check("超过 300 米 → 不归属", () => POILocator.FindNearest(new[] { POITaihe }, 38.04950, 114.51200, "石家庄市"), null);

    var vaguePOI = new POI("B0FFA", "某村口小卖部", 38.20000, 114.30000, City: "石家庄市");
    Check("区/商圈缺失时保留城市级", () => POILocator.BuildChunkPrefix(cityPath, vaguePOI).NameAt(3), null);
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

    //换一区块：第一次返回空，触发不带类型重查
    var emptyThenHits = new FakeAroundTransport("""{"status":"1","pois":[]}""", cannedAroundJson);
    var hub2 = new POIHub(hubStore, emptyThenHits);
    var reduced = await hub2.GetPoisAsync(38.30000, 114.10000);
    Check("空结果后重查一次", () => emptyThenHits.Calls, 2);
    Check("重查拿到地标", () => reduced.Count, 2);
    Check("重查是不带类型过滤的", () => emptyThenHits.LastFilterTypes, false);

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
           && urlWithTypes.Contains("offset=25")
           && urlWithTypes.Contains("sortrule=weight"), true);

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
    //三栋楼，跟前面用的坐标一致
    const string backfillAroundJson =
        """
        {
          "status": "1",
          "info": "OK",
          "count": "3",
          "pois": [
            { "id": "B1", "name": "太和电子城", "location": "114.5120,38.0448", "pname": "河北省", "cityname": "石家庄市", "adname": "桥西区", "business_area": "湾里庙步行街" },
            { "id": "B2", "name": "天元名品",   "location": "114.5133,38.0455", "pname": "河北省", "cityname": "石家庄市", "adname": "桥西区", "business_area": "湾里庙步行街" },
            { "id": "B3", "name": "品汇大厦",   "location": "114.5146,38.0462", "pname": "河北省", "cityname": "石家庄市", "adname": "桥西区", "business_area": "湾里庙步行街" }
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

    var points = new List<GeoAssetPoint>
    {
        new("a1", 38.04482, 114.51195),
        new("a2", 38.04552, 114.51328),
        new("a3", 38.04618, 114.51455),
        new("b1", 38.30000, 114.10000),
        new("b2", 38.30100, 114.10100),
    };

    var report = await backfill.RunAsync(points);
    Check("回填总数", () => report.Total, 5);
    Check("拿到 L5 的条数", () => report.HaveLandmark, 3);
    Check("只有前缀的条数", () => report.WithoutLandmark, 2);
    Check("没有区块出错", () => report.Failed, 0);
    Check("三个区块各请求一次", () => backfillTransport.Calls, 3);

    var geoA1 = await backfillStore.TryGetAssetGeoAsync("a1");
    var geoA2 = await backfillStore.TryGetAssetGeoAsync("a2");
    var geoA3 = await backfillStore.TryGetAssetGeoAsync("a3");
    var geoB1 = await backfillStore.TryGetAssetGeoAsync("b1");

    Check("a1 的 L2 市", () => geoA1?.NameAt(2), "石家庄市");
    Check("a1 的 L3 区", () => geoA1?.NameAt(3), "桥西区");
    Check("a1 的 L4 商圈", () => geoA1?.NameAt(4), "湾里庙步行街");
    Check("a1 的 L5", () => geoA1?.NameAt(5), "太和电子城");
    Check("a2 的 L5", () => geoA2?.NameAt(5), "天元名品");
    Check("a3 的 L5", () => geoA3?.NameAt(5), "品汇大厦");
    Check("a1~a3 的 L4 相同", () => geoA1?.NameAt(4) == geoA2?.NameAt(4) && geoA2?.NameAt(4) == geoA3?.NameAt(4), true);
    Check("远处照片没有 L5", () => geoB1?.NameAt(5), null);
    Check("远处照片仍有 L3", () => geoB1?.NameAt(3), "桥西区");
    Check("完整分组键可读", () => geoA1?.ToString(), "中国 / 河北省 / 石家庄市 / 桥西区 / 湾里庙步行街 / 太和电子城");

    //再跑一次：两个区块都查过了，不该再发任何请求
    var secondReport = await backfill.RunAsync(points);
    Check("二次回填不再请求", () => backfillTransport.Calls, 3);
    Check("二次回填结果一致", () => secondReport.HaveLandmark, 3);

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
                        Console.WriteLine($"  {Trim(poi.Name, 18),-18} {poi.TypeCode ?? "-",-8} {Trim(parentName, 22),-22} {Trim(poi.BusinessArea ?? "-", 12),-12} {poi.TypeName ?? "-"}");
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

static string Trim(string text, int max)
    => text.Length <= max ? text : text[..(max - 1)] + "…";

Console.WriteLine();
Console.WriteLine($"通过 {passed}，失败 {failed}");
return failed == 0 ? 0 : 1;