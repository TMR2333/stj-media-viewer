import AppKit
import Combine
import STJCore
import SwiftUI

enum SidebarSelection: Hashable {
    case section(SidebarSection)
    case collection(String)
    case mergeGroup(String)

    /// 转成可持久化的标签页快照值。
    var tabValue: TabSidebarSelection {
        switch self {
        case .section(let section): return .section(section)
        case .collection(let id): return .collection(id)
        case .mergeGroup(let id): return .mergeGroup(id)
        }
    }

    init(tabValue: TabSidebarSelection) {
        switch tabValue {
        case .section(let section): self = .section(section)
        case .collection(let id): self = .collection(id)
        case .mergeGroup(let id): self = .mergeGroup(id)
        }
    }
}

@MainActor
final class LibraryModel: ObservableObject {
    // MARK: 状态

    @Published private(set) var catalog: Catalog?
    @Published private(set) var dataDirectory: URL?
    @Published private(set) var assets: [Asset] = []
    @Published private(set) var totalCount = 0
    @Published private(set) var facets = Facets()
    /// 侧栏计数：同目录/搜索范围内各分类的数量（不受当前分类筛选影响）。
    @Published private(set) var sidebarFacets = Facets()
    @Published private(set) var collections: [AssetCollection] = []
    @Published private(set) var mergeGroups: [MergeGroup] = []
    @Published private(set) var libraries: [LibraryRoot] = []
    @Published var filter = AssetFilter() {
        didSet {
            guard filter != oldValue else { return }
            guard !isApplyingTabState else { return }
            saveActiveTabState()
            scheduleReload(reason: "筛选变化")
        }
    }
    @Published var sort = SortDescriptor() {
        didSet {
            guard sort != oldValue else { return }
            guard !isApplyingTabState else { return }
            saveActiveTabState()
            scheduleReload(reason: "排序变化")
        }
    }
    @Published var selection: Set<String> = []
    @Published var sidebarSelection: SidebarSelection = .section(.all) {
        didSet {
            guard sidebarSelection != oldValue else { return }
            guard !isApplyingTabState else { return }
            saveActiveTabState()
            applySidebarSelection()
        }
    }
    @Published var expandedGroup: MergeGroup? {
        didSet {
            guard expandedGroup != oldValue else { return }
            AppLog.breadcrumb(expandedGroup.map { "展开合并组：\($0.name)（\($0.count) 项）" } ?? "收起合并组")
            if !isApplyingTabState { scheduleReload(reason: "合并组") }
        }
    }
    @Published var isLoading = false
    @Published var cachedThumbnailCount = 0
    @Published var quickLookFallbackCount = 0
    @Published var columnVisibility: NavigationSplitViewVisibility = .all
    @Published var statusMessage: String?
    /// 检查更新的结果（有新版时非 nil）。
    @Published var availableUpdate: UpdateInfo?
    @Published var isCheckingUpdate = false
    @Published var updateCheckMessage: String?
    // MARK: - 打开的目录（单目录模式）

    /// 当前直接浏览的素材目录（素材目录保持只读，不写 catalog.db）。
    @Published var openedDirectory: URL?

    private var workspaceCatalog: Catalog?

    // MARK: - 标签页（浏览器式多筛选标签，单窗口内切换）

    /// 所有标签页。每个标签保存独立的搜索/侧栏/排序/筛选/密度快照；
    /// 通过 `activeTabID` 指向当前标签。通常只经标签页 API 修改。
    @Published var tabs: [LibraryTab] = []
    /// 当前激活标签的 id（没有标签时为 nil，但正常流程至少保留一个标签）。
    @Published var activeTabID: String?
    /// 正在把标签快照写回界面状态：此时 filter/sort/sidebar 的 didSet 不再反向保存，
    /// 避免切换标签时把 A 标签的状态写进刚激活的 B 标签。
    private var isApplyingTabState = false
    /// 标签页 JSON 持久化键。
    private static let tabsDefaultsKey = "libraryTabs.v1"

    var activeTab: LibraryTab? {
        guard let activeTabID else { return nil }
        return tabs.first { $0.id == activeTabID }
    }

    /// 应用支持目录里的工作区数据库（素材目录不生成任何文件）。
    private func ensureWorkspaceCatalog() throws -> Catalog {
        if let workspaceCatalog, FileManager.default.fileExists(atPath: workspaceCatalog.databaseURL.path) {
            return workspaceCatalog
        }
        let url = WorkspacePaths.databaseURL
        if !FileManager.default.fileExists(atPath: url.path) {
            let db = try Database(path: url.path, readOnly: false)
            try CatalogSchema.create(in: db)
        }
        let catalog = try Catalog(databaseURL: url)
        workspaceCatalog = catalog
        return catalog
    }

    @Published var presentedError: String?
    @Published var isBatchEditorPresented = false
    @Published var searchFocused = false
    @Published var listDensityOverride: LibraryDensity?
    /// 网格单元实时宽度（可由触摸板捏合 / ⌃+滚轮调整，持久化）。
    @Published private(set) var gridCellWidth: CGFloat = LibraryModel.loadGridCellWidth()
    @Published var showsTimeline = false
    @Published var showsMap = false
    /// 画廊里当前预览的 LUT 名称；nil 表示原图。
    @Published var galleryLUTName: String?

    /// 数据目录 `LUTs/` 下的 .cube 预设。
    var availableLUTs: [CubeLUT] {
        LUTDirectory.loadAll(in: dataDirectory)
    }

// MARK: AI 打标队列

    /// AI 打标队列里的一项：一次触发 = 一批素材。
    struct AIQueueItem: Identifiable {
        enum Status: String {
            case waiting = "等待"
            case running = "进行中"
            case failed = "失败"
            case done = "完成"
            case cancelled = "已取消"

            var symbol: String {
                switch self {
                case .waiting: return "clock"
                case .running: return "arrow.triangle.2.circlepath"
                case .failed: return "exclamationmark.triangle.fill"
                case .done: return "checkmark.circle.fill"
                case .cancelled: return "xmark.circle"
                }
            }

            var isFinished: Bool {
                self == .done || self == .failed || self == .cancelled
            }
        }

        let id = UUID()
        var assets: [Asset]
        var title: String
        var status: Status = .waiting
        var done = 0
        var error: String?
        var startedAt: Date?
        var finishedAt: Date?

        var total: Int { assets.count }
    }

    @Published var aiQueue: [AIQueueItem] = []
    @Published var isAIQueuePaused = false
    @Published var showsAIQueue = false
    private var aiQueueRunner: Task<Void, Never>?

    /// 把当前选择加入 AI 打标队列（保留旧入口名：菜单、工具栏、检视面板都走这里）。
    func aiTagSelection() {
        guard !selectedAssets.isEmpty else { return }
        enqueueAITag(assets: selectedAssets)
    }

    /// 把一批素材加入队列，并启动后台运行器。
    func enqueueAITag(assets: [Asset], title: String? = nil) {
        guard !assets.isEmpty else { return }
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm"
        let item = AIQueueItem(assets: assets,
                               title: title ?? "\(assets.count) 个素材 · \(formatter.string(from: Date()))")
        aiQueue.append(item)
        AppLog.breadcrumb("AI 队列：加入 \(assets.count) 个素材，共 \(aiQueue.count) 项")
        startAIQueueIfNeeded()
    }

    func toggleAIQueuePause() {
        isAIQueuePaused.toggle()
        if !isAIQueuePaused { startAIQueueIfNeeded() }
    }

    /// 失败项重新排队。
    func retryFailedAIQueue() {
        for index in aiQueue.indices where aiQueue[index].status == .failed {
            aiQueue[index].status = .waiting
            aiQueue[index].done = 0
            aiQueue[index].error = nil
            aiQueue[index].startedAt = nil
            aiQueue[index].finishedAt = nil
        }
        startAIQueueIfNeeded()
    }

    /// 清空已结束（完成/失败/取消）的项；进行中的保留。
    func clearFinishedAIQueue() {
        aiQueue.removeAll { $0.status.isFinished }
    }

    func cancelAIQueue() {
        aiQueueRunner?.cancel()
        aiQueueRunner = nil
        for index in aiQueue.indices where !aiQueue[index].status.isFinished {
            aiQueue[index].status = .cancelled
            aiQueue[index].finishedAt = Date()
        }
        isAITagging = false
        aiTagProgress = nil
    }

    private func startAIQueueIfNeeded() {
        guard aiQueueRunner == nil, !isAIQueuePaused else { return }
        aiQueueRunner = Task { await runAIQueue() }
    }

    private func runAIQueue() async {
        defer { aiQueueRunner = nil }
        while !Task.isCancelled {
            guard !isAIQueuePaused,
                  let index = aiQueue.firstIndex(where: { $0.status == .waiting }) else { break }
            await processAIQueueItem(id: aiQueue[index].id)
        }
    }

    private func updateAIQueueItem(id: UUID, _ body: (inout AIQueueItem) -> Void) {
        guard let index = aiQueue.firstIndex(where: { $0.id == id }) else { return }
        body(&aiQueue[index])
    }

    private func processAIQueueItem(id: UUID) async {
        guard let catalog else { return }
        #if DEBUG
        let apiKey = UserDefaults.standard.string(forKey: "aiAPIKey") ?? settings.apiKey ?? ""
        #else
        let apiKey = settings.apiKey ?? ""
        #endif
        guard !apiKey.isEmpty else {
            updateAIQueueItem(id: id) { item in
                item.status = .failed
                item.error = "请先在设置 → AI 里填写 API Key"
                item.finishedAt = Date()
            }
            return
        }
        var batch: [Asset] = []
        var title = ""
        updateAIQueueItem(id: id) { item in
            item.status = .running
            item.startedAt = Date()
            batch = item.assets
            title = item.title
        }
        guard !batch.isEmpty else { return }
        let configuration = AITagger.Configuration(endpoint: settings.aiEndpoint,
                                                  model: settings.aiModel,
                                                  apiKey: apiKey)
        let tagger = AITagger(configuration: configuration)
        isAITagging = true
        aiTagProgress = (0, batch.count)
        AppLog.breadcrumb("AI 打标开始：\(batch.count) 个素材（\(title)）→ \(settings.aiEndpoint)")
        var applied = 0
        var failed = 0
        var firstError: String?
        for (offset, asset) in batch.enumerated() {
            if Task.isCancelled {
                updateAIQueueItem(id: id) { item in
                    item.status = .cancelled
                    item.finishedAt = Date()
                }
                break
            }
            if let data = await AIProgress.previewJPEGData(for: asset) {
                do {
                    let suggestion = try await tagger.suggest(imageData: data)
                    if suggestion.error == nil {
                        let patch = AITagger.patch(for: asset, suggestion: suggestion)
                        if !patch.isEmpty {
                            try catalog.update(patch: patch, ids: [asset.id])
                            applied += 1
                        }
                    } else {
                        failed += 1
                        firstError = firstError ?? suggestion.error
                    }
                } catch {
                    failed += 1
                    firstError = firstError ?? error.localizedDescription
                }
            } else {
                failed += 1
            }
            updateAIQueueItem(id: id) { item in item.done = offset + 1 }
            aiTagProgress = (offset + 1, batch.count)
        }
        aiTagProgress = nil
        isAITagging = false
        updateAIQueueItem(id: id) { item in
            guard item.status == .running else { return }
            item.done = batch.count
            if failed > 0 {
                item.error = "成功 \(applied) · 失败 \(failed)" + (firstError.map { "：\($0)" } ?? "")
                item.status = applied == 0 ? .failed : .done
            } else {
                item.status = .done
            }
            item.finishedAt = Date()
        }
        aiTagSummary = "AI 打标：成功 \(applied) · 失败 \(failed)"
        AppLog.breadcrumb("AI 打标完成：成功 \(applied) · 失败 \(failed)")
        if let firstError, applied == 0 {
            presentedError = firstError
        }
        await reloadNow(reason: "AI 打标", debounced: false)
    }


    /// DEBUG 截图/验收用：给 AI 队列填充三条示例（完成 / 失败 / 等待）。
    private func seedAIQueuePreviewIfAvailable() {
        #if DEBUG
        guard aiQueue.isEmpty else { return }
        var done = AIQueueItem(assets: [],
                               title: "5 个素材 · 已打标示例",
                               status: .done,
                               done: 5)
        done.startedAt = Date().addingTimeInterval(-300)
        done.finishedAt = Date().addingTimeInterval(-240)
        var failed = AIQueueItem(assets: [],
                                 title: "3 个素材 · 接口超时示例",
                                 status: .failed,
                                 done: 1)
        failed.error = "成功 1 · 失败 2：请求超时（The request timed out.）"
        failed.startedAt = Date().addingTimeInterval(-200)
        failed.finishedAt = Date().addingTimeInterval(-170)
        var waiting = AIQueueItem(assets: [], title: "6 个素材 · 等待执行")
        waiting.status = .waiting
        aiQueue = [done, failed, waiting]
        AppLog.breadcrumb("启动参数：AI 队列预览已填充")
        #endif
    }

    func toggleTimeline() {
        showsTimeline.toggle()
        if showsTimeline {
            showsMap = false
            showsSoundLibrary = false
            showsVisualSearch = false
        }
    }

    func toggleMap() {
        showsMap.toggle()
        if showsMap {
            showsTimeline = false
            showsSoundLibrary = false
            showsVisualSearch = false
        }
    }

    // 重复项检测
    @Published var isDuplicateScanning = false
    @Published var duplicateGroups: [DuplicateGroup] = []
    @Published var isDuplicateSheetPresented = false

    // 整理动作
    @Published var isOrganizing = false
    // 设置与图片数据导入导出
    @Published var isExchangeRunning = false
    // MARK: 云同步
    @Published var isAITagging = false
    @Published var aiTagProgress: (done: Int, total: Int)?
    @Published var aiTagSummary: String?
    @Published var isCloudSyncing = false
    @Published var cloudSyncProgress: CloudSyncProgress?
    @Published var cloudSyncSummary: String?
    @Published var cloudDiagnostics: [DiagnosticStep]?
    @Published var isCloudAlbumPresented = false
    /// 局域网互传面板是否显示。
    @Published var showsLocalSend = false
    @Published var showsSoundLibrary = false
    /// 以图搜图页面是否显示。
    @Published var showsVisualSearch = false
    /// 画面搜索的索引/查询状态（与当前素材库绑定）。
    let visualSearch = VisualSearchModel()
    private var cloudSyncTask: Task<Void, Never>?
    @Published var organizeSummary: String?
    /// 画廊模式当前查看的素材 ID；非 nil 时弹出画廊窗口。
    @Published var galleryAssetID: String?

