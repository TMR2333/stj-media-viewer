import CryptoKit
import Foundation
import Network

#if canImport(Security)
import Security
#endif

/// LocalSend 兼容的 HTTP 请求头（正文另外处理：控制请求整段缓冲，上传请求流式落盘）。
public struct LocalSendHTTPRequestHead: Sendable {
    public let method: String
    public let target: String
    public let headers: [String: String]
    public let remoteHost: String
    public let contentLength: Int

    public func header(_ name: String) -> String? {
        headers[name.lowercased()]
    }

    public var path: String {
        target.split(separator: "?", maxSplits: 1, omittingEmptySubsequences: false).first.map(String.init) ?? "/"
    }
}

/// 服务器返回的响应。
public struct LocalSendHTTPResponse: Sendable {
    public var status: Int
    public var headers: [String: String]
    public var body: Data

    public init(status: Int, headers: [String: String] = [:], body: Data = Data()) {
        self.status = status
        self.headers = headers
        self.body = body
    }

    public static func json(_ value: some Encodable, status: Int = 200) -> LocalSendHTTPResponse {
        let encoder = JSONEncoder()
        let data = (try? encoder.encode(value)) ?? Data("{}".utf8)
        return LocalSendHTTPResponse(status: status, headers: ["Content-Type": "application/json"], body: data)
    }

    public static func text(_ message: String, status: Int) -> LocalSendHTTPResponse {
        LocalSendHTTPResponse(status: status, headers: ["Content-Type": "text/plain; charset=utf-8"], body: Data(message.utf8))
    }

    public static let empty = LocalSendHTTPResponse(status: 200)

    public static func empty(_ status: Int) -> LocalSendHTTPResponse {
        LocalSendHTTPResponse(status: status)
    }
}

/// 上传请求的落盘计划：服务器把请求体直接写进 `fileURL`，边写边算 sha256。
public struct LocalSendUploadPlan: Sendable {
    public let fileURL: URL
    /// 期望的 sha256（十六进制小写）；不匹配时服务器回 422 并删除文件。
    public let expectedSHA256: String?

    public init(fileURL: URL, expectedSHA256: String?) {
        self.fileURL = fileURL
        self.expectedSHA256 = expectedSHA256
    }
}

/// 极简 HTTP/1.1 服务器，只为 LocalSend 协议服务：
/// - 控制请求（register / prepare-upload / cancel / info …）整段缓冲后交给 `controlHandler`；
/// - 上传请求（`/api/localsend/v2/upload`）由 `uploadPlanHandler` 给出落盘位置，正文流式写入文件；
/// - 支持 keep-alive、Content-Length、可选 TLS（自签证书）。
public final class LocalSendHTTPServer: @unchecked Sendable {
    public typealias ControlHandler = @Sendable (LocalSendHTTPRequestHead, Data) -> LocalSendHTTPResponse
    public typealias UploadPlanHandler = @Sendable (LocalSendHTTPRequestHead) -> LocalSendUploadPlan?
    public typealias UploadFinishHandler = @Sendable (LocalSendHTTPRequestHead, URL, Int, String) -> Void
    public typealias UploadFailureHandler = @Sendable (LocalSendHTTPRequestHead, Int, String) -> Void

    public private(set) var port: UInt16
    public let usesTLS: Bool
    public var controlHandler: ControlHandler?
    public var uploadPlanHandler: UploadPlanHandler?
    public var uploadFinishedHandler: UploadFinishHandler?
    public var uploadFailedHandler: UploadFailureHandler?
    public var stateHandler: (@Sendable (String) -> Void)?

    private let queue: DispatchQueue
    private var listener: NWListener?
    private var sessions: [ObjectIdentifier: ConnectionSession] = [:]
    static let headLimit = 64 * 1024
    static let uploadPath = LocalSendPaths.upload

