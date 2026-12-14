import Foundation

#if canImport(Security)
import Security
#endif

/// 接收端的运行配置（由 App 层从设置快照传入，引擎不依赖 UI）。
public struct LocalSendServerConfiguration: Sendable {
    public var pinEnabled: Bool
    public var pin: String
    public var autoAccept: Bool
    /// 接收去向：`library` / `temporary`。
    public var destination: String
    public var receiveRoot: URL
    public var localInfo: LocalSendDeviceInfo

    public init(pinEnabled: Bool = false,
                pin: String = "",
                autoAccept: Bool = false,
                destination: String = "library",
                receiveRoot: URL,
                localInfo: LocalSendDeviceInfo) {
        self.pinEnabled = pinEnabled
        self.pin = pin
        self.autoAccept = autoAccept
        self.destination = destination
        self.receiveRoot = receiveRoot
        self.localInfo = localInfo
    }
}

/// 一个待用户确认的接收请求。
public struct LocalSendIncomingRequest: Sendable, Identifiable {
    public struct File: Sendable, Identifiable {
        public let id: String
        public let name: String
        public let size: Int64
        public let mimeType: String

        public init(id: String, name: String, size: Int64, mimeType: String) {
            self.id = id
            self.name = name
            self.size = size
            self.mimeType = mimeType
        }
    }

    public let id: String
    public let peerAlias: String
    public let host: String
    public let files: [File]

    public init(id: String, peerAlias: String, host: String, files: [File]) {
        self.id = id
        self.peerAlias = peerAlias
        self.host = host
        self.files = files
    }

    public var totalBytes: Int64 { files.reduce(0) { $0 + $1.size } }
}

/// 接收端的服务端实现：只做协议与磁盘，不碰 UI。
/// 运行在 STJCore 里，线程安全（内部锁），供 App 层的 LocalSendService 使用。
public final class LocalSendInboundEngine: @unchecked Sendable {
    public typealias IncomingHandler = @Sendable (LocalSendIncomingRequest) -> Void
    public typealias ResolvedHandler = @Sendable (String) -> Void
    public typealias ReceivedHandler = @Sendable (_ urls: [URL], _ peerAlias: String, _ destination: String) -> Void
    public typealias ProgressHandler = @Sendable (_ sessionId: String, _ finishedFiles: Int, _ totalFiles: Int, _ receivedBytes: Int64, _ totalBytes: Int64) -> Void

    public var onIncomingRequest: IncomingHandler?
    public var onRequestResolved: ResolvedHandler?
    public var onFilesReceived: ReceivedHandler?
    public var onTransferProgress: ProgressHandler?
    public var onError: (@Sendable (String) -> Void)?

    private let lock = NSLock()
    private var configuration: LocalSendServerConfiguration
    private var server: LocalSendHTTPServer?
    private var sessions: [String: InboundSession] = [:]
    private var waiters: [String: DecisionWaiter] = [:]

    public init(configuration: LocalSendServerConfiguration) {
        self.configuration = configuration
    }

    public var currentConfiguration: LocalSendServerConfiguration {
        lock.lock()
        defer { lock.unlock() }
        return configuration
    }

    public func updateConfiguration(_ configuration: LocalSendServerConfiguration) {
        lock.lock()
        self.configuration = configuration
        lock.unlock()
    }

    public func start(identity: SecIdentity?) throws -> UInt16 {
        stop()
        let config = currentConfiguration
        let server = try LocalSendHTTPServer(port: UInt16(clamping: config.localInfo.port), identity: identity)
        server.controlHandler = { [weak self] head, body in
            self?.handleControl(head: head, body: body) ?? .text("服务未就绪", status: 500)
        }
        server.uploadPlanHandler = { [weak self] head in
            self?.handleUploadPlan(head: head)
        }
        server.uploadFinishedHandler = { [weak self] head, url, bytes, digest in
            self?.handleUploadFinished(head: head, url: url, bytes: bytes, digest: digest)
        }
        server.uploadFailedHandler = { [weak self] head, status, reason in
            self?.handleUploadFailure(head: head, status: status, reason: reason)
        }
        let port = try server.start()
        self.server = server
        return port
    }

    public func stop() {
        server?.stop()
        server = nil
        lock.lock()
        let pending = sessions
        sessions.removeAll()
        let waitersToResolve = waiters
        waiters.removeAll()
        lock.unlock()
        for waiter in waitersToResolve.values { waiter.resolve(.reject) }
        for session in pending.values {
            try? FileManager.default.removeItem(at: session.stagingDirectory)
        }
    }

