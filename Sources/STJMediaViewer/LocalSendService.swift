import Combine
import Foundation
import STJCore
import SwiftUI

/// LocalSend 兼容的局域网互传。
/// 协议与落盘逻辑都在 STJCore（`LocalSendInboundEngine` / `LocalSendDiscovery` / `LocalSendClient`），
/// 这里只负责把它翻译成 SwiftUI 需要的状态。
@MainActor
public final class LocalSendService: ObservableObject {
    public enum Destination: String, CaseIterable, Identifiable {
        case library
        case temporary

        public var id: String { rawValue }

        public var title: String {
            switch self {
            case .library: return "当前素材库"
            case .temporary: return "临时素材库"
            }
        }
    }

    public struct PeerDevice: Identifiable, Equatable {
        public let id: String
        public let alias: String
        public let deviceModel: String
        public let deviceType: String
        public let host: String
        public let port: Int
        public let isSecure: Bool
        public let fingerprint: String
        public let lastSeen: Date
    }

    public struct IncomingFile: Identifiable, Equatable {
        public let id: String
        public let name: String
        public let size: Int64
        public let mimeType: String
    }

    public struct PendingIncoming: Identifiable {
        public let id: String
        public let peerAlias: String
        public let host: String
        public let files: [IncomingFile]

        public var totalBytes: Int64 { files.reduce(0) { $0 + $1.size } }
    }

    public struct SendProgress {
        public let peerAlias: String
        public let completedFiles: Int
        public let totalFiles: Int
        public let sentBytes: Int64
        public let totalBytes: Int64
    }

    public struct ImportRequest {
        public let files: [URL]
        public let peerAlias: String
        public let destination: Destination
    }

    @Published public private(set) var isRunning = false
    @Published public private(set) var listeningPort: Int = 0
    @Published public private(set) var peers: [PeerDevice] = []
    @Published public private(set) var statusMessage = ""
    @Published public var pendingIncoming: PendingIncoming?
    @Published public private(set) var sendingTo: String?
    @Published public private(set) var sendProgress: SendProgress?

    public var onImport: ((ImportRequest) -> Void)?

    private let settings: SettingsStore
    private var identity: LocalSendIdentity?
    private let discovery = LocalSendDiscovery()
    private var engine: LocalSendInboundEngine?
    private var refreshTimer: Timer?

    public init(settings: SettingsStore) {
        self.settings = settings
    }

    public var localInfo: LocalSendDeviceInfo {
        LocalSendDeviceInfo(
            alias: localAlias,
            version: "2.0",
            deviceModel: "desktop",
            deviceType: "desktop",
            fingerprint: identity?.fingerprint ?? "",
            port: settings.localSendPort,
            protocolName: settings.localSendUseHTTPS ? "https" : "http",
            download: false
        )
    }

    /// 设置里没填别名时给一个稳定别名，避免空串让对端列表里出现无名设备。
    public var localAlias: String {
        let configured = settings.localSendAlias.trimmingCharacters(in: .whitespacesAndNewlines)
        if !configured.isEmpty { return configured }
        let hostName = ProcessInfo.processInfo.hostName
        let base = hostName.hasSuffix(".local") ? String(hostName.dropLast(6)) : hostName
        return "\(base) 素材库"
    }

    public var isSecure: Bool { settings.localSendUseHTTPS }

    public var defaultDestination: Destination {
        Destination(rawValue: settings.localSendDestinationRaw) ?? .library
    }

    // MARK: - 生命周期

