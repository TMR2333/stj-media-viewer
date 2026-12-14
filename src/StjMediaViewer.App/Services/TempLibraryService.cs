using System.Collections.Generic;

using System.IO;

using System.Linq;

using System.Threading;

using System.Threading.Tasks;

using StjMediaViewer.Core.Models;

using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Services;

/// <summary>

/// 临时素材库（导卡用）：创建 / 登记 / 合并到主素材库。

/// 主素材库视图通过 AssetQuery.ExcludeLibraryIds 排除这些库根，只有临时库标签页用 LibraryId 正向过滤。

/// </summary>

public sealed class TempLibraryService

{

    /// <summary>临时库的默认父目录（放在 AppData，避免被已有素材库根递归扫到导致重复行）。</summary>

    public static string DefaultRoot => Path.Combine(StjMediaViewer.Core.Settings.AppPaths.AppDataDirectory, "TempLibraries");

    /// <summary>取一个确实可写的父目录：优先 AppData，被拒绝时退回系统临时目录。</summary>

    private static string EnsureRoot()

    {

        try

        {

            Directory.CreateDirectory(DefaultRoot);

            return DefaultRoot;

        }

        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)

        {

            var fallback = Path.Combine(Path.GetTempPath(), "StjMediaViewer", "TempLibraries");

            Directory.CreateDirectory(fallback);

            Log.Warn($"[temp-lib] 无法使用 {DefaultRoot}，改用 {fallback}", ex);

            return fallback;

        }

    }

    public IReadOnlyList<TempLibraryInfo> All => AppServices.Settings.Current.TempLibraries;

    /// <summary>主素材库查询要排除的库根 id。</summary>

    public List<string> ExcludedIds() => All.Select(t => t.Id).Where(id => !string.IsNullOrEmpty(id)).ToList();

    public bool IsTempLibrary(string? libraryId)

        => !string.IsNullOrEmpty(libraryId)

           && All.Any(t => string.Equals(t.Id, libraryId, StringComparison.OrdinalIgnoreCase));

    public TempLibraryInfo? Find(string? libraryId)

        => string.IsNullOrEmpty(libraryId)

            ? null

            : All.FirstOrDefault(t => string.Equals(t.Id, libraryId, StringComparison.OrdinalIgnoreCase));

    /// <summary>创建一个新的临时素材库（目录 + 库根 + 登记）。</summary>

    public async Task<TempLibraryInfo> CreateAsync(string? mergeTargetRoot = null, string? source = null, CancellationToken ct = default)

    {

        var baseRoot = EnsureRoot();

        string folder;

        do

        {

            folder = Path.Combine(baseRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));

        } while (Directory.Exists(folder));

        Directory.CreateDirectory(folder);

        var root = await AppServices.Library.AddLibraryAsync(folder, ct).ConfigureAwait(false);

        var info = new TempLibraryInfo

        {

            Id = root.Id,

            Name = "临时库 " + DateTime.Now.ToString("MM-dd HH:mm"),

            RootPath = root.Path,

            CreatedAt = DateTimeOffset.Now,

            MergeTargetRoot = mergeTargetRoot ?? "",

            Source = source ?? ""

        };

        AppServices.Settings.Current.TempLibraries.Add(info);

        await AppServices.Settings.SaveAsync().ConfigureAwait(false);

        Log.Info($"[temp-lib] created {info.Id} at {info.RootPath}");

        return info;

    }

    public sealed record MergeReport(int Moved, int Failed, int Total, string TargetFolder, string? Error);

    /// <summary>

    /// 把临时库的文件移动到 <paramref name="targetFolder"/>（默认用登记里的 MergeTargetRoot，

    /// 再退回到第一个非临时库根），删掉临时库的行与库根，重新扫描目标所在的主库根完成入库。

    /// </summary>

    public async Task<MergeReport> MergeAsync(

        TempLibraryInfo info,

        string? targetFolder = null,

        IProgress<double>? progress = null,

        CancellationToken ct = default)

    {

        var target = !string.IsNullOrWhiteSpace(targetFolder) ? targetFolder! : info.MergeTargetRoot;

        if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target))

        {

            var roots = await AppServices.Library.GetLibrariesAsync(ct).ConfigureAwait(false);

            target = roots.FirstOrDefault(r => !IsTempLibrary(r.Id))?.Path ?? "";

        }

        if (string.IsNullOrWhiteSpace(target))

            return new MergeReport(0, 0, 0, "", "没有可用的主素材库目录，请先在设置里添加一个素材库");

        if (!Directory.Exists(target))

            return new MergeReport(0, 0, 0, target, $"目标目录不存在：{target}");

        var sourceRoot = info.RootPath;

        var files = Directory.Exists(sourceRoot)

            ? Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories).ToList()

            : new List<string>();

        int moved = 0, failed = 0;

        for (int i = 0; i < files.Count; i++)

        {

            ct.ThrowIfCancellationRequested();

            var src = files[i];

            try

            {

                var relative = Path.GetRelativePath(sourceRoot, src);

                var dest = UniqueDestination(Path.Combine(target, relative));

                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

                File.Move(src, dest);

                moved++;

            }

            catch (Exception ex)

            {

                failed++;

                Log.Warn($"[temp-lib] move {src} failed: {ex.Message}");

            }

            progress?.Report(files.Count == 0 ? 1 : (i + 1) / (double)files.Count);

        }

        // 清掉临时库的素材行与库根

        try { await AppServices.Library.RemoveLibraryAsync(info.Id, ct).ConfigureAwait(false); }

        catch (Exception ex) { Log.Warn($"[temp-lib] remove root failed: {ex.Message}"); }

        // 目标所在的主库根：有就扫它，没有就把目标登记成新库根

        await AppServices.Library.GetLibrariesAsync(ct).ConfigureAwait(false);

        var allRoots = await AppServices.Library.GetLibrariesAsync(ct).ConfigureAwait(false);

        var containing = allRoots.FirstOrDefault(r => IsUnder(target, r.Path));

        LibraryRoot scanRoot;

        if (containing is null)

        {

            scanRoot = await AppServices.Library.AddLibraryAsync(target, ct).ConfigureAwait(false);

        }

        else

        {

            scanRoot = containing;

        }

        try

        {

            await AppServices.Library.ScanLibraryAsync(scanRoot, AppServices.NewScanOptions(), null, ct)

                .ConfigureAwait(false);

        }

        catch (Exception ex)

        {

            Log.Warn($"[temp-lib] rescan failed: {ex.Message}");

        }

        AppServices.Settings.Current.TempLibraries.RemoveAll(t =>

            string.Equals(t.Id, info.Id, StringComparison.OrdinalIgnoreCase));

        await AppServices.Settings.SaveAsync().ConfigureAwait(false);

        TryDeleteEmptyDirs(sourceRoot);

        Log.Info($"[temp-lib] merged {moved}/{files.Count} → {target}");

        return new MergeReport(moved, failed, files.Count, target, null);

    }

    /// <summary>保留临时库（关闭标签页但暂不合并）：只从登记里移除标记，文件与库根保留。</summary>

    public async Task KeepAsync(TempLibraryInfo info)

    {

        AppServices.Settings.Current.TempLibraries.RemoveAll(t =>

            string.Equals(t.Id, info.Id, StringComparison.OrdinalIgnoreCase));

        await AppServices.Settings.SaveAsync().ConfigureAwait(false);

        Log.Info($"[temp-lib] kept {info.Id} as a normal library");

    }

    private static bool IsUnder(string path, string root)

    {

        var p = PathUtil.Normalize(path);

        var r = PathUtil.Normalize(root);

        return p.Equals(r, StringComparison.OrdinalIgnoreCase)

               || p.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    }

    private static string UniqueDestination(string dest)

    {

        if (!File.Exists(dest)) return dest;

        var dir = Path.GetDirectoryName(dest)!;

        var name = Path.GetFileNameWithoutExtension(dest);

        var ext = Path.GetExtension(dest);

        for (int i = 2; ; i++)

        {

            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");

            if (!File.Exists(candidate)) return candidate;

        }

    }

    private static void TryDeleteEmptyDirs(string root)

    {

        try

        {

            if (!Directory.Exists(root)) return;

            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)

                         .OrderByDescending(d => d.Length))

            {

                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);

            }

            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);

        }

        catch

        {

            // 残留空目录不影响功能

        }

    }

}