    /// 用户决定：接受（selectedFileIDs 为 nil 表示全部）或拒绝。
    public func respond(sessionId: String, accept: Bool, selectedFileIDs: Set<String>? = nil, destination: String? = nil) {
        lock.lock()
        let waiter = waiters.removeValue(forKey: sessionId)
        if let destination, var session = sessions[sessionId] {
            session.destination = destination
            sessions[sessionId] = session
        }
        lock.unlock()
        guard let waiter else { return }
        if accept {
            let allIDs: Set<String> = {
                lock.lock()
                defer { lock.unlock() }
                return Set((sessions[sessionId]?.entries.keys).map(Array.init) ?? [])
            }()
            waiter.resolve(.accept(selectedFileIDs ?? allIDs))
        } else {
            waiter.resolve(.reject)
        }
        onRequestResolved?(sessionId)
    }

    // MARK: - 控制请求

    private func handleControl(head: LocalSendHTTPRequestHead, body: Data) -> LocalSendHTTPResponse {
        switch LocalSendRoute.parse(method: head.method, target: head.target) {
        case .register, .info:
            return .json(currentConfiguration.localInfo)
        case .cancel(let sessionId):
            cancelSession(sessionId)
            return .empty(200)
        case .prepareUpload:
            return handlePrepareUpload(head: head, body: body)
        default:
            return .text("不支持的接口", status: 404)
        }
    }

    private func handlePrepareUpload(head: LocalSendHTTPRequestHead, body: Data) -> LocalSendHTTPResponse {
        guard let request = try? JSONDecoder().decode(LocalSendPrepareUploadRequest.self, from: body) else {
            return .json(LocalSendErrorMessage(message: "请求格式错误"), status: 400)
        }
        let config = currentConfiguration
        if config.pinEnabled {
            let queryString = head.target.split(separator: "?", maxSplits: 1).count > 1
                ? String(head.target.split(separator: "?", maxSplits: 1)[1]) : ""
            let query = LocalSendQuery.parse(queryString)
            if query["pin"] != config.pin {
                return .json(LocalSendErrorMessage(message: "PIN 码不正确"), status: 401)
            }
        }
        let files = request.files.sorted { $0.key < $1.key }
        guard !files.isEmpty else {
            return .json(LocalSendErrorMessage(message: "没有文件"), status: 400)
        }
        let sessionId = LocalSendTokens.sessionID()
        let session = InboundSession(
            id: sessionId,
            peerAlias: request.info.alias,
            host: head.remoteHost,
            stagingDirectory: config.receiveRoot.appendingPathComponent(sessionId, isDirectory: true),
            destination: config.destination
        )
        try? FileManager.default.createDirectory(at: session.stagingDirectory, withIntermediateDirectories: true)
        var incomingFiles: [LocalSendIncomingRequest.File] = []
        for (fileID, metadata) in files {
            session.entries[fileID] = InboundSession.Entry(metadata: metadata, token: LocalSendTokens.fileToken())
            incomingFiles.append(.init(id: fileID, name: metadata.fileName, size: metadata.size, mimeType: metadata.fileType))
        }
        lock.lock()
        sessions[sessionId] = session
        lock.unlock()

        var acceptedIDs: Set<String>?
        if config.autoAccept {
            acceptedIDs = Set(files.map(\.key))
        } else {
            let waiter = DecisionWaiter()
            lock.lock()
            waiters[sessionId] = waiter
            lock.unlock()
            onIncomingRequest?(LocalSendIncomingRequest(
                id: sessionId,
                peerAlias: request.info.alias,
                host: head.remoteHost,
                files: incomingFiles
            ))
            let result = waiter.wait(timeout: 60)
            switch result {
            case .accept(let ids):
                acceptedIDs = ids
            case .reject, .timeout:
                lock.lock()
                sessions.removeValue(forKey: sessionId)
                lock.unlock()
                try? FileManager.default.removeItem(at: session.stagingDirectory)
                onError?("已拒绝 \(request.info.alias) 的传输")
                onRequestResolved?(sessionId)
                return .json(LocalSendErrorMessage(message: "接收方拒绝了这次传输"), status: 403)
            }
        }
        guard let acceptedIDs, !acceptedIDs.isEmpty else {
            lock.lock()
            sessions.removeValue(forKey: sessionId)
            lock.unlock()
            try? FileManager.default.removeItem(at: session.stagingDirectory)
            return .json(LocalSendErrorMessage(message: "没有接收任何文件"), status: 403)
        }
        lock.lock()
        sessions[sessionId]?.acceptedFileIDs = acceptedIDs
        var tokens: [String: String] = [:]
        for fileID in acceptedIDs {
            if let entry = sessions[sessionId]?.entries[fileID] {
                tokens[fileID] = entry.token
            }
        }
        lock.unlock()
        return .json(LocalSendPrepareUploadResponse(sessionId: sessionId, files: tokens))
    }

    // MARK: - 上传

