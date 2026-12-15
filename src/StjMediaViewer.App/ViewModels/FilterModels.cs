using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using StjMediaViewer.Core.Models;
#pragma warning disable MVVMTK0045 // 本应用未启用 AOT；[ObservableProperty] 字段写法在 WinUI 3 下等价且更易读


namespace StjMediaViewer.App.ViewModels;

/// <summary>筛选维度。与 AssetQuery 的字段一一对应，用来把选择状态编译成查询。</summary>
public enum FilterGroupKind
{
    Kind,
    Format,
    Device,
    Year,
    Month,
    City,
    /// <summary>来源文件夹（媒体库根目录下的第一级目录）。</summary>
    Folder,
    PostProcess,
    RawJpg,
    Log,
    Theme,
    Tone,
    /// <summary>来源云同步目标（"来自 xx 云同步"）。</summary>
    Origin,
    /// <summary>影像合集（用户自建的素材分组）。</summary>
    Collection,
    /// <summary>合并组（多重曝光 / 星轨 / 演示视频等合并成大文件夹）。</summary>
    MergeGroup,
    /// <summary>用户自建维度（维度名即分组标题，值是自由文本）。</summary>
    Custom,
}

/// <summary>一个可勾选的筛选项（带计数）。</summary>
public sealed partial class FilterOptionViewModel : ObservableObject
{
    private readonly FilterGroupViewModel _owner;
    private bool _silent;

    public FilterOptionViewModel(FilterGroupViewModel owner, string id, string display, int count)
    {
        _owner = owner;
        Id = id;
        Display = display;
        Count = count;
    }

    public FilterGroupViewModel Owner => _owner;

    public string Id { get; }
    public string Display { get; set; }
    public string Hint { get; set; } = "";

    [ObservableProperty]
    private int _count;

    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private bool _isSelected;

    public string CountText => Count > 0 ? Count.ToString() : "";
    public Visibility CountVisibility => Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HintVisibility => string.IsNullOrEmpty(Hint) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SelectionVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;
    public double RowOpacity => IsEnabled ? 1.0 : 0.45;

    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(SelectionVisibility));
        if (!_silent) _owner.NotifyOptionChanged(this);
    }
    partial void OnCountChanged(int value)
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(CountVisibility));
    }

    partial void OnIsEnabledChanged(bool value) => OnPropertyChanged(nameof(RowOpacity));

    /// <summary>由分组在"单选互斥"时静默清除，不触发刷新（避免递归刷新）。</summary>
    internal void SetSelectedSilently(bool value)
    {
        _silent = true;
        try { IsSelected = value; }
        finally { _silent = false; }
    }
}

/// <summary>筛选侧栏里的一个分组（折叠器）。</summary>
public sealed partial class FilterGroupViewModel : ObservableObject
{
    private bool _suppress;

    public FilterGroupViewModel(FilterGroupKind kind, string title, bool isMultiSelect, IEnumerable<FilterOptionViewModel>? options = null)
    {
        Kind = kind;
        Title = title;
        IsMultiSelect = isMultiSelect;
        Options = new ObservableCollection<FilterOptionViewModel>(options ?? Array.Empty<FilterOptionViewModel>());
        _isExpanded = kind is FilterGroupKind.Kind or FilterGroupKind.RawJpg or FilterGroupKind.Log;
    }

    public FilterGroupKind Kind { get; }
    public string Title { get; }
    public bool IsMultiSelect { get; }
    public ObservableCollection<FilterOptionViewModel> Options { get; }

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private string _summary = "";

    [ObservableProperty]
    private Visibility _summaryVisibility = Visibility.Collapsed;

    /// <summary>选择变化（谁变了都算）；LibraryViewModel 订阅后统一防抖刷新。</summary>
    public event EventHandler? SelectionChanged;

    public IEnumerable<string> SelectedIds => IsPlaceGroup ? Options.Where(o => o.IsSelected).Select(o => o.Id) : Options.Where(o => o.IsSelected).Select(o => o.Id);

    // ---------------- 拍摄地点分级筛选（国家 → 省份 → 城市，逐级下钻） ----------------
    private int _placeLevel;
    private string? _placeCountry;
    private string? _placeProvince;
    private string? _placeCity;
    private List<PlaceFacetRow> _placeFacets = new();

    public bool IsPlaceGroup => Kind == FilterGroupKind.City;
    public string? PlaceCountry => _placeCountry;
    public string? PlaceProvince => _placeProvince;
    public string? PlaceCity => _placeCity;
    public Visibility PlaceHeaderVisibility => IsPlaceGroup ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PlaceBackVisibility => IsPlaceGroup && _placeLevel > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string PlaceCrumbText
    {
        get
        {
            if (!IsPlaceGroup) return "";
            if (_placeLevel == 0) return "先选择国家 / 地区（大分类）";
            var country = PlaceDisplay(_placeCountry);
            if (_placeLevel == 1) return $"{country} › 再选择省份";
            return $"{country} / {PlaceDisplay(_placeProvince)} › 再选择地区";
        }
    }

