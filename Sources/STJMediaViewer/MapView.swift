import AppKit
import CoreLocation
import MapKit
import STJCore
import SwiftUI

/// 地图页：左侧地图（网格聚合 + 地址搜索 + 选点改坐标），右侧当前区域素材列表。
///
/// 交互约定：
/// - 单击聚合：右侧列表显示该区域素材；
/// - 单击单张缩略图：选中（检视面板同步）；
/// - 双击单张缩略图：进画廊；缩略图下方按钮可快速查看；
/// - 右键地图任意位置：弹出「在此设置位置」，写回选中素材坐标；
/// - 工具栏「选点」开启后单击地图也能设置位置（Esc 退出）；
/// - 写坐标后 900ms 防抖重新聚合，避免拖拽 / 连续编辑抖动。
struct PhotoMapView: View {
    @EnvironmentObject private var model: LibraryModel

    @StateObject private var search = AddressSearchModel()
    @State private var position: MapCameraPosition = .automatic
    @State private var viewport = MapViewport(centerLatitude: 31.23, centerLongitude: 121.47,
                                              latitudeSpan: 12, longitudeSpan: 12)
    @State private var displayedPoints: [MapPoint] = []
    @State private var selectedClusterID: String?
    @State private var searchText = ""
    @State private var isSearchVisible = false
    @State private var isPickMode = false
    @State private var pendingPick: PendingPick?
    @State private var showBatchConfirm = false
    @State private var reclusterTask: Task<Void, Never>?
    @FocusState private var searchFocused: Bool

    /// 待写入的坐标选择。
    private struct PendingPick: Equatable {
        var latitude: Double
        var longitude: Double
        var assetIDs: [String]
    }

    private var allPoints: [MapPoint] {
        model.assets.compactMap { asset in
            guard let latitude = asset.latitude, let longitude = asset.longitude,
                  MapCoordinate.isValid(latitude: latitude, longitude: longitude) else { return nil }
            return MapPoint(id: asset.id, latitude: latitude, longitude: longitude)
        }
    }

    private var clusters: [MapCluster] {
        MapAggregation.clusters(points: displayedPoints, viewport: viewport)
    }

    private var selectedCluster: MapCluster? {
        clusters.first { $0.id == selectedClusterID }
    }

    private var assetByID: [String: Asset] {
        Dictionary(uniqueKeysWithValues: model.assets.map { ($0.id, $0) })
    }

    private var listAssets: [Asset] {
        if let selectedCluster {
            return selectedCluster.assetIDs.compactMap { assetByID[$0] }
        }
        return allPoints.compactMap { assetByID[$0.id] }
    }

    var body: some View {
        HStack(spacing: 0) {
            mapArea
            Divider()
            sidePanel
                .frame(width: 300)
        }
        .background {
            // Esc：先关搜索 / 选点模式，再清空待写入的坐标。
            if isSearchVisible || isPickMode || pendingPick != nil {
                Button("", action: dismissTransientUI)
                    .keyboardShortcut(.escape, modifiers: [])
                    .frame(width: 0, height: 0)
                    .opacity(0)
            }
        }
        .onAppear(perform: prepareInitialState)
        .onChange(of: model.filter) { _, _ in
            resetCamera()
            rebuildDisplayedPoints()
        }
        .onChange(of: allPoints) { _, _ in
            scheduleRecluster()
        }
        .onDisappear {
            reclusterTask?.cancel()
            reclusterTask = nil
        }
        .alert("批量设置位置", isPresented: $showBatchConfirm) {
            Button("取消", role: .cancel) { pendingPick = nil }
            Button("写入坐标") { applyPendingPick() }
        } message: {
            if let pick = pendingPick {
                Text("将把 \(pick.assetIDs.count) 个素材的位置设为 \(formatted(pick.latitude, pick.longitude))。")
            }
        }
    }

    // MARK: - 地图

