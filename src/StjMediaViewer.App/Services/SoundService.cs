using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Windows.Media.Core;
using Windows.Media.Playback;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Services;

/// <summary>一条音效（音频文件 + 波形缩略图缓存 + 时长）。</summary>
public sealed record SoundItem(string FullPath, string FileName, double DurationSeconds, string? WaveformPath)
{
    public string DurationText => DurationSeconds <= 0 ? "" : TimeSpan.FromSeconds(DurationSeconds).ToString(@"m\:ss");
}

/// <summary>
/// 音效库服务：扫描音频文件、用 ffmpeg 生成波形 PNG（磁盘缓存）、用 MediaPlayer 试听。
/// </summary>
public static class SoundService
{
    public static readonly string[] AudioExtensions =
    {
        ".wav", ".mp3", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".aiff", ".aif", ".wma", ".caf",
    };

    private static readonly MediaPlayer Player = new();
    private static string? _playingPath;

    public static string CacheDir
    {
        get
        {
            var dir = Path.Combine(AppServices.Settings.AppDataDirectory, "Cache", "waveforms");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static bool IsAudio(string path) =>
        AudioExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static string? FfmpegPath
    {
        get
        {
            foreach (var candidate in new[]
            {
                AppServices.Settings.Current.FfmpegPath,
                Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe"),
                Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "bin", "ffmpeg.exe"),
            })
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate)) return candidate;
            }
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var exe = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(exe)) return exe;
            }
            return null;
        }
    }

    public static async Task<IReadOnlyList<SoundItem>> ScanAsync(
        IEnumerable<string> folders, CancellationToken ct = default)
    {
        var result = new List<SoundItem>();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories); }
            catch (Exception ex) { Log.Warn("音效目录枚举失败", ex); continue; }

            foreach (var path in files.Where(IsAudio))
            {
                ct.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                var duration = await ProbeDurationAsync(path, ct);
                var wave = await TryGetWaveformAsync(path, info, ct);
                result.Add(new SoundItem(path, info.Name, duration, wave));
            }
        }
        return result
            .OrderBy(i => i.FileName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static void Play(string path)
    {
        try
        {
            if (string.Equals(_playingPath, path, StringComparison.OrdinalIgnoreCase))
            {
                Stop();
                return;
            }
            Player.Source = MediaSource.CreateFromUri(new Uri(path));
            Player.Play();
            _playingPath = path;
        }
        catch (Exception ex) { Log.Warn("音效播放失败", ex); }
    }

    public static void Stop()
    {
        try { Player.Pause(); Player.Source = null; } catch { }
        _playingPath = null;
    }

    public static string? PlayingPath => _playingPath;

    /// <summary>ffmpeg 生成波形 PNG；缓存键 = 路径+大小+时间。</summary>
    private static async Task<string?> TryGetWaveformAsync(string path, FileInfo info, CancellationToken ct)
    {
        var ffmpeg = FfmpegPath;
        if (ffmpeg is null) return null;
        var key = Hash($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}");
        var png = Path.Combine(CacheDir, key + ".png");
        if (File.Exists(png) && new FileInfo(png).Length > 0) return png;

        try
        {
            var psi = new ProcessStartInfo(ffmpeg)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            foreach (var a in new[]
            {
                "-y", "-v", "error", "-i", path,
                "-filter_complex", "aformat=channel_layouts=mono,showwavespic=s=800x120:colors=0x8AB4F8",
                "-frames:v", "1", png,
            }) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try { await proc.WaitForExitAsync(linked.Token); }
            catch (OperationCanceledException) { try { proc.Kill(true); } catch { } return null; }

            if (proc.ExitCode == 0 && File.Exists(png) && new FileInfo(png).Length > 0) return png;
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn("生成音效波形失败", ex);
            return null;
        }
    }

    private static async Task<double> ProbeDurationAsync(string path, CancellationToken ct)
    {
        var ffmpeg = FfmpegPath;
        if (ffmpeg is null) return 0;
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        if (!File.Exists(probe))
        {
            // 没有 ffprobe 时用 ffmpeg 自己的输入信息解析 Duration（不解码，秒回）
            try
            {
                var psi2 = new ProcessStartInfo(ffmpeg)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                };
                psi2.ArgumentList.Add("-hide_banner");
                psi2.ArgumentList.Add("-i");
                psi2.ArgumentList.Add(path);
                using var p2 = Process.Start(psi2);
                if (p2 is null) return 0;
                var text2 = await p2.StandardError.ReadToEndAsync(ct);
                await p2.WaitForExitAsync(ct);
                var m = System.Text.RegularExpressions.Regex.Match(text2, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
                if (!m.Success) return 0;
                return int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 +
                       double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { return 0; }
        }
        try
        {
            var psi = new ProcessStartInfo(probe)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in new[]
            {
                "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path,
            }) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc is null) return 0;
            var text = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var sec) ? sec : 0;
        }
        catch { return 0; }
    }

    private static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes)[..20].ToLowerInvariant();
    }
}