import XCTest
@testable import STJCore

/// 侧栏切换只应改变「分类维度」，目录作用域（libraryIDs）与其它筛选必须保留。
final class SidebarFilterTests: XCTestCase {
    func testSwitchingSidebarKeepsDirectoryScope() {
        var filter = AssetFilter()
        filter.libraryIDs = ["/Users/demo/导卡"]
        filter.searchText = "日落"
        filter.ratings = [4, 5]

        let videos = filter.switchingSidebar(to: .videos)
        XCTAssertEqual(videos.libraryIDs, ["/Users/demo/导卡"])
        XCTAssertEqual(videos.searchText, "日落")
        XCTAssertEqual(videos.ratings, [4, 5])
        XCTAssertEqual(videos.kinds, [2])

        let images = videos.switchingSidebar(to: .images)
        XCTAssertEqual(images.libraryIDs, ["/Users/demo/导卡"])
        XCTAssertEqual(images.kinds, [1], "切换分类时必须清掉旧分类的 kinds")
    }

    func testSwitchingSidebarReplacesPreviousSectionDims() {
        var filter = AssetFilter()
        filter.libraryIDs = ["A"]
        filter.pick = 0
        filter.collectionIDs = ["col-1"]
        filter.unsetDimensions = [.collection]

        let picks = filter.switchingSidebar(to: .pick)
        XCTAssertEqual(picks.pick, 1)
        XCTAssertTrue(picks.collectionIDs.isEmpty)
        XCTAssertTrue(picks.unsetDimensions.isEmpty)

        let uncategorized = picks.switchingSidebar(to: .uncategorized)
        XCTAssertNil(uncategorized.pick)
        XCTAssertEqual(uncategorized.unsetDimensions, [.collection])
        XCTAssertEqual(uncategorized.libraryIDs, ["A"])
    }

    func testSwitchingToCollectionKeepsScope() {
        var filter = AssetFilter()
        filter.libraryIDs = ["A"]
        filter.kinds = [2]
        let collection = filter.switchingSidebar(to: .all, collectionID: "col-9")
        XCTAssertEqual(collection.collectionIDs, ["col-9"])
        XCTAssertTrue(collection.kinds.isEmpty)
        XCTAssertEqual(collection.libraryIDs, ["A"])
    }

    func testClearingFiltersKeepsDirectoryScope() {
        var filter = AssetFilter()
        filter.libraryIDs = ["A"]
        filter.searchText = "x"
        filter.kinds = [2]
        let cleared = filter.clearingFilters
        XCTAssertEqual(cleared.libraryIDs, ["A"])
        XCTAssertTrue(cleared.searchText.isEmpty)
        XCTAssertTrue(cleared.kinds.isEmpty)
        var expected = AssetFilter()
        expected.libraryIDs = ["A"]
        XCTAssertEqual(cleared, expected)
    }

    func testDirectoryScopeIsNotCountedAsFilter() {
        var filter = AssetFilter()
        filter.libraryIDs = ["A"]
        XCTAssertTrue(filter.isEmpty, "目录作用域是上下文，不应被当成用户筛选条件")
        XCTAssertEqual(filter.activeCount, 0)
    }
}
