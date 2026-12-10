import AppKit
import STJCore
import SwiftUI

/// 画面搜索的视图模型：索引状态、查询、阈值与结果都收敛在这里。
/// 索引落库在 `catalog.db` 的 `clip_embeddings` 表（与 Windows 版同表），
/// 只存归一化后的特征向量，不复制任何图片。
@MainActor
final class VisualSearchModel: ObservableObject {
    struct IndexStatus: Equatable {
        var total = 0
        var indexed = 0
        var isIndexing = false
        var done = 0
        var indexingTotal = 0
        var failed = 0

        var fraction: Double {
            guard indexingTotal > 0 else { return 0 }
            return min(max(Double(done) / Double(indexingTotal), 0), 1)
        }
    }

    @Published private(set) var status = IndexStatus()
    @Published private(set) var hits: [VisualSearchHit] = []
    @Published private(set) var scannedCount = 0
    @Published private(set) var queriedAsset: Asset?
    @Published private(set) var queryPreview: CGImage?
    @Published private(set) var queryLabel: String?
    @Published private(set) var isSearching = false
    @Published private(set) var isSynchronizing = false
    /// 索引阶段遗留的提示（部分/全部素材无法提取特征），不会被搜索动作清掉。
    @Published private(set) var indexWarning: String?
    @Published private(set) var message: String?
    @Published private(set) var lastIndexSummary: VisualSearchIndexSummary?
    @Published var minScore: Float = VisualSearchRanking.defaultMinScore {
        didSet {
            guard abs(oldValue - minScore) > 0.0001 else { return }
            scheduleRerank()
        }
    }

    private var catalog: Catalog?
    private var libraryIDs: Set<String> = []
    private var databaseURL: URL?
    private var store: VisualSearchEmbeddingStore?
    private var indexer: VisualSearchIndexer?

    private var scopeKey = ""
    private var scopeAssets: [Asset] = []
    private var assetsByID: [String: Asset] = [:]
    private var queryVector: [Float]?

    private var syncTask: Task<Void, Never>?
    private var indexTask: Task<Void, Never>?
    private var searchTask: Task<Void, Never>?
    private var rerankTask: Task<Void, Never>?

    var isTextSearchAvailable: Bool { VisualSearchAvailability.isTextSearchAvailable }
    var textSearchBlockedReason: String { VisualSearchAvailability.textSearchBlockedReason }
    var textSearchModelName: String { VisualSearchAvailability.textSearchModelName }
    var translatorWordCount: Int { VisualSearchQueryTranslator.wordCount }

    /// 索引是否已就绪（至少有一条向量）。
    var isReady: Bool { status.indexed > 0 }

    /// 还没有索引但有可索引素材。
    var needsFirstIndex: Bool {
        status.total > 0 && status.indexed == 0 && !status.isIndexing
    }

    func asset(for assetID: String) -> Asset? {
        assetsByID[assetID]
    }

    func scoreText(_ score: Float) -> String {
        String(format: "%.2f", score)
    }

    /// 与素材库同步：换库/换目录时重建索引器并检查缺量。
    /// 同一素材库的普通刷新（筛选、排序）不会重复扫描。
    func synchronize(catalog: Catalog, libraryIDs: Set<String>) {
        let key = catalog.databaseURL.path + "|" + libraryIDs.sorted().joined(separator: ",")
        AppLog.breadcrumb("画面搜索同步：\(catalog.databaseURL.path) 库\(libraryIDs.count)个")
        guard key != scopeKey else { return }
        if !scopeKey.isEmpty {
            reset()
        }
        scopeKey = key
        self.catalog = catalog
        self.libraryIDs = libraryIDs
        databaseURL = catalog.databaseURL
        store = VisualSearchEmbeddingStore(databaseURL: catalog.databaseURL)
        indexer = VisualSearchIndexer(databaseURL: catalog.databaseURL)
        reloadScope(allowAutoIndex: true)
    }

    /// 重新扫描素材库范围（导入/刷新后手动调用），并补建缺失索引。
    func rescan(allowAutoIndex: Bool = true) {
        guard catalog != nil else { return }
        reloadScope(allowAutoIndex: allowAutoIndex)
    }

