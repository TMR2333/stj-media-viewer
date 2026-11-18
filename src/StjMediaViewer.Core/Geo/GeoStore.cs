using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 地理分组键的持久化，数据落在 catalog.db  [类]<br/>
/// 六张表：<br/>
///   asset_geo           一张素材 → 一条地理分组键(L0~L5)<br/>
///   geo_lookup          一个约 100 米的格子 → 一条地理分组键前缀(L0~L4)<br/>
///   geo_regions         用户绘制的区域（多边形 + 名称 + 仅改某一级）<br/>
///   asset_geo_override  某张素材某一级的手动改名<br/>
///   geo_poi             一个 1km 查询格 → 搜回来的地标(L5 候选)<br/>
///   geo_cell            哪些 1km 查询格已经搜过
/// </summary>
public sealed class GeoStore : IDisposable
{
    private readonly string _dbPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SqliteConnection? _conn;
    private bool _initialized;
    private bool _disposed;

    /// <summary>构造实例  [构造函数]<br/>参数：catalog.db 的绝对路径（与 SqliteAssetStore 共用同一文件）</summary>
    public GeoStore(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
            throw new ArgumentException("数据库路径不能为空", nameof(dbPath));
        _dbPath = Path.GetFullPath(dbPath);
    }

    public string DatabasePath => _dbPath;

