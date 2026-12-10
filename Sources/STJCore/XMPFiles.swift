import Foundation

// MARK: - XMP 边车文件路由（命名规则 + 跟随改名）
//
// 统一三处对 `.xmp` 的命名认知，避免 Organizer / 找回 / RAW+JPG 配对各写一套：
// 1) 同主名式：`A.jpg` → `A.xmp`（STJ 自己写出的形式，优先）
// 2) 全名式：`A.jpg` → `A.jpg.xmp`（ExifTool / Lightroom 常见形式）
// 3) 大写扩展名：`.XMP` 与 `.xmp` 视为同一份边车
//
// 「跟随改名」额外处理 Windows 版整理/配对时会一起搬走的其它边车后缀
// （`.acr`、`.dop`、`.pp3`、`.xmp.bak`），保证第三方 RAW 调整文件不脱节。

public enum XMPFiles {
    /// 跟随改名/复制时一起处理的边车后缀（顺序与 Windows `LibraryPage` 的 `PairRawJpgAsync` 一致）。
    public static let sidecarSuffixes: [String] = [".xmp", ".XMP", ".acr", ".dop", ".pp3", ".xmp.bak"]

    /// 扫描器/读取器认的边车候选，优先级从高到低：
    /// `stem.xmp` → `stem.XMP` → `fileName.xmp` → `fileName.XMP`。
    public static func sidecarCandidates(forMedia mediaURL: URL, fileName: String? = nil) -> [URL] {
        let directory = mediaURL.deletingLastPathComponent()
        let name = fileName ?? mediaURL.lastPathComponent
        let stem = (name as NSString).deletingPathExtension
        var urls: [URL] = []
        var seen = Set<String>()
        func append(_ url: URL) {
            // 用精确路径去重（而不是小写），保证大小写敏感卷上 `.XMP` 仍会被检查。
            let key = url.standardizedFileURL.path
            guard seen.insert(key).inserted else { return }
            urls.append(url)
        }
        if !stem.isEmpty, stem != name {
            append(directory.appendingPathComponent(stem + ".xmp"))
            append(directory.appendingPathComponent(stem + ".XMP"))
        }
        if !name.isEmpty {
            append(directory.appendingPathComponent(name + ".xmp"))
            append(directory.appendingPathComponent(name + ".XMP"))
        }
        return urls
    }

    /// 已存在的边车；没有则返回 nil。
    public static func sidecarURL(
        forMedia mediaURL: URL,
        fileName: String? = nil,
        fileManager: FileManager = .default
    ) -> URL? {
        for candidate in sidecarCandidates(forMedia: mediaURL, fileName: fileName)
        where fileManager.fileExists(atPath: candidate.path) {
            return candidate
        }
        return nil
    }

    /// 新写边车时的默认路径：沿用已存在的大小写，否则用 `.xmp`。
    public static func defaultSidecarURL(forMedia mediaURL: URL) -> URL {
        let directory = mediaURL.deletingLastPathComponent()
        let stem = mediaURL.deletingPathExtension().lastPathComponent
        let lower = directory.appendingPathComponent(stem + ".xmp")
        let upper = directory.appendingPathComponent(stem + ".XMP")
        if FileManager.default.fileExists(atPath: upper.path), !FileManager.default.fileExists(atPath: lower.path) {
            return upper
        }
        return lower
    }

    /// 收集某个素材在磁盘上实际存在的所有边车（含 `extraSidecar`，如数据库里的 `xmp_path`）。
    public static func existingSidecars(
        forMedia mediaURL: URL,
        fileName: String? = nil,
        extraSidecar: URL? = nil,
        fileManager: FileManager = .default
    ) -> [URL] {
        var result: [URL] = []
        var seen = Set<String>()
        func append(_ url: URL) {
            let key = url.standardizedFileURL.path.lowercased()
            guard seen.insert(key).inserted else { return }
            guard fileManager.fileExists(atPath: url.path) else { return }
            result.append(url)
        }
        for candidate in sidecarCandidates(forMedia: mediaURL, fileName: fileName) {
            append(candidate)
        }
        let directory = mediaURL.deletingLastPathComponent()
        let name = fileName ?? mediaURL.lastPathComponent
        let stem = (name as NSString).deletingPathExtension
        for suffix in sidecarSuffixes {
            if !name.isEmpty { append(directory.appendingPathComponent(name + suffix)) }
            if !stem.isEmpty, stem != name { append(directory.appendingPathComponent(stem + suffix)) }
        }
        if let extraSidecar { append(extraSidecar) }
        return result
    }