    func startIndexing(rebuild: Bool = false) {
        guard indexTask == nil, let indexer else { return }
        guard !scopeAssets.isEmpty else {
            message = "当前素材库没有可索引的图片或视频"
            return
        }
        let assets = scopeAssets
        let rebuild = rebuild
        status.isIndexing = true
        status.done = 0
        status.failed = 0
        status.indexingTotal = assets.count
        message = nil
        indexWarning = nil
        lastIndexSummary = nil
        AppLog.breadcrumb("画面索引开始：\(assets.count) 张\(rebuild ? "（重建）" : "")")
        let scopeIDs = Set(assets.map(\.id))
        indexTask = Task { [weak self] in
            do {
                if rebuild {
                    try await indexer.reset(assetIDs: scopeIDs)
                }
                let summary = try await indexer.indexMissing(assets: assets) { progress in
                    await MainActor.run { [weak self] in
                        guard let self else { return }
                        self.status.done = progress.processed
                        self.status.indexingTotal = progress.total
                        self.status.failed = progress.failed
                    }
                }
                await self?.finishIndexing(summary: summary, error: nil, cancelled: false)
            } catch is CancellationError {
                await self?.finishIndexing(summary: nil, error: nil, cancelled: true)
            } catch {
                await self?.finishIndexing(summary: nil, error: error, cancelled: false)
            }
        }
    }

    func cancelIndexing() {
        indexTask?.cancel()
    }

    /// 用素材库里的素材搜索。
    func search(asset: Asset) {
        guard let store else {
            message = "画面索引还没有准备好"
            return
        }
        rerankTask?.cancel()
        queriedAsset = asset
        queryLabel = asset.fileName
        queryPreview = nil
        isSearching = true
        message = nil
        searchTask?.cancel()
        let capturedStore = store
        searchTask = Task { [weak self] in
            let preview = await ThumbnailStore.shared.image(for: asset, targetSize: 512)?.image
            guard let preview, let vector = try? VisionFeaturePrint.vector(for: preview) else {
                await self?.failSearch("无法读取这张图片的特征，换一张试试")
                return
            }
            await self?.runSearch(query: vector, store: capturedStore)
            await MainActor.run { self?.queryPreview = preview }
        }
    }

    /// 用外部图片搜索（拖拽/选择文件）。
    func search(imageURL: URL) {
        guard let store else {
            message = "画面索引还没有准备好"
            return
        }
        rerankTask?.cancel()
        queriedAsset = nil
        queryLabel = imageURL.lastPathComponent
        queryPreview = nil
        isSearching = true
        message = nil
        searchTask?.cancel()
        let capturedStore = store
        let targetURL = imageURL
        searchTask = Task { [weak self] in
            let preview = await Task.detached(priority: .userInitiated) {
                ImageCodecs.decode(at: targetURL, maxPixelSize: 1024)
            }.value
            guard let preview, let vector = try? VisionFeaturePrint.vector(for: preview) else {
                await self?.failSearch("无法解码这张图片：\(targetURL.lastPathComponent)")
                return
            }
            await self?.runSearch(query: vector, store: capturedStore)
            await MainActor.run { self?.queryPreview = preview }
        }
    }

    func clearResults() {
        searchTask?.cancel()
        rerankTask?.cancel()
        hits = []
        scannedCount = 0
        queriedAsset = nil
        queryPreview = nil
        queryLabel = nil
        queryVector = nil
        message = nil
        isSearching = false
    }

    // MARK: - 内部