    public init(port: UInt16 = LocalSendPaths.defaultPort, identity: SecIdentity?, queue: DispatchQueue = DispatchQueue(label: "stj.localsend.server")) throws {
        self.port = port
        self.queue = queue
        let parameters = NWParameters.tcp
        parameters.allowLocalEndpointReuse = true
        if let identity {
            let tlsOptions = NWProtocolTLS.Options()
            if let secOptions = tlsOptions.securityProtocolOptions as sec_protocol_options_t?,
               let secIdentity = sec_identity_create(identity) {
                sec_protocol_options_set_local_identity(secOptions, secIdentity)
            } else {
            }
            parameters.defaultProtocolStack.applicationProtocols.insert(tlsOptions, at: 0)
        }
        usesTLS = identity != nil
        do {
            guard let nwPort = NWEndpoint.Port(rawValue: port) else {
                throw LocalSendError.serverUnavailable("端口无效：\(port)")
            }
            listener = try NWListener(using: parameters, on: nwPort)
        } catch let error as LocalSendError {
            throw error
        } catch {
            throw LocalSendError.serverUnavailable(error.localizedDescription)
        }
    }

    /// 启动监听；返回真实端口（传入 0 时由系统分配）。
    public func start() throws -> UInt16 {
        guard let listener else { throw LocalSendError.serverUnavailable("监听器未创建") }
        let semaphore = DispatchSemaphore(value: 0)
        var result: Result<UInt16, Error> = .failure(LocalSendError.serverUnavailable("未启动"))
        listener.stateUpdateHandler = { state in
            switch state {
            case .ready:
                result = .success(listener.port?.rawValue ?? 0)
                semaphore.signal()
            case .failed(let error):
                result = .failure(LocalSendError.serverUnavailable(error.localizedDescription))
                semaphore.signal()
            default:
                break
            }
        }
        listener.newConnectionHandler = { [weak self] connection in
            self?.accept(connection)
        }
        listener.start(queue: queue)
        _ = semaphore.wait(timeout: .now() + 5)
        switch result {
        case .success(let actualPort):
            port = actualPort
            stateHandler?("服务已启动（端口 \(actualPort)\(usesTLS ? "，HTTPS" : "，HTTP")）")
            return actualPort
        case .failure(let error):
            throw error
        }
    }

    public func stop() {
        listener?.cancel()
        listener = nil
        for session in sessions.values { session.cancel() }
        sessions.removeAll()
        stateHandler?("服务已停止")
    }

    // MARK: - 连接

    private func accept(_ connection: NWConnection) {
        let session = ConnectionSession(server: self, connection: connection, host: Self.remoteHost(of: connection), queue: queue)
        let key = ObjectIdentifier(connection)
        sessions[key] = session
        connection.stateUpdateHandler = { [weak self, weak session] state in
            guard let self else { return }
            switch state {
            case .ready:
                session?.begin()
            case .failed, .cancelled:
                self.sessions.removeValue(forKey: key)
                session?.cancel()
            default:
                break
            }
        }
        connection.start(queue: queue)
    }

    private static func remoteHost(of connection: NWConnection) -> String {
        if case let .hostPort(host, _) = connection.endpoint {
            switch host {
            case .ipv4(let address):
                var buffer = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
                var raw = address.rawValue
                if inet_ntop(AF_INET, &raw, &buffer, socklen_t(INET_ADDRSTRLEN)) != nil {
                    return String(cString: buffer)
                }
                return "\(address)"
            case .ipv6(let address):
                var buffer = [CChar](repeating: 0, count: Int(INET6_ADDRSTRLEN))
                var raw = address.rawValue
                if inet_ntop(AF_INET6, &raw, &buffer, socklen_t(INET6_ADDRSTRLEN)) != nil {
                    return String(cString: buffer)
                }
                return "\(address)"
            case .name(let name, _):
                return name
            @unknown default:
                return ""
            }
        }
        return ""
    }
}

// MARK: - 单连接状态机

private final class ConnectionSession {
    private enum Sink {
        case buffer
        case upload(plan: LocalSendUploadPlan, handle: FileHandle, hasher: LocalSendStreamingSHA256, written: Int)
    }

