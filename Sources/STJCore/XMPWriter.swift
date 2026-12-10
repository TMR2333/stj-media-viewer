import Foundation

// MARK: - XMP 侧车写入（非破坏性合并）
//
// 设计要点（与 Windows v1.85.0 `Write/XmpWriter.cs` 对齐，并补上 Mac 侧的“保留未知字段”诉求）：
// 1) 绝不修改原始媒体文件，只写同主文件名的 `.xmp` 边车；
// 2) 更新已有边车时按 `rdf:Description` 里的属性做**合并**：
//    - 我们管理的字段（评分/色标/地点/标题/描述/关键词/作者/GPS/时间戳）用新值覆盖；
//    - 不认识的属性（Lightroom 的 crs:*、自定义命名空间、xmlns 声明等）原样保留；
// 3) 坐标写成 exif 的 DMS 文本（`31,14.07402N`），Windows 端 XmpWriter 用同一格式，便于两端互读；
// 4) 没有坐标时不写 exif:GPSLatitude/Longitude（并且清掉旧值，避免库与边车不一致）。

/// 待写入 XMP 侧车的字段。
///
/// nil 语义：
/// - `rating` / `colorLabel` / `title` / `caption` / `city` / `province` / `country` /
///   `latitude` / `longitude`：nil 表示删除边车里已有的同名属性（库里的值才是权威）；
/// - `creator`：nil 表示**保留**边车中已有的 `dc:creator`（Mac 的 `Asset` 没有作者字段，
///   不能因为写一次工作流就把 Lightroom 写的作者抹掉）；
/// - `keywords`：nil 表示保留已有 `dc:subject`，空数组表示删除。
public struct XMPSidecarFields: Sendable, Equatable {
    public var rating: Int?
    public var colorLabel: String?
    public var title: String?
    public var caption: String?
    public var creator: String?
    public var keywords: [String]?
    public var city: String?
    public var province: String?
    public var country: String?
    public var latitude: Double?
    public var longitude: Double?

    public init(
        rating: Int? = nil,
        colorLabel: String? = nil,
        title: String? = nil,
        caption: String? = nil,
        creator: String? = nil,
        keywords: [String]? = nil,
        city: String? = nil,
        province: String? = nil,
        country: String? = nil,
        latitude: Double? = nil,
        longitude: Double? = nil
    ) {
        self.rating = rating
        self.colorLabel = colorLabel
        self.title = title
        self.caption = caption
        self.creator = creator
        self.keywords = keywords
        self.city = city
        self.province = province
        self.country = country
        self.latitude = latitude
        self.longitude = longitude
    }

    /// 从素材生成写入字段（用户编辑过的字段以 `Asset` 为准）。
    public init(asset: Asset) {
        self.init(
            rating: asset.rating,
            colorLabel: asset.colorLabel,
            title: asset.title,
            caption: asset.caption,
            creator: nil,
            keywords: asset.keywords,
            city: asset.city,
            province: asset.province,
            country: asset.country,
            latitude: asset.latitude,
            longitude: asset.longitude
        )
    }
}

// MARK: - DMS 坐标

/// XMP/exif GPS 文本（`度,分N`）的序列化与解析。
public enum XMPCoordinate {
    /// 把十进制度数格式化成 `31,14.07402N`（与 Windows `XmpWriter.FormatDms` 完全同格式）。
    public static func formatDMS(_ value: Double, positive: Character = "N", negative: Character = "S") -> String {
        let hemisphere = value >= 0 ? positive : negative
        let magnitude = abs(value)
        let degrees = Int(magnitude)
        let minutes = (magnitude - Double(degrees)) * 60
        var minutesText = String(format: "%.6f", locale: Locale(identifier: "en_US_POSIX"), minutes)
        while minutesText.hasSuffix("0") { minutesText.removeLast() }
        if minutesText.hasSuffix(".") { minutesText.removeLast() }
        return "\(degrees),\(minutesText)\(hemisphere)"
    }

