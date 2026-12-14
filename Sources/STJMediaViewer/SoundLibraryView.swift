import AppKit
import STJCore
import SwiftUI

/// 音效库模型：直接查当前素材库里的音频素材，支持搜索、按目录分组与试听。
@MainActor
final class SoundLibraryModel: ObservableObject {
    struct Section: Identifiable {
        let id: String
        let title: String
        let rows: [SoundRow]
    }

    struct SoundRow: Identifiable {
        let asset: Asset
        var id: String { asset.id }
        var name: String { asset.fileName }
        var folder: String {
            let relative = (asset.relativePath as NSString?) ?? ""
            let parent = relative.deletingLastPathComponent
            return parent.isEmpty || parent == "." ? "根目录" : parent
        }
        var durationText: String { asset.durationText ?? "—" }
    }

    @Published private(set) var sections: [Section] = []
    @Published var searchText = ""
    @Published var selectedID: String?
    /// 框选/⌘点击的多选集（选中状态与「正在试听」分开，方便拖动多个文件）。
    @Published var selection: Set<String> = []
    /// 卡片矩形（全局坐标），供框选命中计算。
    @Published var cardFrames: [String: CGRect] = [:]
    @Published private(set) var isLoading = false
    @Published private(set) var totalCount = 0

    private var allRows: [SoundRow] = []
    private weak var library: LibraryModel?

    /// 全部音频总时长（标题栏与分组摘要用）。
    var totalDuration: Double {
        allRows.reduce(0) { $0 + ($1.asset.durationSeconds ?? 0) }
    }

    func load(from library: LibraryModel) {
        self.library = library
        guard let catalog = library.catalog else {
            allRows = []
            sections = []
            totalCount = 0
            return
        }
        isLoading = true
        do {
            var filter = AssetFilter()
            filter.kinds = [3]
            let assets = try catalog.loadAssets(filter: filter, sort: SortDescriptor(key: .fileName, ascending: true))
            allRows = assets.map { SoundRow(asset: $0) }
            totalCount = allRows.count
            applyFilter()
        } catch {
            AppLog.error("音效库读取失败：\(error.localizedDescription)")
            allRows = []
            sections = []
            totalCount = 0
        }
        isLoading = false
    }

    func applyFilter() {
        let keyword = searchText.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let filtered = keyword.isEmpty
            ? allRows
            : allRows.filter {
                $0.name.lowercased().contains(keyword) || $0.folder.lowercased().contains(keyword)
            }
        var grouped: [String: [SoundRow]] = [:]
        for row in filtered {
            grouped[row.folder, default: []].append(row)
        }
        sections = grouped.keys.sorted { $0.localizedStandardCompare($1) == .orderedAscending }.map { folder in
            Section(id: folder, title: folder, rows: grouped[folder] ?? [])
        }
    }

    func row(for id: String) -> SoundRow? {
        allRows.first { $0.id == id }
    }

    func updateCardFrames(_ frames: [String: CGRect]) {
        guard frames != cardFrames else { return }
        cardFrames = frames
    }

    /// 点击卡片：默认单选并设为当前素材；⌘ 切换多选；⇧ 在当前目录内连选。
    func handleTap(_ row: SoundRow, modifiers: NSEvent.ModifierFlags) {
        if modifiers.contains(.command) {
            if selection.contains(row.id) {
                selection.remove(row.id)
            } else {
                selection.insert(row.id)
            }
            selectedID = selection.contains(row.id) ? row.id : selection.first
        } else if modifiers.contains(.shift),
                  let anchor = selectedID ?? selection.first,
                  let section = sections.first(where: { $0.rows.contains(where: { $0.id == anchor }) }),
                  let from = section.rows.firstIndex(where: { $0.id == anchor }),
                  let to = section.rows.firstIndex(where: { $0.id == row.id }) {
            let range = from <= to ? from...to : to...from
            selection = Set(section.rows[range].map(\.id))
            selectedID = row.id
        } else {
            selection = [row.id]
            selectedID = row.id
        }
    }

    /// 拖拽要带走的文件：拖动的是已选素材时带走整个多选，否则只带当前这张。
    func dragURLs(for row: SoundRow) -> [URL] {
        if selection.contains(row.id), selection.count > 1 {
            return allRows.filter { selection.contains($0.id) }.map(\.asset.fileURL)
        }
        return [row.asset.fileURL]
    }

