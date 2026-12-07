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
    @Published private(set) var isLoading = false
    @Published private(set) var totalCount = 0

    private var allRows: [SoundRow] = []
    private weak var library: LibraryModel?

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

    /// 音频总时长（用于标题栏与分组摘要）。
    var totalDuration: Double {
        allRows.reduce(0) { $0 + ($1.asset.durationSeconds ?? 0) }
    }

    func row(for id: String) -> SoundRow? {
        allRows.first { $0.id == id }
    }

    func toggle(_ row: SoundRow) {
        selectedID = row.id
        AudioPreviewPlayer.shared.toggle(row.asset.fileURL,
                                         name: row.name,
                                         durationHint: row.asset.durationSeconds)
    }

    /// DEBUG 验收：播放第一条音频并定位到指定比例（用于截图播放头/时间线状态）。
    func previewFirst(at progress: Double) {
        guard let row = sections.first?.rows.first ?? allRows.first else { return }
        selectedID = row.id
        AudioPreviewPlayer.shared.play(row.asset.fileURL,
                                       name: row.name,
                                       durationHint: row.asset.durationSeconds)
        if progress > 0 {
            AudioPreviewPlayer.shared.seek(progress: progress)
        }
    }

    func revealInLibrary(_ row: SoundRow) {
        library?.handleTap(asset: row.asset, modifiers: [])
    }
}

// MARK: - 音效库面板

