// XMP 边车清理：把"一张照片多个 xmp"收敛成规范的一份。
//
// 规则（保守，不合并内容有差异的边车）：
//   1) 删除纯垃圾：*.xmp.bak、*.xmp.xmp、*.xmp.xmp.bak、*.xmp.xmp.xmp*（递归链）
//   2) 只有 stem.EXT.xmp（旧命名）而没 stem.xmp 时，重命名为 stem.xmp（RAW+JPG 共用一份）
//   3) stem.xmp 与 stem.EXT.xmp 同时存在：
//        - 内容（去空白后）相同 → 删除旧命名的 stem.EXT.xmp
//        - 内容不同 → 两份都保留，计入"需人工确认"，绝不自动删
//
// 用法：XmpCleanup --path "G:\媒体\图片" [--path ...] [--apply]
//       不带 --apply 时只预览。

var roots = new List<string>();
var apply = args.Any(a => a.Equals("--apply", StringComparison.OrdinalIgnoreCase));
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--path" && i + 1 < args.Length) roots.Add(args[++i]);
    else if (!args[i].StartsWith("--")) roots.Add(args[i]);
}
if (roots.Count == 0)
{
    Console.WriteLine("用法：XmpCleanup --path <目录> [--path ...] [--apply]");
    return 1;
}

var mediaExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    ".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".tif", ".tiff", ".bmp", ".gif",
    ".arw", ".srf", ".sr2", ".cr2", ".cr3", ".nef", ".nrw", ".raf", ".orf", ".rw2",
    ".pef", ".srw", ".x3f", ".dng", ".iiq", ".mos", ".gpr", ".3fr",
    ".mp4", ".mov", ".m4v", ".mkv", ".avi", ".mxf", ".wav", ".flac", ".mp3", ".m4a",
};

long deletedBak = 0, deletedRecursive = 0, deletedDup = 0, renamed = 0, keptDiff = 0, canonical = 0;
var dirsWithXmp = 0;
var samples = new List<string>();
var applySamples = new List<string>();

foreach (var root in roots)
{
    if (!Directory.Exists(root)) { Console.WriteLine($"跳过不存在的目录：{root}"); continue; }
    foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Prepend(root))
    {
        string[] files;
        try { files = Directory.GetFiles(dir); } catch { continue; }
        var xmps = files.Where(f => f.Contains(".xmp", StringComparison.OrdinalIgnoreCase)).ToList();
        if (xmps.Count == 0) continue;
        dirsWithXmp++;

        // 先删垃圾
        foreach (var x in xmps.ToList())
        {
            var name = Path.GetFileName(x);
            var lower = name.ToLowerInvariant();
            if (lower.EndsWith(".xmp.bak"))
            {
                deletedBak++;
                if (apply) { TryDelete(x); applySamples.Add("delete " + x); }
                xmps.Remove(x);
            }
            else if (lower.Contains(".xmp.xmp"))
            {
                deletedRecursive++;
                if (apply) { TryDelete(x); applySamples.Add("delete " + x); }
                xmps.Remove(x);
            }
        }

        // 按 stem 归组：stem.xmp 与 stem.EXT.xmp 视为同一张照片
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in xmps)
        {
            var name = Path.GetFileName(x);
            if (!name.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase)) continue;
            var stem = name[..^4]; // 去掉 .xmp
            var ext = Path.GetExtension(stem);
            var isLegacy = mediaExts.Contains(ext);
            if (isLegacy) stem = stem[..^ext.Length];
            var key = Path.Combine(dir, stem).ToLowerInvariant();
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new();
            list.Add(x);
        }

        foreach (var (key, list) in groups)
        {
            var canonicalPath = key + ".xmp";
            var hasCanonical = list.Any(p => p.Equals(canonicalPath, StringComparison.OrdinalIgnoreCase));
            if (hasCanonical) canonical++;
            if (!hasCanonical && list.Count == 1)
            {
                var only = list[0];
                var dest = Path.ChangeExtension(only, ".xmp"); // stem.xmp
                if (string.Equals(dest, only, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(dest)) continue;
                renamed++;
                if (apply) { TryMove(only, dest); applySamples.Add($"rename {only} -> {dest}"); }
                continue;
            }
            if (!hasCanonical && list.Count > 1)
            {
                // 两份旧命名都不是规范名：挑一份当规范，其余保留待人工
                keptDiff += list.Count;
                if (samples.Count < 20) samples.Add("多份旧命名：" + string.Join(" | ", list.Select(Path.GetFileName)));
                continue;
            }

            // 有规范名：旧命名的 stem.EXT.xmp 若内容等价就删掉
            foreach (var legacy in list.Where(p => !p.Equals(canonicalPath, StringComparison.OrdinalIgnoreCase)))
            {
                if (ContentEqual(legacy, canonicalPath))
                {
                    deletedDup++;
                    if (apply) { TryDelete(legacy); applySamples.Add("delete dup " + legacy); }
                }
                else
                {
                    keptDiff++;
                    if (samples.Count < 20) samples.Add($"内容不同（保留）：{Path.GetFileName(legacy)}");
                }
            }
        }
    }
}

Console.WriteLine($"目录（含 xmp）：{dirsWithXmp}");
Console.WriteLine($"规范份数（stem.xmp）：{canonical}");
Console.WriteLine($"删除 .xmp.bak：{deletedBak}；删除递归 .xmp.xmp*：{deletedRecursive}；删除内容重复的旧命名：{deletedDup}");
Console.WriteLine($"重命名旧命名为 stem.xmp：{renamed}");
Console.WriteLine($"内容不同/多份旧命名（保留，需人工确认）：{keptDiff}");
if (samples.Count > 0)
{
    Console.WriteLine("样例：");
    foreach (var s in samples) Console.WriteLine("  " + s);
}
Console.WriteLine(apply ? "已应用。" : "预览模式（未改动任何文件）；确认后加 --apply。");
return 0;

static bool ContentEqual(string a, string b)
{
    try
    {
        static string Norm(string p) =>
            new string(File.ReadAllText(p).Where(c => !char.IsWhiteSpace(c)).ToArray());
        return Norm(a) == Norm(b);
    }
    catch { return false; }
}

static void TryDelete(string path)
{
    try { File.Delete(path); } catch (Exception ex) { Console.WriteLine($"  删除失败 {path}: {ex.Message}"); }
}

static void TryMove(string from, string to)
{
    try { File.Move(from, to); } catch (Exception ex) { Console.WriteLine($"  重命名失败 {from}: {ex.Message}"); }}
