import AppKit
import STJCore
import SwiftUI

/// 网格与框选共用的坐标系名称。
enum LibraryGeometry {
    static let gridSpace = "libraryGrid"
}

struct LibraryContentView: View {
    @EnvironmentObject private var model: LibraryModel
    @EnvironmentObject private var settings: SettingsStore

    @State private var showsFilters = false
    @State private var searchFocusRequested = false
    @State private var cardFrames: [String: CGRect] = [:]
    @State private var marqueeStart: CGPoint?
    @State private var marqueeRect: CGRect?
    @State private var marqueeBaseSelection: Set<String> = []
    @State private var marqueeAdditive = false
    @State private var gridZoomMonitor: Any?
    @State private var pendingMarqueeSelection: Set<String>?
    @State private var marqueeFlushTask: Task<Void, Never>?

    private var columns: [GridItem] {
        let minimum = model.density.isList ? model.density.thumbnailMinWidth : model.gridCellWidth
        return [GridItem(.adaptive(minimum: minimum, maximum: minimum * 1.6), spacing: 12, alignment: .top)]
    }

    var body: some View {
        VStack(spacing: 0) {
            if !model.tabs.isEmpty {
                LibraryTabBar()
            }
            if let group = model.expandedGroup {
                groupBanner(group)
            }
            headerBar
            Divider()
            content
            if !model.showsSoundLibrary && !model.showsVisualSearch {
                Divider()
                statusBar
            }
        }
        .background(Color(nsColor: .windowBackgroundColor))
        .toolbar { toolbarContent }
        .task {
            #if DEBUG
            // 仅 Debug：无辅助功能权限时用启动参数验证搜索框聚焦与过滤联动。
            if UserDefaults.standard.bool(forKey: "focusSearchOnLaunch") {
                try? await Task.sleep(nanoseconds: 900_000_000)
                searchFocusRequested.toggle()
            }
            #endif
        }
        .onChange(of: model.searchFocused) { _, focused in
            if focused {
                searchFocusRequested.toggle()
                model.searchFocused = false
            }
        }
    }

    // MARK: 顶部工具条

    @ToolbarContentBuilder
    private var toolbarContent: some ToolbarContent {
        ToolbarItemGroup(placement: .primaryAction) {
            Button {
                showsFilters.toggle()
            } label: {
                Label("筛选", systemImage: model.filter.isEmpty ? "line.3.horizontal.decrease.circle" : "line.3.horizontal.decrease.circle.fill")
            }
            .help("筛选面板")
            .popover(isPresented: $showsFilters, arrowEdge: .bottom) {
                FilterPanelView()
                    .environmentObject(model)
                    .environmentObject(settings)
            }

            sortMenu

            Menu {
                Picker("显示方式", selection: Binding(
                    get: { model.displayMode },
                    set: { model.setDisplayMode($0) }
                )) {
                    ForEach(LibraryModel.DisplayMode.allCases) { mode in
                        Label(mode.title, systemImage: mode.symbol).tag(mode)
                    }
                }
                .pickerStyle(.inline)
            } label: {
                Label("显示方式", systemImage: model.displayMode.symbol)
            }
            .help("显示方式：网格 / 列表 / 时间线 / 地图")

            Button {
                Task { await model.reloadNow(reason: "手动刷新") }
            } label: {
                Label("刷新", systemImage: "arrow.clockwise")
            }
            .help("刷新素材库（⌘R）")
            .disabled(model.catalog == nil)

            Button {
                model.isBatchEditorPresented = true
            } label: {
                Label("批量填写", systemImage: "square.and.pencil")
            }
            .help("批量填写所选素材（⇧⌘E）")
            Button {
                settings.showsInspector.toggle()
            } label: {
                Label("检视面板", systemImage: "sidebar.trailing")
            }
            .help("显示/隐藏检视面板（⌘⌥I）")
        }
    }

    private var sortMenu: some View {
        Menu {
            Picker("排序字段", selection: Binding(
                get: { model.sort.key },
                set: { key in
                    model.sort = SortDescriptor(key: key, ascending: model.sort.ascending)
                }
            )) {
                ForEach(SortKey.allCases) { key in
                    Text(key.title).tag(key)
                }
            }
            Divider()
            Toggle("升序", isOn: Binding(
                get: { model.sort.ascending },
                set: { model.sort.ascending = $0 }
            ))
        } label: {
            Label(model.sort.key.title, systemImage: "arrow.up.arrow.down")
        }
        .help("排序方式")
    }