    public func start() {
        stop()
        do {
            var certIdentity: SecIdentity?
            var certFingerprint = ""
            if settings.localSendUseHTTPS {
                let loaded = try LocalSendIdentity.loadOrCreate(in: LocalSendIdentity.defaultDirectory)
                certIdentity = loaded.identity
                certFingerprint = loaded.fingerprint
                self.identity = loaded
            } else {
                self.identity = nil
            }

            let receiveRoot = try receiveRootDirectory()
            let configuration = LocalSendServerConfiguration(
                pinEnabled: settings.localSendPINEnable,
                pin: settings.localSendPIN,
                autoAccept: settings.localSendAutoAccept,
                destination: settings.localSendDestinationRaw,
                receiveRoot: receiveRoot,
                localInfo: LocalSendDeviceInfo(
                    alias: localAlias,
                    version: "2.0",
                    deviceModel: "desktop",
                    deviceType: "desktop",
                    fingerprint: certFingerprint,
                    port: settings.localSendPort,
                    protocolName: settings.localSendUseHTTPS ? "https" : "http",
                    download: false
                )
            )
            let engine = LocalSendInboundEngine(configuration: configuration)
            engine.onIncomingRequest = { [weak self] request in
                Task { @MainActor in await self?.presentIncoming(request) }
            }
            engine.onRequestResolved = { [weak self] sessionId in
                Task { @MainActor in
                    if self?.pendingIncoming?.id == sessionId { self?.pendingIncoming = nil }
                }
            }
            engine.onFilesReceived = { [weak self] urls, alias, destination in
                Task { @MainActor in self?.finishIncoming(urls: urls, peerAlias: alias, destination: destination) }
            }
            engine.onTransferProgress = { [weak self] sessionId, finished, total, received, totalBytes in
                Task { @MainActor in
                    self?.transferProgress[sessionId] = (finished, total, received, totalBytes)
                }
            }
            engine.onError = { [weak self] message in
                Task { @MainActor in self?.statusMessage = message }
            }
            let port = try engine.start(identity: certIdentity)
            self.engine = engine
            listeningPort = Int(port)

            discovery.onDevice = { [weak self] info, host in
                Task { @MainActor in self?.upsert(device: info, host: host) }
            }
            try discovery.start(port: UInt16(clamping: port))
            discovery.announce(localInfo, port: UInt16(clamping: port))
            isRunning = true
            statusMessage = "已在 \(port) 端口监听"
            AppLog.breadcrumb("局域网互传开始监听：端口 \(port)，HTTPS=\(settings.localSendUseHTTPS)")
            startRefreshLoop()
        } catch {
            isRunning = false
            statusMessage = "启动失败：\(error.localizedDescription)"
            AppLog.error("局域网互传启动失败：\(error.localizedDescription)")
        }
    }

    public func stop() {
        refreshTimer?.invalidate()
        refreshTimer = nil
        discovery.stop()
        engine?.stop()
        engine = nil
        peers = []
        isRunning = false
        listeningPort = 0
        pendingIncoming = nil
        sendingTo = nil
        sendProgress = nil
        transferProgress = [:]
    }

    public func restartIfRunning() {
        guard isRunning else { return }
        start()
    }

    // MARK: - 发送

    public func send(urls: [URL], to peer: PeerDevice, pin: String? = nil) async throws {
        let info = localInfo
        let files = try urls.map { try LocalSendTransferFile(url: $0, displayName: nil, mimeType: nil) }
        sendingTo = peer.alias
        sendProgress = SendProgress(peerAlias: peer.alias, completedFiles: 0, totalFiles: files.count, sentBytes: 0, totalBytes: files.reduce(0) { $0 + $1.size })
        defer {
            sendingTo = nil
            sendProgress = nil
        }
        let client = LocalSendClient()
        _ = try await client.send(
            files: files,
            to: LocalSendDeviceInfo(
                alias: peer.alias,
                version: "2.0",
                deviceModel: peer.deviceModel,
                deviceType: peer.deviceType,
                fingerprint: peer.fingerprint,
                port: peer.port,
                protocolName: peer.isSecure ? "https" : "http",
                download: false
            ),
            host: peer.host,
            info: info,
            pin: pin ?? (settings.localSendPINEnable ? settings.localSendPIN : nil)
        ) { [weak self] completed, sentBytes, totalBytes in
            Task { @MainActor in
                self?.sendProgress = SendProgress(
                    peerAlias: peer.alias,
                    completedFiles: completed,
                    totalFiles: files.count,
                    sentBytes: sentBytes,
                    totalBytes: totalBytes
                )
            }
        }
        statusMessage = "已向 \(peer.alias) 发送 \(files.count) 个文件"
    }

    /// 把选中的素材整理成可发送的文件（原文件 + 同名 XMP + RAW 的 JPEG 侧车），只取存在的。
    public func exportFiles(for assets: [Asset]) -> [URL] {
        var seen = Set<String>()
        var urls: [URL] = []
        for asset in assets {
            let primary = URL(fileURLWithPath: asset.path)
            if seen.insert(primary.path).inserted, FileManager.default.fileExists(atPath: primary.path) {
                urls.append(primary)
            }
            let xmp = primary.deletingPathExtension().appendingPathExtension("xmp")
            if seen.insert(xmp.path).inserted, FileManager.default.fileExists(atPath: xmp.path) {
                urls.append(xmp)
            }
            if asset.hasJpegSibling {
                let sibling = primary.deletingPathExtension().appendingPathExtension("jpg")
                if seen.insert(sibling.path).inserted, FileManager.default.fileExists(atPath: sibling.path) {
                    urls.append(sibling)
                }
            }
        }
        return urls
    }