    private var mapArea: some View {
        GeometryReader { geo in
            MapReader { proxy in
                Map(position: $position) {
                    ForEach(clusters) { cluster in
                        mapContent(for: cluster)
                    }
                }
                .mapStyle(.standard(elevation: .flat))
                .onMapCameraChange(frequency: .onEnd) { context in
                    let region = context.region
                    guard region.span.latitudeDelta.isFinite, region.span.longitudeDelta.isFinite else { return }
                    viewport = MapViewport(centerLatitude: region.center.latitude,
                                           centerLongitude: region.center.longitude,
                                           latitudeSpan: region.span.latitudeDelta,
                                           longitudeSpan: region.span.longitudeDelta)
                    // 聚合簇随视口变化，旧选择可能已不存在。
                    if let id = selectedClusterID, !clusters.contains(where: { $0.id == id }) {
                        selectedClusterID = nil
                    }
                }
                .overlay(alignment: .topLeading) {
                    MapRightClickCatcher { normalized in
                        let point = CGPoint(x: normalized.x * geo.size.width,
                                            y: normalized.y * geo.size.height)
                        if let coordinate = proxy.convert(point, from: .local) {
                            presentPick(at: coordinate)
                        }
                    }
                    // 右键捕捉层只接管右键，左键和滚轮继续交给地图。
                    .allowsHitTesting(true)
                }
                .overlay {
                    if isPickMode {
                        pickModeOverlay(proxy: proxy, size: geo.size)
                    }
                }
                .overlay(alignment: .topLeading) {
                    VStack(alignment: .leading, spacing: 10) {
                        toolbarOverlay
                        if isSearchVisible {
                            searchOverlay
                                .transition(.opacity.combined(with: .move(edge: .top)))
                        }
                    }
                    .padding(12)
                }
                .overlay(alignment: .bottomLeading) {
                    hintBar
                        .padding(12)
                }
                .overlay(alignment: .topTrailing) {
                    if let pick = pendingPick, !showBatchConfirm {
                        pickConfirmCard(pick)
                            .padding(12)
                    }
                }
            }
        }
    }

    @MapContentBuilder
    private func mapContent(for cluster: MapCluster) -> some MapContent {
        let coordinate = CLLocationCoordinate2D(latitude: cluster.latitude, longitude: cluster.longitude)
        if cluster.count == 1, let asset = assetByID[cluster.assetIDs[0]] {
            Annotation(asset.fileName, coordinate: coordinate, anchor: .bottom) {
                MapPinView(asset: asset, isSelected: model.selection.contains(asset.id))
                    .onTapGesture {
                        model.selection = [asset.id]
                        selectedClusterID = cluster.id
                    }
                    .onTapGesture(count: 2) {
                        model.openGallery(asset)
                    }
            }
            .annotationTitles(.hidden)
        } else {
            Annotation("", coordinate: coordinate, anchor: .center) {
                MapClusterPinView(count: cluster.count,
                                  isSelected: cluster.assetIDs.contains(where: model.selection.contains))
                    .onTapGesture {
                        selectedClusterID = cluster.id
                    }
                    .onTapGesture(count: 2) {
                        focus(cluster: cluster)
                    }
                    .help("这附近有 \(cluster.count) 个素材，单击查看列表")
            }
            .annotationTitles(.hidden)
        }
    }

    private func pickModeOverlay(proxy: MapProxy, size: CGSize) -> some View {
        Color.accentColor.opacity(0.06)
            .contentShape(Rectangle())
            .overlay(alignment: .top) {
                Text("选点模式：单击地图写入选中素材的位置 · 再点工具栏按钮或 Esc 退出")
                    .font(.system(size: 11))
                    .padding(.horizontal, 10)
                    .padding(.vertical, 6)
                    .stjGlassCapsule(surface: .regular)
                    .padding(.top, 10)
            }
            .onTapGesture { location in
                if let coordinate = proxy.convert(location, from: .local) {
                    presentPick(at: coordinate)
                }
            }
    }

