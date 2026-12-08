using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace StjMediaViewer.App.Services;

public sealed record ReleaseAsset(string Name, string Url, long Size);

public sealed record ReleaseInfo(string Tag, string Title, string Notes, string? SetupUrl, string Source);

/// <summary>
/// 软件内更新：从 GitHub / GitCode 查最新发行版，比较版本号，下载 Setup 并启动安装。
/// </summary>
public static class UpdateService
{
    private const string GitHubRepo = "TMR2333/stj-media-viewer";
    private const string GitCodeRepo = "TMR2333/stj-media-viewer";
    private const string GitCodeToken = "yxRycSCmJzdevMvUDivdSVbV";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public static Version CurrentVersion
    {
        get
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                           ?? asm.GetName().Version?.ToString() ?? "0.0.0";
                var clean = info.Split('+')[0];
                return Version.TryParse(clean, out var v) ? v : new Version(1, 0, 0, 0);
            }
            catch { return new Version(1, 0, 0, 0); }
        }
    }

    public static string CurrentVersionText
    {
        get
        {
            var v = CurrentVersion;
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public static async Task<ReleaseInfo?> CheckAsync(bool useGitCode, CancellationToken ct = default)
    {
        return useGitCode ? await CheckGitCodeAsync(ct) : await CheckGitHubAsync(ct);
    }

    private static async Task<ReleaseInfo?> CheckGitHubAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{GitHubRepo}/releases/latest");
        req.Headers.UserAgent.ParseAdd("StjMediaViewer");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var res = await Http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var title = root.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        string? setup = null;
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                if (!name.EndsWith("-Setup.exe", StringComparison.OrdinalIgnoreCase)) continue;
                setup = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                break;
            }
        }
        return new ReleaseInfo(tag, title, notes, setup, "GitHub");
    }

    private static async Task<ReleaseInfo?> CheckGitCodeAsync(CancellationToken ct)
    {
        var url = $"https://api.gitcode.com/api/v5/repos/{GitCodeRepo}/releases?access_token={GitCodeToken}&per_page=10";
        using var res = await Http.GetAsync(url, ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        string? tag = null, title = null, notes = null, setup = null;
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            var t = rel.TryGetProperty("tag_name", out var tv) ? tv.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(t)) continue;
            if (tag is null || CompareTags(t, tag) > 0)
            {
                tag = t;
                title = rel.TryGetProperty("name", out var nv) ? nv.GetString() ?? t : t;
                notes = rel.TryGetProperty("body", out var bv) ? bv.GetString() ?? "" : "";
                setup = null;
                if (rel.TryGetProperty("assets", out var assets))
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        var name = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                        if (!name.EndsWith("-Setup.exe", StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (var key in new[] { "browser_download_url", "download_url", "url" })
                            if (a.TryGetProperty(key, out var uv) && uv.GetString() is { Length: > 0 } u) { setup = u; break; }
                        if (setup is not null && !setup.Contains("?"))
                            setup += (setup.Contains("?") ? "&" : "?") + "access_token=" + GitCodeToken;
                        break;
                    }
                }
            }
        }
        return tag is null ? null : new ReleaseInfo(tag, title ?? tag, notes ?? "", setup, "GitCode");
    }

    public static int CompareTags(string tagA, string tagB)
    {
        static Version Parse(string tag)
        {
            var s = tag.TrimStart('v', 'V');
            var core = s.Split('-', '+')[0];
            return Version.TryParse(core, out var v) ? v : new Version(0, 0, 0, 0);
        }
        return Parse(tagA).CompareTo(Parse(tagB));
    }

    public static bool IsNewer(ReleaseInfo release)
    {
        var target = new Version(release.Tag.TrimStart('v', 'V').Split('-', '+')[0] + (release.Tag.Count(c => c == '.') >= 2 ? "" : ".0"));
        return target > CurrentVersion;
    }

    /// <summary>下载 Setup.exe 到临时目录，返回路径。</summary>
    public static async Task<string> DownloadInstallerAsync(
        ReleaseInfo release,
        IProgress<(long received, long total)>? progress,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.SetupUrl))
            throw new InvalidOperationException("这个发行版没有 Setup.exe 资产");

        var target = Path.Combine(Path.GetTempPath(), $"STJMediaViewer-{release.Tag}-Setup.exe");
        using var req = new HttpRequestMessage(HttpMethod.Get, release.SetupUrl);
        req.Headers.UserAgent.ParseAdd("StjMediaViewer");
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        var total = res.Content.Headers.ContentLength ?? 0;
        await using var input = await res.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        long received = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            received += read;
            progress?.Report((received, total));
        }
        return target;
    }

    /// <summary>启动安装包；调用方随后应退出应用。</summary>
    public static void LaunchInstaller(string path)
    {
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
    }
}
