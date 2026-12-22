using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using StjMediaViewer.Core.Write;
using Microsoft.UI.Xaml;

namespace StjMediaViewer.App.ViewModels;

/// <summary>计划预览里的一行。</summary>
public sealed record OrganizePreviewRow(
    string Source,
    string Target,
    string Category,
    string? Note,
    bool IsSidecar);

public sealed record OrganizeSourceOption(string Title, string Id, string Detail, bool IsCloud);

/// <summary>整理页「排除部分素材」里可勾选的一个具体分类。</summary>
public sealed partial class ExcludeValueOption : ObservableObject
{
    private readonly Action _onChanged;
    public string Value { get; }
    public string Display { get; }
    public int Count { get; }

    [ObservableProperty] private bool _isSelected;

    public ExcludeValueOption(string value, int count, bool isSelected, Action onChanged)
    {
        Value = value;
        Count = count;
        Display = $"{value}（{count}）";
        _onChanged = onChanged;
        _isSelected = isSelected;
    }

    partial void OnIsSelectedChanged(bool value) => _onChanged();
}

/// <summary>整理页：按设备/年份/城市等分类，把磁盘上（或云端）的文件真正移动进对应文件夹。</summary>
public sealed partial class OrganizeViewModel : ObservableObject
{
    private readonly OrganizerService _organizer = AppServices.Organizer;

    public ObservableCollection<OrganizeSourceOption> Sources { get; } = new();
    public ObservableCollection<string> DimensionChoices { get; } = new();
    public ObservableCollection<string> SecondaryChoices { get; } = new();
    public ObservableCollection<string> TertiaryChoices { get; } = new();
    public ObservableCollection<OrganizePreviewRow> PreviewRows { get; } = new();
    public ObservableCollection<string> ExcludeDimensionChoices { get; } = new();
    public ObservableCollection<ExcludeValueOption> ExcludeValueOptions { get; } = new();

    private OrganizePlan? _localPlan;
    private CloudOrganizePlan? _cloudPlan;

    public OrganizeViewModel()
    {
        DimensionChoices.Add("不分类");
        SecondaryChoices.Add("不分类");
        TertiaryChoices.Add("不分类");
        foreach (var dimension in OrganizeDimensions.All)
        {
            var label = dimension.Display();
            DimensionChoices.Add(label);
            SecondaryChoices.Add(label);
            TertiaryChoices.Add(label);
            if (dimension != OrganizeDimension.GeoArea)
                ExcludeDimensionChoices.Add(label);
        }

        SelectedPrimaryIndex = 1;   // 默认「拍摄设备」
        SelectedSourceIndex = 0;
    }

    // ---------------- 来源 ----------------
    [ObservableProperty] private int _selectedSourceIndex;
    [ObservableProperty] private bool _isCloudSource;
    [ObservableProperty] private string _sourceDetail = "";

    public Visibility LocalOptionsVisibility => IsCloudSource ? Visibility.Collapsed : Visibility.Visible;
    public Visibility CloudOptionsVisibility => IsCloudSource ? Visibility.Visible : Visibility.Collapsed;

    partial void OnIsCloudSourceChanged(bool value)
    {
        OnPropertyChanged(nameof(LocalOptionsVisibility));
        OnPropertyChanged(nameof(CloudOptionsVisibility));
        PreviewRows.Clear();
        ClearPlans();
        Status = "";
    }

    partial void OnSelectedSourceIndexChanged(int value)
    {
        if (value < 0 || value >= Sources.Count) return;
        var option = Sources[value];
        IsCloudSource = option.IsCloud;
        SourceDetail = option.Detail;
        if (!option.IsCloud) RootPath = option.Detail;
        PreviewRows.Clear();
        ClearPlans();
        if (ExcludeCategoryEnabled) _ = ReloadExcludeValuesAsync();
    }

    // ---------------- 分类规则 ----------------
    [ObservableProperty] private int _selectedPrimaryIndex = 1;
    [ObservableProperty] private int _selectedSecondaryIndex;
    [ObservableProperty] private int _selectedTertiaryIndex;
    [ObservableProperty] private string _customDimension = "";
    [ObservableProperty] private string _rootPath = "";
    [ObservableProperty] private int _selectedConflictIndex;

    /// <summary>「细分位置」的聚类半径（米）：范围内的算一个文件夹。</summary>
    [ObservableProperty] private double _geoRadiusMeters = 500;

