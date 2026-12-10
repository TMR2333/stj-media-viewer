import XCTest
@testable import STJCore

/// P1：AI 质量分排序（NULL 排最后）与废片清理相关的目录行为。
final class QualitySortTests: XCTestCase {

    private var temporaryDirectories: [URL] = []

    override func tearDown() {
        for directory in temporaryDirectories {
            try? FileManager.default.removeItem(at: directory)
        }
        temporaryDirectories.removeAll()
        super.tearDown()
    }

    private func makeTempCatalog() throws -> (catalog: Catalog, directory: URL) {
        let directory = URL(fileURLWithPath: NSTemporaryDirectory())
            .appendingPathComponent("stj-quality-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        temporaryDirectories.append(directory)
        let databaseURL = directory.appendingPathComponent("catalog.db")
        let database = try Database(path: databaseURL.path, readOnly: false)
        try CatalogSchema.create(in: database)
        return (try Catalog(databaseURL: databaseURL), directory)
    }

    private func insertAsset(_ directory: URL, id: String, pick: Int? = nil, quality: Double? = nil) throws {
        let database = try Database(path: directory.appendingPathComponent("catalog.db").path, readOnly: false)
        let insert = try database.prepare("""
        INSERT INTO assets (id, full_path, file_name, kind, format_code, is_pick, quality_score)
        VALUES (?, ?, ?, 1, 'jpg', ?, ?);
        """)
        try insert.bindAll([id, "\(directory.path)/\(id).jpg", "\(id).jpg", pick, quality])
        _ = try insert.step()
    }

    func testSortKeyExposesQualityScore() {
        let key = SortKey(rawValue: "qualityScore")
        XCTAssertEqual(key, .qualityScore)
        XCTAssertEqual(SortKey.qualityScore.title, "AI 质量分")
        XCTAssertTrue(SortKey.allCases.contains(.qualityScore), "排序控件由 allCases 驱动，质量分必须可见")
    }

    func testQualityScoreSortKeepsNullsLastInBothDirections() throws {
        let (catalog, directory) = try makeTempCatalog()
        try insertAsset(directory, id: "high", quality: 0.9)
        try insertAsset(directory, id: "low", quality: 0.4)
        try insertAsset(directory, id: "none")

        let descending = try catalog.loadAssets(sort: SortDescriptor(key: .qualityScore, ascending: false))
        XCTAssertEqual(descending.map(\.id), ["high", "low", "none"], "降序时质量分从高到低，空值排最后")

        let ascending = try catalog.loadAssets(sort: SortDescriptor(key: .qualityScore, ascending: true))
        XCTAssertEqual(ascending.map(\.id), ["low", "high", "none"], "升序时质量分从低到高，空值仍排最后")
    }

    func testQualityScoreSurvivesCatalogPatch() throws {
        let (catalog, directory) = try makeTempCatalog()
        try insertAsset(directory, id: "scored")
        var patch = AssetPatch()
        patch.qualityScore = 0.75
        try catalog.update(patch: patch, ids: ["scored"])
        let assets = try catalog.loadAssets(sort: SortDescriptor(key: .qualityScore))
        XCTAssertEqual(assets.first?.qualityScore, 0.75)
    }

    func testDeleteRemovesRejectedRowsAndGroupMembers() throws {
        let (catalog, directory) = try makeTempCatalog()
        try insertAsset(directory, id: "keep", pick: 1, quality: 0.8)
        try insertAsset(directory, id: "reject-a", pick: 0)
        try insertAsset(directory, id: "reject-b", pick: 0)

        var filter = AssetFilter()
        filter.pick = 0
        let rejected = try catalog.loadAssets(filter: filter, includeGroupMembers: true)
        XCTAssertEqual(Set(rejected.map(\.id)), ["reject-a", "reject-b"])

        // 清理废片 = 整批 catalog.delete；保留精选与未标记素材。
        try catalog.delete(ids: rejected.map(\.id))
        let remaining = try catalog.loadAssets()
        XCTAssertEqual(remaining.map(\.id), ["keep"])
    }
}