    /// 解析 XMP/exif 里的 GPS 文本，兼容以下写法：
    /// `31,14.07402N`、`31,14.07402`、`31.234567N`、`31°14'4.44"N`、
    /// `31 deg 14' 4.44" N`、`-31.234567`、`S31,14.07402`。
    public static func parseDMS(_ text: String) -> Double? {
        var value = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty else { return nil }

        var sign = 1.0
        // 半球字符可以出现在首/尾（N/E 为正，S/W 为负）。
        if let first = value.first, "NSEWnsew".contains(first) {
            if first == "S" || first == "s" || first == "W" || first == "w" { sign = -1 }
            value.removeFirst()
            value = value.trimmingCharacters(in: .whitespaces)
        }
        if let last = value.last, "NSEWnsew".contains(last) {
            if last == "S" || last == "s" || last == "W" || last == "w" { sign = -1 }
            value.removeLast()
            value = value.trimmingCharacters(in: .whitespaces)
        }
        guard !value.isEmpty else { return nil }

        var normalized = value
        normalized = normalized.replacingOccurrences(of: "°", with: ",")
        normalized = normalized.replacingOccurrences(of: "′", with: ",")
        normalized = normalized.replacingOccurrences(of: "'", with: ",")
        normalized = normalized.replacingOccurrences(of: "’", with: ",")
        normalized = normalized.replacingOccurrences(of: "″", with: ",")
        normalized = normalized.replacingOccurrences(of: "\"", with: ",")
        normalized = normalized.replacingOccurrences(of: "deg", with: ",", options: .caseInsensitive)
        normalized = normalized.replacingOccurrences(of: "min", with: ",", options: .caseInsensitive)
        normalized = normalized.replacingOccurrences(of: "sec", with: ",", options: .caseInsensitive)

        let parts = normalized
            .split(whereSeparator: { $0 == "," || $0 == " " || $0 == "/" || $0 == "\t" })
            .map(String.init)
        guard let firstPart = parts.first, let degrees = Double(firstPart) else { return nil }
        let magnitude = abs(degrees)
        if degrees < 0 { sign = -1 }
        var result = magnitude
        if parts.count >= 2, let minutes = Double(parts[1]) {
            result += minutes / 60
        }
        if parts.count >= 3, let seconds = Double(parts[2]) {
            result += seconds / 3600
        }
        return sign * result
    }
}

// MARK: - 写入器

public enum XMPWriter {
    public enum XMPError: LocalizedError {
        case cannotEncode
        case writeFailed(String)
        public var errorDescription: String? {
            switch self {
            case .cannotEncode: return "无法构造 XMP 内容。"
            case .writeFailed(let message): return "写入 XMP 失败：\(message)"
            }
        }
    }

    /// 边车路径：优先沿用素材上已记录的 `xmp_path`，否则同目录同主文件名 `.xmp`
    /// （与 `XMPReader.sidecarURL(for:)` 的路由规则一致；已存在大写 `.XMP` 时沿用，避免同图两份边车）。
    public static func xmpURL(for asset: Asset, fileManager: FileManager = .default) -> URL {
        if let path = asset.xmpPath?.trimmingCharacters(in: .whitespacesAndNewlines), !path.isEmpty,
           fileManager.fileExists(atPath: path) {
            return URL(fileURLWithPath: path)
        }
        return sidecarURL(forMediaAt: URL(fileURLWithPath: asset.path), fileManager: fileManager)
    }

    public static func sidecarURL(forMediaAt mediaURL: URL, fileManager: FileManager = .default) -> URL {
        let base = mediaURL.deletingPathExtension()
        for ext in ["xmp", "XMP"] {
            let candidate = base.appendingPathExtension(ext)
            if fileManager.fileExists(atPath: candidate.path) {
                return candidate
            }
        }
        return base.appendingPathExtension("xmp")
    }