struct SoundLibraryView: View {
    @EnvironmentObject private var model: LibraryModel
    @Environment(\.dismiss) private var dismiss
    @StateObject private var sound = SoundLibraryModel()
    @ObservedObject private var player = AudioPreviewPlayer.shared

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            content
            Divider()
            footer
        }
        .frame(minWidth: 760, minHeight: 520)
        .background(Color(nsColor: .windowBackgroundColor))
        .onAppear {
            sound.load(from: model)
            #if DEBUG
            // 验收钩子：-soundPlayFirstOnLaunch <0…1> 让第一条音频起播并定位，便于截图播放头。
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
    }

    private var header: some View {
        HStack(spacing: 10) {
            Image(systemName: "waveform.circle.fill")
                .font(.system(size: 18))
                .foregroundStyle(.tint)
            VStack(alignment: .leading, spacing: 2) {
                Text("音效库").font(.system(size: 15, weight: .semibold))
                Text("\(sound.totalCount) 个音频素材 · 共 \(soundTimeText(sound.totalDuration))" + (sound.searchText.isEmpty ? "" : " · 筛选出 \(sound.sections.reduce(0) { $0 + $1.rows.count }) 个"))
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
            }
            Spacer()
            NativeSearchField(text: $sound.searchText, placeholder: "搜索音效名称或目录", focusTrigger: false)
                .frame(width: 220)
                .onChange(of: sound.searchText) { _, _ in sound.applyFilter() }
            Button {
                dismiss()
            } label: {
                Image(systemName: "xmark.circle.fill")
                    .font(.system(size: 15))
                    .foregroundStyle(.secondary)
            }
            .buttonStyle(.plain)
            .help("关闭音效库")
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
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
            // 时间线布局：每个目录一条横向时间线带，卡片 = 迷你时间轴（波形 + 刻度 + 播放头）。
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 16, pinnedViews: [.sectionHeaders]) {
                    ForEach(sound.sections) { section in
                        Section {
                            ScrollView(.horizontal, showsIndicators: false) {
                                LazyHStack(alignment: .top, spacing: 12) {
                                    ForEach(section.rows) { row in
                                        SoundTimelineCard(
                                            row: row,
                                            isSelected: sound.selectedID == row.id,
                                            isCurrent: player.currentURL == row.asset.fileURL,
                                            progress: player.currentURL == row.asset.fileURL ? player.progress : 0,
                                            isPlaying: player.isPlaying(row.asset.fileURL),
                                            onPlayPause: { sound.toggle(row) },
                                            onReveal: { sound.revealInLibrary(row) })
                                        .frame(width: cardWidth(for: row))
                                    }
                                }
                                .padding(.horizontal, 14)
                                .padding(.bottom, 8)
                            }
                        } header: {
                            sectionHeader(section)
                        }
                    }
                }
                .padding(.vertical, 8)
            }
            .scrollContentBackground(.hidden)
        }
    }

    /// 时长越长卡片越宽，横向带里读起来像一条时间线。
    private func cardWidth(for row: SoundLibraryModel.SoundRow) -> CGFloat {
        let seconds = row.asset.durationSeconds ?? 0
        return min(360, max(170, 150 + CGFloat(seconds) * 20))
    }

    private func sectionHeader(_ section: SoundLibraryModel.Section) -> some View {
        HStack(spacing: 6) {
            Image(systemName: "calendar.day.timeline.left")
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
        .padding(.vertical, 6)
        .background(.bar)
    }

    private var footer: some View {
        HStack(spacing: 10) {
            if let currentURL = player.currentURL {
                Image(systemName: player.isPlaying ? "speaker.wave.2.fill" : "pause.fill")
                    .foregroundStyle(.tint)
                Text("\(player.currentName) · \(timeText(player.currentTime)) / \(timeText(player.duration))")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                Slider(value: Binding(get: { player.progress },
                                      set: { player.seek(progress: $0) }), in: 0...1)
                    .frame(width: 240)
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
                Text("单击波形试听 / 暂停 · 拖动播放头定位 · 右键可在素材库中显示")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Text("\(sound.totalCount) 个音频")
                .font(.system(size: 10.5))
                .foregroundStyle(.secondary)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
    }

    private func timeText(_ seconds: Double) -> String { soundTimeText(seconds) }
}

private struct SoundTimelineCard: View {
    let row: SoundLibraryModel.SoundRow
    let isSelected: Bool
    let isCurrent: Bool
    let progress: Double
    let isPlaying: Bool
    let onPlayPause: () -> Void
    let onReveal: () -> Void

    @ObservedObject private var player = AudioPreviewPlayer.shared
    @State private var hovering = false
    @State private var scrubFraction: Double?
    @State private var isScrubbing = false

    private var fraction: Double {
        scrubFraction ?? (isCurrent ? progress : 0)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 5) {
                Text(row.name)
                    .font(.system(size: 11.5, weight: isCurrent ? .semibold : .regular))
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .onTapGesture(count: 2) { onReveal() }
                Spacer(minLength: 0)
                if isCurrent {
                    Image(systemName: isPlaying ? "speaker.wave.2.fill" : "pause.fill")
                        .font(.system(size: 9))
                        .foregroundStyle(.tint)
                }
            }
            timeline
            HStack(spacing: 6) {
                Text(row.durationText)
                    .font(.system(size: 9.5, design: .monospaced))
                    .foregroundStyle(.secondary)
                Text(row.asset.formatCode.uppercased())
                    .font(.system(size: 9))
                    .foregroundStyle(.tertiary)
                Spacer(minLength: 0)
                if let size = row.asset.sizeBytes as Int64?, size > 0 {
                    Text(ByteCountFormatter.string(fromByteCount: size, countStyle: .file))
                        .font(.system(size: 9))
                        .foregroundStyle(.tertiary)
                }
            }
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
        .contextMenu {
            Button("试听 / 暂停") { onPlayPause() }
            Button("在素材库中显示") { onReveal() }
            Divider()
            Button("在 Finder 中显示") {
                NSWorkspace.shared.activateFileViewerSelecting([row.asset.fileURL])
            }
        }
    }

    /// 迷你时间轴：波形 + 两端时间刻度 + 可拖动的播放头。
    private var timeline: some View {
        GeometryReader { geo in
            let width = max(geo.size.width, 1)
            ZStack(alignment: .bottomLeading) {
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(Color(nsColor: .quaternarySystemFill))
                AudioWaveformView(url: row.asset.fileURL, tint: isCurrent ? .accentColor : .secondary)
                    .padding(.horizontal, 8)
                    .padding(.top, 8)
                    .padding(.bottom, 14)
                VStack(spacing: 0) {
                    Spacer(minLength: 0)
                    HStack {
                        Text("0:00")
                        Spacer()
                        Text(soundTimeText(row.asset.durationSeconds ?? 0))
                    }
                    .font(.system(size: 8, design: .monospaced))
                    .foregroundStyle(.tertiary)
                    .padding(.horizontal, 6)
                    .padding(.bottom, 2)
                }
                .allowsHitTesting(false)
                Rectangle()
                    .fill(Color.accentColor)
                    .frame(width: 1.5, height: max(geo.size.height - 8, 1))
                    .offset(x: width * fraction - 0.75, y: 4)
                    .opacity(isCurrent || scrubFraction != nil ? 1 : 0)
                    .allowsHitTesting(false)
                if hovering || isCurrent {
                    Button(action: onPlayPause) {
                        Image(systemName: isPlaying ? "pause.circle.fill" : "play.circle.fill")
                            .font(.system(size: 26))
                            .foregroundStyle(isPlaying ? Color.accentColor : Color.secondary)
                            .shadow(color: .black.opacity(0.18), radius: 3, y: 1)
                    }
                    .buttonStyle(.plain)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .center)
                }
            }
            .contentShape(Rectangle())
            .gesture(scrubGesture(width: width))
        }
        .frame(height: 68)
    }

    private func scrubGesture(width: CGFloat) -> some Gesture {
        DragGesture(minimumDistance: 0)
            .onChanged { value in
                if abs(value.translation.width) > 3 { isScrubbing = true }
                guard isScrubbing else { return }
                let f = min(1, max(0, value.location.x / width))
                scrubFraction = f
                scrub(to: f)
            }
            .onEnded { value in
                if isScrubbing {
                    scrub(to: min(1, max(0, value.location.x / width)))
                } else {
                    onPlayPause()
                }
                scrubFraction = nil
                isScrubbing = false
            }
    }

    /// 拖动播放头：没在播就先起播，再定位到对应比例。
    private func scrub(to fraction: Double) {
        if player.currentURL != row.asset.fileURL {
            player.play(row.asset.fileURL, name: row.name, durationHint: row.asset.durationSeconds)
        }
        player.seek(progress: fraction)
    }
}

/// 秒数 → `m:ss`（卡片、分组摘要与底栏共用）。
private func soundTimeText(_ seconds: Double) -> String {
    guard seconds.isFinite, seconds > 0 else { return "0:00" }
    let total = Int(seconds.rounded())
    return String(format: "%d:%02d", total / 60, total % 60)
}