    /// <summary>「拍摄地点」命名时是否显示国家 / 省份 / 地区（城市）。</summary>
    [ObservableProperty] private bool _showCountryInPlaceName = true;
    [ObservableProperty] private bool _showProvinceInPlaceName = true;
    [ObservableProperty] private bool _showCityInPlaceName = true;

    partial void OnShowCountryInPlaceNameChanged(bool value) => OnPlaceNameFlagsChanged();
    partial void OnShowProvinceInPlaceNameChanged(bool value) => OnPlaceNameFlagsChanged();
    partial void OnShowCityInPlaceNameChanged(bool value) => OnPlaceNameFlagsChanged();

    private void OnPlaceNameFlagsChanged()
    {
        ClearPlans();
        Status = "";
    }

    private static readonly double[] GeoRadiusChoices = { 200, 500, 1000, 2000, 5000 };

    public int GeoRadiusIndex
    {
        get
        {
            var index = Array.FindIndex(GeoRadiusChoices, r => Math.Abs(r - GeoRadiusMeters) < 1);
            return index < 0 ? 1 : index;
        }
        set
        {
            if (value < 0 || value >= GeoRadiusChoices.Length) return;
            GeoRadiusMeters = GeoRadiusChoices[value];
            OnPropertyChanged();
        }
    }

    public Visibility CustomDimensionVisibility =>
        SelectedPrimaryIndex > 0 && DimensionAt(SelectedPrimaryIndex) == OrganizeDimension.CustomCategory ||
        SelectedSecondaryIndex > 0 && DimensionAt(SelectedSecondaryIndex) == OrganizeDimension.CustomCategory ||
        SelectedTertiaryIndex > 0 && DimensionAt(SelectedTertiaryIndex) == OrganizeDimension.CustomCategory
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility GeoOptionsVisibility =>
        (SelectedPrimaryIndex > 0 && DimensionAt(SelectedPrimaryIndex) == OrganizeDimension.GeoArea) ||
        (SelectedSecondaryIndex > 0 && DimensionAt(SelectedSecondaryIndex) == OrganizeDimension.GeoArea) ||
        (SelectedTertiaryIndex > 0 && DimensionAt(SelectedTertiaryIndex) == OrganizeDimension.GeoArea)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility PlaceNameOptionsVisibility =>
        (SelectedPrimaryIndex > 0 && DimensionAt(SelectedPrimaryIndex) == OrganizeDimension.City) ||
        (SelectedSecondaryIndex > 0 && DimensionAt(SelectedSecondaryIndex) == OrganizeDimension.City) ||
        (SelectedTertiaryIndex > 0 && DimensionAt(SelectedTertiaryIndex) == OrganizeDimension.City)
            ? Visibility.Visible
            : Visibility.Collapsed;

    private static OrganizeDimension DimensionAt(int index) => OrganizeDimensions.All[index - 1];

