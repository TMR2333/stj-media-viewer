using StjMediaViewer.Core.Models;

namespace StjMediaViewer.SelfCheck;

public static partial class Program
{
    /// <summary>
    /// 筛选面板的可选值必须跟着数据走：
    ///  - 主题为空时能用「未填写」筛选；
    ///  - 新写入的主题/影调要立刻出现在分面里（之前只建一次选项，导致"拍摄主题不能筛选"）。
    /// </summary>
    private static async Task CheckFacetRefresh(Services s)
    {
        var all = await s.Store.QueryAsync(new AssetQuery { Limit = 0 });
        var facets = await s.Store.GetFacetsAsync(new AssetQuery { Limit = 0 });

        // 分面按"素材"计数：RAW+JPG 同组算一张（group_id 相同只计一次）
        static string PairKey(MediaAsset a) =>
            string.IsNullOrEmpty(a.GroupId) ? "a:" + a.Id : "g:" + a.GroupId;
        static bool ThemeEmpty(MediaAsset a) =>
            string.IsNullOrWhiteSpace(a.Theme) && (a.Themes is null || a.Themes.Count == 0);

        int emptyThemePairs = all.Where(ThemeEmpty).Select(PairKey).Distinct(StringComparer.Ordinal).Count();
        var facets2 = facets;
        Check("分面：主题未填写计数（配对算一张）", facets2.ThemeUnsetCount == emptyThemePairs,
              $"{facets2.ThemeUnsetCount} vs {emptyThemePairs}");

        int emptyTheme = all.Count(a => string.IsNullOrWhiteSpace(a.Theme));

        var unsetQuery = new AssetQuery { Limit = 0 };
        unsetQuery.Themes.Add("__unset__");
        var unset = await s.Store.QueryAsync(unsetQuery);
        Check("筛选：未填写主题", unset.Count == emptyTheme && unset.All(a => string.IsNullOrWhiteSpace(a.Theme)),
              $"{unset.Count} 条（应为 {emptyTheme}）");

        var withTheme = all.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Theme));
        if (withTheme is not null)
        {
            var mixed = new AssetQuery { Limit = 0 };
            mixed.Themes.Add("__unset__");
            mixed.Themes.Add(withTheme.Theme!);
            var rows = await s.Store.QueryAsync(mixed);
            var expect = emptyTheme + all.Count(a => a.Theme == withTheme.Theme);
            Check("筛选：主题与未填写并集", rows.Count == expect, $"{rows.Count} 条（应为 {expect}）");
        }

        var target = all.FirstOrDefault(a => string.IsNullOrWhiteSpace(a.Theme));
        if (target is null) return;
        const string newTheme = "city";
        await s.Store.ApplyBatchEditAsync(new[] { target.Id }, new BatchEditPatch { Theme = newTheme });
        var after = await s.Store.GetFacetsAsync(new AssetQuery { Limit = 0 });
        Check("分面：新主题立即出现", after.ByTheme.ContainsKey(newTheme),
              string.Join("/", after.ByTheme.Keys));
        var allAfter = await s.Store.QueryAsync(new AssetQuery { Limit = 0 });
        int themeUnsetAfter = allAfter.Where(ThemeEmpty).Select(PairKey).Distinct(StringComparer.Ordinal).Count();
        int toneUnsetAfter = allAfter.Where(a => string.IsNullOrWhiteSpace(a.Tone))
            .Select(PairKey).Distinct(StringComparer.Ordinal).Count();
        Check("分面：未填写计数（编辑后重算，配对算一张）", after.ThemeUnsetCount == themeUnsetAfter,
              $"{after.ThemeUnsetCount}（应为 {themeUnsetAfter}）");
        Check("分面：影调未填写计数（配对算一张）", after.ToneUnsetCount == toneUnsetAfter,
              $"{after.ToneUnsetCount} vs {toneUnsetAfter}");
    }
}