    private var toolbarOverlay: some View {
        HStack(spacing: 8) {
            Button {
                toggleSearch()
            } label: {
                Label("搜索地址", systemImage: "magnifyingglass")
                    .labelStyle(.iconOnly)
                    .frame(width: 22, height: 18)
            }
            .buttonStyle(.plain)
            .padding(6)
            .stjGlassCapsule(surface: .regular)
            .help("搜索地址并飞到该地点")

            Button {
                isPickMode.toggle()
                if !isPickMode { pendingPick = nil }
                AppLog.breadcrumb(isPickMode ? "地图选点模式开启" : "地图选点模式关闭")
            } label: {
                Label("选点", systemImage: "mappin.and.ellipse")
                    .labelStyle(.iconOnly)
                    .frame(width: 22, height: 18)
            }
            .buttonStyle(.plain)
            .padding(6)
            .stjGlassCapsule(surface: .regular,
                             tint: isPickMode ? Color.accentColor.opacity(0.35) : nil)
            .help("在地图上单击，把坐标写入选中素材")

            Button {
                resetCamera()
            } label: {
                Label("重置视野", systemImage: "arrow.up.left.and.arrow.down.right")
                    .labelStyle(.iconOnly)
                    .frame(width: 22, height: 18)
            }
            .buttonStyle(.plain)
            .padding(6)
            .stjGlassCapsule(surface: .regular)
            .help("回到全部素材")
        }
    }

    // MARK: - 地址搜索

