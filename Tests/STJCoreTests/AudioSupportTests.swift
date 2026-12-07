// 音效库核心测试：音频扩展名、时长探测、波形桶、波形图与扫描分类。
//
// 测试素材在临时目录里现场生成（纯 Swift 写 8kHz/16bit 单声道 WAV），
// 不依赖仓库里的 fixture，也不需要 ffmpeg。

import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers
import XCTest
@testable import STJCore

final class AudioSupportTests: XCTestCase {

    private var directory: URL!

    override func setUpWithError() throws {
        directory = URL(fileURLWithPath: NSTemporaryDirectory())
            .appendingPathComponent("stj-audio-tests-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        if let directory { try? FileManager.default.removeItem(at: directory) }
    }

    // MARK: - 夹具

    /// 生成 1 秒 8kHz 单声道 16bit PCM WAV（带 3Hz 包络，便于波形桶有起伏）。
    @discardableResult
    private func writeSineWave(named name: String, duration: Double = 1.0, frequency: Double = 440) throws -> URL {
        let sampleRate = 8000
        let frames = Int(Double(sampleRate) * duration)
        var samples = [Int16](repeating: 0, count: frames)
        for index in 0..<frames {
            let t = Double(index) / Double(sampleRate)
            let envelope = 0.35 + 0.65 * abs(sin(2 * Double.pi * 1.5 * t))
            samples[index] = Int16(sin(2 * Double.pi * frequency * t) * envelope * 0.9 * 32767)
        }
        let payload = samples.withUnsafeBufferPointer { Data(buffer: $0) }
        let dataBytes = UInt32(payload.count)
        let byteRate = UInt32(sampleRate * 2)
        var data = Data()
        data.append(contentsOf: Array("RIFF".utf8))
        data.append(littleEndian: 36 + dataBytes)
        data.append(contentsOf: Array("WAVEfmt ".utf8))
        data.append(littleEndian: UInt32(16))
        data.append(littleEndian: UInt16(1))                 // PCM
        data.append(littleEndian: UInt16(1))                 // mono
        data.append(littleEndian: UInt32(sampleRate))
        data.append(littleEndian: byteRate)
        data.append(littleEndian: UInt16(2))                 // block align
        data.append(littleEndian: UInt16(16))                // bits
        data.append(contentsOf: Array("data".utf8))
        data.append(littleEndian: dataBytes)
        data.append(payload)
        let url = directory.appendingPathComponent(name)
        try data.write(to: url)
        return url
    }

    /// 生成 32×32 的纯色 PNG，用于验证图片与音频混扫。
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

    // MARK: - 扩展名

    func testAudioExtensionRecognition() {
        for ext in ["wav", "mp3", "m4a", "aac", "flac", "ogg", "opus", "aiff", "aif", "wma", "caf", "WAV", "Mp3"] {
            XCTAssertTrue(AudioSupport.isAudio(extension: ext), "\(ext) 应识别为音频")
        }
        for ext in ["jpg", "heic", "cr3", "mov", "mp4", "", "txt", "db"] {
            XCTAssertFalse(AudioSupport.isAudio(extension: ext), "\(ext) 不应识别为音频")
        }
        XCTAssertEqual(MediaScanner.audioExtensions, AudioSupport.extensions)
        XCTAssertTrue(MediaScanner.audioExtensions.isDisjoint(with: MediaScanner.imageExtensions))
        XCTAssertTrue(MediaScanner.audioExtensions.isDisjoint(with: MediaScanner.videoExtensions))
    }

    // MARK: - 时长

    func testDurationProbe() throws {
        let url = try writeSineWave(named: "one-second.wav", duration: 1.0)
        let duration = try XCTUnwrap(AudioSupport.duration(of: url))
        XCTAssertEqual(duration, 1.0, accuracy: 0.15)
    }

    func testDurationNilForNonAudio() throws {
        let url = directory.appendingPathComponent("broken.wav")
        try Data("not audio".utf8).write(to: url)
        XCTAssertNil(AudioSupport.duration(of: url))
    }

    // MARK: - 波形

    func testAmplitudeBuckets() throws {
        let url = try writeSineWave(named: "buckets.wav")
        let buckets = try XCTUnwrap(AudioSupport.amplitudeBuckets(of: url, buckets: 48))
        XCTAssertEqual(buckets.count, 48)
        XCTAssertTrue(buckets.allSatisfy { $0 >= 0 && $0 <= 1 })
        XCTAssertGreaterThan(buckets.max() ?? 0, 0.9, "归一化后峰值应接近 1")
        XCTAssertGreaterThan(Set(buckets).count, 3, "带包络的音频应有多档振幅")
    }

    func testAmplitudeBucketsReturnNilForUnreadable() {
        let url = directory.appendingPathComponent("missing.wav")
        XCTAssertNil(AudioSupport.amplitudeBuckets(of: url, buckets: 16))
    }

    func testWaveformImage() throws {
        let url = try writeSineWave(named: "waveform.wav")
        let image = try XCTUnwrap(AudioSupport.waveformImage(for: url, buckets: 32, size: CGSize(width: 320, height: 80)))
        XCTAssertEqual(image.width, 320)
        XCTAssertEqual(image.height, 80)
        // 二次调用命中 NSCache，仍返回可用的图。
        XCTAssertNotNil(AudioSupport.waveformImage(for: url, buckets: 32, size: CGSize(width: 320, height: 80)))
    }

    // MARK: - 扫描分类

    func testScannerClassifiesAudio() throws {
        try writeSineWave(named: "音效.wav")
        try writePNG(named: "picture.png")
        let result = MediaScanner.scan(root: directory, libraryID: "LIB")
        XCTAssertEqual(result.failures, [])
        XCTAssertEqual(result.assets.count, 2)
        let audio = try XCTUnwrap(result.assets.first { $0.formatCode == "wav" })
        XCTAssertEqual(audio.kind, 3)
        XCTAssertEqual(audio.path.lastPathComponent, "音效.wav")
        XCTAssertGreaterThan(audio.durationSeconds ?? 0, 0.5)
        let image = try XCTUnwrap(result.assets.first { $0.formatCode == "png" })
        XCTAssertEqual(image.kind, 1)
    }

    func testIsAudioFlagOnAsset() {
        let audio = Asset(id: "A", libraryID: "L", path: "/tmp/a.wav",
                          fileName: "a.wav", relativePath: "a.wav",
                          kind: 3, formatCode: "wav", capturedAt: Date())
        XCTAssertTrue(audio.isAudio)
        XCTAssertFalse(audio.isVideo)
        XCTAssertEqual(audio.kindText, "音频")

        let video = Asset(id: "V", libraryID: "L", path: "/tmp/v.mov",
                          fileName: "v.mov", relativePath: "v.mov",
                          kind: 2, formatCode: "mov", capturedAt: Date())
        XCTAssertTrue(video.isVideo)
        XCTAssertEqual(video.kindText, "视频")

        let image = Asset(id: "I", libraryID: "L", path: "/tmp/i.jpg",
                          fileName: "i.jpg", relativePath: "i.jpg",
                          kind: 1, formatCode: "jpg", capturedAt: Date())
        XCTAssertEqual(image.kindText, "图片")
        XCTAssertFalse(image.isAudio)
    }
}

// MARK: - 小工具

private extension Data {
    mutating func append(littleEndian value: UInt32) {
        var v = value.littleEndian
        Swift.withUnsafeBytes(of: &v) { append(contentsOf: $0) }
    }

    mutating func append(littleEndian value: UInt16) {
        var v = value.littleEndian
        Swift.withUnsafeBytes(of: &v) { append(contentsOf: $0) }
    }
}