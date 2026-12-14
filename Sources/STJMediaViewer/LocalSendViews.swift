import STJCore
import SwiftUI

/// 局域网互传主面板：发送文件到附近设备，或查看/调整接收设置。
struct LocalSendSheet: View {
    enum Section: String, CaseIterable, Identifiable {
        case send
        case settings

        var id: String { rawValue }

        var title: String {
            switch self {
            case .send: return "发送"
            case .settings: return "设置"
            }
        }
    }

    @ObservedObject var service: LocalSendService
    @ObservedObject var settings: SettingsStore
    @EnvironmentObject private var model: LibraryModel
    @Environment(\.dismiss) private var dismiss

    @State private var section: Section = .send
    @State private var pinAlertPeer: LocalSendService.PeerDevice?
    @State private var pinInput = ""
    @State private var sendError: String?
    @State private var isSending = false

    private var selectedAssets: [Asset] {
        model.assets.filter { model.selection.contains($0.id) }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            header
            Divider()
            Picker("", selection: $section) {
                ForEach(Section.allCases) { item in
                    Text(item.title).tag(item)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .padding(.horizontal, 18)
            .padding(.vertical, 10)
            switch section {
            case .send: sendPane
            case .settings: settingsPane
            }
        }
        .frame(width: 560, height: 520)
        .onAppear {
            if !service.isRunning { service.start() }
        }
        .alert("需要 PIN 码", isPresented: Binding(
            get: { pinAlertPeer != nil },
            set: { if !$0 { pinAlertPeer = nil; pinInput = "" } }
        )) {
            SecureField("对方设备上显示的 PIN", text: $pinInput)
            Button("发送") { retryWithPIN() }
            Button("取消", role: .cancel) { pinAlertPeer = nil; pinInput = "" }
        } message: {
            Text("对方开启了接收 PIN，输入后才能发送。")
        }
        .alert("发送失败", isPresented: Binding(
            get: { sendError != nil },
            set: { if !$0 { sendError = nil } }
        )) {
            Button("好") { sendError = nil }
        } message: {
            Text(sendError ?? "")
        }
    }

    private var header: some View {
        HStack(spacing: 12) {
            Image(systemName: "antenna.radiowaves.left.and.right")
                .font(.title2)
                .foregroundStyle(service.isRunning ? Color.accentColor : .secondary)
            VStack(alignment: .leading, spacing: 2) {
                Text("局域网互传")
                    .font(.headline)
                Text(service.isRunning
                     ? "\(service.localAlias) · 端口 \(service.listeningPort) · 与 LocalSend 兼容"
                     : "未启动")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            if service.isRunning {
                Button("停止") { service.stop() }
                    .controlSize(.small)
            } else {
                Button("启动") { service.start() }
                    .controlSize(.small)
            }
            Button("完成") { dismiss() }
                .keyboardShortcut(.defaultAction)
        }
        .padding(18)
    }

    // MARK: 发送

    private var sendPane: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text(selectedAssets.isEmpty
                     ? "先在素材库里选中要发送的素材"
                     : "已选 \(selectedAssets.count) 个素材，附件（XMP/JPEG）会一并发送")
                    .font(.callout)
                    .foregroundStyle(.secondary)
                Spacer()
                Button {
                    service.start()
                } label: {
                    Label("刷新设备", systemImage: "arrow.clockwise")
                }
                .controlSize(.small)
            }
            if let progress = service.sendProgress {
                VStack(alignment: .leading, spacing: 6) {
                    Text("正在发送到 \(progress.peerAlias)：\(progress.completedFiles)/\(progress.totalFiles)")
                        .font(.callout)
                    ProgressView(value: progress.totalBytes > 0
                                 ? Double(progress.sentBytes) / Double(progress.totalBytes)
                                 : 0)
                }
                .padding(.vertical, 4)
            }
            if service.peers.isEmpty {
                VStack(spacing: 8) {
                    Spacer()
                    Image(systemName: "wifi.slash")
                        .font(.system(size: 28))
                        .foregroundStyle(.tertiary)
                    Text("没有发现附近设备")
                        .foregroundStyle(.secondary)
                    Text("让对方的 LocalSend（或本应用）打开接收，同一局域网内会自动出现。")
                        .font(.caption)
                        .foregroundStyle(.tertiary)
                    Spacer()
                }
                .frame(maxWidth: .infinity)
            } else {
                ScrollView {
                    VStack(spacing: 0) {
                        ForEach(service.peers) { peer in
                            peerRow(peer)
                            Divider()
                        }
                    }
                }
            }
            if !service.statusMessage.isEmpty {
                Text(service.statusMessage)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
        }
        .padding(.horizontal, 18)
        .padding(.bottom, 16)
        .frame(maxHeight: .infinity)
    }

