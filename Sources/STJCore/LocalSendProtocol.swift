import CryptoKit
import Foundation

/// LocalSend 协议 v2 的报文模型与纯逻辑（不依赖 AppKit / 网络栈，方便单元测试）。
///
/// 实现依据：<https://github.com/localsend/protocol>（协议文档，HTTP REST + 组播发现）。
/// 本项目是**独立实现**：只按协议文档描述的结构收发 JSON，不复制 LocalSend 源码。
public enum LocalSendPaths {
    public static let register = "/api/localsend/v2/register"
    public static let info = "/api/localsend/v2/info"
    public static let prepareUpload = "/api/localsend/v2/prepare-upload"
    public static let upload = "/api/localsend/v2/upload"
    public static let cancel = "/api/localsend/v2/cancel"
    public static let prepareDownload = "/api/localsend/v2/prepare-download"
    public static let download = "/api/localsend/v2/download"

    public static let defaultPort: UInt16 = 53317
    public static let multicastGroup = "224.0.0.167"
    public static let multicastPort: UInt16 = 53317
    public static let protocolVersion = "2.0"
}

/// 设备类型，只影响图标展示，协议层面没有行为差异。
public enum LocalSendDeviceType: String, Codable, Sendable, CaseIterable {
    case mobile
    case desktop
    case web
    case headless
    case server

    public var displayName: String {
        switch self {
        case .mobile: return "手机 / 平板"
        case .desktop: return "桌面电脑"
        case .web: return "浏览器"
        case .headless: return "无界面设备"
        case .server: return "服务器"
        }
    }
}

/// 设备信息：`/register` 请求、响应与组播广播都用同一套字段（响应里没有 port/protocol）。
public struct LocalSendDeviceInfo: Codable, Equatable, Sendable, Identifiable {
    public var alias: String
    public var version: String
    public var deviceModel: String?
    public var deviceType: String?
    public var fingerprint: String
    public var port: Int
    public var protocolName: String
    public var download: Bool

    public var id: String { fingerprint }

    enum CodingKeys: String, CodingKey {
        case alias
        case version
        case deviceModel
        case deviceType
        case fingerprint
        case port
        case protocolName = "protocol"
        case download
    }

    public init(alias: String,
                version: String = LocalSendPaths.protocolVersion,
                deviceModel: String? = nil,
                deviceType: String? = LocalSendDeviceType.desktop.rawValue,
                fingerprint: String,
                port: Int = Int(LocalSendPaths.defaultPort),
                protocolName: String = "https",
                download: Bool = false) {
        self.alias = alias
        self.version = version
        self.deviceModel = deviceModel
        self.deviceType = deviceType
        self.fingerprint = fingerprint
        self.port = port
        self.protocolName = protocolName
        self.download = download
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        alias = (try? container.decode(String.self, forKey: .alias)) ?? "未命名设备"
        version = (try? container.decode(String.self, forKey: .version)) ?? LocalSendPaths.protocolVersion
        deviceModel = try? container.decodeIfPresent(String.self, forKey: .deviceModel)
        deviceType = try? container.decodeIfPresent(String.self, forKey: .deviceType)
        fingerprint = (try? container.decode(String.self, forKey: .fingerprint)) ?? UUID().uuidString
        port = (try? container.decode(Int.self, forKey: .port)) ?? Int(LocalSendPaths.defaultPort)
        protocolName = (try? container.decode(String.self, forKey: .protocolName)) ?? "https"
        download = (try? container.decode(Bool.self, forKey: .download)) ?? false
    }

    public var isSecure: Bool { protocolName.lowercased() == "https" }
    public var deviceTypeValue: LocalSendDeviceType {
        LocalSendDeviceType(rawValue: deviceType ?? "") ?? .desktop
    }
}

/// 文件元数据（`/prepare-upload` 里 files map 的值）。
public struct LocalSendFileMetadata: Codable, Equatable, Sendable {
    public struct Timestamps: Codable, Equatable, Sendable {
        public var modified: String?
        public var accessed: String?
        public init(modified: String? = nil, accessed: String? = nil) {
            self.modified = modified
            self.accessed = accessed
        }
    }

    public var id: String
    public var fileName: String
    public var size: Int64
    public var fileType: String
    public var sha256: String?
    public var preview: String?
    public var metadata: Timestamps?