    // MARK: - 接收

    public func respond(to request: PendingIncoming, accept: Bool, destination: Destination) {
        LocalSendIncomingPresenter.shared.close()
        guard let engine else { return }
        engine.respond(sessionId: request.id, accept: accept, selectedFileIDs: nil, destination: destination.rawValue)
        if pendingIncoming?.id == request.id {
            pendingIncoming = nil
        }
        statusMessage = accept ? "正在接收 \(request.peerAlias) 的 \(request.files.count) 个文件" : "已拒绝 \(request.peerAlias) 的传输"
    }

    public private(set) var transferProgress: [String: (finished: Int, total: Int, received: Int64, totalBytes: Int64)] = [:]

    private func presentIncoming(_ request: LocalSendIncomingRequest) async {
        let incoming = PendingIncoming(
            id: request.id,
            peerAlias: request.peerAlias,
            host: request.host,
            files: request.files.map { IncomingFile(id: $0.id, name: $0.name, size: $0.size, mimeType: $0.mimeType) }
        )
        pendingIncoming = incoming
        statusMessage = "\(request.peerAlias) 想发送 \(request.files.count) 个文件"
        AppLog.breadcrumb("收到局域网传输请求：\(request.peerAlias) \(request.files.count) 个文件")
        LocalSendIncomingPresenter.shared.show(service: self, request: incoming)
    }

    private func finishIncoming(urls: [URL], peerAlias: String, destination: String) {
        guard !urls.isEmpty else { return }
        let target = Destination(rawValue: destination) ?? .library
        statusMessage = "已接收 \(peerAlias) 的 \(urls.count) 个文件"
        onImport?(ImportRequest(files: urls, peerAlias: peerAlias, destination: target))
    }

    // MARK: - 设备列表

    private func upsert(device info: LocalSendDeviceInfo, host: String) {
        let now = Date()
        // 组播会把自己也广播回来，按指纹过滤，避免列表里出现本机。
        if !info.fingerprint.isEmpty, info.fingerprint == identity?.fingerprint { return }
        if let index = peers.firstIndex(where: { $0.fingerprint == info.fingerprint && $0.host == host }) {
            var peer = peers[index]
            peer = PeerDevice(
                id: "\(info.fingerprint)@\(host)",
                alias: info.alias,
                deviceModel: info.deviceModel ?? "",
                deviceType: info.deviceType ?? "desktop",
                host: host,
                port: info.port,
                isSecure: info.protocolName.lowercased() == "https",
                fingerprint: info.fingerprint,
                lastSeen: now
            )
            peers[index] = peer
        } else {
            peers.append(PeerDevice(
                id: "\(info.fingerprint)@\(host)",
                alias: info.alias.isEmpty ? "未命名设备" : info.alias,
                deviceModel: info.deviceModel ?? "",
                deviceType: info.deviceType ?? "desktop",
                host: host,
                port: info.port,
                isSecure: info.protocolName.lowercased() == "https",
                fingerprint: info.fingerprint,
                lastSeen: now
            ))
        }
        peers.sort { $0.alias.localizedStandardCompare($1.alias) == .orderedAscending }
    }

    private func startRefreshLoop() {
        refreshTimer?.invalidate()
        refreshTimer = Timer.scheduledTimer(withTimeInterval: 5, repeats: true) { [weak self] _ in
            Task { @MainActor in
                guard let self else { return }
                let cutoff = Date().addingTimeInterval(-60)
                self.peers.removeAll { $0.lastSeen < cutoff }
                if self.isRunning, let port = self.listeningPort as Int?, port > 0 {
                    self.discovery.announce(self.localInfo, port: UInt16(clamping: port))
                }
            }
        }
        discovery.announce(localInfo, port: UInt16(clamping: listeningPort))
    }

    // MARK: - 存储

    /// 接收中转目录：素材库工作区下的 LocalSend 收件箱。
    private func receiveRootDirectory() throws -> URL {
        let root = WorkspacePaths.directory.appendingPathComponent("LocalSend/Inbox", isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        return root
    }
}