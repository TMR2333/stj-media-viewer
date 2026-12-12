// 多筛选标签页纯逻辑测试。
//
// 覆盖：新建/关闭（含关闭激活页后的相邻选择）、按 1–9 与 id 激活、越界保护、
// 循环切换、重命名、拖拽重排、状态隔离，以及 JSON 持久化与恢复（非法 activeID、
// 重复 id 的健壮性）。

import Foundation
import XCTest
@testable import STJCore

final class LibraryTabsTests: XCTestCase {

    // MARK: - 辅助

    private func makeTab(_ title: String,
                         directory: String? = nil,
                         searchText: String = "",
                         filter: AssetFilter? = nil,
                         density: LibraryDensity = .medium,
                         gridCellWidth: Double = 168,
                         sortKey: SortKey = .captured,
                         sortAscending: Bool = false,
                         sidebar: TabSidebarSelection = .section(.all)) -> LibraryTab {
        var state = TabState(searchText: searchText,
                             sidebarSelection: sidebar,
                             sortKey: sortKey,
                             sortAscending: sortAscending,
                             filter: filter ?? AssetFilter(),
                             density: density,
                             gridCellWidth: gridCellWidth)
        state.filter.searchText = searchText
        return LibraryTab(title: title, directoryPath: directory, state: state)
    }

    private func makeFilter(kinds: Set<Int> = [], ratings: Set<Int> = [], pick: Int? = nil) -> AssetFilter {
        var filter = AssetFilter()
        filter.searchText = "样例"
        filter.kinds = kinds
        filter.cities = ["北京"]
        filter.ratings = ratings
        filter.pick = pick
        filter.unsetDimensions = [.theme, .tone]
        filter.foldRawPairs = true
        return filter
    }

    // MARK: - 新建与查询

    func testAppendAddsAndActivatesTab() {
        var tabs = LibraryTabs()
        XCTAssertTrue(tabs.tabs.isEmpty)
        XCTAssertNil(tabs.activeTabID)

        XCTAssertTrue(tabs.append(makeTab("全部素材")))
        XCTAssertEqual(tabs.count, 1)
        XCTAssertEqual(tabs.activeTab?.title, "全部素材")

        let second = makeTab("北京")
        XCTAssertTrue(tabs.append(second))
        XCTAssertEqual(tabs.count, 2)
        XCTAssertEqual(tabs.activeTabID, second.id, "append 默认激活新标签")

        let third = makeTab("巴黎")
        XCTAssertTrue(tabs.append(third, activate: false))
        XCTAssertEqual(tabs.activeTabID, second.id, "activate: false 不改变激活页")
    }

    func testAppendRejectsDuplicateID() {
        let tab = makeTab("重复")
        var tabs = LibraryTabs()
        XCTAssertTrue(tabs.append(tab))
        XCTAssertFalse(tabs.append(tab))
        XCTAssertEqual(tabs.count, 1)
    }

    func testActiveTabAndIndexStayConsistent() {
        let a = makeTab("A")
        let b = makeTab("B")
        var tabs = LibraryTabs(tabs: [a, b], activeTabID: b.id)
        XCTAssertEqual(tabs.activeIndex, 1)
        XCTAssertEqual(tabs.activeTab?.id, b.id)
        XCTAssertTrue(tabs.activate(a.id))
        XCTAssertEqual(tabs.activeIndex, 0)
        XCTAssertFalse(tabs.activate(a.id), "重复激活返回 false")
        XCTAssertFalse(tabs.activate("不存在"))
    }

    // MARK: - 关闭

    func testCloseActiveSelectsNextTab() {
        let a = makeTab("A"), b = makeTab("B"), c = makeTab("C")
        var tabs = LibraryTabs(tabs: [a, b, c], activeTabID: b.id)

        let removed = tabs.close(b.id)
        XCTAssertEqual(removed?.id, b.id)
        XCTAssertEqual(tabs.count, 2)
        XCTAssertEqual(tabs.activeTabID, c.id, "关闭激活页后优先选后面的标签")
    }

    func testCloseActiveAtTailFallsBackToPrevious() {
        let a = makeTab("A"), b = makeTab("B"), c = makeTab("C")
        var tabs = LibraryTabs(tabs: [a, b, c], activeTabID: c.id)
        tabs.close(c.id)
        XCTAssertEqual(tabs.activeTabID, b.id)
    }

    func testCloseInactiveKeepsActive() {
        let a = makeTab("A"), b = makeTab("B"), c = makeTab("C")
        var tabs = LibraryTabs(tabs: [a, b, c], activeTabID: b.id)
        tabs.close(a.id)
        XCTAssertEqual(tabs.activeTabID, b.id)
        XCTAssertEqual(tabs.tabs.map(\.id), [b.id, c.id])
    }

