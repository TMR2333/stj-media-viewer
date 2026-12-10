import Foundation

// MARK: - 坐标

/// 地图坐标的纯函数工具：修约、合法性校验。
public enum MapCoordinate {
    /// 写入数据库时统一保留的小数位数（约 0.1 米精度，避免浮点噪声）。
    public static let fractionalDigits = 6

    /// 四舍五入到指定小数位；非有限值原样返回。
    public static func rounded(_ value: Double, digits: Int = fractionalDigits) -> Double {
        guard value.isFinite else { return value }
        let factor = pow(10.0, Double(digits))
        return (value * factor).rounded() / factor
    }

    /// 纬度必须在 -90...90，经度必须在 -180...180。
    public static func isValid(latitude: Double, longitude: Double) -> Bool {
        latitude.isFinite && longitude.isFinite
            && (-90.0...90.0).contains(latitude)
            && (-180.0...180.0).contains(longitude)
    }
}

// MARK: - 视口

/// 地图当前可见区域（经纬度包围盒）。只做纯数学，不依赖 MapKit。
public struct MapViewport: Equatable, Sendable {
    public var minLatitude: Double
    public var maxLatitude: Double
    public var minLongitude: Double
    public var maxLongitude: Double

    public init(minLatitude: Double, maxLatitude: Double, minLongitude: Double, maxLongitude: Double) {
        self.minLatitude = min(minLatitude, maxLatitude)
        self.maxLatitude = max(minLatitude, maxLatitude)
        self.minLongitude = min(minLongitude, maxLongitude)
        self.maxLongitude = max(minLongitude, maxLongitude)
    }

    public init(centerLatitude: Double, centerLongitude: Double, latitudeSpan: Double, longitudeSpan: Double) {
        let latSpan = max(abs(latitudeSpan), 1e-9)
        let lonSpan = max(abs(longitudeSpan), 1e-9)
        self.init(minLatitude: centerLatitude - latSpan / 2,
                  maxLatitude: centerLatitude + latSpan / 2,
                  minLongitude: centerLongitude - lonSpan / 2,
                  maxLongitude: centerLongitude + lonSpan / 2)
    }

    public var latitudeSpan: Double { maxLatitude - minLatitude }
    public var longitudeSpan: Double { maxLongitude - minLongitude }
    public var centerLatitude: Double { (minLatitude + maxLatitude) / 2 }
    public var centerLongitude: Double { (minLongitude + maxLongitude) / 2 }
    public var isEmpty: Bool { latitudeSpan <= 0 || longitudeSpan <= 0 }

    public func contains(latitude: Double, longitude: Double) -> Bool {
        (minLatitude...maxLatitude).contains(latitude) && (minLongitude...maxLongitude).contains(longitude)
    }
}

// MARK: - 聚合

/// 参与聚合的一个地图点。
public struct MapPoint: Equatable, Sendable {
    public var id: String
    public var latitude: Double
    public var longitude: Double

    public init(id: String, latitude: Double, longitude: Double) {
        self.id = id
        self.latitude = latitude
        self.longitude = longitude
    }
}

/// 屏幕网格分桶后的一个聚合簇。
public struct MapCluster: Identifiable, Equatable, Sendable {
    public var id: String
    public var latitude: Double
    public var longitude: Double
    public var count: Int
    /// 簇内素材 id，按输入顺序去重后排列。
    public var assetIDs: [String]

    public init(id: String, latitude: Double, longitude: Double, count: Int, assetIDs: [String]) {
        self.id = id
        self.latitude = latitude
        self.longitude = longitude
        self.count = count
        self.assetIDs = assetIDs
    }
}

/// 屏幕网格聚合：把可见区域切成 rows × columns 个格子，同格的点合并成一个簇。
///
/// 纯函数，不依赖 MapKit，便于 XCTest 覆盖。网格原点锚定在 viewport 左下角，
/// 因此地图平移时同一区域内的点仍会落进同一格；跨视口很远的点也不会被错误合并
/// （格子索引按绝对坐标计算，不会被裁剪到边缘）。
public enum MapAggregation {
    /// 网格尺寸（列数、行数）。默认 6 × 5，肉眼既能看出聚集又不会太碎。
    public struct Grid: Equatable, Sendable {
        public var columns: Int
        public var rows: Int