    private static string PlaceDisplay(string? id) => id is null ? "" : id == "__unset__" ? "未分类" : id;

    private bool PlaceHasSelection => !string.IsNullOrEmpty(_placeCountry) || !string.IsNullOrEmpty(_placeProvince) || !string.IsNullOrEmpty(_placeCity);

    public bool HasSelection => IsPlaceGroup ? PlaceHasSelection : Options.Any(o => o.IsSelected);

    /// <summary>当前有效筛选的文字描述（拍摄地点为完整路径）。</summary>
    public string SelectionText
    {
        get
        {
            if (IsPlaceGroup)
            {
                var parts = new[] { _placeCountry, _placeProvince, _placeCity }
                    .Where(v => !string.IsNullOrEmpty(v)).Select(v => PlaceDisplay(v));
                return string.Join(" / ", parts);
            }
            return string.Join(" / ", Options.Where(o => o.IsSelected).Select(o => o.Display));
        }
    }

    /// <summary>由分面数据刷新拍摄地点选项：按当前已选的上级范围生成下一级列表。</summary>
    internal void SetPlaceFacets(IReadOnlyList<PlaceFacetRow> rows)
    {
        if (!IsPlaceGroup) return;
        _placeFacets = rows.ToList();
        RebuildPlaceOptions();
    }

