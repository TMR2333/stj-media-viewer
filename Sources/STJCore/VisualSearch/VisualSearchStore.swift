import Foundation

/// 画面特征索引的持久化层。
///
/// 表结构与 Windows 版 `ClipEmbeddingStore` 保持兼容：
/// `clip_embeddings(asset_id TEXT PRIMARY KEY, dim INTEGER, vector BLOB, updated_at TEXT)`。
/// macOS 版额外增加 `model` 列区分特征来源，老库缺列时自动补齐，Windows 版仍可读取。
public final class VisualSearchEmbeddingStore: @unchecked Sendable {
    /// 系统 Vision 图像特征的模型标识；Windows CLIP 行使用空串，二者互不干扰。
    public static let visionModel = "vision-featureprint-v2"

    private let databaseURL: URL
    private let lock = NSLock()
    private var database: Database?

    public init(databaseURL: URL) {
        self.databaseURL = databaseURL.standardizedFileURL
    }

    // MARK: - 建表 / 迁移

    private func ensureDatabaseLocked() throws -> Database {
        if let database { return database }
        let db = try Database(path: databaseURL.path, readOnly: false)
        try db.execute("""
        CREATE TABLE IF NOT EXISTS clip_embeddings (
            asset_id TEXT PRIMARY KEY,
            model TEXT NOT NULL DEFAULT '',
            dim INTEGER NOT NULL,
            vector BLOB NOT NULL,
            updated_at TEXT NOT NULL
        );
        """)
        let columns = try db.tableColumns("clip_embeddings")
        // Windows 版的表没有 model 列；老库升级时补列，历史行按空模型保留。
        if !columns.contains("model") {
            try db.execute("ALTER TABLE clip_embeddings ADD COLUMN model TEXT NOT NULL DEFAULT '';")
        }
        if !columns.contains("dim") {
            try db.execute("ALTER TABLE clip_embeddings ADD COLUMN dim INTEGER NOT NULL DEFAULT 0;")
        }
        if !columns.contains("updated_at") {
            try db.execute("ALTER TABLE clip_embeddings ADD COLUMN updated_at TEXT NOT NULL DEFAULT '';")
        }
        try db.execute("CREATE INDEX IF NOT EXISTS idx_clip_embeddings_model ON clip_embeddings(model);")
        database = db
        return db
    }

    /// 幂等建表；打开素材库后调用一次即可。
    public func ensureSchema() throws {
        lock.lock()
        defer { lock.unlock() }
        _ = try ensureDatabaseLocked()
    }

    // MARK: - 读写

    /// 已索引的素材 ID（只匹配当前模型与维度）。
    public func indexedIDs(model: String = VisualSearchEmbeddingStore.visionModel,
                           dimension: Int? = nil) throws -> Set<String> {
        lock.lock()
        defer { lock.unlock() }
        let db = try ensureDatabaseLocked()
        var sql = "SELECT asset_id FROM clip_embeddings WHERE model = ?"
        var binds: [Any?] = [model]
        if let dimension {
            sql += " AND dim = ?"
            binds.append(dimension)
        }
        let rows: [String] = try db.query(sql + ";", binds: binds) { statement in
            statement.string(0) ?? ""
        }
        return Set(rows.filter { !$0.isEmpty })
    }

    public func count(model: String = VisualSearchEmbeddingStore.visionModel,
                      dimension: Int? = nil) throws -> Int {
        lock.lock()
        defer { lock.unlock() }
        let db = try ensureDatabaseLocked()
        var sql = "SELECT count(*) FROM clip_embeddings WHERE model = ?"
        var binds: [Any?] = [model]
        if let dimension {
            sql += " AND dim = ?"
            binds.append(dimension)
        }
        return try db.scalarInt(sql + ";", binds: binds)
    }