        public init(columns: Int = 6, rows: Int = 5) {
            self.columns = max(1, columns)
            self.rows = max(1, rows)
        }

        /// 单个格子的经纬度跨度。
        public func cellSize(in viewport: MapViewport) -> (latitude: Double, longitude: Double) {
            (max(viewport.latitudeSpan / Double(rows), 1e-9),
             max(viewport.longitudeSpan / Double(columns), 1e-9))
        }

        /// 坐标所在的格子索引；(0, 0) 在视口左下角。
        public func index(latitude: Double, longitude: Double, in viewport: MapViewport) -> (row: Int, column: Int) {
            let size = cellSize(in: viewport)
            let row = Int(floor((latitude - viewport.minLatitude) / size.latitude))
            let column = Int(floor((longitude - viewport.minLongitude) / size.longitude))
            return (row, column)
        }
    }

    /// 把点聚合成簇。非法坐标（NaN/越界）会被忽略；同一素材 id 只保留第一次出现。
    ///
    /// - Parameters:
    ///   - points: 带坐标的素材点（顺序用于列表展示）。
    ///   - viewport: 当前地图视口，只用于确定网格大小与原点。
    ///   - grid: 网格行列数。
    /// - Returns: 按簇 id 升序排列的聚合结果；簇坐标是其成员坐标的均值（修约到 6 位）。
    public static func clusters(points: [MapPoint],
                                viewport: MapViewport,
                                grid: Grid = Grid()) -> [MapCluster] {
        guard !points.isEmpty, !viewport.isEmpty else { return [] }

        var order: [String] = []
        var members: [String: [MapPoint]] = [:]

        for point in points {
            guard MapCoordinate.isValid(latitude: point.latitude, longitude: point.longitude) else { continue }
            let index = grid.index(latitude: point.latitude, longitude: point.longitude, in: viewport)
            let key = cellID(row: index.row, column: index.column)
            if members[key] == nil {
                members[key] = []
                order.append(key)
            }
            let latitude = MapCoordinate.rounded(point.latitude)
            let longitude = MapCoordinate.rounded(point.longitude)
            if members[key]!.contains(where: { $0.id == point.id }) { continue }
            members[key]!.append(MapPoint(id: point.id, latitude: latitude, longitude: longitude))
        }

        var clusters: [MapCluster] = []
        clusters.reserveCapacity(members.count)
        for key in order {
            guard let bucket = members[key], !bucket.isEmpty else { continue }
            let latitude = MapCoordinate.rounded(bucket.map(\.latitude).reduce(0, +) / Double(bucket.count))
            let longitude = MapCoordinate.rounded(bucket.map(\.longitude).reduce(0, +) / Double(bucket.count))
            clusters.append(MapCluster(id: key,
                                       latitude: latitude,
                                       longitude: longitude,
                                       count: bucket.count,
                                       assetIDs: bucket.map(\.id)))
        }
        // 稳定输出，避免每次重绘顺序抖动。
        clusters.sort { $0.id < $1.id }
        return clusters
    }

    /// 网格编号（用作簇 id，也用于 SwiftUI 动画去重）。
    public static func cellID(row: Int, column: Int) -> String {
        "cell-\(row)-\(column)"
    }
}

// MARK: - 防抖

/// 可替换的延迟调度器；测试里注入手动实现即可不必等待真实时间。
public protocol DebounceScheduling: AnyObject {
    @discardableResult
    func schedule(after delay: TimeInterval, _ action: @escaping () -> Void) -> UUID
    func cancel(_ token: UUID)
    func cancelAll()
}

/// 基于 DispatchQueue 的生产实现。
public final class DispatchDebounceScheduler: DebounceScheduling {
    private let queue: DispatchQueue
    private let lock = NSLock()
    private var pending: [UUID: DispatchWorkItem] = [:]

    public init(queue: DispatchQueue = .main) {
        self.queue = queue
    }

