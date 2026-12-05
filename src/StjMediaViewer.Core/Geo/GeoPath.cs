using System.Text;
using System.Text.Json;

namespace StjMediaViewer.Core.Geo;

/// <summary>
/// 创建/操作素材的地理分组键  [工具类][禁止继承]
/// </summary>
public sealed class GeoPath
{
    /// <summary>层级总数 0 国 / 1 省 / 2 市 / 3 区 / 4 街道或商圈 / 5 具体点位</summary>
    public const int LevelCount = 6;

    /// <summary>分组键的分隔符</summary>
    public const char KeySeparator = '\u001f';

    private readonly string?[] _segments;

    //构造函数 接收对象输入
    private GeoPath(string?[] segments) => _segments = segments;

    /// <summary>空分组键，六级全为空值</summary>
    public static GeoPath Empty { get; } = new(new string?[LevelCount]);

    /// <summary>空级占位符。地名里不会出现单独的 "-"，用它占位既保留层级位置，又不会让 [A,B,空,D] 和 [A,B,D,空] 并成一点</summary>
    public const string EmptyLevelToken = "-";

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
    /// 用最多 6 个地名构造地理分组键  [静态函数]<br/>
    /// 参数：国 省 市 区/县 商圈/街道 地标（末尾可省略）<br/>
    /// 超出的忽略，缺失的补 null，纯空白按 null 处理
    /// </summary>
    public static GeoPath FromSegments(params string?[] segments)
    {
        var copy = new string?[LevelCount];
        var n = Math.Min(LevelCount, segments.Length);
        for (var i = 0; i < n; i++)
        {
            //去特殊字符和空区块
            var s = segments[i]?.Trim();
            //空项换成null
            copy[i] = string.IsNullOrEmpty(s) ? null : s;
        }
        return new GeoPath(copy);
    }

    /// <summary>
    /// 获取地理分组键中第 level 级的地名(L0~L5)  [实例函数]<br/>
    /// 参数：层级序号(0~5，依次为国 省 市 区/县 商圈/街道 地标)<br/>
    /// 序号越界或该级为空时返回 null
    /// </summary>
    public string? NameAt(int level)
    {
        if (level >= LevelCount || level < 0) return null;
        else return _segments[level];
    }

    /// <summary>
    /// 获取第 level 级的分组键前缀(L0~L5)  [实例函数]<br/>
    /// 参数：层级序号(0~5)<br/>
    /// 形如"中国␟河北省␟石家庄市"，键相同即在地图上合并为一个聚合点<br/>
    /// 中间某一级为空时写占位符 "-"，保留层级位置，同时避免 [A,B,空,D] 与 [A,B,D,空] 拼成同一点
    /// </summary>
    public string? KeyAt(int level)
    {
        if (level >= LevelCount || level < 0) return null;
        var keyStr = new StringBuilder(32);
        for (var nowLevel = 0; nowLevel <= level; nowLevel++)
        {
            if (nowLevel > 0) keyStr.Append(KeySeparator);   // 不是第一段才加分隔符
            var seg = _segments[nowLevel];
            //空级写占位符，不再返回 null：商圈字段经常缺失，返回 null 会让整批照片都分不了组
            keyStr.Append(string.IsNullOrEmpty(seg) ? EmptyLevelToken : seg);
        }
        return keyStr.ToString();
    }

    /// <summary>
    /// 把第 level 级改为指定地名，返回新分组键  [实例函数]<br/>
    /// 参数：层级序号(0~5) 新地名<br/>
    /// 不改原对象，便于撤销
    /// </summary>
    public GeoPath WithNameAt(int level, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(level, LevelCount);
        var copy = (string?[])_segments.Clone();
        copy[level] = name;
        return new GeoPath(copy);
    }

    /// <summary>序列化为 JSON 文本  [实例函数]<br/>形如 ["中国","河北省","石家庄市","桥西区",null,null]</summary>
    public string ToJson() => JsonSerializer.Serialize(_segments);

    /// <summary>
    /// 从 JSON 文本还原地理分组键  [静态函数]<br/>
    /// 参数：JSON 文本<br/>
    /// 文本为空或格式错误时返回空分组键(Empty)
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

    /// <summary>输出可读的地理分组键，形如"中国 / 河北省 / 石家庄市 / 桥西区 / 湾里庙步行街 / 太和电子城"</summary>
    public override string ToString() => string.Join(" / ", _segments.Take(Depth));
}