import CoreGraphics
import Foundation
import Vision

/// 系统 Vision 图像特征（以图搜图的后端）。
///
/// 完整 CLIP（文本→画面）需要 ONNX Runtime 与 CLIP 模型文件，当前交付环境两者都不可得，
/// 因此使用 macOS 系统自带的 `VNGenerateImageFeaturePrintRequest`：
/// - 无需下载模型，完全离线；
/// - 768 维 float 特征，L2 归一化后用余弦相似度检索；
/// - 仅支持“以图搜图”，不支持文字查询。
public enum VisionFeaturePrint {
    public static let modelIdentifier = VisualSearchEmbeddingStore.visionModel
    public static let expectedDimension = 768
    public static let displayName = "系统 Vision 图像特征"

    /// 当前平台是否可用。Vision 的 feature print 从 macOS 13 / iOS 16 起提供，
    /// 本包部署目标更高，理论上始终可用；保留判断方便未来降级。
    public static var isAvailable: Bool {
        if #available(macOS 13.0, iOS 16.0, *) { return true }
        return false
    }

    /// 从已经解码的图片提取归一化特征向量。
    public static func vector(for image: CGImage) throws -> [Float] {
        guard isAvailable else {
            throw VisualSearchError.featurePrintUnavailable("当前系统版本不支持 VNGenerateImageFeaturePrintRequest")
        }
        let request = VNGenerateImageFeaturePrintRequest()
        // 与缩略图/查询图的构图保持一致：居中裁切，不拉伸。
        request.imageCropAndScaleOption = .centerCrop
        let handler = VNImageRequestHandler(cgImage: image, options: [:])
        do {
            try handler.perform([request])
        } catch {
            throw VisualSearchError.featurePrintUnavailable(error.localizedDescription)
        }
        guard let observation = request.results?.first as? VNFeaturePrintObservation else {
            throw VisualSearchError.featurePrintUnavailable("Vision 没有返回特征结果")
        }
        let dimension = observation.elementCount
        guard dimension > 0 else {
            throw VisualSearchError.featurePrintUnavailable("特征维度为 0")
        }
        let values = VectorMath.floats(from: observation.data, count: dimension)
        guard !values.isEmpty else {
            throw VisualSearchError.featurePrintUnavailable("特征数据为空")
        }
        return VectorMath.normalized(values)
    }

    /// 解码文件并提取特征；解码失败时抛出可读错误。
    public static func vector(forImageAt url: URL, maxPixelSize: Int = 1024) throws -> [Float] {
        guard let image = ImageCodecs.decode(at: url, maxPixelSize: maxPixelSize) else {
            throw VisualSearchError.imageDecodeFailed(url.lastPathComponent)
        }
        return try vector(for: image)
    }

    /// 素材缩略图 → 特征。索引队列与“用所选图片搜索”共用。
    public static func vector(for asset: Asset, targetSize: CGFloat = 512) async -> [Float]? {
        guard let thumbnail = await ThumbnailStore.shared.image(for: asset, targetSize: targetSize) else {
            return nil
        }
        return try? vector(for: thumbnail.image)
    }
}