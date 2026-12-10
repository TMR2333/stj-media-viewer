import Foundation

// MARK: - 找回未转移的 XMP
//
// 「整理/改名」若发生在旧版本（或第三方工具里），媒体文件换了名字而 `.xmp` 留在原名，
// 于是预览里的评分/城市/GPS 全丢。这里在指定目录内做一次无损修复：
// 1) 同一目录里已有对应素材的 `.xmp`（同主名式 `A.xmp` 或全名式 `A.jpg.xmp`）→ 不动；
// 2) 找不到素材的孤立 `.xmp` → 用「去扩展名 + 去 ` (n)` 冲突后缀 + 忽略大小写」模糊匹配素材；
// 3) 匹配唯一时改名为「素材主干 + 原扩展名」；目标已存在则记 `alreadyThere`，不覆盖；
// 4) 匹配到多个候选或没有候选则记 `unmatched`，原样保留。
//
// 与 Windows `XmpRepairService` 语义一致，只是 Windows 复制到 `material.xmp`，macOS 按任务要求就地改名。

public struct XMPRepairDetail: Hashable, Sendable {
    public enum Outcome: String, Sendable {
        case renamed
        case alreadyThere
        case unmatched
        case failed
    }

    /// 原边车文件名。
    public var source: String
    /// 匹配到的目标文件名（未匹配为 nil）。
    public var target: String?
    public var outcome: Outcome

    public init(source: String, target: String?, outcome: Outcome) {
        self.source = source
        self.target = target
        self.outcome = outcome
    }
}

public struct XMPRepairReport: Sendable {
    /// 扫描到的 `.xmp` 总数（含已正确配对的）。
    public var scannedXMP = 0
    /// 没有对应素材、需要处理的孤立 `.xmp` 数（= 改名 + 已存在 + 未匹配 + 失败）。
    public var orphans = 0
    /// 成功改名的数量。
    public var renamed = 0
    /// 目标位置已有同名边车、因此保持原样的数量。
    public var alreadyThere = 0
    /// 模糊匹配不到唯一素材的数量。
    public var unmatched = 0
    /// 改名失败等异常说明（人类可读）。
    public var failures: [String] = []
    public var details: [XMPRepairDetail] = []
    public var duration: TimeInterval = 0

    public init() {}

    public var total: Int { scannedXMP }

    public var describe: String {
        var lines: [String] = []
        lines.append("XMP 找回：扫描 \(scannedXMP) 个 .xmp，孤立 \(orphans) 个；改名 \(renamed)，目标已存在 \(alreadyThere)，未匹配 \(unmatched)。")
        if !failures.isEmpty {
            lines.append("失败 \(failures.count) 个：")
            lines.append(contentsOf: failures.map { "  - \($0)" })
        }
        return lines.joined(separator: "\n")
    }

    /// stjcheck / CLI 用的机器可读摘要。
    public var machineSummary: String {
        "scanned=\(scannedXMP) orphans=\(orphans) renamed=\(renamed) alreadyThere=\(alreadyThere) unmatched=\(unmatched) failures=\(failures.count)"
    }
}

public enum XMPRepairService {
    /// 递归修复时跳过的目录名（缓存/缩略图目录，避免把别人的临时边车卷进来）。
    static let skippedDirectoryNames: Set<String> = [".thumbnails", "Thumbnails", "Cache", ".cache", ".trash"]