    func setSelection(_ ids: Set<String>) {
        guard ids != selection else { return }
        selection = ids
        if let id = selectedID, !ids.contains(id) {
            selectedID = ids.first
        } else if selectedID == nil {
            selectedID = ids.first
        }
    }

    func toggle(_ row: SoundRow) {
        selectedID = row.id
        AudioPreviewPlayer.shared.toggle(row.asset.fileURL,
                                         name: row.name,
                                         durationHint: row.asset.durationSeconds)
    }

    /// 空格键：有正在播放/暂停的素材就切换它，否则播放选中项，再否则第一条。
    func toggleSpace() {
        let player = AudioPreviewPlayer.shared
        if let url = player.currentURL, let row = allRows.first(where: { $0.asset.fileURL == url }) {
            toggle(row)
            return
        }
        if let id = selectedID, let row = row(for: id) {
            toggle(row)
            return
        }
        if let row = allRows.first { toggle(row) }
    }

    /// 从波形上的落点开始播放（没在播就先起播）。
    func seek(_ row: SoundRow, to fraction: Double) {
        selectedID = row.id
        let player = AudioPreviewPlayer.shared
        if player.currentURL != row.asset.fileURL {
            player.play(row.asset.fileURL, name: row.name, durationHint: row.asset.durationSeconds)
        }
        player.seek(progress: min(max(fraction, 0), 1))
    }

    func revealInLibrary(_ row: SoundRow) {
        library?.handleTap(asset: row.asset, modifiers: [])
    }

    /// DEBUG 验收：播放第一条音频并定位到指定比例，便于截图播放头。
    func previewFirst(at progress: Double) {
        guard let row = sections.first?.rows.first ?? allRows.first else { return }
        seek(row, to: progress)
    }
}

// MARK: - 音效库页面（在主窗口内容区，与时间线/地图同级）

