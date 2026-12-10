import Foundation

// MARK: - 错误

public enum VisualSearchError: LocalizedError {
    case featurePrintUnavailable(String)
    case imageDecodeFailed(String)
    case textSearchUnavailable(String)
    case indexUnavailable(String)
    case indexingInProgress

    public var errorDescription: String? {
        switch self {
        case .featurePrintUnavailable(let message):
            return "系统图像特征提取失败：\(message)"
        case .imageDecodeFailed(let name):
            return "无法解码图片：\(name)"
        case .textSearchUnavailable(let reason):
            return "文字搜图不可用：\(reason)"
        case .indexUnavailable(let message):
            return "画面索引不可用：\(message)"
        case .indexingInProgress:
            return "索引正在进行中"
        }
    }
}

// MARK: - 向量运算

/// 画面特征向量的基础运算。索引与查询共用，纯 Swift 实现，便于单元测试。
public enum VectorMath {
    /// L2 归一化；零向量原样返回，避免除零。
    public static func normalized(_ values: [Float]) -> [Float] {
        guard !values.isEmpty else { return [] }
        var sum: Double = 0
        for value in values {
            sum += Double(value) * Double(value)
        }
        let magnitude = sqrt(sum)
        guard magnitude > 1e-12 else { return values }
        let inverse = Float(1.0 / magnitude)
        return values.map { $0 * inverse }
    }

    public static func magnitude(_ values: [Float]) -> Float {
        var sum: Double = 0
        for value in values {
            sum += Double(value) * Double(value)
        }
        return Float(sqrt(sum))
    }

    /// 点积；维度不一致时返回 0（不同模型/不同维度的向量不应参与比较）。
    public static func dot(_ lhs: [Float], _ rhs: [Float]) -> Float {
        guard lhs.count == rhs.count, !lhs.isEmpty else { return 0 }
        var sum: Float = 0
        lhs.withUnsafeBufferPointer { a in
            rhs.withUnsafeBufferPointer { b in
                for index in 0..<a.count {
                    sum += a[index] * b[index]
                }
            }
        }
        return sum
    }

    /// 余弦相似度。两个向量都按归一化存储时等价于点积，这里仍做完整计算以兼容未归一化的输入。
    public static func cosine(_ lhs: [Float], _ rhs: [Float]) -> Float {
        guard lhs.count == rhs.count, !lhs.isEmpty else { return 0 }
        var dotSum: Double = 0
        var leftSquared: Double = 0
        var rightSquared: Double = 0
        for index in 0..<lhs.count {
            let left = Double(lhs[index])
            let right = Double(rhs[index])
            dotSum += left * right
            leftSquared += left * left
            rightSquared += right * right
        }
        let denominator = sqrt(leftSquared) * sqrt(rightSquared)
        guard denominator > 1e-12 else { return 0 }
        return Float(dotSum / denominator)
    }

    /// 把 float32 小端序列编码成 BLOB（与 Windows 版 `ClipEmbeddingStore` 的格式一致）。
    public static func encode(_ values: [Float]) -> Data {
        var data = Data(capacity: values.count * 4)
        for value in values {
            var bits = value.bitPattern.littleEndian
            withUnsafeBytes(of: &bits) { data.append(contentsOf: $0) }
        }
        return data
    }

    /// 解码 BLOB；长度不足或不是 4 字节对齐时返回 nil。
    public static func decode(_ data: Data, dimension: Int) -> [Float]? {
        guard dimension > 0, data.count >= dimension * 4 else { return nil }
        var values = [Float](repeating: 0, count: dimension)
        let decoded = data.withUnsafeBytes { raw -> Bool in
            guard let base = raw.baseAddress else { return false }
            for index in 0..<dimension {
                let offset = index * 4
                var bits: UInt32 = 0
                withUnsafeMutableBytes(of: &bits) { destination in
                    destination.copyBytes(from: UnsafeRawBufferPointer(
                        start: base.advanced(by: offset), count: 4))
                }
                values[index] = Float(bitPattern: UInt32(littleEndian: bits))
            }
            return true
        }
        return decoded ? values : nil
    }

    /// 把内存中的 float 缓冲转成数组（不假设对齐）。
    public static func floats(from data: Data, count: Int) -> [Float] {
        guard count > 0, data.count >= count * 4 else { return [] }
        var values = [Float](repeating: 0, count: count)
        data.withUnsafeBytes { raw in
            guard let base = raw.baseAddress else { return }
            for index in 0..<count {
                var bits: UInt32 = 0
                withUnsafeMutableBytes(of: &bits) { destination in
                    destination.copyBytes(from: UnsafeRawBufferPointer(
                        start: base.advanced(by: index * 4), count: 4))
                }
                values[index] = Float(bitPattern: UInt32(littleEndian: bits))
            }
        }
        return values
    }
}

// MARK: - 相似度结果

public struct VisualSearchHit: Identifiable, Equatable, Sendable {
    public let assetID: String
    public let score: Float

    public var id: String { assetID }

    public init(assetID: String, score: Float) {
        self.assetID = assetID
        self.score = score
    }
}

public struct VisualSearchResult: Sendable {
    public let hits: [VisualSearchHit]
    /// 参与比较的候选向量数量（用于状态栏展示）。
    public let scanned: Int
    public let minScore: Float

    public init(hits: [VisualSearchHit], scanned: Int, minScore: Float) {
        self.hits = hits
        self.scanned = scanned
        self.minScore = minScore
    }
}

/// 相似度排序：分数降序，同分按 assetID 升序，保证结果稳定可测。
public enum VisualSearchRanking {
    public static let defaultLimit = 60
    public static let defaultMinScore: Float = 0.30

    public static func topK(query: [Float],
                            candidates: [(assetID: String, vector: [Float])],
                            limit: Int = defaultLimit,
                            minScore: Float = defaultMinScore,
                            excluding: Set<String> = []) -> [VisualSearchHit] {
        guard !query.isEmpty, limit > 0 else { return [] }
        let normalizedQuery = VectorMath.normalized(query)
        var scored: [VisualSearchHit] = []
        scored.reserveCapacity(min(candidates.count, 256))
        for candidate in candidates {
            if excluding.contains(candidate.assetID) { continue }
            guard candidate.vector.count == query.count else { continue }
            let score = VectorMath.dot(normalizedQuery,
                                       VectorMath.normalized(candidate.vector))
            guard score >= minScore else { continue }
            scored.append(VisualSearchHit(assetID: candidate.assetID, score: score))
        }
        scored.sort { lhs, rhs in
            if lhs.score == rhs.score { return lhs.assetID < rhs.assetID }
            return lhs.score > rhs.score
        }
        if scored.count > limit {
            scored.removeLast(scored.count - limit)
        }
        return scored
    }
}