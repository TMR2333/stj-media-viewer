import XCTest
@testable import STJCore

/// 位置文本、逆地理缓存/节流、批量元数据补丁落库。
final class PlaceMetadataTests: XCTestCase {

    // MARK: - 临时库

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
            .appendingPathComponent("stj-place-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        temporaryDirectories.append(directory)
        let databaseURL = directory.appendingPathComponent("catalog.db")
        let database = try Database(path: databaseURL.path, readOnly: false)
        try CatalogSchema.create(in: database)
        let catalog = try Catalog(databaseURL: databaseURL)
        return (catalog, directory)
    }

    @discardableResult
    private func insertAsset(_ directory: URL, id: String,
                             country: String? = nil, province: String? = nil, city: String? = nil,
                             keywords: String = "[]") throws -> String {
        let fullPath = "\(directory.path)/\(id).jpg"
        let databaseURL = directory.appendingPathComponent("catalog.db")
        let database = try Database(path: databaseURL.path, readOnly: false)
        let insert = try database.prepare("""
        INSERT INTO assets (id, full_path, file_name, kind, format_code, country, province, city, keywords_json)
        VALUES (?, ?, ?, 1, 'jpg', ?, ?, ?, ?);
        """)
        try insert.bindAll([id, fullPath, "\(id).jpg", country, province, city, keywords])
        _ = try insert.step()
        return fullPath
    }

    private func asset(_ catalog: Catalog, id: String) throws -> Asset {
        let assets = try catalog.loadAssets(limit: 500)
        return try XCTUnwrap(assets.first { $0.id == id }, "临时库缺少素材 \(id)")
    }

    // MARK: - placeText / placePath

    func testPlaceTextJoinsNonEmptySegmentsWithUnderscore() throws {
        let (catalog, directory) = try makeTempCatalog()
        try insertAsset(directory, id: "full", country: "中国", province: "浙江省", city: "杭州市")
        try insertAsset(directory, id: "no-province", country: "日本", province: nil, city: "东京")
        try insertAsset(directory, id: "city-only", country: nil, province: nil, city: "上海")
        try insertAsset(directory, id: "blank", country: "  ", province: "", city: nil)

        let full = try asset(catalog, id: "full")
        XCTAssertEqual(full.placeText, "中国_浙江省_杭州市")
        XCTAssertEqual(full.placePath, "中国/浙江省/杭州市")
        XCTAssertEqual(full.placeComponents, ["中国", "浙江省", "杭州市"])
        XCTAssertEqual(full.locationText, "中国 · 浙江省 · 杭州市", "空间分隔的展示文本保持原样")

        XCTAssertEqual(try asset(catalog, id: "no-province").placeText, "日本_东京", "空省份应跳过")
        XCTAssertEqual(try asset(catalog, id: "city-only").placeText, "上海")
        let blank = try asset(catalog, id: "blank")
        XCTAssertEqual(blank.placeText, "", "全空白时 placeText 为空而不是下划线")
        XCTAssertEqual(blank.locationText, "—")
    }

    func testOrganizerTemplateSupportsPlaceToken() throws {
        let (catalog, directory) = try makeTempCatalog()
        try insertAsset(directory, id: "org", country: "中国", province: "浙江省", city: "杭州市")
        let target = try asset(catalog, id: "org")
        let rules = OrganizeRules(template: "{place}/{name}.{ext}")
        let path = rules.relativePath(for: target)
        XCTAssertTrue(path.hasPrefix("中国_浙江省_杭州市/"), "整理模板应支持 {place}，实际：\(path)")
        XCTAssertTrue(path.hasSuffix("org.jpg"), "扩展名应保留，实际：\(path)")
    }

    // MARK: - 坐标文本校验

    func testCoordinateInputParsesAndValidates() {
        XCTAssertEqual(CoordinateInput.parseLatitude(""), .empty)
        XCTAssertEqual(CoordinateInput.parseLatitude("   "), .empty)
        XCTAssertEqual(CoordinateInput.parseLatitude("31.2304"), .valid(31.2304))
        XCTAssertEqual(CoordinateInput.parseLatitude("-90"), .valid(-90))
        XCTAssertEqual(CoordinateInput.parseLatitude("90"), .valid(90))
        XCTAssertEqual(CoordinateInput.parseLatitude("90.1"), .invalid)
        XCTAssertEqual(CoordinateInput.parseLatitude("abc"), .invalid)
        XCTAssertEqual(CoordinateInput.parseLatitude("－31.5"), .valid(-31.5), "全角负号应容错")
        XCTAssertEqual(CoordinateInput.parseLongitude("180"), .valid(180))
        XCTAssertEqual(CoordinateInput.parseLongitude("-180.0001"), .invalid)
        XCTAssertEqual(CoordinateInput.parseLongitude("121。4737"), .valid(121.4737), "中文句号应容错")
        XCTAssertEqual(CoordinateInput.parseLongitude("nan"), .invalid)
        XCTAssertNil(CoordinateInput.parseLongitude("200").value)
        XCTAssertTrue(CoordinateInput.parseLongitude("200").isInvalid)
    }

