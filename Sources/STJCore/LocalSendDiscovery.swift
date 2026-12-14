import Foundation

#if canImport(Darwin)
import Darwin
#endif

/// 通过组播 UDP（224.0.0.167:53317）发现局域网里的 LocalSend 设备。
public final class LocalSendDiscovery: @unchecked Sendable {
    public typealias DeviceHandler = @Sendable (LocalSendDeviceInfo, String) -> Void

    /// 收到 announce 的邻居（参数：设备信息、来源 IP）。
    public var onDevice: DeviceHandler?
    public var onError: (@Sendable (String) -> Void)?

    private let queue: DispatchQueue
    private var socketFD: Int32 = -1
    private var source: (any DispatchSourceRead)?

    public init(queue: DispatchQueue = DispatchQueue(label: "stj.localsend.discovery")) {
        self.queue = queue
    }

    public func start(port: UInt16 = LocalSendPaths.multicastPort) throws {
        stop()
        let fd = socket(AF_INET, SOCK_DGRAM, 0)
        guard fd >= 0 else { throw LocalSendError.serverUnavailable("无法创建组播套接字") }
        var reuse: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &reuse, socklen_t(MemoryLayout<Int32>.size))
        setsockopt(fd, SOL_SOCKET, SO_REUSEPORT, &reuse, socklen_t(MemoryLayout<Int32>.size))

        var address = sockaddr_in()
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = port.bigEndian
        address.sin_addr = in_addr(s_addr: INADDR_ANY)
        let bindResult = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bindResult == 0 else {
            close(fd)
            throw LocalSendError.serverUnavailable("无法绑定组播端口 \(port)")
        }

        var membership = ip_mreq()
        membership.imr_multiaddr.s_addr = inet_addr(LocalSendPaths.multicastGroup)
        membership.imr_interface.s_addr = INADDR_ANY
        let joinResult = setsockopt(fd, IPPROTO_IP, IP_ADD_MEMBERSHIP, &membership, socklen_t(MemoryLayout<ip_mreq>.size))
        guard joinResult == 0 else {
            close(fd)
            throw LocalSendError.serverUnavailable("无法加入组播组 \(LocalSendPaths.multicastGroup)")
        }

        socketFD = fd
        let src = DispatchSource.makeReadSource(fileDescriptor: fd, queue: queue)
        src.setEventHandler { [weak self] in
            self?.receiveLoop()
        }
        src.resume()
        source = src
    }

    public func stop() {
        source?.cancel()
        source = nil
        if socketFD >= 0 {
            close(socketFD)
            socketFD = -1
        }
    }

    /// 主动广播自己的设备信息（对方收到 announce:true 后会来 register）。
    public func announce(_ info: LocalSendDeviceInfo, port: UInt16 = LocalSendPaths.multicastPort) {
        guard socketFD >= 0 else { return }
        let announcement = LocalSendAnnouncement(
            alias: info.alias,
            version: info.version,
            deviceModel: info.deviceModel,
            deviceType: info.deviceType,
            fingerprint: info.fingerprint,
            port: UInt16(clamping: info.port),
            protocolName: info.protocolName,
            download: info.download,
            announce: true
        )
        guard let data = try? JSONEncoder().encode(announcement) else { return }
        var destination = sockaddr_in()
        destination.sin_family = sa_family_t(AF_INET)
        destination.sin_port = in_port_t(port).bigEndian
        destination.sin_addr.s_addr = inet_addr(LocalSendPaths.multicastGroup)
        data.withUnsafeBytes { rawBuffer in
            guard let base = rawBuffer.baseAddress else { return }
            withUnsafePointer(to: &destination) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { addr in
                    _ = sendto(socketFD, base, data.count, 0, addr, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
        }
    }

    private func receiveLoop() {
        guard socketFD >= 0 else { return }
        var buffer = [UInt8](repeating: 0, count: 64 * 1024)
        var sender = sockaddr_in()
        var senderLength = socklen_t(MemoryLayout<sockaddr_in>.size)
        let count = withUnsafeMutablePointer(to: &sender) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { addr in
                recvfrom(socketFD, &buffer, buffer.count, 0, addr, &senderLength)
            }
        }
        guard count > 0 else { return }
        let data = Data(buffer.prefix(count))
        guard let announcement = try? JSONDecoder().decode(LocalSendAnnouncement.self, from: data),
              announcement.announce == true
        else { return }
        var hostBuffer = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
        var raw = sender.sin_addr
        let host: String
        if inet_ntop(AF_INET, &raw, &hostBuffer, socklen_t(INET_ADDRSTRLEN)) != nil {
            host = String(cString: hostBuffer)
        } else {
            host = ""
        }
        let info = LocalSendDeviceInfo(
            alias: announcement.alias ?? "未命名设备",
            version: announcement.version ?? LocalSendPaths.protocolVersion,
            deviceModel: announcement.deviceModel,
            deviceType: announcement.deviceType,
            fingerprint: announcement.fingerprint ?? "",
            port: Int(announcement.port ?? LocalSendPaths.defaultPort),
            protocolName: announcement.protocolName ?? "https",
            download: announcement.download ?? false
        )
        onDevice?(info, host)
    }
}

/// 组播报文结构与 `/register` 的设备信息略有不同（多 `announce`，且字段可空）。
struct LocalSendAnnouncement: Codable {
    var alias: String?
    var version: String?
    var deviceModel: String?
    var deviceType: String?
    var fingerprint: String?
    var port: UInt16?
    var protocolName: String?
    var download: Bool?
    var announce: Bool?

    enum CodingKeys: String, CodingKey {
        case alias, version, deviceModel, deviceType, fingerprint, port
        case protocolName = "protocol"
        case download, announce
    }
}