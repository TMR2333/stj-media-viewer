import Foundation

#if canImport(Security)
import Security
#endif

public struct LocalSendTransferFile: Sendable {
    public let url: URL
    public let displayName: String
    public let mimeType: String
    public let size: Int64

    public init(url: URL, displayName: String? = nil, mimeType: String? = nil) throws {
        guard FileManager.default.fileExists(atPath: url.path) else {
            throw LocalSendError.invalidRequest("文件不存在：\(url.lastPathComponent)")
        }
        self.url = url
        self.displayName = displayName ?? url.lastPathComponent
        self.mimeType = mimeType ?? LocalSendMIME.forURL(url)
        let attributes = try FileManager.default.attributesOfItem(atPath: url.path)
        self.size = (attributes[.size] as? NSNumber)?.int64Value ?? 0
    }
}

public struct LocalSendSendResult: Sendable {
    public let sessionId: String
    public let deliveredFiles: Int
    public let totalBytes: Int64
}

/// 向 LocalSend 兼容设备发送文件（Upload API）。
/// HTTPS 设备使用自签证书：客户端按设备广播的 fingerprint（证书 SHA-256）做证书固定。
public final class LocalSendClient: NSObject, @unchecked Sendable, URLSessionDelegate {
    public typealias ProgressHandler = @Sendable (_ completedFiles: Int, _ sentBytes: Int64, _ totalBytes: Int64) -> Void

    private let lock = NSLock()
    private var expectedFingerprints: [String: String] = [:]
    private var trustedHosts: Set<String> = []
    private var sessions: [URLSession] = []

    public override init() {
        super.init()
    }

    deinit {
        for session in sessions { session.invalidateAndCancel() }
    }

