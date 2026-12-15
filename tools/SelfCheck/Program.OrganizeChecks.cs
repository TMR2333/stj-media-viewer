using StjMediaViewer.Core.Abstractions;
using StjMediaViewer.Core.Cloud;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Write;

namespace StjMediaViewer.SelfCheck;

public static partial class Program
{
    /// <summary>
    /// 文件整理：本地真实文件按分类移动 → 索引路径更新 → 撤销；云端 MOVE；群组作者名与来源标记。
    /// </summary>
    private static async Task CheckOrganize(Services s, string tempData)
    {
        var roots = await s.Library.GetLibrariesAsync();
        var libraryRoot = roots.FirstOrDefault()?.Path;
        if (string.IsNullOrEmpty(libraryRoot) || !Directory.Exists(libraryRoot))
        {
            Warn("没有可用媒体库，跳过整理检查");
            return;
        }

        // 复制几份样本文件到临时库，避免动到仓库里的样本
        var tempLib = Path.Combine(tempData, "organize-lib");
        Directory.CreateDirectory(tempLib);
        var sourceFiles = Directory.EnumerateFiles(libraryRoot, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) && File.Exists(f) &&
                        new FileInfo(f).Length > 4096 &&
                        !Path.GetFileName(f).Contains("broken", StringComparison.OrdinalIgnoreCase))
            .Take(3)
            .ToList();
        if (sourceFiles.Count == 0) { Warn("样本里没有 JPG，跳过整理检查"); return; }

        var sourceDir = Path.Combine(tempLib, "src");
        Directory.CreateDirectory(sourceDir);
        foreach (var file in sourceFiles)
            File.Copy(file, Path.Combine(sourceDir, Path.GetFileName(file)), overwrite: true);

        var lib = await s.Library.AddLibraryAsync(tempLib);
        await s.Library.ScanLibraryAsync(lib, new ScanOptions { ComputeQuickHash = false }, new Progress<ScanProgress>(_ => { }));

        var assets = await s.Store.QueryAsync(new AssetQuery { LibraryId = lib.Id, Limit = 0 });
        Check("整理：临时库已入库", assets.Count >= 1, $"{assets.Count} 条");
        if (assets.Count == 0) return;

