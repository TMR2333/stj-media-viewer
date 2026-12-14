import Foundation
import XCTest
@testable import STJCore

final class LocalSendTests: XCTestCase {
    private func makeTempDirectory() throws -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("localsend-test-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    func testRouteParsing() {
        XCTAssertEqual(LocalSendRoute.parse(method: "POST", target: "/api/localsend/v2/register"), .register)
        XCTAssertEqual(LocalSendRoute.parse(method: "GET", target: "/api/localsend/v2/info"), .info)
        XCTAssertEqual(LocalSendRoute.parse(method: "POST", target: "/api/localsend/v2/prepare-upload"), .prepareUpload)
        XCTAssertEqual(
            LocalSendRoute.parse(method: "POST", target: "/api/localsend/v2/upload?sessionId=s1&fileId=f1&token=t1"),
            .upload(sessionId: "s1", fileId: "f1", token: "t1")
        )
        XCTAssertEqual(LocalSendRoute.parse(method: "POST", target: "/api/localsend/v2/cancel?sessionId=s1"), .cancel(sessionId: "s1"))
        XCTAssertEqual(LocalSendRoute.parse(method: "GET", target: "/api/localsend/v2/register"), .register)
        XCTAssertEqual(LocalSendRoute.parse(method: "POST", target: "/api/localsend/v2/upload?sessionId=s1"), .notFound)
        XCTAssertEqual(LocalSendRoute.parse(method: "GET", target: "/nope"), .notFound)
    }

    func testFileNameSanitize() {
        XCTAssertEqual(LocalSendFileName.sanitize("../../etc/passwd"), "passwd")
        XCTAssertEqual(LocalSendFileName.sanitize("C:\\Users\\a\\b.jpg"), "b.jpg")
        XCTAssertEqual(LocalSendFileName.sanitize("a:b.png"), "a_b.png")
        XCTAssertEqual(LocalSendFileName.sanitize("   "), "未命名文件")
        XCTAssertEqual(LocalSendFileName.sanitize("x..y..z.jpg"), "x_y_z.jpg")
        var existing: Set<String> = ["a.jpg", "a-2.jpg"]
        XCTAssertEqual(LocalSendFileName.uniqueName(for: "a.jpg", exists: { existing.contains($0) }), "a-3.jpg")
        existing.insert("a-3.jpg")
        XCTAssertEqual(LocalSendFileName.uniqueName(for: "b.png", exists: { existing.contains($0) }), "b.png")
    }

    func testMIMEAndImportable() {
        XCTAssertEqual(LocalSendMIME.forExtension("jpg"), "image/jpeg")
        XCTAssertEqual(LocalSendMIME.forExtension("MOV"), "video/quicktime")
        XCTAssertEqual(LocalSendMIME.forExtension("xyz"), "application/octet-stream")
        XCTAssertTrue(LocalSendMedia.isImportable(URL(fileURLWithPath: "/tmp/a.NEF")))
        XCTAssertTrue(LocalSendMedia.isImportable(URL(fileURLWithPath: "/tmp/a.mp3")))
        XCTAssertFalse(LocalSendMedia.isImportable(URL(fileURLWithPath: "/tmp/a.txt")))
    }

