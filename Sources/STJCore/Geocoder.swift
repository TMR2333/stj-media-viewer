import Foundation

#if canImport(CoreLocation)
import CoreLocation
#endif

// MARK: - 地点信息

/// 逆地理结果（国家 / 省份 / 城市）。任一段可为空。
public struct PlaceInfo: Equatable, Sendable {
    public var country: String?
    public var province: String?
    public var city: String?

    public init(country: String? = nil, province: String? = nil, city: String? = nil) {
        self.country = Self.clean(country)
        self.province = Self.clean(province)
        self.city = Self.clean(city)
    }

    public static let empty = PlaceInfo()

    public var isEmpty: Bool {
        country == nil && province == nil && city == nil
    }

    /// 「国家_省份_城市」，空段跳过（与 `Asset.placeText` 一致）。
    public var placeText: String {
        [country, province, city].compactMap { $0 }.joined(separator: "_")
    }

    private static func clean(_ value: String?) -> String? {
        guard let value else { return nil }
        let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? nil : trimmed
    }
}

// MARK: - 100 米网格

/// 逆地理缓存键：把经纬度按约 100 米的网格取整，同一网格只请求一次。
public enum GeoGrid {
    /// 0.001 度 ≈ 111 米（纬度方向），作为 100 米级缓存网格。
    public static let cellSize: Double = 0.001

    public static func key(latitude: Double, longitude: Double) -> String {
        let lat = Int((latitude / cellSize).rounded(.down))
        let lon = Int((longitude / cellSize).rounded(.down))
        return "\(lat)|\(lon)"
    }
}

// MARK: - 查询协议

/// 逆地理查询（可注入，测试里用桩替代 CLGeocoder）。
public protocol PlaceLookup: AnyObject {
    func lookupPlace(latitude: Double, longitude: Double) async throws -> PlaceInfo?
}

/// 系统 CLGeocoder 实现：优先使用系统反查，失败抛错由上层静默处理。
public final class ApplePlaceLookup: PlaceLookup {
    public init() {}

    public func lookupPlace(latitude: Double, longitude: Double) async throws -> PlaceInfo? {
        #if canImport(CoreLocation)
        let geocoder = CLGeocoder()
        let location = CLLocation(latitude: latitude, longitude: longitude)
        let placemarks = try await geocoder.reverseGeocodeLocation(location,
                                                                  preferredLocale: Locale(identifier: "zh_CN"))
        guard let placemark = placemarks.first else { return nil }
        let city = placemark.locality ?? placemark.subAdministrativeArea ?? placemark.administrativeArea
        let info = PlaceInfo(country: placemark.country,
                             province: placemark.administrativeArea,
                             city: city)
        return info.isEmpty ? nil : info
        #else
        return nil
        #endif
    }
}

// MARK: - 带缓存与节流的逆地理

/// 逆地理补全：100 米网格缓存 + 请求间最小间隔（节流），失败静默返回 nil。
public final class ReverseGeocoder {
    /// 缓存上限，超过后按插入顺序淘汰最早的一批。
    public static let cacheCapacity = 512
    /// 系统反查请求之间的最小间隔（秒），避免连续请求被 CLGeocoder 限流。
    public let minimumInterval: TimeInterval

    private let lookup: PlaceLookup
    private var cache: [String: PlaceInfo] = [:]
    private var cacheOrder: [String] = []
    private var lastRequestAt: Date?
    private let lock = NSLock()

    public init(lookup: PlaceLookup = ApplePlaceLookup(), minimumInterval: TimeInterval = 1.1) {
        self.lookup = lookup
        self.minimumInterval = minimumInterval
    }

    /// 已缓存的结果（不发请求）。
    public func cachedPlace(latitude: Double, longitude: Double) -> PlaceInfo? {
        lock.lock()
        defer { lock.unlock() }
        return cache[GeoGrid.key(latitude: latitude, longitude: longitude)]
    }

    public var cachedCount: Int {
        lock.lock()
        defer { lock.unlock() }
        return cache.count
    }

    public func clearCache() {
        lock.lock()
        cache.removeAll()
        cacheOrder.removeAll()
        lastRequestAt = nil
        lock.unlock()
    }

    /// 查询坐标对应的地点。失败（含限流、网络错误）静默返回 nil；同一网格只查一次。
    public func place(latitude: Double, longitude: Double) async -> PlaceInfo? {
        guard MapCoordinate.isValid(latitude: latitude, longitude: longitude) else { return nil }
        let key = GeoGrid.key(latitude: latitude, longitude: longitude)
        if let cached = cachedPlace(latitude: latitude, longitude: longitude) {
            return cached.isEmpty ? nil : cached
        }
        await waitForTurn()
        do {
            let info = try await lookup.lookupPlace(latitude: latitude, longitude: longitude)
            store(info ?? .empty, for: key)
            return (info?.isEmpty ?? true) ? nil : info
        } catch {
            // 失败静默：不打断调用方，也不写负缓存之外的日志。
            store(.empty, for: key)
            return nil
        }
    }

    private func waitForTurn() async {
        let wait: TimeInterval = {
            lock.lock()
            defer { lock.unlock() }
            guard let lastRequestAt else { return 0 }
            let elapsed = Date().timeIntervalSince(lastRequestAt)
            return max(0, minimumInterval - elapsed)
        }()
        if wait > 0 {
            try? await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
        }
        lock.lock()
        lastRequestAt = Date()
        lock.unlock()
    }

    private func store(_ info: PlaceInfo, for key: String) {
        lock.lock()
        defer { lock.unlock() }
        if cache[key] == nil {
            cacheOrder.append(key)
        }
        cache[key] = info
        if cacheOrder.count > Self.cacheCapacity {
            let overflow = cacheOrder.count - Self.cacheCapacity
            for stale in cacheOrder.prefix(overflow) {
                cache.removeValue(forKey: stale)
            }
            cacheOrder.removeFirst(overflow)
        }
    }
}

// MARK: - 把逆地理结果转成补丁

public enum PlaceEnricher {
    /// 生成地点补丁：默认只补空白字段（不覆盖用户手填），`overwrite` 强制覆盖。
    /// 只写非空字段，空值保持原样（避免把已有地点清空）。
    public static func patch(for info: PlaceInfo,
                             currentCountry: String?,
                             currentProvince: String?,
                             currentCity: String?,
                             overwrite: Bool = false) -> AssetPatch {
        var patch = AssetPatch()
        if let country = info.country,
           overwrite || (currentCountry ?? "").trimmingCharacters(in: .whitespaces).isEmpty {
            patch.country = .set(country)
        }
        if let province = info.province,
           overwrite || (currentProvince ?? "").trimmingCharacters(in: .whitespaces).isEmpty {
            patch.province = .set(province)
        }
        if let city = info.city,
           overwrite || (currentCity ?? "").trimmingCharacters(in: .whitespaces).isEmpty {
            patch.city = .set(city)
        }
        return patch
    }
}