import Foundation

/// 手动配对 RAW+JPG 的结果（对照 Windows `LibraryPage.PairRawJpgAsync`）。
///
/// Windows 的行为：在多选里选一个普通图片（JPG/PNG/HEIC…）作为主文件，把选中的 RAW
/// 逐个改名成主文件的基名（保留 RAW 自己的扩展名）；冲突时从 ` (1)` 开始加序号。
/// 改名前后同步搬运 RAW 自己的边车（`.xmp`/`.acr`/`.dop`/`.pp3`/`.xmp.bak`），
/// 最后由调用方回写 catalog 路径并重扫。
public struct RawPairReport: Sendable {
    /// 已改名的 RAW：asset.id → 新路径（交给 `Catalog.updateLocations` 回写）。
    public var relocated: [String: URL] = [:]
    /// 跟随 RAW 一起改名的边车新路径。
    public var movedSidecars: [URL] = []
    /// 成功改名的 RAW 数量。
    public var renamed: Int = 0
    /// 已经是同名配对、无需改名的数量。
    public var skipped: Int = 0
    /// 无法配对/改名的问题（不中断其它文件）。
    public var issues: [String] = []
    /// 配对明细，例如 `IMG_0001.jpg ⇐ DSC_0001.CR3`。
    public var paired: [String] = []
    public var duration: TimeInterval = 0

    public init() {}

    public var descriptionText: String {
        if renamed == 0 {
            return skipped > 0 ? "没有可重命名的 RAW（已经同名配对）" : "没有可配对的 RAW"
        }
        return "已按「\(targetStem)」重命名 \(renamed) 个 RAW 文件"
    }

    /// 报告里第一个成功配对的 JPG 基名，用于状态栏文案。
    public var targetStem: String {
        guard let first = paired.first, let range = first.range(of: " ⇐ ") else { return "" }
        return String(first[..<range.lowerBound])
    }

    /// 机器可读摘要，写日志用。
    public var machineSummary: String {
        "paired=\(renamed) skipped=\(skipped) issues=\(issues.count) sidecars=\(movedSidecars.count)"
    }
}

/// RAW+JPG 手动配对的纯文件操作，放在 STJCore 里便于用临时目录写 XCTest。
public enum RawPairing {
    /// 是否为相机 RAW（复用扫描器的扩展名集合，避免两处规则漂移）。
    public static func isRaw(_ asset: Asset) -> Bool {
        MediaScanner.rawExtensions.contains(extensionOf(asset))
    }

    /// 选中项里的「普通图片」主文件候选，JPG 优先，其余格式按路径排序。
    public static func jpegAssets(in assets: [Asset]) -> [Asset] {
        assets
            .filter { $0.kind == 1 && !isRaw($0) }
            .filter { MediaScanner.imageExtensions.contains(extensionOf($0)) }
            .sorted { lhs, rhs in
                let lhsJPG = isJPG(lhs)
                let rhsJPG = isJPG(rhs)
                if lhsJPG != rhsJPG { return lhsJPG }
                return lhs.path < rhs.path
            }
    }

    public static func isJPG(_ asset: Asset) -> Bool {
        let ext = extensionOf(asset)
        return ext == "jpg" || ext == "jpeg"
    }

    /// 执行配对：把每个 RAW 改名成同目录某个选中 JPG 的基名。
    ///
    /// - 只选了一个 JPG 时，所有同目录（及子目录）的选中 RAW 都改成它的基名；
    /// - 选了多个 JPG 时，同目录的 RAW 轮流分配给该目录的 JPG（每个 JPG 分到的数量尽量均衡），
    ///   这样多机位/多次拍摄混选也不会把不同 JPG 的 RAW 全塞给同一张。
    /// - RAW 已经在目标名字上（已配对）时跳过；目标已存在时从 ` (1)` 开始加序号。
    public static func pair(
        jpgs: [Asset],
        raws: [Asset],
        fileManager: FileManager = .default,
        now: Date = Date()
    ) -> RawPairReport {
        let started = now
        var report = RawPairReport()
        let masters = jpgs
            .filter { $0.kind == 1 && !isRaw($0) && MediaScanner.imageExtensions.contains(extensionOf($0)) }
            .sorted { $0.path < $1.path }
        guard let firstMaster = masters.first else {
            report.issues.append("配对需要一个 JPG/普通图片作为主文件")
            report.duration = Date().timeIntervalSince(started)
            return report
        }

        let rawAssets = raws.filter(isRaw).sorted { $0.path < $1.path }
        guard !rawAssets.isEmpty else {
            report.issues.append("请同时选中与 JPG 同目录的 RAW 文件")
            report.duration = Date().timeIntervalSince(started)
            return report
        }

        var assignments: [String: Int] = [:]
        for (index, raw) in rawAssets.enumerated() {
            _ = index
            let rawURL = URL(fileURLWithPath: raw.path)
            let directory = rawURL.deletingLastPathComponent().resolvingSymlinksInPath().standardizedFileURL
            let candidates = masters.filter {
                URL(fileURLWithPath: $0.path).deletingLastPathComponent()
                    .resolvingSymlinksInPath().standardizedFileURL == directory
            }
            guard !candidates.isEmpty else {
                let dirName = directory.lastPathComponent
                report.issues.append("\(raw.fileName)：所在目录「\(dirName)」里没有选中的 JPG，未改名")
                continue
            }

            let master: Asset
            if candidates.count == 1 {
                master = candidates[0]
            } else {
                // 每个 JPG 分到的 RAW 数量尽量均衡（同数量时按路径取靠前者，保证结果稳定）。
                master = candidates.min { lhs, rhs in
                    let lhsCount = assignments[lhs.id, default: 0]
                    let rhsCount = assignments[rhs.id, default: 0]
                    if lhsCount != rhsCount { return lhsCount < rhsCount }
                    return lhs.path < rhs.path
                } ?? firstMaster
            }
            assignments[master.id, default: 0] += 1
            rename(raw: raw, toMaster: master, fileManager: fileManager, report: &report)
        }

        report.duration = Date().timeIntervalSince(started)
        return report
    }

