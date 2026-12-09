using Microsoft.Data.Sqlite;

namespace StjMediaViewer.App.Services.Clip;

/// <summary>
/// CLIP 向量的持久化：直接复用素材索引库 catalog.db，一张小表存 asset_id → 512 维 float32。
/// 只存归一化后的向量，搜索时点积即余弦相似度。
/// </summary>
public sealed class ClipEmbeddingStore
{
    private readonly string _connectionString;

    public ClipEmbeddingStore(string dbPath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public void EnsureSchema()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS clip_embeddings (
                asset_id    TEXT PRIMARY KEY,
                dim         INTEGER NOT NULL,
                vector      BLOB NOT NULL,
                updated_at  TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public HashSet<string> LoadIndexedIds()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT asset_id FROM clip_embeddings";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetString(0));
        return ids;
    }

    public void UpsertMany(IReadOnlyList<(string AssetId, float[] Vector)> items)
    {
        if (items.Count == 0) return;
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO clip_embeddings(asset_id, dim, vector, updated_at)
            VALUES ($id, $dim, $vec, $at)
            ON CONFLICT(asset_id) DO UPDATE SET dim=$dim, vector=$vec, updated_at=$at;
            """;
        var idParam = cmd.Parameters.Add("$id", SqliteType.Text);
        var dimParam = cmd.Parameters.Add("$dim", SqliteType.Integer);
        var vecParam = cmd.Parameters.Add("$vec", SqliteType.Blob);
        var atParam = cmd.Parameters.Add("$at", SqliteType.Text);

        foreach (var (assetId, vector) in items)
        {
            idParam.Value = assetId;
            dimParam.Value = vector.Length;
            vecParam.Value = ToBytes(vector);
            atParam.Value = DateTimeOffset.UtcNow.ToString("O");
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void Remove(string assetId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM clip_embeddings WHERE asset_id=$id";
        cmd.Parameters.AddWithValue("$id", assetId);
        cmd.ExecuteNonQuery();
    }

    public void Clear()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM clip_embeddings";
        cmd.ExecuteNonQuery();
    }

    public int Count()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM clip_embeddings";
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
    }

    /// <summary>按批枚举全部向量（避免一次性把几万个 512 维向量读进内存的各种峰值）。</summary>
    public IEnumerable<List<(string AssetId, float[] Vector)>> EnumerateBatches(int batchSize = 2048)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT asset_id, vector FROM clip_embeddings";
        using var reader = cmd.ExecuteReader();
        var batch = new List<(string, float[])>(batchSize);
        while (reader.Read())
        {
            var id = reader.GetString(0);
            if (reader.IsDBNull(1)) continue;
            var bytes = (byte[])reader.GetValue(1);
            batch.Add((id, FromBytes(bytes)));
            if (batch.Count >= batchSize)
            {
                yield return batch;
                batch = new List<(string, float[])>(batchSize);
            }
        }
        if (batch.Count > 0) yield return batch;
    }

    private static byte[] ToBytes(float[] vector)
    {
        var bytes = new byte[vector.Length * 4];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] FromBytes(byte[] bytes)
    {
        var vector = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, vector, 0, bytes.Length);
        return vector;
    }
}
