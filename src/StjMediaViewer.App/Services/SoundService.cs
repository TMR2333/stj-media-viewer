using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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

    private static readonly object ScanCacheLock = new();
    private static Dictionary<string, SoundScanCacheEntry>? _scanCache;

    private sealed record SoundScanCacheEntry(
        long Length, long LastWriteUtcTicks, double DurationSeconds, string? WaveformPath);

    private static string ScanCacheFile =>
        Path.Combine(AppServices.Settings.AppDataDirectory, "Cache", "sound-scan-cache.json");

    private static Dictionary<string, SoundScanCacheEntry> EnsureScanCache()
    {
        lock (ScanCacheLock)
        {
            if (_scanCache is not null) return _scanCache;
            try
            {
                if (File.Exists(ScanCacheFile))
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, SoundScanCacheEntry>>(
                        File.ReadAllText(ScanCacheFile));
                    if (loaded is not null)
                        _scanCache = new Dictionary<string, SoundScanCacheEntry>(loaded, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex) { Log.Warn("读取音效扫描缓存失败", ex); }
            _scanCache ??= new Dictionary<string, SoundScanCacheEntry>(StringComparer.OrdinalIgnoreCase);
            return _scanCache;
        }
    }

    private static void SaveScanCache()
    {
        Dictionary<string, SoundScanCacheEntry> snapshot;
        lock (ScanCacheLock)
            snapshot = new Dictionary<string, SoundScanCacheEntry>(_scanCache ?? new(), StringComparer.OrdinalIgnoreCase);
        try
        {
            var file = ScanCacheFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot));
            File.Move(tmp, file, true);
        }
        catch (Exception ex) { Log.Warn("保存音效扫描缓存失败", ex); }
    }

    private static List<string> EnumerateAudioFiles(IEnumerable<string> folders, CancellationToken ct)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders.Where(Directory.Exists))
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!IsAudio(path) || !seen.Add(Path.GetFullPath(path))) continue;
                    files.Add(path);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Warn("音效目录枚举失败", ex); }
        }
        return files;
    }

    public static async Task<IReadOnlyList<SoundItem>> ScanAsync(
        IEnumerable<string> folders, CancellationToken ct = default, IProgress<SoundItem>? progress = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var folderList = folders.ToList();
        var files = await Task.Run(() => EnumerateAudioFiles(folderList, ct), ct);
        var result = new SoundItem?[files.Count];
        var pending = new List<int>();
        var ffmpeg = FfmpegPath;
        await Task.Run(() =>
        {
            var cache = EnsureScanCache();
            lock (ScanCacheLock)
            {
                for (int i = 0; i < files.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var path = files[i];
                    try
                    {
                        var info = new FileInfo(path);
                        if (!info.Exists) continue;
                        var key = Path.GetFullPath(path);
                        if (cache.TryGetValue(key, out var entry) &&
                            entry.Length == info.Length &&
                            entry.LastWriteUtcTicks == info.LastWriteTimeUtc.Ticks &&
                            (entry.WaveformPath is null || File.Exists(entry.WaveformPath)))
                        {
                            result[i] = new SoundItem(path, info.Name, entry.DurationSeconds, entry.WaveformPath);
                        }
                        else
                        {
                            pending.Add(i);
                        }
                    }
                    catch (Exception ex) { Log.Warn("读取音效文件信息失败: " + path, ex); }
                }
            }
        }, ct);

        if (ffmpeg is null)
        {
            foreach (var i in pending)
            {
                var path = files[i];
                result[i] = new SoundItem(path, Path.GetFileName(path), 0, null);
            }
        }
        else if (pending.Count > 0)
        {
            var degree = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
            try
            {
                await Parallel.ForEachAsync(
                    pending,
                    new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = ct },
                    async (i, token) =>
                    {
                        var path = files[i];
                        try
                        {
                            var info = new FileInfo(path);
                            var (duration, wave) = await GetDurationAndWaveformAsync(path, info, ffmpeg, token);
                            var item = new SoundItem(path, info.Name, duration, wave);
                            result[i] = item;
                            lock (ScanCacheLock)
                            {
                                EnsureScanCache()[Path.GetFullPath(path)] = new SoundScanCacheEntry(
                                    info.Length, info.LastWriteTimeUtc.Ticks, duration, wave);
                            }
                            progress?.Report(item);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            Log.Warn("扫描音效文件失败: " + path, ex);
                            result[i] = new SoundItem(path, Path.GetFileName(path), 0, null);
                        }
                    });
            }
            finally
            {
                SaveScanCache();
            }
        }

        Log.Info($"[sound] 扫描 {files.Count} 个音频：缓存命中 {files.Count - pending.Count}，处理 {pending.Count}，用时 {sw.ElapsedMilliseconds} ms");
        return result
            .Where(i => i is not null)
            .Select(i => i!)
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

    /// <summary>一次 ffmpeg 调用同时解析时长并生成波形 PNG；缓存键 = 路径+大小+时间。</summary>
    private static async Task<(double Duration, string? WaveformPath)> GetDurationAndWaveformAsync(
        string path, FileInfo info, string ffmpeg, CancellationToken ct)
    {
        var key = Hash($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}");
        var png = Path.Combine(CacheDir, key + ".png");
        var wavDuration = TryReadWavDuration(path);
        if (File.Exists(png) && new FileInfo(png).Length > 0)
            return (wavDuration > 0 ? wavDuration : await ProbeDurationAsync(path, ffmpeg, ct), png);
        double duration = wavDuration;
        string? wave = null;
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
                "-y", "-hide_banner", "-nostats", "-i", path,
                "-filter_complex", "aformat=channel_layouts=mono,showwavespic=s=800x120:colors=0x8AB4F8",
                "-frames:v", "1", png,
            }) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return (0, null);
            var stderrTask = proc.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try
            {
                await proc.WaitForExitAsync(linked.Token);
                var text = await stderrTask;
                if (duration <= 0) duration = ParseDuration(text);
                if (proc.ExitCode == 0 && File.Exists(png) && new FileInfo(png).Length > 0) wave = png;
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(true); } catch { }
                try { await proc.WaitForExitAsync(CancellationToken.None); } catch { }
                try { await stderrTask; } catch { }
                if (ct.IsCancellationRequested) throw;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn("生成音效波形失败", ex);
        }
        return (duration, wave);
    }

    private static double TryReadWavDuration(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase)) return 0;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var br = new BinaryReader(fs);
            if (fs.Length < 12) return 0;
            if (new string(br.ReadChars(4)) != "RIFF") return 0;
            fs.Position = 8;
            if (new string(br.ReadChars(4)) != "WAVE") return 0;
            long byteRate = 0;
            while (fs.Position + 8 <= fs.Length)
            {
                var id = new string(br.ReadChars(4));
                var size = br.ReadUInt32();
                long next = fs.Position + size + (size % 2);
                if (id == "fmt ")
                {
                    if (size < 16) return 0;
                    br.ReadUInt16();
                    br.ReadUInt16();
                    br.ReadUInt32();
                    byteRate = br.ReadUInt32();
                    if (byteRate <= 0) return 0;
                    fs.Position = Math.Min(next, fs.Length);
                }
                else if (id == "data")
                {
                    long dataSize = size;
                    if (size == 0xFFFFFFFF || fs.Position + dataSize > fs.Length)
                        dataSize = fs.Length - fs.Position;
                    if (byteRate <= 0 || dataSize <= 0) return 0;
                    return dataSize / (double)byteRate;
                }
                else
                {
                    if (next <= fs.Position) return 0;
                    fs.Position = Math.Min(next, fs.Length);
                }
            }
        }
        catch { }
        return 0;
    }

    private static async Task<double> ProbeDurationAsync(string path, string ffmpeg, CancellationToken ct)
    {
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        try
        {
            if (File.Exists(probe))
            {
                var psi = new ProcessStartInfo(probe)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var a in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path })
                    psi.ArgumentList.Add(a);
                using var proc = Process.Start(psi);
                if (proc is null) return 0;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                try
                {
                    var text = await proc.StandardOutput.ReadToEndAsync(linked.Token);
                    await proc.WaitForExitAsync(linked.Token);
                    return double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var sec) ? sec : 0;
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(true); } catch { }
                    if (ct.IsCancellationRequested) throw;
                    return 0;
                }
            }
            else
            {
                var psi = new ProcessStartInfo(ffmpeg)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                };
                psi.ArgumentList.Add("-hide_banner");
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add(path);
                using var proc = Process.Start(psi);
                if (proc is null) return 0;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                try
                {
                    var text = await proc.StandardError.ReadToEndAsync(linked.Token);
                    await proc.WaitForExitAsync(linked.Token);
                    return ParseDuration(text);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(true); } catch { }
                    if (ct.IsCancellationRequested) throw;
                    return 0;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn("读取音效时长失败", ex);
            return 0;
        }
    }

    private static double ParseDuration(string text)
    {
        var m = Regex.Match(text, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
        if (!m.Success) return 0;
        return int.Parse(m.Groups[1].Value) * 3600 +
               int.Parse(m.Groups[2].Value) * 60 +
               double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes)[..20].ToLowerInvariant();
    }
}