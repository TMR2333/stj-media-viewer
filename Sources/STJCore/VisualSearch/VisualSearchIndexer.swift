import CoreGraphics
import Foundation

public struct VisualSearchIndexProgress: Equatable, Sendable {
    public let processed: Int
    public let total: Int
    public let failed: Int

    public var fraction: Double {
        guard total > 0 else { return 0 }
        return min(max(Double(processed) / Double(total), 0), 1)
    }

    public init(processed: Int, total: Int, failed: Int) {
        self.processed = processed
        self.total = total
        self.failed = failed
    }
}

public struct VisualSearchIndexSummary: Equatable, Sendable {
    public let total: Int
    public let processed: Int
    public let failed: Int
    public let stored: Int
    public let elapsed: TimeInterval

    public init(total: Int, processed: Int, failed: Int, stored: Int, elapsed: TimeInterval) {
        self.total = total
        self.processed = processed
        self.failed = failed
        self.stored = stored
        self.elapsed = elapsed
    }
}

/// 后台索引队列：只补齐缺失的素材，并发 2 提取特征，单写入者批量落库。
public actor VisualSearchIndexer {
    public static let defaultConcurrency = 2
    public static let defaultEmbeddingSize = 512
    private static let batchSize = 16

    private let store: VisualSearchEmbeddingStore
    private let model: String
    private let concurrency: Int
    private let embeddingPixelSize: Int
    private var isRunning = false

    public init(databaseURL: URL,
                model: String = VisualSearchEmbeddingStore.visionModel,
                concurrency: Int = VisualSearchIndexer.defaultConcurrency,
                embeddingPixelSize: Int = VisualSearchIndexer.defaultEmbeddingSize) {
        self.store = VisualSearchEmbeddingStore(databaseURL: databaseURL)
        self.model = model
        self.concurrency = max(1, concurrency)
        self.embeddingPixelSize = max(128, embeddingPixelSize)
    }

    public func prepare() throws {
        try store.ensureSchema()
    }

    public func indexedIDs() throws -> Set<String> {
        try store.indexedIDs(model: model)
    }

    /// 只清空指定素材的向量（重建索引时使用，避免误删同一工作区里其它素材库的索引）。
    public func reset(assetIDs: Set<String>) throws {
        try store.remove(assetIDs: Array(assetIDs))
    }

    /// 为缺失的素材建立索引。图片与视频都会走缩略图/首帧；音频跳过。
    public func indexMissing(assets: [Asset],
                             onProgress: (@Sendable (VisualSearchIndexProgress) async -> Void)? = nil) async throws -> VisualSearchIndexSummary {
        guard !isRunning else { throw VisualSearchError.indexingInProgress }
        isRunning = true
        defer { isRunning = false }

        let startedAt = Date()
        try store.ensureSchema()
        let indexed = try store.indexedIDs(model: model)
        let pending = assets.filter { !$0.isAudio && !indexed.contains($0.id) }
        let total = pending.count
        guard total > 0 else {
            return VisualSearchIndexSummary(total: 0, processed: 0, failed: 0, stored: 0,
                                            elapsed: Date().timeIntervalSince(startedAt))
        }

        let counter = Counter(total: total)
        await onProgress?(VisualSearchIndexProgress(processed: 0, total: total, failed: 0))

        try await withThrowingTaskGroup(of: Void.self) { group in
            let workerCount = min(concurrency, total)
            for worker in 0..<workerCount {
                group.addTask { [store, model, embeddingPixelSize, pending, counter] in
                    var batch: [(assetID: String, vector: [Float])] = []
                    batch.reserveCapacity(Self.batchSize)
                    var index = worker
                    while index < pending.count {
                        try Task.checkCancellation()
                        let asset = pending[index]
                        var succeeded = false
                        if let vector = await VisionFeaturePrint.vector(for: asset,
                                                                       targetSize: CGFloat(embeddingPixelSize)) {
                            batch.append((asset.id, vector))
                            succeeded = true
                        }
                        if batch.count >= Self.batchSize {
                            try? store.upsert(batch, model: model)
                            batch.removeAll(keepingCapacity: true)
                        }
                        let snapshot = await counter.record(failed: !succeeded)
                        if let onProgress {
                            await onProgress(snapshot)
                        }
                        index += workerCount
                    }
                    if !batch.isEmpty {
                        try? store.upsert(batch, model: model)
                    }
                }
            }
            try await group.waitForAll()
        }

        let snapshot = await counter.snapshot()
        return VisualSearchIndexSummary(total: total,
                                        processed: snapshot.processed,
                                        failed: snapshot.failed,
                                        stored: snapshot.processed - snapshot.failed,
                                        elapsed: Date().timeIntervalSince(startedAt))
    }

    /// 清理已经不在素材库里的旧向量。
    @discardableResult
    public func prune(keeping assetIDs: Set<String>) throws -> Int {
        try store.prune(keeping: assetIDs, model: model)
    }

    public func count() throws -> Int {
        try store.count(model: model)
    }
}

/// 进度计数：并发 worker 之间共享，锁保护。
private actor Counter {
    let total: Int
    private var processed = 0
    private var failed = 0

    init(total: Int) {
        self.total = total
    }

    func record(failed didFail: Bool) -> VisualSearchIndexProgress {
        processed += 1
        if didFail { failed += 1 }
        return VisualSearchIndexProgress(processed: processed, total: total, failed: failed)
    }

    func snapshot() -> VisualSearchIndexProgress {
        VisualSearchIndexProgress(processed: processed, total: total, failed: failed)
    }
}