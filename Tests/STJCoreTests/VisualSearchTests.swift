import AppKit
import CoreGraphics
import XCTest
@testable import STJCore

/// 画面搜索核心层测试：向量运算 / 相似度排序 / 索引持久化 / Vision 特征流水线 / 查询词表。
final class VisualSearchTests: XCTestCase {

    // MARK: - 向量运算

    func testNormalizeProducesUnitVector() {
        let normalized = VectorMath.normalized([3, 4])
        XCTAssertEqual(normalized[0], 0.6, accuracy: 1e-6)
        XCTAssertEqual(normalized[1], 0.8, accuracy: 1e-6)
        XCTAssertEqual(VectorMath.magnitude(normalized), 1, accuracy: 1e-6)
        // 零向量不应产生 NaN。
        let zero = VectorMath.normalized([0, 0, 0])
        XCTAssertEqual(zero, [0, 0, 0])
    }

    func testCosineSimilarityBasics() {
        XCTAssertEqual(VectorMath.cosine([1, 0], [1, 0]), 1, accuracy: 1e-6)
        XCTAssertEqual(VectorMath.cosine([1, 0], [0, 1]), 0, accuracy: 1e-6)
        XCTAssertEqual(VectorMath.cosine([1, 2], [1, 2, 3]), 0)
        XCTAssertEqual(VectorMath.cosine([0, 0], [1, 1]), 0)
        XCTAssertEqual(VectorMath.dot([1, 2, 3], [4, 5, 6]), 32, accuracy: 1e-6)
    }

    func testEmbeddingBlobRoundTrip() {
        let values: [Float] = [0, 1.5, -2.25, 3.125e-8, 1e9]
        let data = VectorMath.encode(values)
        XCTAssertEqual(data.count, values.count * 4)
        let decoded = VectorMath.decode(data, dimension: values.count)
        XCTAssertEqual(decoded, values)
        XCTAssertEqual(VectorMath.floats(from: data, count: values.count), values)
        XCTAssertNil(VectorMath.decode(data, dimension: values.count + 1))
        XCTAssertNil(VectorMath.decode(Data([1, 2]), dimension: 1))
    }

    // MARK: - 排序 / 阈值

    func testRankingOrdersFiltersAndExcludes() {
        let candidates: [(assetID: String, vector: [Float])] = [
            ("near", [1, 0, 0]),
            ("mid", [0.8, 0.6, 0]),
            ("far", [0, 1, 0]),
        ]
        let query: [Float] = [1, 0, 0]

        let all = VisualSearchRanking.topK(query: query, candidates: candidates, limit: 10, minScore: 0)
        XCTAssertEqual(all.map(\.assetID), ["near", "mid", "far"])
        XCTAssertEqual(all[0].score, 1, accuracy: 1e-6)

        let filtered = VisualSearchRanking.topK(query: query, candidates: candidates, limit: 10, minScore: 0.5)
        XCTAssertEqual(filtered.map(\.assetID), ["near", "mid"])

        let excluded = VisualSearchRanking.topK(query: query, candidates: candidates, limit: 10,
                                                minScore: 0, excluding: ["near"])
        XCTAssertEqual(excluded.map(\.assetID), ["mid", "far"])

        let limited = VisualSearchRanking.topK(query: query, candidates: candidates, limit: 1, minScore: 0)
        XCTAssertEqual(limited.map(\.assetID), ["near"])

        // 维度不一致的候选直接跳过。
        let mismatched = VisualSearchRanking.topK(query: query,
                                                  candidates: [("bad", [1, 0])],
                                                  limit: 10, minScore: 0)
        XCTAssertTrue(mismatched.isEmpty)
    }

    func testRankingTieBreaksByAssetID() {
        let candidates: [(assetID: String, vector: [Float])] = [
            ("b", [1, 0]),
            ("a", [1, 0]),
            ("c", [1, 0]),
        ]
        let hits = VisualSearchRanking.topK(query: [1, 0], candidates: candidates, limit: 10, minScore: 0)
        XCTAssertEqual(hits.map(\.assetID), ["a", "b", "c"])
    }

    // MARK: - 索引持久化

    func testStoreUpsertReadPruneAndModelIsolation() throws {
        let directory = try makeTemporaryDirectory()
        let store = VisualSearchEmbeddingStore(databaseURL: directory.appendingPathComponent("workspace.sqlite"))
        try store.ensureSchema()

        try store.upsert([
            ("a", VectorMath.normalized([1, 0, 0])),
            ("b", VectorMath.normalized([0, 1, 0])),
        ])
        try store.upsert([("c", VectorMath.normalized([0, 0, 1]))])

        XCTAssertEqual(try store.count(), 3)
        XCTAssertEqual(try store.indexedIDs(), ["a", "b", "c"])
        XCTAssertEqual(try store.count(model: "other-model"), 0)

        let vectors = try store.loadVectors(expectedDimension: 3)
        XCTAssertEqual(vectors.count, 3)
        XCTAssertEqual(vectors.first(where: { $0.assetID == "a" })?.vector, [1, 0, 0])

        // 不同维度不会混入查询。
        XCTAssertTrue(try store.loadVectors(expectedDimension: 4).isEmpty)

        // 覆盖写入而不是插入重复行。
        try store.upsert([("a", [0, 0, 1])])
        XCTAssertEqual(try store.count(), 3)

        try store.remove(assetIDs: ["b", "missing"])
        XCTAssertEqual(try store.indexedIDs(), ["a", "c"])

        let pruned = try store.prune(keeping: ["a"])
        XCTAssertEqual(pruned, 1)
        XCTAssertEqual(try store.indexedIDs(), ["a"])

        try store.clear()
        XCTAssertEqual(try store.count(), 0)
    }

