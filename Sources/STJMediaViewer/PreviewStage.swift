import AppKit
import Combine
import STJCore
import SwiftUI

/// 预览舞台：把 SwiftUI 预览浮层挂到窗口最上层（`NSThemeFrame`），盖住标题栏、工具栏与红绿灯，
/// 这样预览是真正的全窗沉浸，窗口圆角与缩放也沿用系统窗口的形状，不需要额外的子窗口。
@MainActor
final class PreviewStageController {
    static let shared = PreviewStageController()

    private weak var window: NSWindow?
    private var host: NSHostingView<AnyView>?
    private var model: LibraryModel?
    private var cancellables: Set<AnyCancellable> = []

    /// 由 RootView 的 WindowAccessor 在主窗口出现时调用。
    func attach(to window: NSWindow, model: LibraryModel) {
        guard host == nil, self.window !== window else { return }
        self.window = window
        self.model = model

        let root = PreviewOverlay().environmentObject(model)
        let host = NSHostingView(rootView: AnyView(root))
        host.autoresizingMask = [.width, .height]
        host.wantsLayer = true
        host.layer?.backgroundColor = NSColor.clear.cgColor
        host.isHidden = model.previewAssetID == nil
        host.frame = window.contentView?.superview?.bounds ?? window.frame
        window.contentView?.superview?.addSubview(host, positioned: .above, relativeTo: nil)
        self.host = host

        model.$previewAssetID
            .removeDuplicates()
            .receive(on: RunLoop.main)
            .sink { [weak self] id in
                self?.updateVisibility(id != nil)
            }
            .store(in: &cancellables)

        AppLog.breadcrumb("预览舞台已挂载")
    }

    private func updateVisibility(_ visible: Bool) {
        guard let host else { return }
        if host.isHidden == visible {
            host.isHidden = !visible
        }
        if visible, let window {
            // 让浮层跟着窗口跑：宿主视图铺满窗口根视图，尺寸随窗口变化。
            if let superview = window.contentView?.superview {
                host.frame = superview.bounds
            }
        }
    }
}

/// 拿到承载 RootView 的 NSWindow，用于挂载预览舞台。
struct WindowAccessor: NSViewRepresentable {
    let onWindow: (NSWindow) -> Void

    func makeNSView(context: Context) -> WindowProbeView {
        let view = WindowProbeView()
        view.onWindow = onWindow
        return view
    }

    func updateNSView(_ nsView: WindowProbeView, context: Context) {
        nsView.onWindow = onWindow
        nsView.reportIfNeeded()
    }

    final class WindowProbeView: NSView {
        var onWindow: ((NSWindow) -> Void)?
        private var reportedWindow: NSWindow?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            reportIfNeeded()
        }

        func reportIfNeeded() {
            guard let window, reportedWindow !== window else { return }
            reportedWindow = window
            // 等窗口完成这一轮布局后再挂载，避免 frame 还是零。
            DispatchQueue.main.async { [weak self] in
                guard let self, let window = self.window else { return }
                self.onWindow?(window)
            }
        }
    }
}