        // 边车只存在于磁盘、没登记进索引（用户遇到的情况）：整理计划也必须带上它
        var sidecarOwner = assets[0];
        var diskSidecar = sidecarOwner.FullPath + ".xmp";
        File.WriteAllText(diskSidecar, "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"></x:xmpmeta>");

        var organizer = new OrganizerService(tempData);

        // 三级目录：设备 / 年月 / 月份 → 三个目录层级；重复维度只保留一层
        var threeLevel = OrganizerService.CategoryPathFor(assets[0], new OrganizeOptions
        {
            Primary = OrganizeDimension.Device,
            Secondary = OrganizeDimension.YearMonth,
            Tertiary = OrganizeDimension.Month,
        });
        Check("整理：三级目录生成三段路径",
              threeLevel.Count(c => c == '/') == 2,
              threeLevel);

        var deduped = OrganizerService.CategoryPathFor(assets[0], new OrganizeOptions
        {
            Primary = OrganizeDimension.Year,
            Secondary = OrganizeDimension.Year,
            Tertiary = OrganizeDimension.Month,
        });
        Check("整理：同一维度重复选只保留一层",
              deduped.Count(c => c == '/') == 1,
              deduped);

        // AI 整理：一次选择展开成「AI 主题 / 影调」两层；没分析的归「未分析」
        var aiAsset = new MediaAsset
        {
            Id = "ai-org-1", LibraryId = lib.Id, FullPath = assets[0].FullPath, FileName = assets[0].FileName,
            Kind = MediaKind.Image, FormatCode = "JPG",
        };
        aiAsset.SetThemes(new[] { "portrait" });
        aiAsset.Tone = "lowkey";
        var aiPath = OrganizerService.CategoryPathFor(aiAsset, new OrganizeOptions { Primary = OrganizeDimension.AiCategory });
        Check("AI 整理：主题/影调两层目录", aiPath == "人像/低调", aiPath);

        var unknownAi = new MediaAsset
        {
            Id = "ai-org-2", LibraryId = lib.Id, FullPath = assets[0].FullPath, FileName = assets[0].FileName,
            Kind = MediaKind.Image, FormatCode = "JPG",
        };
        var unknownPath = OrganizerService.CategoryPathFor(unknownAi, new OrganizeOptions { Primary = OrganizeDimension.AiCategory });
        Check("AI 整理：没分析的归未分析", unknownPath == "未分析/未分类影调", unknownPath);

        // 排除部分素材并生成独立文件夹：选中的具体分类各自进独立文件夹，其余照常按 年/月
        var special = new MediaAsset
        {
            Id = "split-1", LibraryId = lib.Id, FullPath = Path.Combine(tempLib, "special", "a.jpg"), FileName = "a.jpg",
            Kind = MediaKind.Image, FormatCode = "JPG", Country = "中国",
            CapturedAt = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.FromHours(8)),
        };
        var normal = new MediaAsset
        {
            Id = "split-2", LibraryId = lib.Id, FullPath = Path.Combine(tempLib, "normal", "b.jpg"), FileName = "b.jpg",
            Kind = MediaKind.Image, FormatCode = "JPG", Country = "日本",
            CapturedAt = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.FromHours(8)),
        };
        var splitOptions = new OrganizeOptions
        {
            Primary = OrganizeDimension.Year,
            Secondary = OrganizeDimension.Month,
            ExcludeDimension = OrganizeDimension.Country,
            ExcludedCategoryValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "中国" },
        };
        var splitPath = OrganizerService.ResolveCategoryPath(special, splitOptions);
        var normalPath = OrganizerService.ResolveCategoryPath(normal, splitOptions);
        Check("整理：选中的排除分类进独立文件夹", splitPath == "中国", splitPath);
        Check("整理：未选中排除分类的素材照常按 年/月 分类", normalPath == "2026/11", normalPath);
        var customSplitOptions = new OrganizeOptions
        {
            Primary = OrganizeDimension.Year,
            Secondary = OrganizeDimension.Month,
            ExcludeDimension = OrganizeDimension.CustomCategory,
            ExcludeCustomDimensionName = "记录",
            ExcludedCategoryValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "卓越" },
            ExcludeCustomValuesByAssetId = new Dictionary<string, string> { ["split-1"] = "卓越", ["split-2"] = "植物园" },
        };
        Check("整理：自定义类别按勾选的具体值进独立文件夹",
              OrganizerService.ResolveCategoryPath(special, customSplitOptions) == "卓越");
        Check("整理：自定义类别未勾选的值不排除",
              OrganizerService.ResolveCategoryPath(normal, customSplitOptions) == "2026/11");

        // 拍摄地点命名：可分别开关 国家 / 省份 / 地区
        var placeAsset = new MediaAsset
        {
            Id = "place-1", LibraryId = lib.Id, FullPath = normal.FullPath, FileName = "b.jpg",
            Kind = MediaKind.Image, FormatCode = "JPG", Country = "中国", Province = "河北", City = "石家庄",
        };
        var placeAll = OrganizerService.CategoryPathFor(placeAsset, new OrganizeOptions { Primary = OrganizeDimension.City });
        var placeShort = OrganizerService.CategoryPathFor(placeAsset, new OrganizeOptions
        {
            Primary = OrganizeDimension.City,
            IncludeCountryInPlaceName = false,
            IncludeProvinceInPlaceName = false,
        });
        var placeNone = OrganizerService.CategoryPathFor(placeAsset, new OrganizeOptions
        {
            Primary = OrganizeDimension.City,
            IncludeCountryInPlaceName = false,
            IncludeProvinceInPlaceName = false,
            IncludeCityInPlaceName = false,
        });
        Check("整理：拍摄地点默认显示 国家_省份_地区", placeAll == "中国_河北_石家庄", placeAll);
        Check("整理：拍摄地点可隐藏国家与省份", placeShort == "石家庄", placeShort);
        Check("整理：拍摄地点三层全隐藏时为未标注地点", placeNone == "未标注地点", placeNone);

        // 清理失效记录：磁盘上已不存在的素材应从索引里删掉
        var ghostFile = Path.Combine(tempLib, "ghost-file.jpg");
        File.Copy(assets[0].FullPath, ghostFile, overwrite: true);
        await s.Store.UpsertManyAsync(new[] { NewAsset("ghost-1", lib.Id, ghostFile, "ghost-file.jpg") });
        File.Delete(ghostFile);
        var purged = await s.Library.PurgeMissingAsync(lib.Id);
        var ghostGone = (await s.Store.GetByIdsAsync(new[] { "ghost-1" })).Count == 0;
        Check("整理：清理失效索引记录", purged >= 1 && ghostGone, $"删除 {purged} 条");

        var options = new OrganizeOptions { Primary = OrganizeDimension.Device };
        var rootMap = new Dictionary<string, string>(StringComparer.Ordinal) { [lib.Id] = tempLib };

        var plan = organizer.BuildLocalPlan(assets, rootMap, options);
        Check("整理：计划非空", plan.FileCount >= 1, $"{plan.FileCount} 个文件");
        Check("整理：目标在设备目录下",
              plan.Entries.Where(e => !e.IsSidecar).All(e => e.CategoryPath.Length > 0 &&
                  e.TargetPath.Contains(e.CategoryPath.Replace('/', Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)),
              plan.Entries.FirstOrDefault(e => !e.IsSidecar)?.TargetPath ?? "");

        Check("整理：磁盘上的边车进计划",
              plan.Entries.Any(e => e.IsSidecar && string.Equals(e.SourcePath, diskSidecar, StringComparison.OrdinalIgnoreCase)),
              $"{plan.SidecarCount} 个边车");

        var result = await organizer.ExecuteLocalAsync(plan, s.Store, options);
        Check("整理：执行成功", result.Moved >= 1 && result.Failed == 0, result.Summary);
        Check("整理：边车跟着主文件走",
              plan.Entries.Where(e => e.IsSidecar).All(e => !File.Exists(e.SourcePath) && File.Exists(e.TargetPath)),
              $"{plan.SidecarCount} 个边车");
        Check("整理：源目录还有没整理的文件就保留（安全）", Directory.Exists(sourceDir),
              "src 里还有隐藏/未入库文件，必须保留");
        Check("整理：文件真的被移动了",
              plan.Entries.Where(e => !e.IsSidecar).All(e => !File.Exists(e.SourcePath) && File.Exists(e.TargetPath)));

        var moved = await s.Store.QueryAsync(new AssetQuery { LibraryId = lib.Id, Limit = 0 });
        var movedAsset = moved.FirstOrDefault(a => a.Id == assets[0].Id) ?? moved.First();
        Check("整理：索引路径已更新", File.Exists(movedAsset.FullPath), movedAsset.FullPath);
        // 路径更新同步文件名：整理重名会加 " (2)"，file_name 必须跟着改
        var renameAsset = NewAsset("rename-1", lib.Id, Path.Combine(tempLib, "rename-a.jpg"), "rename-a.jpg");
        File.Copy(plan.Entries.First(e => !e.IsSidecar).TargetPath, renameAsset.FullPath, overwrite: true);
        await s.Store.UpsertManyAsync(new[] { renameAsset });
        var renamedPath = Path.Combine(tempLib, "rename-a (2).jpg");
        await s.Store.UpdateAssetPathAsync("rename-1", renamedPath, "rename-a (2).jpg");
        var afterRename = (await s.Store.GetByIdsAsync(new[] { "rename-1" })).FirstOrDefault();
        Check("整理：路径更新同步文件名", afterRename?.FileName == "rename-a (2).jpg",
              $"{afterRename?.FileName}");

        Check("整理：相对路径已更新", !string.IsNullOrEmpty(movedAsset.RelativePath), movedAsset.RelativePath ?? "");

        // 撤销
        Check("整理：有撤销记录", organizer.CanUndo);
        var undo = await organizer.UndoLocalAsync(s.Store);
        Check("整理：撤销成功", undo.Moved >= 1 && undo.Failed == 0, undo.Summary);
        Check("整理：撤销后文件回到原位",
              plan.Entries.Where(e => !e.IsSidecar).All(e => File.Exists(e.SourcePath) && !File.Exists(e.TargetPath)));
        Check("整理：撤销后索引路径恢复",
              (await s.Store.GetByIdsAsync(new[] { assets[0].Id })).FirstOrDefault()?.FullPath == assets[0].FullPath);

        // 专门造一个"会被搬空"的源目录：手工登记 1 个 JPG（避免扫描去重干扰）
        var cleanSrc = Path.Combine(tempLib, "clean-src");
        Directory.CreateDirectory(cleanSrc);
        var cleanFile = Path.Combine(cleanSrc, "CLEAN_SRC_0001.jpg");
        var altSample = sourceFiles.LastOrDefault() ?? plan.Entries.First(e => !e.IsSidecar).TargetPath;
        File.Copy(altSample, cleanFile, overwrite: true);
        var cleanAsset = NewAsset("clean-src-1", lib.Id, cleanFile, "CLEAN_SRC_0001.jpg");
        await s.Store.UpsertManyAsync(new[] { cleanAsset });
        cleanAsset = (await s.Store.GetByIdsAsync(new[] { cleanAsset.Id })).FirstOrDefault() ?? cleanAsset;

        var cleanOptions = new OrganizeOptions { Primary = OrganizeDimension.Kind, DeleteEmptySourceFolders = true };
        var cleanPlan = organizer.BuildLocalPlan(new[] { cleanAsset }, rootMap, cleanOptions);
        var cleanResult = await organizer.ExecuteLocalAsync(cleanPlan, s.Store, cleanOptions);
        Check("整理：搬空后的源文件夹被删除",
              !Directory.Exists(cleanSrc) && cleanResult.DeletedFolders >= 1 && cleanResult.Failed == 0,
              $"plan={cleanPlan.FileCount} moved={cleanResult.Moved} deleted={cleanResult.DeletedFolders} exists={Directory.Exists(cleanSrc)}");

        // RAW+JPEG 同名共用一份边车：计划只能登记一次，执行不能因重复搬运报失败，两份索引都要指向新边车
        var sharedSrc = Path.Combine(tempLib, "shared-src");
        Directory.CreateDirectory(sharedSrc);
        var sharedJpg = Path.Combine(sharedSrc, "SHARED_0001.JPG");
        var sharedRaw = Path.Combine(sharedSrc, "SHARED_0001.ARW");
        var sharedXmp = Path.Combine(sharedSrc, "SHARED_0001.xmp");
        File.Copy(sourceFiles[0], sharedJpg, overwrite: true);
        File.Copy(sharedJpg, sharedRaw, overwrite: true);
        File.WriteAllText(sharedXmp, "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"></x:xmpmeta>");
        var sharedA = NewAsset("shared-1", lib.Id, sharedJpg, "SHARED_0001.JPG");
        var sharedB = NewAsset("shared-2", lib.Id, sharedRaw, "SHARED_0001.ARW");
        sharedA.Sidecars.Add(sharedXmp);
        sharedB.Sidecars.Add(sharedXmp);
        await s.Store.UpsertManyAsync(new[] { sharedA, sharedB });
        sharedA = (await s.Store.GetByIdsAsync(new[] { sharedA.Id })).FirstOrDefault() ?? sharedA;
        sharedB = (await s.Store.GetByIdsAsync(new[] { sharedB.Id })).FirstOrDefault() ?? sharedB;
        var sharedOptions = new OrganizeOptions { Primary = OrganizeDimension.Kind };
        var sharedPlan = organizer.BuildLocalPlan(new[] { sharedA, sharedB }, rootMap, sharedOptions);
        var sharedSidecarEntries = sharedPlan.Entries.Count(e => e.IsSidecar &&
            string.Equals(e.SourcePath, sharedXmp, StringComparison.OrdinalIgnoreCase));
        Check("整理：RAW+JPEG 共用边车只登记一次", sharedSidecarEntries == 1, $"{sharedSidecarEntries} 条");
        var sharedResult = await organizer.ExecuteLocalAsync(sharedPlan, s.Store, sharedOptions);
        Check("整理：共用边车执行无重复搬运失败", sharedResult.Failed == 0, sharedResult.Summary);
        var sharedUpdated = await s.Store.GetByIdsAsync(new[] { "shared-1", "shared-2" });
        var sharedTargetXmp = Path.Combine(tempLib, "图片", "SHARED_0001.xmp");
        Check("整理：共用边车同步写入两份素材索引",
              sharedUpdated.Count == 2 && sharedUpdated.All(a =>
                  a.Sidecars.Any(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(sharedTargetXmp), StringComparison.OrdinalIgnoreCase))),
              string.Join(" | ", sharedUpdated.Select(a => $"{a.FileName}:{string.Join(",", a.Sidecars)}")));


        // ---------------- 云端整理（LocalFolder 适配器当"云盘"） ----------------
        var cloudRoot = Path.Combine(tempData, "organize-cloud");
        Directory.CreateDirectory(cloudRoot);
        var cloudFile = assets[0];
        var remoteRelative = cloudFile.RelativePath ?? Path.GetFileName(cloudFile.FullPath);
        var remotePath = Path.Combine(cloudRoot, remoteRelative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(remotePath)!);
        File.WriteAllText(remotePath, "cloud copy");

        var target = new CloudTarget
        {
            Id = "selfcheck-cloud",
            Name = "自检云盘",
            Kind = CloudProviderKind.LocalFolder,
            LocalFolderPath = tempLib,
            RemoteFolderPath = cloudRoot,
        };
        var cloudService = new CloudSyncService(store: s.Store, xmp: s.Xmp);
        var organizerCloud = new OrganizerService(tempData, cloudService);
        var catalog = await s.Store.QueryAsync(new AssetQuery { Limit = 0 });
        var cloudPlan = await organizerCloud.BuildCloudPlanAsync(target, catalog, new OrganizeOptions
        {
            Primary = OrganizeDimension.Device,
        });
        Check("云端整理：计划非空", cloudPlan.FileCount >= 1, $"{cloudPlan.FileCount} 个文件");
        if (cloudPlan.FileCount > 0)
        {
            var cloudResult = await organizerCloud.ExecuteCloudAsync(target, cloudPlan, new OrganizeOptions { Primary = OrganizeDimension.Device });
            Check("云端整理：MOVE 成功", cloudResult.Moved >= 1 && cloudResult.Failed == 0, cloudResult.Summary);
            var movedTo = Path.Combine(cloudRoot, cloudPlan.Entries[0].RelativeTo.Replace('/', Path.DirectorySeparatorChar));
            Check("云端整理：文件真被移动", File.Exists(movedTo));
            var cloudUndo = await organizerCloud.UndoCloudAsync(target);
            Check("云端整理：撤销成功", cloudUndo.Moved >= 1 && cloudUndo.Failed == 0, cloudUndo.Summary);
            Check("云端整理：撤销后回到原位", File.Exists(remotePath));
        }

        // ---------------- 群组作者名 + 来源标记 ----------------
        var syncRoot = Path.Combine(tempData, "group-local");
        Directory.CreateDirectory(syncRoot);
        var groupSource = assets[0].FullPath;
        if (File.Exists(groupSource))
        {
            File.Copy(groupSource, Path.Combine(syncRoot, Path.GetFileName(groupSource)), overwrite: true);
            var groupTarget = new CloudTarget
            {
                Id = "selfcheck-group",
                Name = "群组云盘",
                Kind = CloudProviderKind.LocalFolder,
                LocalFolderPath = syncRoot,
                RemoteFolderPath = Path.Combine(tempData, "group-remote"),
                GroupEnabled = true,
                AuthorName = "苏俊宇",
                Direction = CloudSyncDirection.UploadOnly,
            };
            Directory.CreateDirectory(groupTarget.RemoteFolderPath!);

            var report = await cloudService.SyncAsync(groupTarget);
            Check("群组：同步完成", report.Failed == 0, report.Summary);

            var manifest = Path.Combine(groupTarget.RemoteFolderPath!, CloudSyncService.AuthorManifestName);
            Check("群组：云端作者清单已写入", File.Exists(manifest));
            if (File.Exists(manifest))
            {
                var json = await File.ReadAllTextAsync(manifest);
                bool hasAuthor = false;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("authors", out var map))
                        hasAuthor = map.EnumerateObject().Any(p => p.Value.GetString() == "苏俊宇");
                }
                catch { }
                Check("群组：作者清单含用户名", hasAuthor, json[..Math.Min(120, json.Length)]);
            }
        }

        // 来源标记：「来自 xx 云同步」的筛选与分面
        var originAsset = (await s.Store.QueryAsync(new AssetQuery { Limit = 1 })).FirstOrDefault();
        if (originAsset is not null)
        {
            await s.Store.UpdateAssetMetaByPathAsync(originAsset.FullPath, origin: "群组云盘");
            var byOrigin = new AssetQuery { Limit = 0 };
            byOrigin.Origins.Add("群组云盘");
            Check("来源：按云同步来源筛选命中", (await s.Store.QueryAsync(byOrigin)).Any(a => a.Id == originAsset.Id));
            var facets = await s.Store.GetFacetsAsync(new AssetQuery { Limit = 0 });
            Check("来源：分面里有该来源", facets.ByOrigin.ContainsKey("群组云盘"),
                  string.Join("/", facets.ByOrigin.Keys));
            Check("来源：本地文件计数", facets.OriginUnsetCount >= 1, $"{facets.OriginUnsetCount}");

            var localOnly = new AssetQuery { Limit = 0 };
            localOnly.Origins.Add("__unset__");
            Check("来源：本地文件筛选可用", (await s.Store.QueryAsync(localOnly)).All(a => string.IsNullOrEmpty(a.Origin)));
        }
    }
}