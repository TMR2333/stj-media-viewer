import AVFoundation
import AppKit
import STJCore
import SwiftUI

/// 全局试听播放器（音效库、网格卡片、检视区共用）：
/// 同一时刻只播放一个音频，AVAudioPlayer 解码，定时器推进进度。
@MainActor
final class AudioPreviewPlayer: NSObject, ObservableObject {
    static let shared = AudioPreviewPlayer()

    @Published private(set) var currentURL: URL?
    @Published private(set) var currentName: String = ""
    @Published private(set) var isPlaying = false
    @Published private(set) var progress: Double = 0
    @Published private(set) var currentTime: Double = 0
    @Published private(set) var duration: Double = 0

    private var player: AVAudioPlayer?
    private var timer: Timer?
    private let delegateProxy = PlayerDelegateProxy()

    override init() {
        super.init()
        delegateProxy.owner = self
    }

    func isPlaying(_ url: URL) -> Bool {
        currentURL == url && isPlaying
    }

    /// 播放 / 暂停切换；若当前正在播放同一素材则暂停，否则从头播放该素材。
    func toggle(_ url: URL, name: String? = nil, durationHint: Double? = nil) {
        if currentURL == url, let player {
            if player.isPlaying {
                player.pause()
                isPlaying = false
                stopTimer()
            } else {
                player.play()
                isPlaying = true
                startTimer()
            }
            return
        }
        play(url, name: name, durationHint: durationHint)
    }

    func play(_ url: URL, name: String? = nil, durationHint: Double? = nil) {
        stop()
        do {
            let player = try AVAudioPlayer(contentsOf: url)
            player.delegate = delegateProxy
            player.prepareToPlay()
            player.play()
            self.player = player
            currentURL = url
            currentName = name ?? url.lastPathComponent
            duration = player.duration > 0 ? player.duration : (durationHint ?? 0)
            currentTime = 0
            progress = 0
            isPlaying = true
            startTimer()
        } catch {
            AppLog.error("音频试听失败：\(url.lastPathComponent) — \(error.localizedDescription)")
            currentURL = nil
            currentName = ""
            isPlaying = false
            progress = 0
        }
    }

    func pause() {
        player?.pause()
        isPlaying = false
        stopTimer()
    }

    func stop() {
        player?.stop()
        player = nil
        stopTimer()
        if currentURL != nil {
            isPlaying = false
            currentTime = 0
            progress = 0
            duration = 0
            currentURL = nil
            currentName = ""
        }
    }

    func seek(to seconds: Double) {
        guard let player else { return }
        let clamped = min(max(seconds, 0), max(player.duration, 0.01))
        player.currentTime = clamped
        currentTime = clamped
        duration = max(player.duration, 0.01)
        progress = clamped / duration
    }

    func seek(progress value: Double) {
        guard let player, player.duration > 0 else { return }
        seek(to: min(max(value, 0), 1) * player.duration)
    }

    fileprivate func playbackFinished() {
        isPlaying = false
        stopTimer()
        progress = 1
        currentTime = duration
    }

    private func startTimer() {
        stopTimer()
        let timer = Timer(timeInterval: 0.1, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.tick() }
        }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    private func stopTimer() {
        timer?.invalidate()
        timer = nil
    }

    private func tick() {
        guard let player else { return }
        currentTime = player.currentTime
        duration = max(player.duration, 0.01)
        progress = min(max(player.currentTime / duration, 0), 1)
        if !player.isPlaying && isPlaying {
            isPlaying = false
            stopTimer()
        }
    }

    private final class PlayerDelegateProxy: NSObject, AVAudioPlayerDelegate {
        weak var owner: AudioPreviewPlayer?
        func audioPlayerDidFinishPlaying(_ player: AVAudioPlayer, successfully flag: Bool) {
            Task { @MainActor in owner?.playbackFinished() }
        }
        func audioPlayerDecodeErrorDidOccur(_ player: AVAudioPlayer, error: Error?) {
            Task { @MainActor in owner?.pause() }
        }
    }
}

// MARK: - 波形加载器

/// 波形生成调度：限制同时解码的音频数量（十几张卡片同时整段解码会抢满 CPU，
/// 界面看起来就是「一直转圈」），并把峰值落盘缓存，二次打开音效库直接命中。
@MainActor
final class WaveformLoader {
    static let shared = WaveformLoader()

    private let limit = 3
    private var running = 0
    private var queue: [CheckedContinuation<Void, Never>] = []
    private var cache: [String: CGImage] = [:]

    var cacheDirectory: URL {
        WorkspacePaths.directory.appendingPathComponent("Cache", isDirectory: true)
    }

    func image(for url: URL) async -> CGImage? {
        if let cached = cache[url.path] { return cached }
        await acquire()
        defer { release() }
        let cacheDirectory = self.cacheDirectory
        let generated = await Task.detached(priority: .utility) {
            AudioSupport.waveformImage(for: url,
                                       buckets: 120,
                                       size: CGSize(width: 560, height: 200),
                                       cacheDirectory: cacheDirectory)
        }.value
        if let generated { cache[url.path] = generated }
        return generated
    }

    private func acquire() async {
        if running < limit {
            running += 1
            return
        }
        await withCheckedContinuation { continuation in
            queue.append(continuation)
        }
    }

    private func release() {
        if queue.isEmpty {
            running -= 1
        } else {
            queue.removeFirst().resume()
        }
    }
}

// MARK: - 波形视图

/// 音频波形缩略图：后台线程生成，成功后显示；生成失败时回退为波形图标。
struct AudioWaveformView: View {
    var url: URL
    var tint: Color = .secondary
    @State private var image: CGImage?
    @State private var failed = false

    var body: some View {
        ZStack {
            if let image {
                Image(decorative: image, scale: 1)
                    .resizable()
                    .renderingMode(.template)
                    .foregroundStyle(tint)
                    .aspectRatio(contentMode: .fit)
            } else if failed {
                Image(systemName: "waveform")
                    .font(.system(size: 20, weight: .light))
                    .foregroundStyle(.tertiary)
            } else {
                ProgressView().controlSize(.small)
            }
        }
        .task(id: url) {
            // 波形图按模板图渲染：形状来自 alpha，颜色交给 foregroundStyle，
            // 这样浅色/深色外观都能自动适配（不能把 SwiftUI 的 .secondary 转成 CGColor，
            // 层级样式在 CGColor 下解析不可靠，浅色外观会变成白色而看不见）。
            let result = await WaveformLoader.shared.image(for: url)
            if Task.isCancelled { return }
            image = result
            failed = result == nil
        }
    }
}