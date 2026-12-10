import XCTest
@testable import STJCore

final class MapSupportTests: XCTestCase {

    // MARK: - 坐标修约与校验

    func testRoundedTruncatesToSixFractionDigits() {
        XCTAssertEqual(MapCoordinate.rounded(31.230416499), 31.230416)
        XCTAssertEqual(MapCoordinate.rounded(121.4737012345), 121.473701)
        XCTAssertEqual(MapCoordinate.rounded(-0.0000004), 0.0)
        XCTAssertEqual(MapCoordinate.rounded(31.2), 31.2)
    }

    func testRoundedKeepsNonFiniteValuesUntouched() {
        XCTAssertTrue(MapCoordinate.rounded(.nan).isNaN)
        XCTAssertEqual(MapCoordinate.rounded(.infinity), .infinity)
    }

    func testCoordinateValidation() {
        XCTAssertTrue(MapCoordinate.isValid(latitude: 0, longitude: 0))
        XCTAssertTrue(MapCoordinate.isValid(latitude: 90, longitude: 180))
        XCTAssertTrue(MapCoordinate.isValid(latitude: -90, longitude: -180))
        XCTAssertFalse(MapCoordinate.isValid(latitude: 90.0001, longitude: 0))
        XCTAssertFalse(MapCoordinate.isValid(latitude: -90.0001, longitude: 0))
        XCTAssertFalse(MapCoordinate.isValid(latitude: 0, longitude: 180.0001))
        XCTAssertFalse(MapCoordinate.isValid(latitude: 0, longitude: -180.0001))
        XCTAssertFalse(MapCoordinate.isValid(latitude: .nan, longitude: 0))
        XCTAssertFalse(MapCoordinate.isValid(latitude: 0, longitude: .infinity))
    }

    // MARK: - 视口

    func testViewportNormalizesInvertedBounds() {
        let viewport = MapViewport(minLatitude: 32, maxLatitude: 31, minLongitude: 122, maxLongitude: 121)
        XCTAssertEqual(viewport.minLatitude, 31)
        XCTAssertEqual(viewport.maxLatitude, 32)
        XCTAssertEqual(viewport.minLongitude, 121)
        XCTAssertEqual(viewport.maxLongitude, 122)
        XCTAssertEqual(viewport.latitudeSpan, 1)
        XCTAssertEqual(viewport.longitudeSpan, 1)
        XCTAssertEqual(viewport.centerLatitude, 31.5)
        XCTAssertEqual(viewport.centerLongitude, 121.5)
        XCTAssertTrue(viewport.contains(latitude: 31.5, longitude: 121.5))
        XCTAssertFalse(viewport.contains(latitude: 30.9, longitude: 121.5))
    }

    func testViewportFromCenterAndSpan() {
        let viewport = MapViewport(centerLatitude: 31, centerLongitude: 121, latitudeSpan: 2, longitudeSpan: 4)
        XCTAssertEqual(viewport.minLatitude, 30)
        XCTAssertEqual(viewport.maxLatitude, 32)
        XCTAssertEqual(viewport.minLongitude, 119)
        XCTAssertEqual(viewport.maxLongitude, 123)
        XCTAssertFalse(viewport.isEmpty)
        XCTAssertTrue(MapViewport(minLatitude: 31, maxLatitude: 31, minLongitude: 121, maxLongitude: 121).isEmpty)
    }

    // MARK: - 网格聚合

    private func viewportAroundShanghai(span: Double = 0.1) -> MapViewport {
        MapViewport(centerLatitude: 31.23, centerLongitude: 121.47,
                    latitudeSpan: span, longitudeSpan: span)
    }

    func testNearbyPointsShareOneBucket() {
        let viewport = viewportAroundShanghai()
        let clusters = MapAggregation.clusters(points: [
            MapPoint(id: "a", latitude: 31.2304, longitude: 121.4737),
            MapPoint(id: "b", latitude: 31.2305, longitude: 121.4738),
        ], viewport: viewport)
        XCTAssertEqual(clusters.count, 1)
        XCTAssertEqual(clusters[0].count, 2)
        XCTAssertEqual(clusters[0].assetIDs, ["a", "b"])
    }

    func testDistantPointsProduceSeparateBuckets() {
        let viewport = viewportAroundShanghai(span: 0.5)
        let clusters = MapAggregation.clusters(points: [
            MapPoint(id: "a", latitude: 31.23, longitude: 121.47),
            MapPoint(id: "b", latitude: 31.40, longitude: 121.65),
        ], viewport: viewport)
        XCTAssertEqual(clusters.count, 2)
        XCTAssertEqual(clusters.map(\.count), [1, 1])
    }

    func testClusterCentroidIsRoundedMean() {
        let viewport = viewportAroundShanghai()
        let clusters = MapAggregation.clusters(points: [
            MapPoint(id: "a", latitude: 31.230401, longitude: 121.473701),
            MapPoint(id: "b", latitude: 31.230403, longitude: 121.473703),
        ], viewport: viewport)
        XCTAssertEqual(clusters.count, 1)
        XCTAssertEqual(clusters[0].latitude, 31.230402)
        XCTAssertEqual(clusters[0].longitude, 121.473702)
    }