    /// 查询范围限定在当前素材库：其它目录的向量不参与排序，也不计入扫描数。
    func testQueryRestrictsToCurrentLibrary() throws {
        let directory = try makeTemporaryDirectory()
        let databaseURL = directory.appendingPathComponent("catalog.db")
        let store = VisualSearchEmbeddingStore(databaseURL: databaseURL)
        try store.ensureSchema()
        try store.upsert([("lib1-a", [1, 0, 0]), ("lib2-x", [1, 0, 0])])

        let scoped = try VisualSearchQuery.search(query: [1, 0, 0], store: store, minScore: 0.5,
                                                  restrictTo: ["lib1-a"])
        XCTAssertEqual(scoped.hits.map(\.assetID), ["lib1-a"])
        XCTAssertEqual(scoped.scanned, 1, "只扫描当前素材库的向量")
    }

    /// 清理陈旧行时只删素材表里不存在的 asset_id，不能误删其它素材库的索引。
    func testPruneStaleOnlyRemovesRowsMissingFromAssetsTable() throws {
        let directory = try makeTemporaryDirectory()
        let databaseURL = directory.appendingPathComponent("catalog.db")
        let db = try Database(path: databaseURL.path, readOnly: false)
        try db.execute("CREATE TABLE assets (id TEXT PRIMARY KEY, library_id TEXT NOT NULL);")
        try db.execute("INSERT INTO assets (id, library_id) VALUES ('lib1-a', 'lib1'), ('lib2-b', 'lib2');")

        let store = VisualSearchEmbeddingStore(databaseURL: databaseURL)
        try store.ensureSchema()
        try store.upsert([("lib1-a", [1, 0, 0]), ("lib2-b", [0, 1, 0])])

        // lib2 被移出素材库（资产行删除），lib1 仍在。
        try db.execute("DELETE FROM assets WHERE id = 'lib2-b';")
        try store.pruneStale()

        XCTAssertEqual(try store.indexedIDs(), ["lib1-a"], "只应删掉素材表里不存在的行")
    }

    /// 重建索引只清空当前素材库的向量，不能波及工作区里其它目录。
    func testIndexerResetIsScopedToGivenAssets() async throws {
        let directory = try makeTemporaryDirectory()
        let databaseURL = directory.appendingPathComponent("catalog.db")
        let store = VisualSearchEmbeddingStore(databaseURL: databaseURL)
        try store.ensureSchema()
        try store.upsert([("a", [1, 0, 0]), ("b", [0, 1, 0])])

        let indexer = VisualSearchIndexer(databaseURL: databaseURL)
        try await indexer.reset(assetIDs: ["a"])

        XCTAssertEqual(try store.indexedIDs(), ["b"])
    }

    func testStoreMigratesWindowsTableWithoutModelColumn() throws {
        let directory = try makeTemporaryDirectory()
        let databaseURL = directory.appendingPathComponent("catalog.db")
        let legacy = try Database(path: databaseURL.path, readOnly: false)
        try legacy.execute("""
        CREATE TABLE clip_embeddings (
            asset_id TEXT PRIMARY KEY,
            dim INTEGER,
            vector BLOB,
            updated_at TEXT
        );
        """)
        let legacyVector = VectorMath.encode([1, 0, 0])
        let insert = try legacy.prepare("INSERT INTO clip_embeddings (asset_id, dim, vector, updated_at) VALUES (?, ?, ?, ?);")
        try insert.bindAll(["windows-row", 3, legacyVector, "2026-01-01T00:00:00Z"])
        while try insert.step() {}

        let store = VisualSearchEmbeddingStore(databaseURL: databaseURL)
        try store.ensureSchema()

        // Windows 写入的行保留为空模型，不会被误当成 Vision 特征。
        XCTAssertEqual(try store.count(), 0)
        XCTAssertEqual(try store.count(model: ""), 1)

        try store.upsert([("mac-row", [0, 1, 0])])
        XCTAssertEqual(try store.indexedIDs(), ["mac-row"])
        XCTAssertEqual(try store.count(model: ""), 1)
    }

    // MARK: - 查询