    // ==================================================================== 生命周期

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            await Task.Run(OpenAndCreate, ct).ConfigureAwait(false);
            _initialized = true;
        }
        finally { _gate.Release(); }
    }

    private void OpenAndCreate()
    {
        var dir = Path.GetDirectoryName(_dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 15,
        }.ToString());
        _conn.Open();

        Execute("PRAGMA journal_mode=WAL;");
        Execute("PRAGMA busy_timeout=8000;");
        Execute("PRAGMA synchronous=NORMAL;");

        Execute(DdlAssetGeo);
        Execute(DdlGeoLookup);
        Execute(DdlGeoRegions);
        Execute(DdlAssetGeoOverride);
        Execute(DdlGeoPoi);
        Execute(DdlGeoCell);
    }

    private void Execute(string sql)
    {
        using var cmd = _conn!.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _conn?.Dispose(); } catch { }
        _conn = null;
    }

    /// <summary>asset_geo 建表语句：一张素材对应一条地理分组键(L0~L5)，不设外键</summary>
    private static string DdlAssetGeo
    {
        get =>
            """
            CREATE TABLE IF NOT EXISTS asset_geo (
                asset_id    TEXT PRIMARY KEY NOT NULL,
                path_json   TEXT NOT NULL DEFAULT '[]',
                lat         REAL,
                lon         REAL,
                source      TEXT,
                resolved_at INTEGER NOT NULL DEFAULT 0
            );
            """;
    }

    /// <summary>geo_lookup 建表语句：约 100 米一格的缓存表</summary>
    private const string DdlGeoLookup =
        """
        CREATE TABLE IF NOT EXISTS geo_lookup (
            cell_key    TEXT PRIMARY KEY NOT NULL,
            path_json   TEXT NOT NULL DEFAULT '[]',
            poi_lat     REAL,
            poi_lon     REAL,
            source      TEXT,
            resolved_at INTEGER NOT NULL DEFAULT 0,
            fail_count  INTEGER NOT NULL DEFAULT 0
        );
        """;

    /// <summary>geo_regions 建表语句：用户绘制的区域，level 为选中的那一级</summary>
    private const string DdlGeoRegions =
        """
        CREATE TABLE IF NOT EXISTS geo_regions (
            id           TEXT PRIMARY KEY NOT NULL,
            name         TEXT NOT NULL,
            level        INTEGER NOT NULL,
            polygon_json TEXT NOT NULL,
            color        TEXT,
            created_at   INTEGER NOT NULL DEFAULT 0
        );
        """;

    /// <summary>asset_geo_override 建表语句：手动改名，与自动解析结果分开存放</summary>
    private const string DdlAssetGeoOverride =
        """
        CREATE TABLE IF NOT EXISTS asset_geo_override (
            asset_id   TEXT NOT NULL,
            level      INTEGER NOT NULL,
            value      TEXT NOT NULL,
            region_id  TEXT,
            created_at INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (asset_id, level)
        );
        """;


    /// <summary>
    /// 把坐标换算成缓存格子键  [静态函数]<br/>
    /// 参数：纬度 经度<br/>
    /// 经纬度各取 3 位小数（约 100 米），形如"38.043,114.514"
    /// </summary>
    public static string CellKey(double latitude, double longitude)
    {
        //用 InvariantCulture 拼键，避免区域设置把小数点变成逗号
        return latitude.ToString("0.000", CultureInfo.InvariantCulture) + "," +
               longitude.ToString("0.000", CultureInfo.InvariantCulture);
    }


    /// <summary>
    /// 写入一条素材的地理分组键(L0~L5)，已存在则覆盖  [实例函数]<br/>
    /// 参数：素材编号 地理分组键 纬度 经度 来源(amap/offline/manual) 取消令牌
    /// </summary>
    public async Task SetAssetGeoAsync(
        string assetId,
        GeoPath path,
        double? latitude,
        double? longitude,
        string source,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(assetId);
        var conn = _conn ?? throw new InvalidOperationException("先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO asset_geo(asset_id, path_json, lat, lon, source, resolved_at)
                VALUES($id, $path, $lat, $lon, $source, $at)
                ON CONFLICT(asset_id) DO UPDATE SET
                    path_json   = excluded.path_json,
                    lat         = excluded.lat,
                    lon         = excluded.lon,
                    source      = excluded.source,
                    resolved_at = excluded.resolved_at
                ;
                """;
            cmd.Parameters.AddWithValue("$id", assetId);
            cmd.Parameters.AddWithValue("$path", path.ToJson());
            cmd.Parameters.AddWithValue("$lat", (object?)latitude ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$lon", (object?)longitude ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$source", source);
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 读回一条素材的地理分组键(L0~L5)  [实例函数]<br/>
    /// 参数：素材编号 取消令牌<br/>
    /// 该素材从未解析过时返回 null
    /// </summary>
    public async Task<GeoPath?> TryGetAssetGeoAsync(string assetId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(assetId);
        var conn = _conn ?? throw new InvalidOperationException("先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT path_json FROM asset_geo WHERE asset_id = $id LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", assetId);

            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            //没有读到行说明该素材从未解析过
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
            return GeoPath.Parse(reader.GetString(0));
        }
        finally { _gate.Release(); }
    }


    // ==================================================================== 周边搜索缓存

    /// <summary>geo_poi 建表语句：周边搜索回来的地标，按 1km 查询格挂上</summary>
    private const string DdlGeoPoi =
        """
        CREATE TABLE IF NOT EXISTS geo_poi (
            poi_id        TEXT PRIMARY KEY NOT NULL,
            name          TEXT NOT NULL,
            lat           REAL NOT NULL,
            lon           REAL NOT NULL,
            typecode      TEXT,
            address       TEXT,
            pname         TEXT,
            cityname      TEXT,
            adname        TEXT,
            business_area TEXT,
            cell_key      TEXT NOT NULL,
            fetched_at    INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_geo_poi_cell ON geo_poi(cell_key);
        """;

    /// <summary>geo_cell 建表语句：记录哪些 1km 格已经查过，空结果也要记，否则会反复重查</summary>
    private const string DdlGeoCell =
        """
        CREATE TABLE IF NOT EXISTS geo_cell (
            cell_key   TEXT PRIMARY KEY NOT NULL,
            poi_count  INTEGER NOT NULL DEFAULT 0,
            queried_at INTEGER NOT NULL DEFAULT 0
        );
        """;

    /// <summary>该查询格是否已经查过  [实例函数]<br/>
    /// 参数：查询格键 取消令牌<br/>
    /// 查过但一条地标都没搜到的格子也算查过，不会重复请求
    /// </summary>
    public async Task<bool> IsCellQueriedAsync(string cellKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(cellKey);
        var conn = _conn ?? throw new InvalidOperationException("先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM geo_cell WHERE cell_key = $key LIMIT 1;";
            cmd.Parameters.AddWithValue("$key", cellKey);
            var found = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return found != null;
        }
        finally { _gate.Release(); }
    }

    /// <summary>标记某查询格已查完  [实例函数]<br/>
    /// 参数：查询格键 搜到的地标条数 取消令牌
    /// </summary>
    public async Task MarkCellQueriedAsync(string cellKey, int poiCount, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(cellKey);
        var conn = _conn ?? throw new InvalidOperationException("先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO geo_cell(cell_key, poi_count, queried_at) VALUES($key, $count, $at)
                ON CONFLICT(cell_key) DO UPDATE SET poi_count = excluded.poi_count, queried_at = excluded.queried_at;
                """;
            cmd.Parameters.AddWithValue("$key", cellKey);
            cmd.Parameters.AddWithValue("$count", poiCount);
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>批量写入某查询格的地标，同一 poi_id 覆盖  [实例函数]<br/>
    /// 参数：查询格键 地标集 取消令牌
    /// </summary>
    public async Task UpsertPoisAsync(string cellKey, IReadOnlyList<POI> pois, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(cellKey);
        var conn = _conn ?? throw new InvalidOperationException("先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var tx = conn.BeginTransaction();
            foreach (var poi in pois)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    """
                    INSERT INTO geo_poi(poi_id, name, lat, lon, typecode, address, pname, cityname, adname, business_area, cell_key, fetched_at)
                    VALUES($id, $name, $lat, $lon, $type, $addr, $pname, $city, $adname, $biz, $cell, $at)
                    ON CONFLICT(poi_id) DO UPDATE SET
                        name          = excluded.name,
                        lat           = excluded.lat,
                        lon           = excluded.lon,
                        typecode      = excluded.typecode,
                        address       = excluded.address,
                        pname         = excluded.pname,
                        cityname      = excluded.cityname,
                        adname        = excluded.adname,
                        business_area = excluded.business_area,
                        cell_key      = excluded.cell_key,
                        fetched_at    = excluded.fetched_at
                    ;
                    """;
                cmd.Parameters.AddWithValue("$id", poi.Id);
                cmd.Parameters.AddWithValue("$name", poi.Name);
                cmd.Parameters.AddWithValue("$lat", poi.Latitude);
                cmd.Parameters.AddWithValue("$lon", poi.Longitude);
                cmd.Parameters.AddWithValue("$type", (object?)poi.TypeCode ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$addr", (object?)poi.Address ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$pname", (object?)poi.Province ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$city", (object?)poi.City ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$adname", (object?)poi.District ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$biz", (object?)poi.BusinessArea ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$cell", cellKey);
                cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            tx.Commit();
        }
        finally { _gate.Release(); }
    }

    /// <summary>读回某查询格缓存的地标  [实例函数]<br/>
    /// 参数：查询格键 取消令牌<br/>
    /// 该格没查过时返回空列表，调用方靠 IsCellQueriedAsync 区分"没查过"和"查过但没有"
    /// </summary>
    public async Task<IReadOnlyList<POI>> ListPoisAsync(string cellKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(cellKey);
        var conn = _conn ?? throw new InvalidOperationException("先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT poi_id, name, lat, lon, typecode, address, pname, cityname, adname, business_area
                FROM geo_poi WHERE cell_key = $key ORDER BY rowid;
                """;
            cmd.Parameters.AddWithValue("$key", cellKey);

            var list = new List<POI>();
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(new POI(
                    Id: reader.GetString(0),
                    Name: reader.GetString(1),
                    Latitude: reader.GetDouble(2),
                    Longitude: reader.GetDouble(3),
                    TypeCode: reader.IsDBNull(4) ? null : reader.GetString(4),
                    Address: reader.IsDBNull(5) ? null : reader.GetString(5),
                    Province: reader.IsDBNull(6) ? null : reader.GetString(6),
                    City: reader.IsDBNull(7) ? null : reader.GetString(7),
                    District: reader.IsDBNull(8) ? null : reader.GetString(8),
                    BusinessArea: reader.IsDBNull(9) ? null : reader.GetString(9)));
            }
            return list;
        }
        finally { _gate.Release(); }
    }
}