    func testCloseLastTabClearsActive() {
        let a = makeTab("A")
        var tabs = LibraryTabs(tabs: [a], activeTabID: a.id)
        XCTAssertEqual(tabs.close(a.id)?.id, a.id)
        XCTAssertTrue(tabs.tabs.isEmpty)
        XCTAssertNil(tabs.activeTabID)
        XCTAssertNil(tabs.close(a.id), "重复关闭返回 nil")
    }

    func testCloseOthersKeepsRequestedTab() {
        let a = makeTab("A"), b = makeTab("B"), c = makeTab("C")
        var tabs = LibraryTabs(tabs: [a, b, c], activeTabID: a.id)
        XCTAssertTrue(tabs.closeOthers(keeping: b.id))
        XCTAssertEqual(tabs.tabs.map(\.id), [b.id])
        XCTAssertEqual(tabs.activeTabID, b.id)
        XCTAssertFalse(tabs.closeOthers(keeping: "不存在"))
    }

    // MARK: - 越界激活与循环

    func testActivateByNumber() {
        let a = makeTab("A"), b = makeTab("B"), c = makeTab("C")
        var tabs = LibraryTabs(tabs: [a, b, c], activeTabID: a.id)

        XCTAssertTrue(tabs.activate(number: 2))
        XCTAssertEqual(tabs.activeTabID, b.id)
        XCTAssertTrue(tabs.activate(number: 3))
        XCTAssertEqual(tabs.activeTabID, c.id)

        // 越界：0、负数、10、超过实际标签数，都不改变当前激活页。
        for number in [0, -1, 10, 4, 99] {
            XCTAssertFalse(tabs.activate(number: number), "number=\(number) 应越界")
            XCTAssertEqual(tabs.activeTabID, c.id, "越界激活不得改变当前标签")
        }
    }

    func testActivateByNumberOnEmptyTabsIsNoop() {
        var tabs = LibraryTabs()
        XCTAssertFalse(tabs.activate(number: 1))
        XCTAssertNil(tabs.activeTabID)
    }

    func testCycleForwardAndBackward() {
        let a = makeTab("A"), b = makeTab("B"), c = makeTab("C")
        var tabs = LibraryTabs(tabs: [a, b, c], activeTabID: a.id)

        XCTAssertEqual(tabs.activateNext(), b.id)
        XCTAssertEqual(tabs.activateNext(), c.id)
        XCTAssertEqual(tabs.activateNext(), a.id, "⌃Tab 从最后一个回到第一个")
        XCTAssertEqual(tabs.activateNext(forward: false), c.id, "⇧⌃Tab 反向循环")
        XCTAssertEqual(tabs.activateNext(forward: false), b.id)

        var empty = LibraryTabs()
        XCTAssertNil(empty.activateNext())
    }

    // MARK: - 状态隔离

    func testTabStatesAreIsolated() {
        let beijing = makeFilter(kinds: [1], ratings: [4])
        let paris = makeFilter(ratings: [5], pick: 1)
        let a = makeTab("北京", directory: "/tmp/photos", searchText: "BJ", filter: beijing,
                        density: .large, gridCellWidth: 232, sortKey: .fileName, sortAscending: true,
                        sidebar: .collection("c1"))
        let b = makeTab("巴黎", directory: "/tmp/photos", searchText: "PAR", filter: paris,
                        density: .list, gridCellWidth: 120, sortKey: .rating,
                        sidebar: .mergeGroup("g1"))
        var tabs = LibraryTabs(tabs: [a, b], activeTabID: a.id)

        tabs.updateActive { $0.searchText = "BJ 夜景" }
        tabs.updateActive { $0.filter.ratings = [1, 2, 3] }

        XCTAssertEqual(tabs.tab(id: b.id)?.state.searchText, "PAR", "修改激活页不能影响其他标签")
        XCTAssertEqual(tabs.tab(id: b.id)?.state.filter.ratings, [5])
        XCTAssertEqual(tabs.tab(id: b.id)?.state.filter.pick, 1)
        XCTAssertEqual(tabs.tab(id: a.id)?.state.filter.ratings, [1, 2, 3])
        XCTAssertEqual(tabs.tab(id: a.id)?.state.density, .large)
        XCTAssertEqual(tabs.tab(id: b.id)?.state.density, .list)

        tabs.activate(b.id)
        XCTAssertEqual(tabs.activeTab?.state.searchText, "PAR")
        XCTAssertEqual(tabs.activeTab?.state.sidebarSelection, .mergeGroup("g1"))
        tabs.activate(a.id)
        XCTAssertEqual(tabs.activeTab?.state.searchText, "BJ 夜景")
        XCTAssertEqual(tabs.activeTab?.state.sidebarSelection, .collection("c1"))
        XCTAssertTrue(tabs.activeTab?.state.sortAscending ?? false)
    }