    @discardableResult
    public func schedule(after delay: TimeInterval, _ action: @escaping () -> Void) -> UUID {
        let token = UUID()
        let item = DispatchWorkItem { [weak self] in
            self?.lock.lock()
            self?.pending[token] = nil
            self?.lock.unlock()
            action()
        }
        lock.lock()
        pending[token] = item
        lock.unlock()
        queue.asyncAfter(deadline: .now() + max(0, delay), execute: item)
        return token
    }

    public func cancel(_ token: UUID) {
        lock.lock()
        let item = pending.removeValue(forKey: token)
        lock.unlock()
        item?.cancel()
    }

    public func cancelAll() {
        lock.lock()
        let items = pending.values
        pending.removeAll()
        lock.unlock()
        items.forEach { $0.cancel() }
    }

    deinit {
        cancelAll()
    }
}

/// 去抖器：连续触发时只执行最后一次。搜索联想（280ms）和聚合刷新（900ms）共用。
public final class Debouncer {
    public let delay: TimeInterval
    private let scheduler: DebounceScheduling
    private let lock = NSLock()
    private var pendingToken: UUID?

    public init(delay: TimeInterval, scheduler: DebounceScheduling = DispatchDebounceScheduler()) {
        self.delay = delay
        self.scheduler = scheduler
    }

    /// 取消上一次未执行的动作，重新计时。
    public func schedule(_ action: @escaping () -> Void) {
        lock.lock()
        let previous = pendingToken
        pendingToken = nil
        lock.unlock()
        if let previous { scheduler.cancel(previous) }

        let token = scheduler.schedule(after: delay) { [weak self] in
            guard let self else { return }
            // 调度器已取消的动作不会执行；能走到这里说明它就是最新一次，直接清空即可。
            self.lock.lock()
            self.pendingToken = nil
            self.lock.unlock()
            action()
        }
        lock.lock()
        pendingToken = token
        lock.unlock()
    }

    public func cancel() {
        lock.lock()
        let token = pendingToken
        pendingToken = nil
        lock.unlock()
        if let token { scheduler.cancel(token) }
    }

    public var isPending: Bool {
        lock.lock()
        defer { lock.unlock() }
        return pendingToken != nil
    }
}

// MARK: - 节流

/// 节流闸门：距上次放行不足最小间隔时拒绝；用于防止连续逆地理请求打爆服务。
public struct ThrottleGate: Equatable, Sendable {
    public let minimumInterval: TimeInterval
    private var lastFiredAt: TimeInterval?

    public init(minimumInterval: TimeInterval) {
        self.minimumInterval = max(0, minimumInterval)
    }

    /// 当前时刻是否允许放行；允许时记录本次放行时间。
    public mutating func shouldFire(at now: TimeInterval) -> Bool {
        if let lastFiredAt, now - lastFiredAt < minimumInterval { return false }
        lastFiredAt = now
        return true
    }

    public var lastFireTime: TimeInterval? { lastFiredAt }
}
// MARK: - 坐标文本输入校验

/// 文本输入框里的经纬度解析结果：空、非法、合法三态。
public enum CoordinateInput: Equatable {
    case empty
    case invalid
    case valid(Double)

    /// 解析用户输入。空字符串/空白 = 不改；超出范围或非数字 = 非法。
    public static func parse(_ text: String, range: ClosedRange<Double>) -> CoordinateInput {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return .empty }
        // 允许全角负号与中文句号，避免中文输入法误输。
        let normalized = trimmed
            .replacingOccurrences(of: "－", with: "-")
            .replacingOccurrences(of: "。", with: ".")
            .replacingOccurrences(of: "，", with: ".")
        guard let value = Double(normalized), value.isFinite else { return .invalid }
        return range.contains(value) ? .valid(value) : .invalid
    }

    /// 纬度输入（-90...90）。
    public static func parseLatitude(_ text: String) -> CoordinateInput {
        parse(text, range: -90.0...90.0)
    }

    /// 经度输入（-180...180）。
    public static func parseLongitude(_ text: String) -> CoordinateInput {
        parse(text, range: -180.0...180.0)
    }

    public var value: Double? {
        if case let .valid(value) = self { return value }
        return nil
    }

    public var isInvalid: Bool { self == .invalid }
}