    // MARK: 面包屑 + 快捷筛选

    private var headerBar: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                Menu {
                    Picker("搜索方式", selection: Binding(
                        get: { model.searchMode },
                        set: { mode in
                            model.searchMode = mode
                            model.showsVisualSearch = (mode == .visual)
                            if mode == .visual { model.presentVisualSearch() }
                        }
                    )) {
                        ForEach(LibraryModel.SearchMode.allCases) { mode in
                            Label(mode.title, systemImage: mode.symbol).tag(mode)
                        }
                    }
                    .pickerStyle(.inline)
                } label: {
                    Image(systemName: model.searchMode.symbol)
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(model.searchMode == .visual ? Color.accentColor : Color.secondary)
                        .frame(width: 22, height: 20)
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .help("搜索方式：文字搜索 / 画面搜索")

                NativeSearchField(text: $model.filter.searchText,
                                  placeholder: model.searchMode == .text
                                      ? "搜索文件名、关键词、城市"
                                      : "画面搜索：把图片拖进来或在右侧选图",
                                  focusTrigger: searchFocusRequested)
                    .frame(width: 240)
                Image(systemName: "folder")
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                Text(model.breadcrumb)
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.middle)
                Spacer()
                if model.filter.activeCount > 0 {
                    Button("清除筛选") { model.clearFilters() }
                        .buttonStyle(.link)
                        .font(.system(size: 11))
                }
            }
            ScrollView(.horizontal, showsIndicators: false) {
                GlassCluster(spacing: 6) {
                HStack(spacing: 6) {
                    FilterChip(title: "精选", symbol: "star.fill", isActive: model.filter.pick == 1) {
                        var next = model.filter
                        next.pick = next.pick == 1 ? nil : 1
                        model.filter = next
                    }
                    FilterChip(title: "废片", symbol: "trash", isActive: model.filter.pick == 0) {
                        var next = model.filter
                        next.pick = next.pick == 0 ? nil : 0
                        model.filter = next
                    }
                    FilterChip(title: "评分 ≥ 4", symbol: "star.leadinghalf.filled",
                               isActive: model.filter.ratings == Set([4, 5])) {
                        var next = model.filter
                        next.ratings = next.ratings == Set([4, 5]) ? [] : Set([4, 5])
                        model.filter = next
                    }
                    FilterChip(title: "已调色", symbol: "paintpalette", isActive: model.filter.postProcesses == [2]) {
                        var next = model.filter
                        next.postProcesses = next.postProcesses == [2] ? [] : [2]
                        model.filter = next
                    }
                    FilterChip(title: "Log 素材", symbol: "camera.filters", isActive: model.filter.logMode == true) {
                        var next = model.filter
                        next.logMode = next.logMode == true ? nil : true
                        model.filter = next
                    }
                    FilterChip(title: "城市未填写", symbol: "mappin.slash",
                               isActive: model.filter.unsetDimensions.contains(.city)) {
                        var next = model.filter
                        if next.unsetDimensions.contains(.city) {
                            next.unsetDimensions.remove(.city)
                        } else {
                            next.unsetDimensions.insert(.city)
                        }
                        model.filter = next
                    }
                    FilterChip(title: "主题未填写", symbol: "tag.slash",
                               isActive: model.filter.unsetDimensions.contains(.theme)) {
                        var next = model.filter
                        if next.unsetDimensions.contains(.theme) {
                            next.unsetDimensions.remove(.theme)
                        } else {
                            next.unsetDimensions.insert(.theme)
                        }
                        model.filter = next
                    }
                    Divider().frame(height: 16)
                    ForEach(model.filter.years.sorted(), id: \.self) { year in
                        FilterChip(title: year, symbol: "calendar") {
                            var next = model.filter
                            next.years.remove(year)
                            model.filter = next
                        }
                    }
                    ForEach(model.filter.cities.sorted(), id: \.self) { city in
                        FilterChip(title: city, symbol: "mappin") {
                            var next = model.filter
                            next.cities.remove(city)
                            model.filter = next
                        }
                    }
                    ForEach(model.filter.themes.sorted(), id: \.self) { theme in
                        FilterChip(title: theme, symbol: "tag") {
                            var next = model.filter
                            next.themes.remove(theme)
                            model.filter = next
                        }
                    }
                }
                .padding(.vertical, 1)
                }
            }
        }
        .padding(.horizontal, 14)
        .padding(.top, 8)
        .padding(.bottom, 6)
    }

    private func groupBanner(_ group: MergeGroup) -> some View {
        HStack(spacing: 8) {
            Image(systemName: "rectangle.stack.fill").foregroundStyle(Color.accentColor)
            Text("正在查看合并组“\(group.name)”的 \(group.count) 个成员")
                .font(.system(size: 11))
            Spacer()
            Button("收起合并组") { model.expandedGroup = nil }
                .buttonStyle(.bordered)
                .controlSize(.small)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 7)
        .background(Color.accentColor.opacity(0.12))
    }

    // MARK: 内容

    @ViewBuilder
    private var content: some View {
        if model.dataDirectory == nil {
            EmptyLibraryView {
                Task { await model.openFromPanel() }
            }
        } else if model.showsVisualSearch {
            VisualSearchView(search: model.visualSearch)
                .environmentObject(model)
        } else if model.showsSoundLibrary {
            SoundLibraryView()
                .environmentObject(model)
        } else if model.showsMap {
            PhotoMapView()
        } else if model.showsTimeline {
            timelineContent
        } else if model.assets.isEmpty {
            noResultsView
        } else if model.density.isList {
            listContent
        } else {
            gridContent
        }
    }

    /// 空结果引导：区分「库是空的」与「筛选后没有结果」，并给出可执行的下一步。
    private var noResultsView: some View {
        if model.showsSoundLibrary {
            return AnyView(ContentUnavailableView {
                Label("还没有音效素材", systemImage: "music.note")
            } description: {
                Text("把音频文件放进素材目录后会自动索引；也可以在网格里按「音效素材」筛选。")
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity))
        }
        return AnyView(ContentUnavailableView {
            Label(model.filter.isEmpty ? "素材库是空的" : "没有符合条件的素材",
                  systemImage: model.filter.isEmpty ? "photo.on.rectangle.angled" : "line.3.horizontal.decrease.circle")
        } description: {
            if model.filter.isEmpty {
                Text("这个目录里还没有图片或视频。把素材放进目录后会自动索引，也可以换一个目录。")
            } else {
                Text("试试清除筛选或搜索词。如果记得画面内容，也可以用「画面搜索」按图找相似素材（\u{21E7}\u{2318}F）。")
            }
        } actions: {
            if !model.filter.isEmpty {
                Button("清除全部筛选") { model.clearFilters() }
                    .buttonStyle(.borderedProminent)
            }
            Button(model.showsVisualSearch ? "关闭画面搜索" : "画面搜索…") {
                model.toggleVisualSearch()
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity))
    }

    private var gridContent: some View {
        ScrollView {
            LazyVGrid(columns: columns, alignment: .leading, spacing: 12) {
                ForEach(model.assets) { asset in
                    AssetCardView(asset: asset,
                                  density: model.density,
                                  isSelected: model.selection.contains(asset.id),
                                  cellWidth: model.gridCellWidth)
                }
            }
            .padding(14)
            .background(marqueeSurface)
            .overlay(marqueeOverlay)
            .coordinateSpace(name: LibraryGeometry.gridSpace)
            .onPreferenceChange(CardFramePreferenceKey.self) { frames in
                // 预览浮层没打开时不需要卡片矩形：滚动/缩放时持续上报会造成整屏重排，
                // 这是 1.46.0 里「滑动掉帧」的主因，这里只在需要时同步给模型。
                guard model.previewAssetID != nil else { return }
                guard frames != cardFrames else { return }
                cardFrames = frames
                model.updateCardFrames(frames)
            }
            .animation(.snappy(duration: 0.24), value: model.assets.map(\.id))

        }
        .scrollContentBackground(.hidden)
        .onAppear { installGridZoomMonitor() }
        .onDisappear { removeGridZoomMonitor() }
    }

    // MARK: 时间线

    /// 按拍摄日分组的时间线：每天一条横向缩略图带，日期倒序，未标注日期排最后。
    private var timelineContent: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 16, pinnedViews: [.sectionHeaders]) {
                ForEach(Timeline.sections(from: model.assets)) { section in
                    Section {
                        ScrollView(.horizontal, showsIndicators: false) {
                            LazyHStack(alignment: .top, spacing: 12) {
                                ForEach(section.assets) { asset in
                                    AssetCardView(asset: asset,
                                                  density: model.density,
                                                  isSelected: model.selection.contains(asset.id),
                                                  cellWidth: model.gridCellWidth)
                                        .frame(width: timelineCardWidth)
                                }
                            }
                            .padding(.horizontal, 14)
                            .padding(.bottom, 6)
                        }
                    } header: {
                        HStack(spacing: 8) {
                            Image(systemName: "calendar.day.timeline.left")
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                            Text(section.title)
                                .font(.system(size: 12, weight: .semibold))
                            Text("\(section.count) 张")
                                .font(.system(size: 10))
                                .foregroundStyle(.secondary)
                            Spacer()
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 6)
                        .background(.bar)
                    }
                }
            }
            .padding(.vertical, 8)
        }
        .scrollContentBackground(.hidden)
    }

    private var timelineCardWidth: CGFloat {
        model.gridCellWidth + 44
    }

    // MARK: 框选（橡皮筋）

    /// 空白处按下拖动即开始框选；卡片上的点击/拖拽不受影响。
    private var marqueeSurface: some View {
        Color.clear
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        if marqueeStart == nil {
                            marqueeStart = value.startLocation
                            marqueeBaseSelection = model.selection
                            let modifiers = NSEvent.modifierFlags
                            marqueeAdditive = modifiers.contains(.shift) || modifiers.contains(.command)
                        }
                        guard let start = marqueeStart else { return }
                        let rect = MarqueeGeometry.rect(from: start, to: value.location)
                        marqueeRect = rect
                        // 拖动过程中实时更新：以按下瞬间的选择为基准，避免累积抖动。
                        guard !MarqueeGeometry.isClick(rect) else { return }
                        let hits = MarqueeGeometry.selection(in: rect,
                                                             frames: cardFrames,
                                                             current: marqueeBaseSelection,
                                                             shift: marqueeAdditive,
                                                             command: false)
                        scheduleMarqueeSelection(hits)
                    }
                    .onEnded { value in
                        defer {
                            marqueeStart = nil
                            marqueeRect = nil
                            marqueeBaseSelection = []
                            marqueeAdditive = false
                        }
                        guard let start = marqueeStart else {
                            model.clearSelection()
                            return
                        }
                        let rect = MarqueeGeometry.rect(from: start, to: value.location)
                        guard !MarqueeGeometry.isClick(rect) else {
                            model.clearSelection()
                            return
                        }
                        let hits = MarqueeGeometry.selection(in: rect,
                                                             frames: cardFrames,
                                                             current: marqueeBaseSelection,
                                                             shift: marqueeAdditive,
                                                             command: false)
                        flushMarqueeSelection(hits)
                        if !model.selection.isEmpty {
                            AppLog.debug("框选：命中 \(model.selection.count) 张")
                        }
                    }
            )
    }

    /// 框选命中集合以 ~40ms 节流写回，避免鼠标每移动 1pt 就重算整个网格。
    private func scheduleMarqueeSelection(_ ids: Set<String>) {
        pendingMarqueeSelection = ids
        guard marqueeFlushTask == nil else { return }
        marqueeFlushTask = Task { @MainActor in
            while pendingMarqueeSelection != nil {
                try? await Task.sleep(nanoseconds: 40_000_000)
                guard let next = pendingMarqueeSelection else { break }
                pendingMarqueeSelection = nil
                applySelectionWithoutAnimation(next)
            }
            marqueeFlushTask = nil
        }
    }

    private func flushMarqueeSelection(_ ids: Set<String>) {
        pendingMarqueeSelection = nil
        applySelectionWithoutAnimation(ids)
    }

    private func applySelectionWithoutAnimation(_ ids: Set<String>) {
        guard ids != model.selection else { return }
        var transaction = Transaction()
        transaction.disablesAnimations = true
        withTransaction(transaction) {
            model.selection = ids
        }
    }

    @ViewBuilder
    private var marqueeOverlay: some View {
        if let rect = marqueeRect, !MarqueeGeometry.isClick(rect) {
            RoundedRectangle(cornerRadius: 3, style: .continuous)
                .fill(Color.accentColor.opacity(0.12))
                .overlay(
                    RoundedRectangle(cornerRadius: 3, style: .continuous)
                        .strokeBorder(Color.accentColor, lineWidth: 1)
                )
                .frame(width: rect.width, height: rect.height)
                .position(x: rect.midX, y: rect.midY)
                .allowsHitTesting(false)
        }
    }

    private var listContent: some View {
        List(selection: $model.selection) {
            ForEach(model.assets) { asset in
                AssetListRow(asset: asset, isSelected: model.selection.contains(asset.id))
                    .tag(asset.id)
                    .onTapGesture(count: 2) {
                        model.selection = [asset.id]
                        model.openSelectionInDefaultApp()
                    }
                    .contextMenu {
                        Button("用默认应用打开") { model.selection = [asset.id]; model.openSelectionInDefaultApp() }
                        Button("在 Finder 中显示") { model.selection = [asset.id]; model.revealSelection() }
                        Divider()
                        Button("移到废纸篓", role: .destructive) { model.selection = [asset.id]; model.deleteSelection() }
                    }
            }
        }
        .listStyle(.inset)
    }

    // MARK: 状态栏

    private var statusBar: some View {
        HStack(spacing: 10) {
            if model.isLoading {
                ProgressView().controlSize(.small).scaleEffect(0.7)
            }
            if let progress = model.aiTagProgress {
            HStack(spacing: 6) {
                ProgressView().controlSize(.small)
                Text("AI 打标 \(progress.done)/\(progress.total)")
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
            }
        }
        if model.isImporting {
                ProgressView().controlSize(.small).scaleEffect(0.7)
                if let progress = model.importProgress, progress.total > 0 {
                    Text("导入中 \(progress.processed)/\(progress.total)")
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                } else {
                    Text("正在扫描…")
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                }
            }
            if model.isCloudSyncing, let progress = model.cloudSyncProgress {
                ProgressView(value: Double(progress.completed), total: Double(max(progress.total, 1)))
                    .progressViewStyle(.linear)
                    .frame(width: 90)
                Text("云同步 \(progress.completed)/\(progress.total) · \(ByteCountFormatter.string(fromByteCount: progress.bytesUploaded, countStyle: .file))")
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
            Text(model.statusMessage ?? model.statusLine)
                .font(.system(size: 10))
                .foregroundStyle(model.statusMessage == nil ? AnyShapeStyle(.secondary) : AnyShapeStyle(Color.accentColor))
                .lineLimit(1)
            Spacer()
            if model.selection.count == 1, let asset = model.primarySelection {
                Text("\(asset.fileName) · \(asset.sizeText)")
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            if let update = model.availableUpdate {
                Button {
                    model.openUpdatePage()
                } label: {
                    Label("新版本 \(update.version)", systemImage: "arrow.down.circle.fill")
                        .font(.system(size: 10, weight: .medium))
                }
                .buttonStyle(.plain)
                .foregroundStyle(Color.accentColor)
                .help("打开发行版页面查看 \(update.name)")
            }
            // 与 Windows 状态栏一致：素材 N / 筛选 N / 已选 N（数值用等宽数字防抖动）。
            HStack(spacing: 10) {
                Text("素材 \(model.totalCount)")
                if model.filter.activeCount > 0 || !model.filter.searchText.isEmpty {
                    Text("筛选 \(model.assets.count)").foregroundStyle(Color.accentColor)
                }
                if !model.selection.isEmpty {
                    Text("已选 \(model.selection.count)")
                }
            }
            .font(.system(size: 10))
            .monospacedDigit()
            .foregroundStyle(.secondary)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 5)
        .stjGlassCapsule(surface: .regular)
        .padding(.horizontal, 8)
        .padding(.bottom, 6)
    }
    // MARK: 网格实时缩放（触摸板捏合 / ⌃+滚轮）

    private func installGridZoomMonitor() {
        guard gridZoomMonitor == nil else { return }
        gridZoomMonitor = NSEvent.addLocalMonitorForEvents(matching: [.magnify, .scrollWheel]) { event in
            guard event.window === NSApp.mainWindow,
                  !model.density.isList,
                  !model.showsMap,
                  !model.showsTimeline else { return event }
            if event.type == .magnify {
                model.adjustGridCellWidth(by: event.magnification * model.gridCellWidth * 1.6)
                return nil
            }
            guard event.modifierFlags.contains(.control) else { return event }
            let delta = event.scrollingDeltaY
            guard abs(delta) > 0.01 else { return event }
            model.adjustGridCellWidth(by: delta * 1.2)
            return nil
        }
    }

    private func removeGridZoomMonitor() {
        if let monitor = gridZoomMonitor {
            NSEvent.removeMonitor(monitor)
            gridZoomMonitor = nil
        }
    }
}

extension LibraryDensity {
    var systemImage: String {
        switch self {
        case .small: return "square.grid.3x3"
        case .medium: return "square.grid.2x2"
        case .large: return "rectangle.grid.1x2"
        case .list: return "list.bullet"
        }
    }

}