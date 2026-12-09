using System.Text;
using System.Text.RegularExpressions;

namespace StjMediaViewer.App.Services.Clip;

/// <summary>
/// CLIP 的字节级 BPE 分词器：直接读 HuggingFace 的 vocab.json / merges.txt，
/// 复刻 openai/clip 的分词流程（bytes_to_unicode → 正则切词 → BPE 合并 → 映射 id）。
/// 上下文长度固定 77，用 &lt;|startoftext|&gt; 开头、&lt;|endoftext|&gt; 结尾、0 补齐。
/// </summary>
public sealed class ClipTokenizer
{
    public const int ContextLength = 77;
    private const string StartToken = "<|startoftext|>";
    private const string EndToken = "<|endoftext|>";

    private static readonly Regex WordPattern = new(
        @"<\|startoftext\|>|<\|endoftext\|>|'s|'t|'re|'ve|'m|'ll|'d|[\p{L}]+|[\p{N}]|[^\s\p{L}\p{N}]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly Dictionary<string, int> _vocab = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _ranks = new(StringComparer.Ordinal);
    private readonly Dictionary<char, byte> _charToByte = new();
    private readonly int _startId;
    private readonly int _endId;

    private ClipTokenizer(Dictionary<string, int> vocab, List<(string A, string B)> merges)
    {
        _vocab = vocab;
        for (var i = 0; i < merges.Count; i++)
            _ranks[merges[i].A + "\u0000" + merges[i].B] = i;

        var bs = BytesToUnicode();
        foreach (var (b, c) in bs) _charToByte[c] = b;

        _startId = vocab.TryGetValue(StartToken, out var s) ? s : 49406;
        _endId = vocab.TryGetValue(EndToken, out var e) ? e : 49407;
    }

    public static ClipTokenizer Load(string modelDirectory)
    {
        var vocabPath = Path.Combine(modelDirectory, "vocab.json");
        var mergesPath = Path.Combine(modelDirectory, "merges.txt");
        if (!File.Exists(vocabPath) || !File.Exists(mergesPath))
            throw new FileNotFoundException("缺少 CLIP 分词器文件（vocab.json / merges.txt）", vocabPath);

        using var vocabStream = File.OpenRead(vocabPath);
        var vocab = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(vocabStream)
                    ?? throw new InvalidDataException("vocab.json 解析失败");

        var merges = new List<(string, string)>();
        foreach (var raw in File.ReadLines(mergesPath))
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("#", StringComparison.Ordinal)) continue;
            var idx = raw.IndexOf(' ');
            if (idx <= 0 || idx >= raw.Length - 1) continue;
            merges.Add((raw[..idx], raw[(idx + 1)..]));
        }

        return new ClipTokenizer(vocab, merges);
    }

    /// <summary>把一段文字编码成 77 长度的 token id（0 = padding）。</summary>
    public long[] Encode(string text)
    {
        var ids = new List<int>(ContextLength) { _startId };
        var normalized = Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", " ");

        foreach (Match match in WordPattern.Matches(normalized))
        {
            var word = match.Value;
            if (string.Equals(word, StartToken, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(word, EndToken, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var id in EncodeWord(word)) ids.Add(id);
            if (ids.Count >= ContextLength - 1) break;
        }

        ids.Add(_endId);

        var result = new long[ContextLength];
        var count = Math.Min(ids.Count, ContextLength);
        // 超长时保留结尾的 endoftext，符合 CLIP 行为
        if (ids.Count > ContextLength)
        {
            for (var i = 0; i < ContextLength - 1; i++) result[i] = ids[i];
            result[ContextLength - 1] = _endId;
        }
        else
        {
            for (var i = 0; i < count; i++) result[i] = ids[i];
        }
        return result;
    }

    private IEnumerable<int> EncodeWord(string word)
    {
        var bytes = Encoding.UTF8.GetBytes(word);
        var encoder = BytesToUnicode();
        var token = new StringBuilder(bytes.Length + 2);
        foreach (var b in bytes) token.Append(encoder[b]);

        var parts = new List<string>();
        foreach (var ch in token.ToString()) parts.Add(ch.ToString());
        if (parts.Count > 1)
        {
            parts[^1] += "</w>";
        }
        else if (parts.Count == 1)
        {
            parts[0] += "</w>";
        }

        var merged = ApplyBpe(parts);
        foreach (var piece in merged)
        {
            if (_vocab.TryGetValue(piece, out var id)) yield return id;
        }
    }

    private List<string> ApplyBpe(List<string> word)
    {
        if (word.Count <= 1) return word;

        while (true)
        {
            var bestRank = int.MaxValue;
            var bestIndex = -1;
            for (var i = 0; i < word.Count - 1; i++)
            {
                if (!_ranks.TryGetValue(word[i] + "\u0000" + word[i + 1], out var rank)) continue;
                if (rank < bestRank) { bestRank = rank; bestIndex = i; }
            }

            if (bestIndex < 0) break;

            var merged = new List<string>(word.Count - 1);
            for (var i = 0; i < word.Count; i++)
            {
                if (i == bestIndex)
                {
                    merged.Add(word[i] + word[i + 1]);
                    i++;
                }
                else
                {
                    merged.Add(word[i]);
                }
            }
            word = merged;
            if (word.Count == 1) break;
        }

        return word;
    }

    private static Dictionary<byte, char>? _bytesToUnicode;

    /// <summary>CLIP 的 bytes_to_unicode：把每个字节映射到一个可打印字符，保证 BPE 词表可逆。</summary>
    private static Dictionary<byte, char> BytesToUnicode()
    {
        if (_bytesToUnicode is not null) return _bytesToUnicode;

        var bs = new List<int>();
        for (var i = (int)'!'; i <= (int)'~'; i++) bs.Add(i);
        for (var i = 161; i <= 172; i++) bs.Add(i);
        for (var i = 174; i <= 255; i++) bs.Add(i);

        var cs = bs.ToList();
        var n = 0;
        var set = bs.ToHashSet();
        for (var b = 0; b < 256; b++)
        {
            if (set.Contains(b)) continue;
            bs.Add(b);
            cs.Add(256 + n);
            n++;
        }

        var map = new Dictionary<byte, char>(256);
        for (var i = 0; i < bs.Count; i++) map[(byte)bs[i]] = (char)cs[i];
        _bytesToUnicode = map;
        return map;
    }
}