    /// 兼容旧调用：生成“整包重建”的 XMP 文本（不合并已有边车）。
    /// 真正落盘请用 `write(for:)`，它会保留未知字段。
    public static func packet(for asset: Asset) -> String {
        let escaped = { (value: String) in xmlEscape(value) }
        let subjects = asset.keywords.map { "   <rdf:li>\(escaped($0))</rdf:li>" }.joined(separator: "\n")
        let now = ISO8601DateFormatter().string(from: Date())
        return """
        <?xpacket begin="\u{FEFF}" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="STJ Media Viewer">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about=""
            xmlns:dc="http://purl.org/dc/elements/1.1/"
            xmlns:xmp="http://ns.adobe.com/xap/1.0/"
            xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/"
            xmp:Rating="\(asset.rating)"
            xmp:Label="\(escaped(asset.colorLabel ?? ""))"
            xmp:CreateDate="\(now)"
            photoshop:City="\(escaped(asset.city ?? ""))"
            photoshop:Country="\(escaped(asset.country ?? ""))">
           <dc:subject><rdf:Bag>
        \(subjects)
           </rdf:Bag></dc:subject>
           <dc:title><rdf:Alt><rdf:li xml:lang="x-default">\(escaped(asset.title ?? asset.fileName))</rdf:li></rdf:Alt></dc:title>
           <dc:description><rdf:Alt><rdf:li xml:lang="x-default">\(escaped(asset.caption ?? ""))</rdf:li></rdf:Alt></dc:description>
          </rdf:Description>
         </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """
    }

    /// 写入/更新素材的 XMP 边车（合并已有属性，不丢失未知字段）。
    @discardableResult
    public static func write(for assets: [Asset], fileManager: FileManager = .default) throws -> [URL] {
        var written: [URL] = []
        for asset in assets {
            written.append(try write(XMPSidecarFields(asset: asset),
                                     forAssetAt: asset.path,
                                     fileManager: fileManager))
        }
        return written
    }

    @discardableResult
    public static func write(
        _ fields: XMPSidecarFields,
        forAssetAt path: String,
        fileManager: FileManager = .default,
        now: Date = Date()
    ) throws -> URL {
        try write(fields, forMediaURL: URL(fileURLWithPath: path), fileManager: fileManager, now: now)
    }

    @discardableResult
    public static func write(
        _ fields: XMPSidecarFields,
        forMediaURL mediaURL: URL,
        fileManager: FileManager = .default,
        now: Date = Date()
    ) throws -> URL {
        let url = sidecarURL(forMediaAt: mediaURL, fileManager: fileManager)
        let existing = try? Data(contentsOf: url)
        let content = buildXMP(fields, existing: existing, now: now)
        guard let data = content.data(using: .utf8) else { throw XMPError.cannotEncode }
        do {
            try fileManager.createDirectory(at: url.deletingLastPathComponent(),
                                            withIntermediateDirectories: true)
            try data.write(to: url, options: .atomic)
        } catch {
            throw XMPError.writeFailed(error.localizedDescription)
        }
        return url
    }

    // MARK: 构建 / 合并

    /// 我们管理的 XMP 属性（新值覆盖旧值）。
    static let managedPropertyNames: Set<String> = [
        "xmp:Rating", "xmp:Label", "xmp:MetadataDate", "xmp:ModifyDate",
        "dc:title", "dc:description", "dc:creator", "dc:subject",
        "photoshop:City", "photoshop:State", "photoshop:Country",
        "exif:GPSLatitude", "exif:GPSLongitude",
    ]

    /// 旧边车里以“属性形式”书写的管理字段（例如旧版 packet 的 `xmp:Rating="4"`）在合并时移除，
    /// 统一改写成元素形式，避免同名属性出现两份。
    static let managedAttributeNames: Set<String> = [
        "xmp:Rating", "xmp:Label", "xmp:MetadataDate", "xmp:ModifyDate",
        "dc:title", "dc:description", "dc:creator", "dc:subject",
        "photoshop:City", "photoshop:State", "photoshop:Country",
        "exif:GPSLatitude", "exif:GPSLongitude",
    ]

    static let canonicalNamespaces: [(String, String)] = [
        ("dc", "http://purl.org/dc/elements/1.1/"),
        ("xmp", "http://ns.adobe.com/xap/1.0/"),
        ("photoshop", "http://ns.adobe.com/photoshop/1.0/"),
        ("exif", "http://ns.adobe.com/exif/1.0/"),
    ]

