import AppKit
import STJCore
import SwiftUI

/// 空格预览浮层：从素材缩略图位置「长出来」，关闭时缩回缩略图。
///
/// 交互：
/// - 打开/关闭：从图标位置开始，非线性减速（easeOutQuint）放大/收回；
/// - 图片：触控板双指捏合 1–6×、放大后拖动平移、双击 1×/2.2× 切换；
/// - 视频：交给系统播放器打开，浮层内显示封面；
/// - ←/→ 切换、空格/Esc 关闭（快捷键由 `KeyMonitor` 转发到 `LibraryModel`）。
struct PreviewOverlay: View {
    @EnvironmentObject private var model: LibraryModel
    let asset: Asset

    @State private var image: CGImage?
    @State private var loadFailed = false
    @State private var expanded = false
    @State private var zoom: CGFloat = 1
    @State private var zoomBase: CGFloat = 1
    @State private var offset: CGSize = .zero
    @State private var offsetBase: CGSize = .zero
    @State private var magnifyMonitor: Any?
    @State private var closing = false

    var body: some View {
        GeometryReader { geo in
            let overlayFrame = geo.frame(in: .global)
            let start = startTransform(container: geo.size, overlayFrame: overlayFrame)
            ZStack {
                Color.black.opacity(expanded ? 0.94 : 0)
                    .ignoresSafeArea()
                    .onTapGesture { dismiss() }

                VStack(spacing: 0) {
                    header
                    imageArea
                    footer
                }
                .scaleEffect(expanded ? 1 : start.scale, anchor: .center)
                .offset(expanded ? .zero : start.offset)
                .opacity(expanded ? 1 : 0.15)
            }
        }
        .task(id: asset.id) { await load() }
        .onAppear {
            closing = false
            installMagnifyMonitor()
            // 下一帧再展开：首帧先落在缩略图位置上，避免闪一下全屏。
            DispatchQueue.main.async {
                withAnimation(.timingCurve(0.16, 1, 0.3, 1, duration: 0.42)) {
                    expanded = true
                }
            }
        }
        .onDisappear { removeMagnifyMonitor() }
        .onChange(of: model.previewCloseRequested) { _, requested in
            if requested, !closing { dismiss() }
        }
    }

    /// 起始缩放/位移：把整个浮层对齐到来源缩略图的矩形上。
    private func startTransform(container: CGSize, overlayFrame: CGRect) -> (scale: CGFloat, offset: CGSize) {
        guard container.width > 1, container.height > 1 else { return (0.9, .zero) }
        let source = model.previewSourceRect
        guard let source, source.width > 8, source.height > 8 else {
            return (0.9, .zero)
        }
        // 浮层覆盖整个窗口；缩略图矩形也是窗口坐标，直接换算成相对中心的偏移。
        let overlayCenter = CGPoint(x: overlayFrame.midX, y: overlayFrame.midY)
        let scale = min(max(source.width / container.width, 0.06), 0.7)
        let offset = CGSize(width: source.midX - overlayCenter.x,
                            height: source.midY - overlayCenter.y)
        return (scale, offset)
    }

    /// 关闭：先缩回缩略图（非线性），动画结束再真正移除浮层。
    private func dismiss() {
        guard !closing else { return }
        // 记下这次要关闭的素材：动画结束前用户如果又打开了别的（或同一张），
        // 不能把新打开的预览一起关掉，否则快速开关会出现残影 / 预览失效。
        let closingAssetID = model.previewAssetID
        closing = true
        model.previewCloseRequested = false
        withAnimation(.timingCurve(0.55, 0, 0.85, 0.22, duration: 0.3)) {
            expanded = false
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) {
            guard model.previewAssetID == closingAssetID else { return }
            model.closePreview()
        }
    }

    // MARK: 触控板捏合

    private func installMagnifyMonitor() {
        guard magnifyMonitor == nil else { return }
        magnifyMonitor = NSEvent.addLocalMonitorForEvents(matching: [.magnify]) { event in
            guard model.previewAssetID != nil, !closing else { return event }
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

    private var header: some View {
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
                dismiss()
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
        .padding(.top, 14)
    }

    // MARK: 图片

    private var imageArea: some View {
        ZStack {
            if let image {
                Image(decorative: image, scale: 1)
                    .resizable()
                    .aspectRatio(contentMode: .fit)
                    .scaleEffect(zoom)
                    .offset(offset)
                    .shadow(color: .black.opacity(0.6), radius: 22, y: 8)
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
                    .padding(.vertical, 16)
            } else if loadFailed {
                VStack(spacing: 10) {
                    Image(systemName: "exclamationmark.triangle")
                        .font(.largeTitle)
                    Text("无法加载这个素材")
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

    private var footer: some View {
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

    private func load() async {
        image = nil
        loadFailed = false
        zoom = 1
        zoomBase = 1
        offset = .zero
        offsetBase = .zero
        guard !asset.isVideo else { return }
        let url = asset.fileURL
        let loaded = await Task.detached(priority: .userInitiated) {
            ImageLoader.previewImage(at: url)
        }.value
        guard !Task.isCancelled else { return }
        if let loaded {
            image = loaded
            return
        }
        let fallback = await ThumbnailStore.shared.image(for: asset, targetSize: 2_000)
        guard !Task.isCancelled else { return }
        if let fallback {
            image = fallback.image
        } else {
            loadFailed = true
            AppLog.error("预览加载失败：\(asset.fileName)（\(asset.path)）")
        }
    }
}