    private func peerRow(_ peer: LocalSendService.PeerDevice) -> some View {
        HStack(spacing: 12) {
            Image(systemName: iconName(for: peer.deviceType))
                .font(.title3)
                .frame(width: 28)
                .foregroundStyle(.secondary)
            VStack(alignment: .leading, spacing: 2) {
                Text(peer.alias)
                    .font(.body.weight(.medium))
                Text("\(peer.host):\(peer.port)\(peer.isSecure ? " · 加密" : "")")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Button(isSending ? "发送中…" : "发送") {
                send(to: peer, pin: nil)
            }
            .disabled(selectedAssets.isEmpty || isSending || service.sendProgress != nil)
            .controlSize(.small)
        }
        .padding(.vertical, 8)
    }

    private func iconName(for deviceType: String) -> String {
        switch deviceType {
        case "mobile": return "iphone"
        case "desktop": return "desktopcomputer"
        default: return "laptopcomputer"
        }
    }

    private func send(to peer: LocalSendService.PeerDevice, pin: String?) {
        let urls = service.exportFiles(for: selectedAssets)
        guard !urls.isEmpty else {
            sendError = "选中的素材没有可发送的文件"
            return
        }
        isSending = true
        Task {
            do {
                try await service.send(urls: urls, to: peer, pin: pin)
            } catch LocalSendError.pinRequired {
                pinAlertPeer = peer
            } catch {
                if let error = error as? LocalSendError, error.isPinRequiredLike {
                    pinAlertPeer = peer
                } else {
                    sendError = error.localizedDescription
                }
            }
            isSending = false
        }
    }

    private func retryWithPIN() {
        guard let peer = pinAlertPeer else { return }
        let pin = pinInput
        let target = peer
        pinAlertPeer = nil
        pinInput = ""
        send(to: target, pin: pin)
    }

    // MARK: 设置

    private var settingsPane: some View {
        ScrollView {
            LocalSendSettingsForm(service: service, settings: settings)
                .padding(.horizontal, 18)
                .padding(.bottom, 16)
        }
    }
}

private extension LocalSendError {
    /// LocalSend 的 PIN 错误在 prepare-upload 里表现为 401，这里统一判断。
    var isPinRequiredLike: Bool {
        if case .pinRequired = self { return true }
        return false
    }
}

/// 设置表单：既用于侧栏弹窗，也用于「设置 → 局域网互传」。
struct LocalSendSettingsForm: View {
    @ObservedObject var service: LocalSendService
    @ObservedObject var settings: SettingsStore

    @State private var portText = ""
    @State private var aliasDraft = ""

