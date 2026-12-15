using System.Globalization;
using System.Text.Json;
using StjMediaViewer.Core.Abstractions;
using StjMediaViewer.Core.Import;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.Core.Write;

/// <summary>
/// 文件整理：按指定分类把**磁盘上的真实文件**（或云端目录里的文件）移动进分类命名的文件夹。
///
/// 设计要点：
///  - 先出计划（源路径 → 目标路径、冲突数、总大小），用户确认后再执行；
///  - 只移动，不删除；重名默认自动加序号；
///  - 边车（.xmp）跟着主文件走；
///  - 移动后同步更新索引库里的物理路径（不用重新扫描）；
///  - 每次整理写一条撤销记录，可以「撤销上次整理」。
/// </summary>
public sealed class OrganizerService
{
    private const string UndoFileName = "organize-undo.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string? _appDataDir;
    private readonly ICloudSyncService? _cloud;

    public OrganizerService(string? appDataDir = null, ICloudSyncService? cloud = null)
    {
        _appDataDir = appDataDir;
        _cloud = cloud;
    }

    private string UndoPath => Path.Combine(
        string.IsNullOrWhiteSpace(_appDataDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StjMediaViewer")
            : _appDataDir,
        UndoFileName);

    // =================================================================================
    //  分类取值
    // =================================================================================

    /// <summary>按维度算出一个素材该进的文件夹名。</summary>
    public static string CategoryFor(MediaAsset asset, OrganizeDimension dimension, string? customValue = null, string? geoValue = null, IReadOnlyDictionary<string, string>? deviceAliases = null, OrganizeOptions? options = null)
    {
        var captured = asset.CapturedAt ?? asset.FileModified;
        return dimension switch
        {
            OrganizeDimension.Device => DeviceNames.Display(asset.DeviceKey ?? asset.DisplayDevice, deviceAliases),
            OrganizeDimension.CameraMake => Blank(asset.CameraMake) ? "未标注品牌" : asset.CameraMake!,
            OrganizeDimension.Year => captured.ToString("yyyy", CultureInfo.InvariantCulture),
            OrganizeDimension.YearMonth => captured.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            OrganizeDimension.Month => captured.ToString("MM", CultureInfo.InvariantCulture),
            OrganizeDimension.Day => captured.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            OrganizeDimension.City => PlaceSegment(asset, options),
            OrganizeDimension.Country => Blank(asset.Country) ? "未标注国家" : asset.Country!,
            OrganizeDimension.Theme => Blank(asset.Theme) ? "未分类" : Vocabularies.ThemeDisplay(asset.Theme!, "zh-CN"),
            OrganizeDimension.Tone => Blank(asset.Tone) ? "未分类" : Vocabularies.ToneDisplay(asset.Tone!, "zh-CN"),
            OrganizeDimension.CustomCategory => Blank(customValue) ? "未分类" : customValue!,
            OrganizeDimension.GeoArea => Blank(geoValue) ? GeoClusterer.UnknownLocationFolder : geoValue!,
            OrganizeDimension.Format => Blank(asset.FormatCode) ? "UNKNOWN" : asset.FormatCode,
            OrganizeDimension.Kind => asset.Kind switch
            {
                MediaKind.Image => "图片",
                MediaKind.Video => "视频",
                MediaKind.Audio => "音频",
                _ => "其他",
            },
            OrganizeDimension.Rating => asset.Rating <= 0 ? "未评分" : $"{asset.Rating} 星",
            OrganizeDimension.ColorLabel => Blank(asset.ColorLabel) || asset.ColorLabel == "none"
                ? "无色标"
                : Vocabularies.ColorLabels.FirstOrDefault(v => v.Id == asset.ColorLabel)?.Zh ?? asset.ColorLabel!,
            OrganizeDimension.Extension => Blank(Path.GetExtension(asset.FileName).TrimStart('.'))
                ? "无扩展名"
                : Path.GetExtension(asset.FileName).TrimStart('.').ToUpperInvariant(),
            OrganizeDimension.AiCategory => Blank(asset.PrimaryTheme)
                ? "未分析"
                : Vocabularies.ThemeDisplay(asset.PrimaryTheme!, "zh-CN"),
            _ => "未分类",
        };
    }

    /// <summary>一级 / 二级 / 三级组合成一个相对目录（不含根）。同一维度重复选只出现一次。</summary>
    public static string CategoryPathFor(
        MediaAsset asset,
        OrganizeOptions options,
        string? customValue = null,
        string? geoValue = null)
    {
        var used = new HashSet<OrganizeDimension>();
        var parts = new List<string>();

        void Add(OrganizeDimension? dimension)
        {
            if (dimension is not { } d || !used.Add(d)) return;
            parts.Add(CategoryFor(asset, d, customValue, geoValue, options.DeviceAliases, options));
        }

        Add(options.Primary);
        Add(options.Secondary);
        Add(options.Tertiary);

        // AI 整理：用户只选它一个，就自动展开成「AI 主题 / 影调」两层，省得再选两级
        if (options.Primary == OrganizeDimension.AiCategory &&
            options.Secondary is null && options.Tertiary is null)
        {
            var tone = Blank(asset.Tone) ? "未分类影调" : Vocabularies.ToneDisplay(asset.Tone!, "zh-CN");
            parts.Add(SanitizeFolder(tone));
        }

        return string.Join('/', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(SanitizeFolder));
    }

    /// <summary>
    /// 最终目录：如果开启了「排除部分素材并生成独立文件夹」，且素材在所选分类维度下的值
    /// 属于用户勾选的排除分类，就直接用该分类值当独立文件夹（不叠加一级/二级/三级）；
    /// 其余素材走正常维度组合。
    /// </summary>
    public static string ResolveCategoryPath(
        MediaAsset asset,
        OrganizeOptions options,
        string? customValue = null,
        string? geoValue = null)
    {
        if (TryGetExcludedCategoryFolderName(asset, options, geoValue, out var folderName))
            return SanitizeFolder(folderName);
        return CategoryPathFor(asset, options, customValue, geoValue);
    }

    /// <summary>素材在「排除维度」下的分类值是否在用户勾选的排除列表里；是则给出独立文件夹名（分类值）。</summary>
    private static bool TryGetExcludedCategoryFolderName(MediaAsset asset, OrganizeOptions options, string? geoValue, out string folderName)
    {
        folderName = "";
        if (options.ExcludeDimension is not { } dimension || options.ExcludedCategoryValues.Count == 0)
            return false;
        string? rawValue = null;
        if (dimension == OrganizeDimension.CustomCategory)
        {
            if (options.ExcludeCustomValuesByAssetId is not null)
                options.ExcludeCustomValuesByAssetId.TryGetValue(asset.Id, out rawValue);
            if (Blank(rawValue)) return false;
        }
        else
        {
            rawValue = CategoryFor(asset, dimension, null, geoValue, options.DeviceAliases, options);
            if (Blank(rawValue)) return false;
        }
        var value = rawValue!.Trim();
        if (!options.ExcludedCategoryValues.Any(v => string.Equals(v.Trim(), value, StringComparison.OrdinalIgnoreCase)))
            return false;
        folderName = value;
        return true;
    }

    /// <summary>地点统一成「国家_省份_城市」形式（按设置跳过不需要的层级，全会关闭时为「未标注地点」）。</summary>
    private static string PlaceSegment(MediaAsset asset, OrganizeOptions? options)
    {
        var parts = new List<string>();
        if (options?.IncludeCountryInPlaceName != false && !string.IsNullOrWhiteSpace(asset.Country))
            parts.Add(asset.Country!.Trim());
        if (options?.IncludeProvinceInPlaceName != false && !string.IsNullOrWhiteSpace(asset.Province))
            parts.Add(asset.Province!.Trim());
        if (options?.IncludeCityInPlaceName != false && !string.IsNullOrWhiteSpace(asset.City))
            parts.Add(asset.City!.Trim());
        return parts.Count == 0 ? "未标注地点" : string.Join("_", parts);
    }

    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);