    func testUpdateTabAndValueSemantics() {
        let a = makeTab("A")
        let b = makeTab("B")
        var tabs = LibraryTabs(tabs: [a, b], activeTabID: a.id)

        var replacement = tabs.tab(id: b.id)!.state
        replacement.searchText = "新搜索"
        replacement.density = .small
        XCTAssertTrue(tabs.updateTab(id: b.id, state: replacement))
        XCTAssertEqual(tabs.tab(id: b.id)?.state.searchText, "新搜索")
        XCTAssertEqual(tabs.tab(id: a.id)?.state.searchText, "")
        XCTAssertFalse(tabs.updateTab(id: "不存在", state: replacement))

        // 值语义：外部拿到的 state 再改，不应回写容器。
        var snapshot = tabs.tab(id: a.id)!.state
        snapshot.density = .list
        XCTAssertEqual(tabs.tab(id: a.id)?.state.density, .medium)
    }

    // MARK: - 改名与重排

    func testRenameTrimsWhitespaceAndSupportsEmptyFallback() {
        let a = makeTab("原名称", directory: "/tmp/photo-library")
        var tabs = LibraryTabs(tabs: [a], activeTabID: a.id)
        XCTAssertTrue(tabs.rename(a.id, to: "  我的北京精选  "))
        XCTAssertEqual(tabs.tab(id: a.id)?.title, "我的北京精选")
        XCTAssertEqual(tabs.tab(id: a.id)?.displayTitle, "我的北京精选")

        XCTAssertTrue(tabs.rename(a.id, to: "   "))
        XCTAssertEqual(tabs.tab(id: a.id)?.title, "")
        XCTAssertEqual(tabs.tab(id: a.id)?.displayTitle, "photo-library", "空标题回退到目录名")
        XCTAssertFalse(tabs.rename("不存在", to: "x"))
    }

    func testDisplayTitleFallbacks() {
        var tab = makeTab("", directory: nil)
        XCTAssertEqual(tab.displayTitle, "全部素材")
        tab = makeTab("", directory: "/tmp/2019-巴黎")
        XCTAssertEqual(tab.displayTitle, "2019-巴黎")
    }

    func testMoveReordersTabsAndPreservesActive() {
        let a = makeTab("A"), b = makeTab("B"), c = makeTab("C")
        var tabs = LibraryTabs(tabs: [a, b, c], activeTabID: b.id)

        XCTAssertTrue(tabs.move(from: 0, to: 2))
        XCTAssertEqual(tabs.tabs.map(\.title), ["B", "C", "A"])
        XCTAssertEqual(tabs.activeTabID, b.id, "重排不改变激活标签")

        XCTAssertTrue(tabs.move(from: 2, to: 0))
        XCTAssertEqual(tabs.tabs.map(\.title), ["A", "B", "C"])
    }

    func testMoveRejectsInvalidIndices() {
        let a = makeTab("A"), b = makeTab("B")
        var tabs = LibraryTabs(tabs: [a, b], activeTabID: a.id)
        XCTAssertFalse(tabs.move(from: 0, to: 0))
        XCTAssertFalse(tabs.move(from: -1, to: 1))
        XCTAssertFalse(tabs.move(from: 0, to: 2))
        XCTAssertFalse(tabs.move(from: 3, to: 0))
        XCTAssertFalse(tabs.move(from: 0, to: -1))
        XCTAssertEqual(tabs.tabs.map(\.title), ["A", "B"])
    }

    // MARK: - 持久化与恢复

    func testJSONRoundTripPreservesAllState() throws {
        let beijingFilter = makeFilter(kinds: [1], ratings: [2, 3, 4], pick: 1)
        let a = makeTab("北京 · BJ", directory: "/tmp/parity-tabs/.testdata",
                        searchText: "BJ", filter: beijingFilter,
                        density: .large, gridCellWidth: 232.5,
                        sortKey: .fileName, sortAscending: true,
                        sidebar: .collection("collection-1"))
        let b = makeTab("巴黎 · PAR", directory: "/tmp/parity-tabs/.testdata",
                        searchText: "PAR", filter: makeFilter(ratings: [5]),
                        density: .list, gridCellWidth: 96,
                        sortKey: .rating, sortAscending: false,
                        sidebar: .mergeGroup("group-2"))
        let original = LibraryTabs(tabs: [a, b], activeTabID: b.id)

        let data = try original.encodedJSON()
        XCTAssertFalse(data.isEmpty)
        let restored = try LibraryTabs.restored(from: data)

        XCTAssertEqual(restored, original)
        XCTAssertEqual(restored.activeTabID, b.id)
        XCTAssertEqual(restored.tabs.map(\.title), ["北京 · BJ", "巴黎 · PAR"])
        XCTAssertEqual(restored.tab(id: a.id)?.state.filter.unsetDimensions, [.theme, .tone])
        XCTAssertEqual(restored.tab(id: a.id)?.state.filter.cities, ["北京"])
        XCTAssertEqual(restored.tab(id: a.id)?.state.filter.foldRawPairs, true)
        XCTAssertEqual(restored.tab(id: b.id)?.state.sidebarSelection, .mergeGroup("group-2"))
        XCTAssertEqual(restored.tab(id: b.id)?.state.gridCellWidth, 96)
        XCTAssertEqual(restored.tab(id: b.id)?.state.sortKey, .rating)
    }