    // MARK: - 单个 RAW 改名

    private static func rename(
        raw: Asset,
        toMaster jpg: Asset,
        fileManager: FileManager,
        report: inout RawPairReport
    ) {
        let rawURL = URL(fileURLWithPath: raw.path)
        let rawName = raw.fileName.isEmpty ? rawURL.lastPathComponent : raw.fileName
        guard fileManager.fileExists(atPath: rawURL.path) else {
            report.issues.append("\(rawName)：RAW 文件不存在")
            return
        }
        let directory = rawURL.deletingLastPathComponent()
        let rawExtension = rawURL.pathExtension
        guard !rawExtension.isEmpty else {
            report.issues.append("\(rawName)：缺少扩展名，已跳过")
            return
        }
        let jpgStem = URL(fileURLWithPath: jpg.path).deletingPathExtension().lastPathComponent
        guard !jpgStem.isEmpty else {
            report.issues.append("\(rawName)：主文件没有基名，已跳过")
            return
        }

        let target = uniqueTarget(
            in: directory,
            stem: jpgStem,
            extension: rawExtension,
            excluding: rawURL,
            fileManager: fileManager
        )
        let normalizedSource = rawURL.standardizedFileURL
        let normalizedTarget = target.standardizedFileURL
        if normalizedSource == normalizedTarget {
            report.skipped += 1
            return
        }

        // Windows 先搬边车再移动 RAW：边车改名前失败只记警告，不阻塞主文件。
        let extraSidecar = raw.xmpPath.flatMap { $0.isEmpty ? nil : URL(fileURLWithPath: $0) }
        do {
            let sidecars = try XMPFiles.followSidecars(
                from: rawURL,
                to: target,
                copy: false,
                fileName: rawName,
                extraSidecar: extraSidecar,
                fileManager: fileManager
            )
            report.movedSidecars.append(contentsOf: sidecars)
        } catch {
            report.issues.append("\(rawName)：边车改名失败 — \(error.localizedDescription)")
        }

        do {
            try fileManager.moveItem(at: rawURL, to: target)
        } catch {
            report.issues.append("\(rawName)：改名失败 — \(error.localizedDescription)")
            return
        }

        report.relocated[raw.id] = target
        report.renamed += 1
        report.paired.append("\(jpg.path.isEmpty ? jpg.fileName : (jpg.path as NSString).lastPathComponent) ⇐ \(rawName)")
    }

    /// 目标名字已被占用时从 ` (1)` 开始加序号（比整理用的 ` (2)` 更早，和 Windows 一致）。
    private static func uniqueTarget(
        in directory: URL,
        stem: String,
        extension ext: String,
        excluding source: URL,
        fileManager: FileManager
    ) -> URL {
        let sourcePath = source.standardizedFileURL.path
        var target = directory.appendingPathComponent(stem + "." + ext)
        if target.standardizedFileURL.path == sourcePath { return target }
        var counter = 1
        while fileManager.fileExists(atPath: target.path) {
            target = directory.appendingPathComponent("\(stem) (\(counter)).\(ext)")
            counter += 1
            if target.standardizedFileURL.path == sourcePath { return target }
        }
        return target
    }

    private static func extensionOf(_ asset: Asset) -> String {
        let ext = (asset.path as NSString).pathExtension.lowercased()
        if !ext.isEmpty { return ext }
        return asset.formatCode.lowercased()
    }
}