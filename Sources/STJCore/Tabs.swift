import Foundation

// MARK: - 标签页

/// 侧栏选择在标签页里的可序列化形式。
///
/// 与 App 层的 `SidebarSelection` 一一对应；放到 STJCore 里是为了让标签页快照
/// 可以完整编码进 JSON（不依赖 SwiftUI / AppKit 类型）。
public enum TabSidebarSelection: Equatable, Codable, Sendable {
    case section(SidebarSection)
    case collection(String)
    case mergeGroup(String)

    public var section: SidebarSection? {
        if case .section(let section) = self { return section }
        return nil
    }

    public var collectionID: String? {
        if case .collection(let id) = self { return id }
        return nil
    }

    public var mergeGroupID: String? {
        if case .mergeGroup(let id) = self { return id }
        return nil
    }
}

/// 一个标签页的完整筛选状态快照。
///
/// 标签页之间互不共享：切换标签就等于保存当前快照、恢复目标快照。
public struct TabState: Equatable, Codable, Sendable {
    /// 搜索框文字（与 `filter.searchText` 保持同步）。
    public var searchText: String
    /// 侧栏当前选中的分区 / 合集 / 合并组。
    public var sidebarSelection: TabSidebarSelection
    /// 排序字段与方向。
    public var sortKey: SortKey
    public var sortAscending: Bool
    /// 完整筛选条件（含搜索词、评分、色标、未设置维度等）。
    public var filter: AssetFilter
    /// 视图密度。
    public var density: LibraryDensity
    /// 网格单元宽度（列表密度下也保留，切回网格时恢复）。
    public var gridCellWidth: Double

    public init(searchText: String = "",
                sidebarSelection: TabSidebarSelection = .section(.all),
                sortKey: SortKey = .captured,
                sortAscending: Bool = false,
                filter: AssetFilter = AssetFilter(),
                density: LibraryDensity = .medium,
                gridCellWidth: Double = 168) {
        self.searchText = searchText
        self.sidebarSelection = sidebarSelection
        self.sortKey = sortKey
        self.sortAscending = sortAscending
        self.filter = filter
        self.density = density
        self.gridCellWidth = gridCellWidth
    }
}

/// 单个标签页：身份、标题、目录与筛选快照。
///
/// `title` 是用户可见名称（双击可改）；打开目录时默认取目录名。
public struct LibraryTab: Identifiable, Equatable, Codable, Sendable {
    public var id: String
    public var title: String
    /// 绑定的素材目录（工作区模式）；旧版 catalog.db 模式为 nil。
    public var directoryPath: String?
    public var state: TabState
    /// 临时素材库：来自存储卡导入或直接拖进来的文件夹，标签条上用不同颜色/图标区分。
    public var isTemporary: Bool

    public init(id: String = UUID().uuidString,
                title: String = "",
                directoryPath: String? = nil,
                state: TabState = TabState(),
                isTemporary: Bool = false) {
        self.id = id
        self.title = title
        self.directoryPath = directoryPath
        self.state = state
        self.isTemporary = isTemporary
    }

    private enum CodingKeys: String, CodingKey {
        case id, title, directoryPath, state, isTemporary
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        self.id = try container.decode(String.self, forKey: .id)
        self.title = try container.decode(String.self, forKey: .title)
        self.directoryPath = try container.decodeIfPresent(String.self, forKey: .directoryPath)
        self.state = try container.decodeIfPresent(TabState.self, forKey: .state) ?? TabState()
        self.isTemporary = try container.decodeIfPresent(Bool.self, forKey: .isTemporary) ?? false
    }

    /// 标签条上显示的名称：优先用户标题，其次目录名，最后「全部素材」。
    public var displayTitle: String {
        let trimmed = title.trimmingCharacters(in: .whitespacesAndNewlines)
        if !trimmed.isEmpty { return trimmed }
        if let directoryPath, !directoryPath.isEmpty {
            return URL(fileURLWithPath: directoryPath).lastPathComponent
        }
        return "全部素材"
    }

    /// 该标签是否有生效中的筛选（用于标签条上的小圆点）。
    public var hasActiveFilter: Bool {
        !state.filter.isEmpty || !state.searchText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }
}

/// 多标签页的纯逻辑容器（不依赖 AppKit / SwiftUI，便于单元测试）。
///
/// 不变量：
/// - `tabs` 的 `id` 唯一；
/// - `activeTabID` 要么为 nil（没有标签），要么指向 `tabs` 中存在的标签。
public struct LibraryTabs: Equatable, Codable, Sendable {
    public private(set) var tabs: [LibraryTab]
    public private(set) var activeTabID: String?

    public init(tabs: [LibraryTab] = [], activeTabID: String? = nil) {
        var seen = Set<String>()
        let unique = tabs.filter { seen.insert($0.id).inserted }
        self.tabs = unique
        if let activeTabID, unique.contains(where: { $0.id == activeTabID }) {
            self.activeTabID = activeTabID
        } else {
            self.activeTabID = unique.first?.id
        }
    }