    var body: some View {
        Form {
            Section("设备") {
                TextField("设备名称", text: $aliasDraft, prompt: Text(service.localAlias))
                    .onSubmit { settings.localSendAlias = aliasDraft }
                TextField("端口", text: $portText)
                    .onSubmit { applyPort() }
                Text("默认 53317。修改端口或协议后点「重启服务」生效。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Toggle("使用 HTTPS（自签证书 + 指纹校验）", isOn: $settings.localSendUseHTTPS)
                if settings.localSendUseHTTPS {
                    Text("首次开启时 macOS 可能询问是否允许本应用使用自签私钥，选择「允许」即可。对方需在其 LocalSend 中信任本次指纹。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                } else {
                    Text("当前为局域网明文传输；同一 Wi-Fi 下建议开启 HTTPS。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            Section("接收") {
                Toggle("启动应用时自动开始接收", isOn: $settings.localSendStartOnLaunch)
                Toggle("自动接收（不再逐个确认）", isOn: $settings.localSendAutoAccept)
                Picker("接收后放入", selection: $settings.localSendDestinationRaw) {
                    ForEach(LocalSendService.Destination.allCases) { destination in
                        Text(destination.title).tag(destination.rawValue)
                    }
                }
                Toggle("要求 PIN 码", isOn: $settings.localSendPINEnable)
                if settings.localSendPINEnable {
                    SecureField("PIN（对方发送时需要输入）", text: $settings.localSendPIN)
                }
            }
            Section {
                HStack {
                    Button("重启服务") { restart() }
                    Spacer()
                    Text(service.isRunning ? "正在监听 \(service.listeningPort)" : "未运行")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            } footer: {
                Text("协议：LocalSend v2（局域网 UDP 组播发现 + HTTPS 传输）。本应用与 LocalSend 客户端可互传文件。")
                    .font(.caption)
            }
        }
        .formStyle(.grouped)
        .onAppear {
            aliasDraft = settings.localSendAlias
            portText = String(settings.localSendPort)
        }
    }

    private func applyPort() {
        if let port = Int(portText), (1024...65535).contains(port) {
            settings.localSendPort = port
        } else {
            portText = String(settings.localSendPort)
        }
    }

    private func restart() {
        applyPort()
        settings.localSendAlias = aliasDraft.trimmingCharacters(in: .whitespacesAndNewlines)
        service.start()
    }
}

/// 收到别人发来的文件时的确认卡片。
struct LocalSendIncomingSheet: View {
    @ObservedObject var service: LocalSendService
    let request: LocalSendService.PendingIncoming
    var onClose: () -> Void = {}

    @State private var destination: LocalSendService.Destination = .library

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 12) {
                Image(systemName: "arrow.down.circle.fill")
                    .font(.system(size: 30))
                    .foregroundStyle(Color.accentColor)
                VStack(alignment: .leading, spacing: 2) {
                    Text("\(request.peerAlias) 想发送文件")
                        .font(.headline)
                    Text("\(request.files.count) 个文件 · \(byteText(request.totalBytes))")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
            }
            ScrollView {
                VStack(alignment: .leading, spacing: 6) {
                    ForEach(request.files) { file in
                        HStack(spacing: 8) {
                            Image(systemName: "doc")
                                .foregroundStyle(.secondary)
                            Text(file.name).lineLimit(1)
                            Spacer()
                            Text(byteText(file.size))
                                .font(.caption)
                                .foregroundStyle(.secondary)
                                .monospacedDigit()
                        }
                    }
                }
            }
            .frame(maxHeight: 200)
            Picker("接收后放入", selection: $destination) {
                ForEach(LocalSendService.Destination.allCases) { item in
                    Text(item.title).tag(item)
                }
            }
            .pickerStyle(.segmented)
            HStack {
                Button("拒绝", role: .destructive) {
                    service.respond(to: request, accept: false, destination: destination)
                    onClose()
                }
                Spacer()
                Button("接收") {
                    service.respond(to: request, accept: true, destination: destination)
                    onClose()
                }
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 460)
        .onAppear { destination = service.defaultDestination }
    }

    private func byteText(_ bytes: Int64) -> String {
        ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
    }
}

/// 接收确认用独立浮窗：即使主窗口上正开着别的 sheet（发货面板、相册等），
/// 也能立刻弹到最前面，不会因为「一个窗口同时只能有一个 sheet」而丢失确认。
@MainActor
final class LocalSendIncomingPresenter {
    static let shared = LocalSendIncomingPresenter()

    private var panel: NSPanel?

    func show(service: LocalSendService, request: LocalSendService.PendingIncoming) {
        close()
        let panel = NSPanel(
            contentRect: NSRect(x: 0, y: 0, width: 460, height: 470),
            styleMask: [.titled, .closable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        panel.title = "局域网互传"
        panel.titlebarAppearsTransparent = true
        panel.isFloatingPanel = true
        panel.level = .floating
        panel.isReleasedWhenClosed = false
        panel.contentView = NSHostingView(rootView: LocalSendIncomingSheet(
            service: service,
            request: request,
            onClose: { [weak self] in self?.close() }
        ))
        panel.center()
        panel.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        self.panel = panel
        AppLog.breadcrumb("接收确认浮窗已显示：\(panel.isVisible) frame=\(panel.frame)")
    }

    func close() {
        panel?.orderOut(nil)
        panel = nil
    }
}
