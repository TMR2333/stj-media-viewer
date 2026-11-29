using System.Diagnostics;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Services;

/// <summary>内置素材格式转换（ffmpeg）：图片 / 音频 / 视频。</summary>
public static class MediaConvertService
{
    public static string[] FormatsFor(MediaKind kind) => kind switch
    {
        MediaKind.Image => new[] { "jpg", "png", "webp", "tiff", "bmp" },
        MediaKind.Audio => new[] { "wav", "mp3", "flac", "m4a", "ogg" },
        MediaKind.Video => new[] { "mp4", "mov", "mkv", "webm" },
        _ => Array.Empty<string>(),
    };

    public static async Task<(int Ok, int Failed, List<string> Errors)> ConvertAsync(
        IReadOnlyList<MediaAsset> assets,
        string targetFormat,
        string? outputFolder,
        IProgress<(int Done, int Total, string Current)>? progress = null,
        CancellationToken ct = default)
    {
        var errors = new List<string>();
        var ok = 0;
        var ffmpeg = SoundService.FfmpegPath;
        if (ffmpeg is null) return (0, assets.Count, new List<string> { "未找到 ffmpeg，无法转换" });

        var total = assets.Count;
        for (var i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            var asset = assets[i];
            progress?.Report((i, total, asset.FileName));
            try
            {
                if (string.IsNullOrWhiteSpace(asset.FullPath) || !File.Exists(asset.FullPath))
                {
                    errors.Add($"{asset.FileName}：文件不存在");
                    continue;
                }
                var dir = outputFolder ?? Path.GetDirectoryName(asset.FullPath)!;
                Directory.CreateDirectory(dir);
                var stem = Path.GetFileNameWithoutExtension(asset.FileName);
                var ext = targetFormat.TrimStart('.').ToLowerInvariant();
                var dest = Path.Combine(dir, $"{stem}_converted.{ext}");
                for (var n = 2; File.Exists(dest); n++) dest = Path.Combine(dir, $"{stem}_converted({n}).{ext}");

                if (await RunFfmpegAsync(ffmpeg, asset, dest, ct)) ok++;
                else errors.Add($"{asset.FileName}：转换失败（查看日志）");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add($"{asset.FileName}：{ex.Message}"); }
        }
        progress?.Report((total, total, "完成"));
        return (ok, errors.Count, errors);
    }

    private static async Task<bool> RunFfmpegAsync(string ffmpeg, MediaAsset asset, string dest, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(asset.FullPath);

        switch (asset.Kind)
        {
            case MediaKind.Image:
                psi.ArgumentList.Add("-frames:v");
                psi.ArgumentList.Add("1");
                break;
            case MediaKind.Audio:
                psi.ArgumentList.Add("-vn");
                break;
            case MediaKind.Video:
                psi.ArgumentList.Add("-c:v");
                psi.ArgumentList.Add("libx264");
                psi.ArgumentList.Add("-preset");
                psi.ArgumentList.Add("veryfast");
                psi.ArgumentList.Add("-crf");
                psi.ArgumentList.Add("20");
                psi.ArgumentList.Add("-c:a");
                psi.ArgumentList.Add("aac");
                psi.ArgumentList.Add("-b:a");
                psi.ArgumentList.Add("192k");
                break;
        }
        psi.ArgumentList.Add(dest);

        using var proc = Process.Start(psi);
        if (proc is null) return false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            var err = await proc.StandardError.ReadToEndAsync(linked.Token);
            await proc.WaitForExitAsync(linked.Token);
            if (proc.ExitCode != 0 && !string.IsNullOrWhiteSpace(err))
                Log.Warn($"ffmpeg 转换失败：{Path.GetFileName(asset.FullPath)} → {err.Split('\n')[0]}");
            return proc.ExitCode == 0 && File.Exists(dest);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(true); } catch { }
            return false;
        }
    }
}