    func testIdentityGeneration() throws {
        guard FileManager.default.isExecutableFile(atPath: "/usr/bin/openssl") else {
            throw XCTSkip("系统没有 openssl，跳过证书生成测试")
        }
        let directory = try makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: directory) }
        let identity = try LocalSendIdentity.loadOrCreate(in: directory)
        XCTAssertEqual(identity.fingerprint.count, 64)
        XCTAssertTrue(identity.fingerprint.allSatisfy { $0.isHexDigit })
        // 二次加载应复用同一张证书。
        let reloaded = try LocalSendIdentity.loadOrCreate(in: directory)
        XCTAssertEqual(reloaded.fingerprint, identity.fingerprint)
        XCTAssertTrue(FileManager.default.fileExists(atPath: directory.appendingPathComponent(LocalSendIdentity.p12FileName).path))
    }

    func testRegisterOverTLS() async throws {
        guard FileManager.default.isExecutableFile(atPath: "/usr/bin/openssl") else {
            throw XCTSkip("系统没有 openssl，跳过 TLS 测试")
        }
        let directory = try makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: directory) }
        let identity = try LocalSendIdentity.loadOrCreate(in: directory)
        let ourInfo = LocalSendDeviceInfo(
            alias: "测试设备",
            deviceModel: "Mac",
            deviceType: "desktop",
            fingerprint: identity.fingerprint,
            port: Int(LocalSendPaths.defaultPort),
            protocolName: "https",
            download: false
        )
        let server = try LocalSendHTTPServer(port: 0, identity: identity.identity)
        let received = LockedBox<LocalSendDeviceInfo?>(nil)
        server.controlHandler = { head, body in
            guard LocalSendRoute.parse(method: head.method, target: head.target) == .register,
                  let info = try? JSONDecoder().decode(LocalSendDeviceInfo.self, from: body)
            else { return .text("bad", status: 400) }
            received.set(info)
            return .json(ourInfo)
        }
        let port = try server.start()
        defer { server.stop() }

        let client = LocalSendClient()
        let remote = LocalSendDeviceInfo(
            alias: "对方",
            fingerprint: identity.fingerprint,
            port: Int(port),
            protocolName: "https"
        )
        let registered = try await client.register(
            host: "127.0.0.1",
            port: port,
            secure: true,
            fingerprint: identity.fingerprint,
            info: remote
        )
        XCTAssertEqual(registered?.alias, "测试设备")
        XCTAssertEqual(received.value?.alias, "对方")
    }

    func testUploadRoundTrip() async throws {
        guard FileManager.default.isExecutableFile(atPath: "/usr/bin/openssl") else {
            throw XCTSkip("系统没有 openssl，跳过上传测试")
        }
        let directory = try makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: directory) }
        let identity = try LocalSendIdentity.loadOrCreate(in: directory)
        let ourInfo = LocalSendDeviceInfo(alias: "接收端", fingerprint: identity.fingerprint, protocolName: "https")
        let receiveDirectory = directory.appendingPathComponent("received", isDirectory: true)
        try FileManager.default.createDirectory(at: receiveDirectory, withIntermediateDirectories: true)

        let server = try LocalSendHTTPServer(port: 0, identity: identity.identity)
        final class Session: @unchecked Sendable {
            var tokens: [String: String] = [:]
        }
        let session = Session()
        server.controlHandler = { head, body in
            switch LocalSendRoute.parse(method: head.method, target: head.target) {
            case .register:
                return .json(ourInfo)
            case .prepareUpload:
                guard let request = try? JSONDecoder().decode(LocalSendPrepareUploadRequest.self, from: body) else {
                    return .text("bad", status: 400)
                }
                session.tokens = request.files.mapValues { _ in UUID().uuidString }
                return .json(LocalSendPrepareUploadResponse(sessionId: "session-1", files: session.tokens))
            default:
                return .text("not found", status: 404)
            }
        }
        let finished = LockedBox<URL?>(nil)
        server.uploadPlanHandler = { head in
            guard let query = URLComponents(string: "http://x" + head.target)?.queryItems,
                  let fileID = query.first(where: { $0.name == "fileId" })?.value,
                  let token = query.first(where: { $0.name == "token" })?.value,
                  session.tokens[fileID] == token
            else { return nil }
            let destination = receiveDirectory.appendingPathComponent(fileID)
            return LocalSendUploadPlan(fileURL: destination, expectedSHA256: nil)
        }
        server.uploadFinishedHandler = { _, url, _, _ in
            finished.set(url)
        }
        let port = try server.start()
        defer { server.stop() }

        let source = directory.appendingPathComponent("图片.jpg")
        let payload = Data((0..<4096).map { UInt8($0 % 251) })
        try payload.write(to: source)
        let file = try LocalSendTransferFile(url: source)

        let client = LocalSendClient()
        let device = LocalSendDeviceInfo(
            alias: "接收端",
            fingerprint: identity.fingerprint,
            port: Int(port),
            protocolName: "https"
        )
        let result = try await client.send(files: [file], to: device, host: "127.0.0.1", info: ourInfo)
        XCTAssertEqual(result.deliveredFiles, 1)
        XCTAssertEqual(result.totalBytes, Int64(payload.count))
        let receivedURL = try XCTUnwrap(finished.value)
        XCTAssertEqual(try Data(contentsOf: receivedURL), payload)
    }
}

/// 简单线程安全盒子（测试用）。
final class LockedBox<Value>: @unchecked Sendable {
    private let lock = NSLock()
    private var storage: Value

    init(_ value: Value) {
        storage = value
    }

    var value: Value {
        lock.lock()
        defer { lock.unlock() }
        return storage
    }

    func set(_ value: Value) {
        lock.lock()
        storage = value
        lock.unlock()
    }
}