    private var searchOverlay: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                Image(systemName: "magnifyingglass")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                TextField("搜索地址，例如 上海 外滩", text: $searchText)
                    .textFieldStyle(.plain)
                    .font(.system(size: 12))
                    .focused($searchFocused)
                    .onSubmit { resolveFirstCompletion() }
                if !searchText.isEmpty {
                    Button {
                        searchText = ""
                        search.clear()
                    } label: {
                        Image(systemName: "xmark.circle.fill")
                            .foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                }
                Button("关闭") { closeSearch() }
                    .buttonStyle(.plain)
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }
            if !search.completions.isEmpty {
                Divider()
                ScrollView {
                    VStack(alignment: .leading, spacing: 2) {
                        ForEach(Array(search.completions.enumerated()), id: \.offset) { index, completion in
                            Button {
                                resolve(completion)
                            } label: {
                                VStack(alignment: .leading, spacing: 1) {
                                    Text(completion.title)
                                        .font(.system(size: 12, weight: .medium))
                                        .foregroundStyle(.primary)
                                    if !completion.subtitle.isEmpty {
                                        Text(completion.subtitle)
                                            .font(.system(size: 10))
                                            .foregroundStyle(.secondary)
                                    }
                                }
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(.horizontal, 6)
                                .padding(.vertical, 4)
                                .contentShape(Rectangle())
                            }
                            .buttonStyle(.plain)
                            .background(index == 0 ? Color.accentColor.opacity(0.10) : Color.clear,
                                        in: RoundedRectangle(cornerRadius: 6, style: .continuous))
                        }
                    }
                }
                .frame(maxHeight: 210)
            } else if search.isSearching {
                Text("正在搜索…")
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                    .padding(.horizontal, 6)
            }
        }
        .padding(10)
        .frame(width: 320)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous)
            .strokeBorder(Color.primary.opacity(0.08)))
        .onChange(of: searchText) { _, newValue in
            search.update(query: newValue, region: viewport)
        }
    }

    private func toggleSearch() {
        isSearchVisible.toggle()
        if isSearchVisible {
            search.update(query: searchText, region: viewport, immediate: false)
            DispatchQueue.main.async { searchFocused = true }
        } else {
            closeSearch()
        }
    }

    private func closeSearch() {
        isSearchVisible = false
        searchFocused = false
        search.clear()
    }

    private func resolveFirstCompletion() {
        guard let first = search.completions.first else { return }
        resolve(first)
    }

    private func resolve(_ completion: MKLocalSearchCompletion) {
        Task { @MainActor in
            guard let coordinate = await search.resolve(completion, region: viewport) else {
                model.showStatus("没有找到这个地点的坐标")
                return
            }
            fly(to: coordinate)
            closeSearch()
        }
    }

    private func fly(to coordinate: CLLocationCoordinate2D) {
        let region = MKCoordinateRegion(center: coordinate,
                                        span: MKCoordinateSpan(latitudeDelta: 0.08, longitudeDelta: 0.08))
        withAnimation(.easeInOut(duration: 0.35)) {
            position = .region(region)
        }
        AppLog.breadcrumb("地图飞到 \(formatted(coordinate.latitude, coordinate.longitude))")
    }

    // MARK: - 选点写坐标

    private var hintBar: some View {
        Group {
            if displayedPoints.isEmpty && allPoints.isEmpty {
                Text("当前筛选结果没有带 GPS 坐标的素材")
            } else if isPickMode {
                Text("选点模式：单击地图放置位置")
            } else {
                Text("\(allPoints.count) 个素材有坐标 · \(clusters.count) 个聚合 · 右键地图可设置位置")
            }
        }
        .font(.system(size: 11))
        .padding(.horizontal, 12)
        .padding(.vertical, 7)
        .stjGlassCapsule(surface: .regular)
    }

    private func pickConfirmCard(_ pick: PendingPick) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("在此设置位置")
                .font(.system(size: 12, weight: .semibold))
            Text(formatted(pick.latitude, pick.longitude))
                .font(.system(size: 11).monospacedDigit())
                .foregroundStyle(.secondary)
            Text("目标：\(pick.assetIDs.count) 个选中素材")
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
            HStack(spacing: 8) {
                Button("取消") { pendingPick = nil }
                    .controlSize(.small)
                Button("写入") { requestApplyPendingPick() }
                    .controlSize(.small)
                    .buttonStyle(.borderedProminent)
            }
        }
        .padding(12)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous)
            .strokeBorder(Color.primary.opacity(0.10)))
    }

    private func presentPick(at coordinate: CLLocationCoordinate2D) {
        guard MapCoordinate.isValid(latitude: coordinate.latitude, longitude: coordinate.longitude) else {
            model.showStatus("这个位置不在有效经纬度范围内")
            return
        }
        let ids = model.selectedAssets.map(\.id)
        guard !ids.isEmpty else {
            model.showStatus("请先选择要设置位置的素材")
            return
        }
        pendingPick = PendingPick(latitude: MapCoordinate.rounded(coordinate.latitude),
                                  longitude: MapCoordinate.rounded(coordinate.longitude),
                                  assetIDs: ids)
        AppLog.breadcrumb("地图选点 \(formatted(coordinate.latitude, coordinate.longitude))，目标 \(ids.count) 个素材")
    }

    private func requestApplyPendingPick() {
        guard let pick = pendingPick else { return }
        if pick.assetIDs.count > 1 {
            showBatchConfirm = true
        } else {
            applyPendingPick()
        }
    }

    private func applyPendingPick() {
        guard let pick = pendingPick else { return }
        var patch = AssetPatch()
        patch.latitude = .set(MapCoordinate.rounded(pick.latitude))
        patch.longitude = .set(MapCoordinate.rounded(pick.longitude))
        model.update(patch, ids: pick.assetIDs)
        model.showStatus("已写入位置：\(formatted(pick.latitude, pick.longitude))（\(pick.assetIDs.count) 个素材）")
        AppLog.breadcrumb("地图写坐标：\(formatted(pick.latitude, pick.longitude)) → \(pick.assetIDs.count) 项")
        pendingPick = nil
        showBatchConfirm = false
        isPickMode = false
        scheduleRecluster()
    }

    private func dismissTransientUI() {
        if isSearchVisible {
            closeSearch()
        } else if isPickMode {
            isPickMode = false
            pendingPick = nil
        } else {
            pendingPick = nil
            showBatchConfirm = false
        }
    }

    // MARK: - 聚合与相机

    private func prepareInitialState() {
        rebuildDisplayedPoints()
        resetCamera()
        viewport = viewport(for: allPoints) ?? viewport
        search.update(query: "", region: viewport)
    }

    private func rebuildDisplayedPoints() {
        displayedPoints = allPoints
        if let id = selectedClusterID, !clusters.contains(where: { $0.id == id }) {
            selectedClusterID = nil
        }
    }

    /// 坐标写库后 900ms 防抖重新聚合，连续编辑时只跑最后一次。
    private func scheduleRecluster() {
        reclusterTask?.cancel()
        reclusterTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: 900_000_000)
            guard !Task.isCancelled else { return }
            rebuildDisplayedPoints()
            AppLog.breadcrumb("地图 900ms 防抖后重新聚合：\(clusters.count) 个簇")
        }
    }

    private func focus(cluster: MapCluster) {
        let points = cluster.assetIDs.compactMap { assetByID[$0] }
        guard let target = viewport(for: points.compactMap { asset -> MapPoint? in
            guard let lat = asset.latitude, let lon = asset.longitude else { return nil }
            return MapPoint(id: asset.id, latitude: lat, longitude: lon)
        }) else { return }
        let region = MKCoordinateRegion(center: CLLocationCoordinate2D(latitude: target.centerLatitude,
                                                                      longitude: target.centerLongitude),
                                        span: MKCoordinateSpan(latitudeDelta: max(target.latitudeSpan * 1.8, 0.01),
                                                               longitudeDelta: max(target.longitudeSpan * 1.8, 0.01)))
        withAnimation(.easeInOut(duration: 0.3)) {
            position = .region(region)
        }
    }

    private func resetCamera() {
        guard let target = viewport(for: allPoints) else {
            let fallback = MapViewport(centerLatitude: 31.23, centerLongitude: 121.47,
                                       latitudeSpan: 12, longitudeSpan: 12)
            viewport = fallback
            position = .region(MKCoordinateRegion(center: CLLocationCoordinate2D(latitude: fallback.centerLatitude,
                                                                                longitude: fallback.centerLongitude),
                                                  span: MKCoordinateSpan(latitudeDelta: fallback.latitudeSpan,
                                                                         longitudeDelta: fallback.longitudeSpan)))
            return
        }
        let span = MKCoordinateSpan(latitudeDelta: max(target.latitudeSpan * 1.6, 0.02),
                                    longitudeDelta: max(target.longitudeSpan * 1.6, 0.02))
        viewport = target
        position = .region(MKCoordinateRegion(center: CLLocationCoordinate2D(latitude: target.centerLatitude,
                                                                            longitude: target.centerLongitude),
                                              span: span))
    }

    private func viewport(for assets: [Asset]) -> MapViewport? {
        let points = assets.compactMap { asset -> MapPoint? in
            guard let lat = asset.latitude, let lon = asset.longitude else { return nil }
            return MapPoint(id: asset.id, latitude: lat, longitude: lon)
        }
        return viewport(for: points)
    }

    private func viewport(for points: [MapPoint]) -> MapViewport? {
        guard let first = points.first else { return nil }
        var minLat = first.latitude, maxLat = first.latitude
        var minLon = first.longitude, maxLon = first.longitude
        for point in points {
            minLat = min(minLat, point.latitude)
            maxLat = max(maxLat, point.latitude)
            minLon = min(minLon, point.longitude)
            maxLon = max(maxLon, point.longitude)
        }
        return MapViewport(minLatitude: minLat, maxLatitude: maxLat,
                           minLongitude: minLon, maxLongitude: maxLon)
    }

    private func formatted(_ latitude: Double, _ longitude: Double) -> String {
        String(format: "%.6f, %.6f", latitude, longitude)
    }

    // MARK: - 右侧列表

    private var sidePanel: some View {
        VStack(spacing: 0) {
            HStack(spacing: 6) {
                Image(systemName: "photo.on.rectangle.angled")
                    .foregroundStyle(Color.accentColor)
                Text(selectedCluster == nil ? "带位置的素材" : "该区域素材")
                    .font(.system(size: 12, weight: .semibold))
                Spacer()
                Text("\(selectedCluster == nil ? allPoints.count : listAssets.count)")
                    .font(.system(size: 11).monospacedDigit())
                    .foregroundStyle(.secondary)
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 8)

            if selectedCluster != nil {
                HStack {
                    Text("单独聚合：\(clusters.count) 个区域")
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                    Spacer()
                    Button("全部") {
                        selectedClusterID = nil
                    }
                    .buttonStyle(.link)
                    .font(.system(size: 10))
                }
                .padding(.horizontal, 12)
                .padding(.bottom, 6)
            }

            Divider()

            if model.assets.isEmpty {
                Text("素材库为空")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if listAssets.isEmpty {
                Text(selectedCluster == nil ? "当前筛选结果没有带 GPS 坐标的素材" : "这个聚合里的素材已不在当前筛选结果中")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                    .padding(12)
                    .frame(maxWidth: .infinity, alignment: .topLeading)
                Spacer(minLength: 0)
            } else {
                if selectedCluster == nil {
                    Text("单击地图上的聚合查看该区域素材；单击缩略图选中，双击进画廊。")
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.leading)
                        .padding(.horizontal, 12)
                        .padding(.vertical, 6)
                        .frame(maxWidth: .infinity, alignment: .topLeading)
                }
                ScrollView {
                    LazyVStack(spacing: 0) {
                        ForEach(listAssets) { asset in
                            MapAssetRow(asset: asset,
                                        isSelected: model.selection.contains(asset.id),
                                        onSelect: { select(asset) },
                                        onQuickLook: {
                                            QuickLookController.shared.toggle(items: [asset.fileURL])
                                        },
                                        onOpenGallery: { model.openGallery(asset) })
                            Divider()
                                .padding(.leading, 78)
                        }
                    }
                }
            }
        }
        .background(Color(nsColor: .controlBackgroundColor).opacity(0.35))
    }

    private func select(_ asset: Asset) {
        model.handleTap(asset: asset, modifiers: NSEvent.modifierFlags)
    }
}

