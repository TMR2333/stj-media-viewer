import AppKit
import QuickLookThumbnailing
import STJCore
import SwiftUI

/// 可移动存储卡（插入时出现在 /Volumes 的除系统盘以外的卷）。
struct RemovableCard: Identifiable, Hashable {
    let url: URL
    var id: String { url.path }
    var path: String { url.path }
    var name: String { url.lastPathComponent }
}

/// 监听卷挂载/卸载，给侧栏和「导卡」面板提供卡片列表。
@MainActor
final class CardMonitor: ObservableObject {
    static let shared = CardMonitor()
    @Published private(set) var cards: [RemovableCard] = []

    private var observers: [NSObjectProtocol] = []

    private init() {
        refresh()
        let center = NSWorkspace.shared.notificationCenter
        observers.append(center.addObserver(forName: NSWorkspace.didMountNotification,
                                           object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in self?.refresh() }
        })
        observers.append(center.addObserver(forName: NSWorkspace.didUnmountNotification,
                                           object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in self?.refresh() }
        })
    }

    func refresh() {
        // 直接枚举 /Volumes：存储卡、移动硬盘和挂载的磁盘映像都在这里；
        // 部分读卡器不报 volumeIsRemovable，只按卷名判断更稳。
        let volumes = (try? FileManager.default.contentsOfDirectory(
            at: URL(fileURLWithPath: "/Volumes"),
            includingPropertiesForKeys: [.volumeIsBrowsableKey],
            options: [.skipsHiddenFiles])) ?? []
        cards = volumes.compactMap { url in
            let name = url.lastPathComponent
            guard name != "Macintosh HD", !name.hasPrefix(".") else { return nil }
            var isDirectory: ObjCBool = false
            guard FileManager.default.fileExists(atPath: url.path, isDirectory: &isDirectory),
                  isDirectory.boolValue else { return nil }
            // 排除符号链接（/ 的别名）。
            let values = try? url.resourceValues(forKeys: [.isSymbolicLinkKey])
            guard values?.isSymbolicLink != true else { return nil }
            return RemovableCard(url: url)
        }.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }
}

/// 导卡面板的导入去向。
enum CardImportDestination: String, CaseIterable, Identifiable {
    case library = "导入素材库"
    case folder = "指定文件夹"
    case temporary = "临时素材库"
    var id: String { rawValue }
    var symbol: String {
        switch self {
        case .library: return "tray.and.arrow.down"
        case .folder: return "folder"
        case .temporary: return "sdcard"
        }
    }
}

/// 卡内待导入素材（图片/视频/音频/RAW）。
struct CardMediaItem: Identifiable, Hashable {
    let url: URL
    var id: String { url.path }
    var name: String { url.lastPathComponent }
}

/// 「导卡」面板：插入存储卡后快速预览并选择要导入的素材。
struct CardImportSheet: View {
    @EnvironmentObject private var model: LibraryModel
    @EnvironmentObject private var localSend: LocalSendService
    @ObservedObject private var monitor = CardMonitor.shared
    @Environment(\.dismiss) private var dismiss

    @State private var selectedCardPath: String = ""
    @State private var items: [CardMediaItem] = []
    @State private var selected: Set<String> = []
    @State private var destination: CardImportDestination = .library
    @State private var isScanning = false
    @State private var isImporting = false
    @State private var thumbnails: [String: NSImage] = [:]
    @State private var counts: [String: Int] = [:]

