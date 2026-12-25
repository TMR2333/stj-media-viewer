import CoreGraphics
import Foundation

/// 预览图内存缓存：关闭重开、←/→ 切换、相邻素材预取共用。
///
/// 只保留最近几张全尺寸解码结果（默认 4 张），避免把上百 MB 的位图常驻内存；
/// 所有状态由内部锁保护，可从任意线程访问。
final class PreviewImageCache: @unchecked Sendable {
    static let shared = PreviewImageCache()

    private let lock = NSLock()
    private var images: [String: CGImage] = [:]
    private var order: [String] = []
    private var inflight: Set<String> = []
    private let limit = 4

    func image(forPath path: String) -> CGImage? {
        lock.lock()
        defer { lock.unlock() }
        return images[path]
    }

    func store(_ image: CGImage, forPath path: String) {
        lock.lock()
        defer { lock.unlock() }
        images[path] = image
        order.removeAll { $0 == path }
        order.append(path)
        while order.count > limit {
            let oldest = order.removeFirst()
            images.removeValue(forKey: oldest)
        }
    }

    /// 开始预取：已有缓存或已在预取中时返回 false，避免重复解码。
    func beginPrefetch(_ path: String) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        if images[path] != nil || inflight.contains(path) { return false }
        inflight.insert(path)
        return true
    }

    func endPrefetch(_ path: String) {
        lock.lock()
        defer { lock.unlock() }
        inflight.remove(path)
    }

    func clear() {
        lock.lock()
        defer { lock.unlock() }
        images.removeAll()
        order.removeAll()
        inflight.removeAll()
    }
}