    public init(id: String,
                fileName: String,
                size: Int64,
                fileType: String,
                sha256: String? = nil,
                preview: String? = nil,
                metadata: Timestamps? = nil) {
        self.id = id
        self.fileName = fileName
        self.size = size
        self.fileType = fileType
        self.sha256 = sha256
        self.preview = preview
        self.metadata = metadata
    }
}

public struct LocalSendPrepareUploadRequest: Codable, Sendable {
    public var info: LocalSendDeviceInfo
    public var files: [String: LocalSendFileMetadata]
    public init(info: LocalSendDeviceInfo, files: [String: LocalSendFileMetadata]) {
        self.info = info
        self.files = files
    }
}

public struct LocalSendPrepareUploadResponse: Codable, Sendable {
    public var sessionId: String
    public var files: [String: String]
    public init(sessionId: String, files: [String: String]) {
        self.sessionId = sessionId
        self.files = files
    }
}

public struct LocalSendErrorMessage: Codable, Sendable {
    public var message: String
    public init(message: String) { self.message = message }
}

/// 请求路由：把 `POST /api/localsend/v2/upload?sessionId=..&fileId=..&token=..` 解析成结构化请求。
public enum LocalSendRoute: Equatable, Sendable {
    case register
    case info
    case prepareUpload
    case upload(sessionId: String, fileId: String, token: String)
    case cancel(sessionId: String)
    case prepareDownload
    case download(sessionId: String, fileId: String)
    case notFound

    public static func parse(method: String, target: String) -> LocalSendRoute {
        let normalizedMethod = method.uppercased()
        let parts = target.split(separator: "?", maxSplits: 1, omittingEmptySubsequences: false)
        let path = String(parts.first ?? "")
        var query: [String: String] = [:]
        if parts.count > 1 {
            query = LocalSendQuery.parse(String(parts[1]))
        }

        switch (normalizedMethod, path) {
        case ("POST", LocalSendPaths.register), ("GET", LocalSendPaths.register):
            return .register
        case ("GET", LocalSendPaths.info):
            return .info
        case ("POST", LocalSendPaths.prepareUpload):
            return .prepareUpload
        case ("POST", LocalSendPaths.upload):
            guard let sessionId = query["sessionId"], let fileId = query["fileId"], let token = query["token"] else {
                return .notFound
            }
            return .upload(sessionId: sessionId, fileId: fileId, token: token)
        case ("POST", LocalSendPaths.cancel):
            guard let sessionId = query["sessionId"] else { return .notFound }
            return .cancel(sessionId: sessionId)
        case ("POST", LocalSendPaths.prepareDownload):
            return .prepareDownload
        case ("GET", LocalSendPaths.download):
            guard let sessionId = query["sessionId"], let fileId = query["fileId"] else { return .notFound }
            return .download(sessionId: sessionId, fileId: fileId)
        default:
            return .notFound
        }
    }
}

public enum LocalSendQuery {
    /// 解析 URL 查询串（application/x-www-form-urlencoded）。
    public static func parse(_ query: String) -> [String: String] {
        var result: [String: String] = [:]
        for pair in query.split(separator: "&") {
            let pieces = pair.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
            guard let name = pieces.first.map({ String($0).removingPercentEncoding ?? String($0) }) else { continue }
            let value = pieces.count > 1 ? (String(pieces[1]).removingPercentEncoding ?? String(pieces[1])) : ""
            result[name] = value
        }
        return result
    }
}

/// 接收端文件名安全处理：去掉路径分隔符与 `..`、控制字符，保留扩展名并限制长度。
public enum LocalSendFileName {
    public static func sanitize(_ raw: String) -> String {
        // 只保留最后一段（发送方可能带目录，或恶意构造 `../../etc/passwd`）。
        var name = raw
        if let lastSeparator = name.lastIndex(where: { $0 == "/" || $0 == "\\" }) {
            name = String(name[name.index(after: lastSeparator)...])
        }
        name = String(name.unicodeScalars.filter { !CharacterSet.controlCharacters.contains($0) })
        name = name.replacingOccurrences(of: ":", with: "_")
        while name.contains("..") {
            name = name.replacingOccurrences(of: "..", with: "_")
        }
        name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        if name.isEmpty || name == "." { return "未命名文件" }
        if name.count > 180 {
            let ext = (name as NSString).pathExtension
            let base = (name as NSString).deletingPathExtension
            let trimmed = String(base.prefix(160))
            name = ext.isEmpty ? trimmed : "\(trimmed).\(ext.prefix(16))"
        }
        return name
    }