// MARK: - 列表行

private struct MapAssetRow: View {
    var asset: Asset
    var isSelected: Bool
    var onSelect: () -> Void
    var onQuickLook: () -> Void
    var onOpenGallery: () -> Void

    var body: some View {
        HStack(spacing: 10) {
            Button(action: onQuickLook) {
                ThumbnailView(asset: asset, targetSize: 160)
                    .frame(width: 56, height: 56)
                    .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                    .overlay(
                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                            .strokeBorder(isSelected ? Color.accentColor : Color.white.opacity(0.5),
                                          lineWidth: isSelected ? 2.5 : 1)
                    )
            }
            .buttonStyle(.plain)
            .help("快速查看 \(asset.fileName)")

            VStack(alignment: .leading, spacing: 2) {
                Text(asset.fileName)
                    .font(.system(size: 11, weight: .medium))
                    .lineLimit(1)
                Text(asset.placeText.isEmpty ? "—" : asset.placeText)
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                if !asset.capturedText.isEmpty {
                    Text(asset.capturedText)
                        .font(.system(size: 10).monospacedDigit())
                        .foregroundStyle(.tertiary)
                }
            }
            Spacer(minLength: 0)
            Button(action: onOpenGallery) {
                Image(systemName: "photo.on.rectangle")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }
            .buttonStyle(.plain)
            .help("在画廊中打开")
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 6)
        .background(isSelected ? Color.accentColor.opacity(0.14) : Color.clear)
        .contentShape(Rectangle())
        .onTapGesture(perform: onSelect)
        .contextMenu {
            Button("在画廊中打开", action: onOpenGallery)
            Button("快速查看", action: onQuickLook)
            Button("在 Finder 中显示") {
                NSWorkspace.shared.activateFileViewerSelecting([asset.fileURL])
            }
        }
        .help(asset.fileName)
    }
}

