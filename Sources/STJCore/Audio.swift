import AVFoundation
import CoreGraphics
import Foundation

/// 音频素材支持：扩展名识别、时长探测与波形图生成（不依赖 AppKit，macOS / iOS 通用）。
public enum AudioSupport {
    /// 与 Windows 版 `SoundService.AudioExtensions` 保持一致的音频扩展名集合。
    public static let extensions: Set<String> = [
        "wav", "mp3", "m4a", "aac", "flac", "ogg", "opus", "aiff", "aif", "wma", "caf"
    ]

    public static func isAudio(extension ext: String) -> Bool {
        extensions.contains(ext.lowercased())
    }

    /// 探测音频时长（秒）。优先 AVAudioPlayer（解码支持最广的常见格式），失败再退回 AVURLAsset。
    public static func duration(of url: URL) -> Double? {
        if let player = try? AVAudioPlayer(contentsOf: url), player.duration > 0 {
            return player.duration
        }
        let asset = AVURLAsset(url: url)
        let seconds = CMTimeGetSeconds(asset.duration)
        guard seconds.isFinite, seconds > 0 else { return nil }
        return seconds
    }

    // MARK: - 波形

    private static let waveformCache = NSCache<NSString, CGImageBox>()

    private final class CGImageBox {
        let image: CGImage
        init(_ image: CGImage) { self.image = image }
    }

    /// 生成波形缩略图（透明底 + 居中竖条）。结果按「路径 + 桶数 + 尺寸」缓存在内存；
    /// 传入 `cacheDirectory` 时，峰值数组也会落盘缓存，第二次打开同一素材可直接读文件。
    public static func waveformImage(
        for url: URL,
        buckets: Int = 140,
        size: CGSize = CGSize(width: 560, height: 240),
        tint: CGColor = CGColor(gray: 0.35, alpha: 1),
        cacheDirectory: URL? = nil
    ) -> CGImage? {
        let key = "\(url.path)|\(buckets)|\(Int(size.width))x\(Int(size.height))" as NSString
        if let cached = waveformCache.object(forKey: key) { return cached.image }

        guard let samples = waveformPeaks(for: url, buckets: buckets, cacheDirectory: cacheDirectory),
              !samples.isEmpty else {
            return nil
        }
        let width = max(Int(size.width), 40)
        let height = max(Int(size.height), 40)
        guard let context = CGContext(
            data: nil,
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else { return nil }

        context.setFillColor(tint)
        let gap = max(width / buckets / 3, 1)
        let barWidth = max(Double(width) / Double(buckets) - Double(gap), 1)
        let center = Double(height) / 2
        for (index, value) in samples.enumerated() {
            let strength = Double(min(max(value, 0), 1))
            let barHeight = max(strength * Double(height) * 0.92, 1.5)
            let x = Double(index) * (barWidth + Double(gap)) + Double(gap) / 2
            context.fill(CGRect(x: CGFloat(x), y: center - barHeight / 2, width: barWidth, height: barHeight))
        }
        guard let image = context.makeImage() else { return nil }
        waveformCache.setObject(CGImageBox(image), forKey: key)
        return image
    }

    /// 波形峰值（0…1）。优先读磁盘缓存（`cacheDirectory/waveforms/<sha1>.json`），
    /// 未命中时解码一次并把结果写回，避免每次打开音效库都重新解码整段音频。
    public static func waveformPeaks(
        for url: URL,
        buckets: Int = 140,
        cacheDirectory: URL? = nil
    ) -> [Float]? {
        let bucketCount = max(buckets, 1)
        var cacheURL: URL?
        if let cacheDirectory {
            let attributes = try? FileManager.default.attributesOfItem(atPath: url.path)
            let modified = (attributes?[.modificationDate] as? Date)?.timeIntervalSince1970 ?? 0
            let size = (attributes?[.size] as? NSNumber)?.int64Value ?? 0
            let digest = SHA1.hexDigest(Data("\(url.path)|\(modified)|\(size)|\(bucketCount)".utf8))
            let name = digest.map { String(format: "%02x", $0) }.joined()
            cacheURL = cacheDirectory
                .appendingPathComponent("waveforms", isDirectory: true)
                .appendingPathComponent("\(name).json")
        }
        if let cacheURL,
           let data = try? Data(contentsOf: cacheURL),
           let stored = try? JSONDecoder().decode([UInt8].self, from: data),
           stored.count == bucketCount {
            return stored.map { Float($0) / 255 }
        }
        guard let peaks = amplitudeBuckets(of: url, buckets: bucketCount) else { return nil }
        if let cacheURL {
            let quantized = peaks.map { UInt8(max(0, min(255, Int(($0 * 255).rounded())))) }
            if let data = try? JSONEncoder().encode(quantized) {
                try? FileManager.default.createDirectory(at: cacheURL.deletingLastPathComponent(),
                                                         withIntermediateDirectories: true)
                try? data.write(to: cacheURL, options: .atomic)
            }
        }
        return peaks
    }

    /// 读取音频 PCM 数据并直接按解码进度累积振幅桶（0…1）。
    /// 不再把整段样本读进数组：长音频内存恒定、分配次数少，首次生成也更快。
    static func amplitudeBuckets(of url: URL, buckets: Int) -> [Float]? {
        let bucketCount = max(buckets, 1)
        let asset = AVURLAsset(url: url)
        guard let track = asset.tracks(withMediaType: .audio).first,
              let reader = try? AVAssetReader(asset: asset) else { return nil }
        let settings: [String: Any] = [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVLinearPCMBitDepthKey: 16,
            AVLinearPCMIsFloatKey: false,
            AVLinearPCMIsBigEndianKey: false,
            AVLinearPCMIsNonInterleaved: false,
            AVSampleRateKey: 8000,
            AVNumberOfChannelsKey: 1
        ]
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: settings)
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { return nil }
        reader.add(output)
        guard reader.startReading() else { return nil }

        var result = [Float](repeating: 0, count: bucketCount)
        let estimatedTotal = max(Int(asset.duration.seconds * 8000), 1)
        var totalSamples = 0
        while reader.status == .reading {
            guard let buffer = output.copyNextSampleBuffer() else { break }
            guard let block = CMSampleBufferGetDataBuffer(buffer) else { continue }
            let length = CMBlockBufferGetDataLength(block)
            guard length >= 2 else { continue }
            let count = length / 2
            var raw = [Int16](repeating: 0, count: count)
            let copied = raw.withUnsafeMutableBytes { pointer -> Bool in
                CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: length,
                                           destination: pointer.baseAddress!) == noErr
            }
            guard copied else { continue }
            raw.withUnsafeBufferPointer { samples in
                for index in 0..<count {
                    let position = totalSamples + index
                    let bucket = min(bucketCount - 1,
                                     position * bucketCount / estimatedTotal)
                    let value = abs(Float(samples[index])) / 32768.0
                    if value > result[bucket] { result[bucket] = value }
                }
            }
            totalSamples += count
        }
        reader.cancelReading()
        guard totalSamples > 0 else { return nil }
        if let maxValue = result.max(), maxValue > 0.001 {
            let scale = min(1.0 / maxValue, 6)
            result = result.map { min($0 * scale, 1) }
        }
        return result
    }
}