    /// 与对方 `/register` 交换设备信息，顺便确认探测到的地址可用。
    public func register(host: String, port: UInt16, secure: Bool, fingerprint: String? = nil, info: LocalSendDeviceInfo) async throws -> LocalSendDeviceInfo? {
        let session = makeSession(expectedFingerprint: secure ? fingerprint : nil, host: host, port: port)
        guard let url = URL(string: "\(secure ? "https" : "http")://\(host):\(port)\(LocalSendPaths.register)") else {
            throw LocalSendError.connectionFailed("地址无效")
        }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.timeoutInterval = 15
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONEncoder().encode(info)
        let (data, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse else { return nil }
        guard (200..<300).contains(http.statusCode) else {
            throw LocalSendError.connectionFailed(Self.errorMessage(from: data, status: http.statusCode))
        }
        return try? JSONDecoder().decode(LocalSendDeviceInfo.self, from: data)
    }

    /// 发送一组文件：prepare-upload → 每个文件 upload。
    public func send(files: [LocalSendTransferFile],
                     to device: LocalSendDeviceInfo,
                     host: String,
                     info: LocalSendDeviceInfo,
                     pin: String? = nil,
                     progress: ProgressHandler? = nil) async throws -> LocalSendSendResult {
        guard !files.isEmpty else { throw LocalSendError.invalidRequest("没有要发送的文件") }
        let secure = device.isSecure
        let port = UInt16(max(1, min(device.port, Int(UInt16.max))))
        let session = makeSession(expectedFingerprint: secure ? device.fingerprint : nil, host: host, port: port)

        var components = URLComponents()
        components.scheme = secure ? "https" : "http"
        components.host = host
        components.port = Int(port)
        components.path = LocalSendPaths.prepareUpload
        if let pin, !pin.isEmpty {
            components.queryItems = [URLQueryItem(name: "pin", value: pin)]
        }
        guard let prepareURL = components.url else {
            throw LocalSendError.connectionFailed("地址无效")
        }

        var metadata: [String: LocalSendFileMetadata] = [:]
        var idsByFileIndex: [String] = []
        for file in files {
            let id = UUID().uuidString
            idsByFileIndex.append(id)
            metadata[id] = LocalSendFileMetadata(
                id: id,
                fileName: file.displayName,
                size: file.size,
                fileType: file.mimeType,
                sha256: try? LocalSendDigest.hex(ofFileAt: file.url),
                preview: nil,
                metadata: LocalSendFileMetadata.Timestamps(modified: nil, accessed: nil)
            )
        }

        var prepareRequest = URLRequest(url: prepareURL)
        prepareRequest.httpMethod = "POST"
        prepareRequest.timeoutInterval = 30
        prepareRequest.setValue("application/json", forHTTPHeaderField: "Content-Type")
        prepareRequest.httpBody = try JSONEncoder().encode(LocalSendPrepareUploadRequest(info: info, files: metadata))

        let (prepareData, prepareResponse) = try await session.data(for: prepareRequest)
        guard let prepareHTTP = prepareResponse as? HTTPURLResponse else {
            throw LocalSendError.connectionFailed("对方没有响应")
        }
        switch prepareHTTP.statusCode {
        case 200:
            break
        case 204:
            throw LocalSendError.serverUnavailable("对方无需接收文件")
        case 401:
            throw LocalSendError.pinRequired
        case 403:
            throw LocalSendError.rejected
        default:
            throw LocalSendError.connectionFailed(Self.errorMessage(from: prepareData, status: prepareHTTP.statusCode))
        }
        guard let prepared = try? JSONDecoder().decode(LocalSendPrepareUploadResponse.self, from: prepareData) else {
            throw LocalSendError.connectionFailed("无法解析对方的接收会话")
        }

        let totalBytes = files.reduce(Int64(0)) { $0 + $1.size }
        var sentBytes: Int64 = 0
        var delivered = 0
        for (index, file) in files.enumerated() {
            let fileID = idsByFileIndex[index]
            guard let token = prepared.files[fileID] else {
                throw LocalSendError.rejected
            }
            var uploadComponents = URLComponents()
            uploadComponents.scheme = secure ? "https" : "http"
            uploadComponents.host = host
            uploadComponents.port = Int(port)
            uploadComponents.path = LocalSendPaths.upload
            uploadComponents.queryItems = [
                URLQueryItem(name: "sessionId", value: prepared.sessionId),
                URLQueryItem(name: "fileId", value: fileID),
                URLQueryItem(name: "token", value: token),
            ]
            guard let uploadURL = uploadComponents.url else {
                throw LocalSendError.connectionFailed("上传地址无效")
            }
            var uploadRequest = URLRequest(url: uploadURL)
            uploadRequest.httpMethod = "POST"
            uploadRequest.timeoutInterval = 600
            uploadRequest.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
            let (uploadData, uploadResponse) = try await session.upload(for: uploadRequest, fromFile: file.url)
            guard let uploadHTTP = uploadResponse as? HTTPURLResponse else {
                throw LocalSendError.connectionFailed("上传没有响应")
            }
            switch uploadHTTP.statusCode {
            case 200, 204:
                sentBytes += file.size
                delivered += 1
                progress?(delivered, sentBytes, totalBytes)
            case 409:
                throw LocalSendError.serverUnavailable("对方正在接收其它传输")
            case 422:
                throw LocalSendError.checksumMismatch(file.displayName)
            default:
                throw LocalSendError.connectionFailed(Self.errorMessage(from: uploadData, status: uploadHTTP.statusCode))
            }
        }
        return LocalSendSendResult(sessionId: prepared.sessionId, deliveredFiles: delivered, totalBytes: sentBytes)
    }

    /// 取消一次尚未完成的接收会话（发送方中途放弃时调用）。
    public func cancel(sessionId: String, host: String, port: UInt16, secure: Bool) async {
        let session = makeSession(expectedFingerprint: nil, host: host, port: port)
        var components = URLComponents()
        components.scheme = secure ? "https" : "http"
        components.host = host
        components.port = Int(port)
        components.path = LocalSendPaths.cancel
        components.queryItems = [URLQueryItem(name: "sessionId", value: sessionId)]
        guard let url = components.url else { return }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.timeoutInterval = 10
        _ = try? await session.data(for: request)
    }

    // MARK: - URLSession

    private func makeSession(expectedFingerprint: String?, host: String, port: UInt16) -> URLSession {
        let key = "\(host.lowercased()):\(port)"
        if let expectedFingerprint {
            lock.lock()
            expectedFingerprints[key] = expectedFingerprint.lowercased()
            lock.unlock()
        }
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 30
        configuration.timeoutIntervalForResource = 3600
        configuration.waitsForConnectivity = false
        let session = URLSession(configuration: configuration, delegate: self, delegateQueue: nil)
        lock.lock()
        sessions.append(session)
        lock.unlock()
        return session
    }

    public func urlSession(_ session: URLSession,
                           didReceive challenge: URLAuthenticationChallenge,
                           completionHandler: @escaping (URLSession.AuthChallengeDisposition, URLCredential?) -> Void) {
        guard challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust,
              let trust = challenge.protectionSpace.serverTrust
        else {
            completionHandler(.performDefaultHandling, nil)
            return
        }
        let host = challenge.protectionSpace.host.lowercased()
        let port = challenge.protectionSpace.port
        let key = "\(host):\(port)"

        lock.lock()
        let expected = expectedFingerprints[key]
        lock.unlock()

        #if canImport(Security)
        guard let leaf = Self.leafCertificateFingerprint(trust) else {
            completionHandler(.cancelAuthenticationChallenge, nil)
            return
        }
        if let expected, !Self.constantTimeEquals(expected, leaf) {
            completionHandler(.cancelAuthenticationChallenge, nil)
            return
        }
        if expected == nil {
            // 没有固定指纹时仅允许用户明确信任过的设备（默认拒绝，避免中间人）。
            completionHandler(.cancelAuthenticationChallenge, nil)
            return
        }
        #endif
        completionHandler(.useCredential, URLCredential(trust: trust))
    }

    private static func leafCertificateFingerprint(_ trust: SecTrust) -> String? {
        #if canImport(Security)
        guard let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate],
              let leaf = chain.first
        else { return nil }
        let data = SecCertificateCopyData(leaf) as Data
        return LocalSendDigest.hex(data)
        #else
        return nil
        #endif
    }

    private static func constantTimeEquals(_ lhs: String, _ rhs: String) -> Bool {
        let left = Array(lhs.utf8)
        let right = Array(rhs.utf8)
        guard left.count == right.count else { return false }
        var difference: UInt8 = 0
        for index in left.indices {
            difference |= left[index] ^ right[index]
        }
        return difference == 0
    }

    private static func errorMessage(from data: Data, status: Int) -> String {
        if let message = try? JSONDecoder().decode(LocalSendErrorMessage.self, from: data) {
            return "对方返回 \(status)：\(message.message)"
        }
        if let text = String(data: data, encoding: .utf8), !text.isEmpty {
            return "对方返回 \(status)：\(text.prefix(200))"
        }
        return "对方返回 \(status)"
    }
}