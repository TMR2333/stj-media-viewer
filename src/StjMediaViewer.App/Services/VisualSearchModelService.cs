using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using StjMediaViewer.App.ViewModels;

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

    /// <summary>模型要求的最小文件大小，避免半截文件被当成"已下载"。</summary>
    private const long MinFileSize = 1024 * 64;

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

    private static bool FileExistsAndSized(string relative)
    {
        try
        {
            var path = Path.Combine(ModelDirectory, relative);
            return File.Exists(path) && new FileInfo(path).Length >= MinFileSize;
        }
        catch { return false; }
    }

    /// <summary>下载（或续传）缺失的模型文件；镜像失败会提示切换。</summary>
    public static async Task DownloadAsync(
        VisualSearchMirror mirror,
        IProgress<(long received, long total, string file)>? progress,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ModelDirectory);
        long receivedTotal = 0;

        foreach (var relative in RequiredFiles)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(ModelDirectory, relative);
            if (FileExistsAndSized(relative)) continue;

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".part";
            long existing = File.Exists(temp) ? new FileInfo(temp).Length : 0;

            var url = new Uri(new Uri(mirror.BaseUrl), relative).ToString();
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("StjMediaViewer/1.0");
            if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Move(temp, target, overwrite: true);
                continue;
            }
            response.EnsureSuccessStatusCode();

            var append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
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
                    progress?.Report((receivedTotal + received, 0, Path.GetFileName(relative)));
                }
            }

            File.Move(temp, target, overwrite: true);
            receivedTotal += new FileInfo(target).Length;
            progress?.Report((receivedTotal, 0, Path.GetFileName(relative)));
        }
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