    private var selectedCard: RemovableCard? {
        if !selectedCardPath.isEmpty,
           let card = monitor.cards.first(where: { $0.path == selectedCardPath }) {
            return card
        }
        return monitor.cards.first
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            header
            Divider()
            if monitor.cards.isEmpty {
                emptyCards
            } else {
                content
            }
            Divider()
            footer
        }
        .frame(width: 860, height: 620)
        .onAppear {
            monitor.refresh()
            if selectedCardPath.isEmpty { selectedCardPath = monitor.cards.first?.path ?? "" }
            startScan()
        }
        .onChange(of: selectedCardPath) { _, _ in startScan() }
    }

    private var header: some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: "sdcard")
                .font(.title2)
                .foregroundStyle(.orange)
            VStack(alignment: .leading, spacing: 4) {
                Text("导卡")
                    .font(.headline)
                Text("插入存储卡后可预览卡内素材；勾选后导入素材库、指定文件夹或临时素材库。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            if monitor.cards.count > 1 {
                Picker("存储卡", selection: $selectedCardPath) {
                    ForEach(monitor.cards) { card in
                        Text(card.name).tag(card.path)
                    }
                }
                .pickerStyle(.menu)
                .frame(width: 190)
            }
            Button {
                monitor.refresh()
                startScan()
            } label: {
                Image(systemName: "arrow.clockwise")
            }
            .buttonStyle(.plain)
            .help("重新扫描存储卡")
            Button {
                dismiss()
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.35) {
                    model.presentLocalSend()
                }
            } label: {
                Label("局域网导入…", systemImage: "antenna.radiowaves.left.and.right")
            }
            .controlSize(.small)
            .help("通过局域网从 LocalSend 或另一台 Mac/手机接收素材")
        }
        .padding(16)
    }

    private var emptyCards: some View {
        VStack(spacing: 10) {
            Image(systemName: "sdcard")
                .font(.system(size: 40))
                .foregroundStyle(.secondary)
            Text("没有检测到存储卡")
                .font(.headline)
            Text("插入相机卡或移动硬盘后，这里会自动列出可导入的素材。")
                .font(.caption)
                .foregroundStyle(.secondary)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var content: some View {
        VStack(spacing: 0) {
            HStack(spacing: 12) {
                if let card = selectedCard {
                    Label(card.name, systemImage: "externaldrive")
                        .font(.callout)
                    Text("\(items.count) 个素材")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Button(selected.count == items.count ? "取消全选" : "全选") {
                    if selected.count == items.count {
                        selected = []
                    } else {
                        selected = Set(items.map(\.id))
                    }
                }
                .buttonStyle(.link)
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 8)

            if isScanning {
                ProgressView("正在读取存储卡…")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if items.isEmpty {
                ContentUnavailableView("卡里没有可导入的素材", systemImage: "tray",
                                       description: Text("支持的格式：JPEG/PNG/HEIC/TIFF/RAW/视频/音频。"))
            } else {
                ScrollView {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 116), spacing: 10)], spacing: 10) {
                        ForEach(items) { item in
                            cardItem(item)
                        }
                    }
                    .padding(12)
                }
            }
        }
    }

    private func cardItem(_ item: CardMediaItem) -> some View {
        let isSelected = selected.contains(item.id)
        return VStack(alignment: .leading, spacing: 4) {
            ZStack(alignment: .topTrailing) {
                Group {
                    if let image = thumbnails[item.id] {
                        Image(nsImage: image)
                            .resizable()
                            .aspectRatio(contentMode: .fill)
                    } else {
                        Rectangle()
                            .fill(Color.secondary.opacity(0.12))
                            .overlay(ProgressView().controlSize(.small))
                    }
                }
                .frame(width: 112, height: 84)
                .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                if isSelected {
                    Image(systemName: "checkmark.circle.fill")
                        .font(.system(size: 15))
                        .foregroundStyle(Color.accentColor, .white)
                        .padding(4)
                }
            }
            Text(item.name)
                .font(.system(size: 10))
                .lineLimit(1)
                .truncationMode(.middle)
        }
        .padding(4)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(isSelected ? Color.accentColor.opacity(0.14) : Color.clear)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .strokeBorder(isSelected ? Color.accentColor.opacity(0.6) : Color.clear, lineWidth: 1)
        )
        .contentShape(Rectangle())
        .onTapGesture {
            if isSelected { selected.remove(item.id) } else { selected.insert(item.id) }
        }
        .task {
            guard thumbnails[item.id] == nil else { return }
            let image = await Self.thumbnail(for: item.url)
            if let image { thumbnails[item.id] = image }
        }
        .help(item.url.path)
    }

    private var footer: some View {
        HStack(spacing: 12) {
            Picker("导入到", selection: $destination) {
                ForEach(CardImportDestination.allCases) { destination in
                    Label(destination.rawValue, systemImage: destination.symbol).tag(destination)
                }
            }
            .pickerStyle(.segmented)
            .frame(width: 360)

            if destination == .temporary {
                Text("临时素材库显示在侧栏，可一键导入当前素材库或删除。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Button("取消") { dismiss() }
                .keyboardShortcut(.cancelAction)
            Button {
                performImport()
            } label: {
                Text(isImporting ? "正在导入…" : "导入 \(selected.count) 个素材")
            }
            .keyboardShortcut(.defaultAction)
            .disabled(selected.isEmpty || isImporting)
        }
        .padding(14)
    }

    // MARK: 扫描

    private func startScan() {
        guard let card = selectedCard else {
            items = []
            return
        }
        isScanning = true
        items = []
        selected = []
        thumbnails = [:]
        let root = card.url
        let counter = counts
        _ = counter
        Task {
            let scanned = await Task.detached(priority: .userInitiated) {
                Self.scanMedia(in: root, limit: 600)
            }.value
            guard selectedCard?.url == root else { return }
            items = scanned
            selected = Set(scanned.map(\.id))
            isScanning = false
            AppLog.breadcrumb("导卡扫描：\(root.lastPathComponent) \(scanned.count) 个素材")
        }
    }

    private static let mediaExtensions: Set<String> =
        MediaScanner.imageExtensions
            .union(MediaScanner.rawExtensions)
            .union(MediaScanner.videoExtensions)
            .union(MediaScanner.audioExtensions)

    nonisolated private static func scanMedia(in root: URL, limit: Int) -> [CardMediaItem] {
        let fm = FileManager.default
        // 优先只扫 DCIM，找不到再退化为整个卷。
        let candidates = ["DCIM", ""]
        var found: [CardMediaItem] = []
        for subfolder in candidates {
            let base = subfolder.isEmpty ? root : root.appendingPathComponent(subfolder, isDirectory: true)
            guard fm.fileExists(atPath: base.path) else { continue }
            if let enumerator = fm.enumerator(at: base, includingPropertiesForKeys: [.isRegularFileKey],
                                              options: [.skipsHiddenFiles, .skipsPackageDescendants]) {
                for case let url as URL in enumerator {
                    let ext = url.pathExtension.lowercased()
                    guard mediaExtensions.contains(ext) else { continue }
                    found.append(CardMediaItem(url: url))
                    if found.count >= limit { break }
                }
            }
            if !found.isEmpty { break }
        }
        return found.sorted { $0.url.path < $1.url.path }
    }

    nonisolated private static func thumbnail(for url: URL) async -> NSImage? {
        let request = QLThumbnailGenerator.Request(fileAt: url,
                                                   size: CGSize(width: 224, height: 168),
                                                   scale: 2,
                                                   representationTypes: .thumbnail)
        return await withCheckedContinuation { continuation in
            QLThumbnailGenerator.shared.generateBestRepresentation(for: request) { representation, _ in
                if let representation {
                    continuation.resume(returning: NSImage(cgImage: representation.cgImage,
                                                           size: representation.contentRect.size))
                } else {
                    continuation.resume(returning: nil)
                }
            }
        }
    }

    // MARK: 导入

    private func performImport() {
        let urls = items.filter { selected.contains($0.id) }.map(\.url)
        guard !urls.isEmpty else { return }
        isImporting = true
        let cardName = selectedCard?.name ?? "存储卡"
        Task {
            defer { isImporting = false }
            switch destination {
            case .library:
                guard let directory = model.openedDirectory else {
                    model.showStatus("请先打开一个素材库，再导入")
                    return
                }
                let copied = model.copyCardFiles(urls, to: directory, subfolder: "导入/\(cardName)")
                model.rescanCurrentDirectory()
                model.showStatus("已从「\(cardName)」导入 \(copied) 个素材到当前素材库")
            case .folder:
                let panel = NSOpenPanel()
                panel.title = "选择导入到的文件夹"
                panel.canChooseDirectories = true
                panel.canChooseFiles = false
                panel.canCreateDirectories = true
                guard panel.runModal() == .OK, let folder = panel.url else { return }
                let copied = model.copyCardFiles(urls, to: folder, subfolder: cardName)
                model.showStatus("已把 \(copied) 个素材复制到 \(folder.path)")
            case .temporary:
                let directory = WorkspacePaths.temporaryLibrariesRoot
                    .appendingPathComponent(UUID().uuidString, isDirectory: true)
                    .appendingPathComponent(cardName, isDirectory: true)
                let copied = model.copyCardFiles(urls, to: directory)
                await model.openFolder(directory)
                model.markActiveTabTemporary(title: cardName)
                model.showStatus("已建立临时素材库「\(cardName)」，共 \(copied) 个素材")
            }
            dismiss()
        }
    }
}