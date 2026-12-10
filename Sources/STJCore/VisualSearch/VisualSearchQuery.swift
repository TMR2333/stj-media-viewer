import Foundation

/// 查询层：把查询向量与索引中的向量做余弦排序。
public enum VisualSearchQuery {
    public static func search(query: [Float],
                              store: VisualSearchEmbeddingStore,
                              model: String = VisualSearchEmbeddingStore.visionModel,
                              limit: Int = VisualSearchRanking.defaultLimit,
                              minScore: Float = VisualSearchRanking.defaultMinScore,
                              excluding: Set<String> = [],
                              restrictTo: Set<String>? = nil) throws -> VisualSearchResult {
        var candidates = try store.loadVectors(model: model, expectedDimension: query.count)
        // 只比较当前素材库范围内的向量；工作区里其它目录的索引不参与排序。
        if let restrictTo {
            candidates = candidates.filter { restrictTo.contains($0.assetID) }
        }
        let hits = VisualSearchRanking.topK(query: query,
                                            candidates: candidates,
                                            limit: limit,
                                            minScore: minScore,
                                            excluding: excluding)
        return VisualSearchResult(hits: hits, scanned: candidates.count, minScore: minScore)
    }

    /// 用文件直接查询（外部图片）。
    public static func search(imageURL: URL,
                              store: VisualSearchEmbeddingStore,
                              model: String = VisualSearchEmbeddingStore.visionModel,
                              limit: Int = VisualSearchRanking.defaultLimit,
                              minScore: Float = VisualSearchRanking.defaultMinScore,
                              excluding: Set<String> = [],
                              restrictTo: Set<String>? = nil) throws -> VisualSearchResult {
        let query = try VisionFeaturePrint.vector(forImageAt: imageURL)
        return try search(query: query, store: store, model: model, limit: limit,
                          minScore: minScore, excluding: excluding, restrictTo: restrictTo)
    }

    /// 索引里的向量维度（用于 UI 提示）；空索引返回 nil。
    public static func indexedDimension(store: VisualSearchEmbeddingStore,
                                        model: String = VisualSearchEmbeddingStore.visionModel) -> Int? {
        guard let first = try? store.loadVectors(model: model).first else { return nil }
        return first.vector.count
    }
}

// MARK: - 文字查询（CLIP 不可用时的词表）

/// 中文查询 → 英文 CLIP 提示词的词表映射。
///
/// 完整 CLIP 需要 ONNX Runtime 与模型文件；本机两者不可得（见 `VisualSearchAvailability`），
/// 因此文字搜图暂不可用。词表与翻译逻辑先交付并测试，等模型可用时可无缝接入。
public enum VisualSearchQueryTranslator {
    /// 词表：按最长匹配优先，例如「海边」优先于「海」、「雪山」优先于「山」。
    public static let vocabulary: [String: String] = [
        // 主体
        "小猫": "kitten", "猫": "cat", "小狗": "puppy", "狗": "dog",
        "人像": "portrait", "人物": "person", "男人": "man", "女人": "woman",
        "女孩": "girl", "男孩": "boy", "儿童": "child", "宝宝": "baby", "老人": "elderly",
        "人群": "crowd", "动物": "animal", "鸟": "bird", "鱼": "fish",
        // 风光
        "海边": "seaside", "海滩": "beach", "大海": "sea", "海洋": "ocean", "海": "sea",
        "雪山": "snow mountain", "高山": "mountain", "山脉": "mountains", "山": "mountain",
        "日落": "sunset", "日出": "sunrise", "天空": "sky", "云朵": "clouds", "云": "clouds",
        "森林": "forest", "树": "tree", "树木": "trees", "花": "flower", "花朵": "flowers",
        "草地": "grass", "雪": "snow", "雨": "rain", "雾": "fog", "水": "water",
        "河流": "river", "湖": "lake", "沙漠": "desert", "星空": "starry sky",
        "夜景": "night view", "夜晚": "night",
        // 城市与建筑
        "建筑物": "building", "建筑": "architecture", "城市": "city", "街道": "street",
        "桥梁": "bridge", "桥": "bridge", "塔": "tower", "教堂": "church", "寺庙": "temple",
        "室内": "indoor", "室外": "outdoor",
        // 食物与物品
        "美食": "food", "食物": "food", "水果": "fruit", "咖啡": "coffee",
        "蛋糕": "cake", "面包": "bread",
        "汽车": "car", "车": "car", "自行车": "bicycle", "火车": "train",
        "飞机": "airplane", "船": "boat",
        // 颜色与氛围
        "红色": "red", "橙色": "orange", "黄色": "yellow", "绿色": "green",
        "蓝色": "blue", "紫色": "purple", "粉色": "pink", "黑色": "black",
        "白色": "white", "灰色": "gray", "金色": "golden",
        "暖色": "warm tones", "冷色": "cool tones", "极简": "minimal", "复古": "vintage",
        "春天": "spring", "夏天": "summer", "秋天": "autumn", "冬天": "winter",
    ]

    /// 词表按长度降序，保证最长匹配。
    private static let orderedKeys: [String] = vocabulary.keys.sorted { lhs, rhs in
        if lhs.count == rhs.count { return lhs < rhs }
        return lhs.count > rhs.count
    }

    public static var wordCount: Int { vocabulary.count }

    /// 把中文描述翻译成英文提示词；词表外的字符（含标点、虚词）会被跳过，ASCII 原样保留。
    /// 例：「红色天空」→ "red sky"；「海边日落」→ "seaside sunset"；「一只猫」→ "cat"。
    public static func translate(_ text: String) -> String {
        let characters = Array(text)
        var index = 0
        var tokens: [String] = []
        while index < characters.count {
            let character = characters[index]
            // ASCII 单词整体保留（方便直接输入英文）。
            if character.isASCII {
                if character.isLetter || character.isNumber {
                    var word = ""
                    while index < characters.count, characters[index].isASCII,
                          characters[index].isLetter || characters[index].isNumber {
                        word.append(characters[index])
                        index += 1
                    }
                    tokens.append(word.lowercased())
                } else {
                    index += 1
                }
                continue
            }
            var matched = false
            for key in orderedKeys {
                let keyCharacters = Array(key)
                guard keyCharacters.count <= characters.count - index else { continue }
                if Array(characters[index..<(index + keyCharacters.count)]) == keyCharacters {
                    tokens.append(vocabulary[key] ?? key)
                    index += keyCharacters.count
                    matched = true
                    break
                }
            }
            if !matched {
                index += 1
            }
        }
        return tokens.joined(separator: " ")
    }
}

// MARK: - 能力探测

/// 文字→画面语义搜索（CLIP）的可用性。
///
/// 交付环境结论：没有 ONNX Runtime SDK / Swift 绑定，也没有 CLIP 模型文件；
/// `huggingface.co` 超时，`hf-mirror.com`、`modelscope.cn` 均被代理拦截，无法联网下载。
/// 因此文字搜索在模型层不可用，只做能力说明与词表准备，UI 不得伪造结果。
public enum VisualSearchAvailability {
    public static let textSearchModelName = "CLIP ViT-B/32（ONNX）"
    public static let isTextSearchAvailable = false

    public static let textSearchBlockedReason = """
    文字搜图需要 CLIP 模型（ONNX Runtime + 图像/文本编码器与词表）。\
    当前交付环境没有内置模型文件，也无法联网下载（Hugging Face 超时，镜像站被代理拦截）。\
    本版本使用 macOS 系统 Vision 图像特征，提供「以图搜图」；中文查询词表已就绪，待模型可用时启用。
    """
}