    /// 同名文件自动加序号：`a.jpg` → `a-2.jpg`。
    public static func uniqueName(for raw: String, exists: (String) -> Bool) -> String {
        let base = sanitize(raw)
        guard exists(base) else { return base }
        let nsName = base as NSString
        let ext = nsName.pathExtension
        let stem = nsName.deletingPathExtension
        var index = 2
        while index < 10_000 {
            let candidate = ext.isEmpty ? "\(stem)-\(index)" : "\(stem)-\(index).\(ext)"
            if !exists(candidate) { return candidate }
            index += 1
        }
        return UUID().uuidString + (ext.isEmpty ? "" : ".\(ext)")
    }
}

/// 会话 ID / 上传 token：随机十六进制，避免猜测。
public enum LocalSendTokens {
    public static func randomHex(byteCount: Int = 16) -> String {
        var generator = SystemRandomNumberGenerator()
        var bytes: [UInt8] = []
        bytes.reserveCapacity(byteCount)
        for _ in 0..<byteCount {
            bytes.append(UInt8.random(in: 0...255, using: &generator))
        }
        return bytes.map { String(format: "%02x", $0) }.joined()
    }

    public static func sessionID() -> String { randomHex(byteCount: 8) }
    public static func fileToken() -> String { randomHex(byteCount: 16) }
}

/// MIME 推断（LocalSend 的 `fileType` 字段）。
public enum LocalSendMIME {
    private static let table: [String: String] = [
        "jpg": "image/jpeg", "jpeg": "image/jpeg", "png": "image/png", "heic": "image/heic",
        "heif": "image/heif", "gif": "image/gif", "webp": "image/webp", "tif": "image/tiff",
        "tiff": "image/tiff", "bmp": "image/bmp", "avif": "image/avif",
        "dng": "image/x-adobe-dng", "cr2": "image/x-canon-cr2", "cr3": "image/x-canon-cr3",
        "nef": "image/x-nikon-nef", "arw": "image/x-sony-arw", "raf": "image/x-fuji-raf",
        "orf": "image/x-olympus-orf", "rw2": "image/x-panasonic-rw2",
        "mov": "video/quicktime", "mp4": "video/mp4", "m4v": "video/x-m4v",
        "avi": "video/x-msvideo", "mkv": "video/x-matroska", "webm": "video/webm",
        "wav": "audio/wav", "mp3": "audio/mpeg", "m4a": "audio/mp4", "aac": "audio/aac",
        "flac": "audio/flac", "ogg": "audio/ogg", "opus": "audio/opus", "aiff": "audio/aiff",
        "aif": "audio/aiff", "wma": "audio/x-ms-wma", "caf": "audio/x-caf",
        "xmp": "application/rdf+xml", "json": "application/json", "txt": "text/plain"
    ]

    public static func forExtension(_ ext: String) -> String {
        table[ext.lowercased()] ?? "application/octet-stream"
    }

    public static func forURL(_ url: URL) -> String {
        forExtension(url.pathExtension)
    }
}

/// 接收文件时判断是否是我们能识别的媒体（与本地导入的素材类型保持一致）。
public enum LocalSendMedia {
    public static func isImportable(_ url: URL) -> Bool {
        let ext = url.pathExtension.lowercased()
        return MediaScanner.imageExtensions.contains(ext)
            || MediaScanner.rawExtensions.contains(ext)
            || MediaScanner.videoExtensions.contains(ext)
            || AudioSupport.isAudio(extension: ext)
    }

    /// XMP 附属文件：接收时随媒体一起落盘，导入时由 `XMPReader` 回填。
    public static func isSidecar(_ url: URL) -> Bool {
        url.pathExtension.lowercased() == "xmp"
    }
}

/// SHA-256 小工具（流式计算，避免把整文件读进内存）。
public enum LocalSendDigest {
    public static func hex(_ data: Data) -> String {
        SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
    }

    public static func hex(ofFileAt url: URL) -> String? {
        guard let handle = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? handle.close() }
        var hasher = SHA256()
        while autoreleasepool(invoking: {
            let chunk = (try? handle.read(upToCount: 1 << 20)) ?? nil
            guard let chunk, !chunk.isEmpty else { return false }
            hasher.update(data: chunk)
            return true
        }) {}
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }
}