    private func reloadScope(allowAutoIndex: Bool) {
        guard let catalog, let store else { return }
        syncTask?.cancel()
        isSynchronizing = true
        let libraryIDs = self.libraryIDs
        syncTask = Task { [weak self] in
            do {
                let scope = try await Task.detached(priority: .userInitiated) { () -> ([Asset], Set<String>) in
                    var filter = AssetFilter()
                    filter.libraryIDs = libraryIDs
                    filter.kinds = [1, 2]
                    let assets = try catalog.loadAssets(filter: filter,
                                                        sort: SortDescriptor(key: .captured, ascending: false),
                                                        limit: 50_000)
                    try store.ensureSchema()
                    let indexed = try store.indexedIDs()
                    return (assets, indexed)
                }.value
                guard let self, !Task.isCancelled else { return }
                self.isSynchronizing = false
                AppLog.breadcrumb("画面搜索范围：\(scope.0.count) 张素材，已索引 \(scope.1.count) 条")
                let visibleIDs = Set(scope.0.map(\.id))
                self.scopeAssets = scope.0
                self.assetsByID = Dictionary(scope.0.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
                self.status.total = scope.0.count
                self.status.indexed = visibleIDs.intersection(scope.1).count
                self.status.isIndexing = self.indexTask != nil
                if allowAutoIndex, self.status.indexed < self.status.total, self.indexTask == nil {
                    self.startIndexing()
                }
            } catch {
                await MainActor.run { [weak self] in
                    self?.isSynchronizing = false
                    self?.message = "读取画面索引失败：\(error.localizedDescription)"
                }
            }
        }
    }

    private func finishIndexing(summary: VisualSearchIndexSummary?,
                                error: Error?,
                                cancelled: Bool) async {
        indexTask = nil
        status.isIndexing = false
        status.done = 0
        status.indexingTotal = 0
        lastIndexSummary = summary
        if let error {
            message = "画面索引失败：\(error.localizedDescription)"
            indexWarning = "画面索引失败：\(error.localizedDescription)"
            AppLog.error("画面索引失败：\(error.localizedDescription)")
        } else if cancelled {
            message = "已取消画面索引"
            AppLog.breadcrumb("画面索引取消")
        } else if let summary {
            status.failed = summary.failed
            AppLog.breadcrumb("画面索引完成：\(summary.stored) 条，失败 \(summary.failed)，耗时 \(String(format: "%.1f", summary.elapsed))s")
            if summary.stored == 0, summary.failed > 0 {
                message = "索引失败：无法提取图片特征（共 \(summary.failed) 张）"
                indexWarning = message
            } else if summary.failed > 0 {
                message = "\(summary.failed) 张素材无法提取特征，已跳过；可用「重建索引」重试"
                indexWarning = message
            }
        }
        // 完成后以数据库为准刷新计数。
        guard let store else { return }
        let ids = Set(scopeAssets.map(\.id))
        let indexed = await Task.detached { (try? store.indexedIDs()) ?? [] }.value
        let visibleIDs = ids
        status.indexed = visibleIDs.intersection(indexed).count
        // 清掉素材表里已经不存在的旧行（限定本机数据库，不会误删其它素材库的索引）。
        await Task.detached { try? store.pruneStale() }.value
    }

    private func failSearch(_ reason: String) {
        isSearching = false
        message = reason
    }

    private func runSearch(query: [Float], store: VisualSearchEmbeddingStore) async {
        queryVector = query
        let minScore = self.minScore
        let allowedIDs = Set(scopeAssets.map(\.id))
        do {
            let result = try await Task.detached(priority: .userInitiated) {
                try VisualSearchQuery.search(query: query, store: store, minScore: minScore,
                                             restrictTo: allowedIDs)
            }.value
            guard !Task.isCancelled else { return }
            hits = result.hits
            scannedCount = result.scanned
            isSearching = false
            if result.hits.isEmpty {
                if status.indexed == 0 {
                    message = "索引为空，请先建立画面索引"
                } else {
                    message = "没有相似度 ≥ \(scoreText(minScore)) 的素材，试试降低阈值，或继续建立索引"
                }
            } else {
                message = nil
            }
        } catch {
            isSearching = false
            message = "搜索失败：\(error.localizedDescription)"
        }
    }

    private func scheduleRerank() {
        guard queryVector != nil, store != nil else { return }
        rerankTask?.cancel()
        rerankTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 180_000_000)
            guard !Task.isCancelled, let self, let vector = self.queryVector,
                  let store = self.store else { return }
            await self.runSearch(query: vector, store: store)
        }
    }

    private func reset() {
        syncTask?.cancel()
        indexTask?.cancel()
        searchTask?.cancel()
        rerankTask?.cancel()
        syncTask = nil
        indexTask = nil
        searchTask = nil
        rerankTask = nil
        catalog = nil
        libraryIDs = []
        databaseURL = nil
        store = nil
        indexer = nil
        scopeAssets = []
        assetsByID = [:]
        queryVector = nil
        status = IndexStatus()
        hits = []
        scannedCount = 0
        queriedAsset = nil
        queryPreview = nil
        queryLabel = nil
        isSearching = false
        isSynchronizing = false
        message = nil
        lastIndexSummary = nil
    }
}