    /// 批量写入（同一事务）。空向量或维度不一致的条目直接跳过。
    @discardableResult
    public func upsert(_ entries: [(assetID: String, vector: [Float])],
                       model: String = VisualSearchEmbeddingStore.visionModel) throws -> Int {
        let valid = entries.filter { !$0.assetID.isEmpty && !$0.vector.isEmpty }
        guard !valid.isEmpty else { return 0 }
        let dimension = valid[0].vector.count
        let filtered = valid.filter { $0.vector.count == dimension }
        lock.lock()
        defer { lock.unlock() }
        let db = try ensureDatabaseLocked()
        let timestamp = ISO8601DateFormatter().string(from: Date())
        try db.transaction {
            let statement = try db.prepare("""
            INSERT OR REPLACE INTO clip_embeddings (asset_id, model, dim, vector, updated_at)
            VALUES (?, ?, ?, ?, ?);
            """)
            for entry in filtered {
                try statement.bindAll([entry.assetID, model, dimension,
                                       VectorMath.encode(entry.vector), timestamp])
                _ = try statement.step()
                statement.reset()
            }
        }
        return filtered.count
    }

    public func remove(assetIDs: [String]) throws {
        let ids = Array(Set(assetIDs.filter { !$0.isEmpty }))
        guard !ids.isEmpty else { return }
        lock.lock()
        defer { lock.unlock() }
        let db = try ensureDatabaseLocked()
        try db.transaction {
            for chunk in stride(from: 0, to: ids.count, by: 400).map({ Array(ids[$0..<min($0 + 400, ids.count)]) }) {
                let placeholders = Array(repeating: "?", count: chunk.count).joined(separator: ", ")
                let statement = try db.prepare("DELETE FROM clip_embeddings WHERE asset_id IN (\(placeholders));")
                try statement.bindAll(chunk)
                while try statement.step() {}
            }
        }
    }

    public func clear(model: String = VisualSearchEmbeddingStore.visionModel) throws {
        lock.lock()
        defer { lock.unlock() }
        let db = try ensureDatabaseLocked()
        try db.execute("DELETE FROM clip_embeddings WHERE model = ?;", binds: [model])
    }

    /// 删除索引里已经不在素材库中的行，返回清理数量。
    @discardableResult
    public func prune(keeping assetIDs: Set<String>,
                      model: String = VisualSearchEmbeddingStore.visionModel) throws -> Int {
        let existing = try indexedIDs(model: model)
        let stale = Array(existing.subtracting(assetIDs))
        guard !stale.isEmpty else { return 0 }
        try remove(assetIDs: stale)
        return stale.count
    }

    /// 清掉素材表里已经不存在的向量行（素材被删除/移出库后）。
    ///
    /// 只删除 `assets` 表里不存在的 asset_id，因此不会误删其它素材库的索引；
    /// 旧版按当前可见范围对比的裁剪方式会清掉其它目录的向量，切勿再用。
    public func pruneStale(model: String = VisualSearchEmbeddingStore.visionModel) throws {
        lock.lock()
        defer { lock.unlock() }
        let db = try ensureDatabaseLocked()
        guard try db.tableExists("assets") else { return }
        try db.execute(
            "DELETE FROM clip_embeddings WHERE model = ? AND asset_id NOT IN (SELECT id FROM assets);",
            binds: [model]
        )
    }

    /// 读取当前模型的全部向量（分批读取，单批 4096 行）。
    public func loadVectors(model: String = VisualSearchEmbeddingStore.visionModel,
                            expectedDimension: Int? = nil) throws -> [(assetID: String, vector: [Float])] {
        lock.lock()
        defer { lock.unlock() }
        let db = try ensureDatabaseLocked()
        var results: [(assetID: String, vector: [Float])] = []
        var offset = 0
        let batch = 4096
        while true {
            let rows: [(String, Int, Data?)] = try db.query("""
            SELECT asset_id, dim, vector FROM clip_embeddings
            WHERE model = ? ORDER BY asset_id LIMIT ? OFFSET ?;
            """, binds: [model, batch, offset]) { statement in
                (statement.string(0) ?? "", statement.int(1) ?? 0, statement.data(2))
            }
            for row in rows {
                guard !row.0.isEmpty, let blob = row.2, row.1 > 0 else { continue }
                if let expectedDimension, row.1 != expectedDimension { continue }
                if let vector = VectorMath.decode(blob, dimension: row.1) {
                    results.append((row.0, vector))
                }
            }
            if rows.count < batch { break }
            offset += batch
        }
        return results
    }
}