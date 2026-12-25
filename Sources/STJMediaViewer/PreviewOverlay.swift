import AppKit
import STJCore
import SwiftUI

/// 空格预览浮层：从素材缩略图位置「长出来」，关闭时缩回缩略图。
///
/// 交互：
/// - 打开/关闭：从缩略图位置开始，非线性减速（easeOutQuint）放大/收回；
/// - 图片：触控板双指捏合 1–6×、放大后拖动平移、双击 1×/2.2× 切换；
/// - 视频：浮层内读取封面帧，播放交给系统播放器；
/// - ←/→ 切换、空格/Esc 关闭（快捷键由 `KeyMonitor` 转发到 `LibraryModel`）。
///
/// 状态机（`Phase`）是显式的，快速连按空格、关闭中途翻页、关闭中途再按空格都按「取消关闭 / 恢复预览」
/// 处理，不会再出现 `closing` 卡死或残影。
struct PreviewOverlay: View {
    @EnvironmentObject private var model: LibraryModel

    private enum Phase { case closed, opening, open, closing }

    @State private var displayed: Asset?
    @State private var phase: Phase = .closed
    @State private var expanded = false
    @State private var image: CGImage?
    @State private var placeholder: CGImage?
    @State private var loadFailed = false
    @State private var zoom: CGFloat = 1
    @State private var zoomBase: CGFloat = 1
    @State private var offset: CGSize = .zero
    @State private var offsetBase: CGSize = .zero
    @State private var magnifyMonitor: Any?
    @State private var closeToken = UUID()
    @State private var loadToken = UUID()