    func testQuerySearchAppliesThresholdAndExclusion() throws {
        let directory = try makeTemporaryDirectory()
        let store = VisualSearchEmbeddingStore(databaseURL: directory.appendingPathComponent("workspace.sqlite"))
        try store.ensureSchema()
        try store.upsert([
            ("red", VectorMath.normalized([1, 0, 0])),
            ("orange", VectorMath.normalized([0.9, 0.1, 0])),
            ("blue", VectorMath.normalized([0, 0, 1])),
        ])

        let query = VectorMath.normalized([1, 0.05, 0])
        let loose = try VisualSearchQuery.search(query: query, store: store, minScore: 0)
        XCTAssertEqual(loose.scanned, 3)
        XCTAssertEqual(loose.hits.first?.assetID, "red")
        XCTAssertEqual(loose.hits.map(\.assetID), ["red", "orange", "blue"])

        let strict = try VisualSearchQuery.search(query: query, store: store, minScore: 0.9)
        XCTAssertEqual(strict.hits.map(\.assetID), ["red", "orange"])

        let excluded = try VisualSearchQuery.search(query: query, store: store, minScore: 0,
                                                    excluding: ["red"])
        XCTAssertEqual(excluded.hits.first?.assetID, "orange")
    }

    // MARK: - Vision 流水线（真实调用系统特征提取）

    func testIndexerBuildsVectorsAndSkipsAudio() async throws {
        let directory = try makeTemporaryDirectory()
        let media = directory.appendingPathComponent("media", isDirectory: true)
        try FileManager.default.createDirectory(at: media, withIntermediateDirectories: true)

        let redURL = media.appendingPathComponent("red.png")
        let blueURL = media.appendingPathComponent("blue.png")
        try writeImage(color: .systemRed, to: redURL)
        try writeImage(color: .systemBlue, to: blueURL)

        let red = Asset(id: "red", path: redURL.path, fileName: "red.png", kind: 1, formatCode: "png")
        let blue = Asset(id: "blue", path: blueURL.path, fileName: "blue.png", kind: 1, formatCode: "png")
        let audio = Asset(id: "audio", path: media.appendingPathComponent("a.wav").path,
                          fileName: "a.wav", kind: 3, formatCode: "wav")

        let databaseURL = directory.appendingPathComponent("workspace.sqlite")
        let indexer = VisualSearchIndexer(databaseURL: databaseURL, concurrency: 2)
        try await indexer.prepare()

        let summary = try await indexer.indexMissing(assets: [red, blue, audio])
        XCTAssertEqual(summary.total, 2)
        XCTAssertEqual(summary.processed, 2)
        XCTAssertEqual(summary.failed, 0)
        XCTAssertEqual(summary.stored, 2)

        let store = VisualSearchEmbeddingStore(databaseURL: databaseURL)
        let vectors = try store.loadVectors(expectedDimension: VisionFeaturePrint.expectedDimension)
        XCTAssertEqual(Set(vectors.map(\.assetID)), ["red", "blue"])
        XCTAssertEqual(vectors.first?.vector.count, VisionFeaturePrint.expectedDimension)

        // 第二次只补缺失项。
        let second = try await indexer.indexMissing(assets: [red, blue, audio])
        XCTAssertEqual(second.total, 0)
    }

    // MARK: - 文字查询词表

    func testQueryTranslatorMapsChinesePhrases() {
        XCTAssertEqual(VisualSearchQueryTranslator.translate("红色天空"), "red sky")
        XCTAssertEqual(VisualSearchQueryTranslator.translate("海边日落"), "seaside sunset")
        XCTAssertEqual(VisualSearchQueryTranslator.translate("一只猫"), "cat")
        XCTAssertEqual(VisualSearchQueryTranslator.translate("雪山"), "snow mountain")
        XCTAssertEqual(VisualSearchQueryTranslator.translate("猫和狗"), "cat dog")
        XCTAssertEqual(VisualSearchQueryTranslator.translate("mountain 日落"), "mountain sunset")
        XCTAssertEqual(VisualSearchQueryTranslator.translate("   "), "")
        XCTAssertFalse(VisualSearchQueryTranslator.wordCount < 40)
        XCTAssertFalse(VisualSearchAvailability.isTextSearchAvailable)
    }

    // MARK: - 工具

    private func makeTemporaryDirectory() throws -> URL {
        let directory = URL(fileURLWithPath: NSTemporaryDirectory())
            .appendingPathComponent("stj-vs-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        addTeardownBlock { try? FileManager.default.removeItem(at: directory) }
        return directory
    }

    private func writeImage(color: NSColor, to url: URL) throws {
        let width = 96
        let height = 96
        let colorSpace = CGColorSpaceCreateDeviceRGB()
        guard let context = CGContext(data: nil, width: width, height: height,
                                      bitsPerComponent: 8, bytesPerRow: 0,
                                      space: colorSpace,
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
            XCTFail("无法创建绘图上下文")
            return
        }
        context.setFillColor(color.cgColor)
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        // 加一点几何变化，避免纯色图片特征过于接近。
        context.setFillColor(NSColor.white.cgColor)
        context.fill(CGRect(x: 12, y: 12, width: 28, height: 28))
        guard let image = context.makeImage(), let data = ImageCodecs.pngData(image) else {
            XCTFail("无法生成 PNG")
            return
        }
        try data.write(to: url)
    }
}