    /// 把旧素材名对应的边车跟随到新素材名：`copy == false` 时移动，`true` 时复制。
    ///
    /// 命名规则与 Windows 一致：
    /// - 以旧全名开头的边车（`A.jpg.xmp`、`A.jpg.acr`）→ 新全名 + 剩余后缀；
    /// - 以旧主干开头的边车（`A.xmp`、`A.xmp.bak`）→ 新主干 + 剩余后缀；
    /// - 目标已存在同名边车时跳过，不覆盖。
    @discardableResult
    public static func followSidecars(
        from oldMediaURL: URL,
        to newMediaURL: URL,
        copy: Bool,
        fileName: String? = nil,
        extraSidecar: URL? = nil,
        fileManager: FileManager = .default
    ) throws -> [URL] {
        let oldName = fileName ?? oldMediaURL.lastPathComponent
        let oldStem = (oldName as NSString).deletingPathExtension
        let newName = newMediaURL.lastPathComponent
        let newStem = (newName as NSString).deletingPathExtension
        let newDirectory = newMediaURL.deletingLastPathComponent()

        var produced: [URL] = []
        for sidecar in existingSidecars(forMedia: oldMediaURL,
                                        fileName: oldName,
                                        extraSidecar: extraSidecar,
                                        fileManager: fileManager) {
            let sidecarName = sidecar.lastPathComponent
            let targetName = renamedSidecarName(
                sidecarName: sidecarName,
                oldMediaName: oldName,
                oldStem: oldStem,
                newMediaName: newName,
                newStem: newStem
            )
            let target = newDirectory.appendingPathComponent(targetName)
            if target.standardizedFileURL.path == sidecar.standardizedFileURL.path {
                produced.append(target)
                continue
            }
            if fileManager.fileExists(atPath: target.path) {
                // 目标已有同名边车：保留原文件，交由“找回 XMP”再去重。
                continue
            }
            do {
                let parent = target.deletingLastPathComponent()
                try fileManager.createDirectory(at: parent, withIntermediateDirectories: true)
                if copy {
                    try fileManager.copyItem(at: sidecar, to: target)
                } else {
                    try fileManager.moveItem(at: sidecar, to: target)
                }
                produced.append(target)
            } catch {
                throw XMPFileError.followFailed(source: sidecar.path,
                                                target: target.path,
                                                message: error.localizedDescription)
            }
        }
        return produced
    }

    public enum XMPFileError: LocalizedError {
        case followFailed(source: String, target: String, message: String)
        public var errorDescription: String? {
            switch self {
            case let .followFailed(source, target, message):
                return "边车跟随失败：\(source) → \(target)：\(message)"
            }
        }
    }

    /// 边车改名规则（见 `followSidecars` 注释）。
    public static func renamedSidecarName(
        sidecarName: String,
        oldMediaName: String,
        oldStem: String,
        newMediaName: String,
        newStem: String
    ) -> String {
        let lowerSidecar = sidecarName.lowercased()
        if !oldMediaName.isEmpty, lowerSidecar.hasPrefix(oldMediaName.lowercased()) {
            return newMediaName + sidecarName.dropFirst(oldMediaName.count)
        }
        if !oldStem.isEmpty, lowerSidecar.hasPrefix(oldStem.lowercased()) {
            return newStem + sidecarName.dropFirst(oldStem.count)
        }
        return sidecarName
    }

    // MARK: - 文件名模糊匹配（找回未转移的 XMP 用）

    /// 归一化素材/边车主干：
    /// - 去扩展名、大小写不敏感；
    /// - 去掉整理冲突后缀 ` (n)` / `(n)` / `（n）`（n 为任意数字，含半角/全角括号）；
    /// - 去掉首尾空白与连续空白。
    public static func normalizedStem(_ name: String) -> String {
        var stem = (name as NSString).deletingPathExtension
        if stem.isEmpty { stem = name }
        // 全名式边车 `A.jpg.xmp`：去掉 `.xmp` 后还剩媒体扩展名，再剥一层，
        // 否则无法和素材 `A.jpg` 归一化到同一个键。
        if (name as NSString).pathExtension.lowercased() == "xmp" {
            let mediaStem = (stem as NSString).deletingPathExtension
            if !mediaStem.isEmpty { stem = mediaStem }
        }
        var value = stem.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        // 去掉结尾的 " (1)" / "(1)" / "（1）"。允许全角括号与不间空格。
        let patterns = [
            #"\s*\(\d+\)$"#,
            #"\s*（\d+）$"#,
            #"\s*[\u{00A0}\u{3000}]*\(\d+\)$"#,
        ]
        for pattern in patterns {
            if let regex = try? NSRegularExpression(pattern: pattern) {
                let range = NSRange(value.startIndex..<value.endIndex, in: value)
                let replaced = regex.stringByReplacingMatches(in: value, range: range, withTemplate: "")
                if replaced != value { value = replaced }
            }
        }
        // 归一化空白（含全角空格）为单个半角空格。
        value = value.replacingOccurrences(of: "\u{3000}", with: " ")
            .replacingOccurrences(of: "\u{00A0}", with: " ")
        while value.contains("  ") {
            value = value.replacingOccurrences(of: "  ", with: " ")
        }
        return value.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}