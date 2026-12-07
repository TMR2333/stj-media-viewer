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

    /// 生成波形缩略图（透明底 + 底部对齐的竖条）。结果按「路径 + 桶数 + 尺寸」缓存。
    public static func waveformImage(
        for url: URL,
        buckets: Int = 140,
        size: CGSize = CGSize(width: 560, height: 240),
        tint: CGColor = CGColor(gray: 0.35, alpha: 1)
    ) -> CGImage? {
        let key = "\(url.path)|\(buckets)|\(Int(size.width))x\(Int(size.height))" as NSString
        if let cached = waveformCache.object(forKey: key) { return cached.image }

        guard let samples = amplitudeBuckets(of: url, buckets: buckets), !samples.isEmpty else {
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
            context.fill(CGRect(x: x, y: center - barHeight / 2, width: barWidth, height: barHeight))
        }
        guard let image = context.makeImage() else { return nil }
        waveformCache.setObject(CGImageBox(image), forKey: key)
        return image
    }

    /// 读取音频 PCM 数据并压缩为若干振幅桶（0…1）。读取失败返回 nil。
    static func amplitudeBuckets(of url: URL, buckets: Int) -> [Float]? {
        let asset = AVURLAsset(url: url)
        guard let track = asset.tracks(withMediaType: .audio).first else { return nil }
        guard let reader = try? AVAssetReader(asset: asset) else { return nil }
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

        var raw: [Int16] = []
        while reader.status == .reading {
            guard let buffer = output.copyNextSampleBuffer() else { break }
            guard let block = CMSampleBufferGetDataBuffer(buffer) else { continue }
            let length = CMBlockBufferGetDataLength(block)
            guard length > 0 else { continue }
            var data = [Int16](repeating: 0, count: length / 2)
            let status = data.withUnsafeMutableBytes { pointer -> OSStatus in
                CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: length, destination: pointer.baseAddress!)
            }
            guard status == noErr else { continue }
            raw.append(contentsOf: data)
        }
        reader.cancelReading()
        guard raw.count >= buckets else { return nil }

        // 逐桶取峰值，再做一次轻量平滑，避免波形过于锯齿。
        var result = [Float](repeating: 0, count: buckets)
        let step = Double(raw.count) / Double(buckets)
        for index in 0..<buckets {
            let start = Int(Double(index) * step)
            let end = min(Int(Double(index + 1) * step), raw.count)
            var peak: Int32 = 0
            var cursor = start
            while cursor < end {
                peak = max(peak, abs(Int32(raw[cursor])))
                cursor += 1
            }
            result[index] = Float(peak) / 32768.0
        }
        // 归一化，让安静素材也看得清波形。
        if let maxValue = result.max(), maxValue > 0.001 {
            let scale = min(1.0 / maxValue, 6)
            result = result.map { min($0 * scale, 1) }
        }
        return result
    }
}