    private var reloadTask: Task<Void, Never>?
    private var statusTask: Task<Void, Never>?
    private var started = false
    private var currentReloadReason = ""

    var settings: SettingsStore { SettingsStore.shared }

    /// 逆地理补全器：100 米网格缓存 + 节流（失败静默）。
    private let reverseGeocoder = ReverseGeocoder()

    /// 显示方式：网格三档、列表、时间线、地图统一收在一个二级菜单里。
    enum DisplayMode: String, CaseIterable, Identifiable {
        case gridSmall, gridMedium, gridLarge, list, timeline, map
        var id: String { rawValue }
        var title: String {
            switch self {
            case .gridSmall: return "网格 · 小"
            case .gridMedium: return "网格 · 中"
            case .gridLarge: return "网格 · 大"
            case .list: return "列表"
            case .timeline: return "时间线"
            case .map: return "地图"
            }
        }
        var symbol: String {
            switch self {
            case .gridSmall, .gridMedium, .gridLarge: return "square.grid.3x3"
            case .list: return "list.bullet"
            case .timeline: return "calendar.day.timeline.left"
            case .map: return "map"
            }
        }
        var isGrid: Bool {
            switch self {
            case .gridSmall, .gridMedium, .gridLarge: return true
            default: return false
            }
        }
    }

    /// 搜索框模式：文字搜索 / 画面搜索（以图搜图），入口合并在搜索框内。
    enum SearchMode: String, CaseIterable, Identifiable {
        case text, visual
        var id: String { rawValue }
        var title: String { self == .text ? "文字搜索" : "画面搜索" }
        var symbol: String { self == .text ? "magnifyingglass" : "sparkle.magnifyingglass" }
    }

    @Published var searchMode: SearchMode = .text

    var displayMode: DisplayMode {
        if showsTimeline { return .timeline }
        if showsMap { return .map }
        switch density {
        case .small: return .gridSmall
        case .medium: return .gridMedium
        case .large: return .gridLarge
        case .list: return .list
        }
    }

    func setDisplayMode(_ mode: DisplayMode) {
        showsTimeline = mode == .timeline
        showsMap = mode == .map
        showsSoundLibrary = false
        showsVisualSearch = false
        searchMode = .text
        switch mode {
        case .gridSmall: density = .small
        case .gridMedium: density = .medium
        case .gridLarge: density = .large
        case .list: density = .list
        case .timeline, .map: break
        }
    }

    // MARK: 派生属性

    var density: LibraryDensity {
        get { listDensityOverride ?? settings.density }
        set {
            listDensityOverride = newValue
            settings.density = newValue
            // 切换到固定档位时，网格宽度同步为档位基准值；列表模式不参与缩放。
            if !newValue.isList {
                setGridCellWidth(newValue.thumbnailMinWidth)
            }
            if !isApplyingTabState { saveActiveTabState() }
            AppLog.breadcrumb("切换视图密度：\(newValue.title)")
        }
    }

    private static func loadGridCellWidth() -> CGFloat {
        let stored = UserDefaults.standard.double(forKey: "gridCellWidth")
        return stored > 0 ? CGFloat(stored) : LibraryDensity.medium.thumbnailMinWidth
    }

    /// 设置网格单元宽度（限制在 96…320，持久化到 UserDefaults）。
    func setGridCellWidth(_ width: CGFloat) {
        let clamped = min(max(width, 96), 320)
        guard abs(clamped - gridCellWidth) > 0.5 else { return }
        gridCellWidth = clamped
        UserDefaults.standard.set(Double(clamped), forKey: "gridCellWidth")
        if !isApplyingTabState { saveActiveTabState() }
    }

    /// 按增量调整网格宽度（捏合 / ⌃+滚轮）。
    func adjustGridCellWidth(by delta: CGFloat) {
        setGridCellWidth(gridCellWidth + delta)
    }

    var selectedAssets: [Asset] {
        assets.filter { selection.contains($0.id) }
    }

    var primarySelection: Asset? {
        selectedAssets.first
    }

    var galleryAsset: Asset? {
        guard let galleryAssetID else { return nil }
        return assets.first { $0.id == galleryAssetID }
    }

    /// 画廊里当前素材在可见列表中的序号（从 1 开始），用于「3 / 25」提示。
    var galleryPosition: (index: Int, total: Int)? {
        guard let galleryAssetID, let index = assets.firstIndex(where: { $0.id == galleryAssetID }) else {
            return nil
        }
        return (index + 1, assets.count)
    }

    var canDeleteSelection: Bool { !selection.isEmpty }

    var breadcrumb: String {
        var pieces: [String] = ["素材库"]
        switch sidebarSelection {
        case .section(let section):
            pieces.append(section.title)
        case .collection(let id):
            pieces.append(collections.first { $0.id == id }?.name ?? "合集")
        case .mergeGroup(let id):
            pieces.append(mergeGroups.first { $0.id == id }?.name ?? "合并组")
        }
        if !filter.ratings.isEmpty { pieces.append("评分 \(filter.ratings.sorted().map(String.init).joined(separator: "/"))") }
        if !filter.years.isEmpty { pieces.append("年份 \(filter.years.sorted().joined(separator: "/"))") }
        if !filter.cities.isEmpty { pieces.append("城市 \(filter.cities.sorted().joined(separator: "/"))") }
        if !filter.themes.isEmpty { pieces.append("主题 \(filter.themes.sorted().joined(separator: "/"))") }
        if !filter.searchText.trimmingCharacters(in: .whitespaces).isEmpty { pieces.append("搜索“\(filter.searchText)”") }
        if let expandedGroup { pieces.append("合并组 \(expandedGroup.name)") }
        return pieces.joined(separator: " / ")
    }

    var statusLine: String {
        var pieces: [String] = []
        pieces.append("共 \(totalCount) 张")
        if assets.count != totalCount { pieces.append("当前显示 \(assets.count) 张") }
        if !selection.isEmpty { pieces.append("已选 \(selection.count) 项") }
        if settings.foldRawPairs { pieces.append("已折叠 RAW+JPG 配对") }
        pieces.append("缩略图缓存命中 \(cachedThumbnailCount) 张")
        if quickLookFallbackCount > 0 { pieces.append("QuickLook 兜底 \(quickLookFallbackCount) 张") }
        if let dataDirectory { pieces.append("数据目录 \(dataDirectory.lastPathComponent)") }
        return pieces.joined(separator: " · ")
    }

    // MARK: - 标签页管理

    /// 当前界面状态 → 标签页快照。
    private func currentTabState(freshFilter: Bool = false) -> TabState {
        var state = TabState()
        let current = freshFilter ? AssetFilter() : filter
        state.filter = current
        state.searchText = current.searchText
        state.sidebarSelection = freshFilter ? .section(.all) : sidebarSelection.tabValue
        state.sortKey = sort.key
        state.sortAscending = sort.ascending
        state.density = density
        state.gridCellWidth = Double(gridCellWidth)
        return state
    }

    /// 把当前搜索/侧栏/排序/筛选/密度写回激活标签。切换标签、修改控件时调用。
    private func saveActiveTabState() {
        guard !isApplyingTabState, let activeTabID,
              let index = tabs.firstIndex(where: { $0.id == activeTabID }) else { return }
        var state = tabs[index].state
        state.searchText = filter.searchText
        state.filter = filter
        state.sidebarSelection = sidebarSelection.tabValue
        state.sortKey = sort.key
        state.sortAscending = sort.ascending
        state.density = density
        state.gridCellWidth = Double(gridCellWidth)
        guard tabs[index].state != state else { return }
        tabs[index].state = state
        persistTabs()
    }

    /// 标签页 JSON 持久化（含 activeTabID），下次启动恢复。
    private func persistTabs() {
        let store = LibraryTabs(tabs: tabs, activeTabID: activeTabID)
        guard let data = try? store.encodedJSON() else { return }
        UserDefaults.standard.set(data, forKey: Self.tabsDefaultsKey)
    }

    /// 启动时恢复上次会话的标签页；没有记录时保持空（随后由打开目录创建首个标签）。
    private func restoreTabsIfNeeded() {
        guard tabs.isEmpty,
              let data = UserDefaults.standard.data(forKey: Self.tabsDefaultsKey),
              let store = try? LibraryTabs.restored(from: data),
              !store.tabs.isEmpty else { return }
        tabs = store.tabs
        activeTabID = store.activeTabID
        AppLog.breadcrumb("恢复标签页：\(tabs.count) 个，当前「\(activeTab?.displayTitle ?? "无")」")
    }

    /// 把标签快照写回界面状态。调用方负责随后刷新（切目录 / reload）。
    private func applyTabState(_ tab: LibraryTab) {
        isApplyingTabState = true
        defer { isApplyingTabState = false }
        let state = tab.state
        sidebarSelection = SidebarSelection(tabValue: state.sidebarSelection)
        var restoredFilter = state.filter
        restoredFilter.searchText = state.searchText
        filter = restoredFilter
        sort = SortDescriptor(key: state.sortKey, ascending: state.sortAscending)
        listDensityOverride = state.density
        settings.density = state.density
        let clamped = min(max(CGFloat(state.gridCellWidth), 96), 320)
        gridCellWidth = clamped
        UserDefaults.standard.set(Double(clamped), forKey: "gridCellWidth")
        // 页面级视图（时间线 / 地图 / 音效库）不属于任何标签：切标签一律回到网格。
        expandedGroup = nil
        selection = []
        galleryAssetID = nil
        showsTimeline = false
        showsMap = false
        showsSoundLibrary = false
    }

    /// 激活标签后恢复它的目录与筛选并刷新。
    private func activateCurrentTab() async {
        guard let tab = activeTab else { return }
        applyTabState(tab)
        if let path = tab.directoryPath, FileManager.default.fileExists(atPath: path) {
            let directory = URL(fileURLWithPath: path).standardizedFileURL
            openedDirectory = directory
            UserDefaults.standard.set(directory.path, forKey: "lastFolderDirectory")
            await activate(directory: directory, quiet: true)
        } else {
            await reloadNow(reason: "切换标签页 · \(tab.displayTitle)")
        }
    }

    /// 新建标签页（⌘T / 标签条 +）：沿用当前目录，筛选状态为空白。
    @discardableResult
    func newTab() -> LibraryTab {
        saveActiveTabState()
        let directoryPath = activeTab?.directoryPath ?? openedDirectory?.standardizedFileURL.path
        var state = TabState()
        state.density = density
        state.gridCellWidth = Double(gridCellWidth)
        state.sortKey = sort.key
        state.sortAscending = sort.ascending
        let title = directoryPath.map { URL(fileURLWithPath: $0).lastPathComponent } ?? "全部素材"
        let tab = LibraryTab(title: title, directoryPath: directoryPath, state: state)
        var store = LibraryTabs(tabs: tabs, activeTabID: activeTabID)
        store.append(tab)
        tabs = store.tabs
        activeTabID = store.activeTabID
        persistTabs()
        AppLog.breadcrumb("新建标签页：\(tab.displayTitle)（共 \(tabs.count) 个标签）")
        Task { await activateCurrentTab() }
        return tab
    }

    /// 按 id 切换标签页（保存当前快照 → 激活 → 恢复目标快照）。
    func activateTab(_ id: String) {
        guard id != activeTabID,
              let target = tabs.first(where: { $0.id == id }) else { return }
        saveActiveTabState()
        var store = LibraryTabs(tabs: tabs, activeTabID: activeTabID)
        guard store.activate(id) else { return }
        tabs = store.tabs
        activeTabID = store.activeTabID
        persistTabs()
        AppLog.breadcrumb("切换标签页：\(target.displayTitle)")
        Task { await activateCurrentTab() }
    }

    /// 按 1-based 序号切换标签页（⌘1…⌘9；越界忽略）。
    func activateTab(number: Int) {
        guard (1...9).contains(number), number <= tabs.count else { return }
        activateTab(tabs[number - 1].id)
    }

    /// 循环切换（⌃Tab / ⇧⌃Tab）。
    func cycleTab(forward: Bool = true) {
        guard tabs.count > 1 else { return }
        saveActiveTabState()
        var store = LibraryTabs(tabs: tabs, activeTabID: activeTabID)
        guard let next = store.activateNext(forward: forward),
              next != activeTabID else { return }
        tabs = store.tabs
        activeTabID = next
        persistTabs()
        AppLog.breadcrumb("循环切换标签页：\(store.activeTab?.displayTitle ?? "")")
        Task { await activateCurrentTab() }
    }

    /// 关闭标签页（默认当前标签）。关闭最后一个时保留一个空白标签，避免单窗口无内容。
    func closeTab(_ id: String? = nil) {
        guard let target = id ?? activeTabID else { return }
        saveActiveTabState()
        var store = LibraryTabs(tabs: tabs, activeTabID: activeTabID)
        guard let closed = store.close(target) else { return }
        let wasActive = closed.id == activeTabID
        if store.tabs.isEmpty {
            var fresh = TabState()
            fresh.density = density
            fresh.gridCellWidth = Double(gridCellWidth)
            fresh.sortKey = sort.key
            fresh.sortAscending = sort.ascending
            let replacement = LibraryTab(
                title: closed.directoryPath.map { URL(fileURLWithPath: $0).lastPathComponent } ?? "全部素材",
                directoryPath: closed.directoryPath,
                state: fresh)
            store.append(replacement)
            tabs = store.tabs
            activeTabID = store.activeTabID
            persistTabs()
            AppLog.breadcrumb("关闭最后一个标签页：重置为空白标签")
            Task { await activateCurrentTab() }
            return
        }
        tabs = store.tabs
        activeTabID = store.activeTabID
        persistTabs()
        AppLog.breadcrumb("关闭标签页：\(closed.displayTitle)（剩余 \(tabs.count) 个）")
        if wasActive {
            Task { await activateCurrentTab() }
        }
    }

    /// 关闭其他标签页（右键菜单）。
    func closeOtherTabs(keeping id: String? = nil) {
        guard let keep = id ?? activeTabID else { return }
        saveActiveTabState()
        var store = LibraryTabs(tabs: tabs, activeTabID: activeTabID)
        guard store.closeOthers(keeping: keep) else { return }
        tabs = store.tabs
        activeTabID = store.activeTabID
        persistTabs()
        AppLog.breadcrumb("关闭其他标签页：保留「\(store.activeTab?.displayTitle ?? "")」")
        Task { await activateCurrentTab() }
    }