    // MARK: - 逆地理补全

    private final class StubLookup: PlaceLookup {
        var calls: [String] = []
        var result: Result<PlaceInfo?, Error> = .success(PlaceInfo(country: "中国", province: "上海市", city: "上海市"))

        func lookupPlace(latitude: Double, longitude: Double) async throws -> PlaceInfo? {
            calls.append(GeoGrid.key(latitude: latitude, longitude: longitude))
            return try result.get()
        }
    }

    private struct LookupError: Error {}

    func testReverseGeocoderCachesByHundredMeterGrid() async {
        let stub = StubLookup()
        let geocoder = ReverseGeocoder(lookup: stub, minimumInterval: 0)
        let first = await geocoder.place(latitude: 31.230416, longitude: 121.473701)
        // 同一网格内（0.001 度 ≈ 100 米）不应重复请求。
        let second = await geocoder.place(latitude: 31.23049, longitude: 121.47379)
        XCTAssertEqual(stub.calls.count, 1, "同一 100 米网格应命中缓存")
        XCTAssertEqual(first, second)
        XCTAssertEqual(geocoder.cachedCount, 1)

        // 邻格（经度跨过 0.001 边界）才会再查一次。
        _ = await geocoder.place(latitude: 31.2315, longitude: 121.473701)
        XCTAssertEqual(stub.calls.count, 2)
    }

    func testReverseGeocoderSilentlySwallowsFailures() async {
        let stub = StubLookup()
        stub.result = .failure(LookupError())
        let geocoder = ReverseGeocoder(lookup: stub, minimumInterval: 0)
        let info = await geocoder.place(latitude: 31.230416, longitude: 121.473701)
        XCTAssertNil(info, "失败应静默返回 nil")
        // 失败也写入负缓存，避免同一网格反复请求。
        _ = await geocoder.place(latitude: 31.230416, longitude: 121.473701)
        XCTAssertEqual(stub.calls.count, 1)
    }

    func testReverseGeocoderRejectsInvalidCoordinates() async {
        let stub = StubLookup()
        let geocoder = ReverseGeocoder(lookup: stub, minimumInterval: 0)
        let outOfRange = await geocoder.place(latitude: 91, longitude: 0)
        XCTAssertNil(outOfRange)
        let notANumber = await geocoder.place(latitude: .nan, longitude: 0)
        XCTAssertNil(notANumber)
        XCTAssertTrue(stub.calls.isEmpty)
    }

    func testReverseGeocoderThrottlesRequests() async {
        let stub = StubLookup()
        let geocoder = ReverseGeocoder(lookup: stub, minimumInterval: 0.12)
        let start = Date()
        _ = await geocoder.place(latitude: 31.230416, longitude: 121.473701)
        _ = await geocoder.place(latitude: 31.240416, longitude: 121.483701)
        let elapsed = Date().timeIntervalSince(start)
        XCTAssertEqual(stub.calls.count, 2)
        XCTAssertGreaterThanOrEqual(elapsed, 0.10, "第二次请求应被节流至少 minimumInterval")
    }

    func testPlaceEnricherOnlyFillsBlankFields() {
        let info = PlaceInfo(country: "中国", province: "上海市", city: "上海市")
        let patch = PlaceEnricher.patch(for: info,
                                        currentCountry: "中国",
                                        currentProvince: nil,
                                        currentCity: " ",
                                        overwrite: false)
        if case .unchanged = patch.country {
            // 已有国家保留
        } else {
            XCTFail("已有国家不应被覆盖")
        }
        guard case let .set(province) = patch.province else {
            return XCTFail("空省份应补全")
        }
        XCTAssertEqual(province, "上海市")
        guard case let .set(city) = patch.city else {
            return XCTFail("空白城市应补全")
        }
        XCTAssertEqual(city, "上海市")

        let overwritePatch = PlaceEnricher.patch(for: info,
                                                 currentCountry: "日本",
                                                 currentProvince: "东京都",
                                                 currentCity: "东京",
                                                 overwrite: true)
        XCTAssertEqual(overwritePatch.country.valueForTest, "中国")
        XCTAssertEqual(overwritePatch.province.valueForTest, "上海市")
        XCTAssertEqual(overwritePatch.city.valueForTest, "上海市")
    }