    /// 生成完整的 XMP 文本；`existing` 非空时执行 rdf:Description 级别的属性合并。
    public static func buildXMP(_ fields: XMPSidecarFields, existing: Data?, now: Date = Date()) -> String {
        let existingText = existing.flatMap { String(data: $0, encoding: .utf8) }
        let parsed = existingText.flatMap(parseDescription)
        let timestamp = timestampText(now)

        var properties: [(name: String, raw: String)] = []
        var emitted = Set<String>()

        func add(_ name: String, _ raw: String) {
            properties.append((name, raw))
            emitted.insert(name)
        }

        if let rating = fields.rating {
            add("xmp:Rating", "<xmp:Rating>\(min(max(rating, 0), 5))</xmp:Rating>")
        }
        if let label = normalizedLabel(fields.colorLabel) {
            add("xmp:Label", "<xmp:Label>\(xmlEscape(label))</xmp:Label>")
        }
        if let title = nonEmpty(fields.title) {
            add("dc:title", "<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">\(xmlEscape(title))</rdf:li></rdf:Alt></dc:title>")
        }
        if let caption = nonEmpty(fields.caption) {
            add("dc:description", "<dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">\(xmlEscape(caption))</rdf:li></rdf:Alt></dc:description>")
        }
        if let creator = nonEmpty(fields.creator) {
            add("dc:creator", "<dc:creator><rdf:Seq><rdf:li>\(xmlEscape(creator))</rdf:li></rdf:Seq></dc:creator>")
        }
        if let keywords = fields.keywords {
            let cleaned = deduplicatedKeywords(keywords)
            if !cleaned.isEmpty {
                let items = cleaned.map { "    <rdf:li>\(xmlEscape($0))</rdf:li>" }.joined(separator: "\n")
                add("dc:subject", "<dc:subject><rdf:Bag>\n\(items)\n   </rdf:Bag></dc:subject>")
            }
        }
        if let latitude = fields.latitude, let longitude = fields.longitude,
           abs(latitude) <= 90, abs(longitude) <= 180 {
            add("exif:GPSLatitude", "<exif:GPSLatitude>\(XMPCoordinate.formatDMS(latitude, positive: "N", negative: "S"))</exif:GPSLatitude>")
            add("exif:GPSLongitude", "<exif:GPSLongitude>\(XMPCoordinate.formatDMS(longitude, positive: "E", negative: "W"))</exif:GPSLongitude>")
        }
        if let city = nonEmpty(fields.city) {
            add("photoshop:City", "<photoshop:City>\(xmlEscape(city))</photoshop:City>")
        }
        if let province = nonEmpty(fields.province) {
            add("photoshop:State", "<photoshop:State>\(xmlEscape(province))</photoshop:State>")
        }
        if let country = nonEmpty(fields.country) {
            add("photoshop:Country", "<photoshop:Country>\(xmlEscape(country))</photoshop:Country>")
        }
        add("xmp:MetadataDate", "<xmp:MetadataDate>\(timestamp)</xmp:MetadataDate>")
        add("xmp:ModifyDate", "<xmp:ModifyDate>\(timestamp)</xmp:ModifyDate>")

        // 合并：保留所有非管理属性；管理字段只有在“语义是保留”时才继续沿用旧值。
        if let parsed {
            for property in parsed.properties {
                if managedPropertyNames.contains(property.name) {
                    guard !emitted.contains(property.name) else { continue }
                    if property.name == "dc:creator" || property.name == "dc:subject" {
                        properties.append(property)
                    }
                    continue
                }
                properties.append(property)
            }
        }

        var attributeLines: [String] = []
        let about = parsed?.about ?? ""
        attributeLines.append("rdf:about=\"\(xmlEscape(about))\"")
        for (prefix, uri) in canonicalNamespaces {
            attributeLines.append("xmlns:\(prefix)=\"\(uri)\"")
        }
        // 保留未知命名空间声明（例如 crs / stj / xmpMM），否则合并后的未知属性会变成非法 XML。
        if let parsed {
            let canonicalPrefixes = Set(canonicalNamespaces.map(\.0))
            for declaration in parsed.namespaceDeclarations where !canonicalPrefixes.contains(declaration.name) {
                attributeLines.append("xmlns:\(declaration.name)=\"\(xmlEscape(declaration.value))\"")
            }
            for attribute in parsed.otherAttributes {
                attributeLines.append("\(attribute.name)=\"\(xmlEscape(attribute.value))\"")
            }
        }

        let attributesText = attributeLines
            .map { "    " + $0 }
            .joined(separator: "\n")
        let propertiesText = properties
            .map { "   " + $0.raw }
            .joined(separator: "\n")

        return """
        <?xpacket begin="\u{FEFF}" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="STJ Media Viewer">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description
        \(attributesText)>
        \(propertiesText)
          </rdf:Description>
         </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """
    }

    // MARK: 已有边车解析（只解析第一个 rdf:Description）

    struct ParsedDescription {
        var about: String?
        var namespaceDeclarations: [(name: String, value: String)] = []
        var otherAttributes: [(name: String, value: String)] = []
        var properties: [(name: String, raw: String)] = []
    }

    static func parseDescription(_ text: String) -> ParsedDescription? {
        guard let openRange = text.range(of: "<rdf:Description") else { return nil }
        let end = text.endIndex

        // 找到起始标签的 `>`（跳过引号里的字符）。
        var index = openRange.upperBound
        var quote: Character?
        var tagEnd: String.Index?
        var selfClosing = false
        while index < end {
            let character = text[index]
            if let activeQuote = quote {
                if character == activeQuote { quote = nil }
            } else if character == "\"" || character == "'" {
                quote = character
            } else if character == ">" {
                tagEnd = index
                selfClosing = text[text.index(before: index)] == "/"
                break
            }
            index = text.index(after: index)
        }
        guard let tagEnd else { return nil }

        var result = ParsedDescription()
        let attributes = parseAttributes(String(text[openRange.upperBound..<tagEnd]))
        for attribute in attributes {
            if attribute.name == "rdf:about" {
                result.about = attribute.value
            } else if attribute.name.hasPrefix("xmlns:") {
                let prefix = String(attribute.name.dropFirst("xmlns:".count))
                result.namespaceDeclarations.append((prefix, attribute.value))
            } else if managedAttributeNames.contains(attribute.name) {
                continue
            } else {
                result.otherAttributes.append(attribute)
            }
        }
        if selfClosing { return result }

        let contentStart = text.index(after: tagEnd)
        guard let closeRange = text.range(of: "</rdf:Description>", range: contentStart..<end) else {
            return result
        }
        result.properties = splitTopLevelElements(String(text[contentStart..<closeRange.lowerBound]))
        return result
    }

    static func parseAttributes(_ source: String) -> [(name: String, value: String)] {
        var result: [(String, String)] = []
        var index = source.startIndex
        let end = source.endIndex
        func isSpace(_ character: Character) -> Bool {
            character == " " || character == "\t" || character == "\n" || character == "\r"
        }
        while index < end {
            while index < end, isSpace(source[index]) { index = source.index(after: index) }
            guard index < end else { break }
            var name = ""
            while index < end, !isSpace(source[index]), source[index] != "=", source[index] != ">" {
                name.append(source[index])
                index = source.index(after: index)
            }
            while index < end, isSpace(source[index]) { index = source.index(after: index) }
            guard index < end, source[index] == "=" else {
                if index < end, source[index] == ">" { index = source.index(after: index) }
                continue
            }
            index = source.index(after: index)
            while index < end, isSpace(source[index]) { index = source.index(after: index) }
            guard index < end, source[index] == "\"" || source[index] == "'" else { continue }
            let quoteCharacter = source[index]
            index = source.index(after: index)
            var value = ""
            while index < end, source[index] != quoteCharacter {
                value.append(source[index])
                index = source.index(after: index)
            }
            if index < end { index = source.index(after: index) }
            if !name.isEmpty { result.append((name, value)) }
        }
        return result
    }

    /// 把 rdf:Description 的内容拆成顶层属性元素（含嵌套结构），保留原始 XML 文本。
    static func splitTopLevelElements(_ content: String) -> [(name: String, raw: String)] {
        var result: [(String, String)] = []
        var index = content.startIndex
        let end = content.endIndex
        while index < end {
            guard content[index] == "<" else {
                index = content.index(after: index)
                continue
            }
            let rest = content[index...]
            if rest.hasPrefix("<!--") {
                guard let range = content.range(of: "-->", range: index..<end) else { break }
                index = range.upperBound
                continue
            }
            if rest.hasPrefix("<![CDATA[") {
                guard let range = content.range(of: "]]>", range: index..<end) else { break }
                index = range.upperBound
                continue
            }
            if rest.hasPrefix("<?") {
                guard let range = content.range(of: "?>", range: index..<end) else { break }
                index = range.upperBound
                continue
            }
            if rest.hasPrefix("</") {
                guard let range = content.range(of: ">", range: index..<end) else { break }
                index = range.upperBound
                continue
            }
            guard let element = scanElement(content, from: index) else { break }
            result.append((element.name, element.raw))
            index = element.end
        }
        return result
    }

    static func scanElement(
        _ text: String,
        from start: String.Index
    ) -> (name: String, raw: String, end: String.Index)? {
        let end = text.endIndex
        var index = text.index(after: start)
        var name = ""
        while index < end, isElementNameCharacter(text[index]) {
            name.append(text[index])
            index = text.index(after: index)
        }
        guard !name.isEmpty else { return nil }

        guard let startTag = scanTag(text, from: start) else { return nil }
        let tagEnd = startTag.end
        var cursor = text.index(after: tagEnd)
        if startTag.selfClosing {
            return (name, String(text[start..<cursor]), cursor)
        }

        var depth = 1
        while cursor < end {
            guard let next = text[cursor...].firstIndex(of: "<") else { return nil }
            cursor = next
            let rest = text[cursor...]
            if rest.hasPrefix("<!--") {
                guard let range = text.range(of: "-->", range: cursor..<end) else { return nil }
                cursor = range.upperBound
                continue
            }
            if rest.hasPrefix("<![CDATA[") {
                guard let range = text.range(of: "]]>", range: cursor..<end) else { return nil }
                cursor = range.upperBound
                continue
            }
            if rest.hasPrefix("<?") {
                guard let range = text.range(of: "?>", range: cursor..<end) else { return nil }
                cursor = range.upperBound
                continue
            }
            if rest.hasPrefix("</") {
                guard let tag = scanTag(text, from: cursor) else { return nil }
                depth -= 1
                cursor = text.index(after: tag.end)
                if depth == 0 { return (name, String(text[start..<cursor]), cursor) }
                continue
            }
            guard let tag = scanTag(text, from: cursor) else { return nil }
            if !tag.selfClosing { depth += 1 }
            cursor = text.index(after: tag.end)
        }
        return nil
    }

    /// 扫描一个标签直到 `>`，返回 `>` 的位置与是否自闭合。
    static func scanTag(_ text: String, from start: String.Index) -> (end: String.Index, selfClosing: Bool)? {
        let end = text.endIndex
        var index = start
        var quote: Character?
        var previous: Character?
        while index < end {
            let character = text[index]
            if let activeQuote = quote {
                if character == activeQuote { quote = nil }
            } else if character == "\"" || character == "'" {
                quote = character
            } else if character == ">" {
                return (index, previous == "/")
            }
            previous = character
            index = text.index(after: index)
        }
        return nil
    }

    private static func isElementNameCharacter(_ character: Character) -> Bool {
        character.isLetter || character.isNumber
            || character == ":" || character == "_" || character == "-" || character == "."
    }

    private static func nonEmpty(_ value: String?) -> String? {
        guard let trimmed = value?.trimmingCharacters(in: .whitespacesAndNewlines), !trimmed.isEmpty else {
            return nil
        }
        return trimmed
    }

    private static func normalizedLabel(_ value: String?) -> String? {
        guard let label = nonEmpty(value), label.lowercased() != "none" else { return nil }
        return label
    }

    private static func deduplicatedKeywords(_ keywords: [String]) -> [String] {
        var seen = Set<String>()
        var result: [String] = []
        for keyword in keywords {
            let trimmed = keyword.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else { continue }
            let key = trimmed.lowercased()
            guard !seen.contains(key) else { continue }
            seen.insert(key)
            result.append(trimmed)
        }
        return result
    }

    private static func timestampText(_ date: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = .current
        formatter.dateFormat = "yyyy-MM-dd'T'HH:mm:ssXXXXX"
        return formatter.string(from: date)
    }

    static func xmlEscape(_ value: String) -> String {
        value
            .replacingOccurrences(of: "&", with: "&amp;")
            .replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;")
            .replacingOccurrences(of: "\"", with: "&quot;")
            .replacingOccurrences(of: "'", with: "&apos;")
    }
}