    func testInvalidAndDuplicatePointsAreSkipped() {
        let viewport = viewportAroundShanghai()
        let clusters = MapAggregation.clusters(points: [
            MapPoint(id: "a", latitude: 31.2304, longitude: 121.4737),
            MapPoint(id: "a", latitude: 31.2304, longitude: 121.4737),
            MapPoint(id: "bad-lat", latitude: 95, longitude: 121.4737),
            MapPoint(id: "bad-lon", latitude: 31.2304, longitude: 200),
        ], viewport: viewport)
        XCTAssertEqual(clusters.count, 1)
        XCTAssertEqual(clusters[0].count, 1)
        XCTAssertEqual(clusters[0].assetIDs, ["a"])
    }

    func testEmptyInputsReturnNoClusters() {
        XCTAssertTrue(MapAggregation.clusters(points: [], viewport: viewportAroundShanghai()).isEmpty)
        XCTAssertTrue(MapAggregation.clusters(points: [MapPoint(id: "a", latitude: 31, longitude: 121)],
                                              viewport: MapViewport(minLatitude: 31, maxLatitude: 31,
                                                                    minLongitude: 121, maxLongitude: 121)).isEmpty)
    }

    func testClustersAreStableAndSortedByID() {
        let viewport = viewportAroundShanghai(span: 0.5)
        let points = [
            MapPoint(id: "f", latitude: 31.40, longitude: 121.65),
            MapPoint(id: "a", latitude: 31.23, longitude: 121.47),
            MapPoint(id: "c", latitude: 31.31, longitude: 121.56),
        ]
        let first = MapAggregation.clusters(points: points, viewport: viewport)
        let second = MapAggregation.clusters(points: points.reversed(), viewport: viewport)
        XCTAssertEqual(first.map(\.id), second.map(\.id))
        XCTAssertEqual(first.map(\.id), first.map(\.id).sorted())
        XCTAssertEqual(first.count, 3)
    }

    func testGridIndexUsesViewportOrigin() {
        let viewport = MapViewport(minLatitude: 31, maxLatitude: 32, minLongitude: 121, maxLongitude: 123)
        let grid = MapAggregation.Grid(columns: 4, rows: 2)
        XCTAssertEqual(grid.index(latitude: 31.0, longitude: 121.0, in: viewport).row, 0)
        XCTAssertEqual(grid.index(latitude: 31.0, longitude: 121.0, in: viewport).column, 0)
        let topRight = grid.index(latitude: 32.0, longitude: 123.0, in: viewport)
        XCTAssertEqual(topRight.row, 2)
        XCTAssertEqual(topRight.column, 4)
        let size = grid.cellSize(in: viewport)
        XCTAssertEqual(size.latitude, 0.5)
        XCTAssertEqual(size.longitude, 0.5)
    }

    // MARK: - 防抖

    private final class ManualScheduler: DebounceScheduling {
        final class Entry {
            let id: UUID
            let action: () -> Void
            init(id: UUID, action: @escaping () -> Void) {
                self.id = id
                self.action = action
            }
        }

        private(set) var entries: [Entry] = []

        var pendingCount: Int { entries.count }

        func schedule(after delay: TimeInterval, _ action: @escaping () -> Void) -> UUID {
            let id = UUID()
            entries.append(Entry(id: id, action: action))
            return id
        }

        func cancel(_ token: UUID) {
            entries.removeAll { $0.id == token }
        }

        func cancelAll() {
            entries.removeAll()
        }

        func fireAll() {
            let snapshot = entries
            entries.removeAll()
            snapshot.forEach { $0.action() }
        }
    }

    func testDebouncerOnlyRunsLatestAction() {
        let scheduler = ManualScheduler()
        let debouncer = Debouncer(delay: 0.28, scheduler: scheduler)
        var fired: [String] = []

        debouncer.schedule { fired.append("first") }
        debouncer.schedule { fired.append("second") }
        debouncer.schedule { fired.append("third") }
        XCTAssertEqual(scheduler.pendingCount, 1)
        XCTAssertTrue(debouncer.isPending)

        scheduler.fireAll()
        XCTAssertEqual(fired, ["third"])
        XCTAssertFalse(debouncer.isPending)
    }

    func testDebouncerCancelDropsPendingAction() {
        let scheduler = ManualScheduler()
        let debouncer = Debouncer(delay: 0.9, scheduler: scheduler)
        var fired = false

        debouncer.schedule { fired = true }
        debouncer.cancel()
        XCTAssertEqual(scheduler.pendingCount, 0)
        scheduler.fireAll()
        XCTAssertFalse(fired)
    }

    func testDebouncerRunsAgainAfterFire() {
        let scheduler = ManualScheduler()
        let debouncer = Debouncer(delay: 0.1, scheduler: scheduler)
        var count = 0

        debouncer.schedule { count += 1 }
        scheduler.fireAll()
        debouncer.schedule { count += 1 }
        scheduler.fireAll()
        XCTAssertEqual(count, 2)
    }

    // MARK: - 节流

    func testThrottleGateAllowsFirstAndRespectsInterval() {
        var gate = ThrottleGate(minimumInterval: 0.25)
        XCTAssertTrue(gate.shouldFire(at: 100))
        XCTAssertFalse(gate.shouldFire(at: 100.125))
        XCTAssertFalse(gate.shouldFire(at: 100.24))
        XCTAssertTrue(gate.shouldFire(at: 100.25))
        XCTAssertEqual(gate.lastFireTime, 100.25)
    }

    func testThrottleGateWithZeroIntervalAlwaysAllows() {
        var gate = ThrottleGate(minimumInterval: 0)
        XCTAssertTrue(gate.shouldFire(at: 1))
        XCTAssertTrue(gate.shouldFire(at: 1))
    }
}