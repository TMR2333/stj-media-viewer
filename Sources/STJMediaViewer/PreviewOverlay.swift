import AppKit
import STJCore
import SwiftUI

/// 空格预览浮层：从卡片位置缩放浮现，图片支持触控板捏合缩放与拖动平移。
/// 用自定义浮层替代系统 QuickLook 面板，才能做出连续的缩放动画与手势。
struct PreviewOverlay: View {
    @EnvironmentObject private var model: LibraryModel
    let asset: Asset

    @State private var image: CGImage?
    @State private var loadFailed = false
    @State private var appeared = false
    @State private var zoom: CGFloat = 1
    @State private var zoomBase: CGFloat = 1
    @State private var offset: CGSize = .zero
    @State private var offsetBase: CGSize = .zero

    var body: some View {
        ZStack {
            Color.black.opacity(appeared ? 0.94 : 0)
                .ignoresSafeArea()
                .onTapGesture { model.closePreview() }

            VStack(spacing: 0) {
                header
                imageArea
                footer
            }
            .scaleEffect(appeared ? 1 : 0.88)
            .opacity(appeared ? 1 : 0)
        }
        .task(id: asset.id) { await load() }
        .onAppear {
            withAnimation(.spring(response: 0.34, dampingFraction: 0.86)) {
                appeared = true
            }
        }
        .transition(.opacity)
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
                model.closePreview()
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
                        MagnifyGesture()
                            .onChanged { value in
                                zoom = clamp(zoomBase * value.magnification)
                            }
                            .onEnded { _ in
                                zoomBase = zoom
                                if zoom <= 1.01 {
                                    withAnimation(.snappy) { offset = .zero }
                                    offsetBase = .zero
                                }
                            }
                    )
                    .simultaneousGesture(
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

    private func clamp(_ value: CGFloat) -> CGFloat {
        min(max(value, 1), 6)
    }
}