    // MARK: 查询

    public var count: Int { tabs.count }

    public var activeTab: LibraryTab? {
        guard let activeTabID else { return nil }
        return tabs.first { $0.id == activeTabID }
    }

    public var activeIndex: Int? {
        guard let activeTabID else { return nil }
        return tabs.firstIndex { $0.id == activeTabID }
    }

    public func tab(id: String) -> LibraryTab? {
        tabs.first { $0.id == id }
    }

    // MARK: 增删

    /// 追加一个标签页；`activate` 为 true 时同时激活。
    /// 返回 false 表示 id 重复（不追加）。
    @discardableResult
    public mutating func append(_ tab: LibraryTab, activate: Bool = true) -> Bool {
        guard !tabs.contains(where: { $0.id == tab.id }) else { return false }
        tabs.append(tab)
        if activate || activeTabID == nil {
            activeTabID = tab.id
        }
        return true
    }

    /// 关闭标签页。关闭激活标签时优先选原位置的后一个，否则回退到前一个。
    /// 返回被关闭的标签（不存在时 nil）。
    @discardableResult
    public mutating func close(_ id: String) -> LibraryTab? {
        guard let index = tabs.firstIndex(where: { $0.id == id }) else { return nil }
        let removed = tabs.remove(at: index)
        if activeTabID == id {
            if tabs.isEmpty {
                activeTabID = nil
            } else {
                activeTabID = tabs[min(index, tabs.count - 1)].id
            }
        }
        return removed
    }

    /// 关闭除 `id` 外的所有标签页；`id` 不存在时不做任何事并返回 false。
    @discardableResult
    public mutating func closeOthers(keeping id: String) -> Bool {
        guard let kept = tabs.first(where: { $0.id == id }) else { return false }
        tabs = [kept]
        activeTabID = kept.id
        return true
    }

    // MARK: 激活

    /// 按 id 激活。已激活 / 不存在时返回 false。
    @discardableResult
    public mutating func activate(_ id: String) -> Bool {
        guard id != activeTabID, tabs.contains(where: { $0.id == id }) else { return false }
        activeTabID = id
        return true
    }

    /// 按 1-based 序号激活（⌘1…⌘9）。序号越界（<1、>9 或超过标签数）返回 false 且不改变状态。
    @discardableResult
    public mutating func activate(number: Int) -> Bool {
        guard (1...9).contains(number), number <= tabs.count else { return false }
        activeTabID = tabs[number - 1].id
        return true
    }

    /// 循环切换标签页（⌃Tab / ⇧⌃Tab），返回新的激活标签 id。
    @discardableResult
    public mutating func activateNext(forward: Bool = true) -> String? {
        guard !tabs.isEmpty else { return nil }
        guard let index = activeIndex else {
            activeTabID = tabs.first?.id
            return activeTabID
        }
        let offset = forward ? 1 : -1
        let next = (index + offset + tabs.count) % tabs.count
        activeTabID = tabs[next].id
        return activeTabID
    }

    // MARK: 修改

    /// 用新的快照替换某个标签的状态；标签不存在返回 false。
    @discardableResult
    public mutating func updateTab(id: String, state: TabState) -> Bool {
        guard let index = tabs.firstIndex(where: { $0.id == id }) else { return false }
        tabs[index].state = state
        return true
    }

    /// 修改激活标签的状态；没有标签时返回 false。
    @discardableResult
    public mutating func updateActive(_ body: (inout TabState) -> Void) -> Bool {
        guard let index = activeIndex else { return false }
        body(&tabs[index].state)
        return true
    }

    /// 重命名标签页（空白名称会回退到目录名/「全部素材」，因此存空串）。
    @discardableResult
    public mutating func rename(_ id: String, to title: String) -> Bool {
        guard let index = tabs.firstIndex(where: { $0.id == id }) else { return false }
        tabs[index].title = title.trimmingCharacters(in: .whitespacesAndNewlines)
        return true
    }

    /// 移动标签页（拖拽排序）；返回 false 表示下标非法或未移动。
    @discardableResult
    public mutating func move(from: Int, to: Int) -> Bool {
        guard tabs.indices.contains(from), (0...tabs.count - 1).contains(to), from != to else { return false }
        let tab = tabs.remove(at: from)
        tabs.insert(tab, at: min(to, tabs.count))
        return true
    }

    // MARK: 持久化

    public func encodedJSON(prettyPrinted: Bool = false) throws -> Data {
        let encoder = JSONEncoder()
        if prettyPrinted {
            encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        } else {
            encoder.outputFormatting = [.sortedKeys]
        }
        return try encoder.encode(self)
    }

    /// 从 JSON 恢复；重复 id 只保留第一个，非法 activeTabID 回退到第一个标签。
    public static func restored(from data: Data) throws -> LibraryTabs {
        let decoded = try JSONDecoder().decode(LibraryTabs.self, from: data)
        return LibraryTabs(tabs: decoded.tabs, activeTabID: decoded.activeTabID)
    }
}