    partial void OnSelectedPrimaryIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CustomDimensionVisibility));
        OnPropertyChanged(nameof(GeoOptionsVisibility));
        OnPropertyChanged(nameof(PlaceNameOptionsVisibility));
    }

    partial void OnSelectedSecondaryIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CustomDimensionVisibility));
        OnPropertyChanged(nameof(GeoOptionsVisibility));
        OnPropertyChanged(nameof(PlaceNameOptionsVisibility));
    }

    partial void OnSelectedTertiaryIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CustomDimensionVisibility));
        OnPropertyChanged(nameof(GeoOptionsVisibility));
        OnPropertyChanged(nameof(PlaceNameOptionsVisibility));
    }

    // ---------------- 状态 ----------------
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _warningText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private int _progressPercent;

    public Visibility PreviewVisibility => PreviewRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WarningVisibility => string.IsNullOrEmpty(WarningText) ? Visibility.Collapsed : Visibility.Visible;
    public bool IsWarningOpen => !string.IsNullOrEmpty(WarningText);
    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UndoVisibility => _organizer.CanUndo ? Visibility.Visible : Visibility.Collapsed;

    private void RefreshRowState()
    {
        OnPropertyChanged(nameof(PreviewVisibility));
        OnPropertyChanged(nameof(WarningVisibility));
        OnPropertyChanged(nameof(IsWarningOpen));
        OnPropertyChanged(nameof(BusyVisibility));
        OnPropertyChanged(nameof(UndoVisibility));
    }

    private void ClearPlans()
    {
        _localPlan = null;
        _cloudPlan = null;
        PreviewRows.Clear();
        Summary = "";
        WarningText = "";
        RefreshRowState();
    }

    // ---------------- 载入来源 ----------------
    public async Task InitializeAsync()
    {
        try
        {
            Sources.Clear();
            var libraries = await AppServices.Library.GetLibrariesAsync();
            foreach (var library in libraries)
                Sources.Add(new OrganizeSourceOption(library.Name, library.Id, library.Path, IsCloud: false));

            foreach (var target in AppServices.Settings.Current.CloudTargets)
                Sources.Add(new OrganizeSourceOption($"☁ {target.Name}", target.Id,
                    $"{target.DisplayKind} · {target.LocalFolderPath}", IsCloud: true));

            if (Sources.Count == 0)
                Sources.Add(new OrganizeSourceOption("（还没有媒体库）", "", "", IsCloud: false));

            SelectedSourceIndex = 0;
            var first = Sources[0];
            SourceDetail = first.Detail;
            if (!first.IsCloud) RootPath = first.Detail;
        }
        catch (Exception ex)
        {
            Status = "载入来源失败：" + ex.Message;
        }
    }

    /// <summary>转移后删除已经空了的原文件夹（只删完全空的，且必须在媒体库根内）。</summary>
    [ObservableProperty] private bool _deleteEmptySourceFolders = true;

    /// <summary>排除部分素材并生成独立文件夹：选中分类维度下的具体分类值各自进独立文件夹，其余照常按维度分。</summary>
    [ObservableProperty] private bool _excludeCategoryEnabled;
    [ObservableProperty] private int _selectedExcludeDimensionIndex;
    [ObservableProperty] private string _excludeCustomDimension = "";
    [ObservableProperty] private string _excludeValuesSummary = "";

    public Visibility ExcludeOptionsVisibility =>
        ExcludeCategoryEnabled ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ExcludeCustomDimensionVisibility =>
        ExcludeDimensionAt(SelectedExcludeDimensionIndex) == OrganizeDimension.CustomCategory
            ? Visibility.Visible
            : Visibility.Collapsed;

    private static OrganizeDimension ExcludeDimensionAt(int index)
    {
        var list = OrganizeDimensions.All.Where(d => d != OrganizeDimension.GeoArea).ToList();
        return index >= 0 && index < list.Count ? list[index] : OrganizeDimension.Device;
    }

    private int _excludeValuesVersion;

    partial void OnExcludeCategoryEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ExcludeOptionsVisibility));
        ClearPlans();
        Status = "";
        if (value) _ = ReloadExcludeValuesAsync();
        else
        {
            _excludeValuesVersion++;
            ExcludeValueOptions.Clear();
            ExcludeValuesSummary = "";
        }
    }

    partial void OnSelectedExcludeDimensionIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ExcludeCustomDimensionVisibility));
        ClearPlans();
        Status = "";
        _ = ReloadExcludeValuesAsync();
    }

    partial void OnExcludeCustomDimensionChanged(string value)
    {
        ClearPlans();
        Status = "";
        _ = ReloadExcludeValuesAsync();
    }

    private void OnExcludeValueToggled()
    {
        ClearPlans();
        Status = "";
        UpdateExcludeValuesSummary();
    }

    private void UpdateExcludeValuesSummary()
    {
        var selected = ExcludeValueOptions.Where(o => o.IsSelected).Select(o => o.Value).ToList();
        ExcludeValuesSummary = selected.Count == 0
            ? "还没有勾选要排除的具体分类"
            : "已选排除分类：" + string.Join(" / ", selected);
    }

    private async Task ReloadExcludeValuesAsync()
    {
        if (!ExcludeCategoryEnabled) return;
        var version = ++_excludeValuesVersion;
        try
        {
            var dimension = ExcludeDimensionAt(SelectedExcludeDimensionIndex);
            var customName = dimension == OrganizeDimension.CustomCategory ? ExcludeCustomDimension.Trim() : null;
            if (dimension == OrganizeDimension.CustomCategory && string.IsNullOrWhiteSpace(customName))
            {
                ExcludeValueOptions.Clear();
                UpdateExcludeValuesSummary();
                return;
            }

            var source = SelectedSourceIndex >= 0 && SelectedSourceIndex < Sources.Count ? Sources[SelectedSourceIndex] : null;
            var query = new AssetQuery { Limit = 0 };
            if (source is not null && !IsCloudSource && !string.IsNullOrEmpty(source.Id)) query.LibraryId = source.Id;
            var assets = await AppServices.Store.QueryAsync(query);

            IReadOnlyDictionary<string, string>? customValues = null;
            if (dimension == OrganizeDimension.CustomCategory && customName is not null)
                customValues = await AppServices.Store.GetCustomFieldsBulkAsync(customName, assets.Select(a => a.Id));
            if (version != _excludeValuesVersion) return;

            var keepSelected = new HashSet<string>(
                ExcludeValueOptions.Where(o => o.IsSelected).Select(o => o.Value), StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var categoryOptions = new OrganizeOptions
            {
                DeviceAliases = AppServices.Settings.Current.DeviceAliases,
                IncludeCountryInPlaceName = ShowCountryInPlaceName,
                IncludeProvinceInPlaceName = ShowProvinceInPlaceName,
                IncludeCityInPlaceName = ShowCityInPlaceName,
            };
            foreach (var asset in assets)
            {
                string? value = null;
                if (dimension == OrganizeDimension.CustomCategory)
                {
                    if (customValues is not null && customValues.TryGetValue(asset.Id, out var raw)) value = raw;
                }
                else
                {
                    value = OrganizerService.CategoryFor(asset, dimension, null, null,
                        categoryOptions.DeviceAliases, categoryOptions);
                }
                if (string.IsNullOrWhiteSpace(value)) continue;
                var trimmed = value.Trim();
                counts[trimmed] = counts.TryGetValue(trimmed, out var n) ? n + 1 : 1;
            }

            ExcludeValueOptions.Clear();
            foreach (var pair in counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(pair.Key, "未分类", StringComparison.Ordinal) ||
                    string.Equals(pair.Key, "未标注品牌", StringComparison.Ordinal) ||
                    string.Equals(pair.Key, "未标注国家", StringComparison.Ordinal) ||
                    string.Equals(pair.Key, "未标注地点", StringComparison.Ordinal) ||
                    string.Equals(pair.Key, "未分析", StringComparison.Ordinal))
                    continue;
                ExcludeValueOptions.Add(new ExcludeValueOption(pair.Key, pair.Value, keepSelected.Contains(pair.Key), OnExcludeValueToggled));
            }
            UpdateExcludeValuesSummary();
        }
        catch (Exception ex)
        {
            Log.Warn("加载可排除分类失败", ex);
        }
    }

    // ---------------- 计划 ----------------
    private OrganizeOptions BuildOptions() => new()
    {
        Primary = SelectedPrimaryIndex > 0 ? DimensionAt(SelectedPrimaryIndex) : OrganizeDimension.Device,
        Secondary = SelectedSecondaryIndex > 0 ? DimensionAt(SelectedSecondaryIndex) : null,
        Tertiary = SelectedTertiaryIndex > 0 ? DimensionAt(SelectedTertiaryIndex) : null,
        CustomDimensionName = string.IsNullOrWhiteSpace(CustomDimension) ? null : CustomDimension.Trim(),
        RootPath = IsCloudSource ? null : (string.IsNullOrWhiteSpace(RootPath) ? null : RootPath.Trim()),
        GeoRadiusMeters = GeoRadiusMeters > 0 ? GeoRadiusMeters : 500,
        DeleteEmptySourceFolders = DeleteEmptySourceFolders,
        ExcludeDimension = ExcludeCategoryEnabled ? ExcludeDimensionAt(SelectedExcludeDimensionIndex) : null,
        ExcludeCustomDimensionName = ExcludeCategoryEnabled &&
            ExcludeDimensionAt(SelectedExcludeDimensionIndex) == OrganizeDimension.CustomCategory &&
            !string.IsNullOrWhiteSpace(ExcludeCustomDimension)
                ? ExcludeCustomDimension.Trim() : null,
        ExcludedCategoryValues = ExcludeCategoryEnabled
            ? new HashSet<string>(ExcludeValueOptions.Where(o => o.IsSelected).Select(o => o.Value), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        IncludeCountryInPlaceName = ShowCountryInPlaceName,
        IncludeProvinceInPlaceName = ShowProvinceInPlaceName,
        IncludeCityInPlaceName = ShowCityInPlaceName,
        DeviceAliases = AppServices.Settings.Current.DeviceAliases,
        GeoPlaceResolver = ResolveGeoPlace,
        ConflictPolicy = SelectedConflictIndex switch
        {
            1 => OrganizeConflictPolicy.Skip,
            2 => OrganizeConflictPolicy.Overwrite,
            _ => OrganizeConflictPolicy.Rename,
        },
    };

    /// <summary>GPS → 「城市-区县」（离线城市库；不可用时用坐标命名）。</summary>
    private static string? ResolveGeoPlace(double latitude, double longitude)
    {
        try
        {
            var place = AppServices.Geocoder?.Reverse(latitude, longitude);
            if (place is null) return null;
            var city = place.City ?? place.Province ?? place.Country;
            if (string.IsNullOrWhiteSpace(city)) return null;
            var district = string.IsNullOrWhiteSpace(place.District) ? null : place.District!.Trim();
            return district is null ? city!.Trim() : $"{city!.Trim()}-{district}";
        }
        catch
        {
            return null;
        }
    }

    private bool NeedsCustom(OrganizeOptions options) =>
        options.Primary == OrganizeDimension.CustomCategory ||
        options.Secondary == OrganizeDimension.CustomCategory ||
        options.Tertiary == OrganizeDimension.CustomCategory;

    [RelayCommand]
    private async Task PreviewAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        RefreshRowState();
        try
        {
            Status = "正在计算整理计划…";
            var options = BuildOptions();
            if (NeedsCustom(options) && string.IsNullOrWhiteSpace(options.CustomDimensionName))
            {
                Status = "选了「自定义类别」但没填维度名（例如：项目 / 客户 / 场地）";
                return;
            }
            if (ExcludeCategoryEnabled)
            {
                var excludeDim = ExcludeDimensionAt(SelectedExcludeDimensionIndex);
                if (excludeDim == OrganizeDimension.CustomCategory && string.IsNullOrWhiteSpace(ExcludeCustomDimension))
                {
                    Status = "已开启「排除部分素材并生成独立文件夹」，选了「自定义类别」但没填维度名（例如：记录）";
                    return;
                }
                if (!ExcludeValueOptions.Any(o => o.IsSelected))
                {
                    await ReloadExcludeValuesAsync();
                    if (!ExcludeValueOptions.Any(o => o.IsSelected))
                    {
                        Status = "已开启「排除部分素材并生成独立文件夹」，请先勾选要排除的具体分类";
                        return;
                    }
                    options = BuildOptions();
                }
            }

            if (IsCloudSource)
            {
                await PreviewCloudAsync(options);
            }
            else
            {
                await PreviewLocalAsync(options);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("生成整理计划失败", ex);
            Status = "生成计划失败：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshRowState();
        }
    }

    private async Task PreviewLocalAsync(OrganizeOptions options)
    {
        var source = Sources[SelectedSourceIndex];
        var query = new AssetQuery { Limit = 0 };
        if (!string.IsNullOrEmpty(source.Id)) query.LibraryId = source.Id;
        var assets = await AppServices.Store.QueryAsync(query);

        var roots = await AppServices.Library.GetLibrariesAsync();
        var rootMap = roots.ToDictionary(r => r.Id, r => r.Path, StringComparer.Ordinal);

        if (NeedsCustom(options) && options.CustomDimensionName is not null)
        {
            var values = await AppServices.Store.GetCustomFieldsBulkAsync(
                options.CustomDimensionName, assets.Select(a => a.Id));
            options.CustomValuesByAssetId = values;
        }
        if (options.ExcludeDimension == OrganizeDimension.CustomCategory && options.ExcludeCustomDimensionName is not null)
            options.ExcludeCustomValuesByAssetId = await AppServices.Store.GetCustomFieldsBulkAsync(
                options.ExcludeCustomDimensionName, assets.Select(a => a.Id));

        var plan = _organizer.BuildLocalPlan(assets, rootMap, options);
        _localPlan = plan;
        FillRows(plan.Entries.Select(e => new OrganizePreviewRow(
            e.SourcePath, e.TargetPath, e.CategoryPath,
            e.Note ?? (e.IsSidecar ? "边车" : null), e.IsSidecar)));

        Summary = $"{plan.FileCount} 个文件 · {FormatSize(plan.TotalBytes)}" +
                  (plan.SidecarCount > 0 ? $" + {plan.SidecarCount} 个边车" : "") +
                  (plan.ConflictCount > 0 ? $" · {plan.ConflictCount} 个冲突" : "");

        WarningText = plan.Warnings.Count == 0
            ? ""
            : string.Join("；", plan.Warnings.Take(5)) + (plan.Warnings.Count > 5 ? $" …（共 {plan.Warnings.Count} 条）" : "");
        Status = plan.IsEmpty ? "没有需要移动的文件（可能已经整理过了）" : "计划已生成，确认后点「执行整理」";
    }

    private async Task PreviewCloudAsync(OrganizeOptions options)
    {
        var source = Sources[SelectedSourceIndex];
        var target = AppServices.Settings.Current.CloudTargets.FirstOrDefault(t => t.Id == source.Id);
        if (target is null)
        {
            Status = "找不到这个云同步目标（可能已被删除）";
            return;
        }

        var catalog = await AppServices.Store.QueryAsync(new AssetQuery { Limit = 0 });
        if (NeedsCustom(options) && options.CustomDimensionName is not null)
        {
            var values = await AppServices.Store.GetCustomFieldsBulkAsync(
                options.CustomDimensionName, catalog.Select(a => a.Id));
            options.CustomValuesByAssetId = values;
        }
        if (options.ExcludeDimension == OrganizeDimension.CustomCategory && options.ExcludeCustomDimensionName is not null)
            options.ExcludeCustomValuesByAssetId = await AppServices.Store.GetCustomFieldsBulkAsync(
                options.ExcludeCustomDimensionName, catalog.Select(a => a.Id));

        Status = "正在列出云端文件…";
        var plan = await _organizer.BuildCloudPlanAsync(target, catalog, options);
        _cloudPlan = plan;
        FillRows(plan.Entries.Select(e => new OrganizePreviewRow(
            "☁ " + e.RelativeFrom, "☁ " + e.RelativeTo, e.CategoryPath, e.Note, false)));

        Summary = $"{plan.FileCount} 个云端文件 · {FormatSize(plan.TotalBytes)}" +
                  (plan.ConflictCount > 0 ? $" · {plan.ConflictCount} 个冲突" : "");
        WarningText = plan.Warnings.Count == 0 ? "" : string.Join("；", plan.Warnings.Take(5));
        Status = plan.IsEmpty ? "云端没有需要移动的文件" : "云端计划已生成，确认后点「执行整理」";
    }

    private void FillRows(IEnumerable<OrganizePreviewRow> rows)
    {
        PreviewRows.Clear();
        foreach (var row in rows.Take(2000)) PreviewRows.Add(row);
        RefreshRowState();
    }

    /// <summary>找回以前"转移时没跟着走"的 XMP：扫描媒体库目录里的孤立 XMP，复制到素材现在的位置。</summary>
    /// <summary>「AI 整理」快捷入口：选 AI 主题/影调两层，然后直接预览计划。</summary>
    [RelayCommand]
    private async Task AiOrganizeAsync()
    {
        var index = DimensionChoices.IndexOf(OrganizeDimension.AiCategory.Display());
        if (index > 0)
        {
            SelectedPrimaryIndex = index;
            SelectedSecondaryIndex = 0;
            SelectedTertiaryIndex = 0;
        }
        await PreviewCommand.ExecuteAsync(null);

        // AI 整理只按"已有的分析结果"分；还没分析的会落到「未分析」，先提示一下
        var unanalyzed = PreviewRows.Count(r => r.Category.StartsWith("未分析", StringComparison.Ordinal));
        if (unanalyzed > 0)
        {
            WarningText = $"有 {unanalyzed} 张还没做 AI 分析，会归到「未分析」；先到「AI 队列」跑一遍分析，再点 AI 整理效果最好";
            Status = $"AI 整理计划已生成（{unanalyzed} 张未分析）";
        }
    }

    [RelayCommand]
    private async Task RepairXmpAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Status = "正在扫描遗留的 XMP…";
        try
        {
            var roots = AppServices.Settings.Current.Libraries
                .Select(l => l.Path)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var progress = new Progress<string>(message => Status = message);
            var report = await XmpRepairService.RepairAsync(AppServices.Store, roots, progress);
            IsBusy = false;
            Status = report.Describe();
            Summary = $"扫描 {report.ScannedXmp} 个 XMP · 遗留 {report.Orphans} 个 · 找回 {report.Copied} 个";
            WarningText = report.Details.Count == 0 ? "" : string.Join("；", report.Details.Take(5));
            if (report.Copied > 0) AppEvents.SetStatus($"已找回 {report.Copied} 个 XMP");
        }
        catch (Exception ex)
        {
            IsBusy = false;
            Status = "找回 XMP 失败：" + ex.Message;
            Log.Warn("找回 XMP 失败", ex);
        }
    }

    // ---------------- 执行 ----------------

    /// <summary>整理完成后，为每个被移动/改名的主文件写一份 XMP（已存在同名边车时写入器会覆盖回新路径）。</summary>
    private static async Task EnsureXmpAtTargetsAsync(OrganizePlan plan)
    {
        foreach (var entry in plan.Entries.Where(e => !e.IsSidecar))
        {
            if (string.Equals(entry.SourcePath, entry.TargetPath, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var asset = await AppServices.Store.GetByPathAsync(entry.TargetPath);
                if (asset is not null) await AppServices.Xmp.WriteSidecarAsync(asset);
            }
            catch (Exception ex)
            {
                Log.Warn($"整理后写 XMP 失败：{entry.TargetPath}", ex);
            }
        }
    }

    [RelayCommand]
    private async Task ExecuteAsync()
    {
        if (IsBusy) return;
        if (_localPlan is null && _cloudPlan is null)
        {
            Status = "先点「预览计划」看看会移动哪些文件";
            return;
        }

        IsBusy = true;
        ProgressPercent = 0;
        RefreshRowState();
        try
        {
            var options = BuildOptions();
            var progress = new Progress<int>(percent => ProgressPercent = percent);
            OrganizeResult result;

            if (IsCloudSource && _cloudPlan is not null)
            {
                var source = Sources[SelectedSourceIndex];
                var target = AppServices.Settings.Current.CloudTargets.FirstOrDefault(t => t.Id == source.Id);
                if (target is null)
                {
                    Status = "找不到这个云同步目标";
                    return;
                }
                result = await _organizer.ExecuteCloudAsync(target, _cloudPlan, options, progress);
            }
            else if (_localPlan is not null)
            {
                var executedPlan = _localPlan;
                result = await _organizer.ExecuteLocalAsync(executedPlan, AppServices.Store, options, progress);
                AppEvents.RaiseLibraryContentChanged();
                // 移动/改名后确保目标文件旁有 XMP 边车（分类结果不会丢）
                await EnsureXmpAtTargetsAsync(executedPlan);
            }
            else
            {
                Status = "计划已失效，请重新预览";
                return;
            }

            Summary = result.Summary;
            Status = result.Failed == 0 ? "整理完成" : "整理完成（有失败项，见下方明细）";
            if (result.Errors.Count > 0)
                WarningText = string.Join("；", result.Errors.Take(5));
            PreviewRows.Clear();
            _localPlan = null;
            _cloudPlan = null;
            RefreshRowState();
            await AppServices.Settings.SaveAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("执行整理失败", ex);
            Status = "执行失败：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshRowState();
        }
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        RefreshRowState();
        try
        {
            var record = _organizer.ReadUndo();
            if (record is null)
            {
                Status = "没有可撤销的整理记录";
                return;
            }

            OrganizeResult result = record.Kind == "cloud"
                ? await _organizer.UndoCloudAsync(
                    AppServices.Settings.Current.CloudTargets.FirstOrDefault(t => t.Id == record.TargetId) ??
                    new CloudTarget(), new Progress<int>(p => ProgressPercent = p))
                : await _organizer.UndoLocalAsync(AppServices.Store, new Progress<int>(p => ProgressPercent = p));

            Summary = result.Summary;
            Status = result.Failed == 0 ? "已撤销上次整理" : "撤销完成（有失败项）";
            if (result.Errors.Count > 0) WarningText = string.Join("；", result.Errors.Take(5));
            AppEvents.RaiseLibraryContentChanged();
            RefreshRowState();
        }
        catch (Exception ex)
        {
            Log.Warn("撤销整理失败", ex);
            Status = "撤销失败：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshRowState();
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => bytes + " B",
    };
}