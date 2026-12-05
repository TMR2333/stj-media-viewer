using Microsoft.Data.Sqlite;

namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 地理分组键数据的持久化，数据落在 catalog.db  [类][禁止继承]<br/>
/// 共五张表：<br/>
///   asset_geo           一张素材 → 一条地理分组键(L0~L5)<br/>
///   geo_regions         用户绘制的区域（多边形 + 名称 + 仅改某一级）<br/>
///   asset_geo_override  某张素材某一级的手动改名<br/>
///   geo_chunk_poi       一个 1km 区块 → 搜回来的地标(L5 候选)，边界地标会挂多个区块<br/>
///   geo_chunk           哪些 1km 区块已经搜过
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

    //生命周期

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
        Execute(DdlGeoRegions);
        Execute(DdlAssetGeoOverride);
        //旧版 geo_poi 一个地标只能挂一个区块，跨区块会互相覆盖；它是纯缓存，直接丢掉重建（已存在时这句是空操作）
        Execute("DROP TABLE IF EXISTS geo_poi;");
        Execute(DdlGeoChunkPoi);
        //旧库没有这三列，cpid 解析父楼要用；纯缓存列，补上即可，不用重建表
        AddColumnIfMissing("geo_chunk_poi", "type_name", "TEXT");
        AddColumnIfMissing("geo_chunk_poi", "cpid", "TEXT");
        AddColumnIfMissing("geo_chunk_poi", "parent", "TEXT");
        Execute(DdlGeoChunk);
    }

    /// <summary>表里缺某列就补上  [实例函数]<br/>
    /// 参数：表名 列名 列定义<br/>
    /// SQLite 的 ALTER ADD 不支持 IF NOT EXISTS，先查 table_info 再决定
    /// </summary>
    private void AddColumnIfMissing(string table, string column, string declaration)
    {
        using var probe = _conn!.CreateCommand();
        probe.CommandText = $"PRAGMA table_info({table});";
        using var reader = probe.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetString(1) == column) return;
        }
        reader.Close();
        Execute($"ALTER TABLE {table} ADD COLUMN {column} {declaration};");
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
    /// 写入一条素材的地理分组键(L0~L5)，已存在则覆盖  [实例函数][异步]<br/>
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
        var conn = _conn ?? throw new InvalidOperationException("未连接数据库，请先调用 InitializeAsync");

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
    /// 读回一条素材的地理分组键(L0~L5)  [实例函数][异步]<br/>
    /// 参数：素材编号 取消令牌<br/>
    /// 该素材从未解析过时返回 null
    /// </summary>
    public async Task<GeoPath?> TryGetAssetGeoAsync(string assetId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(assetId);
        var conn = _conn ?? throw new InvalidOperationException("未连接数据库，请先调用 InitializeAsync");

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

    /// <summary>
    /// 读出所有已回填的素材坐标与地理分组键  [实例函数][异步]<br/>
    /// 参数：取消令牌<br/>
    /// 没坐标的行跳过；空列表说明还没回填过
    /// </summary>
    public async Task<IReadOnlyList<(string AssetId, GeoPath Path, double Latitude, double Longitude)>>
        ListAllAssetGeoAsync(CancellationToken ct = default)
    {
        var conn = _conn ?? throw new InvalidOperationException("未连接数据库，请先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT asset_id, path_json, lat, lon FROM asset_geo WHERE lat IS NOT NULL AND lon IS NOT NULL;";

            var list = new List<(string, GeoPath, double, double)>();
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add((
                    reader.GetString(0),
                    GeoPath.Parse(reader.GetString(1)),
                    reader.GetDouble(2),
                    reader.GetDouble(3)));
            }
            return list;
        }
        finally { _gate.Release(); }
    }

    //周边搜索缓存

    /// <summary>geo_chunk_poi 建表语句：周边搜索回来的地标，按 1km 区块挂上<br/>
     /// 主键是(区块,地标)复合键——边界上的一栋楼会被相邻几个区块各搜到一次，必须各存一行<br/>
    /// </summary>
    private const string DdlGeoChunkPoi =
        """
        CREATE TABLE IF NOT EXISTS geo_chunk_poi (
            chunk_key     TEXT NOT NULL,
            poi_id        TEXT NOT NULL,
            name          TEXT NOT NULL,
            lat           REAL NOT NULL,
            lon           REAL NOT NULL,
            typecode      TEXT,
            type_name     TEXT,
            cpid          TEXT,
            parent        TEXT,
            address       TEXT,
            pname         TEXT,
            cityname      TEXT,
            adname        TEXT,
            business_area TEXT,
            fetched_at    INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (chunk_key, poi_id)
        );
        """;

    /// <summary>geo_chunk 建表语句：记录哪些 1km 区块已经查过，空结果也要记，否则会反复重查</summary>
    private const string DdlGeoChunk =
        """
        CREATE TABLE IF NOT EXISTS geo_chunk (
            chunk_key  TEXT PRIMARY KEY NOT NULL,
            poi_count  INTEGER NOT NULL DEFAULT 0,
            queried_at INTEGER NOT NULL DEFAULT 0
        );
        """;

    /// <summary>该区块是否已经查过  [实例函数][异步]<br/>
    /// 参数：区块键 取消令牌<br/>
    /// 查过但一条地标都没搜到的区块也算查过，不会重复请求
    /// </summary>
    public async Task<bool> IsChunkQueriedAsync(string chunkKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(chunkKey);
        var conn = _conn ?? throw new InvalidOperationException("未连接数据库，请先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM geo_chunk WHERE chunk_key = $key LIMIT 1;";
            cmd.Parameters.AddWithValue("$key", chunkKey);
            var found = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return found != null;
        }
        finally { _gate.Release(); }
    }

    /// <summary>标记某区块已查完  [实例函数][异步]<br/>
    /// 参数：区块键 搜到的地标条数 取消令牌
    /// </summary>
    public async Task MarkChunkQueriedAsync(string chunkKey, int poiCount, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(chunkKey);
        var conn = _conn ?? throw new InvalidOperationException("未连接数据库，请先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO geo_chunk(chunk_key, poi_count, queried_at) VALUES($key, $count, $at)
                ON CONFLICT(chunk_key) DO UPDATE SET poi_count = excluded.poi_count, queried_at = excluded.queried_at;
                """;
            cmd.Parameters.AddWithValue("$key", chunkKey);
            cmd.Parameters.AddWithValue("$count", poiCount);
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>批量写入某区块的地标，同一 poi_id 覆盖  [实例函数][异步]<br/>
    /// 参数：区块键 地标集 取消令牌
    /// </summary>
    public async Task UpsertPoisAsync(string chunkKey, IReadOnlyList<POI> pois, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(chunkKey);
        var conn = _conn ?? throw new InvalidOperationException("未连接数据库，请先调用 InitializeAsync");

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
                    INSERT INTO geo_chunk_poi(chunk_key, poi_id, name, lat, lon, typecode, type_name, cpid, parent, address, pname, cityname, adname, business_area, fetched_at)
                    VALUES($chunk, $id, $name, $lat, $lon, $type, $typeName, $cpid, $parent, $addr, $pname, $city, $adname, $biz, $at)
                    ON CONFLICT(chunk_key, poi_id) DO UPDATE SET
                        name          = excluded.name,
                        lat           = excluded.lat,
                        lon           = excluded.lon,
                        typecode      = excluded.typecode,
                        type_name     = excluded.type_name,
                        cpid          = excluded.cpid,
                        parent        = excluded.parent,
                        address       = excluded.address,
                        pname         = excluded.pname,
                        cityname      = excluded.cityname,
                        adname        = excluded.adname,
                        business_area = excluded.business_area,
                        fetched_at    = excluded.fetched_at
                    ;
                    """;
                cmd.Parameters.AddWithValue("$id", poi.Id);
                cmd.Parameters.AddWithValue("$name", poi.Name);
                cmd.Parameters.AddWithValue("$lat", poi.Latitude);
                cmd.Parameters.AddWithValue("$lon", poi.Longitude);
                cmd.Parameters.AddWithValue("$type", (object?)poi.TypeCode ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$typeName", (object?)poi.TypeName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$cpid", (object?)poi.Cpid ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$parent", (object?)poi.Parent ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$addr", (object?)poi.Address ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$pname", (object?)poi.Province ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$city", (object?)poi.City ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$adname", (object?)poi.District ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$biz", (object?)poi.BusinessArea ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$chunk", chunkKey);
                cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            tx.Commit();
        }
        finally { _gate.Release(); }
    }

    /// <summary>读回某区块缓存的地标  [实例函数][异步]<br/>
    /// 参数：区块键 取消令牌<br/>
    /// 该区块没查过时返回空列表，调用方靠 IsChunkQueriedAsync 区分"没查过"和"查过但没有"
    /// </summary>
    public async Task<IReadOnlyList<POI>> ListPoisAsync(string chunkKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(chunkKey);
        var conn = _conn ?? throw new InvalidOperationException("未连接数据库，请先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT poi_id, name, lat, lon, typecode, type_name, cpid, parent, address, pname, cityname, adname, business_area
                FROM geo_chunk_poi WHERE chunk_key = $key ORDER BY rowid;
                """;
            cmd.Parameters.AddWithValue("$key", chunkKey);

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
                    TypeName: reader.IsDBNull(5) ? null : reader.GetString(5),
                    Cpid: reader.IsDBNull(6) ? null : reader.GetString(6),
                    Parent: reader.IsDBNull(7) ? null : reader.GetString(7),
                    Address: reader.IsDBNull(8) ? null : reader.GetString(8),
                    Province: reader.IsDBNull(9) ? null : reader.GetString(9),
                    City: reader.IsDBNull(10) ? null : reader.GetString(10),
                    District: reader.IsDBNull(11) ? null : reader.GetString(11),
                    BusinessArea: reader.IsDBNull(12) ? null : reader.GetString(12)));
            }
            return list;
        }
        finally { _gate.Release(); }
    }

    /// <summary>删除所有缓存的地理位置信息
    /// 
    /// </summary>
    public async Task<int> DeleteAllGeoList(CancellationToken ct = default)
    {
        var conn = _conn ?? throw new InvalidOperationException("未连接数据库，请先调用 InitializeAsync");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var tx = conn.BeginTransaction();
            var removed = 0;

            using(var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM geo_chunk;";
                removed = removed + await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using(var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM geo_chunk_poi;";
                removed = removed + await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            tx.Commit();
            return removed;
        }
        finally {_gate.Release(); }
    }
}