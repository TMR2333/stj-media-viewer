using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using StjMediaViewer.Core.Util;
using Windows.Graphics.Imaging;

namespace StjMediaViewer.App.Services;

/// <summary>
/// 用 ffmpeg 的 DirectShow 采集后端取摄像头画面。
/// Windows.Media.Capture（Media Foundation）看不到只注册为 DirectShow 设备的虚拟摄像头
/// （例如 OBS Virtual Camera），这种情况下用 ffmpeg 兜底，输出固定 640x480 的 BGRA 原始帧。
/// 没有 ffmpeg 时由调用方回落到友好报错。
/// </summary>
internal sealed class FfmpegCamera : IDisposable
{
    public const int FrameWidth = 640;
    public const int FrameHeight = 480;

    private readonly string _ffmpegPath;
    private Process? _process;
    private Thread? _pump;
    private readonly byte[] _frame = new byte[FrameWidth * FrameHeight * 4];
    private SoftwareBitmap? _latest;
    private volatile bool _running;
    private Action<SoftwareBitmap>? _onFrame;
    private bool _disposed;

    public FfmpegCamera(string ffmpegPath)
    {
        _ffmpegPath = ffmpegPath;
    }

    public string? Error { get; private set; }

    public string DeviceName { get; private set; } = "";

    /// <summary>解析可用的 ffmpeg 路径（优先用应用已初始化的服务，其次查 PATH）。</summary>
    public static string? ResolveFfmpeg()
    {
        try
        {
            var path = AppServices.Ffmpeg.IsAvailable ? AppServices.Ffmpeg.FfmpegPath : null;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
        }
        catch { }
        return FindOnPath("ffmpeg.exe");
    }

    private static string? FindOnPath(string exeName)
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(path)) return null;
            foreach (var dir in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    /// <summary>枚举 DirectShow 视频输入设备（ffmpeg -list_devices）。</summary>
    public static IReadOnlyList<string> ListDevices(string ffmpegPath)
    {
        var names = new List<string>();
        try
        {
            var info = new ProcessStartInfo(ffmpegPath)
            {
                Arguments = "-hide_banner -list_devices true -f dshow -i dummy",
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using var process = Process.Start(info);
            if (process is null) return names;

            var stderrTask = process.StandardError.ReadToEndAsync();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            process.WaitForExit(8000);
            var output = stderrTask.GetAwaiter().GetResult() + "\n" + stdoutTask.GetAwaiter().GetResult();

            // 新版 ffmpeg 每行形如： [in#0 @ 0x...] "OBS Virtual Camera" (video)
            // 老版会带 "DirectShow video devices" 分段标题，兼容处理。
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Contains("Alternative name", StringComparison.OrdinalIgnoreCase)) continue;

                var match = Regex.Match(line, "\"([^\"]+)\"\\s*\\(([^)]*)\\)");
                if (!match.Success) continue;

                var kind = match.Groups[2].Value.Trim();
                if (!kind.Equals("video", StringComparison.OrdinalIgnoreCase)) continue;

                var name = match.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name)) names.Add(name);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("ffmpeg：枚举摄像头失败", ex);
        }
        return names;
    }

    /// <summary>启动采集，成功返回 true；回调在后台线程触发。</summary>
    public bool Start(Action<SoftwareBitmap> onFrame, string? preferredDevice = null)
    {
        _onFrame = onFrame;
        try
        {
            var devices = ListDevices(_ffmpegPath);
            var device = preferredDevice;
            if (string.IsNullOrWhiteSpace(device))
            {
                if (devices.Count == 0)
                {
                    Error = "系统里没有可用的 DirectShow 视频设备";
                    return false;
                }
                device = devices[0];
            }

            DeviceName = device;
            var arguments =
                "-hide_banner -loglevel error -f dshow " +
                $"-i video=\"{device}\" " +
                $"-vf scale={FrameWidth}:{FrameHeight} -pix_fmt bgra -f rawvideo pipe:1";

            var info = new ProcessStartInfo(_ffmpegPath)
            {
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            _process = Process.Start(info);
            if (_process is null)
            {
                Error = "无法启动 ffmpeg";
                return false;
            }

            // 等一小会儿，ffmpeg 打不开设备时会立刻退出并输出原因。
            Thread.Sleep(400);
            if (_process.HasExited)
            {
                var stderr = SafeReadStderr(_process);
                Error = string.IsNullOrWhiteSpace(stderr) ? "ffmpeg 采集启动失败" : stderr.Trim();
                Log.Warn("ffmpeg：摄像头启动失败 · " + Error);
                _process.Dispose();
                _process = null;
                return false;
            }

            _running = true;
            _pump = new Thread(PumpFrames) { IsBackground = true, Name = "STJ-FFmpegCamera" };
            _pump.Start();
            Log.Info($"彩蛋：ffmpeg 摄像头已启动 · {device}");
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Log.Warn("ffmpeg：摄像头启动异常", ex);
            StopProcess();
            return false;
        }
    }

    private static string SafeReadStderr(Process process)
    {
        try { return process.StandardError.ReadToEnd(); }
        catch { return ""; }
    }

    private void PumpFrames()
    {
        try
        {
            var stream = _process!.StandardOutput.BaseStream;
            while (_running)
            {
                var offset = 0;
                while (offset < _frame.Length)
                {
                    var read = stream.Read(_frame, offset, _frame.Length - offset);
                    if (read <= 0) { _running = false; return; }
                    offset += read;
                }

                var bitmap = ToSoftwareBitmap(_frame, FrameWidth, FrameHeight);
                var previous = Interlocked.Exchange(ref _latest, bitmap);
                previous?.Dispose();
                try { _onFrame?.Invoke(bitmap); }
                catch (Exception ex) { Log.Warn("ffmpeg：处理摄像头帧失败", ex); }
            }
        }
        catch (Exception ex)
        {
            if (_running) Log.Warn("ffmpeg：读取摄像头帧失败", ex);
        }
        finally
        {
            _running = false;
        }
    }

    /// <summary>取最新一帧的副本（调用方负责 Dispose）。</summary>
    public SoftwareBitmap? LatestCopy()
    {
        var latest = Volatile.Read(ref _latest);
        if (latest is null) return null;
        try { return SoftwareBitmap.Copy(latest); }
        catch { return null; }
    }

    private static SoftwareBitmap ToSoftwareBitmap(byte[] data, int width, int height)
    {
        var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        using var writer = new Windows.Storage.Streams.DataWriter();
        writer.WriteBytes(data);
        bitmap.CopyFromBuffer(writer.DetachBuffer());
        return bitmap;
    }

    private void StopProcess()
    {
        _running = false;
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(true);
            }
        }
        catch { }
        try { _process?.Dispose(); } catch { }
        _process = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopProcess();
        var latest = Interlocked.Exchange(ref _latest, null);
        latest?.Dispose();
    }
}