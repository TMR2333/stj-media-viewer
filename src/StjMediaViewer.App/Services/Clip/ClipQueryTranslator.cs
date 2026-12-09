using System.Text;

namespace StjMediaViewer.App.Services.Clip;

/// <summary>
/// CLIP 的文本编码器只认识英文 BPE 词表，中文会退化成字节级 token，
/// 不同中文查询的向量几乎一样（实测“红色”和“天空”余弦 0.99），检索就没意义了。
/// 这里用一个覆盖常见摄影/画面词汇的中英对照表，把中文查询按最长匹配转成英文再编码。
/// </summary>
public static class ClipQueryTranslator
{
    private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        // 颜色
        ["红色"] = "red", ["红色的"] = "red", ["红"] = "red", ["橙"] = "orange", ["橙色"] = "orange",
        ["黄"] = "yellow", ["黄色"] = "yellow", ["绿"] = "green", ["绿色"] = "green", ["蓝"] = "blue",
        ["蓝色"] = "blue", ["紫"] = "purple", ["紫色"] = "purple", ["粉"] = "pink", ["粉色"] = "pink",
        ["黑"] = "black", ["黑色"] = "black", ["白"] = "white", ["白色"] = "white", ["灰"] = "gray",
        ["灰色"] = "gray", ["棕"] = "brown", ["棕色"] = "brown", ["金色"] = "golden", ["彩色"] = "colorful",
        ["暗"] = "dark", ["深色"] = "dark", ["亮"] = "bright", ["暖色"] = "warm tones", ["冷色"] = "cool tones",
        // 自然 / 风景
        ["天空"] = "sky", ["蓝天"] = "blue sky", ["云"] = "cloud", ["云朵"] = "clouds", ["白云"] = "white clouds",
        ["日落"] = "sunset", ["日出"] = "sunrise", ["夕阳"] = "sunset", ["太阳"] = "sun", ["阳光"] = "sunlight",
        ["月亮"] = "moon", ["月亮夜景"] = "moonlit night", ["星空"] = "starry sky", ["星星"] = "stars",
        ["夜"] = "night", ["夜晚"] = "night", ["夜景"] = "night view", ["黑暗"] = "darkness",
        ["山"] = "mountain", ["雪山"] = "snow mountain", ["海"] = "sea", ["大海"] = "ocean", ["海洋"] = "ocean",
        ["海滩"] = "beach", ["沙滩"] = "beach", ["湖"] = "lake", ["河"] = "river", ["瀑布"] = "waterfall",
        ["森林"] = "forest", ["树林"] = "forest", ["树"] = "tree", ["树木"] = "trees", ["草地"] = "grassland",
        ["草原"] = "grassland", ["花"] = "flower", ["花朵"] = "flowers", ["秋天"] = "autumn", ["落叶"] = "fallen leaves",
        ["冬"] = "winter", ["冬天"] = "winter", ["雪"] = "snow", ["下雪"] = "snowfall", ["雨"] = "rain",
        ["雨天"] = "rainy day", ["雾"] = "fog", ["雷电"] = "lightning", ["风景"] = "landscape", ["自然"] = "nature",
        ["火山"] = "volcano", ["沙漠"] = "desert", ["峡谷"] = "canyon", ["岛"] = "island", ["冰川"] = "glacier",
        // 人物
        ["人"] = "person", ["人物"] = "people", ["男人"] = "man", ["女人"] = "woman", ["女孩"] = "girl",
        ["男孩"] = "boy", ["儿童"] = "children", ["孩子"] = "child", ["老人"] = "elderly person",
        ["人群"] = "crowd", ["肖像"] = "portrait", ["自拍"] = "selfie", ["脸"] = "face", ["人物特写"] = "close up portrait",
        ["动漫"] = "anime", ["二次元"] = "anime character", ["角色"] = "character", ["游戏"] = "game",
        ["游戏截图"] = "game screenshot", ["战士"] = "warrior", ["女孩特写"] = "girl close up",
        // 动物
        ["猫"] = "cat", ["小猫"] = "kitten", ["狗"] = "dog", ["小狗"] = "puppy", ["鸟"] = "bird",
        ["鱼"] = "fish", ["马"] = "horse", ["牛"] = "cow", ["兔子"] = "rabbit", ["老虎"] = "tiger",
        ["狮子"] = "lion", ["熊"] = "bear", ["蝴蝶"] = "butterfly", ["动物"] = "animal",
        // 建筑 / 城市
        ["建筑"] = "building", ["建筑物"] = "architecture", ["房子"] = "house", ["楼"] = "building",
        ["城市"] = "city", ["街道"] = "street", ["道路"] = "road", ["桥"] = "bridge", ["塔"] = "tower",
        ["寺庙"] = "temple", ["教堂"] = "church", ["城堡"] = "castle", ["室内"] = "indoor", ["房间"] = "room",
        ["窗户"] = "window", ["门"] = "door", ["楼梯"] = "staircase", ["城市夜景"] = "city night view",
        ["废墟"] = "ruins", ["工厂"] = "factory", ["车站"] = "station", ["机场"] = "airport",
        // 物件 / 交通
        ["车"] = "car", ["汽车"] = "car", ["轿车"] = "car", ["摩托车"] = "motorcycle", ["自行车"] = "bicycle",
        ["火车"] = "train", ["飞机"] = "airplane", ["船"] = "boat", ["镜头"] = "camera lens", ["相机"] = "camera",
        ["手机"] = "phone", ["电脑"] = "computer", ["书"] = "book", ["食物"] = "food", ["美食"] = "food",
        ["咖啡"] = "coffee", ["杯子"] = "cup", ["水果"] = "fruit", ["蛋糕"] = "cake", ["花束"] = "bouquet",
        ["文字"] = "text", ["标志"] = "logo", ["图标"] = "icon", ["海报"] = "poster", ["截图"] = "screenshot",
        ["界面"] = "user interface", ["水印"] = "watermark",
        // 风格 / 氛围
        ["复古"] = "vintage", ["简约"] = "minimal", ["极简"] = "minimalist", ["电影感"] = "cinematic",
        ["黑白"] = "black and white", ["胶片"] = "film photo", ["高清"] = "high resolution",
        ["模糊"] = "blurry", ["特写"] = "close up", ["微距"] = "macro", ["广角"] = "wide angle",
        ["虚化"] = "bokeh", ["剪影"] = "silhouette", ["抽象"] = "abstract", ["纹理"] = "texture",
        ["光"] = "light", ["影子"] = "shadow", ["倒影"] = "reflection", ["烟雾"] = "smoke", ["火"] = "fire",
        ["水"] = "water", ["冰"] = "ice", ["石头"] = "rock", ["金属"] = "metal", ["木头"] = "wood",
        ["鲜艳"] = "vivid", ["写实"] = "photorealistic", ["插画"] = "illustration", ["绘画"] = "painting",
        ["球"] = "ball", ["运动"] = "sports", ["音乐"] = "music", ["跳舞"] = "dancing", ["笑"] = "smiling",
    };

    private static readonly int MaxWordLength = Words.Keys.Max(k => k.Length);

    /// <summary>把中文查询转成英文；没有可用中文词时原样返回（英文查询直接走原路径）。</summary>
    public static string ToEnglish(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (!ContainsChinese(text)) return text;

        var builder = new StringBuilder();
        var i = 0;
        var hits = 0;
        while (i < text.Length)
        {
            var matched = false;
            for (var length = Math.Min(MaxWordLength, text.Length - i); length >= 1; length--)
            {
                var candidate = text.Substring(i, length);
                if (Words.TryGetValue(candidate, out var english))
                {
                    if (builder.Length > 0) builder.Append(' ');
                    builder.Append(english);
                    i += length;
                    matched = true;
                    hits++;
                    break;
                }
            }

            if (!matched) i++; // 跳过标点、空格和没收录的字
        }

        return hits == 0 ? text : builder.ToString();
    }

    private static bool ContainsChinese(string text)
    {
        foreach (var ch in text)
            if (ch is >= '\u4e00' and <= '\u9fff') return true;
        return false;
    }
}