    // MARK: - 批量补丁落库

    func testBatchPatchWritesAllSupportedFields() throws {
        let (catalog, directory) = try makeTempCatalog()
        try insertAsset(directory, id: "b1", city: "上海", keywords: "[\"夜景\"]")
        try insertAsset(directory, id: "b2", keywords: "[]")

        let captured = Date(timeIntervalSince1970: 1_700_000_000)
        var patch = AssetPatch()
        patch.capturedAt = .set(captured)
        patch.cameraMake = .set("Canon")
        patch.deviceKey = .set("EOS R5")
        patch.title = .set("外滩夜景")
        patch.latitude = .set(31.230416)
        patch.longitude = .set(121.473701)
        patch.keywordsAdd = ["夜景", "建筑"]
        patch.customFields = .set(["机位": "外滩", "来源": "手动"])

        try catalog.update(patch: patch, ids: ["b1", "b2"])

        let b1 = try asset(catalog, id: "b1")
        XCTAssertEqual(b1.capturedAt, captured, "拍摄时间应写入（秒级）")
        XCTAssertEqual(b1.cameraMake, "Canon")
        XCTAssertEqual(b1.deviceKey, "EOS R5")
        XCTAssertEqual(b1.title, "外滩夜景")
        XCTAssertEqual(b1.latitude, 31.230416)
        XCTAssertEqual(b1.longitude, 121.473701)
        XCTAssertEqual(b1.keywords, ["夜景", "建筑"], "追加关键词应去重并保留原有顺序")
        XCTAssertEqual(b1.capturedDay, Self.dayFormatter.string(from: captured))

        // asset_custom：两个维度都应落库。
        let database = try Database(path: directory.appendingPathComponent("catalog.db").path, readOnly: true)
        let rows = try database.query("SELECT dimension, value FROM asset_custom WHERE asset_id = 'b1' ORDER BY dimension;") {
            ($0.string(0) ?? "", $0.string(1) ?? "")
        }
        XCTAssertEqual(rows.map(\.0), ["机位", "来源"])
        XCTAssertEqual(rows.map(\.1), ["外滩", "手动"])

        // 再写一次：自定义维度覆盖 + 空值删除。
        var second = AssetPatch()
        second.customFields = .set(["机位": "陆家嘴", "来源": ""])
        try catalog.update(patch: second, ids: ["b1"])
        let database2 = try Database(path: directory.appendingPathComponent("catalog.db").path, readOnly: true)
        let rows2 = try database2.query("SELECT dimension, value FROM asset_custom WHERE asset_id = 'b1';") {
            ($0.string(0) ?? "", $0.string(1) ?? "")
        }
        XCTAssertEqual(rows2.map(\.0), ["机位"], "空值应删除维度")
        XCTAssertEqual(rows2.map(\.1), ["陆家嘴"])
    }

    func testBatchPatchReplacesKeywordsAndClearsText() throws {
        let (catalog, directory) = try makeTempCatalog()
        try insertAsset(directory, id: "c1", city: "上海", keywords: "[\"旧词\"]")

        var replace = AssetPatch()
        replace.keywords = .set(["新词A", "新词B"])
        replace.title = .clear
        replace.city = .clear
        try catalog.update(patch: replace, ids: ["c1"])

        let cleared = try asset(catalog, id: "c1")
        XCTAssertEqual(cleared.keywords, ["新词A", "新词B"])
        XCTAssertNil(cleared.city)
        XCTAssertNil(cleared.title)
    }

    func testBatchPatchClearsCoordinatesAndCapturedTime() throws {
        let (catalog, directory) = try makeTempCatalog()
        try insertAsset(directory, id: "d1")
        var set = AssetPatch()
        set.latitude = .set(10.5)
        set.longitude = .set(20.5)
        set.capturedAt = .set(Date(timeIntervalSince1970: 1_700_000_000))
        try catalog.update(patch: set, ids: ["d1"])

        var clear = AssetPatch()
        clear.latitude = .clear
        clear.longitude = .clear
        clear.capturedAt = .clear
        try catalog.update(patch: clear, ids: ["d1"])

        let cleared = try asset(catalog, id: "d1")
        XCTAssertNil(cleared.latitude)
        XCTAssertNil(cleared.longitude)
        XCTAssertNil(cleared.capturedAt)
        XCTAssertNil(cleared.capturedDay)
    }

    private static let dayFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(secondsFromGMT: 0)
        formatter.dateFormat = "yyyy-MM-dd"
        return formatter
    }()
}

private extension PatchValue where Value == String {
    var valueForTest: String? {
        if case let .set(value) = self { return value }
        return nil
    }
}