// MARK: - 聚合与单点标注

private struct MapClusterPinView: View {
    var count: Int
    var isSelected: Bool

    private var diameter: CGFloat {
        28 + CGFloat(min(count, 40)) * 0.6
    }

    var body: some View {
        ZStack {
            Circle()
                .fill(Color.accentColor.opacity(isSelected ? 0.98 : 0.82))
            Circle()
                .strokeBorder(Color.white.opacity(0.9), lineWidth: isSelected ? 3 : 1.5)
            Text("\(count)")
                .font(.system(size: 11, weight: .bold))
                .foregroundStyle(.white)
                .padding(2)
        }
        .frame(width: diameter, height: diameter)
        .shadow(radius: 2, y: 1)
    }
}

private struct MapPinView: View {
    var asset: Asset
    var isSelected: Bool

    var body: some View {
        VStack(spacing: 2) {
            ThumbnailView(asset: asset, targetSize: 120)
                .frame(width: 44, height: 44)
                .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                .overlay(
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .strokeBorder(isSelected ? Color.accentColor : Color.white.opacity(0.9),
                                      lineWidth: isSelected ? 3 : 1.5)
                )
                .shadow(radius: 2, y: 1)
            Image(systemName: asset.isVideo ? "video.fill" : "photo.fill")
                .font(.system(size: 8, weight: .bold))
                .foregroundStyle(.white)
                .padding(3)
                .background(Circle().fill(Color.accentColor.opacity(0.85)))
        }
        .help(asset.fileName)
    }
}