    func testRestoreFallsBackToFirstTabForUnknownActiveID() throws {
        let a = makeTab("A"), b = makeTab("B")
        let data = try LibraryTabs(tabs: [a, b], activeTabID: a.id).encodedJSON()
        var object = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        object["activeTabID"] = "不存在的标签"
        let mutated = try JSONSerialization.data(withJSONObject: object)

        let restored = try LibraryTabs.restored(from: mutated)
        XCTAssertEqual(restored.activeTabID, a.id, "非法 activeTabID 回退到第一个标签")
        XCTAssertEqual(restored.count, 2)
    }

    func testRestoreDeduplicatesIDs() throws {
        let duplicate = makeTab("重复")
        let json = """
        {"tabs":[\(String(data: try JSONEncoder().encode(duplicate), encoding: .utf8)!)],"activeTabID":"\(duplicate.id)"}
        """
        let restored = try LibraryTabs.restored(from: Data(json.utf8))
        XCTAssertEqual(restored.count, 1)
        XCTAssertEqual(restored.activeTabID, duplicate.id)
    }

    func testRestoreThrowsOnMalformedJSON() {
        XCTAssertThrowsError(try LibraryTabs.restored(from: Data("not json".utf8)))
        XCTAssertThrowsError(try LibraryTabs.restored(from: Data()))
    }

    func testInitNormalizesActiveAndDropsDuplicateIDs() {
        let a = makeTab("A"), b = makeTab("B")
        let tabs = LibraryTabs(tabs: [a, b, a], activeTabID: "无此标签")
        XCTAssertEqual(tabs.tabs.map(\.id), [a.id, b.id])
        XCTAssertEqual(tabs.activeTabID, a.id)
        XCTAssertEqual(LibraryTabs(tabs: [a], activeTabID: b.id).activeTabID, a.id)
        XCTAssertNil(LibraryTabs().activeTabID)
    }

    func testHasActiveFilter() {
        XCTAssertFalse(makeTab("空").hasActiveFilter)
        XCTAssertTrue(makeTab("搜索", searchText: "BJ").hasActiveFilter)
        XCTAssertTrue(makeTab("筛选", filter: makeFilter(kinds: [1])).hasActiveFilter)
    }

    func testTemporaryFlagRoundTripsThroughCoding() throws {
        let temp = LibraryTab(title: "存储卡", directoryPath: "/Volumes/CARD", isTemporary: true)
        let normal = LibraryTab(title: "导卡", directoryPath: "/Users/me/导卡")
        let store = LibraryTabs(tabs: [normal, temp], activeTabID: temp.id)
        let data = try store.encodedJSON()
        let restored = try LibraryTabs.restored(from: data)
        XCTAssertEqual(restored.tabs.count, 2)
        XCTAssertFalse(restored.tabs[0].isTemporary)
        XCTAssertTrue(restored.tabs[1].isTemporary)
        XCTAssertEqual(restored.activeTabID, temp.id)
    }

    func testLegacyTabsJSONWithoutTemporaryFlagDecodes() throws {
        // 1.45.x 之前写入的标签 JSON 没有 isTemporary 字段，必须仍能恢复。
        let tab = LibraryTab(title: "导卡", directoryPath: "/Users/me/导卡")
        let current = try LibraryTabs(tabs: [tab], activeTabID: tab.id).encodedJSON()
        guard var object = try JSONSerialization.jsonObject(with: current) as? [String: Any],
              var tabs = object["tabs"] as? [[String: Any]] else {
            return XCTFail("无法解析标签 JSON")
        }
        tabs[0].removeValue(forKey: "isTemporary")
        object["tabs"] = tabs
        let legacy = try JSONSerialization.data(withJSONObject: object)
        let restored = try LibraryTabs.restored(from: legacy)
        XCTAssertEqual(restored.tabs.count, 1)
        XCTAssertFalse(restored.tabs[0].isTemporary)
        XCTAssertEqual(restored.tabs[0].directoryPath, "/Users/me/导卡")
    }
}