// 整理/改名后 XMP 跟随 + 找回未转移的 XMP（M7-2）测试。
//
// 覆盖：边车命名规则（同主名 / 全名式 / 大写扩展名 / 第三方边车后缀）；
// Organizer 复制/移动时跟随边车、冲突改名后边车用新主名、无侧车不凭空创建；
// 「找回」在目标目录内按模糊匹配（去 " (n)"、忽略大小写与扩展名）改名孤立 .xmp，
// 目标已存在 / 多候选 / 无候选时保守不动。
// 素材全部现场生成在临时目录，不触碰 .testdata。

import Foundation
import XCTest
@testable import STJCore

final class XMPFollowTests: XCTestCase {

    private var root: URL!

    override func setUpWithError() throws {
        root = URL(fileURLWithPath: NSTemporaryDirectory())
            .appendingPathComponent("stj-xmp-follow-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        if let root { try? FileManager.default.removeItem(at: root) }
    }

    // MARK: - 夹具

    private func makeAsset(at url: URL, rating: Int = 4) -> Asset {
        Asset(path: url.path,
              fileName: url.lastPathComponent,
              formatCode: url.pathExtension.lowercased(),
              width: 32,
              height: 32,
              country: "中国",
              province: "上海",
              city: "上海",
              latitude: 31.2342,
              longitude: 121.5012,
              title: "外滩夜景",
              caption: "黄昏后的黄浦江",
              keywords: ["上海", "夜景"],
              rating: rating,
              colorLabel: "蓝")
    }

    @discardableResult
    private func writeFile(named name: String, in directory: URL, bytes: String = "media") throws -> URL {
        let url = directory.appendingPathComponent(name)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(),
                                                withIntermediateDirectories: true)
        try Data(bytes.utf8).write(to: url)
        return url
    }

    @discardableResult
    private func writeSidecar(for mediaURL: URL, rating: Int = 4) throws -> URL {
        try XMPWriter.write(XMPSidecarFields(asset: makeAsset(at: mediaURL, rating: rating)),
                            forMediaURL: mediaURL)
    }

