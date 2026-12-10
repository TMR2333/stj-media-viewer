import AppKit
import STJCore
import SwiftUI
import UniformTypeIdentifiers

/// 以图搜图页面：系统 Vision 图像特征 + 余弦相似度，向量存本地工作区数据库。
struct VisualSearchView: View {
    @EnvironmentObject private var model: LibraryModel
    @ObservedObject var search: VisualSearchModel

    @State private var showsRebuildConfirmation = false
    @State private var showsModelInfo = false
    @State private var isDropTargeted = false

    private let columns = [GridItem(.adaptive(minimum: 176, maximum: 250), spacing: 12, alignment: .top)]

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            bodyContent
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .windowBackgroundColor))
        .onExitCommand { model.showsVisualSearch = false }
        .onDrop(of: [.fileURL], isTargeted: $isDropTargeted) { providers in
            handleDrop(providers)
        }
        .alert("重建画面索引？", isPresented: $showsRebuildConfirmation) {
            Button("重建", role: .destructive) { search.startIndexing(rebuild: true) }
            Button("取消", role: .cancel) {}
        } message: {
            Text("会清空当前素材库的本地特征向量并重新提取（\(search.status.total) 张图片/视频）。不会修改或移动任何素材文件。")
        }
    }

    // MARK: - 顶栏

    private var header: some View {
        VStack(spacing: 9) {
            HStack(spacing: 12) {
                Image(systemName: "sparkle.magnifyingglass")
                    .font(.system(size: 24, weight: .medium))
                    .foregroundStyle(Color.accentColor)
                VStack(alignment: .leading, spacing: 2) {
                    Text("以画面搜索")
                        .font(.title3.weight(.semibold))
                    Text("本地提取系统图像特征，按余弦相似度找相近画面；向量写入本地数据库，不上传任何图片。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(2)
                }
                .layoutPriority(1)
                Spacer(minLength: 12)
                statusView
                indexMenu
            }
            HStack(spacing: 8) {
                Button {
                    searchSelection()
                } label: {
                    Label("用所选图片搜索", systemImage: "viewfinder")
                }
                .buttonStyle(.borderedProminent)
                .disabled(model.primarySelection == nil || !search.isReady)
                .help("在网格里选中一张图片后点这里（⇧⌘F 打开本页面）")
                Button {
                    chooseExternalImage()
                } label: {
                    Label("从文件选择…", systemImage: "photo.badge.magnifyingglass")
                }
                .disabled(!search.isReady)
                .help("选择磁盘上的任意图片作为查询图")
                Spacer(minLength: 10)
                Image(systemName: "text.magnifyingglass")
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                Text("文字语义搜索需要 CLIP 模型，当前版本未内置")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                Button {
                    showsModelInfo.toggle()
                } label: {
                    Image(systemName: "info.circle")
                        .font(.system(size: 11))
                }
                .buttonStyle(.plain)
                .foregroundStyle(.secondary)
                .help("为什么没有文字搜索？")
                .popover(isPresented: $showsModelInfo, arrowEdge: .bottom) {
                    modelInfoPopover
                }
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(isDropTargeted ? Color.accentColor.opacity(0.08) : Color.clear)
    }

    private var statusView: some View {
        HStack(spacing: 8) {
            if search.isSynchronizing {
                ProgressView().controlSize(.small).scaleEffect(0.6)
                Text("正在检查索引…")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            } else if search.status.isIndexing {
                ProgressView(value: search.status.fraction)
                    .progressViewStyle(.linear)
                    .frame(width: 84)
                Text("索引中 \(search.status.done)/\(search.status.indexingTotal)")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                if search.status.failed > 0 {
                    Text("失败 \(search.status.failed)")
                        .font(.system(size: 10.5))
                        .foregroundStyle(.orange)
                        .monospacedDigit()
                }
                Button("取消") { search.cancelIndexing() }
                    .buttonStyle(.borderless)
                    .font(.system(size: 10.5))
            } else {
                Text("已索引 \(search.status.indexed)/\(search.status.total)")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 5)
        .fixedSize()
        .stjGlassCapsule(surface: .regular)
    }

    private var indexMenu: some View {
        Menu {
            Button("更新索引") { search.rescan() }
            Button("重建索引…") { showsRebuildConfirmation = true }
                .disabled(search.status.isIndexing)
            if search.status.isIndexing {
                Divider()
                Button("取消索引") { search.cancelIndexing() }
            }
        } label: {
            Image(systemName: "ellipsis.circle")
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .help("索引管理")
    }

    private var modelInfoPopover: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("关于画面搜索").font(.headline)
            Text(search.textSearchBlockedReason)
                .font(.callout)
                .foregroundStyle(.secondary)
                .frame(width: 330, alignment: .leading)
            Divider()
            Text("当前后端：\(VisionFeaturePrint.displayName)（\(VisionFeaturePrint.expectedDimension) 维，L2 归一化 + 余弦相似度）")
                .font(.caption)
                .foregroundStyle(.secondary)
            Text("中文查询词表已就绪（\(search.translatorWordCount) 个词条，如「红色天空」→ red sky），等 CLIP 模型可用时即可启用文字搜图。")
                .font(.caption)
                .foregroundStyle(.secondary)
            Text("索引只保存特征向量和素材 ID，不复制图片，也不会上传。")
                .font(.caption)
                .foregroundStyle(.secondary)
        }
        .padding(14)
        .frame(width: 360, alignment: .leading)
    }

    // MARK: - 内容

    @ViewBuilder
    private var bodyContent: some View {
        if model.dataDirectory == nil {
            placeholder(icon: "photo.on.rectangle.angled",
                        title: "先打开一个素材目录",
                        detail: "画面搜索针对已打开的素材库建立本地特征索引。")
        } else if search.status.total == 0 && !search.isSynchronizing && !search.status.isIndexing {
            placeholder(icon: "photo.stack",
                        title: "这个素材库没有可索引的图片",
                        detail: "只支持图片与视频；音频素材请使用音效库视图。")
        } else if search.needsFirstIndex {
            firstIndexGuide
        } else if search.status.isIndexing && search.hits.isEmpty && search.queriedAsset == nil {
            indexProgressCard
        } else if search.queryLabel == nil {
            selectionHint
        } else {
            resultsArea
        }
    }

    private var firstIndexGuide: some View {
        VStack(spacing: 16) {
            Image(systemName: "square.stack.3d.up")
                .font(.system(size: 44, weight: .light))
                .foregroundStyle(Color.accentColor)
            Text("为素材库建立画面索引")
                .font(.title3.weight(.semibold))
            Text("将提取 \(search.status.total) 张图片/视频的系统图像特征并保存到本地工作区数据库。\n无需下载模型，完全离线，耗时通常在几秒内。")
                .font(.callout)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 420)
            Button {
                search.startIndexing()
            } label: {
                Label("开始索引", systemImage: "bolt.fill")
            }
            .buttonStyle(.borderedProminent)
            .controlSize(.large)
            if let message = search.message {
                Text(message)
                    .font(.caption)
                    .foregroundStyle(.orange)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var indexProgressCard: some View {
        VStack(spacing: 14) {
            ProgressView(value: search.status.fraction)
                .progressViewStyle(.linear)
                .frame(width: 320)
            Text("正在提取画面特征 \(search.status.done)/\(search.status.indexingTotal)")
                .font(.callout)
                .monospacedDigit()
            Text("可以先去网格选中一张图片；索引完成后返回本页即可搜索。")
                .font(.caption)
                .foregroundStyle(.secondary)
            Button("取消索引") { search.cancelIndexing() }
                .buttonStyle(.bordered)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var selectionHint: some View {
        VStack(spacing: 14) {
            Image(systemName: "viewfinder")
                .font(.system(size: 44, weight: .light))
                .foregroundStyle(.secondary)
            Text(search.isReady ? "选一张图片开始找相似画面" : "正等待索引完成…")
                .font(.title3.weight(.semibold))
            Text("在主网格里选中一张图片后点「用所选图片搜索」，或把图片拖到这里 / 从文件选择。")
                .font(.callout)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 440)
            HStack(spacing: 10) {
                Button {
                    searchSelection()
                } label: {
                    Label("用所选图片搜索", systemImage: "viewfinder")
                }
                .buttonStyle(.borderedProminent)
                .disabled(model.primarySelection == nil || !search.isReady)
                Button {
                    chooseExternalImage()
                } label: {
                    Label("从文件选择…", systemImage: "photo")
                }
                .disabled(!search.isReady)
            }
            if let message = search.message {
                Text(message)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            if !search.isTextSearchAvailable {
                Text("文字描述搜索（CLIP）在本次交付环境不可用：没有模型文件，也无法联网下载。")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.tertiary)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var resultsArea: some View {
        VStack(spacing: 0) {
            queryBar
            Divider()
            if let warning = search.indexWarning, !search.hits.isEmpty {
                HStack(spacing: 6) {
                    Image(systemName: "exclamationmark.triangle")
                        .font(.system(size: 10.5))
                    Text(warning)
                        .font(.system(size: 10.5))
                }
                .foregroundStyle(.orange)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.horizontal, 16)
                .padding(.vertical, 6)
                Divider()
            }
            if search.isSearching && search.hits.isEmpty {
                VStack(spacing: 10) {
                    ProgressView()
                    Text("正在比对索引…").font(.caption).foregroundStyle(.secondary)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if search.hits.isEmpty {
                VStack(spacing: 12) {
                    Image(systemName: "magnifyingglass")
                        .font(.system(size: 38, weight: .light))
                        .foregroundStyle(.secondary)
                    Text("没有足够相似的素材")
                        .font(.title3.weight(.semibold))
                    Text(search.message ?? "试试把阈值调低，或先把索引补齐。")
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .frame(maxWidth: 440)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ScrollView {
                    LazyVGrid(columns: columns, alignment: .leading, spacing: 14) {
                        ForEach(search.hits) { hit in
                            if let asset = search.asset(for: hit.assetID) {
                                resultCard(asset: asset, hit: hit)
                            }
                        }
                    }
                    .padding(16)
                }
            }
        }
    }

    private var queryBar: some View {
        HStack(spacing: 12) {
            Group {
                if let preview = search.queryPreview {
                    Image(decorative: preview, scale: 1)
                        .resizable()
                        .aspectRatio(contentMode: .fill)
                } else {
                    Color(nsColor: .quaternarySystemFill)
                }
            }
            .frame(width: 46, height: 46)
            .clipShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 7).strokeBorder(Color.primary.opacity(0.1)))

            VStack(alignment: .leading, spacing: 3) {
                Text("查询：\(search.queryLabel ?? "—")")
                    .font(.system(size: 12, weight: .medium))
                    .lineLimit(1)
                    .truncationMode(.middle)
                Text("\(search.hits.count) 条结果 · 扫描 \(search.scannedCount) 条向量")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
            Spacer()
            HStack(spacing: 8) {
                Text("相似度 ≥")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                Slider(value: $search.minScore, in: 0.15...0.75, step: 0.05)
                    .frame(width: 130)
                    .controlSize(.mini)
                Text(search.scoreText(search.minScore))
                    .font(.system(size: 11, weight: .medium))
                    .monospacedDigit()
                    .frame(width: 30, alignment: .leading)
            }
            Button("清除") { search.clearResults() }
                .buttonStyle(.borderless)
                .font(.system(size: 11))
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
    }

    private func resultCard(asset: Asset, hit: VisualSearchHit) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            ThumbnailView(asset: asset, targetSize: 360)
                .frame(height: 132)
                .frame(maxWidth: .infinity)
                .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                .overlay(alignment: .topTrailing) {
                    Text(search.scoreText(hit.score))
                        .font(.system(size: 10, weight: .semibold))
                        .monospacedDigit()
                        .padding(.horizontal, 7)
                        .padding(.vertical, 3)
                        .background(.ultraThinMaterial, in: Capsule())
                        .foregroundStyle(Color.accentColor)
                        .overlay(Capsule().stroke(Color.accentColor.opacity(0.35), lineWidth: 0.5))
                        .padding(6)
                }
            Text(asset.fileName)
                .font(.system(size: 11, weight: .medium))
                .lineLimit(1)
                .truncationMode(.middle)
            HStack(spacing: 6) {
                Text(asset.dimensionText)
                    .font(.system(size: 9.5))
                    .foregroundStyle(.secondary)
                Spacer()
                if asset.isVideo {
                    Label("视频", systemImage: "film")
                        .font(.system(size: 9))
                        .foregroundStyle(.secondary)
                }
                Text("相似 \(Int((hit.score * 100).rounded()))%")
                    .font(.system(size: 9.5))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
        }
        .padding(7)
        .background(Color(nsColor: .controlBackgroundColor).opacity(0.55),
                    in: RoundedRectangle(cornerRadius: 10, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .strokeBorder(model.selection.contains(asset.id) ? Color.accentColor : Color.primary.opacity(0.09),
                              lineWidth: model.selection.contains(asset.id) ? 2 : 1)
        )
        .contentShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
        .onTapGesture(count: 2) {
            model.selection = [asset.id]
            model.showsVisualSearch = false
            openResult(asset)
        }
        .onTapGesture {
            model.selection = [asset.id]
        }
        .contextMenu {
            Button("在网格中显示") {
                model.selection = [asset.id]
                model.showsVisualSearch = false
            }
            Button("在画廊打开") { openResult(asset) }
            Button("用默认应用打开") {
                model.selection = [asset.id]
                model.openSelectionInDefaultApp()
            }
            Button("在 Finder 中显示") {
                model.selection = [asset.id]
                model.revealSelection()
            }
        }
        .help("\(asset.fileName) · 相似度 \(search.scoreText(hit.score))")
    }

    // MARK: - 交互

    private func searchSelection() {
        guard let asset = model.primarySelection else { return }
        search.search(asset: asset)
    }

    private func openResult(_ asset: Asset) {
        if model.assets.contains(where: { $0.id == asset.id }) {
            model.openGallery(asset)
        } else {
            model.openSelectionInDefaultApp()
        }
    }

    private func chooseExternalImage() {
        let panel = NSOpenPanel()
        panel.title = "选择一张查询图片"
        panel.message = "用这张图片在素材库里找相似画面"
        panel.allowedContentTypes = [.image]
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        search.search(imageURL: url)
    }

    private func handleDrop(_ providers: [NSItemProvider]) -> Bool {
        guard let provider = providers.first(where: { $0.hasItemConformingToTypeIdentifier(UTType.fileURL.identifier) }) else {
            return false
        }
        provider.loadItem(forTypeIdentifier: UTType.fileURL.identifier, options: nil) { item, _ in
            var url: URL?
            if let data = item as? Data {
                url = URL(dataRepresentation: data, relativeTo: nil)
            } else if let value = item as? URL {
                url = value
            } else if let string = item as? String {
                url = URL(string: string)
            }
            guard let url else { return }
            Task { @MainActor in
                search.search(imageURL: url)
            }
        }
        return true
    }

    private func placeholder(icon: String, title: String, detail: String) -> some View {
        VStack(spacing: 12) {
            Image(systemName: icon)
                .font(.system(size: 46, weight: .light))
                .foregroundStyle(.secondary)
            Text(title).font(.title3.weight(.semibold))
            Text(detail)
                .font(.callout)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 420)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}