    /// 双击标签条改名；空白名称回退到目录名。
    func renameTab(_ id: String, to title: String) {
        saveActiveTabState()
        var store = LibraryTabs(tabs: tabs, activeTabID: activeTabID)
        guard store.rename(id, to: title) else { return }
        tabs = store.tabs
        activeTabID = store.activeTabID
        persistTabs()
        AppLog.breadcrumb("重命名标签页：\(store.activeTab?.displayTitle ?? "")")
    }

    /// 拖拽重排标签页。
    func moveTab(from: Int, to: Int) {
        var store = LibraryTabs(tabs: tabs, activeTabID: activeTabID)
        guard store.move(from: from, to: to) else { return }
        tabs = store.tabs
        activeTabID = store.activeTabID
        persistTabs()
    }

    /// 旧版共享 catalog.db 打开时，标签页切换为单标签（全局素材库语义）。
    private func resetTabsForLegacyLibrary(named name: String) {
        let tab = LibraryTab(title: name, directoryPath: nil, state: currentTabState(freshFilter: true))
        tabs = [tab]
        activeTabID = tab.id
        persistTabs()
    }

    /// 确保至少有一个标签页（没有目录时标题用「全部素材」）。
    private func ensureDefaultTab() {
        guard tabs.isEmpty else {
            if activeTabID == nil { activeTabID = tabs.first?.id }
            return
        }
        var state = currentTabState(freshFilter: true)
        if let directory = openedDirectory {
            state.filter.libraryIDs = [WorkspacePaths.libraryID(for: directory)]
        }
        let tab = LibraryTab(title: openedDirectory?.lastPathComponent ?? "全部素材",
                             directoryPath: openedDirectory?.standardizedFileURL.path,
                             state: state)
        tabs = [tab]
        activeTabID = tab.id
        persistTabs()
    }

