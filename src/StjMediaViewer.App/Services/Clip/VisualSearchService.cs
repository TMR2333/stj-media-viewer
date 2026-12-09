using StjMediaViewer.App.Services.Clip;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Services;

/// <summary>
/// 画面搜索（本地 CLIP）编排服务：建索引（缩略图 → 图像向量 → SQLite）、
/// 文本检索（文字向量 → 与全部图像向量点积取 topK）。
/// 模型文件由 <see cref="VisualSearchModelService"/> 负责下载管理，这里只做推理。
/// </summary>
public static class VisualSearchService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static ClipTokenizer? _tokenizer;
    private static ClipEmbedder? _embedder;
    private static ClipEmbeddingStore? _store;
    private static bool _indexing;

    /// <summary>索引进度：(已完成, 总数)。</summary>
    public static event Action<int, int>? IndexProgress;

    public static bool IsModelReady => VisualSearchModelService.IsReady;
    public static bool IsIndexing => _indexing;
    public static int IndexedCount { get; private set; }
    public static int TotalCount { get; private set; }
    public static bool IsReady => IsModelReady && IndexedCount > 0;

    private static ClipEmbeddingStore Store
    {
        get
        {
            if (_store is null)
            {
                _store = new ClipEmbeddingStore(AppServices.LibraryDatabasePath);
                _store.EnsureSchema();
            }
            return _store;
        }
    }

    private static ClipTokenizer Tokenizer =>
        _tokenizer ??= ClipTokenizer.Load(VisualSearchModelService.ModelDirectory);

    private static ClipEmbedder Embedder =>
        _embedder ??= ClipEmbedder.Load(VisualSearchModelService.ModelDirectory);

    /// <summary>读取已索引条数，用于显示状态（不加载模型）。</summary>
    public static void RefreshCounts()
    {
        try { IndexedCount = Store.Count(); }
        catch (Exception ex) { Log.Warn("读取画面搜索索引条数失败", ex); }
    }

    /// <summary>
    /// 为还没有向量的素材建立索引。已经在跑就直接返回当前进度。
    /// </summary>
    public static async Task IndexMissingAsync(IProgress<string>? status, int maxCount = 0, CancellationToken ct = default)
    {
        if (!IsModelReady)
        {
            status?.Report("还没有下载画面搜索模型，请先在「设置 → 画面搜索模型」里下载。");
            return;
        }

        if (!await Gate.WaitAsync(0, ct))
        {
            status?.Report("画面搜索索引正在建立中…");
            return;
        }

        try
        {
            _indexing = true;
            status?.Report("正在读取素材列表…");

            var assetsTask = AppServices.Store.QueryAsync(new AssetQuery { Limit = 1_000_000 }, ct);
            var assets = await assetsTask.ConfigureAwait(false);
            TotalCount = assets.Count;

            var indexed = await Task.Run(() => Store.LoadIndexedIds(), ct).ConfigureAwait(false);
            IndexedCount = indexed.Count;

            var pending = assets.Where(a => !indexed.Contains(a.Id)).ToList();
            if (maxCount > 0 && pending.Count > maxCount) pending = pending.Take(maxCount).ToList();
            if (pending.Count == 0)
            {
                status?.Report($"索引已是最新（{IndexedCount} 张）。");
                IndexProgress?.Invoke(IndexedCount, TotalCount);
                return;
            }

            status?.Report($"正在建立索引：0 / {pending.Count} …");

            var batch = new List<(string, float[])>(32);
            var done = 0;
            var failed = 0;

            foreach (var asset in pending)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var jpeg = await AppServices.Thumbnails
                        .GetThumbnailJpegAsync(asset, ClipImagePreprocessor.Size, ct: ct)
                        .ConfigureAwait(false);
                    if (jpeg is null || jpeg.Length == 0)
                    {
                        failed++;
                        continue;
                    }

                    var tensor = await ClipImagePreprocessor.FromJpegAsync(jpeg, ct).ConfigureAwait(false);
                    if (tensor is null)
                    {
                        failed++;
                        continue;
                    }

                    var vector = await Task.Run(() => Embedder.EmbedImage(tensor), ct).ConfigureAwait(false);
                    batch.Add((asset.Id, vector));

                    if (batch.Count >= 32)
                    {
                        var toWrite = batch.ToList();
                        batch.Clear();
                        await Task.Run(() => Store.UpsertMany(toWrite), ct).ConfigureAwait(false);
                        IndexedCount = Store.Count();
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed++;
                    Log.Warn($"画面搜索索引失败：{asset.FileName}", ex);
                }

                done++;
                if (done % 5 == 0 || done == pending.Count)
                {
                    IndexProgress?.Invoke(IndexedCount + batch.Count, TotalCount);
                    status?.Report($"正在建立索引：{done} / {pending.Count}（已入库 {IndexedCount}，失败 {failed}）");
                }
            }

            if (batch.Count > 0)
            {
                var toWrite = batch.ToList();
                batch.Clear();
                await Task.Run(() => Store.UpsertMany(toWrite), ct).ConfigureAwait(false);
            }

            IndexedCount = await Task.Run(() => Store.Count(), ct).ConfigureAwait(false);
            IndexProgress?.Invoke(IndexedCount, TotalCount);
            status?.Report($"索引完成：{IndexedCount} / {TotalCount} 张（失败 {failed}）。");
            Log.Info($"画面搜索索引完成：{IndexedCount}/{TotalCount}，失败 {failed}");
        }
        finally
        {
            _indexing = false;
            Gate.Release();
        }
    }

    /// <summary>文本 → 画面检索，返回按相似度降序的素材 id。</summary>
    public static async Task<IReadOnlyList<string>> SearchAsync(string text, int topK, CancellationToken ct = default)
    {
        if (!IsModelReady || string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 中文查询先转英文：CLIP 词表是英文 BPE，中文会退化成字节 token 而失去区分度
            var prompt = ClipQueryTranslator.ToEnglish(text);
            Log.Info($"画面搜索：\"{text}\" → \"{prompt}\"");
            var ids = await Task.Run(() => Tokenizer.Encode(prompt), ct).ConfigureAwait(false);
            var query = await Task.Run(() => Embedder.EmbedText(ids), ct).ConfigureAwait(false);

            var scores = new List<(string Id, float Score)>(4096);
            await Task.Run(() =>
            {
                foreach (var chunk in Store.EnumerateBatches())
                {
                    ct.ThrowIfCancellationRequested();
                    foreach (var (id, vector) in chunk)
                    {
                        var len = Math.Min(vector.Length, query.Length);
                        float dot = 0;
                        for (var i = 0; i < len; i++) dot += vector[i] * query[i];
                        scores.Add((id, dot));
                    }
                }
            }, ct).ConfigureAwait(false);

            IndexedCount = scores.Count;
            return scores
                .OrderByDescending(s => s.Score)
                .Take(Math.Clamp(topK, 1, 2000))
                .Select(s => s.Id)
                .ToList();
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>模型被删除或换模型时清空索引。</summary>
    public static void ClearIndex()
    {
        try
        {
            Store.Clear();
            IndexedCount = 0;
            Log.Info("画面搜索索引已清空");
        }
        catch (Exception ex)
        {
            Log.Warn("清空画面搜索索引失败", ex);
        }
    }

    public static void Shutdown()
    {
        try { _embedder?.Dispose(); } catch { /* ignore */ }
        _embedder = null;
        _tokenizer = null;
    }
}
