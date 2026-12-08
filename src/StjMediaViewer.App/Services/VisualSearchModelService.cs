using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Services;

/// <summary>画面搜索模型的可选下载镜像。</summary>
public sealed record VisualSearchMirror(string Name, string BaseUrl);

/// <summary>
/// 本地画面搜索（CLIP）模型管理：模型文件放在 LocalAppData 下，支持多镜像下载、断点续传、
/// 校验与删除。推理部分后续接入，这里先把"下载/管理"做扎实。
/// </summary>
public static class VisualSearchModelService
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>每个文件的"算作完成"的最小字节数：小 JSON 只有几百字节，不能用统一门槛。</summary>
    private static readonly Dictionary<string, long> MinFileSizes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["config.json"] = 64,
        ["preprocessor_config.json"] = 64,
        ["merges.txt"] = 1_000,
        ["vocab.json"] = 1_000,
        ["tokenizer.json"] = 1_000,
        ["onnx/vision_model_quantized.onnx"] = 10 * 1024 * 1024,
        ["onnx/text_model_quantized.onnx"] = 10 * 1024 * 1024,
    };

    private const long DefaultMinFileSize = 1024;

    public static string ModelDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StjMediaViewer", "models", "clip-vit-base-patch32");

    /// <summary>ONNX + tokenizer 必需文件（相对模型目录）。</summary>
    public static readonly string[] RequiredFiles =
    {
        "onnx/vision_model_quantized.onnx",
        "onnx/text_model_quantized.onnx",
        "vocab.json",
        "merges.txt",
        "tokenizer.json",
        "config.json",
        "preprocessor_config.json",
    };

    public static readonly VisualSearchMirror[] Mirrors =
    {
        new("HuggingFace 官方", "https://huggingface.co/Xenova/clip-vit-base-patch32/resolve/main/"),
        new("HF 镜像 hf-mirror（国内推荐）", "https://hf-mirror.com/Xenova/clip-vit-base-patch32/resolve/main/"),
        new("ModelScope 魔搭", "https://modelscope.cn/models/AI-ModelScope/clip-vit-base-patch32/resolve/master/"),
    };

    public static bool IsReady => RequiredFiles.All(FileExistsAndSized);

    public static long TotalBytes
    {
        get
        {
            try
            {
                return RequiredFiles.Sum(f =>
                {
                    var p = Path.Combine(ModelDirectory, f);
                    return File.Exists(p) ? new FileInfo(p).Length : 0;
                });
            }
            catch { return 0; }
        }
    }

    public static int ReadyFileCount => RequiredFiles.Count(FileExistsAndSized);

    /// <summary>还缺哪些文件（给界面提示用）。</summary>
    public static IReadOnlyList<string> MissingFiles => RequiredFiles.Where(f => !FileExistsAndSized(f)).ToList();

    private static bool FileExistsAndSized(string relative)
    {
        try
        {
            var path = Path.Combine(ModelDirectory, relative);
            var min = MinFileSizes.TryGetValue(relative, out var m) ? m : DefaultMinFileSize;
            return File.Exists(path) && new FileInfo(path).Length >= min;
        }
        catch { return false; }
    }

    /// <summary>下载（或续传）缺失的模型文件；失败自动换镜像重试。</summary>
    public static async Task DownloadAsync(
        VisualSearchMirror preferredMirror,
        IProgress<(long received, long total, string file)>? progress,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ModelDirectory);

        var missing = RequiredFiles.Where(f => !FileExistsAndSized(f)).ToList();
        if (missing.Count == 0) return;

        // 先 HEAD 一次拿到总大小，进度条才有百分比；拿不到就按未知处理
        long totalBytes = 0;
        foreach (var relative in missing)
        {
            try
            {
                var size = await GetContentLengthAsync(new Uri(new Uri(preferredMirror.BaseUrl), relative).ToString(), ct);
                if (size > 0) totalBytes += size;
            }
            catch { }
        }

        long receivedTotal = 0;
        var mirrors = new[] { preferredMirror }
            .Concat(Mirrors.Where(m => !ReferenceEquals(m, preferredMirror)))
            .ToArray();

        for (var index = 0; index < missing.Count; index++)
        {
            var relative = missing[index];
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(ModelDirectory, relative);
            if (FileExistsAndSized(relative)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            var done = false;
            Exception? lastError = null;
            for (var attempt = 0; attempt < 6 && !done; attempt++)
            {
                var mirror = mirrors[attempt % mirrors.Length];
                var temp = target + ".part";
                long existing = File.Exists(temp) ? new FileInfo(temp).Length : 0;
                try
                {
                    var url = new Uri(new Uri(mirror.BaseUrl), relative).ToString();
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.UserAgent.ParseAdd("StjMediaViewer/1.0");
                    if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);

                    using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        File.Move(temp, target, overwrite: true);
                        done = true;
                        break;
                    }
                    response.EnsureSuccessStatusCode();

                    var append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                    long contentLength = response.Content.Headers.ContentLength ?? 0;
                    await using (var input = await response.Content.ReadAsStreamAsync(ct))
                    await using (var output = new FileStream(temp, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        var buffer = new byte[81920];
                        long received = append ? existing : 0;
                        int read;
                        while ((read = await input.ReadAsync(buffer, ct)) > 0)
                        {
                            await output.WriteAsync(buffer.AsMemory(0, read), ct);
                            received += read;
                            progress?.Report((receivedTotal + received, totalBytes, Path.GetFileName(relative)));
                        }
                    }

                    // 校验：有 Content-Length 时必须收够，否则当失败重试（换镜像）
                    var actual = new FileInfo(temp).Length;
                    if (contentLength > 0 && append && actual != existing + contentLength)
                        throw new IOException($"文件不完整：{actual} / {existing + contentLength}");
                    if (contentLength > 0 && !append && actual != contentLength)
                        throw new IOException($"文件不完整：{actual} / {contentLength}");

                    File.Move(temp, target, overwrite: true);
                    receivedTotal += actual;
                    done = true;
                    progress?.Report((receivedTotal, totalBytes, Path.GetFileName(relative)));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    lastError = ex;
                    Log.Warn($"[visual-model] {mirror.Name} 下载 {relative} 失败（第 {attempt + 1} 次）", ex);
                }
            }

            if (!done)
                throw new IOException($"下载 {Path.GetFileName(relative)} 失败：{lastError?.Message}");
        }
    }

    private static async Task<long> GetContentLengthAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Head, url);
        req.Headers.UserAgent.ParseAdd("StjMediaViewer/1.0");
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        return res.Content.Headers.ContentLength ?? 0;
    }

    public static Task DeleteAsync()
    {
        try
        {
            if (Directory.Exists(ModelDirectory)) Directory.Delete(ModelDirectory, recursive: true);
        }
        catch (Exception ex)
        {
            AppEvents.SetError("删除模型失败：" + ex.Message);
        }
        return Task.CompletedTask;
    }

    public static void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(ModelDirectory);
            Process.Start(new ProcessStartInfo { FileName = ModelDirectory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppEvents.SetError("打开模型目录失败：" + ex.Message);
        }
    }

    public static string StatusText()
    {
        if (IsReady) return $"已就绪（{ReadyFileCount}/{RequiredFiles.Length} 个文件）";
        if (ReadyFileCount == 0) return "未下载";
        return $"不完整（{ReadyFileCount}/{RequiredFiles.Length}）";
    }
}