// MARK: - 右键捕捉

/// 只接管右键的透明层：左键 / 滚轮照常传给下面的 MapKit。
private struct MapRightClickCatcher: NSViewRepresentable {
    var onRightClick: (CGPoint) -> Void

    func makeNSView(context: Context) -> RightClickCatcherView {
        let view = RightClickCatcherView()
        view.onRightClick = onRightClick
        return view
    }

    func updateNSView(_ nsView: RightClickCatcherView, context: Context) {
        nsView.onRightClick = onRightClick
    }
}

private final class RightClickCatcherView: NSView {
    var onRightClick: ((CGPoint) -> Void)?

    override var isOpaque: Bool { false }

    /// 只拦截右键；其它事件返回 nil，让 MapKit 的拖动 / 缩放 / 点击正常工作。
    override func hitTest(_ point: NSPoint) -> NSView? {
        guard let event = NSApp.currentEvent else { return nil }
        switch event.type {
        case .rightMouseDown, .rightMouseUp:
            return super.hitTest(point)
        default:
            return nil
        }
    }

    override func rightMouseDown(with event: NSEvent) {
        let local = convert(event.locationInWindow, from: nil)
        let width = max(bounds.width, 1)
        let height = max(bounds.height, 1)
        // 归一化到左上角原点，SwiftUI 侧再乘回地图尺寸。
        let normalized = CGPoint(x: local.x / width, y: 1 - local.y / height)
        onRightClick?(normalized)
    }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool {
        true
    }
}

// MARK: - 地址搜索模型

/// MKLocalSearchCompleter 的 SwiftUI 包装：280ms 防抖 + 区域偏置 + 结果解析。
@MainActor
final class AddressSearchModel: NSObject, ObservableObject {
    @Published private(set) var completions: [MKLocalSearchCompletion] = []
    @Published private(set) var isSearching = false

    private let completer = MKLocalSearchCompleter()
    private let debouncer = Debouncer(delay: 0.28)

    override init() {
        super.init()
        completer.delegate = self
        completer.resultTypes = .address
    }

    func update(query: String, region: MapViewport, immediate: Bool = false) {
        let trimmed = query.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.count < 2 {
            debouncer.cancel()
            completions = []
            isSearching = false
            return
        }
        completer.region = MKCoordinateRegion(
            center: CLLocationCoordinate2D(latitude: region.centerLatitude, longitude: region.centerLongitude),
            span: MKCoordinateSpan(latitudeDelta: max(region.latitudeSpan, 0.05),
                                   longitudeDelta: max(region.longitudeSpan, 0.05)))
        let apply = { [weak self] in
            guard let self else { return }
            self.isSearching = true
            self.completer.queryFragment = trimmed
        }
        if immediate {
            apply()
        } else {
            debouncer.schedule(apply)
        }
    }

    func clear() {
        debouncer.cancel()
        completions = []
        isSearching = false
        completer.queryFragment = ""
    }

    func resolve(_ completion: MKLocalSearchCompletion, region: MapViewport) async -> CLLocationCoordinate2D? {
        let request = MKLocalSearch.Request(completion: completion)
        request.region = MKCoordinateRegion(
            center: CLLocationCoordinate2D(latitude: region.centerLatitude, longitude: region.centerLongitude),
            span: MKCoordinateSpan(latitudeDelta: max(region.latitudeSpan, 0.05),
                                   longitudeDelta: max(region.longitudeSpan, 0.05)))
        do {
            let response = try await MKLocalSearch(request: request).start()
            return response.mapItems.first?.placemark.coordinate
        } catch {
            AppLog.breadcrumb("地址搜索解析失败：\(error.localizedDescription)")
            return nil
        }
    }
}

extension AddressSearchModel: MKLocalSearchCompleterDelegate {
    nonisolated func completerDidUpdateResults(_ completer: MKLocalSearchCompleter) {
        let results = Array(completer.results.prefix(8))
        Task { @MainActor [weak self] in
            self?.completions = results
            self?.isSearching = false
        }
    }

    nonisolated func completer(_ completer: MKLocalSearchCompleter, didFailWithError error: Error) {
        Task { @MainActor [weak self] in
            self?.completions = []
            self?.isSearching = false
        }
    }
}