    #if DEBUG
    /// 验收截图用：预置 3 个标签页（其中两个带不同搜索词）。
    private func installDebugTabs(_ defaults: UserDefaults) {
        let directoryPath = activeTab?.directoryPath ?? openedDirectory?.standardizedFileURL.path
        // 目录模式下标签要带当前目录的 library 作用域，否则首个标签会退化成工作区全库。
        let directoryScope = filter.libraryIDs
        var firstState = currentTabState(freshFilter: true)
        firstState.filter.libraryIDs = directoryScope
        firstState.density = .medium
        firstState.gridCellWidth = Double(LibraryDensity.medium.thumbnailMinWidth)
        let first = LibraryTab(title: "全部素材", directoryPath: directoryPath, state: firstState)

        var beijingFilter = AssetFilter()
        beijingFilter.searchText = "BJ"
        beijingFilter.libraryIDs = directoryScope
        let beijing = LibraryTab(title: "北京 · BJ", directoryPath: directoryPath,
                                 state: TabState(searchText: "BJ", filter: beijingFilter,
                                                 density: .large,
                                                 gridCellWidth: Double(LibraryDensity.large.thumbnailMinWidth)))

        var parisFilter = AssetFilter()
        parisFilter.searchText = "PAR"
        parisFilter.libraryIDs = directoryScope
        let paris = LibraryTab(title: "巴黎 · PAR", directoryPath: directoryPath,
                               state: TabState(searchText: "PAR", filter: parisFilter,
                                               density: .small,
                                               gridCellWidth: Double(LibraryDensity.small.thumbnailMinWidth)))

        tabs = [first, beijing, paris]
        activeTabID = first.id
        persistTabs()
        applyTabState(first)
        // 允许截图脚本指定激活第几个标签（1-based）。
        let requested = defaults.integer(forKey: "activeTabOnLaunch")
        if requested >= 1, requested <= tabs.count {
            activeTabID = tabs[requested - 1].id
            applyTabState(tabs[requested - 1])
        }
        AppLog.breadcrumb("启动参数预置 \(tabs.count) 个标签页")
        Task { await self.reloadNow(reason: "启动标签页") }
        // 截图/验收钩子：启动后按真实交互路径切换到第 N 个标签（1-based）。
        let switchTo = defaults.integer(forKey: "switchTabOnLaunch")
        if (1...tabs.count).contains(switchTo) {
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 600_000_000)
                self.activateTab(number: switchTo)
            }
        }
    }
    #endif

    // MARK: 启动与打开

    /// 恢复会话时挑一个目录仍存在的标签作为激活页；全部失效则清空标签等待重新选择。
    private func selectRestorableTab() -> Bool {
        if let activeTab,
           let path = activeTab.directoryPath,
           FileManager.default.fileExists(atPath: path) {
            return true
        }
        if let fallback = tabs.first(where: { tab in
            guard let path = tab.directoryPath else { return false }
            return FileManager.default.fileExists(atPath: path)
        }) {
            activeTabID = fallback.id
            return true
        }
        // 旧版 catalog.db 会话的标签没有目录路径：不占用恢复分支，回退到最近目录/最近素材库。
        AppLog.breadcrumb("恢复标签页失败：目录均不存在，清空标签")
        tabs = []
        activeTabID = nil
        UserDefaults.standard.removeObject(forKey: Self.tabsDefaultsKey)
        return false
    }

    func startIfNeeded() async {
        guard !started else { return }
        started = true
        let defaults = UserDefaults.standard
        // 先恢复上次会话的标签页；有可用的激活目录时直接恢复，否则回退到最近目录。
        restoreTabsIfNeeded()
        if let path = defaults.string(forKey: "dataDirectory"), !path.isEmpty {
            await open(directory: URL(fileURLWithPath: (path as NSString).expandingTildeInPath), quiet: true)
        } else if !tabs.isEmpty, selectRestorableTab() {
            await activateCurrentTab()
        } else if let last = defaults.string(forKey: "lastFolderDirectory"), !last.isEmpty,
                  FileManager.default.fileExists(atPath: last) {
            await openFolder(URL(fileURLWithPath: last), quiet: true)
        } else if let last = LastLibraryStore.lastDirectoryPath {
            await open(directory: URL(fileURLWithPath: last), quiet: true)
        } else {
            AppLog.breadcrumb("启动：未指定目录，等待用户选择")
        }
        ensureDefaultTab()
        #if DEBUG
        if defaults.bool(forKey: "resetTabsOnLaunch") {
            tabs = []
            activeTabID = nil
            persistTabs()
            AppLog.breadcrumb("启动参数重置标签页")
        }
        // 仅 Debug 构建：按「目录标签页」语义（工作区库，不识别目录里的 catalog.db）打开指定目录，验收/自动化用。
        if let folder = defaults.string(forKey: "openFolderOnLaunch"), !folder.isEmpty {
            await openFolder(URL(fileURLWithPath: (folder as NSString).expandingTildeInPath), quiet: true)
            AppLog.breadcrumb("启动参数按目录打开：\(folder)")
        }
        if let appearance = defaults.string(forKey: "appearanceOnLaunch"),
           let mode = AppearanceMode(rawValue: appearance) {
            settings.appearance = mode
            AppLog.breadcrumb("启动参数外观：\(appearance)")
        }
        if let section = defaults.string(forKey: "sidebarSectionOnLaunch"), !section.isEmpty {
            switch section {
            case "images", "pictures": sidebarSelection = .section(.images)
            case "videos", "movies": sidebarSelection = .section(.videos)
            case "audio", "sounds": sidebarSelection = .section(.audio)
            case "pick": sidebarSelection = .section(.pick)
            case "rejected": sidebarSelection = .section(.rejected)
            default: sidebarSelection = .section(.all)
            }
            AppLog.breadcrumb("启动参数侧栏：\(section)")
        }
        if let previewArg = defaults.object(forKey: "previewOnLaunch") {
            let wantsImage = (previewArg as? String) == "image"
            let wantsVideo = (previewArg as? String) == "video"
            let stringArg = (previewArg as? String)?.uppercased()
            let enabled = (previewArg as? Bool) ?? (stringArg.map { ["YES", "TRUE", "1", "IMAGE", "VIDEO"].contains($0) } ?? false)
            let asset: Asset? = enabled ? (wantsImage ? assets.first { !$0.isVideo } : (wantsVideo ? assets.first { $0.isVideo } : assets.first)) : nil
            if let asset {
                previewAssetID = asset.id
                AppLog.breadcrumb("启动参数预览首张：\(asset.fileName)")
            }
        }
        #if DEBUG
        if defaults.bool(forKey: "previewStressTest") {
            runPreviewStressTest()
        }
        #endif
        if defaults.bool(forKey: "tabsOnLaunch") {
            installDebugTabs(defaults)
        }
        // 验收钩子：把指定文件夹做成临时素材库（模拟拖入文件夹）。
        if let folder = defaults.string(forKey: "temporaryLibraryFrom"), !folder.isEmpty {
            await createTemporaryLibrary(from: URL(fileURLWithPath: (folder as NSString).expandingTildeInPath))
            AppLog.breadcrumb("启动参数创建临时素材库：\(folder)")
        }
        if defaults.bool(forKey: "cardImportOnLaunch") {
            try? await Task.sleep(nanoseconds: 700_000_000)
            showsCardImport = true
            AppLog.breadcrumb("启动参数打开导卡面板")
        }
        if let sectionName = defaults.string(forKey: "sidebarSectionOnLaunch"),
           let section = SidebarSection(rawValue: sectionName) {
            sidebarSelection = .section(section)
            AppLog.breadcrumb("启动参数侧栏分区：\(section.title)")
        }
        if defaults.object(forKey: "gridCellWidthOnLaunch") != nil {
            setGridCellWidth(CGFloat(defaults.double(forKey: "gridCellWidthOnLaunch")))
            AppLog.breadcrumb("启动参数网格宽度：\(Int(gridCellWidth))")
        }
        if defaults.bool(forKey: "visualSearchOnLaunch") {
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 800_000_000)
                self.presentVisualSearch()
                if defaults.bool(forKey: "visualSearchAutoSearchOnLaunch") {
                    try? await Task.sleep(nanoseconds: 3_500_000_000)
                    let preferred = self.assets.first(where: { $0.fileName.contains("sunset") }) ?? self.assets.first(where: { $0.kind == 1 })
                    if let asset = preferred {
                        self.selection = [asset.id]
                        self.visualSearch.search(asset: asset)
                    }
                }
            }
        }
        if defaults.bool(forKey: "soundLibraryOnLaunch") {
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 900_000_000)
                self.presentSoundLibrary()
            }
        }
        #endif
        if let preselect = defaults.string(forKey: "preselectAssetID"), !preselect.isEmpty {
            selection = [preselect]
            AppLog.breadcrumb("启动参数预置选中项：\(preselect)")
        }
        if let gallery = defaults.string(forKey: "galleryAssetID"), !gallery.isEmpty {
            selection = [gallery]
            galleryAssetID = gallery
            AppLog.breadcrumb("启动参数打开画廊：\(gallery)")
        }
        #if DEBUG
        if defaults.bool(forKey: "showsTimeline") {
            showsTimeline = true
            AppLog.breadcrumb("启动参数切换时间线视图")
        }
        if defaults.bool(forKey: "showsMap") {
            showsMap = true
            AppLog.breadcrumb("启动参数切换地图视图")
        }
        if let lutName = defaults.string(forKey: "galleryLUT"), !lutName.isEmpty {
            galleryLUTName = lutName
            AppLog.breadcrumb("启动参数画廊 LUT：\(lutName)")
        }
        // 仅 Debug 构建：验收截图用，强制显示首次引导。
        if defaults.bool(forKey: "showOnboardingOnLaunch") {
            settings.hasCompletedOnboarding = false
            AppLog.breadcrumb("启动参数显示首次引导")
        }
        // 仅 Debug 构建：验收用，直接跑一次素材库备份（跳过面板）。
        if let backupPath = defaults.string(forKey: "backupOnLaunch"), !backupPath.isEmpty, let library = dataDirectory {
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 800_000_000)
                do {
                    let summary = try await Task.detached(priority: .userInitiated) {
                        try LibraryBackup.create(from: library, destination: URL(fileURLWithPath: backupPath), appVersion: "debug")
                    }.value
                    showStatus("备份完成：\(summary.descriptionText)")
                    AppLog.breadcrumb("启动参数备份：\(summary.descriptionText) → \(summary.destination.path)")
                } catch {
                    AppLog.error("启动参数备份失败：\(error.localizedDescription)")
                }
            }
        }
        // 仅 Debug 构建：验收用，直接从备份恢复（跳过面板与确认框）。
        if let restorePath = defaults.string(forKey: "restoreOnLaunch"), !restorePath.isEmpty, let library = dataDirectory {
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 800_000_000)
                do {
                    let summary = try await Task.detached(priority: .userInitiated) {
                        try LibraryBackup.restore(from: URL(fileURLWithPath: restorePath), to: library)
                    }.value
                    showStatus("恢复完成：\(summary.descriptionText)")
                    AppLog.breadcrumb("启动参数恢复：\(summary.descriptionText)")
                    await open(directory: library)
                } catch {
                    AppLog.error("启动参数恢复失败：\(error.localizedDescription)")
                }
            }
        }
        // 仅 Debug 构建：验收截图用，把当前素材全部导出为带水印 JPEG。
        if let exportPath = defaults.string(forKey: "watermarkExportDirectory"), !exportPath.isEmpty {
            let style = settings.watermarkStyle
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 1_200_000_000)
                let list = assets
                let summary = await Task.detached(priority: .userInitiated) {
                    try? Watermarker.export(assets: list, to: URL(fileURLWithPath: exportPath), style: style)
                }.value
                if let summary {
                    showStatus("水印导出：\(summary.descriptionText)")
                    AppLog.breadcrumb("启动参数水印导出：\(summary.descriptionText) → \(exportPath)")
                } else {
                    AppLog.error("启动参数水印导出失败")
                }
            }
        }
        // 仅 Debug 构建：本机无辅助功能授权，无法合成菜单点击，用启动参数直接打开重复项面板以便验收截图。
        #if DEBUG
        if defaults.bool(forKey: "cloudAlbumOnLaunch") {
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 900_000_000)
                self.presentCloudAlbum()
            }
        }
        if defaults.bool(forKey: "localSendOnLaunch") {
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 900_000_000)
                self.presentLocalSend()
            }
        }
        if let text = defaults.string(forKey: "searchTextOnLaunch"), !text.isEmpty {
            var next = filter
            next.searchText = text
            filter = next
        }
        if defaults.bool(forKey: "aiQueueOnLaunch") {
            showsAIQueue = true
            Task { @MainActor [weak self] in
                for _ in 0..<12 {
                    try? await Task.sleep(nanoseconds: 500_000_000)
                    guard let self else { return }
                    self.seedAIQueuePreviewIfAvailable()
                    if !self.aiQueue.isEmpty { return }
                }
            }
        }
        #endif
        if defaults.bool(forKey: "showDuplicatesOnLaunch") {
            findDuplicates()
        }
        // 仅 Debug 构建：自检多文件拖拽的载荷（选中 3 张，打印实际会拖出的文件）。
        if defaults.bool(forKey: "dragPayloadLogOnLaunch") {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { [weak self] in
                guard let self, let first = self.assets.first else { return }
                self.selection = Set(self.assets.prefix(3).map { $0.id })
                let urls = self.dragURLs(for: first)
                AppLog.info("拖拽载荷自检：选中 \(self.selection.count) 张 → 拖拽 \(urls.count) 个文件：\(urls.map { $0.lastPathComponent }.joined(separator: ", "))")
            }
        }
        // 仅 Debug 构建：验收截图用，全选素材并直接开始 AI 打标（无需点菜单）。
        if defaults.bool(forKey: "aiTagAllOnLaunch") {
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 600_000_000)
                selectAll()
                aiTagSelection()
                AppLog.breadcrumb("启动参数触发 AI 打标：\(selection.count) 项")
            }
        }
        // 仅 Debug 构建：验收截图用，全选素材并直接开始 WebDAV 上传（无需点菜单）。
        if defaults.bool(forKey: "uploadAllOnLaunch") {
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 500_000_000)
                selectAll()
                uploadSelectionToWebDAV()
                AppLog.breadcrumb("启动参数触发全量 WebDAV 上传：\(selection.count) 项")
            }
        }
        #endif
    }

    /// 打开一个目录（直接识别其中的图片/视频/音频，不需要 catalog.db）。
    /// 浏览器语义：每次打开新目录都新建标签页，而不是替换当前标签。
    func openFolder(_ folder: URL, quiet: Bool = false) async {
        let dir = folder.resolvingSymlinksInPath().standardizedFileURL
        openedDirectory = dir
        UserDefaults.standard.set(dir.path, forKey: "lastFolderDirectory")
        saveActiveTabState()
        // 共享 catalog.db 的旧库标签依赖已切换掉的 catalog，保留会显示空/错库；目录模式下移除。
        tabs.removeAll { $0.directoryPath == nil }
        if let id = activeTabID, !tabs.contains(where: { $0.id == id }) {
            activeTabID = tabs.last?.id
        }
        var state = TabState()
        state.density = density
        state.gridCellWidth = Double(gridCellWidth)
        state.sortKey = sort.key
        state.sortAscending = sort.ascending
        let tab = LibraryTab(title: dir.lastPathComponent, directoryPath: dir.path, state: state)
        var store = LibraryTabs(tabs: tabs, activeTabID: activeTabID)
        store.append(tab)
        tabs = store.tabs
        activeTabID = store.activeTabID
        persistTabs()
        applyTabState(tab)
        await activate(directory: dir, quiet: quiet)
    }

    /// 激活一个目录：打开工作区库 → 首次访问时索引 → 按目录过滤并刷新。
    private func activate(directory: URL, quiet: Bool) async {
        do {
            let catalog = try ensureWorkspaceCatalog()
            self.catalog = catalog
            self.dataDirectory = WorkspacePaths.directory
            ThumbnailStore.shared.configure(cacheDirectory: WorkspacePaths.thumbnailRoot)
            cachedThumbnailCount = ThumbnailStore.shared.cachedThumbnailCount()

            let id = WorkspacePaths.libraryID(for: directory)
            var libraryID = (try? catalog.libraryID(forDirectory: directory)) ?? id
            var scoped = filter
            scoped.libraryIDs = [libraryID]
            let known = (try? catalog.count(filter: scoped)) ?? 0
            if known == 0 {
                if !quiet { showStatus("正在索引 \(directory.lastPathComponent)…") }
                let summary = try await Task.detached(priority: .userInitiated) {
                    try Importer.importFolder(directory,
                                              databaseURL: WorkspacePaths.databaseURL,
                                              cacheDirectory: WorkspacePaths.thumbnailRoot,
                                              libraryName: directory.lastPathComponent)
                }.value
                AppLog.breadcrumb("索引目录：\(directory.path) → 新增 \(summary.added)、跳过 \(summary.skipped)、缩略图 \(summary.thumbnails)")
                libraryID = (try? catalog.libraryID(forDirectory: directory)) ?? libraryID
            }
            filter.libraryIDs = [libraryID]
            selection = []
            await reloadNow(reason: "打开目录 \(directory.lastPathComponent)")
            // 已建过索引的目录也做一次后台增量扫描：外部新增/修改的素材自动补进工作区库。
            if known > 0 { refreshInBackground(directory: directory) }
            if !quiet {
                showStatus("已索引 \(directory.lastPathComponent)：\(totalCount) 张")
            }
            // 有坐标但缺地点的素材：后台逆地理补全（系统设置可关）。
            enrichLocations()
        } catch {
            AppLog.error("打开目录失败：\(directory.path) — \(error.localizedDescription)")
            presentedError = error.localizedDescription
        }
    }

    /// 选择一个（或多个）图片目录，作为新标签页打开并索引。
    func openFolderFromPanel() async {
        let panel = NSOpenPanel()
        panel.title = "打开素材文件夹"
        panel.message = "选择一个素材目录，直接索引其中的图片、视频与音频（不会在目录里写任何素材库文件）"
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.prompt = "打开"
        if let openedDirectory { panel.directoryURL = openedDirectory.deletingLastPathComponent() }
        guard panel.runModal() == .OK, let url = panel.url else { return }
        await openFolder(url)
    }

    /// 兼容入口：若目录里有 catalog.db 则按旧「共享素材库文件」方式打开；否则按目录索引。
    func open(directory: URL, quiet: Bool = false) async {
        let standardized = directory.standardizedFileURL
        if FileManager.default.fileExists(atPath: standardized.appendingPathComponent("catalog.db").path) {
            await openLegacyCatalog(directory: standardized, quiet: quiet)
        } else {
            await openFolder(standardized, quiet: quiet)
        }
    }

    private func openLegacyCatalog(directory: URL, quiet: Bool = false) async {
        do {
            openedDirectory = nil
            filter.libraryIDs = []
            let catalog = try Catalog(directory: directory)
            self.catalog = catalog
            self.dataDirectory = directory
            ThumbnailStore.shared.configure(cacheDirectory: directory.appendingPathComponent("Cache/thumbs"))
            LastLibraryStore.lastDirectoryPath = directory.path
            cachedThumbnailCount = ThumbnailStore.shared.cachedThumbnailCount()
            let libraryCount = (try? catalog.loadFacets(filter: AssetFilter()).total) ?? 0
            if !quiet {
                AppLog.breadcrumb("打开素材库：\(directory.path)（\(libraryCount) 张）")
                showStatus("已打开 \(directory.lastPathComponent)")
            }
            selection = []
            resetTabsForLegacyLibrary(named: directory.lastPathComponent)
            await reloadNow(reason: "打开素材库")
        } catch {
            AppLog.error("打开素材库失败：\(directory.path) — \(error.localizedDescription)")
            presentedError = error.localizedDescription
        }
    }

    func openFromPanel() async {
        await openFolderFromPanel()
    }

    // MARK: 导入 / 扫描（P2）

    /// 扫描导入进度（nil 表示当前没有导入任务）。
    /// 后台增量扫描进行中（避免多个目录同时写工作区库）。
    private var isBackgroundScanning = false
    @Published var importProgress: ImportProgress?
    @Published var isImporting = false

    func importLibraryFolder() {
        let panel = NSOpenPanel()
        panel.title = "导入 / 扫描素材目录"
        panel.message = "选择素材目录：没有 catalog.db 时会按 Windows 兼容 schema 新建素材库；已有库则增量扫描"
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.prompt = "扫描并导入"
        if let dataDirectory {
            panel.directoryURL = dataDirectory.deletingLastPathComponent()
        }
        guard panel.runModal() == .OK, let url = panel.url else { return }
        importFrom(url)
    }

    func importFrom(_ folder: URL) {
        guard !isImporting else { return }
        isImporting = true
        importProgress = ImportProgress(processed: 0, total: 0, currentFileName: "")
        showStatus("正在扫描：\(folder.lastPathComponent)")
        let name = folder.lastPathComponent
        let progressHandler: @Sendable (ImportProgress) -> Void = { progress in
            Task { @MainActor [weak self] in
                self?.importProgress = progress
            }
        }
        Task {
            do {
                let summary = try await Task.detached(priority: .userInitiated) {
                    try Importer.importFolder(folder, libraryName: name, progress: progressHandler)
                }.value
                isImporting = false
                importProgress = nil
                showStatus("导入完成：\(summary.descriptionText)")
                AppLog.breadcrumb("导入素材库：\(folder.path) → \(summary.descriptionText)（\(String(format: "%.1f", summary.duration)) 秒）")
                if let databaseURL = summary.databaseURL {
                    await open(directory: databaseURL.deletingLastPathComponent(), quiet: true)
                }
            } catch {
                isImporting = false
                importProgress = nil
                presentedError = error.localizedDescription
                AppLog.error("导入失败：\(folder.path) — \(error.localizedDescription)")
            }
        }
    }

    /// 重新扫描当前目录：增量导入外部新增/修改的素材（不阻塞界面）。
    func rescanCurrentDirectory() {
        guard let directory = openedDirectory else {
            showStatus("当前是共享素材库模式，没有可重扫的目录")
            return
        }
        rescan(directory: directory)
    }

    private func rescan(directory: URL) {
        guard !isImporting else { return }
        isImporting = true
        showStatus("正在重新扫描 \(directory.lastPathComponent)…")
        let name = directory.lastPathComponent
        Task {
            do {
                let summary = try await Task.detached(priority: .userInitiated) {
                    try Importer.importFolder(directory,
                                              databaseURL: WorkspacePaths.databaseURL,
                                              cacheDirectory: WorkspacePaths.thumbnailRoot,
                                              libraryName: name)
                }.value
                isImporting = false
                if summary.added + summary.updated > 0 {
                    await reloadNow(reason: "重新扫描 \(name)")
                    showStatus("重新扫描完成：\(summary.descriptionText)")
                } else {
                    showStatus("重新扫描完成：没有发现新素材")
                }
                AppLog.breadcrumb("重新扫描目录：\(directory.path) → \(summary.descriptionText)")
            } catch {
                isImporting = false
                presentedError = error.localizedDescription
                AppLog.error("重新扫描失败：\(directory.path) — \(error.localizedDescription)")
            }
        }
    }

    /// 打开目录后的后台增量扫描：只在发现新增/更新时重载界面。
    private func refreshInBackground(directory: URL) {
        guard !isImporting, !isBackgroundScanning else { return }
        isBackgroundScanning = true
        let name = directory.lastPathComponent
        Task { [weak self] in
            let summary: ImportSummary?
            do {
                summary = try await Task.detached(priority: .utility) {
                    try Importer.importFolder(directory,
                                              databaseURL: WorkspacePaths.databaseURL,
                                              cacheDirectory: WorkspacePaths.thumbnailRoot,
                                              libraryName: name)
                }.value
            } catch {
                AppLog.error("后台增量扫描失败：\(directory.path) — \(error.localizedDescription)")
                summary = nil
            }
            guard let self else { return }
            self.isBackgroundScanning = false
            guard let summary else { return }
            AppLog.breadcrumb("后台增量扫描：\(directory.path) → \(summary.descriptionText)（枚举 \(summary.scannedFiles) 个文件）")
            guard summary.added + summary.updated > 0 else { return }
            await self.reloadNow(reason: "后台增量扫描 \(name)")
            self.showStatus("已补齐 \(summary.added) 个新素材")
        }
    }

    // MARK: 刷新

    func scheduleReload(reason: String) {
        currentReloadReason = reason
        reloadTask?.cancel()
        reloadTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 120_000_000)
            guard !Task.isCancelled else { return }
            await self?.reloadNow(reason: reason, debounced: true)
        }
    }

    func reloadNow(reason: String = "手动刷新", debounced: Bool = false) async {
        guard let catalog else { return }
        isLoading = true
        defer { isLoading = false }
        var filter = self.filter
        filter.foldRawPairs = settings.foldRawPairs
        let sort = self.sort
        let groupID = expandedGroup?.id
        do {
            let snapshot = try await Task.detached(priority: .userInitiated) {
                let assets = try catalog.loadAssets(filter: filter, sort: sort, expandedGroupID: groupID)
                let total = try catalog.count(filter: filter, expandedGroupID: groupID)
                let facets = try catalog.loadFacets(filter: filter, expandedGroupID: groupID)
                let sidebarFacets = try catalog.loadFacets(filter: filter.sidebarScopedFilter)
                let collections = try catalog.collections()
                let groups = try catalog.mergeGroups()
                let libraries = try catalog.libraries()
                return Snapshot(assets: assets, total: total, facets: facets, sidebarFacets: sidebarFacets,
                                collections: collections, mergeGroups: groups, libraries: libraries)
            }.value
            guard !Task.isCancelled else { return }
            assets = snapshot.assets
            totalCount = snapshot.total
            facets = snapshot.facets
            sidebarFacets = snapshot.sidebarFacets
            collections = snapshot.collections
            mergeGroups = snapshot.mergeGroups
            libraries = snapshot.libraries
            let visibleIDs = Set(snapshot.assets.map(\.id))
            selection = selection.filter { visibleIDs.contains($0) }
            cachedThumbnailCount = ThumbnailStore.shared.cachedThumbnailCount()
            quickLookFallbackCount = countQuickLookFallbacks(in: snapshot.assets)
            visualSearch.synchronize(catalog: catalog, libraryIDs: filter.libraryIDs)
            AppLog.breadcrumb("\(reason)：显示 \(snapshot.assets.count)/\(snapshot.total) 张 · \(breadcrumb)")
        } catch {
            AppLog.error("刷新失败：\(error.localizedDescription)")
            presentedError = error.localizedDescription
        }
    }

    private func countQuickLookFallbacks(in assets: [Asset]) -> Int {
        let hits = ThumbnailStore.shared.cachedHitCount(for: assets)
        return max(assets.count - hits, 0)
    }

    // MARK: - 位置反查补全

    /// 为缺国家/省/市且有坐标的素材补地点（调用方不等待；失败静默）。
    func enrichLocations(_ candidates: [Asset]? = nil, overwrite: Bool = false) {
        guard settings.reverseGeocodeEnabled else { return }
        let targets = (candidates ?? assets).filter { asset in
            guard let latitude = asset.latitude, let longitude = asset.longitude,
                  MapCoordinate.isValid(latitude: latitude, longitude: longitude) else { return false }
            func blank(_ value: String?) -> Bool {
                (value ?? "").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            }
            return blank(asset.country) || blank(asset.province) || blank(asset.city)
        }
        guard !targets.isEmpty else { return }
        Task { [weak self] in
            await self?.performEnrichment(targets, overwrite: overwrite)
        }
    }

    /// 按 100 米网格查地点，同补丁的素材合并一次写库，最后统一刷新。
    private func performEnrichment(_ targets: [Asset], overwrite: Bool) async {
        guard let catalog else { return }
        struct Group { var patch: AssetPatch; var ids: [String] }
        var groups: [String: Group] = [:]
        for asset in targets {
            guard let latitude = asset.latitude, let longitude = asset.longitude,
                  let info = await reverseGeocoder.place(latitude: latitude, longitude: longitude) else { continue }
            let patch = PlaceEnricher.patch(for: info,
                                            currentCountry: asset.country,
                                            currentProvince: asset.province,
                                            currentCity: asset.city,
                                            overwrite: overwrite)
            guard !patch.isEmpty else { continue }
            let key = Self.placeKey(patch)
            if groups[key] == nil { groups[key] = Group(patch: patch, ids: []) }
            groups[key]?.ids.append(asset.id)
        }
        guard !groups.isEmpty else { return }
        var updated = 0
        for group in groups.values {
            do {
                let expanded = try catalog.expandedIDs(for: group.ids)
                try catalog.update(patch: group.patch, ids: expanded)
                updated += group.ids.count
            } catch {
                AppLog.error("位置反查写库失败：\(error.localizedDescription)")
            }
        }
        guard updated > 0 else { return }
        AppLog.breadcrumb("位置反查补全：\(updated) 项")
        await reloadNow(reason: "位置反查补全")
    }

    private static func placeKey(_ patch: AssetPatch) -> String {
        func part(_ value: PatchValue<String>) -> String {
            switch value {
            case .unchanged: return ""
            case .clear: return "\u{0001}"
            case let .set(text): return text
            }
        }
        return [part(patch.country), part(patch.province), part(patch.city)].joined(separator: "\u{0002}")
    }

    // MARK: 侧栏

    private func applySidebarSelection() {
        var section = SidebarSection.all
        var collectionID: String?
        var mergeGroupID: String?
        switch sidebarSelection {
        case .section(let value): section = value
        case .collection(let id): collectionID = id
        case .mergeGroup(let id): mergeGroupID = id
        }
        // 只切换分类维度：目录作用域（libraryIDs）与其它筛选保持原样。
        filter = filter.switchingSidebar(to: section, collectionID: collectionID, mergeGroupID: mergeGroupID)
        expandedGroup = nil
        selection = []
        // 「音效素材」作为素材大类直接进入音效库视图；其它分类退回常规网格。
        let wantsSound = section == .audio
        showsSoundLibrary = wantsSound
        if wantsSound {
            showsTimeline = false
            showsMap = false
            showsVisualSearch = false
            searchMode = .text
        }
        AppLog.breadcrumb("切换侧栏：\(breadcrumb)")
    }

    func clearFilters() {
        filter = filter.clearingFilters
        selection = []
        showStatus("已清除筛选条件")
    }

    func removeFilterChip(_ apply: (inout AssetFilter) -> Void) {
        var next = filter
        apply(&next)
        filter = next
    }

    // MARK: 选择

    func handleTap(asset: Asset, modifiers: NSEvent.ModifierFlags) {
        if modifiers.contains(.command) {
            if selection.contains(asset.id) {
                selection.remove(asset.id)
            } else {
                selection.insert(asset.id)
            }
        } else if modifiers.contains(.shift), let anchor = primarySelection,
                  let anchorIndex = assets.firstIndex(where: { $0.id == anchor.id }),
                  let targetIndex = assets.firstIndex(where: { $0.id == asset.id }) {
            let range = anchorIndex < targetIndex ? anchorIndex...targetIndex : targetIndex...anchorIndex
            selection = Set(assets[range].map(\.id))
        } else {
            selection = [asset.id]
        }
        AppLog.breadcrumb("选中 \(selection.count) 项：\(asset.fileName)")
    }

    func selectAll() {
        selection = Set(assets.map(\.id))
        AppLog.breadcrumb("全选 \(selection.count) 项")
    }

    func clearSelection() {
        selection = []
    }

    func moveSelection(offset: Int) {
        guard !assets.isEmpty else { return }
        let currentIndex: Int
        if let first = selectedAssets.first, let index = assets.firstIndex(of: first) {
            currentIndex = index
        } else {
            currentIndex = offset > 0 ? -1 : assets.count
        }
        let nextIndex = min(max(currentIndex + offset, 0), assets.count - 1)
        selection = [assets[nextIndex].id]
    }

    #if DEBUG
    /// 验收钩子：连续快速地「关闭 → 取消关闭 → 关闭中重开 → 翻页 → 关闭 → 重开」，
    /// 验证预览状态机在任何时刻都不会卡死或残影。
    private func runPreviewStressTest() {
        Task { @MainActor [weak self] in
            guard let self else { return }
            @MainActor func report(_ tag: String) {
                let id = self.previewAssetID.map { String($0.prefix(8)) } ?? "nil"
                AppLog.breadcrumb("预览压力测试 \(tag)：previewID=\(id) closeReq=\(self.previewCloseRequested)")
            }
            try? await Task.sleep(nanoseconds: 900_000_000)
            report("A 初始打开")
            self.requestPreviewClose()
            try? await Task.sleep(nanoseconds: 70_000_000)
            self.requestPreviewClose()
            report("B 关闭途中取消")
            try? await Task.sleep(nanoseconds: 500_000_000)
            report("C 取消后 0.5s（应仍在预览）")
            self.forcePreviewClose()
            try? await Task.sleep(nanoseconds: 40_000_000)
            self.toggleQuickLook()
            report("D 关闭途中重开")
            try? await Task.sleep(nanoseconds: 500_000_000)
            report("E 重开后 0.5s（应仍在预览）")
            self.stepPreview(by: 1)
            report("F 翻页")
            self.forcePreviewClose()
            try? await Task.sleep(nanoseconds: 500_000_000)
            report("G 关闭后 0.5s（应为 nil）")
            self.toggleQuickLook()
            try? await Task.sleep(nanoseconds: 500_000_000)
            report("H 再次打开（应仍在预览）")
        }
    }
    #endif

    // MARK: 交互动作

    /// 自定义预览浮层（替代系统 QuickLook，带缩放/平移动画）。
    @Published var previewAssetID: String?
    /// 网格卡片在窗口坐标系里的位置（用于预览浮层「从图标长出来」的动画）。
    @Published var cardFrames: [String: CGRect] = [:]
    /// 本次打开预览时来源卡片的矩形；翻页时刷新，缺失时浮层退化为居中缩放。
    @Published var previewSourceRect: CGRect?
    /// 请求关闭预览：由浮层播完缩回动画后再真正关闭。
    @Published var previewCloseRequested = false

    func updateCardFrames(_ frames: [String: CGRect]) {
        guard frames != cardFrames else { return }
        cardFrames = frames
    }

    var previewAsset: Asset? {
        guard let previewAssetID else { return nil }
        return assets.first { $0.id == previewAssetID }
    }

    var previewPosition: (index: Int, total: Int)? {
        guard let previewAssetID,
              let index = assets.firstIndex(where: { $0.id == previewAssetID }) else { return nil }
        return (index + 1, assets.count)
    }

    func toggleQuickLook() {
        // 音效库/画面搜索页有自己的空格行为，不要弹出素材预览。
        guard !showsSoundLibrary, !showsVisualSearch else { return }
        if previewAssetID != nil {
            requestPreviewClose()
            return
        }
        let asset = primarySelection ?? assets.first
        guard let asset else {
            AppLog.breadcrumb("空格预览：当前没有可预览的素材")
            return
        }
        AppLog.breadcrumb("空格预览：\(asset.fileName)")
        previewCloseRequested = false
        previewSourceRect = cardFrames[asset.id]
        previewAssetID = asset.id
    }

    func stepPreview(by offset: Int) {
        guard let previewAssetID,
              let index = assets.firstIndex(where: { $0.id == previewAssetID }) else { return }
        let next = min(max(index + offset, 0), max(assets.count - 1, 0))
        // 关闭动画途中翻页 = 继续浏览，取消关闭请求。
        previewCloseRequested = false
        if let rect = cardFrames[assets[next].id] { previewSourceRect = rect }
        self.previewAssetID = assets[next].id
    }

    /// 空格 / 关闭按钮：切换关闭请求。关闭动画途中再按一次 = 取消关闭、恢复预览。
    func requestPreviewClose() {
        guard previewAssetID != nil else { return }
        previewCloseRequested.toggle()
    }

    /// Esc / 点击背景：总是请求关闭（关闭途中重复按不恢复）。
    func forcePreviewClose() {
        guard previewAssetID != nil else { return }
        if !previewCloseRequested {
            previewCloseRequested = true
        }
    }

    func closePreview() {
        guard previewAssetID != nil else { return }
        previewAssetID = nil
        previewSourceRect = nil
        previewCloseRequested = false
    }

    func openSelectionInDefaultApp() {
        let urls = selectedAssets.map(\.fileURL)
        guard !urls.isEmpty else { return }
        for url in urls {
            NSWorkspace.shared.open(url)
        }
        AppLog.breadcrumb("用默认应用打开 \(urls.count) 项")
        showStatus("已交给默认应用打开 \(urls.count) 个文件")
    }

    func revealSelection() {
        let urls = selectedAssets.map(\.fileURL)
        guard !urls.isEmpty else { return }
        NSWorkspace.shared.activateFileViewerSelecting(urls)
        AppLog.breadcrumb("在 Finder 中显示 \(urls.count) 项")
    }

    func deleteSelection() {
        guard let catalog else { return }
        let ids = selectedAssets.map(\.id)
        guard !ids.isEmpty else { return }
        let alert = NSAlert()
        alert.messageText = "把 \(ids.count) 个素材移到废纸篓？"
        let totalBytes = selectedAssets.reduce(Int64(0)) { $0 + $1.sizeBytes }
        let sizeText = ByteCountFormatter.string(fromByteCount: totalBytes, countStyle: .file)
        alert.informativeText = "共 \(sizeText)。原文件会进入废纸篓（可还原），并从 catalog.db 中移除记录。"
        alert.addButton(withTitle: "移到废纸篓")
        alert.addButton(withTitle: "取消")
        alert.alertStyle = .warning
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        Task {
            do {
                let expanded = try catalog.expandedIDs(for: ids)
                let urls = selectedAssets.map(\.fileURL)
                try await Self.recycleFiles(urls)
                try catalog.delete(ids: expanded)
                AppLog.breadcrumb("移到废纸篓：\(ids.count) 项（含合并组成员 \(expanded.count) 条记录）")
                showStatus("已移到废纸篓 \(ids.count) 项")
                selection = []
                await reloadNow(reason: "删除素材")
            } catch {
                AppLog.error("删除失败：\(error.localizedDescription)")
                presentedError = error.localizedDescription
            }
        }
    }

    /// P1：清理全部废片——`is_pick = 0` 的素材整批移到废纸篓（可还原），并从 catalog.db 删除记录。
    func deleteRejects() {
        guard let catalog else { return }
        var filter = AssetFilter()
        filter.pick = 0
        let rejected: [Asset]
        do {
            // includeGroupMembers：合并组成员也一起回收，避免留下孤儿文件与记录。
            rejected = try catalog.loadAssets(filter: filter, sort: sort, limit: 50_000, includeGroupMembers: true)
        } catch {
            AppLog.error("读取废片失败：\(error.localizedDescription)")
            presentedError = error.localizedDescription
            return
        }
        guard !rejected.isEmpty else {
            showStatus("没有需要清理的废片")
            return
        }
        let ids = rejected.map(\.id)
        let totalBytes = rejected.reduce(Int64(0)) { $0 + $1.sizeBytes }
        let sizeText = ByteCountFormatter.string(fromByteCount: totalBytes, countStyle: .file)
        let alert = NSAlert()
        alert.messageText = "把 \(rejected.count) 个废片移到废纸篓？"
        alert.informativeText = "共 \(sizeText)。原文件会进入废纸篓（可还原），并从 catalog.db 中移除记录。此操作可以撤销：从废纸篓拖回后重新扫描导入即可。"
        alert.addButton(withTitle: "移到废纸篓")
        alert.addButton(withTitle: "取消")
        alert.alertStyle = .warning
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        Task {
            do {
                let expanded = try catalog.expandedIDs(for: ids)
                try await Self.recycleFiles(rejected.map(\.fileURL))
                try catalog.delete(ids: expanded)
                AppLog.breadcrumb("清理废片：\(rejected.count) 项（含合并组成员 \(expanded.count) 条记录）")
                showStatus("已清理废片 \(rejected.count) 项")
                selection.subtract(Set(ids))
                await reloadNow(reason: "清理废片")
            } catch {
                AppLog.error("清理废片失败：\(error.localizedDescription)")
                presentedError = error.localizedDescription
            }
        }
    }

    private static func recycleFiles(_ urls: [URL]) async throws {
        guard !urls.isEmpty else { return }
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            NSWorkspace.shared.recycle(urls) { _, error in
                if let error {
                    continuation.resume(throwing: error)
                } else {
                    continuation.resume()
                }
            }
        }
    }

    // MARK: 编辑

    func update(_ patch: AssetPatch, ids: [String]) {
        guard let catalog, !ids.isEmpty else { return }
        Task {
            do {
                let expanded = try catalog.expandedIDs(for: ids)
                try catalog.update(patch: patch, ids: expanded)
                AppLog.breadcrumb("修改 \(ids.count) 项（含合并组成员共 \(expanded.count) 条记录）")
                showStatus("已更新 \(ids.count) 项")
                await reloadNow(reason: "编辑素材")
                if !patch.latitude.isUnchanged || !patch.longitude.isUnchanged {
                    let moved = assets.filter { expanded.contains($0.id) }
                    enrichLocations(moved, overwrite: true)
                }
            } catch {
                AppLog.error("修改失败：\(error.localizedDescription)")
                presentedError = error.localizedDescription
            }
        }
    }

    func submitBatchEdit(_ patch: AssetPatch) {
        let ids = selectedAssets.map(\.id)
        update(patch, ids: ids)
        isBatchEditorPresented = false
    }

    func setRating(_ rating: Int) {
        var patch = AssetPatch()
        patch.rating = rating
        update(patch, ids: selectedAssets.map(\.id))
    }

    /// 设置色标（nil 表示清除）。对齐 Windows 右键「颜色标签」与 6–9 快捷键。
    func setColorLabel(_ label: String?) {
        var patch = AssetPatch()
        patch.colorLabel = label.map { PatchValue.set($0) } ?? .clear
        update(patch, ids: selection.isEmpty ? [] : Array(selection))
    }

    /// 设置影调（对齐 Windows 检视面板「影调」单选）。
    func setTone(_ tone: String?) {
        var patch = AssetPatch()
        patch.tone = tone.map { PatchValue.set($0) } ?? .clear
        update(patch, ids: selection.isEmpty ? [] : Array(selection))
    }

    /// 在画廊中打开当前选中项（Windows 双击卡片的行为）。
    func openSelectionInGallery() {
        guard let asset = primarySelection ?? selectedAssets.first else { return }
        openGallery(asset)
    }

    func setPick(_ value: Int?) {
        var patch = AssetPatch()
        patch.isPick = value.map { .set($0) } ?? .clear
        update(patch, ids: selectedAssets.map(\.id))
    }

    func writeXMP() {
        let targets = selectedAssets
        guard !targets.isEmpty else { return }
        Task {
            do {
                let written = try XMPWriter.write(for: targets)
                AppLog.breadcrumb("写入 XMP 侧车 \(written.count) 个")
                showStatus("已写入 \(written.count) 个 XMP 侧车文件")
            } catch {
                AppLog.error("写入 XMP 失败：\(error.localizedDescription)")
                presentedError = error.localizedDescription
            }
        }
    }

    // MARK: 配对导出

    /// 把当前选中的素材（含配对的 RAW/JPG 伴生文件）复制到用户选择的文件夹。
    // MARK: - 设置与图片数据导入导出（跨平台，macOS 与 Windows 通用格式）

    /// 导出当前应用设置 + 图片数据设置（评分/色标/选用/地点/主题/影调/关键词/标题/调色状态）
    /// 与合集归属，写成与 Windows 版通用的 JSON 文件。
    func exportSettingsExchange() {
        guard let catalog else { showStatus("先打开一个素材库"); return }
        let panel = NSSavePanel()
        panel.title = "导出设置与图片数据"
        panel.allowedContentTypes = [.json]
        panel.nameFieldStringValue = "\(ExchangeFormat.defaultFileNamePrefix)-\(Self.exchangeTimestamp()).json"
        panel.prompt = "导出"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            let document = try makeExchangeDocument(catalog: catalog)
            let data = try SettingsExchange.encode(document)
            try data.write(to: url, options: .atomic)
            let message = "已导出：设置 + \(document.assets.count) 条图片数据 + \(document.collections.count) 个合集"
            showStatus(message)
            AppLog.breadcrumb("导出设置与图片数据：\(message) → \(url.path)")
        } catch {
            presentedError = error.localizedDescription
            AppLog.error("导出设置与图片数据失败：\(error.localizedDescription)")
        }
    }

    private func makeExchangeDocument(catalog: Catalog) throws -> ExchangeDocument {
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev"
        return try SettingsExchange.exportDocument(catalog: catalog,
                                                   appVersion: version,
                                                   settings: SettingsExchange.snapshot(from: settings))
    }

    /// 从跨平台 JSON 文件导入设置与图片数据（可选择只填空字段或覆盖已有值）。
    func importSettingsExchange() {
        guard let catalog else { showStatus("先打开一个素材库"); return }
        let panel = NSOpenPanel()
        panel.title = "导入设置与图片数据"
        panel.allowedContentTypes = [.json]
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.prompt = "导入"
        guard panel.runModal() == .OK, let url = panel.url else { return }

        do {
            let data = try Data(contentsOf: url)
            let document = try SettingsExchange.decode(data)
            let plan = SettingsExchange.plan(document: document, assets: try catalog.loadAssets(limit: 200_000))

            let alert = NSAlert()
            alert.messageText = "导入设置与图片数据？"
            var lines: [String] = []
            lines.append("来源：\(document.app.name) \(document.app.version)（\(document.app.platform)） · \(document.app.exportedAt)")
            lines.append("可匹配素材 \(plan.matchedCount) 条，未匹配 \(plan.unmatchedCount) 条，合集 \(plan.collections.count) 个。")
            lines.append(plan.settings.isEmpty ? "文件中不含应用设置。" : "文件包含应用设置（外观/密度/排序/面板/RAW 折叠）。")
            lines.append("只导入图片数据与设置，不移动任何图片文件；密钥类设置不会包含在交换文件中。")
            alert.informativeText = lines.joined(separator: "\n")
            alert.addButton(withTitle: "导入（只填空字段）")
            alert.addButton(withTitle: "导入（覆盖已有值）")
            alert.addButton(withTitle: "取消")
            let response = alert.runModal()
            guard response == .alertFirstButtonReturn || response == .alertSecondButtonReturn else { return }
            let mode: ExchangeMergeMode = response == .alertFirstButtonReturn ? .fillEmpty : .overwrite

            isExchangeRunning = true
            defer { isExchangeRunning = false }
            var summary = try SettingsExchange.apply(plan: plan, mode: mode, catalog: catalog)
            summary.settingsApplied = SettingsExchange.apply(settings: plan.settings, to: settings)
            Task { await reloadNow(reason: "导入设置与图片数据") }
            showStatus("导入完成：\(summary.descriptionText)")
            AppLog.breadcrumb("导入设置与图片数据：\(summary.descriptionText) ← \(url.lastPathComponent)")
        } catch {
            presentedError = error.localizedDescription
            AppLog.error("导入设置与图片数据失败：\(error.localizedDescription)")
        }
    }

    private static func exchangeTimestamp() -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyyMMdd-HHmmss"
        return formatter.string(from: Date())
    }

    /// 备份当前素材库（catalog.db + 缩略图）到用户选择的目录。
    func backupLibrary() {
        guard let dataDirectory, catalog != nil else {
            showStatus("先打开一个素材库")
            return
        }
        let panel = NSOpenPanel()
        panel.title = "选择备份保存位置"
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.prompt = "备份到此"
        guard panel.runModal() == .OK, let destination = panel.url else { return }
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev"
        showStatus("正在备份素材库…")
        Task {
            do {
                let summary = try await Task.detached(priority: .userInitiated) {
                    try LibraryBackup.create(from: dataDirectory, destination: destination, appVersion: version)
                }.value
                showStatus("备份完成：\(summary.descriptionText)")
                AppLog.breadcrumb("备份素材库：\(summary.descriptionText) → \(summary.destination.path)")
                NSWorkspace.shared.activateFileViewerSelecting([summary.destination])
            } catch {
                presentedError = error.localizedDescription
                AppLog.error("备份素材库失败：\(error.localizedDescription)")
            }
        }
    }

    /// 从备份目录恢复素材库（替换 catalog.db + 缩略图）。
    func restoreLibrary() {
        guard let dataDirectory else {
            showStatus("先打开一个素材库")
            return
        }
        let panel = NSOpenPanel()
        panel.title = "选择 STJMediaViewer-Backup-* 备份目录"
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.prompt = "恢复"
        guard panel.runModal() == .OK, let backup = panel.url else { return }
        let alert = NSAlert()
        alert.messageText = "用备份替换当前素材库？"
        alert.informativeText = "当前 catalog.db 会改名保留（catalog.db.restore-时间戳），缩略图缓存会被备份覆盖。"
        alert.addButton(withTitle: "恢复")
        alert.addButton(withTitle: "取消")
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        showStatus("正在恢复素材库…")
        Task {
            do {
                let summary = try await Task.detached(priority: .userInitiated) {
                    try LibraryBackup.restore(from: backup, to: dataDirectory)
                }.value
                showStatus("恢复完成：\(summary.descriptionText)")
                AppLog.breadcrumb("恢复素材库：\(summary.descriptionText)")
                await open(directory: dataDirectory)
            } catch {
                presentedError = error.localizedDescription
                AppLog.error("恢复素材库失败：\(error.localizedDescription)")
            }
        }
    }

    /// 导出选中素材的带水印 JPEG（导出到用户选择目录）。
    func exportWatermarkedSelection() {
        guard !selectedAssets.isEmpty else {
            showStatus("先选择要导出的素材")
            return
        }
        let style = settings.watermarkStyle
        guard style.isEnabled else {
            showStatus("请先在设置 → 媒体库中填写水印文字")
            return
        }
        let panel = NSOpenPanel()
        panel.title = "选择水印导出目录"
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.prompt = "导出"
        guard panel.runModal() == .OK, let directory = panel.url else { return }
        let assets = selectedAssets
        AppLog.breadcrumb("导出带水印：\(assets.count) 个素材 → \(directory.path)")
        Task {
            do {
                let summary = try await Task.detached(priority: .userInitiated) {
                    try Watermarker.export(assets: assets, to: directory, style: style)
                }.value
                showStatus("水印导出：\(summary.descriptionText)")
                AppLog.breadcrumb("水印导出完成：\(summary.descriptionText) → \(summary.directory.path)")
                if !summary.failures.isEmpty {
                    presentedError = summary.failures.joined(separator: "\n")
                }
                NSWorkspace.shared.open(directory)
            } catch {
                presentedError = error.localizedDescription
                AppLog.error("水印导出失败：\(error.localizedDescription)")
            }
        }
    }

    func exportPairs() {
        let targets = selectedAssets
        guard !targets.isEmpty else { return }
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = "导出到此处"
        panel.message = "选择导出目标文件夹（会一并复制配对的 JPG / RAW 文件）"
        guard panel.runModal() == .OK, let directory = panel.url else { return }

        var pairs: [ExportPair] = []
        for asset in targets {
            let pair = PairExporter.plan(for: asset)
            if !pair.isEmpty { pairs.append(pair) }
        }
        guard !pairs.isEmpty else {
            showStatus("选中的素材没有可导出的文件")
            return
        }
        Task {
            do {
                let written = try PairExporter.copy(pairs, to: directory)
                AppLog.breadcrumb("导出配对：\(written.count) 个文件 → \(directory.path)")
                showStatus("已导出 \(written.count) 个文件到 \(directory.lastPathComponent)")
            } catch {
                AppLog.error("导出配对失败：\(error.localizedDescription)")
                presentedError = error.localizedDescription
            }
        }
    }

    // MARK: 合集

    func createCollection() {
        guard let catalog else { return }
        let alert = NSAlert()
        alert.messageText = "新建合集"
        alert.informativeText = "合集用于把跨目录的素材组织在一起。"
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 260, height: 24))
        field.placeholderString = "合集名称"
        alert.accessoryView = field
        alert.addButton(withTitle: "创建")
        alert.addButton(withTitle: "取消")
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        let name = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        do {
            let id = try catalog.createCollection(name: name)
            AppLog.breadcrumb("新建合集：\(name)")
            sidebarSelection = .collection(id)
            showStatus("已创建合集“\(name)”")
        } catch {
            AppLog.error("新建合集失败：\(error.localizedDescription)")
            presentedError = error.localizedDescription
        }
    }

    func addSelectionToCollection(_ collectionID: String) {
        guard let catalog else { return }
        let ids = selectedAssets.map(\.id)
        guard !ids.isEmpty else { return }
        Task {
            do {
                let expanded = try catalog.expandedIDs(for: ids)
                try catalog.addToCollection(collectionID: collectionID, assetIDs: expanded)
                AppLog.breadcrumb("加入合集 \(collectionID)：\(ids.count) 项（含组成员 \(expanded.count) 条）")
                showStatus("已把 \(ids.count) 项加入合集")
                await reloadNow(reason: "加入合集")
            } catch {
                AppLog.error("加入合集失败：\(error.localizedDescription)")
                presentedError = error.localizedDescription
            }
        }
    }

    func removeSelectionFromCollection() {
        guard let catalog, case .collection(let collectionID) = sidebarSelection else { return }
        let ids = selectedAssets.map(\.id)
        Task {
            do {
                try catalog.removeFromCollection(collectionID: collectionID, assetIDs: ids)
                AppLog.breadcrumb("移出合集 \(collectionID)：\(ids.count) 项")
                showStatus("已移出合集 \(ids.count) 项")
                await reloadNow(reason: "移出合集")
            } catch {
                AppLog.error("移出合集失败：\(error.localizedDescription)")
                presentedError = error.localizedDescription
            }
        }
    }

    func renameCollection(_ collection: AssetCollection) {
        guard let catalog else { return }
        let alert = NSAlert()
        alert.messageText = "重命名合集"
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 260, height: 24))
        field.stringValue = collection.name
        alert.accessoryView = field
        alert.addButton(withTitle: "保存")
        alert.addButton(withTitle: "取消")
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        do {
            try catalog.renameCollection(id: collection.id, name: field.stringValue)
            showStatus("合集已重命名")
            Task { await reloadNow(reason: "重命名合集") }
        } catch {
            presentedError = error.localizedDescription
        }
    }

    func deleteCollection(_ collection: AssetCollection) {
        guard let catalog else { return }
        let alert = NSAlert()
        alert.messageText = "删除合集“\(collection.name)”？"
        alert.informativeText = "只删除合集及其成员关系，不会删除素材文件。"
        alert.addButton(withTitle: "删除")
        alert.addButton(withTitle: "取消")
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        do {
            try catalog.deleteCollection(id: collection.id)
            if case .collection(let id) = sidebarSelection, id == collection.id {
                sidebarSelection = .section(.all)
            }
            Task { await reloadNow(reason: "删除合集") }
        } catch {
            presentedError = error.localizedDescription
        }
    }

    // MARK: 合并组

    func toggleGroupExpansion(_ group: MergeGroup) {
        if expandedGroup?.id == group.id {
            expandedGroup = nil
        } else {
            expandedGroup = group
        }
    }

    // MARK: 拖拽

    // MARK: 画廊

    func openGallery(_ asset: Asset? = nil) {
        guard let target = asset ?? primarySelection else {
            showStatus("请先选择一条素材再打开画廊")
            return
        }
        selection = [target.id]
        galleryAssetID = target.id
        AppLog.breadcrumb("打开画廊：\(target.fileName)")
    }

    func closeGallery() {
        guard galleryAssetID != nil else { return }
        galleryAssetID = nil
        AppLog.breadcrumb("关闭画廊")
    }

    /// 在画廊中向前后翻页（delta = ±1），到头即停。
    func stepGallery(by delta: Int) {
        guard let current = galleryAssetID,
              let index = assets.firstIndex(where: { $0.id == current }) else { return }
        let next = min(max(index + delta, 0), max(assets.count - 1, 0))
        let asset = assets[next]
        galleryAssetID = asset.id
        selection = [asset.id]
    }

    /// 显示偏好（例如 RAW+JPG 折叠）变化后重新加载列表。
    func reloadForPreferenceChange() {
        scheduleReload(reason: "显示偏好变化")
    }

    /// 本次拖拽要带上的文件 URL（拖选中项之一 → 整批；拖未选中 → 只拖它）。
    func dragURLs(for asset: Asset) -> [URL] {
        let ids = DragPayload.assetIDs(dragging: asset.id, selection: selection)
        let byID = Dictionary(uniqueKeysWithValues: assets.map { ($0.id, $0) })
        let urls = ids.compactMap { byID[$0]?.fileURL }.filter { FileManager.default.fileExists(atPath: $0.path) }
        return urls.isEmpty ? [asset.fileURL] : urls
    }

    // MARK: 提示

    /// 复制所选素材的完整路径（每行一个），与 Windows 版右键行为一致。
    func copySelectionPaths() {
        let paths = selectedAssets.map { $0.fileURL.path }
        guard !paths.isEmpty else { return }
        let board = NSPasteboard.general
        board.clearContents()
        board.setString(paths.joined(separator: "\n"), forType: .string)
        showStatus(paths.count == 1 ? "已复制路径" : "已复制 \(paths.count) 个路径")
    }

    /// 复制所选素材的文件名（每行一个）。
    func copySelectionFileNames() {
        let names = selectedAssets.map { $0.fileName }
        guard !names.isEmpty else { return }
        let board = NSPasteboard.general
        board.clearContents()
        board.setString(names.joined(separator: "\n"), forType: .string)
        showStatus(names.count == 1 ? "已复制文件名" : "已复制 \(names.count) 个文件名")
    }

    // MARK: 检查更新

    /// 当前应用版本（Info.plist 里的 CFBundleShortVersionString）。
    var currentVersion: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0.0"
    }

    /// 检查更新。`interactive` 为 false 时静默失败（启动自动检查用）。
    func checkForUpdates(interactive: Bool = true) {
        guard !isCheckingUpdate else { return }
        isCheckingUpdate = true
        updateCheckMessage = interactive ? "正在检查更新…" : nil
        Task { [weak self] in
            guard let self else { return }
            defer { Task { @MainActor in self.isCheckingUpdate = false } }
            do {
                let version = self.currentVersion
                let update = try await UpdateChecker.check(current: version)
                await MainActor.run {
                    self.availableUpdate = update
                    if let update {
                        self.updateCheckMessage = nil
                        if interactive {
                            self.showStatus("发现新版本 \(update.version)，可在发行版页面下载")
                        }
                        AppLog.info("检查更新：当前 \(version)，最新 \(update.version)")
                    } else {
                        self.updateCheckMessage = "已是最新版本（\(version)）"
                        if interactive { self.showStatus("已是最新版本（\(version)）") }
                    }
                    UserDefaults.standard.set(Date().timeIntervalSince1970, forKey: "lastUpdateCheckAt")
                }
            } catch {
                await MainActor.run {
                    self.updateCheckMessage = interactive ? "检查失败：\(error.localizedDescription)" : nil
                    if interactive {
                        self.showStatus("检查更新失败：\(error.localizedDescription)")
                    }
                    AppLog.error("检查更新失败：\(error.localizedDescription)")
                }
            }
        }
    }

    /// 打开发行版页面，让用户下载新版 dmg。
    func openUpdatePage() {
        let url = availableUpdate?.releaseURL
            ?? URL(string: "https://gitcode.com/\(UpdateChecker.repository)/releases")!
        NSWorkspace.shared.open(url)
    }

    /// 启动时每天自动检查一次（不打扰：仅在发现新版时提示）。
    func autoCheckUpdatesIfNeeded() {
        let last = UserDefaults.standard.double(forKey: "lastUpdateCheckAt")
        let day: TimeInterval = 24 * 60 * 60
        guard Date().timeIntervalSince1970 - last > day else { return }
        checkForUpdates(interactive: false)
    }

    // MARK: 云同步（WebDAV）

    /// 上传所选素材（含同目录 XMP 边车）到 WebDAV；未配置时提示去设置。
    func uploadSelectionToWebDAV() {
        guard !selectedAssets.isEmpty else {
            showStatus("先在网格里选择要上传的素材")
            return
        }
        guard !isCloudSyncing else { return }
        guard let credentials = SettingsStore.shared.webdavCredentials() else {
            showStatus("请先在「设置 → 云同步」填写 WebDAV 地址、用户名与密码")
            AppLog.error("云同步未配置：缺少 WebDAV 地址或口令")
            return
        }
        let layout = SettingsStore.shared.cloudLayout
        let (items, skipped) = CloudSync.plan(assets: selectedAssets, layout: layout)
        guard !items.isEmpty else {
            showStatus("所选素材的文件都不存在")
            return
        }

        isCloudSyncing = true
        cloudSyncProgress = CloudSyncProgress(completed: 0, total: items.count,
                                              currentItem: "", bytesUploaded: 0, failed: 0)
        AppLog.network(method: "PUT", url: credentials.endpoint.absoluteString,
                       status: nil, bytes: 0, milliseconds: 0,
                       note: "开始上传 \(items.count) 个文件（布局：\(layout.title)）")
        cloudSyncTask = Task { [weak self] in
            var throttle: Duration = .zero
            #if DEBUG
            let ms = UserDefaults.standard.integer(forKey: "cloudSyncThrottleMS")
            if ms > 0 { throttle = .milliseconds(ms) }
            #endif
            let result = await CloudSync.upload(items: items, credentials: credentials,
                                                progress: { progress in
                Task { @MainActor [weak self] in
                    self?.cloudSyncProgress = progress
                }
            }, interItemDelay: throttle)
            await MainActor.run { [weak self] in
                guard let self else { return }
                self.isCloudSyncing = false
                self.cloudSyncProgress = nil
                self.cloudSyncSummary = result.summaryText
                if !result.failed.isEmpty, let first = result.failed.first {
                    self.presentedError = "部分素材上传失败：\(first.name) — \(first.message)"
                }
                if !skipped.isEmpty {
                    AppLog.error("云同步跳过 \(skipped.count) 个不存在的文件：\(skipped.prefix(3).joined(separator: ", "))")
                }
                self.logSyncResult(result, layout: layout)
                self.showStatus(result.summaryText)
            }
        }
    }

    private func logSyncResult(_ result: CloudSyncResult, layout: CloudLayout) {
        AppLog.breadcrumb("云同步：\(result.summaryText)（布局 \(layout.title)，耗时 \(String(format: "%.1f", result.duration))s）")
        AppLog.network(method: "PUT", url: SettingsStore.shared.webdavEndpoint,
                       status: result.failed.isEmpty ? 200 : 500,
                       bytes: Int(result.bytesUploaded), milliseconds: Int(result.duration * 1000),
                       note: "上传 \(result.uploaded.count) 项，失败 \(result.failed.count) 项")
    }

    func cancelCloudSync() {
        cloudSyncTask?.cancel()
        cloudSyncTask = nil
        isCloudSyncing = false
        cloudSyncProgress = nil
        showStatus("已取消云同步（已完成的部分保留在云端）")
        AppLog.breadcrumb("云同步：用户取消")
    }


    // MARK: - 云相册（WebDAV）

    /// 打开云相册：远端浏览 + 预览 + 导入 + 上传，替代原先分散的「上传」与「浏览云端」两个入口。
    /// 打开音效库（当前素材库里的音频素材，支持试听）。
    func presentSoundLibrary() {
        AudioPreviewPlayer.shared.stop()
        showsSoundLibrary = true
        showsTimeline = false
        showsMap = false
        showsVisualSearch = false
    }

    // MARK: - 以图搜图

    /// 打开以图搜图页面（互斥于时间线/地图/音效库）。
    func presentVisualSearch() {
        AudioPreviewPlayer.shared.stop()
        showsVisualSearch = true
        showsTimeline = false
        showsMap = false
        showsSoundLibrary = false
    }

    func toggleVisualSearch() {
        if showsVisualSearch {
            showsVisualSearch = false
            searchMode = .text
        } else {
            presentVisualSearch()
            searchMode = .visual
        }
    }

    func toggleSoundLibrary() {
        if showsSoundLibrary {
            showsSoundLibrary = false
            AudioPreviewPlayer.shared.stop()
        } else {
            presentSoundLibrary()
        }
    }

    func presentCloudAlbum() {
        guard SettingsStore.shared.webdavCredentials() != nil else {
            presentedError = "请先在设置 → 云同步里填写 WebDAV 地址与账号口令"
            return
        }
        isCloudAlbumPresented = true
        AppLog.breadcrumb("打开云相册")
    }

    /// 设置页「测试连接」：跑连接→鉴权→列目录→上传探针→核验→清理。
    func runWebDAVDiagnostics() async -> [DiagnosticStep] {
        guard let credentials = SettingsStore.shared.webdavCredentials() else {
            let step = DiagnosticStep(id: 0, title: "配置", detail: "请先填写 WebDAV 地址与口令", succeeded: false)
            cloudDiagnostics = [step]
            return [step]
        }
        let steps = await WebDAVDiagnostics.run(credentials: credentials)
        cloudDiagnostics = steps
        for step in steps {
            AppLog.breadcrumb("WebDAV 诊断：\(step.title) — \(step.succeeded ? "OK" : "失败") \(step.detail)")
        }
        return steps
    }

    func showStatus(_ message: String) {
        statusMessage = message
        statusTask?.cancel()
        statusTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 9_000_000_000)
            guard !Task.isCancelled else { return }
            self?.statusMessage = nil
        }
    }

    // MARK: 重复项检测

    /// 扫描当前素材库里的疑似重复（先按大小/尺寸/时长聚类，再按文件头哈希确认）。
    func findDuplicates() {
        guard let catalog, !isDuplicateScanning else { return }
        isDuplicateScanning = true
        AppLog.breadcrumb("查找重复项：开始扫描")
        Task {
            do {
                let all = try catalog.loadAssets(limit: 200_000)
                let groups = await Task.detached(priority: .userInitiated) {
                    DuplicateFinder.find(in: all, verifyContent: true)
                }.value
                duplicateGroups = groups
                isDuplicateSheetPresented = true
                let wasted = groups.reduce(Int64(0)) { $0 + $1.wastedBytes }
                AppLog.breadcrumb("查找重复项：\(groups.count) 组，可回收 \(ByteCountFormatter.string(fromByteCount: wasted, countStyle: .file))")
                showStatus(groups.isEmpty
                    ? "没有发现重复素材"
                    : "发现 \(groups.count) 组重复，可回收 \(ByteCountFormatter.string(fromByteCount: wasted, countStyle: .file))")
            } catch {
                AppLog.error("查找重复项失败：\(error.localizedDescription)")
                presentedError = error.localizedDescription
            }
            isDuplicateScanning = false
        }
    }

    func selectDuplicateGroup(_ group: DuplicateGroup) {
        selection = Set(group.assets.map(\.id))
        isDuplicateSheetPresented = false
    }

    // MARK: 整理动作

    /// 选择目标目录并填写重命名模板后执行复制/移动。
    func organizeSelection(mode: OrganizeMode) {
        guard catalog != nil, !selectedAssets.isEmpty, !isOrganizing else { return }
        let targets = selectedAssets
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.prompt = "选择目标目录"
        panel.message = "\(mode.title) \(targets.count) 个素材到："
        guard panel.runModal() == .OK, let destination = panel.url else { return }

        let field = NSTextField(string: "{date}/{original}")
        field.frame = NSRect(x: 0, y: 0, width: 320, height: 24)
        let alert = NSAlert()
        alert.messageText = "重命名模板（\(mode.title)）"
        alert.informativeText = "可用占位符：{original} {name} {ext} {date} {year} {month} {day} {place} {city} {country} {device} {rating} {theme}；用 / 分目录。重名自动加序号。"
        alert.accessoryView = field
        alert.addButton(withTitle: "开始")
        alert.addButton(withTitle: "取消")
        guard alert.runModal() == .alertFirstButtonReturn else { return }

        let template = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        runOrganize(assets: targets, mode: mode, destination: destination,
                    template: template.isEmpty ? "{original}" : template)
    }

    func runOrganize(assets targets: [Asset], mode: OrganizeMode, destination: URL, template: String) {
        guard let catalog, !targets.isEmpty, !isOrganizing else { return }
        isOrganizing = true
        let rules = OrganizeRules(template: template, conflictPolicy: .autoRename)
        let root = dataDirectory
        Task {
            let summary = await Task.detached(priority: .userInitiated) {
                Organizer.perform(assets: targets, to: destination, mode: mode, rules: rules)
            }.value
            if mode == .move, !summary.relocated.isEmpty {
                do {
                    try catalog.updateLocations(summary.relocated, relativeTo: root)
                } catch {
                    AppLog.error("整理后回写数据库失败：\(error.localizedDescription)")
                    presentedError = error.localizedDescription
                }
            }
            organizeSummary = summary.descriptionText
            AppLog.breadcrumb("整理：\(summary.descriptionText) → \(destination.path)")
            if let first = summary.failures.first {
                presentedError = "部分文件整理失败：\(first.message)"
            }
            showStatus(summary.descriptionText)
            isOrganizing = false
            if mode == .move {
                await reloadNow(reason: "整理素材")
            }
        }
    }

    /// 找回未转移的 XMP：选择目录后，把孤立 `.xmp` 按模糊匹配改名为对应素材的边车。
    /// 与 Windows 版「XmpRepairService」对应；改名不触碰素材内容，目标已存在时保持原样。
    func repairXMPInFolder() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = "选择要修复的目录"
        panel.message = "在该目录（含子目录）里找回未跟随素材改名的 .xmp 边车"
        guard panel.runModal() == .OK, let folder = panel.url else { return }
        Task {
            let report = await Task.detached(priority: .userInitiated) {
                XMPRepairService.repair(inDirectory: folder)
            }.value
            AppLog.breadcrumb("找回 XMP：\(report.machineSummary) → \(folder.path)")
            for failure in report.failures { AppLog.error("找回 XMP：\(failure)") }
            showStatus("XMP 找回：改名 \(report.renamed) 个 · 已配对 \(report.alreadyThere) 个 · 未匹配 \(report.unmatched) 个")
            if let first = report.failures.first {
                presentedError = "部分 XMP 改名失败：\(first)"
            }
            if report.renamed > 0 {
                // 边车改名后，GPS 等字段要等下次扫描才会合并进素材；先刷新列表让用户看到结果。
                await reloadNow(reason: "找回未转移的 XMP")
            }
        }
    }

    /// 手动配对 RAW+JPG（对照 Windows `LibraryPage.PairRawJpgAsync`）：
    /// 把选中 RAW（连同 `.xmp` 等边车）改成选中 JPG 的基名，回写 catalog 路径后重扫所在库。
    /// 目标已存在时按 ` (1)` 加序号；找不到同目录 JPG/RAW 时只提示、不改文件。
    func pairSelectedRawJPG() {
        guard let catalog else {
            showStatus("先打开一个素材库")
            return
        }
        guard !isOrganizing else { return }
        let targets = selectedAssets
        guard !targets.isEmpty else {
            showStatus("先在网格里选中 JPG 与 RAW")
            return
        }
        guard !RawPairing.jpegAssets(in: targets).isEmpty else {
            showStatus("手动配对需要一个 JPG/普通图片作为主文件")
            return
        }
        let raws = targets.filter { RawPairing.isRaw($0) }
        guard !raws.isEmpty else {
            showStatus("请同时选中与 JPG 同目录的 RAW 文件")
            return
        }

        isOrganizing = true
        let root = dataDirectory
        let databaseURL = catalog.databaseURL
        let cacheRoot = (dataDirectory ?? WorkspacePaths.directory)
            .appendingPathComponent("Cache/thumbs", isDirectory: true)
        var libraryRoots: [URL] = []
        for library in (try? catalog.libraries()) ?? [] where raws.contains(where: { $0.libraryID == library.id }) {
            let url = URL(fileURLWithPath: library.rootPath)
            if !libraryRoots.contains(url) { libraryRoots.append(url) }
        }

        Task {
            let report = await Task.detached(priority: .userInitiated) {
                RawPairing.pair(jpgs: RawPairing.jpegAssets(in: targets), raws: raws)
            }.value
            AppLog.breadcrumb("配对 RAW+JPG：\(report.machineSummary)")
            for issue in report.issues { AppLog.error("配对 RAW+JPG：\(issue)") }

            if !report.relocated.isEmpty {
                do {
                    try catalog.updateLocations(report.relocated, relativeTo: root)
                } catch {
                    AppLog.error("配对 RAW+JPG 后回写数据库失败：\(error.localizedDescription)")
                    presentedError = error.localizedDescription
                }
            }
            if let first = report.issues.first {
                presentedError = "配对 RAW+JPG：\(first)"
            }

            // 与 Windows 一致：改名后重扫所在库，刷新文件名、RAW+JPG 角标与边车字段。
            if report.renamed > 0 {
                for libraryRoot in libraryRoots {
                    do {
                        _ = try await Task.detached(priority: .utility) {
                            try Importer.importFolder(libraryRoot,
                                                      databaseURL: databaseURL,
                                                      cacheDirectory: cacheRoot,
                                                      libraryName: libraryRoot.lastPathComponent)
                        }.value
                    } catch {
                        AppLog.error("配对 RAW+JPG 后重扫失败：\(libraryRoot.path) — \(error.localizedDescription)")
                    }
                }
            }

            showStatus(report.descriptionText)
            isOrganizing = false
            if report.renamed > 0 {
                await reloadNow(reason: "配对 RAW+JPG")
            }
        }
    }
    // MARK: - 局域网互传（LocalSend 兼容）

    func presentLocalSend() {
        showsLocalSend = true
        AppLog.breadcrumb("打开局域网互传面板")
    }

    /// 接收到的文件：复制进当前素材库并重扫，或建成临时素材库。
    func importLocalSendFiles(_ request: LocalSendService.ImportRequest) {
        Task { @MainActor in
            await importReceivedFiles(request.files, peerAlias: request.peerAlias, destination: request.destination)
        }
    }

    private func importReceivedFiles(_ urls: [URL],
                                     peerAlias: String,
                                     destination: LocalSendService.Destination) async {
        guard !urls.isEmpty else { return }
        let stamp = DateFormatter.localizedString(from: Date(), dateStyle: .short, timeStyle: .short)
            .replacingOccurrences(of: "/", with: "-")
            .replacingOccurrences(of: ":", with: ".")
        let safeAlias = peerAlias.isEmpty ? "对方设备" : peerAlias
        switch destination {
        case .library:
            guard let directory = openedDirectory else {
                presentedError = "当前没有打开的素材库，文件已暂存在接收收件箱"
                return
            }
            let subfolder = "局域网导入/\(safeAlias)-\(stamp)"
            let copied = copyCardFiles(urls, to: directory, subfolder: subfolder)
            showStatus("已接收 \(copied) 个文件到「\(safeAlias)」文件夹")
            AppLog.breadcrumb("局域网接收：\(copied) 个文件 → \(directory.path)/\(subfolder)")
            await reloadNow(reason: "局域网接收")
        case .temporary:
            let source = urls[0].deletingLastPathComponent()
            await createTemporaryLibrary(from: source, title: "局域网 · \(safeAlias)")
            AppLog.breadcrumb("局域网接收：建成临时素材库「局域网 · \(safeAlias)」")
        }
    }

    // MARK: - 存储卡导入 / 拖入文件夹

    /// 打开「导卡」面板（侧栏工具或菜单触发）。
    @Published var showsCardImport = false
    /// 待确认删除的临时素材库（弹出二次确认）。
    @Published var pendingTemporaryDeletion: LibraryTab?

    func presentCardImport() {
        showsCardImport = true
    }

    func requestDeleteTemporaryLibrary(_ tab: LibraryTab) {
        pendingTemporaryDeletion = tab
    }

    /// 把当前标签标记成临时素材库（拖入文件夹 / 导卡创建后调用）。
    func markActiveTabTemporary(title: String) {
        guard let id = activeTabID, let index = tabs.firstIndex(where: { $0.id == id }) else { return }
        tabs[index].isTemporary = true
        tabs[index].title = title
        persistTabs()
        AppLog.breadcrumb("标签标记为临时素材库：\(title)")
    }

    /// 把一批文件复制到指定目录（导卡 → 指定文件夹 / 当前素材库复用）。
    @discardableResult
    func copyCardFiles(_ urls: [URL], to directory: URL, subfolder: String? = nil) -> Int {
        var destination = directory
        if let subfolder, !subfolder.isEmpty {
            destination = directory.appendingPathComponent(subfolder, isDirectory: true)
        }
        var copied = 0
        do {
            try FileManager.default.createDirectory(at: destination, withIntermediateDirectories: true)
            for url in urls {
                let target = destination.appendingPathComponent(url.lastPathComponent)
                if FileManager.default.fileExists(atPath: target.path) { continue }
                try FileManager.default.copyItem(at: url, to: target)
                copied += 1
            }
        } catch {
            showStatus("复制失败：\(error.localizedDescription)")
            AppLog.error("导卡复制失败：\(error.localizedDescription)")
        }
        return copied
    }

    // MARK: - 导入制素材库（添加 / 排除文件、临时素材库）

    /// 左下角显示的素材库名称：优先当前标签标题，其次目录名。
    var libraryDisplayName: String {
        if let tab = activeTab { return tab.displayTitle }
        return openedDirectory?.lastPathComponent ?? "全部素材"
    }

    /// 所有临时素材库标签（存储卡导入、拖入文件夹创建）。
    var temporaryTabs: [LibraryTab] { tabs.filter(\.isTemporary) }

    /// 把选中的文件添加到当前素材库：复制进素材库目录的「导入」子目录，然后增量扫描。
    func addFilesToCurrentLibrary() {
        guard let directory = openedDirectory, activeTab?.isTemporary != true else {
            showStatus("请先打开一个素材库目录，再添加文件")
            return
        }
        let panel = NSOpenPanel()
        panel.title = "添加文件到「\(libraryDisplayName)」"
        panel.message = "文件会复制到素材库目录，原文件保持不变。"
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = true
        panel.canCreateDirectories = false
        guard panel.runModal() == .OK, !panel.urls.isEmpty else { return }
        let destination = directory.appendingPathComponent("导入", isDirectory: true)
        var copied = 0
        var failed: [String] = []
        do {
            try FileManager.default.createDirectory(at: destination, withIntermediateDirectories: true)
            for url in panel.urls {
                let target = destination.appendingPathComponent(url.lastPathComponent)
                do {
                    if FileManager.default.fileExists(atPath: target.path) {
                        try FileManager.default.removeItem(at: target)
                    }
                    try FileManager.default.copyItem(at: url, to: target)
                    copied += 1
                } catch {
                    failed.append(url.lastPathComponent)
                    AppLog.error("添加文件失败：\(url.path)（\(error.localizedDescription)）")
                }
            }
        } catch {
            showStatus("创建导入目录失败：\(error.localizedDescription)")
            return
        }
        rescanCurrentDirectory()
        let suffix = failed.isEmpty ? "" : "，\(failed.count) 个失败"
        showStatus("已添加 \(copied) 个文件\(suffix)")
    }

    /// 从素材库排除所选素材：只删除库里的记录与缩略图，不动磁盘文件。
    func excludeSelectionFromLibrary() {
        guard !selection.isEmpty, let catalog, let dataDirectory else {
            showStatus("没有可排除的素材")
            return
        }
        let ids = Array(selection)
        do {
            try catalog.delete(ids: ids)
        } catch {
            showStatus("排除失败：\(error.localizedDescription)")
            return
        }
        _ = dataDirectory
        assets.removeAll { ids.contains($0.id) }
        selection = []
        Task { await reloadNow(reason: "从素材库排除 \(ids.count) 个素材") }
        AppLog.breadcrumb("从素材库排除 \(ids.count) 个素材（磁盘文件保留）")
        showStatus("已从素材库排除 \(ids.count) 个素材，原文件未删除")
    }

    /// 把外部文件夹做成临时素材库：复制到工作区 Temporary 目录，复制完再识别，避免删库误删原文件。
    func createTemporaryLibrary(from source: URL, title: String? = nil) async {
        let name = title ?? source.lastPathComponent
        let container = WorkspacePaths.temporaryLibrariesRoot
            .appendingPathComponent(UUID().uuidString, isDirectory: true)
            .appendingPathComponent(name, isDirectory: true)
        do {
            try FileManager.default.createDirectory(at: container.deletingLastPathComponent(),
                                                    withIntermediateDirectories: true)
            showStatus("正在把「\(name)」复制到临时素材库…")
            try FileManager.default.copyItem(at: source.resolvingSymlinksInPath(), to: container)
        } catch {
            showStatus("创建临时素材库失败：\(error.localizedDescription)")
            return
        }
        await openFolder(container)
        guard let id = activeTabID,
              let index = tabs.firstIndex(where: { $0.id == id }) else { return }
        tabs[index].isTemporary = true
        tabs[index].title = name
        persistTabs()
        AppLog.breadcrumb("创建临时素材库「\(name)」：\(container.path)")
        showStatus("已建立临时素材库「\(name)」")
    }

    /// 临时素材库 → 导入到当前素材库（复制素材后重新索引当前库）。
    func importTemporaryLibraryToCurrentLibrary(_ tab: LibraryTab) {
        guard let sourcePath = tab.directoryPath, let directory = openedDirectory,
              tab.id != activeTabID || activeTab?.isTemporary != true else {
            showStatus("请先切换到要导入到的目标素材库")
            return
        }
        let source = URL(fileURLWithPath: sourcePath)
        let destination = directory.appendingPathComponent("导入/\(tab.displayTitle)", isDirectory: true)
        do {
            try FileManager.default.createDirectory(at: destination, withIntermediateDirectories: true)
            let items = try FileManager.default.contentsOfDirectory(at: source, includingPropertiesForKeys: nil)
            var copied = 0
            for item in items {
                let target = destination.appendingPathComponent(item.lastPathComponent)
                if FileManager.default.fileExists(atPath: target.path) { continue }
                try FileManager.default.copyItem(at: item, to: target)
                copied += 1
            }
            rescanCurrentDirectory()
            showStatus("已从「\(tab.displayTitle)」导入 \(copied) 个条目")
            AppLog.breadcrumb("临时素材库导入当前库：\(copied) 项 → \(destination.path)")
        } catch {
            showStatus("导入失败：\(error.localizedDescription)")
        }
    }

    /// 删除临时素材库：删除工作区里的副本目录（不触碰原始存储卡/文件夹）。
    func deleteTemporaryLibrary(_ tab: LibraryTab) {
        if let path = tab.directoryPath {
            // 副本在 Temporary/<uuid>/<name>，删掉上一层 uuid 容器。
            let container = URL(fileURLWithPath: path).deletingLastPathComponent()
            if container.path.hasPrefix(WorkspacePaths.temporaryLibrariesRoot.path) {
                try? FileManager.default.removeItem(at: container)
            }
        }
        closeTab(tab.id)
        showStatus("已删除临时素材库「\(tab.displayTitle)」")
        AppLog.breadcrumb("删除临时素材库「\(tab.displayTitle)」")
    }

}



// MARK: - 快照

private struct Snapshot: Sendable {
    let assets: [Asset]
    let total: Int
    let facets: Facets
    let sidebarFacets: Facets
    let collections: [AssetCollection]
    let mergeGroups: [MergeGroup]
    let libraries: [LibraryRoot]
}

// MARK: - 记住上次素材库

enum LastLibraryStore {
    private static let key = "lastLibraryDirectory"

    static var lastDirectoryPath: String? {
        get {
            let path = UserDefaults.standard.string(forKey: key)
            guard let path, FileManager.default.fileExists(atPath: path + "/catalog.db") else { return nil }
            return path
        }
        set {
            UserDefaults.standard.set(newValue, forKey: key)
        }
    }


}