    var body: some View {
        GeometryReader { geo in
            let overlayFrame = geo.frame(in: .global)
            let start = startTransform(container: geo.size, overlayFrame: overlayFrame)
            ZStack {
                Color.black
                    .opacity(expanded ? 1 : 0)
                    .ignoresSafeArea()
                    .contentShape(Rectangle())
                    .onTapGesture { requestClose() }
                    // 关闭动画途中（expanded 立即变 false）不再吞点击：下层控件可以马上响应。
                    .allowsHitTesting(expanded)

                if let displayed {
                    VStack(spacing: 0) {
                        header(for: displayed)
                        imageArea(for: displayed)
                        footer(for: displayed)
                    }
                    .scaleEffect(expanded ? 1 : start.scale, anchor: .center)
                    .offset(expanded ? .zero : start.offset)
                    .opacity(expanded ? 1 : 0)
                    .allowsHitTesting(expanded)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .background(Color.clear)
        .onAppear {
            installMagnifyMonitor()
            presentInitial()
        }
        .onDisappear { removeMagnifyMonitor() }
        .onChange(of: image != nil) { _, loaded in
            #if DEBUG
            let rawZoom = UserDefaults.standard.object(forKey: "previewZoomOnLaunch")
            let preset = (rawZoom as? NSNumber)?.doubleValue ?? (rawZoom as? String).flatMap(Double.init) ?? 0
            if loaded, zoom <= 1.001, preset > 1.01 {
                zoom = CGFloat(preset)
                zoomBase = zoom
            }
            #endif
        }
        .onChange(of: model.previewAssetID) { _, newValue in
            handleAssetChange(newValue)
        }
        .onChange(of: model.previewCloseRequested) { _, requested in
            handleCloseToggle(requested)
        }
    }

    // MARK: 状态机

    /// 首次出现（启动参数 `-previewOnLaunch` 或第一次打开预览）。
    private func presentInitial() {
        guard phase == .closed else { return }
        guard let asset = model.previewAsset else {
            // 预览 id 存在但当前素材列表里找不到：直接收尾，避免留下透明的全窗遮挡层。
            if model.previewAssetID != nil { snapClosed() }
            return
        }
        displayed = asset
        phase = .opening
        expanded = false
        load(asset)
        DispatchQueue.main.async {
            guard phase == .opening || phase == .open else { return }
            withAnimation(.timingCurve(0.16, 1, 0.3, 1, duration: 0.34)) {
                expanded = true
            }
            phase = .open
        }
    }

    private func handleAssetChange(_ newValue: String?) {
        if let newValue, let asset = model.previewAsset, asset.id == newValue {
            switch phase {
            case .closed:
                presentInitial()
            case .opening:
                displayed = asset
                load(asset)
            case .open:
                displayed = asset
                load(asset)
            case .closing:
                // 关闭动画途中翻页：取消关闭，直接显示新素材。
                closeToken = UUID()
                displayed = asset
                load(asset)
                phase = .open
                withAnimation(.timingCurve(0.16, 1, 0.3, 1, duration: 0.24)) {
                    expanded = true
                }
            }
        } else if let newValue {
            // 预览 id 指向的素材已不在当前结果里（被筛选掉/被删除）：收尾关闭。
            _ = newValue
            snapClosed()
        } else {
            // 外部直接把预览清掉（目前只有 closePreview 在关闭动画结束后调）。
            if displayed != nil, phase == .open || phase == .opening {
                beginClose()
            }
        }
    }

    private func handleCloseToggle(_ requested: Bool) {
        if requested {
            beginClose()
        } else if phase == .closing {
            // 关闭动画途中再按空格：取消关闭，恢复预览。
            closeToken = UUID()
            phase = .open
            withAnimation(.timingCurve(0.16, 1, 0.3, 1, duration: 0.2)) {
                expanded = true
            }
        }
    }

    private func requestClose() {
        model.forcePreviewClose()
    }

    private func beginClose() {
        guard displayed != nil, phase == .open || phase == .opening else {
            // 没有可播放关闭动画的内容：直接收尾，避免「点不动/关不掉」状态残留。
            if model.previewAssetID != nil || model.previewCloseRequested || displayed != nil {
                snapClosed()
            }
            return
        }
        let token = UUID()
        closeToken = token
        phase = .closing
        withAnimation(.timingCurve(0.5, 0, 0.9, 0.3, duration: 0.15)) {
            expanded = false
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.16) {
            guard token == closeToken else { return }
            let closingID = displayed?.id
            displayed = nil
            phase = .closed
            image = nil
            placeholder = nil
            if let closingID, model.previewAssetID == closingID {
                model.closePreview()
            } else if model.previewAssetID == nil {
                model.previewCloseRequested = false
            }
        }
    }

    /// 立即把浮层恢复为关闭态（不走动画），并同步 LibraryModel 的预览状态。
    private func snapClosed() {
        closeToken = UUID()
        displayed = nil
        phase = .closed
        image = nil
        placeholder = nil
        loadFailed = false
        expanded = false
        if model.previewAssetID != nil {
            model.closePreview()
        } else {
            model.previewCloseRequested = false
        }
    }

    /// 起始缩放/位移：把整个浮层对齐到来源缩略图的矩形上。
    private func startTransform(container: CGSize, overlayFrame: CGRect) -> (scale: CGFloat, offset: CGSize) {
        guard container.width > 1, container.height > 1 else { return (0.9, .zero) }
        let source = model.previewSourceRect
        guard let source, source.width > 8, source.height > 8 else {
            return (0.9, .zero)
        }
        // 浮层与窗口同坐标（都相对窗口左上角）；缩略图矩形与浮层中心直接换算偏移。
        let overlayCenter = CGPoint(x: overlayFrame.midX, y: overlayFrame.midY)
        let scale = min(max(source.width / container.width, 0.06), 0.7)
        let offset = CGSize(width: source.midX - overlayCenter.x,
                            height: source.midY - overlayCenter.y)
        return (scale, offset)
    }

    // MARK: 触控板捏合

    private func installMagnifyMonitor() {
        guard magnifyMonitor == nil else { return }
        magnifyMonitor = NSEvent.addLocalMonitorForEvents(matching: [.magnify]) { event in
            guard model.previewAssetID != nil, phase == .open || phase == .opening else { return event }
            // 只处理本窗口的事件；事件相位为 beging/changed 时才有真实手势。
            guard event.window === NSApp.keyWindow else { return event }
            let delta = event.magnification
            guard abs(delta) < 0.6 else { return nil }
            guard abs(delta) > 0.0001 else { return nil }
            let next = min(max(zoom * (1 + delta * 2.2), 1), 6)
            zoom = next
            zoomBase = next
            if next <= 1.001 {
                withAnimation(.snappy) { offset = .zero }
                offsetBase = .zero
            }
            return nil
        }
    }

    private func removeMagnifyMonitor() {
        if let magnifyMonitor {
            NSEvent.removeMonitor(magnifyMonitor)
            self.magnifyMonitor = nil
        }
    }

    // MARK: 顶栏

    private func header(for asset: Asset) -> some View {
        HStack(spacing: 12) {
            Image(systemName: asset.isVideo ? "film" : "photo")
                .font(.title3)
                .foregroundStyle(.white.opacity(0.8))
            VStack(alignment: .leading, spacing: 2) {
                Text(asset.fileName)
                    .font(.headline)
                    .foregroundStyle(.white)
                    .lineLimit(1)
                    .truncationMode(.middle)
                Text("\(asset.kindText) · \(asset.dimensionText) · \(asset.sizeText)")
                    .font(.caption)
                    .foregroundStyle(.white.opacity(0.6))
            }
            Spacer()
            if let position = model.previewPosition {
                Text("\(position.index) / \(position.total)")
                    .font(.callout.monospacedDigit())
                    .foregroundStyle(.white.opacity(0.75))
            }
            if zoom > 1.01 {
                Text("\(Int(zoom * 100))%")
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.white.opacity(0.6))
            }
            Button {
                requestClose()
            } label: {
                Image(systemName: "xmark.circle.fill")
                    .font(.title2)
                    .foregroundStyle(.white.opacity(0.75))
            }
            .buttonStyle(.plain)
            .help("关闭预览（空格 / Esc）")
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 12)
        .background(.black.opacity(0.36), in: RoundedRectangle(cornerRadius: 16, style: .continuous))
        .padding(.horizontal, 16)
        .padding(.top, 16)
    }

    // MARK: 图片 / 视频封面

    private func imageArea(for asset: Asset) -> some View {
        ZStack {
            if let image {
                Image(decorative: image, scale: 1)
                    .resizable()
                    .interpolation(.high)
                    .aspectRatio(contentMode: .fit)
                    .scaleEffect(zoom)
                    .offset(offset)
                    .gesture(
                        DragGesture()
                            .onChanged { value in
                                guard zoom > 1.01 else { return }
                                offset = CGSize(width: offsetBase.width + value.translation.width,
                                                height: offsetBase.height + value.translation.height)
                            }
                            .onEnded { _ in offsetBase = offset }
                    )
                    .onTapGesture(count: 2) {
                        withAnimation(.spring(response: 0.28, dampingFraction: 0.86)) {
                            zoom = zoom > 1.01 ? 1 : 2.2
                            zoomBase = zoom
                            if zoom <= 1.01 { offset = .zero; offsetBase = .zero }
                        }
                    }
                    .padding(.horizontal, 40)
                    .padding(.vertical, 12)
            } else if let placeholder {
                // 全尺寸图还在解码：先用网格里已经存在的缩略图垫底，避免中间大片空白转圈。
                Image(decorative: placeholder, scale: 1)
                    .resizable()
                    .interpolation(.medium)
                    .aspectRatio(contentMode: .fit)
                    .padding(.horizontal, 40)
                    .padding(.vertical, 12)
                    .blur(radius: 1.2)
                    .overlay(ProgressView().controlSize(.small).tint(.white.opacity(0.85)))
            } else if loadFailed {
                VStack(spacing: 10) {
                    Image(systemName: asset.isVideo ? "film" : "exclamationmark.triangle")
                        .font(.largeTitle)
                    Text(asset.isVideo ? "无法读取视频封面" : "无法加载这个素材")
                        .font(.headline)
                    Text(asset.path)
                        .font(.caption)
                        .foregroundStyle(.white.opacity(0.5))
                        .lineLimit(2)
                        .truncationMode(.middle)
                }
                .foregroundStyle(.white.opacity(0.85))
            } else {
                ProgressView().controlSize(.large).tint(.white)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .contentShape(Rectangle())
        .clipped()
    }

    private func footer(for asset: Asset) -> some View {
        HStack(spacing: 14) {
            if asset.isVideo {
                Button {
                    NSWorkspace.shared.open(asset.fileURL)
                } label: {
                    Label("用默认应用播放", systemImage: "play.rectangle")
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
            } else {
                Label("捏合或双击缩放", systemImage: "arrow.up.left.and.arrow.down.right")
                    .font(.system(size: 10.5))
                    .foregroundStyle(.white.opacity(0.55))
            }
            Spacer()
            Label("← → 切换 · 空格 / Esc 关闭", systemImage: "keyboard")
                .font(.system(size: 10.5))
                .foregroundStyle(.white.opacity(0.55))
        }
        .padding(.horizontal, 22)
        .padding(.vertical, 10)
        .background(.black.opacity(0.36), in: Capsule(style: .continuous))
        .padding(.bottom, 16)
    }

    // MARK: 加载

    /// 预览解码尺寸：比全屏 retina 所需略留余量，兼顾清晰度与解码耗时。
    private static let previewMaxPixel = 2600

    private func load(_ asset: Asset) {
        let token = UUID()
        loadToken = token
        image = nil
        placeholder = nil
        loadFailed = false
        zoom = 1
        zoomBase = 1
        offset = .zero
        offsetBase = .zero
        // 内存缓存命中（刚看过 / 相邻素材已预取）：立即显示，不再解码。
        if !asset.isVideo, let cached = PreviewImageCache.shared.image(forPath: asset.path) {
            image = cached
            prefetchNeighbors(of: asset)
            return
        }
        Task { @MainActor in
            // 并发：一边取网格里的小缩略图占位，一边解码全尺寸。
            let quickTask = Task { await ThumbnailStore.shared.image(for: asset, targetSize: 360)?.image }
            var loaded: CGImage?
            if asset.isVideo {
                // 视频预览显示封面帧；播放交给系统播放器，不再无限转圈。
                loaded = (await ThumbnailStore.shared.image(for: asset, targetSize: 2_400))?.image
            } else {
                let url = asset.fileURL
                loaded = await Task.detached(priority: .userInitiated) {
                    ImageLoader.previewImage(at: url, maxPixelSize: 2600)
                }.value
                if loaded == nil {
                    loaded = (await ThumbnailStore.shared.image(for: asset, targetSize: 2_000))?.image
                }
            }
            guard loadToken == token else { return }
            if let quick = await quickTask.value, image == nil, loadToken == token {
                placeholder = quick
            }
            if let loaded {
                image = loaded
                placeholder = nil
                if !asset.isVideo {
                    PreviewImageCache.shared.store(loaded, forPath: asset.path)
                }
            } else if loadToken == token {
                placeholder = nil
                loadFailed = true
                AppLog.error("预览加载失败：\(asset.fileName)（\(asset.path)）")
            }
            if loadToken == token { prefetchNeighbors(of: asset) }
        }
    }

    /// 后台预取前后相邻素材的全尺寸预览（只预取图片），切图/重开时直接命中内存缓存。
    private func prefetchNeighbors(of asset: Asset) {
        guard let index = model.assets.firstIndex(where: { $0.id == asset.id }) else { return }
        for offset in [-1, 1] {
            let i = index + offset
            guard model.assets.indices.contains(i) else { continue }
            let neighbor = model.assets[i]
            guard !neighbor.isVideo else { continue }
            let path = neighbor.path
            guard PreviewImageCache.shared.beginPrefetch(path) else { continue }
            let url = neighbor.fileURL
            Task.detached(priority: .utility) {
                let decoded = ImageLoader.previewImage(at: url, maxPixelSize: 2600)
                if let decoded { PreviewImageCache.shared.store(decoded, forPath: path) }
                PreviewImageCache.shared.endPrefetch(path)
            }
        }
    }
}