    private func makeDirectory(_ name: String) throws -> URL {
        let url = root.appendingPathComponent(name, isDirectory: true)
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    // MARK: - XMPFiles 命名规则

    func testNormalizedStemDropsConflictSuffixAndCase() {
        XCTAssertEqual(XMPFiles.normalizedStem("A (1).jpg"), "a")
        XCTAssertEqual(XMPFiles.normalizedStem("A(2).JPG"), "a")
        XCTAssertEqual(XMPFiles.normalizedStem("A（3）.CR3"), "a")
        XCTAssertEqual(XMPFiles.normalizedStem("  IMG_0001  .jpg"), "img_0001")
        XCTAssertEqual(XMPFiles.normalizedStem("外滩夜景 (12).png"), "外滩夜景")
        XCTAssertEqual(XMPFiles.normalizedStem("DSC0001.xmp"), "dsc0001")
    }

    func testSidecarCandidatesPreferStemThenFullName() {
        let media = root.appendingPathComponent("A.jpg")
        let names = XMPFiles.sidecarCandidates(forMedia: media).map(\.lastPathComponent)
        XCTAssertEqual(names, ["A.xmp", "A.XMP", "A.jpg.xmp", "A.jpg.XMP"])
        XCTAssertEqual(XMPFiles.sidecarCandidates(forMedia: media, fileName: "A.jpg").count, 4)
    }

    func testFollowSidecarsRenamesAllKnownSuffixes() throws {
        let sourceDirectory = try makeDirectory("src")
        let destinationDirectory = try makeDirectory("dst")
        let source = try writeFile(named: "A.jpg", in: sourceDirectory)
        let xmp = try writeSidecar(for: source, rating: 5)
        try writeFile(named: "A.jpg.acr", in: sourceDirectory, bytes: "acr")
        try writeFile(named: "A.xmp.bak", in: sourceDirectory, bytes: "bak")

        let destination = destinationDirectory.appendingPathComponent("B.jpg")
        let produced = try XMPFiles.followSidecars(from: source, to: destination, copy: false)
        let names = Set(produced.map(\.lastPathComponent))
        XCTAssertEqual(names, ["B.xmp", "B.jpg.acr", "B.xmp.bak"])
        XCTAssertFalse(FileManager.default.fileExists(atPath: xmp.path))
        for name in names {
            XCTAssertTrue(FileManager.default.fileExists(atPath: destinationDirectory.appendingPathComponent(name).path), name)
        }
        XCTAssertEqual(XMPReader.metadata(forFileAt: destination)?.rating, 5)
    }

    func testFollowSidecarsSkipsExistingTarget() throws {
        let sourceDirectory = try makeDirectory("src")
        let destinationDirectory = try makeDirectory("dst")
        let source = try writeFile(named: "A.jpg", in: sourceDirectory)
        try writeSidecar(for: source, rating: 1)
        try writeSidecar(for: destinationDirectory.appendingPathComponent("B.jpg"), rating: 5)

        let destination = destinationDirectory.appendingPathComponent("B.jpg")
        let produced = try XMPFiles.followSidecars(from: source, to: destination, copy: false)
        XCTAssertTrue(produced.isEmpty)
        // 目标边车保持原样，源边车没被覆盖/删除。
        XCTAssertEqual(XMPReader.metadata(forFileAt: destination)?.rating, 5)
        XCTAssertTrue(FileManager.default.fileExists(atPath: sourceDirectory.appendingPathComponent("A.xmp").path))
    }

    // MARK: - Organizer 跟随

    func testOrganizerMoveFollowsSidecarWithConflictSuffix() throws {
        let sourceDirectory = try makeDirectory("src")
        let destinationDirectory = try makeDirectory("dst")
        let source = try writeFile(named: "IMG_0001.jpg", in: sourceDirectory)
        try writeSidecar(for: source, rating: 4)
        // 目标已有同名文件 → 整理时自动改名。
        try writeFile(named: "IMG_0001.jpg", in: destinationDirectory, bytes: "existing")

        let asset = makeAsset(at: source, rating: 4)
        let rules = OrganizeRules(template: "{original}", conflictPolicy: .autoRename)
        let summary = Organizer.perform(assets: [asset],
                                        to: destinationDirectory,
                                        mode: .move,
                                        rules: rules)
        XCTAssertEqual(summary.moved, 1)
        XCTAssertEqual(summary.xmpFollowed, 1)
        XCTAssertEqual(summary.xmpWritten, 1)
        XCTAssertTrue(summary.xmpIssues.isEmpty, "\(summary.xmpIssues)")

        let renamed = destinationDirectory.appendingPathComponent("IMG_0001 (2).jpg")
        let renamedSidecar = destinationDirectory.appendingPathComponent("IMG_0001 (2).xmp")
        XCTAssertTrue(FileManager.default.fileExists(atPath: renamed.path))
        XCTAssertTrue(FileManager.default.fileExists(atPath: renamedSidecar.path))
        XCTAssertFalse(FileManager.default.fileExists(atPath: source.appendingPathComponent("IMG_0001.xmp").path))
        let metadata = XMPReader.metadata(forFileAt: renamed)
        XCTAssertEqual(metadata?.rating, 4)
        XCTAssertEqual(metadata?.city, "上海")
        XCTAssertEqual(metadata?.latitude ?? 0, 31.2342, accuracy: 0.0001)
    }

    func testOrganizerCopyCopiesSidecarAndKeepsSource() throws {
        let sourceDirectory = try makeDirectory("src")
        let destinationDirectory = try makeDirectory("dst")
        let source = try writeFile(named: "A.jpg", in: sourceDirectory)
        try writeSidecar(for: source, rating: 3)

        let asset = makeAsset(at: source, rating: 3)
        let rules = OrganizeRules(template: "copied-{name}.{ext}", conflictPolicy: .autoRename)
        let summary = Organizer.perform(assets: [asset],
                                        to: destinationDirectory,
                                        mode: .copy,
                                        rules: rules)
        XCTAssertEqual(summary.copied, 1)
        XCTAssertEqual(summary.xmpFollowed, 1)
        XCTAssertTrue(FileManager.default.fileExists(atPath: sourceDirectory.appendingPathComponent("A.xmp").path))

        let copied = destinationDirectory.appendingPathComponent("copied-A.jpg")
        let copiedSidecar = destinationDirectory.appendingPathComponent("copied-A.xmp")
        XCTAssertTrue(FileManager.default.fileExists(atPath: copiedSidecar.path))
        XCTAssertEqual(XMPReader.metadata(forFileAt: copied)?.rating, 3)
    }

    func testOrganizerWithoutSidecarDoesNotCreateOne() throws {
        let sourceDirectory = try makeDirectory("src")
        let destinationDirectory = try makeDirectory("dst")
        let source = try writeFile(named: "B.jpg", in: sourceDirectory)
        let asset = makeAsset(at: source)
        let summary = Organizer.perform(assets: [asset],
                                        to: destinationDirectory,
                                        mode: .copy,
                                        rules: OrganizeRules(template: "{original}", conflictPolicy: .autoRename))
        XCTAssertEqual(summary.copied, 1)
        XCTAssertEqual(summary.xmpFollowed, 0)
        XCTAssertEqual(summary.xmpWritten, 0)
        XCTAssertFalse(FileManager.default.fileExists(atPath: destinationDirectory.appendingPathComponent("B.xmp").path))
    }

    // MARK: - 找回未转移的 XMP

    func testRepairRenamesOrphanXMPWithConflictSuffix() throws {
        let directory = try makeDirectory("library")
        let media = try writeFile(named: "外滩 (1).jpg", in: directory)
        // 旧版整理留下的边车仍叫原名。
        try XMPWriter.write(XMPSidecarFields(asset: makeAsset(at: media, rating: 5)),
                            forMediaURL: directory.appendingPathComponent("外滩.jpg"))

        let report = XMPRepairService.repair(inDirectory: directory)
        XCTAssertEqual(report.scannedXMP, 1)
        XCTAssertEqual(report.orphans, 1)
        XCTAssertEqual(report.renamed, 1)
        XCTAssertEqual(report.unmatched, 0)
        XCTAssertEqual(report.details.first?.target, "外滩 (1).xmp")
        XCTAssertFalse(FileManager.default.fileExists(atPath: directory.appendingPathComponent("外滩.xmp").path))
        XCTAssertEqual(XMPReader.metadata(forFileAt: media)?.rating, 5)
    }

    func testRepairKeepsCorrectlyPairedSidecar() throws {
        let directory = try makeDirectory("library")
        let media = try writeFile(named: "C.jpg", in: directory)
        try writeSidecar(for: media, rating: 2)

        let report = XMPRepairService.repair(inDirectory: directory)
        XCTAssertEqual(report.scannedXMP, 1)
        XCTAssertEqual(report.orphans, 0)
        XCTAssertEqual(report.renamed, 0)
        XCTAssertTrue(report.details.isEmpty)
        XCTAssertEqual(XMPReader.metadata(forFileAt: media)?.rating, 2)
    }

    func testRepairDoesNotOverwriteExistingSidecar() throws {
        let directory = try makeDirectory("library")
        let media = try writeFile(named: "D (1).jpg", in: directory)
        try writeSidecar(for: media, rating: 5) // D (1).xmp
        try XMPWriter.write(XMPSidecarFields(asset: makeAsset(at: directory.appendingPathComponent("D.jpg"), rating: 1)),
                            forMediaURL: directory.appendingPathComponent("D.jpg")) // 孤立 D.xmp

        let report = XMPRepairService.repair(inDirectory: directory)
        XCTAssertEqual(report.orphans, 1)
        XCTAssertEqual(report.alreadyThere, 1)
        XCTAssertEqual(report.renamed, 0)
        XCTAssertEqual(XMPReader.metadata(forFileAt: media)?.rating, 5)
    }

    func testRepairLeavesUnmatchedOrphan() throws {
        let directory = try makeDirectory("library")
        try writeFile(named: "Lonely.xmp", in: directory, bytes: "<x:xmpmeta/>")

        let report = XMPRepairService.repair(inDirectory: directory)
        XCTAssertEqual(report.scannedXMP, 1)
        XCTAssertEqual(report.orphans, 1)
        XCTAssertEqual(report.unmatched, 1)
        XCTAssertTrue(FileManager.default.fileExists(atPath: directory.appendingPathComponent("Lonely.xmp").path))
    }

    func testRepairIsAmbiguousWhenMultipleMediaShareNormalizedStem() throws {
        let directory = try makeDirectory("library")
        try writeFile(named: "E (1).jpg", in: directory)
        try writeFile(named: "E (2).jpg", in: directory)
        try writeFile(named: "E.xmp", in: directory, bytes: "<x:xmpmeta/>")

        let report = XMPRepairService.repair(inDirectory: directory)
        XCTAssertEqual(report.unmatched, 1)
        XCTAssertEqual(report.renamed, 0)
        XCTAssertTrue(FileManager.default.fileExists(atPath: directory.appendingPathComponent("E.xmp").path))
    }

    func testRepairWalksSubdirectoriesAndIgnoresCase() throws {
        let nested = try makeDirectory("library/2026/上海")
        let media = try writeFile(named: "dsc_0001.CR3", in: nested)
        // 先生成合法边车，再改成大写扩展名（模拟第三方工具写法）。
        let sidecar = try writeSidecar(for: media, rating: 4)
        try FileManager.default.moveItem(at: sidecar,
                                         to: nested.appendingPathComponent("DSC_0001.XMP"))

        let report = XMPRepairService.repair(inDirectory: root)
        // 大小写与扩展名不同不影响判定 → 正常配对，无需改名。
        XCTAssertEqual(report.scannedXMP, 1)
        XCTAssertEqual(report.orphans, 0)
        XCTAssertEqual(report.renamed, 0)
        XCTAssertEqual(XMPReader.metadata(forFileAt: media)?.rating, 4)
    }

    func testRepairMovesFullNameSidecarToStemWhenMediaRenamed() throws {
        let directory = try makeDirectory("library")
        let media = try writeFile(named: "Vacation (1).PNG", in: directory)
        // Lightroom/ExifTool 的全名式边车 `vacation.png.xmp`，但素材已经带冲突后缀。
        let valid = try writeSidecar(for: media, rating: 3)
        try FileManager.default.moveItem(at: valid,
                                         to: directory.appendingPathComponent("vacation.png.xmp"))

        let report = XMPRepairService.repair(inDirectory: directory)
        XCTAssertEqual(report.orphans, 1)
        XCTAssertEqual(report.renamed, 1)
        let target = directory.appendingPathComponent("Vacation (1).xmp")
        XCTAssertTrue(FileManager.default.fileExists(atPath: target.path))
        XCTAssertFalse(FileManager.default.fileExists(atPath: directory.appendingPathComponent("vacation.png.xmp").path))
        XCTAssertEqual(XMPReader.metadata(forFileAt: media)?.rating, 3)
    }
}