struct SoundLibraryView: View {
    @EnvironmentObject private var model: LibraryModel
    @StateObject private var sound = SoundLibraryModel()
    @ObservedObject private var player = AudioPreviewPlayer.shared
    @State private var spaceKeyMonitor: Any?
    @State private var marqueeStart: CGPoint?
    @State private var marqueeRect: CGRect?
    @State private var marqueeBase: Set<String> = []
    @State private var marqueeAdditive = false

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            content
            Divider()
            transportBar
        }
        .onAppear {
            sound.load(from: model)
            installSpaceKeyMonitor()
            #if DEBUG
            if let index = CommandLine.arguments.firstIndex(of: "-soundPlayFirstOnLaunch"),
               index + 1 < CommandLine.arguments.count,
               let progress = Double(CommandLine.arguments[index + 1]) {
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.6) {
                    sound.previewFirst(at: progress)
                }
            }
            #endif
        }
        .onChange(of: model.assets.count) { _, _ in sound.load(from: model) }
        .onDisappear {
            removeSpaceKeyMonitor()
            AudioPreviewPlayer.shared.stop()
        }
    }

    /// 空格播放/暂停：只在音效库页生效，输入框编辑时不拦截。
    private func installSpaceKeyMonitor() {
        guard spaceKeyMonitor == nil else { return }
        spaceKeyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            guard event.keyCode == 49,
                  event.modifierFlags.intersection([.command, .option, .control]).isEmpty,
                  !(event.window?.firstResponder is NSTextView) else {
                return event
            }
            sound.toggleSpace()
            return nil
        }
    }

    private func removeSpaceKeyMonitor() {
        if let monitor = spaceKeyMonitor {
            NSEvent.removeMonitor(monitor)
            spaceKeyMonitor = nil
        }
    }

    private var header: some View {
        HStack(spacing: 10) {
            Image(systemName: "waveform.circle.fill")
                .font(.system(size: 16))
                .foregroundStyle(.tint)
            VStack(alignment: .leading, spacing: 1) {
                Text("音效库").font(.system(size: 13, weight: .semibold))
                Text("\(sound.totalCount) 个音频素材 · 共 \(soundTimeText(sound.totalDuration))"
                     + (sound.searchText.isEmpty ? "" : " · 筛选出 \(sound.sections.reduce(0) { $0 + $1.rows.count }) 个"))
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
            }
            Spacer()
            NativeSearchField(text: $sound.searchText, placeholder: "搜索音效名称或目录", focusTrigger: false)
                .frame(width: 230)
                .onChange(of: sound.searchText) { _, _ in sound.applyFilter() }
            Button {
                model.showsSoundLibrary = false
            } label: {
                Label("返回网格", systemImage: "square.grid.2x2")
                    .font(.system(size: 11))
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
            .help("回到网格视图（⌥⌘S）")
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
    }

    @ViewBuilder
    private var content: some View {
        if sound.isLoading {
            ProgressView("正在读取音频素材…")
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else if sound.sections.isEmpty {
            ContentUnavailableView {
                Label(sound.totalCount == 0 ? "素材库里还没有音频" : "没有匹配的音效", systemImage: "waveform")
            } description: {
                Text(sound.totalCount == 0
                     ? "在「扫描导入」里选择包含 wav / mp3 / m4a / flac 等音频的目录，就会在这里列出并可试听。"
                     : "换个关键词试试。")
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else {
            ZStack(alignment: .topLeading) {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 16, pinnedViews: [.sectionHeaders]) {
                        ForEach(sound.sections) { section in
                            Section {
                                LazyVGrid(columns: [GridItem(.adaptive(minimum: 216, maximum: 268), spacing: 12, alignment: .top)],
                                          alignment: .leading,
                                          spacing: 12) {
                                    ForEach(section.rows) { row in
                                        SoundCardCell(sound: sound,
                                                      row: row,
                                                      onTap: { sound.handleTap(row, modifiers: NSEvent.modifierFlags) },
                                                      dragURLs: { sound.dragURLs(for: row) },
                                                      reveal: { sound.revealInLibrary(row) })
                                    }
                                }
                                .padding(.horizontal, 14)
                                .padding(.bottom, 6)
                            } header: {
                                sectionHeader(section)
                            }
                        }
                    }
                    .padding(.vertical, 4)
                }
                .scrollContentBackground(.hidden)
                .background(marqueeSurface)
                .onPreferenceChange(CardFramePreferenceKey.self) { frames in
                    sound.updateCardFrames(frames)
                }
                marqueeOverlay
            }
        }
    }

    /// 框选（橡皮筋）：在卡片间隙或空白处按下拖动即可实时多选。
    private var marqueeSurface: some View {
        Color.clear
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        if marqueeStart == nil {
                            marqueeStart = value.startLocation
                            marqueeBase = NSEvent.modifierFlags.contains(.shift)
                                || NSEvent.modifierFlags.contains(.command) ? sound.selection : []
                            marqueeAdditive = NSEvent.modifierFlags.contains(.shift)
                                || NSEvent.modifierFlags.contains(.command)
                        }
                        guard let start = marqueeStart else { return }
                        let rect = MarqueeGeometry.rect(from: start, to: value.location)
                        marqueeRect = rect
                        guard !MarqueeGeometry.isClick(rect) else { return }
                        let hits = MarqueeGeometry.selection(in: rect,
                                                             frames: sound.cardFrames,
                                                             current: marqueeBase,
                                                             shift: marqueeAdditive,
                                                             command: false)
                        sound.setSelection(hits)
                    }
                    .onEnded { value in
                        defer {
                            marqueeStart = nil
                            marqueeRect = nil
                            marqueeBase = []
                            marqueeAdditive = false
                        }
                        guard let start = marqueeStart else { return }
                        let rect = MarqueeGeometry.rect(from: start, to: value.location)
                        guard !MarqueeGeometry.isClick(rect) else {
                            sound.setSelection([])
                            return
                        }
                        let hits = MarqueeGeometry.selection(in: rect,
                                                             frames: sound.cardFrames,
                                                             current: marqueeBase,
                                                             shift: marqueeAdditive,
                                                             command: false)
                        sound.setSelection(hits)
                    }
            )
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

    private func sectionHeader(_ section: SoundLibraryModel.Section) -> some View {
        HStack(spacing: 6) {
            Image(systemName: "folder")
                .font(.system(size: 10))
                .foregroundStyle(.secondary)
            Text(section.title)
                .font(.system(size: 11, weight: .semibold))
            Text("\(section.rows.count) 个")
                .font(.system(size: 10))
                .foregroundStyle(.secondary)
            Text("· 共 \(soundTimeText(section.rows.reduce(0) { $0 + ($1.asset.durationSeconds ?? 0) }))")
                .font(.system(size: 10, design: .monospaced))
                .foregroundStyle(.tertiary)
            Spacer()
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 5)
        .background(.bar)
    }

    private var transportBar: some View {
        HStack(spacing: 10) {
            if let currentURL = player.currentURL {
                Button {
                    AudioPreviewPlayer.shared.toggle(currentURL)
                } label: {
                    Image(systemName: player.isPlaying ? "pause.fill" : "play.fill")
                        .font(.system(size: 10))
                }
                .buttonStyle(.plain)
                .help(player.isPlaying ? "暂停" : "播放")
                Text("\(player.currentName) · \(soundTimeText(player.currentTime)) / \(soundTimeText(player.duration))")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                Slider(value: Binding(get: { player.progress },
                                      set: { player.seek(progress: $0) }), in: 0...1)
                    .frame(width: 220)
                    .controlSize(.mini)
                Button {
                    AudioPreviewPlayer.shared.stop()
                } label: {
                    Image(systemName: "stop.circle")
                        .font(.system(size: 13))
                        .foregroundStyle(.secondary)
                }
                .buttonStyle(.plain)
                .help("停止试听")
            } else {
                Text("单击波形试听 / 暂停 · 在波形上拖动定位播放头 · 双击在素材库中显示")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Text("空格：播放 / 暂停")
                .font(.system(size: 10.5))
                .foregroundStyle(.tertiary)
            Text("\(sound.totalCount) 个音频")
                .font(.system(size: 10.5))
                .foregroundStyle(.secondary)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
    }
}

// MARK: - 音效卡片单元：选中、双击定位到素材库、右键菜单与「拖动标题拖出文件」

private struct SoundCardCell: View {
    @ObservedObject var sound: SoundLibraryModel
    @ObservedObject private var player = AudioPreviewPlayer.shared
    let row: SoundLibraryModel.SoundRow
    let onTap: () -> Void
    let dragURLs: () -> [URL]
    let reveal: () -> Void
    @StateObject private var dragAnchor = CardDragAnchor()

    var body: some View {
        SoundBlockCard(row: row,
                       isSelected: sound.selection.contains(row.id),
                       isCurrent: player.currentURL == row.asset.fileURL,
                       progress: player.currentURL == row.asset.fileURL ? player.progress : 0,
                       isPlaying: player.isPlaying(row.asset.fileURL),
                       onTap: onTap,
                       onDragStart: { dragAnchor.begin(urls: dragURLs()) },
                       onPlayPause: { sound.toggle(row) },
                       onSeek: { fraction in sound.seek(row, to: fraction) })
            .background(CardDragAnchorView(anchor: dragAnchor))
            .background(
                GeometryReader { proxy in
                    Color.clear
                        .preference(key: CardFramePreferenceKey.self,
                                    value: [row.id: proxy.frame(in: .global)])
                }
            )
            .onTapGesture(count: 2) { reveal() }
            .onTapGesture { onTap() }
            .contextMenu {
                if sound.selection.count > 1, sound.selection.contains(row.id) {
                    Button("在素材库中显示所选（\(sound.selection.count) 个）") {
                        for id in sound.selection {
                            if let item = sound.row(for: id) { sound.revealInLibrary(item) }
                        }
                    }
                } else {
                    Button("在素材库中显示") { reveal() }
                }
                Button("试听 / 暂停") { sound.toggle(row) }
                Divider()
                Button("在 Finder 中显示") {
                    NSWorkspace.shared.activateFileViewerSelecting([row.asset.fileURL])
                }
            }
    }
}

// MARK: - 素材块卡片：波形区固定高度并统一对齐（含端点刻度与可拖动播放头）

private struct SoundBlockCard: View {
    let row: SoundLibraryModel.SoundRow
    let isSelected: Bool
    let isCurrent: Bool
    let progress: Double
    let isPlaying: Bool
    let onTap: () -> Void
    let onDragStart: () -> Void
    let onPlayPause: () -> Void
    let onSeek: (Double) -> Void

    @State private var hovering = false
    @State private var scrubFraction: Double?
    @State private var isScrubbing = false

    private var fraction: Double {
        scrubFraction ?? (isCurrent ? progress : 0)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            timeline
            // 名称与元数据固定两行：不同卡片的波形区高度一致，名称行也对齐；
            // 在这块「标题区」按下拖动即可把文件拖出到 Finder（与网格视图一致）。
            VStack(alignment: .leading, spacing: 3) {
                Text(row.name)
                    .font(.system(size: 12, weight: isCurrent ? .semibold : .regular))
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .frame(maxWidth: .infinity, alignment: .leading)
                HStack(spacing: 6) {
                    Text(row.durationText)
                        .font(.system(size: 9.5, design: .monospaced))
                    Text(row.asset.formatCode.uppercased())
                        .font(.system(size: 9))
                    Spacer(minLength: 0)
                    if let size = row.asset.sizeBytes as Int64?, size > 0 {
                        Text(ByteCountFormatter.string(fromByteCount: size, countStyle: .file))
                            .font(.system(size: 9))
                    }
                }
                .foregroundStyle(.secondary)
            }
            .contentShape(Rectangle())
            .simultaneousGesture(
                DragGesture(minimumDistance: 6)
                    .onChanged { _ in onDragStart() }
            )
        }
        .padding(8)
        .background(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .fill(isSelected
                      ? Color.accentColor.opacity(0.10)
                      : Color(nsColor: .controlBackgroundColor).opacity(hovering ? 1 : 0.55))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .strokeBorder(isSelected ? Color.accentColor.opacity(0.7)
                                         : Color.primary.opacity(hovering ? 0.12 : 0.06),
                              lineWidth: 1)
        )
        .contentShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
        .onHover { hovering = $0 }
    }

    /// 波形区：固定 76pt 高、统一内边距；两端刻度与播放头都落在同一基线上，多张卡片并排时波形对齐。
    private var timeline: some View {
        GeometryReader { geo in
            let width = max(geo.size.width, 1)
            let height = max(geo.size.height, 1)
            ZStack(alignment: .bottomLeading) {
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(Color(nsColor: .quaternarySystemFill))
                AudioWaveformView(url: row.asset.fileURL, tint: isCurrent ? .accentColor : .secondary)
                    .frame(height: 52)
                    .frame(maxHeight: .infinity, alignment: .top)
                    .padding(.horizontal, 10)
                    .padding(.top, 6)
                HStack(spacing: 0) {
                    Text("0:00")
                    Spacer()
                    Text(soundTimeText(row.asset.durationSeconds ?? 0))
                }
                .font(.system(size: 8, design: .monospaced))
                .foregroundStyle(.tertiary)
                .padding(.horizontal, 8)
                .padding(.bottom, 3)
                .allowsHitTesting(false)
                Rectangle()
                    .fill(Color.accentColor)
                    .frame(width: 1.5, height: max(height - 8, 1))
                    .offset(x: width * fraction - 0.75, y: -4)
                    .opacity(scrubFraction != nil || (isCurrent && (isPlaying || fraction < 0.999)) ? 1 : 0)
                    .allowsHitTesting(false)
                if hovering || isCurrent {
                    Button(action: onPlayPause) {
                        Image(systemName: isPlaying ? "pause.fill" : "play.fill")
                            .font(.system(size: 10, weight: .semibold))
                            .foregroundStyle(isPlaying ? Color.accentColor : Color.secondary)
                            .frame(width: 22, height: 22)
                            .background(Circle().fill(.regularMaterial))
                            .overlay(Circle().strokeBorder(Color.primary.opacity(0.08), lineWidth: 0.5))
                    }
                    .buttonStyle(.plain)
                    .padding(5)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topTrailing)
                    .help(isPlaying ? "暂停试听" : "试听（空格）")
                }
            }
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        if abs(value.translation.width) > 3 { isScrubbing = true }
                        guard isScrubbing else { return }
                        let f = min(max(value.location.x / width, 0), 1)
                        scrubFraction = f
                        onSeek(f)
                    }
                    .onEnded { value in
                        if isScrubbing {
                            onSeek(min(max(value.location.x / width, 0), 1))
                        } else {
                            onPlayPause()
                        }
                        scrubFraction = nil
                        isScrubbing = false
                    }
            )
        }
        .frame(height: 76)
    }
}

/// 秒数 → `m:ss`（行、分组摘要与底栏共用）。
private func soundTimeText(_ seconds: Double) -> String {
    guard seconds.isFinite, seconds > 0 else { return "0:00" }
    let total = Int(seconds.rounded())
    return String(format: "%d:%02d", total / 60, total % 60)
}