    private void RebuildPlaceOptions()
    {
        if (!IsPlaceGroup) return;
        IEnumerable<(string Id, string Display, int Count)> items;
        if (_placeLevel == 0)
        {
            items = _placeFacets.GroupBy(r => r.Country ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key.Length == 0 ? "__unset__" : g.Key, g.Key.Length == 0 ? "未分类" : g.Key, g.Sum(r => r.Count)));
        }
        else if (_placeLevel == 1)
        {
            var country = _placeCountry == "__unset__" ? "" : _placeCountry ?? "";
            items = _placeFacets.Where(r => string.Equals(r.Country ?? "", country, StringComparison.OrdinalIgnoreCase))
                .GroupBy(r => r.Province ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key.Length == 0 ? "__unset__" : g.Key, g.Key.Length == 0 ? "未分类" : g.Key, g.Sum(r => r.Count)));
        }
        else
        {
            var country = _placeCountry == "__unset__" ? "" : _placeCountry ?? "";
            var province = _placeProvince == "__unset__" ? "" : _placeProvince ?? "";
            items = _placeFacets.Where(r => string.Equals(r.Country ?? "", country, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.Province ?? "", province, StringComparison.OrdinalIgnoreCase))
                .GroupBy(r => r.City ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key.Length == 0 ? "__unset__" : g.Key, g.Key.Length == 0 ? "未分类" : g.Key, g.Sum(r => r.Count)));
        }

        var selected = _placeLevel switch { 0 => _placeCountry, 1 => _placeProvince, _ => _placeCity };
        var ordered = items.Where(x => x.Count > 0).OrderByDescending(x => x.Count).ThenBy(x => x.Display, StringComparer.Ordinal).ToList();
        Options.Clear();
        foreach (var (id, display, count) in ordered)
        {
            var opt = new FilterOptionViewModel(this, id, display, count);
            if (string.Equals(id, selected, StringComparison.OrdinalIgnoreCase)) opt.SetSelectedSilently(true);
            Options.Add(opt);
        }
        UpdateSummary();
        OnPropertyChanged(nameof(GroupVisibility));
        OnPropertyChanged(nameof(PlaceCrumbText));
        OnPropertyChanged(nameof(PlaceBackVisibility));
        OnPropertyChanged(nameof(PlaceHeaderVisibility));
    }

    /// <summary>拍摄地点选项点击：选国家后进入省份，选省份后进入城市，选城市即完成筛选；再点已选项可取消。</summary>
    internal void ActivatePlaceOption(FilterOptionViewModel option)
    {
        if (!IsPlaceGroup) return;
        if (_placeLevel == 0)
        {
            if (string.Equals(_placeCountry, option.Id, StringComparison.OrdinalIgnoreCase))
            {
                _placeCountry = null; _placeProvince = null; _placeCity = null; _placeLevel = 0;
            }
            else
            {
                _placeCountry = option.Id; _placeProvince = null; _placeCity = null; _placeLevel = 1;
            }
        }
        else if (_placeLevel == 1)
        {
            if (string.Equals(_placeProvince, option.Id, StringComparison.OrdinalIgnoreCase))
            {
                _placeProvince = null; _placeCity = null; _placeLevel = 1;
            }
            else
            {
                _placeProvince = option.Id; _placeCity = null; _placeLevel = 2;
            }
        }
        else
        {
            _placeCity = string.Equals(_placeCity, option.Id, StringComparison.OrdinalIgnoreCase) ? null : option.Id;
        }
        RebuildPlaceOptions();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>拍摄地点返回上一级（城市 → 省份 → 国家）。</summary>
    public void PlaceGoUp()
    {
        if (!IsPlaceGroup || _placeLevel == 0) return;
        if (_placeLevel == 2)
        {
            _placeProvince = null; _placeCity = null; _placeLevel = 1;
        }
        else
        {
            _placeCountry = null; _placeProvince = null; _placeCity = null; _placeLevel = 0;
        }
        RebuildPlaceOptions();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>恢复拍摄地点选择（标签页/视图状态切换用）。</summary>
    internal void SetPlaceSelection(string? country, string? province, string? city)
    {
        if (!IsPlaceGroup) return;
        _placeCountry = string.IsNullOrEmpty(country) ? null : country;
        _placeProvince = string.IsNullOrEmpty(province) ? null : province;
        _placeCity = string.IsNullOrEmpty(city) ? null : city;
        _placeLevel = !string.IsNullOrEmpty(city) ? 2 : !string.IsNullOrEmpty(province) ? 2 : !string.IsNullOrEmpty(country) ? 1 : 0;
        RebuildPlaceOptions();
    }

    public void Clear()
    {
        _suppress = true;
        foreach (var o in Options) o.SetSelectedSilently(false);
        _suppress = false;
        if (IsPlaceGroup)
        {
            _placeCountry = null; _placeProvince = null; _placeCity = null; _placeLevel = 0;
            RebuildPlaceOptions();
        }
        else UpdateSummary();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>没有可选值时整组隐藏（避免出现空荡荡的"拍摄主题"）。</summary>
    public Visibility GroupVisibility => Options.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    internal void NotifyOptionChanged(FilterOptionViewModel changed)
    {
        if (_suppress) return;
        if (!IsMultiSelect && changed.IsSelected)
        {
            _suppress = true;
            foreach (var o in Options)
                if (!ReferenceEquals(o, changed) && o.IsSelected) o.SetSelectedSilently(false);
            _suppress = false;
        }
        UpdateSummary();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateSummary()
    {
        if (IsPlaceGroup)
        {
            var last = !string.IsNullOrEmpty(_placeCity) ? _placeCity : !string.IsNullOrEmpty(_placeProvince) ? _placeProvince : _placeCountry;
            Summary = string.IsNullOrEmpty(last) ? "" : PlaceDisplay(last);
            SummaryVisibility = string.IsNullOrEmpty(Summary) ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        int n = Options.Count(o => o.IsSelected);
        Summary = n > 0 ? $"已选 {n}" : "";
        SummaryVisibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>用分面计数重建选项，保持已选状态（重新打开媒体库 / 扫描完成后用）。</summary>
    public void ResetOptions(IEnumerable<(string Id, string Display, int Count)> items)
    {
        var selected = new HashSet<string>(SelectedIds, StringComparer.OrdinalIgnoreCase);
        Options.Clear();
        foreach (var (id, display, count) in items)
        {
            var opt = new FilterOptionViewModel(this, id, display, count);
            if (selected.Contains(id)) opt.SetSelectedSilently(true);
            Options.Add(opt);
        }
        UpdateSummary();
        OnPropertyChanged(nameof(GroupVisibility));
    }

    /// <summary>整组启用/禁用（例如月份依赖年份）。</summary>
    public void SetOptionsEnabled(bool enabled)
    {
        foreach (var o in Options) o.IsEnabled = enabled;
    }

    /// <summary>静默清空选择（不触发刷新），用于父维度被取消的场景。</summary>
    public void ClearSilently()
    {
        _suppress = true;
        foreach (var o in Options) o.SetSelectedSilently(false);
        _suppress = false;
        if (IsPlaceGroup)
        {
            _placeCountry = null; _placeProvince = null; _placeCity = null; _placeLevel = 0;
            RebuildPlaceOptions();
        }
        else UpdateSummary();
    }

    /// <summary>只刷新计数，不动选项结构（保持滚动位置与选中状态）。</summary>
    public void UpdateCounts(IReadOnlyDictionary<string, int> counts)
    {
        foreach (var o in Options)
            o.Count = counts.TryGetValue(o.Id, out var c) ? c : 0;
    }

    public void SetOptionCount(string id, int count)
    {
        var o = Options.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        if (o is not null) o.Count = count;
    }
}