using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Services.Clip;

/// <summary>
/// CLIP ViT-B/32 的 ONNX 推理封装（Xenova 导出的 vision_model / text_model）。
/// 输出 512 维向量并做 L2 归一化，之后用点积即余弦相似度。
/// </summary>
public sealed class ClipEmbedder : IDisposable
{
    public const int Dimension = 512;

    private readonly InferenceSession _vision;
    private readonly InferenceSession _text;
    private readonly string _visionInput;
    private readonly string _visionOutput;
    private readonly string _textInput;
    private readonly string _textOutput;
    private bool _disposed;

    private ClipEmbedder(InferenceSession vision, InferenceSession text,
        string visionInput, string visionOutput, string textInput, string textOutput)
    {
        _vision = vision;
        _text = text;
        _visionInput = visionInput;
        _visionOutput = visionOutput;
        _textInput = textInput;
        _textOutput = textOutput;
    }

    public static ClipEmbedder Load(string modelDirectory)
    {
        var onnxDir = Path.Combine(modelDirectory, "onnx");
        var visionPath = Path.Combine(onnxDir, "vision_model_quantized.onnx");
        var textPath = Path.Combine(onnxDir, "text_model_quantized.onnx");
        if (!File.Exists(visionPath) || !File.Exists(textPath))
            throw new FileNotFoundException("缺少 CLIP ONNX 模型文件", visionPath);

        var threads = Math.Max(1, Environment.ProcessorCount / 2);
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = threads,
            InterOpNumThreads = 1,
        };

        var vision = new InferenceSession(visionPath, options);
        var text = new InferenceSession(textPath, options);

        var vIn = vision.InputMetadata.Keys.First();
        var vOut = vision.OutputMetadata.Keys.First();
        var tIn = text.InputMetadata.Keys.First();
        var tOut = text.OutputMetadata.Keys.First();

        Log.Info($"CLIP 模型已加载：vision {vIn}→{vOut}，text {tIn}→{tOut}");
        return new ClipEmbedder(vision, text, vIn, vOut, tIn, tOut);
    }

    /// <summary>图片张量（3×224×224 归一化后的 CHW）→ 归一化向量。</summary>
    public float[] EmbedImage(float[] chw)
    {
        var tensor = new DenseTensor<float>(chw, new[] { 1, 3, ClipImagePreprocessor.Size, ClipImagePreprocessor.Size });
        using var results = _vision.Run(new[] { NamedOnnxValue.CreateFromTensor(_visionInput, tensor) });
        return Normalize(ReadFirstEmbedding(results));
    }

    /// <summary>77 长度的 token id → 归一化向量。</summary>
    public float[] EmbedText(long[] ids)
    {
        var tensor = new DenseTensor<long>(ids, new[] { 1, ids.Length });
        using var results = _text.Run(new[] { NamedOnnxValue.CreateFromTensor(_textInput, tensor) });
        return Normalize(ReadFirstEmbedding(results));
    }

    private float[] ReadFirstEmbedding(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results)
    {
        var first = results.First();
        var flat = first.AsEnumerable<float>().ToArray();
        if (flat.Length < Dimension)
            throw new InvalidOperationException($"CLIP 输出维度异常：{flat.Length}");
        if (flat.Length == Dimension) return flat;

        var vec = new float[Dimension];
        Array.Copy(flat, vec, Dimension);
        return vec;
    }

    private static float[] Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var v in vector) sum += v * v;
        var norm = Math.Sqrt(sum);
        if (norm <= 1e-8) return vector;
        var inv = (float)(1.0 / norm);
        for (var i = 0; i < vector.Length; i++) vector[i] *= inv;
        return vector;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _vision.Dispose(); } catch { /* 关闭时忽略 */ }
        try { _text.Dispose(); } catch { /* 关闭时忽略 */ }
    }
}
