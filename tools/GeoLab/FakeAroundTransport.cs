using StjMediaViewer.Core.Geo;

namespace StjMediaViewer.GeoLab;

/// <summary>
/// 假的周边搜索传输层  [测试替身]<br/>
/// 按顺序吐出预设的响应 JSON，并记下被调用了几次、最后一次带不带类型过滤<br/>
/// 这样缓存命中和空结果重查这两条分支都能离线验证，不花一个请求
/// </summary>
public sealed class FakeAroundTransport : IAroundSearchTransport
{
    private readonly Queue<string> _responses;

    //被调用了几次
    public int Calls { get; private set; }

    //最后一次调用是否带了类型过滤
    public bool LastFilterTypes { get; private set; }

    public FakeAroundTransport(params string[] responses) => _responses = new Queue<string>(responses);

    public Task<string> GetAroundJsonAsync(double latitude, double longitude, bool filterTypes, CancellationToken ct)
    {
        Calls++;
        LastFilterTypes = filterTypes;
        //预设用光了就返回空结果，避免测试里出现意外的空引用
        var json = _responses.Count > 0 ? _responses.Dequeue() : """{"status":"1","pois":[]}""";
        return Task.FromResult(json);
    }
}

/// <summary>
/// 总是抛异常的假传输层  [测试替身]<br/>
/// 用来验证"接口失败时不能把区块标记成已查过"，否则配额恢复后这一区块也永远不会重查
/// </summary>
public sealed class FailingAroundTransport : IAroundSearchTransport
{
    //被调用了几次
    public int Calls { get; private set; }

    public Task<string> GetAroundJsonAsync(double latitude, double longitude, bool filterTypes, CancellationToken ct)
    {
        Calls++;
        throw new InvalidOperationException("DAILY_QUERY_OVER_LIMIT");
    }
}