    @discardableResult
    public static func repair(
        inDirectory root: URL,
        recursive: Bool = true,
        fileManager: FileManager = .default
    ) -> XMPRepairReport {
        let started = Date()
        var report = XMPRepairReport()
        let rootURL = root.standardizedFileURL

        var mediaByDirectory: [String: [MediaEntry]] = [:]
        var xmpByDirectory: [String: [URL]] = [:]

        if recursive {
            let keys: [URLResourceKey] = [.isDirectoryKey, .isRegularFileKey]
            let options: FileManager.DirectoryEnumerationOptions = [.skipsHiddenFiles, .skipsPackageDescendants]
            guard let enumerator = fileManager.enumerator(at: rootURL,
                                                          includingPropertiesForKeys: keys,
                                                          options: options) else {
                report.duration = Date().timeIntervalSince(started)
                return report
            }
            while let url = enumerator.nextObject() as? URL {
                let values = try? url.resourceValues(forKeys: Set(keys))
                if values?.isDirectory == true {
                    if skippedDirectoryNames.contains(url.lastPathComponent) {
                        enumerator.skipDescendants()
                    }
                    continue
                }
                guard values?.isRegularFile == true else { continue }
                collect(url: url, mediaByDirectory: &mediaByDirectory, xmpByDirectory: &xmpByDirectory)
            }
        } else {
            let contents = (try? fileManager.contentsOfDirectory(at: rootURL,
                                                                 includingPropertiesForKeys: [.isDirectoryKey],
                                                                 options: [.skipsHiddenFiles])) ?? []
            for url in contents {
                guard (try? url.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory != true else { continue }
                collect(url: url, mediaByDirectory: &mediaByDirectory, xmpByDirectory: &xmpByDirectory)
            }
        }

        for directory in xmpByDirectory.keys.sorted() {
            let context = DirectoryContext(media: mediaByDirectory[directory] ?? [])
            let xmps = (xmpByDirectory[directory] ?? []).sorted { $0.lastPathComponent < $1.lastPathComponent }
            for xmpURL in xmps {
                report.scannedXMP += 1
                switch context.attachmentTarget(forOrphanNamed: xmpURL.lastPathComponent) {
                case .attached:
                    continue
                case .unmatched:
                    report.orphans += 1
                    report.unmatched += 1
                    report.details.append(XMPRepairDetail(source: xmpURL.lastPathComponent,
                                                          target: nil,
                                                          outcome: .unmatched))
                case .rename(toStem: let targetStem):
                    report.orphans += 1
                    let ext = xmpURL.pathExtension.isEmpty ? "xmp" : xmpURL.pathExtension
                    let targetName = targetStem + "." + ext
                    let targetURL = xmpURL.deletingLastPathComponent().appendingPathComponent(targetName)
                    if targetURL.standardizedFileURL.path.lowercased() == xmpURL.standardizedFileURL.path.lowercased() {
                        report.alreadyThere += 1
                        report.details.append(XMPRepairDetail(source: xmpURL.lastPathComponent,
                                                              target: targetName,
                                                              outcome: .alreadyThere))
                        continue
                    }
                    if fileManager.fileExists(atPath: targetURL.path) {
                        report.alreadyThere += 1
                        report.details.append(XMPRepairDetail(source: xmpURL.lastPathComponent,
                                                              target: targetName,
                                                              outcome: .alreadyThere))
                        continue
                    }
                    do {
                        try fileManager.moveItem(at: xmpURL, to: targetURL)
                        report.renamed += 1
                        report.details.append(XMPRepairDetail(source: xmpURL.lastPathComponent,
                                                              target: targetName,
                                                              outcome: .renamed))
                    } catch {
                        report.failures.append("\(xmpURL.path) → \(targetURL.path)：\(error.localizedDescription)")
                        report.details.append(XMPRepairDetail(source: xmpURL.lastPathComponent,
                                                              target: targetName,
                                                              outcome: .failed))
                    }
                }
            }
        }

        report.duration = Date().timeIntervalSince(started)
        return report
    }

    private static func collect(
        url: URL,
        mediaByDirectory: inout [String: [MediaEntry]],
        xmpByDirectory: inout [String: [URL]]
    ) {
        let directory = url.deletingLastPathComponent().standardizedFileURL.path
        if url.pathExtension.lowercased() == "xmp" {
            xmpByDirectory[directory, default: []].append(url)
            return
        }
        let ext = url.pathExtension.lowercased()
        guard MediaScanner.imageExtensions.contains(ext)
            || MediaScanner.rawExtensions.contains(ext)
            || MediaScanner.videoExtensions.contains(ext)
            || MediaScanner.audioExtensions.contains(ext) else { return }
        mediaByDirectory[directory, default: []].append(MediaEntry(url: url))
    }

    struct MediaEntry {
        let url: URL
        let stem: String
        let stemLower: String
        let normalized: String

        init(url: URL) {
            self.url = url
            let name = url.lastPathComponent
            self.stem = (name as NSString).deletingPathExtension
            self.stemLower = stem.lowercased()
            self.normalized = XMPFiles.normalizedStem(name)
        }
    }

    enum Attachment {
        case attached
        case rename(toStem: String)
        case unmatched
    }

    /// 一个目录内的素材索引，用于判断「已配对」和「模糊匹配」。
    struct DirectoryContext {
        let media: [MediaEntry]
        private var byStem: [String: [MediaEntry]] = [:]
        private var byNormalized: [String: [MediaEntry]] = [:]

        init(media: [MediaEntry]) {
            self.media = media
            for entry in media {
                byStem[entry.stemLower, default: []].append(entry)
                byNormalized[entry.normalized, default: []].append(entry)
            }
        }

        func attachmentTarget(forOrphanNamed xmpName: String) -> Attachment {
            let xmpStem = (xmpName as NSString).deletingPathExtension
            let xmpNameLower = xmpName.lowercased()
            // 已配对：同目录存在同主名素材，或全名式 `A.jpg.xmp` 对应 `A.jpg`。
            if byStem[xmpStem.lowercased()] != nil { return .attached }
            if xmpNameLower.hasSuffix(".xmp") {
                let mediaNameLower = String(xmpNameLower.dropLast(4))
                if media.contains(where: { $0.url.lastPathComponent.lowercased() == mediaNameLower }) {
                    return .attached
                }
            }
            let normalized = XMPFiles.normalizedStem(xmpName)
            guard !normalized.isEmpty else { return .unmatched }
            let candidates = byNormalized[normalized] ?? []
            if candidates.count == 1, let stem = candidates.first?.stem {
                return .rename(toStem: stem)
            }
            // 0 个：找不到素材；>1 个：多个素材只差冲突后缀，无法判断归属，留给人处理。
            return .unmatched
        }
    }
}