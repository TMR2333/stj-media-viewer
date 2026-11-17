using System.Linq.Expressions;
using System.Text;
using System.Text.Json;

namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 一张素材的行政区划层级路径：国 → 省 → 市 → 区 → 街道/商圈 → 具体点位
/// 如：
///   太和电子城 → ["中国","河北省","石家庄市","桥西区","湾里庙步行街","太和电子城"]
///   天元名品   → ["中国","河北省","石家庄市","桥西区","湾里庙步行街","天元名品"]
///   两段路径在 L5 的键不同（各自一个点），在 L4 的键相同（合并成"湾里庙步行街"一个点）
/// </summary>
public sealed class GeoPath
{
    /// <summary>层级总数 0 国 / 1 省 / 2 市 / 3 区 / 4 街道或商圈 / 5 具体点位</summary>
    public const int LevelCount = 6;

    /// <summary>
    /// 分组键的分隔符：\u001f（ASCII 单元分隔符），屏幕上不可见
    /// 不用 '/'、'|'、',' 是因为真实地名里可能就有它们（"解放路/新华路口"）
    /// 一旦地名里出现分隔符，两个不同的前缀就可能拼出同一个键
    /// </summary>
    public const char KeySeparator = '\u001f';

    private readonly string?[] _segments;

    //构造函数 接收对象输入
    private GeoPath(string?[] segments) => _segments = segments;

    /// <summary>空路径（一级都没有）<see cref="GeoPath"/> </summary>
    public static GeoPath Empty { get; } = new(new string?[LevelCount]);

    //解析地点层级深度
    public int Depth
    {
        get
        {
            for (var i = LevelCount - 1; i >= 0; i--)
            {
                if (!string.IsNullOrWhiteSpace(_segments[i])) return i + 1;
            }
            return 0;
        }
    }

    /// <summary>
    /// 归一化地名层级数组 用最多 6 个地名构造。多余的忽略，缺的补 null，纯空白当 null
    /// </summary>
    public static GeoPath FromSegments(params string?[] segments)
    {
        var copy = new string?[LevelCount];
        var n = Math.Min(LevelCount, segments.Length);
        for (var i = 0; i < n; i++)
        {
            //去特殊字符和空格
            var s = segments[i]?.Trim();
            //空项换成null
            copy[i] = string.IsNullOrEmpty(s) ? null : s;
        }
        return new GeoPath(copy);
    }

    /// <summary>
    /// 返回输入缩放级别对应的级别名称
    /// 如缩放level输入"2"返回"石家庄"
    /// </summary>
    public string? NameAt(int level)
    {
        if (level >= LevelCount || level < 0) return null;
        else return _segments[level];
    }

    /// <summary>
    /// 第 level 级的分组键，形如 "中国␟河北省␟石家庄市"
    /// 同一 level 下键相同 → 在地图上画成同一个聚合点
    /// 中间断档时返回 null：例如没有"区"却有"街道"，那这个街道不知道属于哪个区
    /// 不能跟别的区的同名街道并成一个点
    /// </summary>
    public string? KeyAt(int level)
    {
        if(level >= LevelCount || level < 0) return null;
        var keyStr = new StringBuilder(6);
        for(int nowLevel = 0; nowLevel<=level; nowLevel++)
        {
            keyStr.Append(_segments[nowLevel]);
            if (string.IsNullOrEmpty(_segments[nowLevel])) return null;
            if (level != nowLevel) keyStr.Append(' ');
        }
        return keyStr.ToString();
    }

    /// <summary>自定义 level 级的命名 <paramref name="name"/> 的修改函数，返回**新实例**（不改自己，方便撤销）</summary>
    public GeoPath WithNameAt(int level, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(level, LevelCount);
        var copy = (string?[])_segments.Clone();
        copy[level] = name;
        return new GeoPath(copy);
    }

    /// <summary>序列化成库里的 TEXT（JSON），形如 ["中国","河北省","石家庄市","桥西区",null,null]</summary>
    public string ToJson() => JsonSerializer.Serialize(_segments);

    /// <summary>
    /// 从库里的 TEXT 读回来
    /// </summary>
    public static GeoPath Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return Empty;
        try
        {
            //字符转换静态类 反序列化
            var parsedPath = JsonSerializer.Deserialize<string?[]>(json);
            if (parsedPath == null) return Empty;
            return FromSegments(parsedPath);
        }
        catch (JsonException)
        {
             return Empty;
        }
        
    }

    /// <summary>调试用，形如 "中国 / 河北省 / 石家庄市 / 桥西区 / 湾里庙步行街 / 太和电子城"。</summary>
    public override string ToString() => string.Join(" / ", _segments.Take(Depth));
}