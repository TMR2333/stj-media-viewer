// XMP 写入 / 回读（M7-1）测试。
//
// 覆盖：写边车 → XMPReader 回读全部字段（含 GPS）；DMS 文本往返；
// 无坐标时不写 GPS（并清掉旧值）；合并时保留未知命名空间/属性；
// MediaScanner 扫描时用 sidecar GPS 补足内嵌 EXIF 缺失的坐标。
// 素材全部现场生成在临时目录，不触碰 .testdata。

import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers
import XCTest
@testable import STJCore

final class XMPWriterTests: XCTestCase {

    private var directory: URL!

    override func setUpWithError() throws {
        directory = URL(fileURLWithPath: NSTemporaryDirectory())
            .appendingPathComponent("stj-xmp-writer-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        if let directory { try? FileManager.default.removeItem(at: directory) }
    }

    // MARK: - 夹具

    private func makeAsset(
        name: String = "IMG_0001.jpg",
        rating: Int = 3,
        latitude: Double? = nil,
        longitude: Double? = nil
    ) -> Asset {
        Asset(path: directory.appendingPathComponent(name).path,
              fileName: name,
              formatCode: "jpeg",
              width: 32,
              height: 32,
              capturedAt: Date(timeIntervalSince1970: 1_790_000_000),
              country: "中国",
              province: "上海",
              city: "上海",
              latitude: latitude,
              longitude: longitude,
              title: "外滩夜景",
              caption: "黄昏后的黄浦江",
              keywords: ["上海", "夜景"],
              rating: rating,
              colorLabel: "蓝")
    }

    /// 生成 32×32 纯色 PNG（MediaScanner 需要 ImageIO 能打开的图）。
    @discardableResult
    private func writePNG(named name: String) throws -> URL {
        let width = 32, height = 32
        guard let context = CGContext(data: nil, width: width, height: height,
                                      bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
            throw XCTSkip("无法创建位图上下文")
        }
        context.setFillColor(CGColor(red: 0.2, green: 0.4, blue: 0.8, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        guard let image = context.makeImage() else { throw XCTSkip("无法生成位图") }
        let url = directory.appendingPathComponent(name)
        guard let dest = CGImageDestinationCreateWithURL(url as CFURL, UTType.png.identifier as CFString, 1, nil) else {
            throw XCTSkip("无法写 PNG")
        }
        CGImageDestinationAddImage(dest, image, nil)
        guard CGImageDestinationFinalize(dest) else { throw XCTSkip("PNG 写入失败") }
        return url
    }

    // MARK: - DMS

    func testDMSTextMatchesWindowsFormat() {
        // Windows XmpWriter.FormatDms：`{度},{分:0.######}{半球}`。
        XCTAssertEqual(XMPCoordinate.formatDMS(31.234567, positive: "N", negative: "S"), "31,14.07402N")
        XCTAssertEqual(XMPCoordinate.formatDMS(-31.234567, positive: "N", negative: "S"), "31,14.07402S")
        XCTAssertEqual(XMPCoordinate.formatDMS(121.5, positive: "E", negative: "W"), "121,30E")
        XCTAssertEqual(XMPCoordinate.formatDMS(-0.5, positive: "E", negative: "W"), "0,30W")
        XCTAssertEqual(XMPCoordinate.formatDMS(0, positive: "N", negative: "S"), "0,0N")
    }

    func testDMSParsingAcceptsCommonWriteFormats() {
        // 十进制度数文本（ExifTool 常见）
        XCTAssertEqual(XMPCoordinate.parseDMS("31.234567")!, 31.234567, accuracy: 1e-9)
        XCTAssertEqual(XMPCoordinate.parseDMS("-31.234567")!, -31.234567, accuracy: 1e-9)
        // 度分文本（STJ / Windows 写出的格式）
        XCTAssertEqual(XMPCoordinate.parseDMS("31,14.07402N")!, 31.234567, accuracy: 1e-6)
        XCTAssertEqual(XMPCoordinate.parseDMS("121,28.422W")!, -121.4737, accuracy: 1e-6)
        // 度分秒符号写法
        XCTAssertEqual(XMPCoordinate.parseDMS("31°14'4.44\"N")!, 31.234567, accuracy: 1e-5)
        XCTAssertEqual(XMPCoordinate.parseDMS("S31,14.07402")!, -31.234567, accuracy: 1e-6)
        XCTAssertNil(XMPCoordinate.parseDMS(""))
        XCTAssertNil(XMPCoordinate.parseDMS("not-a-coordinate"))
    }

    func testDMSRoundTrip() {
        for value in [31.234567, -31.234567, 121.4737, -121.4737, 0.0, 89.999999, -0.0001] {
            let positive: Character = value < 0 ? "S" : "N"
            let negative: Character = value < 0 ? "S" : "N"
            let text = XMPCoordinate.formatDMS(value, positive: positive, negative: negative)
            let parsed = XMPCoordinate.parseDMS(text)
            XCTAssertNotNil(parsed, "无法解析 \(text)")
            XCTAssertEqual(parsed!, value, accuracy: 1e-6, "往返偏移：\(text)")
        }
    }

    // MARK: - 写入 + 回读

    func testWriteThenReadBackAllFields() throws {
        let asset = makeAsset(latitude: 31.234567, longitude: 121.4737)
        let url = try XMPWriter.write(for: [asset])
        XCTAssertEqual(url.count, 1)
        XCTAssertEqual(url[0].lastPathComponent, "IMG_0001.xmp")
        XCTAssertTrue(FileManager.default.fileExists(atPath: url[0].path))

        let metadata = try XCTUnwrap(XMPReader.metadata(forFileAt: asset.fileURL))
        XCTAssertEqual(metadata.rating, 3)
        XCTAssertEqual(metadata.colorLabel, "蓝")
        XCTAssertEqual(metadata.title, "外滩夜景")
        XCTAssertEqual(metadata.caption, "黄昏后的黄浦江")
        XCTAssertEqual(metadata.keywords, ["上海", "夜景"])
        XCTAssertEqual(metadata.city, "上海")
        XCTAssertEqual(metadata.province, "上海")
        XCTAssertEqual(metadata.country, "中国")
        XCTAssertEqual(try XCTUnwrap(metadata.latitude), 31.234567, accuracy: 1e-6)
        XCTAssertEqual(try XCTUnwrap(metadata.longitude), 121.4737, accuracy: 1e-6)
        XCTAssertFalse(metadata.isEmpty)

        let text = try String(contentsOf: url[0], encoding: .utf8)
        XCTAssertTrue(text.contains("<exif:GPSLatitude>31,14.07402N</exif:GPSLatitude>"))
        XCTAssertTrue(text.contains("<exif:GPSLongitude>121,28.422E</exif:GPSLongitude>"))
        XCTAssertTrue(text.contains("<dc:title>"))
        XCTAssertTrue(text.contains("<dc:creator>") == false, "没有作者时不写空 creator")
    }

    func testWriteRoundTripPreservesCreator() throws {
        var fields = XMPSidecarFields(asset: makeAsset())
        fields.creator = "张伟"
        try XMPWriter.write(fields, forMediaURL: makeAsset().fileURL)

        let metadata = try XCTUnwrap(XMPReader.metadata(forFileAt: makeAsset().fileURL))
        XCTAssertEqual(metadata.creator, "张伟")

        // 第二次写不含 creator 的字段（Asset 没有作者列）：应保留旧 creator。
        try XMPWriter.write(XMPSidecarFields(asset: makeAsset()), forMediaURL: makeAsset().fileURL)
        let again = try XCTUnwrap(XMPReader.metadata(forFileAt: makeAsset().fileURL))
        XCTAssertEqual(again.creator, "张伟", "dc:creator 不应因为重写而丢失")
    }

    // MARK: - 无坐标

    func testWriteWithoutCoordinatesOmitsAndClearsGPS() throws {
        let asset = makeAsset(latitude: nil, longitude: nil)
        let url = try XMPWriter.write(for: [asset])
        let text = try String(contentsOf: url[0], encoding: .utf8)
        XCTAssertFalse(text.contains("exif:GPSLatitude"), "没有坐标时不应写 GPS")
        XCTAssertFalse(text.contains("exif:GPSLongitude"))
        let metadata = try XCTUnwrap(XMPReader.metadata(forFileAt: asset.fileURL))
        XCTAssertNil(metadata.latitude)
        XCTAssertNil(metadata.longitude)

        // 先写好坐标再“清空”坐标：合并时应移除旧 GPS，保持库与边车一致。
        try XMPWriter.write(XMPSidecarFields(asset: makeAsset(latitude: 31.2, longitude: 121.4)),
                            forMediaURL: asset.fileURL)
        try XMPWriter.write(XMPSidecarFields(asset: makeAsset(latitude: nil, longitude: nil)),
                            forMediaURL: asset.fileURL)
        let cleared = try String(contentsOf: url[0], encoding: .utf8)
        XCTAssertFalse(cleared.contains("exif:GPSLatitude"), "清空坐标后旧 GPS 应被移除")
    }

    // MARK: - 合并保留未知字段

    func testWriteMergesAndKeepsUnknownAttributesAndNamespaces() throws {
        let asset = makeAsset(latitude: 31.2, longitude: 121.4)
        let sidecar = directory.appendingPathComponent("IMG_0001.xmp")
        let existing = """
        <?xpacket begin="\u{FEFF}" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about=""
            xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
            xmlns:stj="http://stj.example/ns/1.0/"
            xmp:Rating="1"
            crs:Version="16.2"
            stj:Theme="城市夜景">
           <crs:HasSettings>false</crs:HasSettings>
           <stj:ImportedBy>Lightroom</stj:ImportedBy>
          </rdf:Description>
         </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """
        try existing.write(to: sidecar, atomically: true, encoding: .utf8)

        try XMPWriter.write(XMPSidecarFields(asset: asset), forMediaURL: asset.fileURL)
        let merged = try String(contentsOf: sidecar, encoding: .utf8)

        // 管理字段用新值覆盖（旧属性形式的 xmp:Rating="1" 被替换为元素形式 3）。
        XCTAssertFalse(merged.contains("xmp:Rating=\"1\""), "旧评分属性应被替换")
        XCTAssertTrue(merged.contains("<xmp:Rating>3</xmp:Rating>"))
        // 未知命名空间声明、属性、元素全部保留。
        XCTAssertTrue(merged.contains("xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\""))
        XCTAssertTrue(merged.contains("xmlns:stj=\"http://stj.example/ns/1.0/\""))
        XCTAssertTrue(merged.contains("crs:Version=\"16.2\""))
        XCTAssertTrue(merged.contains("stj:Theme=\"城市夜景\""))
        XCTAssertTrue(merged.contains("<crs:HasSettings>false</crs:HasSettings>"))
        XCTAssertTrue(merged.contains("<stj:ImportedBy>Lightroom</stj:ImportedBy>"))
        // 合并后仍是可解析的合法 XML，且读到新值。
        let metadata = try XCTUnwrap(XMPReader.parse(try Data(contentsOf: sidecar)))
        XCTAssertEqual(metadata.rating, 3)
    }

    func testWriteIsIdempotentAcrossRepeatedWrites() throws {
        let asset = makeAsset(latitude: 31.234567, longitude: 121.4737)
        let url = try XMPWriter.write(for: [asset])
        let first = try String(contentsOf: url[0], encoding: .utf8)
        // 时间戳会变，这里只比较去掉元数据日期后的正文。
        try XMPWriter.write(for: [asset])
        let second = try String(contentsOf: url[0], encoding: .utf8)
        let strip = { (text: String) in
            text.replacingOccurrences(of: #"<xmp:(MetadataDate|ModifyDate)>[^<]*</xmp:\1>"#,
                                      with: "", options: .regularExpression)
        }
        XCTAssertEqual(strip(first), strip(second), "重复写入不应叠加重复属性")
    }

    // MARK: - 扫描时合并 sidecar GPS

    func testScannerFillsMissingGPSFromSidecar() throws {
        let png = try writePNG(named: "IMG_0002.png")
        // 先写一个只有 GPS 的边车（模拟外部工具写出的 RAW 边车）。
        let gpsOnly = """
        <?xpacket begin="\u{FEFF}" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about="" xmlns:exif="http://ns.adobe.com/exif/1.0/">
           <exif:GPSLatitude>31,14.07402N</exif:GPSLatitude>
           <exif:GPSLongitude>121,28.422E</exif:GPSLongitude>
          </rdf:Description>
         </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """
        try gpsOnly.write(to: directory.appendingPathComponent("IMG_0002.xmp"),
                          atomically: true, encoding: .utf8)

        let result = MediaScanner.scan(root: directory, libraryID: "test")
        let scanned = try XCTUnwrap(result.assets.first { $0.fileName == "IMG_0002.png" })
        XCTAssertEqual(try XCTUnwrap(scanned.latitude), 31.234567, accuracy: 1e-6)
        XCTAssertEqual(try XCTUnwrap(scanned.longitude), 121.4737, accuracy: 1e-6)
        _ = png
    }

    func testScannerDoesNotOverwriteEmbeddedEXIFWithSidecar() throws {
        // 内嵌坐标优先：P3 PNG 没有 EXIF，但这里验证“只补缺失的一半”的语义：
        // 边车只有纬度时，经度保持 nil。
        try writePNG(named: "IMG_0003.png")
        let partial = """
        <x:xmpmeta xmlns:x="adobe:ns:meta/">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about="" xmlns:exif="http://ns.adobe.com/exif/1.0/"
            exif:GPSLatitude="31,14.07402N"/>
         </rdf:RDF>
        </x:xmpmeta>
        """
        try partial.write(to: directory.appendingPathComponent("IMG_0003.xmp"),
                          atomically: true, encoding: .utf8)
        let result = MediaScanner.scan(root: directory, libraryID: "test")
        let scanned = try XCTUnwrap(result.assets.first { $0.fileName == "IMG_0003.png" })
        XCTAssertEqual(try XCTUnwrap(scanned.latitude), 31.234567, accuracy: 1e-6)
        XCTAssertNil(scanned.longitude)
    }
}