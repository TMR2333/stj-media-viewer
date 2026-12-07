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

    func row(for id: String) -> SoundRow? {
        allRows.first { $0.id == id }
    }

    func toggle(_ row: SoundRow) {
        selectedID = row.id
        AudioPreviewPlayer.shared.toggle(row.asset.fileURL,
                                         name: row.name,
                                         durationHint: row.asset.durationSeconds)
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
        .onAppear { sound.load(from: model) }
        .onChange(of: model.assets.count) { _, _ in sound.load(from: model) }
    }

    private var header: some View {
        HStack(spacing: 10) {
            Image(systemName: "waveform.circle.fill")
                .font(.system(size: 18))
                .foregroundStyle(.tint)
            VStack(alignment: .leading, spacing: 2) {
                Text("音效库").font(.system(size: 15, weight: .semibold))
                Text("\(sound.totalCount) 个音频素材" + (sound.searchText.isEmpty ? "" : " · 筛选出 \(sound.sections.reduce(0) { $0 + $1.rows.count }) 个"))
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
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 14, pinnedViews: [.sectionHeaders]) {
                    ForEach(sound.sections) { section in
                        Section {
                            ForEach(Array(section.rows.enumerated()), id: \.element.id) { index, row in
                                SoundRowView(row: row,
                                             index: index + 1,
                                             isSelected: sound.selectedID == row.id,
                                             isPlaying: player.isPlaying(row.asset.fileURL))
                                    .onTapGesture { sound.toggle(row) }
                                    .onTapGesture(count: 2) { sound.revealInLibrary(row) }
                                    .contextMenu {
                                        Button("试听 / 暂停") { sound.toggle(row) }
                                        Button("在素材库中显示") { sound.revealInLibrary(row) }
                                        Divider()
                                        Button("在 Finder 中显示") {
                                            NSWorkspace.shared.activateFileViewerSelecting([row.asset.fileURL])
                                        }
                                    }
                            }
                        } header: {
                            HStack(spacing: 6) {
                                Image(systemName: "folder")
                                    .font(.system(size: 10))
                                    .foregroundStyle(.secondary)
                                Text(section.title)
                                    .font(.system(size: 11, weight: .semibold))
                                Text("\(section.rows.count)")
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
                .padding(.vertical, 4)
            }
        }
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
                    Image(systemName: "stop.fill")
                }
                .buttonStyle(.plain)
                .help("停止试听")
            } else {
                Text("单击试听 / 暂停，双击在素材库中显示")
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

    private func timeText(_ seconds: Double) -> String {
        guard seconds.isFinite, seconds > 0 else { return "0:00" }
        let total = Int(seconds.rounded())
        return String(format: "%d:%02d", total / 60, total % 60)
    }
}

private struct SoundRowView: View {
    let row: SoundLibraryModel.SoundRow
    let index: Int
    let isSelected: Bool
    let isPlaying: Bool

    @State private var hovering = false

    var body: some View {
        HStack(spacing: 10) {
            Text(String(format: "%03d", index))
                .font(.system(size: 10, design: .monospaced))
                .foregroundStyle(.tertiary)
                .frame(width: 26, alignment: .trailing)
            ZStack {
                RoundedRectangle(cornerRadius: 6, style: .continuous)
                    .fill(Color(nsColor: .quaternarySystemFill))
                AudioWaveformView(url: row.asset.fileURL, tint: isPlaying ? .accentColor : .secondary)
                    .padding(.horizontal, 6)
                    .padding(.vertical, 5)
            }
            .frame(width: 108, height: 34)
            VStack(alignment: .leading, spacing: 2) {
                Text(row.name)
                    .font(.system(size: 12, weight: isPlaying ? .semibold : .regular))
                    .lineLimit(1)
                    .truncationMode(.middle)
                HStack(spacing: 6) {
                    Text(row.durationText)
                    Text(row.asset.formatCode.uppercased())
                    if let size = row.asset.sizeBytes as Int64?, size > 0 {
                        Text(ByteCountFormatter.string(fromByteCount: size, countStyle: .file))
                    }
                }
                .font(.system(size: 9.5))
                .foregroundStyle(.secondary)
            }
            Spacer(minLength: 12)
            if hovering || isPlaying {
                Button {
                    AudioPreviewPlayer.shared.toggle(row.asset.fileURL,
                                                     name: row.name,
                                                     durationHint: row.asset.durationSeconds)
                } label: {
                    Image(systemName: isPlaying ? "pause.circle.fill" : "play.circle.fill")
                        .font(.system(size: 20))
                        .foregroundStyle(isPlaying ? Color.accentColor : Color.secondary)
                }
                .buttonStyle(.plain)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 5)
        .contentShape(Rectangle())
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(isSelected ? Color.accentColor.opacity(0.09) : (hovering ? Color.primary.opacity(0.04) : Color.clear))
                .padding(.horizontal, 8)
        )
        .onHover { hovering = $0 }
    }
}