    /// <summary>把任意文本变成安全的文件夹名（Windows 非法字符、首尾点号、结尾空格）。</summary>
    public static string SanitizeFolder(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "未分类";
        var chars = name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray();
        var text = new string(chars).TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(text)) return "未分类";
        // Windows 保留名（CON / PRN / AUX / NUL / COM1… / LPT1…）
        var upper = text.ToUpperInvariant();
        var reserved = upper is "CON" or "PRN" or "AUX" or "NUL"
            || (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal))
                && upper[3] is >= '1' and <= '9');
        return reserved ? text + "_" : text;
    }

    // =================================================================================
    //  本地：计划
    // =================================================================================

    /// <summary>
    /// 计算本地整理计划。<paramref name="libraryRoots"/> 是 libraryId → 根目录，
    /// <see cref="OrganizeOptions.RootPath"/> 为空时用它决定每个文件的目标根。
    /// </summary>
    public OrganizePlan BuildLocalPlan(
        IReadOnlyList<MediaAsset> assets,
        IReadOnlyDictionary<string, string> libraryRoots,
        OrganizeOptions options)
    {
        var plan = new OrganizePlan();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 同一份边车可能被多个素材同时发现（如 RAW+JPEG 同名共用 DSC001.xmp），
        // 计划里只能出现一次，否则后一个执行时会因源文件已被搬走而报错。
        var plannedSidecarSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 「细分位置」：先按 GPS 把范围内的照片聚成一个片区，再当文件夹名用
        var geoFolders = NeedsGeo(options)
            ? BuildGeoFolders(assets, options)
            : null;

        foreach (var asset in assets)
        {
            if (string.IsNullOrWhiteSpace(asset.FullPath) || !File.Exists(asset.FullPath))
            {
                plan.Warnings.Add($"文件不存在，已跳过：{asset.FileName}");
                continue;
            }

            var root = !string.IsNullOrWhiteSpace(options.RootPath)
                ? options.RootPath!
                : libraryRoots.TryGetValue(asset.LibraryId, out var libRoot) ? libRoot : "";

            if (string.IsNullOrWhiteSpace(root))
            {
                plan.Warnings.Add($"{asset.FileName}：找不到媒体库根目录，已跳过");
                continue;
            }

            string? customValue = null;
            if (NeedsCustom(options) && options.CustomValuesByAssetId is not null)
                options.CustomValuesByAssetId.TryGetValue(asset.Id, out customValue);

            string? geoValue = null;
            if (geoFolders is not null)
                geoFolders.TryGetValue(asset.Id, out geoValue);

            string category;
            try
            {
                category = ResolveCategoryPath(asset, options, customValue, geoValue);
            }
            catch (Exception ex)
            {
                plan.Warnings.Add($"{asset.FileName}：计算分类失败（{ex.Message}）");
                continue;
            }

            plan.AssetRoots[asset.Id] = root;

            var targetDir = Path.Combine(root, category.Replace('/', Path.DirectorySeparatorChar));
            var mainTarget = PlanTarget(targetDir, asset.FileName, options.ConflictPolicy, reserved, out var mainExists, out var mainNote);
            if (mainTarget is null)
            {
                plan.Warnings.Add($"{asset.FileName}：{mainNote}");
                continue;
            }

            var info = SafeSize(asset.FullPath);
            plan.Entries.Add(new OrganizeEntry(
                asset.Id, asset.FileName, asset.FullPath, mainTarget, category, info, mainExists,
                string.Equals(mainTarget, asset.FullPath, StringComparison.OrdinalIgnoreCase) ? "已在目标位置" : mainNote));

            if (!options.IncludeSidecars) continue;

            var mainName = Path.GetFileName(mainTarget);
            var mainStem = Path.GetFileNameWithoutExtension(mainName);
            var assetStem = Path.GetFileNameWithoutExtension(asset.FileName);
            foreach (var sidecar in DiscoverSidecars(asset))
            {
                if (!File.Exists(sidecar)) continue;
                // 同一份边车只允许被计划搬运一次（RAW+JPEG 同名配对常共用一份 xmp/acr）
                if (!plannedSidecarSources.Add(sidecar)) continue;
                if (string.Equals(Path.GetDirectoryName(sidecar), targetDir, StringComparison.OrdinalIgnoreCase)) continue;

                // 边车必须跟着"主文件最终改名后的名字"走，否则主文件被重命名成 "xxx (1).ARW" 时，
                // 边车会被冲突策略单独改成 "xxx.ARW (2).xmp"，看着就像"XMP 没跟过去"。
                var sidecarName = Path.GetFileName(sidecar);
                string desiredName;
                if (sidecarName.StartsWith(asset.FileName, StringComparison.OrdinalIgnoreCase))
                    desiredName = mainName + sidecarName[asset.FileName.Length..];
                else if (!string.IsNullOrEmpty(assetStem) && sidecarName.StartsWith(assetStem, StringComparison.OrdinalIgnoreCase))
                    desiredName = mainStem + sidecarName[assetStem.Length..];
                else
                    desiredName = sidecarName;

                var sidecarTarget = Path.Combine(targetDir, desiredName);
                var sidecarExists = reserved.Contains(sidecarTarget) || File.Exists(sidecarTarget);
                if (sidecarExists)
                {
                    if (options.ConflictPolicy == OrganizeConflictPolicy.Skip) continue;
                    if (options.ConflictPolicy == OrganizeConflictPolicy.Rename)
                    {
                        var renamed = PlanTarget(targetDir, desiredName, OrganizeConflictPolicy.Rename, reserved, out sidecarExists, out _);
                        if (renamed is null) continue;
                        sidecarTarget = renamed;
                    }
                }

                var sidecarNote = sidecarExists ? "目标已存在" : "";
                reserved.Add(sidecarTarget);
                if (string.Equals(sidecarTarget, sidecar, StringComparison.OrdinalIgnoreCase)) continue;

                plan.Entries.Add(new OrganizeEntry(
                    asset.Id, Path.GetFileName(sidecar), sidecar, sidecarTarget, category, SafeSize(sidecar),
                    sidecarExists, sidecarNote, IsSidecar: true));
            }
        }

        return plan;
    }

    /// <summary>
    /// 找出这个素材真正的边车文件：索引里登记过的 + 磁盘上按常见命名规则存在的。
    /// 常见规则：`DSC001.ARW.xmp`（Lightroom / Adobe）、`DSC001.xmp`（同名）、以及它们的 `.bak` 备份，
    /// 大写扩展名在 Windows 下与上面等价，这里统一按路径去重。
    /// </summary>
    private static IEnumerable<string> DiscoverSidecars(MediaAsset asset)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!seen.Add(path)) return;
            try { if (File.Exists(path)) found.Add(path); } catch { }
        }

        foreach (var known in asset.Sidecars) Add(known);

        var full = asset.FullPath;
        if (string.IsNullOrWhiteSpace(full)) return found;

        var dir = Path.GetDirectoryName(full);
        var fileName = Path.GetFileName(full);
        var stem = Path.GetFileNameWithoutExtension(full);
        if (string.IsNullOrWhiteSpace(dir)) return found;

        // 主文件全名 + 边车扩展 / 同名 + 边车扩展；.acr / .dop / .pp3 是相机厂商或修图软件的边车
        string[] sidecarSuffixes = { ".xmp", ".XMP", ".acr", ".ACR", ".dop", ".pp3", ".xmp.bak" };
        foreach (var suffix in sidecarSuffixes)
        {
            Add(Path.Combine(dir, fileName + suffix));
            Add(Path.Combine(dir, stem + suffix));
        }

        return found;
    }

    private static bool SameFullPath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>找出主文件所在目录里真实存在、按命名规则属于它的边车（整理后回写索引用）。</summary>
    private static List<string> SidecarsNextTo(string fullPath)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!seen.Add(path)) return;
            try { if (File.Exists(path)) found.Add(path); } catch { }
        }

        var dir = Path.GetDirectoryName(fullPath);
        var fileName = Path.GetFileName(fullPath);
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        if (string.IsNullOrWhiteSpace(dir)) return found;

        string[] sidecarSuffixes = { ".xmp", ".XMP", ".acr", ".ACR", ".dop", ".pp3", ".xmp.bak" };
        foreach (var suffix in sidecarSuffixes)
        {
            Add(Path.Combine(dir, fileName + suffix));
            Add(Path.Combine(dir, stem + suffix));
        }
        return found;
    }

    /// <summary>
    /// 删除整理后变空的源文件夹（只在媒体库根目录之内，且必须**完全为空**）。
    /// 目录里还剩任何文件/子目录（包括没被整理的媒体）就不动，保证不会误删。
    /// </summary>
    private static int DeleteEmptySourceFolders(
        IEnumerable<string> sourceDirs,
        IEnumerable<string> roots,
        OrganizeResult result)
    {
        var rootList = roots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => PathUtil.Normalize(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (rootList.Count == 0) return 0;

        bool UnderRoot(string dir)
        {
            var d = PathUtil.Normalize(dir);
            return rootList.Any(r => d.Length > r.Length &&
                                     d.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }

        // 候选 = 每个源目录及其所有上级（直到媒体库根，根本身不删）
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in sourceDirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var cur = PathUtil.Normalize(dir);
            while (UnderRoot(cur))
            {
                candidates.Add(cur);
                cur = Path.GetDirectoryName(cur);
                if (string.IsNullOrWhiteSpace(cur)) break;
            }
        }

        int deleted = 0;
        // 先删最深的，父目录随后才能变空
        foreach (var dir in candidates.OrderByDescending(d => d.Length))
        {
            if (!UnderRoot(dir)) continue;
            try
            {
                if (!Directory.Exists(dir)) continue;
                if (Directory.EnumerateFileSystemEntries(dir).Any()) continue;
                Directory.Delete(dir, recursive: false);
                deleted++;
            }
            catch (Exception ex)
            {
                result.Errors.Add($"删除空文件夹失败：{Path.GetFileName(dir)}：{ex.Message}");
            }
        }
        return deleted;
    }

    private static bool NeedsCustom(OrganizeOptions options) =>
        options.Primary == OrganizeDimension.CustomCategory || options.Secondary == OrganizeDimension.CustomCategory;

    private static bool NeedsGeo(OrganizeOptions options) =>
        options.Primary == OrganizeDimension.GeoArea || options.Secondary == OrganizeDimension.GeoArea;

    /// <summary>按 GPS 把素材聚成片区：素材 id → 「城市-区县」目录名（没有 GPS 的不在表里）。</summary>
    private static Dictionary<string, string> BuildGeoFolders(IReadOnlyList<MediaAsset> assets, OrganizeOptions options)
    {
        var points = assets
            .Where(a => a.Latitude is >= -90 and <= 90 && a.Longitude is >= -180 and <= 180)
            .Select(a => new GeoPoint(a.Id, a.Latitude!.Value, a.Longitude!.Value))
            .ToList();

        return GeoClusterer.FolderNames(points, options.GeoRadiusMeters, options.GeoPlaceResolver);
    }

    private static string? PlanTarget(
        string targetDir,
        string fileName,
        OrganizeConflictPolicy policy,
        HashSet<string> reserved,
        out bool exists,
        out string? note)
    {
        exists = false;
        note = null;
        var candidate = Path.Combine(targetDir, fileName);

        switch (policy)
        {
            case OrganizeConflictPolicy.Skip:
                exists = File.Exists(candidate) || reserved.Contains(candidate);
                if (exists)
                {
                    note = "目标已存在，跳过";
                    return null;
                }
                reserved.Add(candidate);
                return candidate;

            case OrganizeConflictPolicy.Overwrite:
                exists = File.Exists(candidate);
                if (exists) note = "目标已存在，将覆盖";
                reserved.Add(candidate);
                return candidate;

            default: // Rename
                var unique = UniquePath(candidate, reserved);
                reserved.Add(unique);
                return unique;
        }
    }

    private static string UniquePath(string path, HashSet<string> reserved)
    {
        if (!File.Exists(path) && !reserved.Contains(path)) return path;

        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; i < 10_000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) && !reserved.Contains(candidate)) return candidate;
        }
        return path;
    }

    private static long SafeSize(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    // =================================================================================
    //  本地：执行 / 撤销
    // =================================================================================

    public async Task<OrganizeResult> ExecuteLocalAsync(
        OrganizePlan plan,
        IAssetStore? store,
        OrganizeOptions options,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var result = new OrganizeResult();
        var undo = new OrganizeUndoRecord
        {
            Kind = "local",
            Description = $"按「{options.Primary.Display()}」整理 {plan.FileCount} 个文件",
        };

        // 每个素材移动完成后统一回写索引（主文件 + 边车）
        var movedByAsset = new Dictionary<string, (string Path, List<string> Sidecars)>(StringComparer.Ordinal);
        var sourceDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int done = 0, total = plan.Entries.Count;
        foreach (var entry in plan.Entries)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(total == 0 ? 100 : done * 100 / total);
            done++;

            if (entry.Note is "目标已存在，跳过")
            {
                result.Skipped++;
                continue;
            }

            // 计划生成后源文件被同名素材/其他程序先搬走（或本就是重复登记）时跳过，不算失败
            if (!File.Exists(entry.SourcePath))
            {
                result.Skipped++;
                continue;
            }

            try
            {
                var targetDir = Path.GetDirectoryName(entry.TargetPath);
                if (!string.IsNullOrEmpty(targetDir)) Directory.CreateDirectory(targetDir);

                if (string.Equals(entry.SourcePath, entry.TargetPath, StringComparison.OrdinalIgnoreCase))
                {
                    result.Skipped++;
                    continue;
                }

                if (File.Exists(entry.TargetPath) && options.ConflictPolicy == OrganizeConflictPolicy.Overwrite)
                    File.Delete(entry.TargetPath);

                MoveFile(entry.SourcePath, entry.TargetPath);
                var sourceDir = Path.GetDirectoryName(entry.SourcePath);
                if (!string.IsNullOrWhiteSpace(sourceDir) &&
                    !string.Equals(sourceDir, Path.GetDirectoryName(entry.TargetPath), StringComparison.OrdinalIgnoreCase))
                    sourceDirs.Add(sourceDir);

                result.Moved++;
                if (!entry.IsSidecar) result.Bytes += entry.SizeBytes;

                undo.Items.Add(new OrganizeUndoItem
                {
                    From = entry.SourcePath,
                    To = entry.TargetPath,
                    AssetId = entry.IsSidecar ? null : entry.AssetId,
                });

                if (!entry.IsSidecar)
                {
                    movedByAsset[entry.AssetId] = (entry.TargetPath, new List<string>());
                }
                else if (movedByAsset.TryGetValue(entry.AssetId, out var moved))
                {
                    moved.Sidecars.Add(entry.TargetPath);
                }
            }
            catch (Exception ex)
            {
                result.Failed++;
                result.Errors.Add($"{entry.FileName}: {ex.Message}");
                Log.Warn($"整理移动失败 {entry.SourcePath}", ex);
            }
        }

        progress?.Report(100);

        // 回写索引库（路径 + 边车）
        if (store is not null && movedByAsset.Count > 0)
        {
            foreach (var (assetId, moved) in movedByAsset)
            {
                try
                {
                    plan.AssetRoots.TryGetValue(assetId, out var assetRoot);
                    var relative = RelativeToLibrary(moved.Path, !string.IsNullOrWhiteSpace(options.RootPath) ? options.RootPath : assetRoot);
                    // 除了本次跟随主文件移动的边车，也把目标目录里实际存在的同名边车写回索引；
                    // RAW+JPEG 共用边车时，第二个素材也能拿到新路径而不是残留旧路径。
                    var sidecars = new List<string>(moved.Sidecars);
                    if (options.IncludeSidecars)
                    {
                        foreach (var sidecar in SidecarsNextTo(moved.Path))
                            if (!sidecars.Any(existing => SameFullPath(existing, sidecar)))
                                sidecars.Add(sidecar);
                    }
                    IReadOnlyList<string>? sidecarsForIndex = options.IncludeSidecars || sidecars.Count > 0 ? sidecars : null;
                    await store.UpdateAssetPathAsync(assetId, moved.Path, relative,
                        sidecarsForIndex, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Warn($"整理后更新索引失败 {assetId}", ex);
                }
            }
        }

        // 删掉整理后变空的源文件夹（只删完全空的，且必须在媒体库根内）
        if (options.DeleteEmptySourceFolders && sourceDirs.Count > 0)
        {
            try
            {
                result.DeletedFolders = DeleteEmptySourceFolders(sourceDirs, plan.AssetRoots.Values, result);
            }
            catch (Exception ex)
            {
                Log.Warn("删除空源文件夹失败", ex);
            }
        }

        result.UndoAvailable = undo.Items.Count > 0;
        if (result.UndoAvailable) WriteUndo(undo);
        return result;
    }

    /// <summary>把绝对路径换算成相对媒体库根的路径（'/' 分隔）；根未知就返回 null。</summary>
    private static string? RelativeToLibrary(string fullPath, string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        try
        {
            var relative = Path.GetRelativePath(root!, fullPath);
            if (relative.StartsWith("..", StringComparison.Ordinal)) return null;
            return relative.Replace(Path.DirectorySeparatorChar, '/');
        }
        catch
        {
            return null;
        }
    }

    public bool CanUndo => File.Exists(UndoPath);

    public OrganizeUndoRecord? ReadUndo()
    {
        try
        {
            if (!File.Exists(UndoPath)) return null;
            var json = File.ReadAllText(UndoPath);
            return JsonSerializer.Deserialize<OrganizeUndoRecord>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            Log.Warn("读取整理撤销记录失败", ex);
            return null;
        }
    }

    public async Task<OrganizeResult> UndoLocalAsync(
        IAssetStore? store,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var record = ReadUndo();
        var result = new OrganizeResult();
        if (record is null || record.Kind != "local" || record.IsEmpty)
        {
            result.Errors.Add("没有可撤销的整理记录");
            return result;
        }

        int done = 0, total = record.Items.Count;
        for (int i = record.Items.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(total == 0 ? 100 : done * 100 / total);
            done++;

            var item = record.Items[i];
            try
            {
                if (!File.Exists(item.To)) continue;                 // 已被用户自己动过，跳过
                if (File.Exists(item.From)) { result.Skipped++; continue; }

                var dir = Path.GetDirectoryName(item.From);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                MoveFile(item.To, item.From);
                result.Moved++;

                if (store is not null && !string.IsNullOrEmpty(item.AssetId))
                {
                    var relative = RelativeToLibrary(item.From, null);
                    await store.UpdateAssetPathAsync(item.AssetId!, item.From, relative, null, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                result.Failed++;
                result.Errors.Add($"{Path.GetFileName(item.To)}: {ex.Message}");
            }
        }

        progress?.Report(100);
        try { File.Delete(UndoPath); } catch { }
        return result;
    }

    private void WriteUndo(OrganizeUndoRecord record)
    {
        try
        {
            var dir = Path.GetDirectoryName(UndoPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(UndoPath, JsonSerializer.Serialize(record, JsonOptions));
        }
        catch (Exception ex)
        {
            Log.Warn("写入整理撤销记录失败", ex);
        }
    }

    // =================================================================================
    //  云端：计划 / 执行 / 撤销
    // =================================================================================

    public ICloudStorage? CreateStorage(CloudTarget target) => _cloud?.CreateStorage(target);

    /// <summary>
    /// 云端整理计划：用本地索引库的元数据给云端文件算出目标目录。
    /// 在本地索引里找不到的云端文件会跳过（记进 Warnings），不会乱搬。
    /// </summary>
    public async Task<CloudOrganizePlan> BuildCloudPlanAsync(
        CloudTarget target,
        IReadOnlyList<MediaAsset> catalog,
        OrganizeOptions options,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var plan = new CloudOrganizePlan { TargetId = target.Id, TargetName = target.Name };
        if (_cloud is null)
        {
            plan.Warnings.Add("云同步服务不可用");
            return plan;
        }

        await using var storage = _cloud.CreateStorage(target);
        progress?.Report("正在列出云端文件…");
        var entries = await storage.ListAllAsync(null, ct).ConfigureAwait(false);
        var files = entries.Where(e => !e.IsDirectory).ToList();
        var remotePaths = new HashSet<string>(files.Select(e => NormalizeRel(e.RelativePath)), StringComparer.OrdinalIgnoreCase);

        // 本地索引：相对路径优先匹配，文件名兜底
        var byRelative = new Dictionary<string, MediaAsset>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in catalog)
        {
            if (!string.IsNullOrWhiteSpace(asset.RelativePath))
                byRelative[NormalizeRel(asset.RelativePath!)] = asset;
        }
        var byName = new Dictionary<string, MediaAsset>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in catalog)
            byName.TryAdd(asset.FileName, asset);

        var geoFolders = NeedsGeo(options) ? BuildGeoFolders(catalog, options) : null;

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = NormalizeRel(file.RelativePath);
            if (rel.StartsWith('.')) continue;

            if (!byRelative.TryGetValue(rel, out var asset) && !byName.TryGetValue(file.FileName, out asset))
            {
                plan.Warnings.Add($"云端文件没有本地元数据，已跳过：{rel}");
                continue;
            }

            string? customValue = null;
            if (NeedsCustom(options) && options.CustomValuesByAssetId is not null)
                options.CustomValuesByAssetId.TryGetValue(asset.Id, out customValue);

            string? geoValue = null;
            geoFolders?.TryGetValue(asset.Id, out geoValue);

            var category = ResolveCategoryPath(asset, options, customValue, geoValue);
            var to = string.IsNullOrEmpty(category) ? file.FileName : category + "/" + file.FileName;

            if (string.Equals(NormalizeRel(to), rel, StringComparison.OrdinalIgnoreCase)) continue;

            if (!reserved.Add(NormalizeRel(to)) || remotePaths.Contains(NormalizeRel(to)))
            {
                var unique = CloudUnique(to, remotePaths, reserved);
                reserved.Add(NormalizeRel(unique));
                to = unique;
            }

            plan.Entries.Add(new CloudOrganizeEntry(
                rel, to, file.FileName, category, file.SizeBytes,
                remotePaths.Contains(NormalizeRel(to))));
        }

        return plan;
    }

    private static string CloudUnique(string relative, HashSet<string> remotePaths, HashSet<string> reserved)
    {
        var slash = relative.LastIndexOf('/');
        var dir = slash >= 0 ? relative[..slash] : "";
        var name = slash >= 0 ? relative[(slash + 1)..] : relative;
        var ext = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        for (int i = 2; i < 10_000; i++)
        {
            var candidate = (dir.Length > 0 ? dir + "/" : "") + $"{stem} ({i}){ext}";
            if (!remotePaths.Contains(NormalizeRel(candidate)) && reserved.Add(NormalizeRel(candidate)))
                return candidate;
        }
        return relative;
    }

    public async Task<OrganizeResult> ExecuteCloudAsync(
        CloudTarget target,
        CloudOrganizePlan plan,
        OrganizeOptions options,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var result = new OrganizeResult();
        if (_cloud is null)
        {
            result.Errors.Add("云同步服务不可用");
            return result;
        }

        await using var storage = _cloud.CreateStorage(target);
        var undo = new OrganizeUndoRecord
        {
            Kind = "cloud",
            TargetId = target.Id,
            Description = $"云端按「{options.Primary.Display()}」整理 {plan.FileCount} 个文件",
        };

        int done = 0, total = plan.Entries.Count;
        foreach (var entry in plan.Entries)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(total == 0 ? 100 : done * 100 / total);
            done++;

            try
            {
                var slash = entry.RelativeTo.LastIndexOf('/');
                if (slash > 0)
                    await storage.EnsureFolderAsync(entry.RelativeTo[..slash], ct).ConfigureAwait(false);

                await storage.MoveAsync(entry.RelativeFrom, entry.RelativeTo, ct).ConfigureAwait(false);
                result.Moved++;
                result.Bytes += entry.SizeBytes;
                undo.Items.Add(new OrganizeUndoItem { From = entry.RelativeFrom, To = entry.RelativeTo });
            }
            catch (Exception ex)
            {
                result.Failed++;
                result.Errors.Add($"{entry.FileName}: {ex.Message}");
                Log.Warn($"云端整理移动失败 {entry.RelativeFrom}", ex);
            }
        }

        progress?.Report(100);
        result.UndoAvailable = undo.Items.Count > 0;
        if (result.UndoAvailable) WriteUndo(undo);
        return result;
    }

    public async Task<OrganizeResult> UndoCloudAsync(
        CloudTarget target,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var result = new OrganizeResult();
        var record = ReadUndo();
        if (record is null || record.Kind != "cloud" || record.IsEmpty || _cloud is null)
        {
            result.Errors.Add("没有可撤销的云端整理记录");
            return result;
        }

        await using var storage = _cloud.CreateStorage(target);
        for (int i = record.Items.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var item = record.Items[i];
            try
            {
                var slash = item.From.LastIndexOf('/');
                if (slash > 0) await storage.EnsureFolderAsync(item.From[..slash], ct).ConfigureAwait(false);
                await storage.MoveAsync(item.To, item.From, ct).ConfigureAwait(false);
                result.Moved++;
            }
            catch (Exception ex)
            {
                result.Failed++;
                result.Errors.Add($"{item.From}: {ex.Message}");
            }
        }

        try { File.Delete(UndoPath); } catch { }
        return result;
    }

    // =================================================================================
    //  工具
    // =================================================================================

    private static string NormalizeRel(string path) => path.Replace('\\', '/').TrimStart('/');

    private static void MoveFile(string source, string target)
    {
        try
        {
            File.Move(source, target, overwrite: false);
        }
        catch (IOException)
        {
            // 跨卷/被占用：先复制再删源，保证不丢文件
            File.Copy(source, target, overwrite: false);
            File.Delete(source);
        }
    }
}