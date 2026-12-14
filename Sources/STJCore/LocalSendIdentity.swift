import Foundation
import Security

/// 本地 HTTPS 证书身份：首次启动时用系统自带 openssl 生成自签名证书，
/// 之后复用同一个 p12。LocalSend 协议里 `fingerprint` = 证书 DER 的 SHA-256。
public struct LocalSendIdentity: @unchecked Sendable {
    public let identity: SecIdentity
    public let certificateDER: Data
    public let fingerprint: String
    public let directory: URL

    public static let passphrase = "stj-localsend"
    public static let p12FileName = "localsend-identity.p12"

    /// 证书与私钥默认存放位置（`~/Library/Application Support/STJMediaViewer/LocalSend`）。
    public static var defaultDirectory: URL {
        WorkspacePaths.directory.appendingPathComponent("LocalSend", isDirectory: true)
    }

    public static func loadOrCreate(in directory: URL,
                                    opensslPath: String = "/usr/bin/openssl") throws -> LocalSendIdentity {
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        let p12URL = directory.appendingPathComponent(p12FileName)
        if !FileManager.default.fileExists(atPath: p12URL.path) {
            try generate(p12URL: p12URL, directory: directory, opensslPath: opensslPath)
        }
        return try load(p12URL: p12URL, directory: directory)
    }

    /// 仅加载（不生成），用于测试。
    public static func load(p12URL: URL, directory: URL) throws -> LocalSendIdentity {
        let data = try Data(contentsOf: p12URL)
        var items: CFArray?
        let options: [String: Any] = [kSecImportExportPassphrase as String: passphrase]
        let status = SecPKCS12Import(data as CFData, options as CFDictionary, &items)
        guard status == errSecSuccess,
              let array = items as? [[String: Any]],
              let first = array.first,
              let identityValue = first[kSecImportItemIdentity as String] else {
            throw LocalSendError.identityUnavailable(status)
        }
        let identity = identityValue as! SecIdentity
        var certificate: SecCertificate?
        guard SecIdentityCopyCertificate(identity, &certificate) == errSecSuccess,
              let certificate else {
            throw LocalSendError.identityUnavailable(errSecItemNotFound)
        }
        let der = SecCertificateCopyData(certificate) as Data
        return LocalSendIdentity(identity: identity,
                                 certificateDER: der,
                                 fingerprint: LocalSendDigest.hex(der),
                                 directory: directory)
    }

    private static func generate(p12URL: URL, directory: URL, opensslPath: String) throws {
        let keyURL = directory.appendingPathComponent("localsend-key.pem")
        let certURL = directory.appendingPathComponent("localsend-cert.pem")
        defer {
            try? FileManager.default.removeItem(at: keyURL)
        }
        try run(opensslPath,
                ["req", "-x509", "-newkey", "rsa:2048", "-sha256", "-days", "3650", "-nodes",
                 "-keyout", keyURL.path, "-out", certURL.path,
                 "-subj", "/CN=STJ Media Viewer LocalSend"],
                error: .identityGenerationFailed)
        try? FileManager.default.removeItem(at: p12URL)
        try run(opensslPath,
                ["pkcs12", "-export", "-out", p12URL.path,
                 "-inkey", keyURL.path, "-in", certURL.path,
                 "-passout", "pass:\(passphrase)"],
                error: .identityGenerationFailed)
        guard FileManager.default.fileExists(atPath: p12URL.path) else {
            throw LocalSendError.identityGenerationFailed
        }
    }

    private static func run(_ executable: String, _ arguments: [String], error: LocalSendError) throws {
        guard FileManager.default.isExecutableFile(atPath: executable) else { throw error }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: executable)
        process.arguments = arguments
        let stderr = Pipe()
        process.standardError = stderr
        process.standardOutput = Pipe()
        do {
            try process.run()
        } catch {
            throw error
        }
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw error }
    }
}

public enum LocalSendError: LocalizedError {
    case identityUnavailable(OSStatus)
    case identityGenerationFailed
    case invalidRequest(String)
    case rejected
    case pinRequired
    case checksumMismatch(String)
    case serverUnavailable(String)
    case connectionFailed(String)

    public var errorDescription: String? {
        switch self {
        case .identityUnavailable(let status): return "无法读取局域网互传证书（\(status)）"
        case .identityGenerationFailed: return "生成局域网互传证书失败"
        case .invalidRequest(let message): return "请求无效：\(message)"
        case .rejected: return "对方拒绝了这次传输"
        case .pinRequired: return "需要 PIN 码"
        case .checksumMismatch(let name): return "校验失败：\(name)"
        case .serverUnavailable(let message): return "无法启动局域网服务：\(message)"
        case .connectionFailed(let message): return "连接失败：\(message)"
        }
    }
}