    private let server: LocalSendHTTPServer
    private let connection: NWConnection
    private let host: String
    private let queue: DispatchQueue

    private var buffer = Data()
    private var head: LocalSendHTTPRequestHead?
    private var body = Data()
    private var sink: Sink = .buffer
    private var remaining = 0
    private var keepAlive = true
    private var closed = false

    init(server: LocalSendHTTPServer, connection: NWConnection, host: String, queue: DispatchQueue) {
        self.server = server
        self.connection = connection
        self.host = host
        self.queue = queue
    }

    func begin() {
        connection.stateUpdateHandler = { [weak self] state in
            switch state {
            case .failed, .cancelled:
                self?.cancel()
            default:
                break
            }
        }
        receive()
    }

    func cancel() {
        guard !closed else { return }
        closed = true
        if case let .upload(_, handle, _, _) = sink {
            try? handle.close()
        }
        sink = .buffer
        connection.cancel()
    }

    private func receive() {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 256 * 1024) { [weak self] data, _, isComplete, error in
            guard let self, !self.closed else { return }
            if let data, !data.isEmpty {
                self.buffer.append(data)
                self.drain()
            }
            if error != nil || isComplete {
                self.cancel()
                return
            }
            self.receive()
        }
    }

    private func drain() {
        while !closed {
            if head == nil {
                guard let terminator = buffer.range(of: Data("\r\n\r\n".utf8)) else {
                    if buffer.count > LocalSendHTTPServer.headLimit {
                        respond(.text("请求头过大", status: 431), thenClose: true)
                    }
                    return
                }
                let headerData = buffer.subdata(in: buffer.startIndex..<terminator.lowerBound)
                buffer.removeSubrange(buffer.startIndex..<terminator.upperBound)
                guard let parsed = Self.parseHead(headerData, host: host) else {
                    respond(.text("请求格式错误", status: 400), thenClose: true)
                    return
                }
                head = parsed
                keepAlive = Self.wantsKeepAlive(parsed)
                body = Data()
                remaining = parsed.contentLength
                if parsed.method == "POST", parsed.path == LocalSendHTTPServer.uploadPath {
                    guard let plan = server.uploadPlanHandler?(parsed) else {
                        respond(.text("拒绝接收", status: 403), thenClose: true)
                        return
                    }
                    FileManager.default.createFile(atPath: plan.fileURL.path, contents: nil)
                    guard let handle = try? FileHandle(forWritingTo: plan.fileURL) else {
                        respond(.text("无法写入文件", status: 500), thenClose: true)
                        return
                    }
                    sink = .upload(plan: plan, handle: handle, hasher: LocalSendStreamingSHA256(), written: 0)
                } else {
                    sink = .buffer
                }
                continue
            }
            guard let request = head else { return }
            // 正文
            switch sink {
            case .buffer:
                if remaining > 0 {
                    guard !buffer.isEmpty else { return }
                    let take = min(remaining, buffer.count)
                    body.append(buffer.prefix(take))
                    buffer.removeFirst(take)
                    remaining -= take
                }
                guard remaining == 0 else { return }
                head = nil
                let payload = body
                body = Data()
                let response = server.controlHandler?(request, payload) ?? .text("未处理", status: 500)
                respond(response, thenClose: !keepAlive)
            case let .upload(plan, handle, hasher, writtenBefore):
                var written = writtenBefore
                if remaining > 0 {
                    guard !buffer.isEmpty else { return }
                    let take = min(remaining, buffer.count)
                    let chunk = buffer.prefix(take)
                    buffer.removeFirst(take)
                    do {
                        try handle.write(contentsOf: chunk)
                    } catch {
                        server.uploadFailedHandler?(request, 500, "写入失败：\(error.localizedDescription)")
                        try? handle.close()
                        try? FileManager.default.removeItem(at: plan.fileURL)
                        sink = .buffer
                        head = nil
                        respond(.text("写入失败", status: 500), thenClose: true)
                        return
                    }
                    hasher.update(Data(chunk))
                    written += take
                    remaining -= take
                    sink = .upload(plan: plan, handle: handle, hasher: hasher, written: written)
                }
                guard remaining == 0 else { return }
                try? handle.close()
                sink = .buffer
                head = nil
                let digest = hasher.finalize()
                if let expected = plan.expectedSHA256?.lowercased(), expected != digest {
                    try? FileManager.default.removeItem(at: plan.fileURL)
                    server.uploadFailedHandler?(request, 422, "校验和不匹配")
                    respond(.text("校验和不匹配", status: 422), thenClose: true)
                } else {
                    server.uploadFinishedHandler?(request, plan.fileURL, written, digest)
                    respond(.empty, thenClose: !keepAlive)
                }
            }
        }
    }

    private func respond(_ response: LocalSendHTTPResponse, thenClose: Bool) {
        var statusText = "OK"
        switch response.status {
        case 200: statusText = "OK"
        case 204: statusText = "No Content"
        case 400: statusText = "Bad Request"
        case 401: statusText = "Unauthorized"
        case 403: statusText = "Forbidden"
        case 404: statusText = "Not Found"
        case 409: statusText = "Conflict"
        case 422: statusText = "Unprocessable Entity"
        case 429: statusText = "Too Many Requests"
        case 431: statusText = "Request Header Fields Too Large"
        case 500: statusText = "Internal Server Error"
        default: statusText = "Status"
        }
        var headers = response.headers
        headers["Content-Length"] = String(response.body.count)
        headers["Connection"] = thenClose ? "close" : "keep-alive"
        if headers["Content-Type"] == nil, !response.body.isEmpty {
            headers["Content-Type"] = "application/json"
        }
        var lines = "HTTP/1.1 \(response.status) \(statusText)\r\n"
        for key in headers.keys.sorted() {
            lines += "\(key): \(headers[key]!)\r\n"
        }
        lines += "\r\n"
        var data = Data(lines.utf8)
        data.append(response.body)
        if thenClose { keepAlive = false }
        connection.send(content: data, completion: .contentProcessed { [weak self] error in
            guard let self else { return }
            if thenClose || error != nil {
                self.cancel()
            }
        })
    }

    // MARK: 解析

    private static func parseHead(_ data: Data, host: String) -> LocalSendHTTPRequestHead? {
        guard let text = String(data: data, encoding: .utf8) else { return nil }
        let lines = text.components(separatedBy: "\r\n")
        guard let requestLine = lines.first else { return nil }
        let parts = requestLine.split(separator: " ")
        guard parts.count >= 2 else { return nil }
        var headers: [String: String] = [:]
        for line in lines.dropFirst() {
            guard let colon = line.firstIndex(of: ":") else { continue }
            let name = line[..<colon].trimmingCharacters(in: .whitespaces).lowercased()
            let value = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
            headers[name] = value
        }
        let length = Int(headers["content-length"] ?? "") ?? 0
        return LocalSendHTTPRequestHead(
            method: String(parts[0]),
            target: String(parts[1]),
            headers: headers,
            remoteHost: host,
            contentLength: length
        )
    }

    private static func wantsKeepAlive(_ head: LocalSendHTTPRequestHead) -> Bool {
        switch head.header("connection")?.lowercased() {
        case "close": return false
        case "keep-alive": return true
        default: return head.header("content-length") != nil
        }
    }
}
/// 流式 SHA-256（避免把整个上传读进内存）。
public final class LocalSendStreamingSHA256 {
    #if canImport(CryptoKit)
    private var hasher = SHA256()
    #endif

    public init() {}

    public func update(_ data: Data) {
        #if canImport(CryptoKit)
        hasher.update(data: data)
        #endif
    }

    public func finalize() -> String {
        #if canImport(CryptoKit)
        let digest = hasher.finalize()
        return digest.map { String(format: "%02x", $0) }.joined()
        #else
        return ""
        #endif
    }
}
