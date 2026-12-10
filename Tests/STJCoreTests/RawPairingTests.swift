import XCTest
import ImageIO
import UniformTypeIdentifiers
@testable import STJCore

/// M7-3 手动配对 RAW+JPG 的测试：全部在临时目录里伪造文件，不碰 `.testdata`。
final class RawPairingTests: XCTestCase {
    private var directories: [URL] = []

    override func tearDown() {
        for directory in directories { try? FileManager.default.removeItem(at: directory) }
        directories = []
        super.tearDown()
    }

    // MARK: - 辅助

    private func makeDirectory() throws -> URL {
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("stj-pair-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        directories.append(directory)
        return directory.resolvingSymlinksInPath().standardizedFileURL
    }

    /// ImageIO 能打开的最小 JPEG（RAW 文件也用 JPEG 字节，扫描器按内容识别）。
    @discardableResult
    private func writeJPEG(_ name: String, in directory: URL) throws -> URL {
        let width = 16, height = 16
        guard let context = CGContext(data: nil, width: width, height: height,
                                      bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
            throw XCTSkip("无法创建位图上下文")
        }
        context.setFillColor(CGColor(red: 0.3, green: 0.5, blue: 0.7, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        guard let image = context.makeImage() else { throw XCTSkip("无法生成位图") }
        let url = directory.appendingPathComponent(name)
        guard let dest = CGImageDestinationCreateWithURL(url as CFURL, UTType.jpeg.identifier as CFString, 1, nil) else {
            throw XCTSkip("无法写 JPEG")
        }
        CGImageDestinationAddImage(dest, image, nil)
        guard CGImageDestinationFinalize(dest) else { throw XCTSkip("JPEG 写入失败") }
        return url
    }

    private func writeText(_ name: String, in directory: URL, text: String = "xmp") throws -> URL {
        let url = directory.appendingPathComponent(name)
        try Data(text.utf8).write(to: url)
        return url
    }

    private func asset(at url: URL, kind: Int = 1) -> Asset {
        Asset(path: url.path, fileName: url.lastPathComponent, kind: kind,
              formatCode: url.pathExtension.lowercased())
    }

    private func exists(_ url: URL) -> Bool {
        FileManager.default.fileExists(atPath: url.path)
    }

    // MARK: - 基础

    func testJpegAndRawClassification() {
        let jpg = asset(at: URL(fileURLWithPath: "/tmp/IMG_0001.jpg"))
        let png = asset(at: URL(fileURLWithPath: "/tmp/IMG_0002.png"))
        let raw = asset(at: URL(fileURLWithPath: "/tmp/IMG_0003.CR3"))
        let video = asset(at: URL(fileURLWithPath: "/tmp/clip.MOV"), kind: 2)

        XCTAssertTrue(RawPairing.jpegAssets(in: [png, raw, jpg, video]).contains { $0.fileName == "IMG_0001.jpg" })
        XCTAssertEqual(RawPairing.jpegAssets(in: [png, raw, jpg, video]).first?.fileName, "IMG_0001.jpg",
                       "JPG 应排在其它普通图片之前")
        XCTAssertTrue(RawPairing.isRaw(raw))
        XCTAssertFalse(RawPairing.isRaw(jpg))
        XCTAssertFalse(RawPairing.jpegAssets(in: [raw, video]).contains { RawPairing.isRaw($0) })
    }

    func testPairRenamesRawAndFollowsSidecar() throws {
        let directory = try makeDirectory()
        _ = try writeJPEG("IMG_0001.jpg", in: directory)
        let rawURL = try writeJPEG("DSC_0001.CR3", in: directory)
        let sidecar = try writeText("DSC_0001.xmp", in: directory)
        let jpgAsset = asset(at: directory.appendingPathComponent("IMG_0001.jpg"))
        let rawAsset = asset(at: rawURL)

        let report = RawPairing.pair(jpgs: [jpgAsset], raws: [rawAsset])

        XCTAssertEqual(report.renamed, 1)
        XCTAssertTrue(report.issues.isEmpty, report.issues.joined(separator: "；"))
        let target = try XCTUnwrap(report.relocated[rawAsset.id])
        XCTAssertEqual(target.lastPathComponent, "IMG_0001.CR3")
        XCTAssertTrue(exists(target), "RAW 应改名到 JPG 基名")
        XCTAssertFalse(exists(rawURL), "旧 RAW 名字不应残留")
        let newSidecar = directory.appendingPathComponent("IMG_0001.xmp")
        XCTAssertTrue(exists(newSidecar), "边车应跟随 RAW 改名")
        XCTAssertFalse(exists(sidecar), "旧边车名字不应残留")
        XCTAssertEqual(report.movedSidecars.map(\.lastPathComponent), ["IMG_0001.xmp"])
    }

    func testAlreadyPairedRawIsSkipped() throws {
        let directory = try makeDirectory()
        _ = try writeJPEG("IMG_0001.jpg", in: directory)
        let rawURL = try writeJPEG("IMG_0001.CR3", in: directory)
        let jpgAsset = asset(at: directory.appendingPathComponent("IMG_0001.jpg"))
        let rawAsset = asset(at: rawURL)

        let report = RawPairing.pair(jpgs: [jpgAsset], raws: [rawAsset])

        XCTAssertEqual(report.renamed, 0)
        XCTAssertEqual(report.skipped, 1)
        XCTAssertTrue(report.relocated.isEmpty)
        XCTAssertTrue(exists(rawURL), "已同名配对的 RAW 不应被改动")
    }

    func testConflictUsesOneBasedSuffix() throws {
        let directory = try makeDirectory()
        _ = try writeJPEG("IMG_0001.jpg", in: directory)
        let rawURL = try writeJPEG("DSC_0001.CR3", in: directory)
        _ = try writeJPEG("IMG_0001.CR3", in: directory)   // 目录里已有同名 RAW

        let jpgAsset = asset(at: directory.appendingPathComponent("IMG_0001.jpg"))
        let rawAsset = asset(at: rawURL)

        let report = RawPairing.pair(jpgs: [jpgAsset], raws: [rawAsset])

        XCTAssertEqual(report.renamed, 1)
        let target = try XCTUnwrap(report.relocated[rawAsset.id])
        XCTAssertEqual(target.lastPathComponent, "IMG_0001 (1).CR3", "冲突从 (1) 开始，与 Windows 一致")
        XCTAssertTrue(exists(target))
        XCTAssertTrue(exists(directory.appendingPathComponent("IMG_0001.CR3")), "原有同名文件不能被覆盖")
    }

    func testConflictingSidecarIsNotOverwritten() throws {
        let directory = try makeDirectory()
        _ = try writeJPEG("IMG_0001.jpg", in: directory)
        let rawURL = try writeJPEG("DSC_0001.CR3", in: directory)
        let oldSidecar = try writeText("DSC_0001.xmp", in: directory, text: "old")
        let occupiedSidecar = try writeText("IMG_0001.xmp", in: directory, text: "occupied")

        let report = RawPairing.pair(jpgs: [asset(at: directory.appendingPathComponent("IMG_0001.jpg"))],
                                     raws: [asset(at: rawURL)])

        XCTAssertEqual(report.renamed, 1, "边车目标已存在不阻塞 RAW 改名")
        XCTAssertEqual(try String(contentsOf: occupiedSidecar, encoding: .utf8), "occupied", "目标边车不能被覆盖")
        XCTAssertTrue(exists(oldSidecar), "无法跟随的旧边车保持原样（可用「找回未转移的 XMP」再修）")
        XCTAssertTrue(report.movedSidecars.isEmpty)
    }

    func testRawInOtherDirectoryGetsIssue() throws {
        let first = try makeDirectory()
        let second = try makeDirectory()
        _ = try writeJPEG("IMG_0001.jpg", in: first)
        let rawURL = try writeJPEG("DSC_0001.CR3", in: second)

        let report = RawPairing.pair(jpgs: [asset(at: first.appendingPathComponent("IMG_0001.jpg"))],
                                     raws: [asset(at: rawURL)])

        XCTAssertEqual(report.renamed, 0)
        XCTAssertEqual(report.issues.count, 1)
        XCTAssertTrue(report.issues[0].contains("没有选中的 JPG"))
        XCTAssertTrue(exists(rawURL), "跨目录时不应擅自移动 RAW")
    }

    func testNoJpegMasterIsReported() throws {
        let directory = try makeDirectory()
        let rawURL = try writeJPEG("DSC_0001.CR3", in: directory)
        let report = RawPairing.pair(jpgs: [], raws: [asset(at: rawURL)])
        XCTAssertEqual(report.renamed, 0)
        XCTAssertTrue(report.issues.first?.contains("主文件") == true)
    }

    func testNoRawIsReported() throws {
        let directory = try makeDirectory()
        _ = try writeJPEG("IMG_0001.jpg", in: directory)
        let report = RawPairing.pair(jpgs: [asset(at: directory.appendingPathComponent("IMG_0001.jpg"))], raws: [])
        XCTAssertEqual(report.renamed, 0)
        XCTAssertTrue(report.issues.first?.contains("RAW") == true)
    }

    func testVideoIsNeverUsedAsMaster() throws {
        let directory = try makeDirectory()
        _ = try writeJPEG("IMG_0001.jpg", in: directory)
        let rawURL = try writeJPEG("DSC_0001.CR3", in: directory)
        let video = asset(at: URL(fileURLWithPath: "/tmp/clip.mov"), kind: 2)

        let rawAsset = asset(at: rawURL)
        let report = RawPairing.pair(jpgs: [video, asset(at: directory.appendingPathComponent("IMG_0001.jpg"))],
                                     raws: [rawAsset])

        XCTAssertEqual(report.renamed, 1)
        XCTAssertEqual(report.relocated[rawAsset.id]?.lastPathComponent, "IMG_0001.CR3",
                       "视频不能被当成配对主文件")
    }

    func testMultipleJpegsDistributeRawsInSameDirectory() throws {
        let directory = try makeDirectory()
        let a = try writeJPEG("A.jpg", in: directory)
        let b = try writeJPEG("B.jpg", in: directory)
        let x = try writeJPEG("X.CR3", in: directory)
        let y = try writeJPEG("Y.CR3", in: directory)

        let report = RawPairing.pair(jpgs: [asset(at: a), asset(at: b)], raws: [asset(at: x), asset(at: y)])

        XCTAssertEqual(report.renamed, 2)
        XCTAssertTrue(report.issues.isEmpty, report.issues.joined(separator: "；"))
        XCTAssertTrue(exists(directory.appendingPathComponent("A.CR3")))
        XCTAssertTrue(exists(directory.appendingPathComponent("B.CR3")))
        XCTAssertFalse(exists(x))
        XCTAssertFalse(exists(y))
    }

    // MARK: - catalog 回写

    func testCatalogPathIsRewrittenAfterPairing() throws {
        let root = try makeDirectory()
        let media = root.appendingPathComponent("media", isDirectory: true)
        try FileManager.default.createDirectory(at: media, withIntermediateDirectories: true)
        _ = try writeJPEG("IMG_0001.jpg", in: media)
        _ = try writeJPEG("DSC_0001.CR3", in: media)
        try writeText("DSC_0001.xmp", in: media, text: "<x:xmpmeta/>")

        _ = try Importer.importFolder(root)
        let catalog = try Catalog(directory: root)
        let before = try catalog.loadAssets(limit: 20)
        let jpgAsset = try XCTUnwrap(before.first { $0.fileName == "IMG_0001.jpg" })
        let rawAsset = try XCTUnwrap(before.first { $0.fileName == "DSC_0001.CR3" })

        let report = RawPairing.pair(jpgs: [jpgAsset], raws: [rawAsset])
        XCTAssertEqual(report.renamed, 1)
        let target = try XCTUnwrap(report.relocated[rawAsset.id])
        XCTAssertTrue(exists(target))
        XCTAssertTrue(exists(media.appendingPathComponent("IMG_0001.xmp")))

        try catalog.updateLocations(report.relocated, relativeTo: root)
        let after = try catalog.loadAssets(limit: 20)
        let updated = try XCTUnwrap(after.first { $0.id == rawAsset.id })
        XCTAssertEqual(URL(fileURLWithPath: updated.path).resolvingSymlinksInPath().path,
                       target.resolvingSymlinksInPath().path)
        XCTAssertEqual(updated.fileName, "IMG_0001.CR3")
        XCTAssertNotNil(updated.relativePath, "回写后应保留相对路径")
        XCTAssertTrue(updated.hasJpegSibling, "改名后扫码查询应能看到 RAW+JPG 配对角标")
    }
}