    private func handleUploadPlan(head: LocalSendHTTPRequestHead) -> LocalSendUploadPlan? {
        guard case let .upload(sessionId, fileId, token) = LocalSendRoute.parse(method: head.method, target: head.target) else {
            return nil
        }
        lock.lock()
        defer { lock.unlock() }
        guard let session = sessions[sessionId],
              session.acceptedFileIDs.contains(fileId),
              let entry = session.entries[fileId],
              entry.token == token
        else { return nil }
        let safeName = LocalSendFileName.uniqueName(for: entry.metadata.fileName) { name in
            FileManager.default.fileExists(atPath: session.stagingDirectory.appendingPathComponent(name).path)
        }
        let destination = session.stagingDirectory.appendingPathComponent(safeName)
        entry.destinationURL = destination
        entry.receivedBytes = 0
        return LocalSendUploadPlan(fileURL: destination, expectedSHA256: entry.metadata.sha256)
    }

    private func handleUploadFinished(head: LocalSendHTTPRequestHead, url: URL, bytes: Int, digest: String) {
        guard case let .upload(sessionId, fileId, _) = LocalSendRoute.parse(method: head.method, target: head.target) else {
            return
        }
        var shouldFinalize = false
        var urls: [URL] = []
        var peerAlias = ""
        var destination = "library"
        var progress: (Int, Int, Int64, Int64) = (0, 0, 0, 0)
        lock.lock()
        if let session = sessions[sessionId], let entry = session.entries[fileId] {
            entry.receivedBytes = Int64(bytes)
            entry.isFinished = true
            let accepted = session.acceptedFileIDs
            let finished = accepted.filter { session.entries[$0]?.isFinished == true }.count
            let totalBytes = accepted.reduce(Int64(0)) { $0 + (session.entries[$1]?.metadata.size ?? 0) }
            let receivedBytes = accepted.reduce(Int64(0)) { $0 + (session.entries[$1]?.receivedBytes ?? 0) }
            progress = (finished, accepted.count, receivedBytes, totalBytes)
            if finished == accepted.count, !accepted.isEmpty {
                urls = accepted.compactMap { session.entries[$0]?.destinationURL }
                peerAlias = session.peerAlias
                destination = session.destination
                sessions.removeValue(forKey: sessionId)
                shouldFinalize = true
            }
        }
        lock.unlock()
        onTransferProgress?(sessionId, progress.0, progress.1, progress.2, progress.3)
        if shouldFinalize {
            onFilesReceived?(urls, peerAlias, destination)
        }
    }

    private func handleUploadFailure(head: LocalSendHTTPRequestHead, status: Int, reason: String) {
        guard case let .upload(sessionId, _, _) = LocalSendRoute.parse(method: head.method, target: head.target) else {
            return
        }
        cancelSession(sessionId)
        onError?("接收失败：\(reason)")
    }

    private func cancelSession(_ sessionId: String) {
        lock.lock()
        let session = sessions.removeValue(forKey: sessionId)
        let waiter = waiters.removeValue(forKey: sessionId)
        lock.unlock()
        waiter?.resolve(.reject)
        if let session {
            try? FileManager.default.removeItem(at: session.stagingDirectory)
        }
    }
}

// MARK: - 接收会话

final class InboundSession: @unchecked Sendable {
    final class Entry {
        let metadata: LocalSendFileMetadata
        let token: String
        var receivedBytes: Int64 = 0
        var isFinished = false
        var destinationURL: URL?

        init(metadata: LocalSendFileMetadata, token: String) {
            self.metadata = metadata
            self.token = token
        }
    }

    let id: String
    let peerAlias: String
    let host: String
    let stagingDirectory: URL
    var entries: [String: Entry] = [:]
    var acceptedFileIDs: Set<String> = []
    var destination = "library"

    init(id: String, peerAlias: String, host: String, stagingDirectory: URL, destination: String = "library") {
        self.id = id
        self.peerAlias = peerAlias
        self.host = host
        self.stagingDirectory = stagingDirectory
        self.destination = destination
    }
}

/// 等待用户在 UI 上决定是否接收。
final class DecisionWaiter: @unchecked Sendable {
    enum Result {
        case accept(Set<String>)
        case reject
        case timeout
    }

    private let semaphore = DispatchSemaphore(value: 0)
    private let lock = NSLock()
    private var result: Result?
    private var resolved = false

    func resolve(_ value: Result) {
        lock.lock()
        guard !resolved else { lock.unlock(); return }
        resolved = true
        result = value
        lock.unlock()
        semaphore.signal()
    }

    func wait(timeout: TimeInterval) -> Result {
        if semaphore.wait(timeout: .now() + timeout) == .timedOut {
            lock.lock()
            let decision = result ?? .timeout
            resolved = true
            lock.unlock()
            return decision
        }
        lock.lock()
        defer { lock.unlock() }
        return result ?? .timeout
    }
}